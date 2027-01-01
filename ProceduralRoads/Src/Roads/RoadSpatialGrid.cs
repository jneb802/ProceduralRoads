using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>A detached observation of the stored records and successful planned-path length.
/// Length includes overlapping commits and excludes unplanned levelled bridge supports.</summary>
public readonly struct RoadStatistics
{
    public int StoredPointRecords { get; }
    public int Cells { get; }
    public float? CommittedPathLengthMeters { get; }
    public bool LengthKnown=>CommittedPathLengthMeters.HasValue;
    public double? CommittedKilometres=>CommittedPathLengthMeters/1000d;
    internal RoadStatistics(int records,int cells,float? length) { StoredPointRecords=records; Cells=cells; CommittedPathLengthMeters=length; }
    public string LengthText(string format="F0",float divisor=1f,string unit="m")=>
        CommittedPathLengthMeters.HasValue ? (CommittedPathLengthMeters.Value/divisor).ToString(format,System.Globalization.CultureInfo.InvariantCulture)+unit : "unknown (legacy save)";
}

/// <summary>
/// Spatial data structure for road points. Provides efficient lookup for road influence at any world position.
/// </summary>
public static partial class RoadSpatialGrid
{
    public struct RoadPoint
    {
        public Vector2 p;
        public float w;
        public float w2;
        public float h;
        /// <summary>Paint only: the terrain is not leveled toward this point
        /// (a waded ford keeps the riverbed as it is).</summary>
        public bool paintOnly;
        // 0 is the original network; positive values identify append operations.
        public int addition;
        /// <summary>Cut only: not road. A staircase's earthwork: the terrain
        /// within w/2 is lowered to h where it stands higher, never raised, never
        /// painted (StairLayout's cuts). Everything that asks where the ROAD is
        /// skips these points, as it skips paint-only ones.</summary>
        public bool cutOnly;
        /// <summary>Into a location: a road planned into a location (<see cref="location"/>): its last stretch onto the landing in front
        /// of a location (RoadLocationEntry), its edge carried on, or its points inside its own location's footprint. The terrain writer
        /// levels and paints toward these points inside their own location's footprint, where no other location's footprint lies
        /// (RoadLocationProtection.Admits), which it leaves alone for every other point, and only within
        /// <see cref="RoadLocationEntry.InsideReach"/> of them there.</summary>
        public bool intoLocation;
        /// <summary>The location an into-location point was planned into, by its identity (RoadLocationProtection.Footprint.Is): the
        /// plan's target (RoadLocationProtection.Targets), set when it is stored (<see cref="AddPlan"/>) and bound again to the
        /// world's location by that identity when a save is read (LocationPrefabLevelling.LocationOf). NaN (<see cref="NoLocation"/>) where an into-location point has none or a save's location
        /// is not found: such a point is let into no footprint. Meaningful only with <see cref="intoLocation"/> (zero
        /// without).</summary>
        public Vector2 location;
        /// <summary>The location identity carried by the saved point, independent of whether that location still exists.
        /// Hashing, ordering and saving use this identity. Footprint admission uses <see cref="location"/>.</summary>
        internal Vector2 savedLocation;
        /// <summary>Unpainted: road, levelled like any other point, but never painted. The road a structure's end stairs
        /// stand on past their foot (StructureEnds.Unpainted): levelled so the stairs stand on level ground, while the paint
        /// stops at the bottom step; and a staircase's start pad. Everything that asks where the road is counts these points
        /// as road.</summary>
        public bool unpainted;
        /// <summary>A mound: ground, not road. The ground under a structure's limiting pier or stair footing raised to its
        /// top (StructureGround.Mound), stored with its road: the terrain writer levels toward it as toward a road point and
        /// paints none of it, and every finished-ground reader reads it (<see cref="Levelled"/>), but it is not walked
        /// (<see cref="Walked"/>: it clears no vegetation), not road (<see cref="IsRoad"/>: no rock headroom, no junction,
        /// no road a location or a mark is reached by), as a cut is not. Never with another kind.</summary>
        public bool mound;
        /// <summary>The island worker that committed it (<see cref="CrossIslandReads.Tag"/>): another island's worker does not
        /// see it. 0 for none. Not saved.</summary>
        public int island;

        public RoadPoint(Vector2 position, float width, float height, bool paintOnly = false, int addition = 0, bool cutOnly = false, bool intoLocation = false,
            bool unpainted = false, Vector2? location = null, bool mound = false)
        {
            p = position;
            w = width;
            w2 = width * width;
            h = height;
            this.paintOnly = paintOnly;
            this.addition = addition;
            this.cutOnly = cutOnly;
            this.intoLocation = intoLocation;
            this.unpainted = unpainted;
            this.mound = mound;
            this.location = location ?? (intoLocation ? NoLocation : default);
            savedLocation = this.location;
            island = 0;
        }

        /// <summary>No location (<see cref="location"/>).</summary>
        public static readonly Vector2 NoLocation = new Vector2(float.NaN, float.NaN);

        /// <summary>A point a road runs through: not a ford's paint-only point, not a stair's cut, not a mound.</summary>
        public bool IsRoad => Levelled && !mound;
        /// <summary>A point the terrain writer levels the ground toward (RoadTerrainModifier.ModifyVertexHeights, and the
        /// finished ground it leaves): road, unpainted road and a mound; not a ford's paint-only point (the riverbed kept),
        /// not a stair's cut (applied on its own).</summary>
        public bool Levelled => !paintOnly && !cutOnly;
        /// <summary>A point the terrain writer paints (RoadTerrainModifier.ApplyRoadPaint): not a staircase's cut, which stone pieces cover,
        /// nor the road a structure stands on past its stairs' foot, nor a mound, which are levelled only.</summary>
        public bool Painted => !cutOnly && !unpainted && !mound;
        /// <summary>A point a player walks on: road, unpainted road and a waded ford's paint-only point; not a cut (a
        /// staircase's or crossing's earthwork) nor a mound, which change the ground and are not walked. The one test of
        /// walking space for vegetation (RoadClearAreaManager) and rock (RockClearances.Near), of the network a location or a mark is reached by
        /// (RoadNetworkGenerator.Reached) and of where a road is (<see cref="TryGetRoadWithin"/>, <see cref="AnyRoadAt"/>).</summary>
        public bool Walked => !cutOnly && !mound;
        /// <summary>What the point is, as the network's identity counts it: road 0, paint-only 1, cut-only 2, into a location 3,
        /// unpainted 4, a mound 5.</summary>
        public int Kind => paintOnly ? 1 : cutOnly ? 2 : intoLocation ? 3 : unpainted ? 4 : mound ? 5 : 0;
    }

    public const float GridSize = RoadConstants.SpatialGridSize;

    // Every step of every road search reads this grid (is there a road here?), on every worker.
    // Point lookups (TryGetValue) take no lock: in the game's Mono a ReaderWriterLockSlim read
    // takes a spin lock on entry and exit, one shared word for every thread. Writers, and readers
    // that walk the whole grid, still take m_roadCacheLock. A lookup may see a road half merged;
    // islands never share roads and one island's roads are built in turn. Never ask it for Count,
    // IsEmpty, Keys or Values on a hot path: in Mono those take every one of its locks. Keyed with RoadGridComparer: Vector2i hashes x ^ y, a few hundred
    // values for a world's 64 m cells.
    private static ConcurrentDictionary<Vector2i, RoadPoint[]> m_roadPoints = NewCells();
    private static ConcurrentDictionary<Vector2i, RoadPoint[]> NewCells(IEnumerable<KeyValuePair<Vector2i, RoadPoint[]>>? from = null) =>
        from == null ? new(RoadGridComparer.Instance) : new(from, RoadGridComparer.Instance);
    private static ReaderWriterLockSlim m_roadCacheLock = new ReaderWriterLockSlim();
    private static bool m_initialized = false;
    
    private static readonly object m_recordGate = new object();
    internal static object RecordGate => m_recordGate;

#if ROADS_TESTS
    internal static Action? BeforeStatisticsPublication;
    internal static Action? BeforeVersionCalculation;
#endif
    /// <summary>Stored records, every point in the grid (an island hidden while it builds included): what the commits and
    /// removals count. The published count is <see cref="Statistics"/>'.</summary>
    private static int m_storedPointRecords;
    /// <summary>The published network's committed length. An island hidden while it builds (CrossIslandReads.Hide) commits
    /// into <see cref="s_stagedLength"/> instead, folded in at its show (<see cref="FoldStaged"/>).</summary>
    private static float? m_committedPathLength=0f;
    /// <summary>Each hidden island's committed length so far, by its tag. Under the grid's write lock.</summary>
    private static readonly Dictionary<int, float> s_stagedLength = new();
    /// <summary>The islands whose staged length went into the published network's (<see cref="FoldStaged"/>) while they were still hidden:
    /// one forgotten before its show takes that length back with it (<see cref="ForgetOn"/>). Under the grid's lock.</summary>
    private static readonly HashSet<int> s_folded = new();
    /// <summary>The published network's statistics: what a reader off a worker sees of it (CrossIslandReads), an island
    /// hidden while it builds left out; with nothing hidden, the counters as they are.</summary>
    public static RoadStatistics Statistics
    {
        get
        {
            CrossIslandReads.View view = CrossIslandReads.Capture();
            m_roadCacheLock.EnterReadLock();
            try
            {
                if (view.SeesAll) return new RoadStatistics(m_storedPointRecords,s_cellsWithRoads,m_committedPathLength);
                int records = 0, cells = 0;
                foreach (RoadPoint[] cell in m_roadPoints.Values)
                {
#if ROADS_TESTS
                    System.Threading.Interlocked.Add(ref PointsCountedForTests, cell.Length);
#endif
                    int seen = 0;
                    foreach (RoadPoint rp in cell) if (view.Sees(rp.island)) seen++;
                    records += seen;
                    if (seen > 0) cells++;
                }
                return new RoadStatistics(records,cells,m_committedPathLength);
            }
            finally { m_roadCacheLock.ExitReadLock(); }
        }
    }

#if ROADS_TESTS
    /// <summary>How many stored points <see cref="Statistics"/>, <see cref="AnyRoad"/> and the walks for what an append brought (<see cref="CellsSince"/>) have looked at.</summary>
    internal static long PointsCountedForTests;
#endif

    /// <summary>Whether this thread sees any road point (CrossIslandReads), as <see cref="GridCellsWithRoads"/> over none says: with an
    /// island hidden, up to the first one seen.</summary>
    internal static bool AnyRoad
    {
        get
        {
            if (!CrossIslandReads.AnyHidden) return s_cellsWithRoads > 0;
            CrossIslandReads.View view = CrossIslandReads.Capture();
            m_roadCacheLock.EnterReadLock();
            try
            {
                foreach (var cell in m_roadPoints)
                    foreach (RoadPoint rp in cell.Value)
                    {
#if ROADS_TESTS
                        System.Threading.Interlocked.Increment(ref PointsCountedForTests);
#endif
                        if (view.Sees(rp.island)) return true;
                    }
                return false;
            }
            finally { m_roadCacheLock.ExitReadLock(); }
        }
    }

    /// <summary>The length committed so far on hidden island <paramref name="tag"/>, in metres; 0 for none.</summary>
    internal static float StagedLength(int tag)
    {
        m_roadCacheLock.EnterReadLock();
        try { return s_stagedLength.TryGetValue(tag, out float staged) ? staged : 0f; }
        finally { m_roadCacheLock.ExitReadLock(); }
    }

    /// <summary>Island <paramref name="tag"/>'s staged length goes into the published network's (unknown stays unknown):
    /// its show, on the main thread, before CrossIslandReads.Show.</summary>
    internal static void FoldStaged(int tag)
    {
        m_roadCacheLock.EnterWriteLock();
        try
        {
            if (!s_stagedLength.TryGetValue(tag, out float staged)) return;
            s_stagedLength.Remove(tag);
            m_committedPathLength = AddCommittedLength(m_committedPathLength, staged);
            s_folded.Add(tag);
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
    }

    /// <summary>A hidden island's worker writes its own points only: a published point (another island's, untagged, kept)
    /// moved or taken while the island is hidden would change the network the game reads before the island is shown.</summary>
    private static void OwnPointOnly(int me, bool hidden, in RoadPoint rp)
    {
        if (hidden && rp.island != me)
            throw new InvalidOperationException($"island {me}, hidden while it builds, would change a published road point (island {rp.island}) at ({rp.p.x:F1}, {rp.p.y:F1})");
    }
    public static int StoredPointRecords=>Statistics.StoredPointRecords;
    /// <summary>The published network's committed length, <see cref="Statistics"/>', without its counts.</summary>
    public static float? CommittedPathLengthMeters
    {
        get
        {
            m_roadCacheLock.EnterReadLock();
            try { return m_committedPathLength; }
            finally { m_roadCacheLock.ExitReadLock(); }
        }
    }
    /// <summary>Compatibility alias: counts stored cell records, including cell copies.</summary>
    public static int TotalRoadPoints=>StoredPointRecords;
    /// <summary>How many cells of the published network hold road points (<see cref="Statistics"/>).</summary>
    public static int GridCellsWithRoads => CrossIslandReads.AnyHidden ? Statistics.Cells : s_cellsWithRoads;
    /// <summary>How many cells hold any road point, a hidden island's included: counted as cells are added, never asked of
    /// the dictionary (in the game's Mono its Count takes every one of its locks). The lookups' early-out.</summary>
    private static int s_cellsWithRoads;

    /// <summary>The narrowest width a point that is not a staircase's cut was filed with by
    /// <see cref="AddRoadPoint"/>, which files a point in every cell whose box lies within its width
    /// (<see cref="InsideRoadGrid"/>), not only in its own. 0 once points came from a save, which
    /// another build may have filed otherwise. Lowered before the points it covers are published.</summary>
    private static float s_narrowestFiled = float.PositiveInfinity;

    /// <summary>The widest road point stored (<see cref="NoteFiled"/>, a save read): how far round a road point another
    /// may reach it in the terrain writer's fit (<see cref="SurfaceReader"/>). Raised before the points it covers are
    /// published.</summary>
    private static float s_widestFit = 0f;

    private static void NoteFiled(Dictionary<Vector2i, List<RoadPoint>> cells)
    {
        float narrowest = s_narrowestFiled, widest = s_widestFit;
        foreach (var points in cells.Values)
            foreach (var point in points)
            {
                if (!point.cutOnly && point.w < narrowest) narrowest = point.w;
                if (point.IsRoad && point.w > widest) widest = point.w;
            }
        s_narrowestFiled = narrowest;
        s_widestFit = widest;
    }

    /// <summary>How many cells round a query's own cell the ring lookups below must read to see every
    /// road point within <paramref name="reach"/> (none of them reads a staircase's cut). A point lies
    /// in its home cell, at most ceil(reach / GridSize) cells from the query's, and is also filed in
    /// every cell within its width: reach under the narrowest width filed needs the query's cell
    /// alone. A network read from a save reads two more rings, as before.</summary>
    private static int RingRadius(float reach)
    {
        float narrowest = s_narrowestFiled;
        if (narrowest <= 0f) return Mathf.CeilToInt(reach / GridSize) + 1;
        // The margin covers rounding at a cell's border.
        return reach < narrowest - 0.01f ? 0 : Mathf.CeilToInt(reach / GridSize);
    }
    /// <summary>Compatibility alias. NaN means legacy committed length is unknown.
    /// New consumers should use the nullable Statistics projection.</summary>
    public static float TotalRoadLength=>CommittedPathLengthMeters ?? float.NaN;
    internal static double? SnapshotTotalKilometres()=>CommittedPathLengthMeters/1000d;
    
    /// <summary>
    /// Version hash for the current road network. Changes when roads are regenerated.
    /// Used to detect if a zone's terrain mods are stale and need reapplication.
    /// </summary>
    public static int RoadNetworkVersion { get; private set; } = 0;
    
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    public static bool IsInitialized => m_initialized;

    /// <summary>
    /// Whether the network in memory was read from format 1, the only format a
    /// released build (1.4.x) can read. What may be done to such a network is
    /// decided by RoadNetworkPersistence.AllowsNetworkChanges: it is never written back
    /// in a newer format, so the world still opens in the build that made it.
    /// </summary>
    public static bool LoadedFromReleasedFormat { get; private set; }

    public static void Clear()
    {
        // A write like any other: what was read from the grid before is not there now (CellsRead).
        RoadNetworkGenerator.IslandNetworkChanged();
        m_roadCacheLock.EnterWriteLock();
        try
        {
            LoadedFromReleasedFormat = false;
            m_roadPoints.Clear();
            s_appendParents.Clear();
            s_appendReach.Clear();
            s_appendCells.Clear();
            ForgetChanged();
            s_revertAdditions.Clear();
            m_initialized = false;
            m_storedPointRecords = 0;
            lock (m_recordGate) Junctions.Clear();
            ClearLaid();
            s_cellsWithRoads = 0;
            s_stagedLength.Clear();
            s_folded.Clear();
            s_narrowestFiled = float.PositiveInfinity;
            s_widestFit = 0f;
            m_committedPathLength = 0f;
            RoadNetworkVersion = 0;
        }
        finally
        {
            m_roadCacheLock.ExitWriteLock();
        }
        ForgetSaved();
    }

    /// <summary>
    /// A road decided but not yet stored: every dense point and the height it
    /// will carry, already ramped, already inside the grade cap.
    ///
    /// Planning and storing are apart because a road can be refused, and a
    /// caller that lays one road in several pieces - the land either side of
    /// a river crossing, say - has to know that every piece is buildable
    /// before it stores the first. Half a road in the grid is worse than none:
    /// it is a paved stretch that stops in open ground.
    /// </summary>
    public sealed class PlannedPath
    {
        public readonly List<Vector2> Points;
        public readonly List<float> Heights;
        public readonly float Width;
        /// <summary>Per-point widths where a tight switchback narrowed the
        /// road; null when every point is <see cref="Width"/>.</summary>
        public List<float>? Widths;
        public readonly float TotalLength;
        public readonly bool FollowTerrain;
        /// <summary>Where it took the height of a road already laid (<see cref="HoldToNetwork"/>).</summary>
        public List<Junction>? Junctions;
        /// <summary>Per point, whether it is stored unpainted (<see cref="RoadPoint.unpainted"/>); null when every point
        /// is painted.</summary>
        public List<bool>? Unpainted;
        /// <summary>A staircase's start pad's points a walked piece of it stands over (RoadEndRing.Pad.UnderAPiece, the pad's own
        /// lattice test): walked on the piece, not on the ground; null for every other path.</summary>
        internal List<bool>? UnderAWalkedPiece;
        /// <summary>A junction's fill (RoadJunctionFillet.For): the road end it serves and its corners, each with the two road lines
        /// its arc is rounded onto (RoadJunctionFillet.Shape); null for every other path.</summary>
        internal RoadJunctionFillet.Shape? Fillet;
        /// <summary>Every point a mound's (<see cref="RoadPoint.mound"/>, StructureGround.Mound.Plan): stored as ground, not
        /// road.</summary>
        public bool Mound;
        /// <summary>Its start, or its end, is held at a location's ground and ends on a level landing
        /// (<see cref="LocationEnds"/>, RoadPitches.ApplyJunctionLanding).</summary>
        public bool LocationLandingStart, LocationLandingEnd;
        /// <summary>The staircase its start, or its end, was planned to meet, and whether that is the staircase's To end
        /// (RoadNetworkGenerator.PlanPieces: a road's own staircase; RoadNetworkGenerator.PlanEntryFrom:
        /// an entry laid from the road's end); kept by <see cref="Slice"/> only where that end is kept. The
        /// one record of which road meets a staircase's end (StairRun.FromRoad, StairRun.ToRoad, which keep and save that road's
        /// points: StairRoad). Generation only.</summary>
        internal (RoadStairSpan Stair, bool AtTo)? StairAtStart, StairAtEnd;
        /// <summary>The crossing its start was planned on from, and its end planned to (RoadNetworkGenerator.PlanPieces: the
        /// structure's or ford's end it meets there; a ford's own waded or raised stretch both); kept by <see cref="Slice"/> only
        /// where that end is kept. Where a road is planned again from its last structure on (RoadNetworkGenerator.PlanWayIn), its
        /// pieces up to that structure are told from those after it by these. Generation only.</summary>
        internal RoadCrossing? CrossingAtStart, CrossingAtEnd;
        /// <summary>What its profile was limited under (RoadPitches.AcceptLanding), per point: the schedule it was accepted
        /// on, each edge's limit (its turn landings, its pitches and eases, the landings at the ends it lands; null: the cap on
        /// every edge), and the points held at another road's or a structure's height (null: none); and the ends it lands on.
        /// Kept by <see cref="Slice"/> (an end's landing only where that end is kept); a landing laid at its end once it is
        /// planned (RoadPitches.LandEnd) is judged on these, never on its slopes, keeps the schedule with only its own landing
        /// added, and is kept on them with the heights it leaves. Generation only.</summary>
        internal List<float>? Grades;
        internal List<bool>? Held;
        internal (bool start, bool end) Landed;
        /// <summary>The locations it was planned between (PlanRoadPath's locations): what its points are stored into (<see cref="AddPlan"/>, <see cref="RoadPoint.location"/>). Kept by
        /// <see cref="Slice"/>. Default: none.</summary>
        internal RoadLocationProtection.Targets Locations;
        /// <summary>The waypoints the bend owner (RoadSwitchbacks.Shape) rounded it from, after the pull, the sway and the snap:
        /// what a road's line shaped once across its pieces joins (RoadNetworkGenerator.PlanPieces). Not kept by
        /// <see cref="Slice"/>. Generation only.</summary>
        internal List<Vector2>? ShapedFrom;

        internal PlannedPath(List<Vector2> points, List<float> heights,
            float width, float totalLength, bool followTerrain)
        {
            Points = points; Heights = heights;
            Width = width; TotalLength = totalLength; FollowTerrain = followTerrain;
        }

        /// <summary>The road's width at point <paramref name="i"/>: its own where a switchback's turn set one
        /// (<see cref="Widths"/>), else <see cref="Width"/>. What it is stored at (<see cref="AddPlan"/>) and its earthwork is
        /// measured across (RoadNetworkGenerator.EarthworkAcross).</summary>
        internal float WidthAt(int i) => Widths != null && i < Widths.Count ? Widths[i] : Width;

        /// <summary>Its points <paramref name="from"/> to <paramref name="to"/> (inclusive) as a piece of their own: what a road
        /// keeps of a piece where it rides another road (RoadRide.Own). Its junctions stay with the piece they lie on.</summary>
        internal PlannedPath Slice(int from, int to)
        {
            int n = to - from + 1;
            float length = 0f;
            for (int i = from + 1; i <= to; i++) length += Vector2.Distance(Points[i - 1], Points[i]);
            var slice = new PlannedPath(Points.GetRange(from, n), Heights.GetRange(from, n),
                Width, length, FollowTerrain)
            {
                Widths = Widths != null && Widths.Count == Points.Count ? Widths.GetRange(from, n) : Widths,
                Unpainted = Unpainted != null && Unpainted.Count == Points.Count ? Unpainted.GetRange(from, n) : null,
                Mound = Mound,
                LocationLandingStart = LocationLandingStart && from == 0, LocationLandingEnd = LocationLandingEnd && to == Points.Count - 1,
                StairAtStart = from == 0 ? StairAtStart : null, StairAtEnd = to == Points.Count - 1 ? StairAtEnd : null,
                CrossingAtStart = from == 0 ? CrossingAtStart : null, CrossingAtEnd = to == Points.Count - 1 ? CrossingAtEnd : null,
                Grades = Range(Grades, from, n), Held = Range(Held, from, n),
                Landed = (Landed.start && from == 0, Landed.end && to == Points.Count - 1),
                Locations = Locations,
            };
            slice.Junctions = Junction.On(Junctions, at => slice.Points.Exists(q => (q - at).sqrMagnitude < 1f));
            return slice;
        }

        /// <summary>It run the other way: every per-point list reversed, its per-edge limits (<see cref="Grades"/>: entry i the edge
        /// from point i - 1 to point i, RoadGrade.EdgeLimit) reversed edge for edge, its two ends' marks swapped, and its junctions'
        /// "start" and "end" swapped. What a judge that reads a road's pieces as one line in travel order reads a piece that runs
        /// toward the road's start as (RoadNetworkGenerator.InTravelOrder).</summary>
        internal PlannedPath Reversed()
        {
            static List<T>? Back<T>(List<T>? list) { if (list == null) return null; var r = new List<T>(list); r.Reverse(); return r; }
            static List<float>? EdgesBack(List<float>? edges)
            {
                if (edges == null) return null;
                int n = edges.Count;
                var r = new List<float>(n);
                if (n > 0) r.Add(edges[0]);
                for (int j = 1; j < n; j++) r.Add(edges[n - j]);
                return r;
            }
            return new PlannedPath(Back(Points)!, Back(Heights)!, Width, TotalLength, FollowTerrain)
            {
                Widths = Back(Widths), Junctions = Junctions?.ConvertAll(j => j.Reversed()), Unpainted = Back(Unpainted),
                Mound = Mound,
                LocationLandingStart = LocationLandingEnd, LocationLandingEnd = LocationLandingStart,
                StairAtStart = StairAtEnd, StairAtEnd = StairAtStart,
                CrossingAtStart = CrossingAtEnd, CrossingAtEnd = CrossingAtStart,
                Grades = EdgesBack(Grades), Held = Back(Held), Landed = (Landed.end, Landed.start),
                Locations = new RoadLocationProtection.Targets(Locations.End, Locations.Start, Locations.Into),
            };
        }

        /// <summary>A copy of it, every field its own (its lists copied, what they hold shared: values, and the staircases its
        /// ends meet): what a remembered piece hands out (RoadSpatialGrid.RemembersPlans), so no caller edits another's.</summary>
        internal PlannedPath Copy() =>
            new(new List<Vector2>(Points), new List<float>(Heights), Width, TotalLength, FollowTerrain)
            {
                Widths = Widths == null ? null : new List<float>(Widths),
                Junctions = Junctions == null ? null : new List<Junction>(Junctions),
                Unpainted = Unpainted == null ? null : new List<bool>(Unpainted),
                Mound = Mound,
                LocationLandingStart = LocationLandingStart, LocationLandingEnd = LocationLandingEnd,
                StairAtStart = StairAtStart, StairAtEnd = StairAtEnd,
                CrossingAtStart = CrossingAtStart, CrossingAtEnd = CrossingAtEnd,
                Grades = Grades == null ? null : new List<float>(Grades),
                Held = Held == null ? null : new List<bool>(Held),
                Landed = Landed,
                Locations = Locations,
                ShapedFrom = ShapedFrom == null ? null : new List<Vector2>(ShapedFrom),
            };

        /// <summary><paramref name="count"/> of a per-point list from <paramref name="from"/>, or null where it is not one
        /// entry a point.</summary>
        internal List<T>? Range<T>(List<T>? list, int from, int count) =>
            list != null && list.Count == Points.Count ? list.GetRange(from, count) : null;
    }

    /// <summary>Why the last PlanRoadPath on this thread returned null. The
    /// generation summary counts these, so "could not be built" says which
    /// rule refused.</summary>
    [System.ThreadStatic] public static string? LastRefusal;
    /// <summary>Structured refusal kind matching <see cref="LastRefusal"/> on this thread.</summary>
    [System.ThreadStatic] internal static PlannerRefusalKind LastRefusalKind;

    internal static void SetRefusal(string? reason, PlannerRefusalKind kind)
    {
        LastRefusal = reason;
        LastRefusalKind = kind;
    }

    /// <summary>
    /// Metres the road's heights are smoothed over. The road follows the
    /// ground: averaged over a long window every hollow shorter than it was
    /// filled and every bump cut (11.7 % of a measured network stood over 1 m
    /// off the ground at 41 m). At 9 m the road keeps the hill's own shape,
    /// short dips included, and the grade limiter only moves ground where the
    /// rules require; the pitches put their eases on the flattest natural
    /// ground.
    /// </summary>
    internal const int SmoothWindow = 9;
    /// <summary>The smoothing window in points; without RoadRules.FollowGround, the long window the road always had.</summary>
    internal static int SmoothingWindow(float width, RoadRules rules) =>
        rules.FollowGround ? Mathf.Max(1, Mathf.RoundToInt(SmoothWindow / Mathf.Max(0.25f, width / 4f)) | 1) : RoadConstants.HeightSmoothingWindow;

    /// <summary>
    /// Work out what a road would be, without storing any of it.
    ///
    /// startGround and endGround are the heights the road has to MEET at its
    /// two ends - the ground a location stands on - where those are known.
    /// Without them each end meets the natural terrain under it.
    ///
    /// followTerrain: paint only; every point keeps the raw terrain height and
    /// the terrain is not leveled toward it at all (a WADED ford). Such a road
    /// is the ground, so there is nothing for the grade cap to hold: it is the
    /// water's bed, and it is crossed, not climbed.
    /// minHeight: no stored point below it (a RAISED ford's surface).
    ///
    /// Returns null when the profile cannot be built inside the grade cap:
    /// the two ends are further apart in height than the cap allows over the
    /// length between them. That is a road too steep to walk, and the
    /// caller's business is to drop it, not to lay it anyway.
    /// </summary>
    public static PlannedPath? PlanRoadPath(List<Vector2> path, float width, WorldGenerator worldGen, RoadRules rules,
        float? startGround = null, float? endGround = null,
        bool followTerrain = false, float minHeight = float.NegativeInfinity,
        System.Func<Vector2, float>? terrainHeight = null, RoadLocationProtection.Targets locations = default) =>
        PlanRoadPath(path, width, worldGen, rules, startGround, endGround, followTerrain, minHeight, terrainHeight, checkLocations: true, locations);

    // Approach selection must be able to score an old route that grazes a
    // location, or it stops before looking for a safe replacement. This profile
    // is comparison-only; the chosen candidate still uses PlanRoadPath.
    internal static PlannedPath? PlanComparisonProfile(List<Vector2> path, float width, WorldGenerator worldGen, RoadRules rules,
        float? startGround, float? endGround, System.Func<Vector2, float> terrainHeight, RoadLocationProtection.Targets locations) =>
        PlanRoadPath(path, width, worldGen, rules, startGround, endGround, false, float.NegativeInfinity, terrainHeight, checkLocations: false, locations);

    /// <summary>A road's end carried on to a flatless Location's edge (RoadNetworkGenerator.CarryOnToEdges): every rule of a
    /// road but the location clearance, its line into its own Location only. Its end at the edge is held at
    /// the location's ground and ends on a level landing (<see cref="LocationEnds"/>). Its heights stand no lower than the floor every
    /// road on land is built up to (RoadWater.DryFloor, RoadWater.AtLeastDryFloor), as a road's land pieces do: over
    /// ground under it, it is fill (RoadWater.BuiltDryOrFilled judges it), never a wade.</summary>
    internal static PlannedPath? PlanLocationEntry(List<Vector2> path, float width, WorldGenerator worldGen, RoadRules rules,
        float startGround, float endGround, System.Func<Vector2, float> terrainHeight, RoadLocationProtection.Targets locations)
    {
        var was = LocationEnds;
        LocationEnds = (false, true);
        try { return PlanRoadPath(path, width, worldGen, rules, startGround, endGround, false, RoadWater.DryFloor, terrainHeight, checkLocations: false, locations); }
        finally { LocationEnds = was; }
    }

    /// <summary>The ends of the road being planned on this thread that are held at a location's ground (its start, its end):
    /// the road's own ends at a location (RoadNetworkGenerator.PlanPieces, from ApproachGround) and the landing end of the
    /// road carried on to a flatless Location's edge (<see cref="PlanLocationEntry"/>). Such an end, where its ground is given, ends on the
    /// level landing a join ends on (RoadPitches.ApplyJunctionLanding), which the pitches treat as a rest; where the climb
    /// then has too little room the road is refused (RoadGrade.Limit).</summary>
    [System.ThreadStatic] internal static (bool start, bool end) LocationEnds;
    /// <summary>The ends of the road being planned on this thread where a staircase starts (its start, its end): a
    /// staircase's foot the road is held at (RoadNetworkGenerator.PlanPieces). A foot held at its height ends on the level landing a join ends on
    /// (RoadPitches.ApplyJunctionLanding): a road's last 8 m at a pitch's grade ran into a staircase's foot. Where that landing
    /// does not fit, the road is refused (RoadPitches.Landing.NoFootLanding). So does the road's end where it starts again at a
    /// staircase's top it lays (its pad is level at the top's height, RoadEndRing.PadUnder). And no tight switchback narrows the road into either (RoadSwitchbacks.Shape).</summary>
    [System.ThreadStatic] internal static (bool start, bool end) StairStarts;
    /// <summary>The ends of the road being planned on this thread held at a structure's end, past its levelled stretch (its
    /// start, its end; RoadNetworkGenerator.PlanPieces): the road climbs out of such an end at the grade cap
    /// (<see cref="RoadEndpointRamp.BaseHeightAtCap"/>), as the end's landing was judged (RoadStairRuns.Land, StructureEnds'
    /// gates), not over the ramp's whole length.</summary>
    [System.ThreadStatic] internal static (bool start, bool end) StructureEndsHeld;
    /// <summary>The floor of the raised ford whose piece is being planned on this thread (RoadNetworkGenerator.PlanPieces); null for
    /// any other piece. A raised ford stands in its pool by design, so its arcs are judged by the raise's own rule (the one fill
    /// over water rule, RoadWater.BuiltDryOrFilled, at this floor within the earthwork cap), not as dry land's.</summary>
    [System.ThreadStatic] internal static float? RaisedFordFloor;

    /// <summary>The planners' search ground: the caller's ground where it gave one, else the procedural search samples
    /// (NaturalGround.ForSearch), never authored Location ground. The one read for a plan's trial profiles, its sway, and the
    /// shaping of a run of meeting pieces (RoadNetworkGenerator.RoundSeams), so every shaping of one line reads one ground.</summary>
    internal static float SearchGround(Vector2 q, System.Func<Vector2, float>? terrainHeight, WorldGenerator worldGen) =>
        terrainHeight != null ? terrainHeight(q) : NaturalGround.ForSearch(q.x, q.y, worldGen);
    /// <summary>Why a road is refused where the level landing at a staircase's foot, or at a top it starts again from, has no
    /// room within the grade cap (RoadPitches.Landing.NoFootLanding): a road never runs its own grade into a staircase's end
    /// (BRIEF-RULES 17).</summary>
    internal const string NoFootLandingRefusal = "grade: no room for a staircase foot's level landing within the cap";
    /// <summary>Why a road is refused where a climb cannot keep its rests within the grade cap (RoadPitches.PlacePitches): the
    /// road is not built.</summary>
    internal const string TooSteepForRestsRefusal = "grade: a climb too steep for its rests within the cap";
    private static int s_locationLandingsStored;
    internal static void ResetLocationLandings() => s_locationLandingsStored = 0;

    internal static PlannedPath? PlanRoadPathFresh(List<Vector2> path, float width, WorldGenerator worldGen, RoadRules rules,
        float? startGround, float? endGround, bool followTerrain, float minHeight,
        System.Func<Vector2, float>? terrainHeight, bool checkLocations, RoadLocationProtection.Targets locations)
    {
        RoadWiggle.LastOutcome = RoadWiggle.Outcome.None;
        var plan = PlanRoadPathShaped(path, width, worldGen, rules, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
        if (checkLocations) plan = CheckLocationClearance(plan, path, locations);
        // What the sway did with the line this plan was shaped on (RoadWiggle.Apply), read before the plain plan is made.
        RoadWiggle.Outcome swayed = RoadWiggle.LastOutcome;
        // The sway is cosmetic: the road is planned without it too, and the
        // swayed plan is kept only if it was built and moves no more earth.
        // Where the sway left the line as it was (too short to sway, or its sway dropped to keep clear of a location: RoadWiggle.Apply
        // hands the path back untouched), the plan is the plain one: it is not planned twice.
        bool asItWas = swayed == RoadWiggle.Outcome.TooShort || swayed == RoadWiggle.Outcome.DroppedByKeepClear;
        bool sways = rules.Sway > 0f && !followTerrain && !SuppressWiggle && !ShapedBeforeCrossings && Preshaped == null;
        if (sways && asItWas)
        {
            if (plan == null) DevBuild.Count(ref SwayPlainRefusedToo);
            else if (swayed == RoadWiggle.Outcome.TooShort) DevBuild.Count(ref SwayTooShort);
            else DevBuild.Count(ref SwayDroppedByKeepClear);
        }
        else if (sways)
        {
            string? why = LastRefusal;
            PlannerRefusalKind whyKind = LastRefusalKind;
            Vector2? refusedAt = RefusedAt;
            PlannedPath? plain;
            SuppressWiggle = true;
            try
            {
                plain = PlanRoadPathShaped(path, width, worldGen, rules, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
                if (checkLocations) plain = CheckLocationClearance(plain, path, locations);
            }
            finally { SuppressWiggle = false; }
            float Ground(Vector2 q) => SearchGround(q, terrainHeight, worldGen);
            // Earth is measured as every road's earthwork is: across the width, over the ground before roads (the plan's own
            // ground where the caller gave one), the plain plan once for every swayed plan compared with it.
            System.Func<Vector2, float> earthGround = terrainHeight ?? RoadNetworkGenerator.GroundBeforeRoads(worldGen);
            RoadNetworkGenerator.Earthwork plainEarth = plain != null ? RoadWiggle.EarthOf(plain, earthGround, rules) : default;
            string? plainWhy = LastRefusal;
            PlannerRefusalKind plainWhyKind = LastRefusalKind;
            bool refused = plan == null, moreEarth = !refused && plain != null && !RoadWiggle.NoMoreEarth(plan!, plainEarth, earthGround, rules);
            // A swayed plan refused or moving more earth somewhere loses its sway only there: it is planned
            // again with the sway held round the stretch at fault (where it moved more earth, where it was
            // refused, or else over one half of it, then the other), up to HoldRounds times.
            List<Vector2>? held = null, beforeHalves = null;
            int halves = 0;
            for (int round = 0; plain != null && (refused || moreEarth) && round < RoadWiggle.HoldRounds; round++)
            {
                var next = new List<Vector2>();
                if (moreEarth)
                {
                    if (held != null) next.AddRange(held);
                    next.AddRange(RoadWiggle.MoreEarthAt(plan!, plainEarth, earthGround, rules));
                }
                else if (halves == 0 && refusedAt is Vector2 at && (held == null || !held.Contains(at)))
                {
                    if (held != null) next.AddRange(held);
                    next.Add(at);
                }
                else if (halves < 2)
                {
                    if (halves == 0) beforeHalves = held;
                    if (beforeHalves != null) next.AddRange(beforeHalves);
                    next.AddRange(RoadWiggle.HalfOf(path, second: halves == 1));
                    halves++;
                }
                else break;
                // Nothing new to hold (where the swayed plan moves more earth, none of it is deeper than the plain plan's
                // deepest): planned again it is the same sway.
                if (RoadWiggle.HoldsNothingNew(next, held)) break;
                held = next;
                PlannedPath? again;
                RoadWiggle.HeldAt = held;
                try
                {
                    again = PlanRoadPathShaped(path, width, worldGen, rules, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
                    swayed = RoadWiggle.LastOutcome;
                    refusedAt = RefusedAt;
                    if (checkLocations) { again = CheckLocationClearance(again, path, locations); if (again == null) refusedAt = RefusedAt; }
                }
                finally { RoadWiggle.HeldAt = null; }
                plan = again;
                refused = plan == null;
                moreEarth = !refused && !RoadWiggle.NoMoreEarth(plan!, plainEarth, earthGround, rules);
            }
            // Counted apart from the sway's own losses: a road refused unswayed too (the sway lost it nothing), and a line the
            // sway left as it was (too short, its sway dropped to keep clear of a location: the plan is
            // the plain one).
            if (refused && plain == null) { DevBuild.Count(ref SwayPlainRefusedToo); SetRefusal(plainWhy, plainWhyKind); }
            else if (refused) { DevBuild.Count(ref SwayRefused); plan = plain; SetRefusal(plainWhy, plainWhyKind); }
            else if (moreEarth) { DevBuild.Count(ref SwayMoreEarth); plan = plain; SetRefusal(plainWhy, plainWhyKind); }
            else if (swayed == RoadWiggle.Outcome.TooShort) { DevBuild.Count(ref SwayTooShort); SetRefusal(why, whyKind); }
            else if (swayed == RoadWiggle.Outcome.DroppedByKeepClear) { DevBuild.Count(ref SwayDroppedByKeepClear); SetRefusal(why, whyKind); }
            else if (swayed == RoadWiggle.Outcome.ResampledNothingSwayed) { DevBuild.Count(ref SwayNothingSwayed); SetRefusal(why, whyKind); }
            else
            {
                DevBuild.Count(ref SwayKept);
                if (swayed == RoadWiggle.Outcome.SwayedRoundCorner) DevBuild.Count(ref SwayKeptRoundCorner);
                if (held != null) DevBuild.Count(ref SwayKeptHeld);
                SetRefusal(why, whyKind);
                if (plain != null) CountSlopeSway(plan!.Points, plain.Points, Ground);
            }
        }
        if (plan != null) plan.Locations = locations;
        return plan;
    }

    private static PlannedPath? CheckLocationClearance(PlannedPath? plan, List<Vector2> input, RoadLocationProtection.Targets locations)
    {
        if (plan == null) return null;
        // Preserve legitimate trimmed arrivals at their location's clearance
        // edge. Only the input endpoints, at the locations they were planned
        // to (locations), can grant that margin allowance: snapping must not
        // turn a third location into an exempt destination.
        Vector2 start = input[0], end = input[input.Count - 1];
        for (int i = 1; i < plan.Points.Count; i++)
        {
            float width = plan.Widths != null ? Mathf.Max(plan.Widths[i - 1], plan.Widths[i]) : plan.Width;
            // The same owner and width every shaping step asked (RoadLocationProtection.BlocksRoad), with the location it hit.
            if (RoadLocationProtection.BlocksFinalSegment(plan.Points[i - 1], plan.Points[i], RoadLocationProtection.Clearance(width), start, end, locations, out var hit))
            {
                SetRefusal("final road crosses a protected location", PlannerRefusalKind.ProtectedLandmark);
                RefusedAt = (plan.Points[i - 1] + plan.Points[i]) * 0.5f;
                DevBuild.Say(System.FormattableString.Invariant(
                    $"POI clearance refused trial: segment=({plan.Points[i - 1].x:F2},{plan.Points[i - 1].y:F2})->({plan.Points[i].x:F2},{plan.Points[i].y:F2}); {(hit.HasValue ? System.FormattableString.Invariant($"location=({hit.Value.Centre.x:F2},{hit.Value.Centre.y:F2}) radius={hit.Value.Radius:F2}") : "location=index unavailable")}; width={width:F2}; input=({start.x:F2},{start.y:F2})->({end.x:F2},{end.y:F2}). Trial refusal, not necessarily a lost road."));
                return null;
            }
        }
        return plan;
    }

    [System.ThreadStatic] internal static bool SuppressWiggle;
    /// <summary>The road being planned, on this thread, is a searched road whose line was pulled and swayed before its crossings
    /// were found (RoadNetworkGenerator.PlanCandidate, a road through standing water): its pieces are planned on that line, not
    /// shaped again.</summary>
    [System.ThreadStatic] internal static bool ShapedBeforeCrossings;

    /// <summary>A piece's line as the bend owner (RoadSwitchbacks.Shape) rounded it with the pieces either side of it, as one
    /// line (RoadNetworkGenerator.PlanPieces, a road's line shaped once across its seams): its dense points, which of them lie on
    /// a turn's landing and on a curve, its per-point widths (a tight switchback's) and whether tight switchbacks were shaped.
    /// The piece is planned on it as it stands: neither pulled, swayed, snapped nor shaped again.</summary>
    internal sealed class ShapedLine
    {
        internal List<Vector2> Points = new();
        internal List<bool>? Landings, Curve;
        internal List<float>? Widths;
        internal bool Tight;
    }
    /// <summary>The piece being planned on this thread was shaped with its neighbours (<see cref="ShapedLine"/>); null otherwise.</summary>
    [System.ThreadStatic] internal static ShapedLine? Preshaped;

    /// <summary>
    /// A road's line shaped before it is planned: pulled straight where the search's grid staircased it
    /// (<see cref="RoadPathPull.Pull"/>), then swayed (<see cref="RoadWiggle.Apply"/>, with <paramref name="sway"/>), each
    /// waypoint in <paramref name="held"/> kept where it is and never pulled past, nor one snapped onto a road. The one owner of
    /// shaping a road's line: a piece as it is planned, and a searched road through standing water before its crossings are
    /// found.
    /// </summary>
    private static bool IsHeldPoint(List<Vector2>? held, Vector2 p)
    {
        if (held == null) return false;
        for (int i = 0; i < held.Count; i++)
            if ((held[i] - p).sqrMagnitude < 0.25f) return true;
        return false;
    }

    private static bool AnyHeldPoint(List<Vector2> path, List<Vector2>? held)
    {
        if (held == null || held.Count == 0) return false;
        for (int i = 0; i < path.Count; i++)
            if (IsHeldPoint(held, path[i])) return true;
        return false;
    }

    internal static List<Vector2> PullAndSway(List<Vector2> path, float width, WorldGenerator worldGen, RoadRules rules, System.Func<Vector2, float> ground,
        List<Vector2>? held, RoadLocationProtection.Targets locations, bool sway)
    {
        bool Held(Vector2 p) => IsHeldPoint(held, p);
        bool holds = AnyHeldPoint(path, held);
        if (rules.Pull)
            path = RoadPathPull.Pull(path, width, ground, p => !RoadWater.BuiltDry(worldGen, p, rules), RoadGrade.Configured + RoadConstants.SearchGradeMargin, rules.PullTolerance,
            anchor: rules.RoadSnap > 0f ? p => TryGetRoadWithin(p, 0.5f, out _) || Held(p)
                : holds ? Held : (System.Func<Vector2, bool>?)null, locations: locations);
        // A held waypoint stays where it is through the sway's resampling, the sway held round it (a piece meeting a
        // structure's end sways everywhere else: unswayed, a road from a crossing ran dead straight for its whole piece).
        if (sway && rules.Sway > 0f)
            path = RoadWiggle.Apply(path, ground, p => !RoadWater.BuiltDry(worldGen, p, rules), p => RoadBiome.At(worldGen, p), width, rules.Sway,
                p => TryGetRoadWithin(p, RoadBeside.CorridorDistance(width), out _), holds ? path.FindAll(Held) : null, locations);
        return path;
    }

    /// <summary>Slope-sway metric per generation: kept swayed plans with some steep stretch
    /// where the road still leaves its plain line, and the metres of those stretches (ground
    /// grade over <see cref="RoadWiggle.Flat"/>, more than 1 m from the plain line), by grade
    /// band: 0.12-0.20, 0.20-0.28, over 0.28.</summary>
    internal static int SlopeSwayPlans;
    internal static readonly long[] SlopeSwayMillimetres = new long[3];

    static partial void CountSlopeSway(IList<Vector2> swayed, IList<Vector2> plain, System.Func<Vector2, float> ground);
    /// <summary>Waypoints the road being planned must keep where they are, on this thread: the foot of a structure's end
    /// stairs and its apron (RoadNetworkGenerator.PlanPieces, StructureEnds.MeetEnds), which the pull would
    /// otherwise skip and the sway's resampling cut past, leaving the foot off the road. The sway keeps them where they
    /// are and is held round them (RoadWiggle.Apply).</summary>
    [System.ThreadStatic] internal static List<Vector2>? HeldPoints;
    /// <summary>A road end at a structure's end, on this thread (StructureEnds, the one owner of how a structure meets the
    /// road), at the height the end rule landed it (StructureEnds.MeetEnds): a piece of road ending within half a metre of one
    /// is landed on it by the road-end landing owner (<see cref="RoadPitches.AcceptLanding"/> / <see cref="RoadPitches.LandEnd"/>,
    /// <see cref="LandedOn"/>): its JoinOverlap flat and the road from its meeting point landed at 5 % over
    /// <see cref="RoadRules.JunctionLanding"/>.</summary>
    [System.ThreadStatic] internal static List<(Vector2 at, float height)>? LevelledEnds;
    /// <summary>The JoinOverlap under each structure's joining piece (<see cref="StructureEnds.End.Overlap"/>) for the ends in
    /// <see cref="LevelledEnds"/>: kept flat at the committed landing height, with the road's landing (<see cref="RoadPitches.LandEnd"/>)
    /// beginning at its outer edge (the meeting point). Null when none has overlap.</summary>
    [System.ThreadStatic] internal static List<(Vector2 at, float overlap)>? LevelledOverlaps;
    /// <summary>The refusal of a piece whose levelled stretch to a structure's end reaches its other end, held at another
    /// height (<see cref="LevelledEnds"/>).</summary>
    internal const string LevelledOverHeldEnd = "a structure's levelled end reaches a held end at another height";
    /// <summary>Why a road is refused whose structure's levelled end lies on another road it is held to, more than a step off
    /// that road's surface (PlanRoadPathCore).</summary>
    internal const string LevelledOnARoadRefusal = "a structure's levelled end lies on another road at another height";
    /// <summary>Sway outcomes per planned road piece this generation (candidates included):
    /// kept (of them, kept with the sway held round the stretches at fault), dropped because the swayed
    /// plan was refused, dropped for moving more earth.</summary>
    internal static int SwayKept, SwayRefused, SwayMoreEarth, SwayKeptHeld;
    /// <summary>Planned road pieces counted apart from the sway's own losses above: refused unswayed too
    /// (<see cref="SwayPlainRefusedToo"/>: the sway lost nothing), and those whose line the sway left as it was
    /// (RoadWiggle.Outcome): too short to sway (<see cref="SwayTooShort"/>), its sway dropped to keep it clear of a location
    /// (<see cref="SwayDroppedByKeepClear"/>). Of the kept, those whose sway is held round a corner of the line a resampled leg
    /// cut into a location's clearance (<see cref="SwayKeptRoundCorner"/>). A line with no point that may sway, resampled with nothing
    /// swayed, is counted apart too (<see cref="SwayNothingSwayed"/>), never as a kept sway.</summary>
    internal static int SwayPlainRefusedToo, SwayTooShort, SwayDroppedByKeepClear, SwayKeptRoundCorner, SwayNothingSwayed;
    /// <summary>Where the last plan on this thread was refused, where the check that refused it says: a protected
    /// location's clearance or a switchback's turns. Null otherwise.</summary>
    [System.ThreadStatic] internal static Vector2? RefusedAt;
    /// <summary>Where the last plan on this thread was refused, said to an operator (a manual road's refusal, ManualRoads): its
    /// <see cref="RefusedAt"/> where the check that refused it says, else the middle of the refused piece (a refusal no retry
    /// reads a point of, such as <see cref="LevelledOverHeldEnd"/>). Read only for the message; never by a retry.</summary>
    internal static Vector2? SaidAt => RefusedAt ?? t_refusedPiece;
    [System.ThreadStatic] private static Vector2? t_refusedPiece;

    /// <summary>How a planned road's bends were rounded where its full arcs were refused: with the least arcs
    /// (<see cref="RoadSwitchbacks.LeastBends"/>) or not at all; per refusal of the full arcs. Trial plans included.</summary>
    internal enum BendStage { Least, Corners }
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<(BendStage, string), int> BendFallbacks = new();
    [System.Diagnostics.Conditional(DevBuild.Symbol)]
    private static void Shaped(BendStage stage, string? refusedFor) => DevBuild.Tally(BendFallbacks, (stage, refusedFor ?? "other"));

    /// <summary>The ends of a piece of <paramref name="points"/> that are landed on a structure's end (<see cref="LevelledEnds"/>),
    /// each whether at its start, at the height the end rule landed it (StructureEnds.MeetEnds: its own, or a landing it shares
    /// with the next structure's end via StructureEnds.Share or with a held road end via StructureEnds.SharedHeldLanding): the one
    /// reading of them, for the landing and for putting it back once the grade is limited, so both hold the same height. Two ends
    /// that cannot both be met are refused (<see cref="LevelledOverHeld"/>).</summary>
    private static List<(bool atStart, float height, float overlap)> LevelledOn(List<(Vector2 at, float height)> ends,
        List<(Vector2 at, float overlap)>? overlaps, List<Vector2> points)
    {
        float OverlapAt(Vector2 at)
        {
            if (overlaps == null) return 0f;
            foreach (var (p, ov) in overlaps) if ((p - at).sqrMagnitude < 0.25f) return ov;
            return 0f;
        }
        var on = new List<(bool atStart, float height, float overlap)>();
        foreach (var (at, height) in ends)
        {
            bool atStart = (points[0] - at).sqrMagnitude < 0.25f, atEnd = (points[points.Count - 1] - at).sqrMagnitude < 0.25f;
            if (atStart || atEnd) on.Add((atStart, height, OverlapAt(at)));
        }
        return on;
    }

    /// <summary>A piece's <paramref name="heights"/> landed back onto a structure's end at its start or its end (<see cref="LevelledEnds"/>)
    /// by the road-end landing owner (<see cref="RoadPitches.LandEnd"/>, as the end rule landed it, StructureEnds.Lands),
    /// keeping the piece's pitch/rest schedule, its JoinOverlap flat and its other held points.</summary>
    private static bool LandedOn(List<Vector2> points, List<float> heights, float[] along, float total, bool atStart, float overlap, RoadRules rules,
        ref float[]? edgeGrades, ref (bool start, bool end) landedEnds, bool[]? heldPoints, bool[]? shared = null)
    {
        bool[]? held = null;
        if (heldPoints != null || overlap > 0.01f)
        {
            held = heldPoints != null ? (bool[])heldPoints.Clone() : new bool[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                float fromEnd = atStart ? along[i] : total - along[i];
                if (fromEnd <= overlap + 1e-3f) held[i] = true;
            }
            held[atStart ? 0 : points.Count - 1] = false;
        }
        if (!RoadPitches.LandEnd(rules, points, heights, atStart, !atStart, RoadGrade.Configured, null,
                out List<float>? kept, out var keptEnds, edgeGrades, held, default, placed: true,
                startFrom: atStart ? overlap : 0f, endFrom: atStart ? 0f : overlap,
                landingLength: RoadPitches.StructureLanding(rules), shared: shared))
            return false;
        if (kept != null) edgeGrades = kept.ToArray();
        landedEnds = (landedEnds.start || keptEnds.start, landedEnds.end || keptEnds.end);
        return true;
    }

    /// <summary>Whether the landed stretches of a piece's structure ends (<see cref="LevelledOn"/>) cannot meet a held end
    /// within the landing grade (RoadPitches.JunctionLandingGrade) nor within a walker's step (StairLayout.Walkable): the two
    /// cannot both be met, and the piece is refused.</summary>
    private static bool LevelledOverHeld(List<(bool atStart, float height, float overlap)> on, float total, float? startGround, float? endGround, float minHeight, RoadRules rules)
    {
        float stretch = RoadPitches.StructureLanding(rules);
        if (stretch <= 0f) return false;
        int s = on.FindIndex(x => x.atStart), e = on.FindIndex(x => !x.atStart);
        if (s >= 0 && e >= 0)
        {
            float ov = on[s].overlap + on[e].overlap;
            float beyond = Mathf.Max(0f, total - ov);
            if (total <= ov + 2f * stretch + 1e-3f)
                return FloatBits.Abs(on[s].height - on[e].height) > beyond * RoadPitches.JunctionLandingGrade + 1e-3f
                    && !StairLayout.Walkable(on[s].height, on[e].height);
        }
        foreach (var (atStart, height, overlap) in on)
        {
            float beyond = Mathf.Max(0f, total - overlap);
            if (total <= overlap + stretch + 1e-3f && (atStart ? endGround : startGround) is float other
                && FloatBits.Abs(other - Mathf.Max(height, minHeight)) > beyond * RoadPitches.JunctionLandingGrade + 1e-3f
                && !StairLayout.Walkable(other, Mathf.Max(height, minHeight)))
                return true;
        }
        return false;
    }

    /// <summary>How near a road already laid a planned road's end is joined to it, its end aimed at that road's height
    /// (RoadRules.JunctionMatch).</summary>
    internal static float JoinReach(float width) => width * 0.75f;

    /// <summary>
    /// The height a road planned along <paramref name="path"/> from <paramref name="startGround"/> stores at its first point,
    /// where nothing but that value decides it: no road already laid within <see cref="RoadProfile.Footprint(float)"/> of it (so it is neither
    /// joined, <see cref="JoinReach"/>, nor held to one), and no structure's end levelled (<see cref="LevelledEnds"/>), no
    /// waypoint held (<see cref="HeldPoints"/>) and no location's landing (<see cref="LocationEnds"/>) on this thread. Every
    /// shaping step keeps the first point where it is, and the grade limiter holds its height. Null where any of them could
    /// move it.
    /// </summary>
    internal static float? FirstHeight(List<Vector2> path, float width, float startGround)
    {
        if (path.Count < 2 || LevelledEnds != null || HeldPoints != null || LocationEnds != default) return null;
        if (m_initialized && TryGetRoadHeightWithin(path[0], RoadProfile.Footprint(width), out _)) return null;
        return startGround;
    }

    private static PlannedPath? PlanRoadPathShaped(List<Vector2> path, float width, WorldGenerator worldGen, RoadRules rules,
        float? startGround, float? endGround, bool followTerrain, float minHeight,
        System.Func<Vector2, float>? terrainHeight, RoadLocationProtection.Targets locations)
    {
        // A tight staircase switchback that cannot keep its legs off each
        // other's surface falls back to the ordinary turn, so the road is
        // not lost to the tighter geometry.
        bool tight = rules.TightSwitchbacks && !followTerrain;
        RoadSwitchbacks.LastFilleted = 0;
        var plan = PlanRoadPathCore(path, width, worldGen, rules, tight, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
        // A piece shaped with its neighbours is planned on that line once: its stages are the whole line's (PlanPieces).
        if (Preshaped != null) return plan;
        if (plan == null && tight && LastRefusal == SwitchbackRefusal.LegsTooClose)
            plan = PlanRoadPathCore(path, width, worldGen, rules, false, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
        // A minimum-radius fillet is cosmetic too: a road it fails keeps its ordinary bend arcs before it loses them all.
        if (plan == null && RoadSwitchbacks.LastFilleted > 0)
        {
            RoadSwitchbacks.SuppressFillets = true;
            try
            {
                plan = PlanRoadPathCore(path, width, worldGen, rules, tight, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
                if (plan == null && tight && LastRefusal == SwitchbackRefusal.LegsTooClose)
                    plan = PlanRoadPathCore(path, width, worldGen, rules, false, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
            }
            finally { RoadSwitchbacks.SuppressFillets = false; }
        }
        // Rounded bends are cosmetic: a road whose arcs fail a water, location or
        // turn-room check keeps its corners rather than being lost -- after
        // first trying the least arcs, which leave its corners by centimetres. A waded ford's bed is shaped with no
        // switchbacks (below), so it has none to give up here.
        if (plan == null && rules.SwitchbackFallback && !followTerrain &&
            (LastRefusal == SwitchbackRefusal.CurveInWater || LastRefusal == SwitchbackRefusal.CurveCrossesLocation))
        {
            // No switchback either: an arc rounding the same U fails the same water check.
            string why = LastRefusal;
            PlannerRefusalKind whyKind = LastRefusalKind;
            RoadSwitchbacks.SuppressSwitchbacks = true;
            try
            {
                foreach (bool corners in new[] { false, true })
                {
                    if (!corners && !(rules.BendRadius > 0f)) continue;
                    RoadSwitchbacks.SuppressBends = corners;
                    RoadSwitchbacks.LeastBends = !corners;
                    plan = PlanRoadPathCore(path, width, worldGen, rules, false, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
                    if (plan != null && !RoadSwitchbacks.Separated(plan.Points, plan.Heights, width))
                    { plan = null; SetRefusal(why, whyKind); }
                    else if (plan == null) SetRefusal(why, whyKind);
                    if (plan != null) { Shaped(corners ? BendStage.Corners : BendStage.Least, why); break; }
                }
            }
            finally { RoadSwitchbacks.SuppressSwitchbacks = false; RoadSwitchbacks.SuppressBends = false; RoadSwitchbacks.LeastBends = false; }
        }
        // Refused with its arcs for any other reason (most often the profile: arcs shorten the road), the road is
        // planned with the least arcs, then with its corners.
        if (plan == null && rules.BendRadius > 0f)
        {
            string? why = LastRefusal;
            try
            {
                foreach (bool corners in new[] { false, true })
                {
                    RoadSwitchbacks.SuppressBends = corners;
                    RoadSwitchbacks.LeastBends = !corners;
                    plan = PlanRoadPathCore(path, width, worldGen, rules, tight, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
                    if (plan == null && tight && LastRefusal == SwitchbackRefusal.LegsTooClose)
                        plan = PlanRoadPathCore(path, width, worldGen, rules, false, startGround, endGround, followTerrain, minHeight, terrainHeight, locations);
                    if (plan != null) { Shaped(corners ? BendStage.Corners : BendStage.Least, why); break; }
                }
            }
            finally { RoadSwitchbacks.SuppressBends = false; RoadSwitchbacks.LeastBends = false; }
        }
        return plan;
    }

    private static PlannedPath? PlanRoadPathCore(List<Vector2> path, float width, WorldGenerator worldGen, RoadRules rules, bool tightTurns,
        float? startGround, float? endGround, bool followTerrain, float minHeight,
        System.Func<Vector2, float>? terrainHeight, RoadLocationProtection.Targets locations)
    {
        SetRefusal(null, PlannerRefusalKind.Unknown); RefusedAt = null; t_refusedPiece = null;
        if (path == null || path.Count < 2 || worldGen == null)
        { SetRefusal("no path", PlannerRefusalKind.Unknown); return null; }

        // A road joining another aims its end at the height of the road it
        // joins, not at the natural ground: blending with existing roads only
        // happens when most of the new road overlaps them, so a road joining
        // another on fill arrived metres low and the terrain blend built a
        // step between them.
        List<Junction>? junctions = null;
        bool joinedStart = false, joinedEnd = false;
        if (rules.JunctionMatch && !followTerrain && path.Count >= 2)
        {
            float reach = JoinReach(width);
            if (TryGetRoadHeightWithin(path[0], reach, out float joinStart)) { startGround = joinStart; joinedStart = true; }
            if (TryGetRoadHeightWithin(path[path.Count - 1], reach, out float joinEnd)) { endGround = joinEnd; joinedEnd = true; }
        }

        // Trial profiles share procedural samples, never authored location ground.
        float SampleTerrain(Vector2 point) => SearchGround(point, terrainHeight, worldGen);
        float segmentLength = RoadStep(width);

        float totalLength = 0f;
        for (int i = 0; i < path.Count - 1; i++)
            totalLength += Vector2.Distance(path[i], path[i + 1]);

        // A held waypoint (a viaduct's end-stair foot, HeldPoints) is never pulled past, as one snapped onto a road.
        List<Vector2>? held = HeldPoints;
        bool Held(Vector2 p) => IsHeldPoint(held, p);
        bool holds = AnyHeldPoint(path, held);
        // The ends the road is planned between: every shaping step below keeps the line clear of protected locations as the
        // final check (CheckLocationClearance) will judge it, against these ends, the locations they arrive at (locations) and the
        // road's width (RoadLocationProtection.BlocksRoad).
        Vector2 planStart = path[0], planEnd = path[path.Count - 1];
        // A searched road shaped before its crossings were found (ShapedBeforeCrossings) is not shaped again.
        ShapedLine? preshaped = Preshaped;
        if (!followTerrain && !ShapedBeforeCrossings && preshaped == null)
            path = PullAndSway(path, width, worldGen, rules, SampleTerrain, held, locations, sway: !SuppressWiggle);

        // Order: every searched road's path was snapped onto existing road
        // before anything was planned on it (RoadNetworkGenerator.PlanSearchedPath);
        // the pull above keeps every snapped waypoint; the sway leaves shared
        // road alone. A last snap, by the same owner with the structure ends
        // held, catches what the location-approach smoothing and the sway's
        // resampling moved back off (measured: 126 m of road beside another
        // without it, 52 m with it), and snaps the lines no search found (an
        // approach's candidate, a staircase's end floor).
        // A snap that would bring the line into a location's clearance is not made.
        if (!followTerrain && preshaped == null)
        {
            var snapped = RoadNetworkGenerator.SnapToNetwork(path, rules, width, holds ? Held : null, locations)!;
            if (RoadLocationProtection.FirstBlockedLeg(snapped, width, null, planStart, planEnd, locations) < 0) path = snapped;
        }

        List<Vector2>? turns = null; List<bool>? landings = null; List<float>? shapeWidths = null; List<bool>? curve = null;
        List<Vector2> shapedFrom = path;
        if (preshaped != null)
        {
            (turns, landings, curve, shapeWidths, tightTurns) = (preshaped.Points, preshaped.Landings, preshaped.Curve, preshaped.Widths, preshaped.Tight);
        }
        else
        {
            // Every piece, a waded ford's bed too, rounded by the one bend owner; the bed with no switchbacks (its heights are the
            // bed's own, it has no climb to give a landing). The fillets never drop a held waypoint, nor one on a road already
            // laid (the junction), though they round it.
            bool switchbacksWere = RoadSwitchbacks.SuppressSwitchbacks;
            if (followTerrain) RoadSwitchbacks.SuppressSwitchbacks = true;
            bool shapedOk;
            try
            {
                shapedOk = RoadSwitchbacks.Shape(path, width, out turns, out landings, rules, SampleTerrain, tight: tightTurns,
                    held: holds ? Held : null, onRoad: rules.RoadSnap > 0f ? p => TryGetRoadWithin(p, 0.5f, out _) : null,
                    stairStarts: StairStarts);
            }
            finally { RoadSwitchbacks.SuppressSwitchbacks = switchbacksWere; }
            shapeWidths = RoadSwitchbacks.LastWidths;
            curve = RoadSwitchbacks.LastCurve;
            if (!shapedOk)
            { SetRefusal(RoadSwitchbacks.LastRefusal ?? SwitchbackRefusal.NoTurningRoom, PlannerRefusalKind.TooSteep); RefusedAt = RoadSwitchbacks.LastRefusalAt; DevBuild.Say($"Road refused: {LastRefusal}"); return null; }
        }
        // A line the bend owner gave no turns for (two points, or its corners kept: RoadSwitchbacks.SuppressBends) has those
        // corners rounded through their waypoints by the same owner. That curve swings a little past the legs; where the swing
        // would take it into a Location's clearance the road keeps to the legs themselves, which the steps above kept clear.
        List<Vector2> densePoints = turns ?? RoadSwitchbacks.RoundKeptCorners(path, segmentLength);
        if (turns == null && !followTerrain && RoadLocationProtection.FirstBlockedLeg(densePoints, width, null, planStart, planEnd, locations) >= 0)
            densePoints = Densify(path, segmentLength);
        if (turns != null)
        {
            totalLength = 0f;
            // Check new curves and landings early, including their water
            // clearance. The completed buildable plan gets a separate POI
            // check on every leg, since snapping can move ordinary legs too.
            // A road rounded only for its bends checks only arcs here.
            bool hasSwitchback = landings != null && landings.Contains(true);
            bool curvesOnly = (rules.CurveChecks || !hasSwitchback) && landings != null;
            for (int i=1;i<densePoints.Count;i++)
            {
                totalLength += Vector2.Distance(densePoints[i-1],densePoints[i]);
                if (curvesOnly && !landings![i] && !landings[i-1] && !(curve != null && i < curve.Count && (curve[i] || curve[i-1]))) continue;
                // The final check's own clearance (its width and ends): a fillet into a location's clearance is refused here,
                // where the road is planned again with the least arcs or its corners (PlanRoadPathShaped), not at the end.
                float legWidth = shapeWidths != null && shapeWidths.Count == densePoints.Count ? Mathf.Max(shapeWidths[i-1],shapeWidths[i]) : width;
                if (RoadLocationProtection.BlocksRoad(densePoints[i-1],densePoints[i],legWidth,planStart,planEnd,locations))
                {
                    SetRefusal(SwitchbackRefusal.CurveCrossesLocation, PlannerRefusalKind.ProtectedLandmark);
                    return null;
                }
                // A waded ford's bed is in the water by design; a raised ford's arcs are judged by its raise (RaisedFordFloor).
                if (!followTerrain && !(RaisedFordFloor is float raised
                        ? RoadWater.BuiltDryOrFilled(worldGen, densePoints[i], raised, RoadWater.Ground(worldGen, densePoints[i]), rules.EarthworkLimit, rules)
                        : RoadWater.BuiltDry(worldGen, densePoints[i], rules)))
                {
                    SetRefusal(SwitchbackRefusal.CurveInWater, PlannerRefusalKind.WaterOrBridgeLimit);
                    return null;
                }
            }
        }
        float[]? edgeGrades = null;
        bool[]? heldPoints = null;
        (bool start, bool end) landedEnds = default;
        bool landStart = false, landEnd = false, locationStart = false, locationEnd = false;
        if (landings != null)
        {
            edgeGrades = new float[densePoints.Count];
            for(int i=0;i<edgeGrades.Length;i++) edgeGrades[i] = landings[i] || (i>0 && landings[i-1])
                ? Mathf.Min(RoadGrade.Configured,RoadSwitchbacks.EffectiveLandingGrade(rules.StairTurns)) : RoadGrade.Configured;
        }
        List<float> denseHeights = new List<float>(densePoints.Count);

        foreach (var point in densePoints)
            denseHeights.Add(SampleTerrain(point));

        // Endpoint ramps: near each end of the road the final height blends
        // from the ground the end has to meet toward the smoothed road
        // height, so roads meet locations and terrain without a smoothed ledge.
        float[] distanceFromStart = new float[densePoints.Count];
        for (int i = 1; i < densePoints.Count; i++)
            distanceFromStart[i] = distanceFromStart[i - 1] + Vector2.Distance(densePoints[i - 1], densePoints[i]);
        float pathTotal = densePoints.Count > 0 ? distanceFromStart[densePoints.Count - 1] : 0f;

        // A structure's end (StructureEnds): its JoinOverlap under the joining piece held flat at the committed landing height,
        // and the road from its meeting point landed by RoadPitches.AcceptLanding / RoadPitches.LandEnd (6 m at 5 % + rests).
        List<(bool atStart, float height, float overlap)>? levelledOn = null;
        bool structStart = false, structEnd = false;
        float structStartFrom = 0f, structEndFrom = 0f;
        bool[]? structHeld = null;
        if (!followTerrain && LevelledEnds is { } levelledEnds && densePoints.Count > 1)
        {
            levelledOn = LevelledOn(levelledEnds, LevelledOverlaps, densePoints);
            if (LevelledOverHeld(levelledOn, pathTotal, startGround, endGround, minHeight, rules))
            {
                SetRefusal(LevelledOverHeldEnd, PlannerRefusalKind.TooSteep);
                t_refusedPiece = densePoints[densePoints.Count / 2];
                DevBuild.Say("Road refused: a structure's levelled end reaches a held end at another height");
                return null;
            }
            foreach (var (atStart, height, overlap) in levelledOn)
            {
                if (atStart) { structStart = true; structStartFrom = Mathf.Max(structStartFrom, overlap); }
                else { structEnd = true; structEndFrom = Mathf.Max(structEndFrom, overlap); }
            }
        }

        // Points inside a structure end's JoinOverlap lie under the bridge/viaduct deck or bottom stair (often over a riverbed or
        // canyon floor) and are held at the structure's meeting height; feed that height into SmoothHeights so its one-sided
        // endpoint line fit does not drag the bank approach down toward the riverbed under the deck.
        List<float> smoothInput = denseHeights;
        if (levelledOn is { Count: > 0 })
        {
            foreach (var (atStart, height, overlap) in levelledOn)
            {
                if (overlap <= 0.01f) continue;
                if (ReferenceEquals(smoothInput, denseHeights)) smoothInput = new List<float>(denseHeights);
                float target = Mathf.Max(height, minHeight);
                for (int i = 0; i < densePoints.Count; i++)
                {
                    float fromEnd = atStart ? distanceFromStart[i] : pathTotal - distanceFromStart[i];
                    if (fromEnd <= overlap + 1e-3f) smoothInput[i] = target;
                }
            }
        }

        List<float> smoothedHeights = SmoothHeights(smoothInput, followTerrain ? RoadConstants.HeightSmoothingWindow : SmoothingWindow(width, rules));

        int overlapCount = DetectOverlap(densePoints, width);
        if (overlapCount > densePoints.Count * RoadConstants.OverlapThreshold)
        {
            DevBuild.Say($"Road path overlaps with existing roads ({overlapCount}/{densePoints.Count} points), blending heights");
            BlendWithExistingRoads(densePoints, smoothedHeights, width);
        }

        if (DevBuild.RoadsLog)
        {
            DevBuild.Say($"Road path: {path.Count} waypoints -> {densePoints.Count} dense points");
            DevBuild.Say($"  Path length: {totalLength:F0}m, smoothing window: {RoadConstants.HeightSmoothingWindow} points");
            DevBuild.Say($"  Overlap: {overlapCount}/{densePoints.Count} points overlap existing roads");
        }

        // Out of an end held at a structure's end the road is its climb out of its landing (RoadPitches.ClimbOutOfLanding:
        // 6 m at 5 % + rests past its JoinOverlap) until that climb meets the ground; the smoothed height fades in only past it,
        // so the climb keeps the landing, grade and rests it was laid with.
        float LandingRampBase(float naturalHere, float? endTarget, float dist, float overlap)
        {
            if (!endTarget.HasValue) return naturalHere;
            float reach = RoadPitches.ClimbOutOfLanding(rules, Mathf.Max(0f, dist - overlap), RoadGrade.Floored);
            return endTarget.Value + Mathf.Clamp(naturalHere - endTarget.Value, -reach, reach);
        }
        float ClimbMet(float? ground, bool fromTheStart, float overlap)
        {
            if (!ground.HasValue) return 0f;
            for (int k = 0; k < densePoints.Count; k++)
            {
                int i = fromTheStart ? k : densePoints.Count - 1 - k;
                float d = fromTheStart ? distanceFromStart[i] : pathTotal - distanceFromStart[i];
                if (d >= overlap && LandingRampBase(denseHeights[i], ground, d, overlap) == denseHeights[i]) return d;
            }
            return pathTotal;
        }
        float startMet = StructureEndsHeld.start ? ClimbMet(startGround, true, structStartFrom) : 0f;
        float endMet = StructureEndsHeld.end ? ClimbMet(endGround, false, structEndFrom) : 0f;
        List<float> finalHeights = new List<float>(densePoints.Count);
        for (int i = 0; i < densePoints.Count; i++)
        {
            float fromStart = distanceFromStart[i];
            float fromEnd = pathTotal - fromStart;
            float distFromNearestEnd = Mathf.Min(fromStart, fromEnd);
            bool nearerStart = fromStart <= fromEnd;
            float? target = nearerStart ? startGround : endGround;
            bool atCap = nearerStart ? StructureEndsHeld.start : StructureEndsHeld.end;
            float rampBase = atCap
                ? LandingRampBase(denseHeights[i], target, distFromNearestEnd, nearerStart ? structStartFrom : structEndFrom)
                : RoadEndpointRamp.BaseHeight(denseHeights[i], target, distFromNearestEnd);
            float blendFrom = atCap ? Mathf.Max(0f, distFromNearestEnd - (nearerStart ? startMet : endMet)) : distFromNearestEnd;
            finalHeights.Add(followTerrain
                ? denseHeights[i]
                : Mathf.Max(Mathf.Lerp(rampBase, smoothedHeights[i], RoadEndpointRamp.Blend(blendFrom)), minHeight));
        }

        if (levelledOn != null)
        {
            foreach (var (atStart, height, overlap) in levelledOn)
            {
                float target = Mathf.Max(height, minHeight);
                finalHeights[atStart ? 0 : densePoints.Count - 1] = target;
                if (overlap > 0.01f)
                {
                    structHeld ??= new bool[densePoints.Count];
                    for (int i = 0; i < densePoints.Count; i++)
                    {
                        float fromEnd = atStart ? distanceFromStart[i] : pathTotal - distanceFromStart[i];
                        if (fromEnd <= overlap + 1e-3f) { finalHeights[i] = target; structHeld[i] = true; }
                    }
                }
            }
        }

        // Smoothing and the ramp both move heights after the search priced the
        // ground, so a route the search accepted can still be built too steep.
        // This is where that is caught, and the ends are held: they are the
        // heights the road has to meet. A waded ford is exempt: it is painted
        // on the ground rather than built, so its profile is the river bed's
        // and holding it to a road's grade would mean levelling the river.
        if (!followTerrain)
        {
            float steepestBefore = RoadGrade.SteepestStep(densePoints, finalHeights);
            // A join's end, an end held at a location's ground (LocationEnds), one held at a staircase's foot or top (StairStarts),
            // and a structure's end (LevelledEnds) all end on the road's one landing (RoadPitches.AcceptLanding / LandEnd), or the road is refused.
            locationStart = LocationEnds.start && startGround.HasValue;
            locationEnd = LocationEnds.end && endGround.HasValue;
            landStart = joinedStart || locationStart || (StairStarts.start && startGround.HasValue) || structStart;
            landEnd = joinedEnd || locationEnd || (StairStarts.end && endGround.HasValue) || structEnd;
            // A staircase's foot's landing is asked apart from a join's or a location's only to name the refusal where it has no room.
            bool stairOnlyStart = (StairStarts.start && startGround.HasValue) && !joinedStart && !locationStart;
            bool stairOnlyEnd = (StairStarts.end && endGround.HasValue) && !joinedEnd && !locationEnd;
            // The one landing acceptance (RoadPitches.AcceptLanding), on the turn landings' limits and the ground the eases follow;
            // the schedule it accepts is kept on the plan, and a landing laid at its end once it is planned keeps it
            // (RoadPitches.LandEnd).
            float[]? turnGrades = edgeGrades;
            List<float>? pitchGround = rules.FollowGround ? denseHeights : null;
            // The points on the surface of a road it meets: that road's own edges, and where a joined end's landing begins.
            bool[]? shared = OnMetRoads(densePoints, width);
            // An end that goes on from another road's loose end runs on at its slope, the two judged as one road there; else it lands.
            float climbedStart = 0f, climbedEnd = 0f;
            bool onStart = joinedStart && !structStart && !StairStarts.start && !locationStart && GoesOn(densePoints, atStart: true, rules, out climbedStart);
            bool onEnd = joinedEnd && !structEnd && !StairStarts.end && !locationEnd && GoesOn(densePoints, atStart: false, rules, out climbedEnd);
            RoadPitches.Landing Accept(List<float> heights, out float[]? grades, out (bool start, bool end) landed) => RoadPitches.AcceptLanding(rules, densePoints, heights,
                (!structStart && (joinedStart && !onStart || locationStart), !structEnd && (joinedEnd && !onEnd || locationEnd)),
                (structStart || stairOnlyStart, structEnd || stairOnlyEnd), turnGrades, RoadGrade.Configured, pitchGround, structHeld, out grades, out landed,
                shared: shared, startFrom: structStartFrom, endFrom: structEndFrom,
                startLanding: structStart ? RoadPitches.StructureLanding(rules) : (float?)null,
                endLanding: structEnd ? RoadPitches.StructureLanding(rules) : (float?)null,
                climbed: onStart ? climbedStart : 0f);
            RoadPitches.Landing landing;
            while (true)
            {
                var levelled = new List<float>(finalHeights);
                landing = Accept(levelled, out edgeGrades, out landedEnds);
                if (landing == RoadPitches.Landing.Landed && onStart
                    && RoadPitches.ClimbsOnTooFar(rules, -climbedStart, RoadPitches.Unrested(densePoints, levelled, fromStart: true))) { onStart = false; continue; }
                if (landing == RoadPitches.Landing.Landed && onEnd
                    && RoadPitches.ClimbsOnTooFar(rules, -climbedEnd, RoadPitches.Unrested(densePoints, levelled, fromStart: false))) { onEnd = false; continue; }
                for (int i = 0; i < levelled.Count; i++) finalHeights[i] = levelled[i];
                break;
            }
            if (landing == RoadPitches.Landing.NoFootLanding)
            {
                if ((structStart && !stairOnlyStart) || (structEnd && !stairOnlyEnd))
                {
                    SetRefusal("a structure's end cannot be met within the grade cap", PlannerRefusalKind.TooSteep);
                    DevBuild.Say("Road refused: a structure's end cannot be landed within its grade limits");
                    return null;
                }
                DevBuild.Say($"Road profile refused: no room for a staircase foot's level landing within the {RoadGrade.Configured:P0} cap");
                SetRefusal(NoFootLandingRefusal, PlannerRefusalKind.TooSteep);
                return null;
            }
            if (landing == RoadPitches.Landing.TooSteepForRests)
            {
                var climb = RoadPitches.LastTooSteepForRests;
                RefusedAt = climb != null && climb.Count > 0 ? climb[climb.Count / 2] : null;
                DevBuild.Say($"Road profile refused: a climb too steep for its rests within the {RoadGrade.Configured:P0} cap at {RefusedAt}");
                SetRefusal(TooSteepForRestsRefusal, PlannerRefusalKind.TooSteep);
                return null;
            }
            if (landing == RoadPitches.Landing.TooSteep)
            {
                DevBuild.Say(
                    $"Road profile refused: ends {finalHeights[0]:F1}m and {finalHeights[finalHeights.Count - 1]:F1}m " +
                    $"are {FloatBits.Abs(finalHeights[finalHeights.Count - 1] - finalHeights[0]):F1}m apart over {pathTotal:F0}m, " +
                    $"over the {RoadGrade.Configured:P0} cap including turn landings");
                SetRefusal(landings != null ? "grade: ends too far apart once turn landings are flattened" : "grade: ends too far apart for the cap", PlannerRefusalKind.TooSteep);
                return null;
            }
            float steepestAfter = RoadGrade.SteepestStep(densePoints, finalHeights);
            RoadGrade.RecordSteepest(steepestAfter);
            if (DevBuild.RoadsLog && steepestAfter < steepestBefore - 0.001f)
                DevBuild.Say($"  Grade limited: steepest step {steepestBefore:P0} -> {steepestAfter:P0}");

            // The limiter may cut a point below a raised ford's surface; the
            // floor is a constant, so putting it back leaves the profile
            // inside the cap.
            ApplyFloor(finalHeights, minHeight);

            // Held to the roads it meets after its grade was limited, a road can be pulled steeper than any cap
            // (at the top of a 59 m staircase at 1937.8,751.4 a 19 m
            // road from the stair's top was held up to a road 9 m above it within 10 m). Where a held stretch cannot be
            // reached within the cap its pitches allow, it is let go: the road keeps its own heights there and
            // passes that road at its own level rather than climbing to it. If it is still too steep, it is refused.
            var own = new List<float>(finalHeights);
            var heldAt = new bool[densePoints.Count];
            var letGo = new bool[densePoints.Count];
            // The cap, or a last-resort pitch's grade on a schedule with one (RoadPitches.LimitCap): each edge at its own limit.
            float cap = RoadPitches.LimitCap(RoadGrade.Configured, edgeGrades);
            for (int attempt = 0; ; attempt++)
            {
                for (int k = 0; k < own.Count; k++) finalHeights[k] = own[k];
                System.Array.Clear(heldAt, 0, heldAt.Length);
                var underFloor = new List<int>();
                junctions = HoldToNetwork(densePoints, finalHeights, width, cap, terrainHeight ?? RoadNetworkGenerator.GroundBeforeRoads(worldGen), joinedStart, joinedEnd, heldAt,
                    letGo, edgeGrades, minHeight, underFloor);
                // The floor again (a raised ford's surface, dry land's floor): held to a road below it, or eased
                // down to one, a stretch beside a raised ford dipped under its deck. Before the grade is judged.
                ApplyFloor(finalHeights, minHeight);
                int worst = WorstOverLimit(densePoints, finalHeights, edgeGrades, cap, segmentLength);
                // A road it meets standing more than a step under this road's floor (a wade's bank beside dry land's road) is not
                // met: let go of as a step past the cap is, else the road is refused (BRIEF-RULES 17).
                if (worst < 0 && underFloor.Count > 0) worst = Mathf.Max(1, underFloor[0]);
                if (worst < 0) break;
                if (attempt >= HeldLetGoRounds || !LetGoAround(worst, heldAt, letGo) || LetGoOntoRoad(densePoints, letGo, width))
                {
                    if (levelledOn is { Count: > 0 })
                        foreach (var (atStart, height, overlap) in levelledOn)
                        {
                            float target = Mathf.Max(height, minHeight);
                            for (int i = 0; i < densePoints.Count; i++)
                            {
                                float fromEnd = atStart ? distanceFromStart[i] : pathTotal - distanceFromStart[i];
                                if (fromEnd <= overlap + RoadPitches.StructureLanding(rules) + 1e-3f && heldAt[i] && !StairLayout.Walkable(finalHeights[i], target))
                                {
                                    SetRefusal(LevelledOnARoadRefusal, PlannerRefusalKind.AnotherRoadInTheWay);
                                    RefusedAt = densePoints[i];
                                    DevBuild.Say(FormattableString.Invariant($"Road refused: a structure's levelled end at {target:F2} lies on a road at {finalHeights[i]:F2} at ({densePoints[i].x:F1}, {densePoints[i].y:F1})"));
                                    return null;
                                }
                            }
                        }
                    SetRefusal("held to a road over the grade cap", PlannerRefusalKind.TooSteep);
                    t_refusedPiece = densePoints[worst];
                    DevBuild.Say(FormattableString.Invariant($"Road refused: held to a road it meets, a step climbs over its limit (cap {RoadGrade.Configured:P0}) at ({densePoints[worst].x:F1}, {densePoints[worst].y:F1}): {FloatBits.Abs(finalHeights[worst] - finalHeights[worst - 1]) / Mathf.Max(1e-3f, Vector2.Distance(densePoints[worst - 1], densePoints[worst])):P1}, held {heldAt[worst - 1]}/{heldAt[worst]}"));
                    return null;
                }
            }
            heldPoints = heldAt;
        }

        // A structure's end holds (StructureEnds): if HoldToNetwork pulled its JoinOverlap or meeting point off the committed
        // landing height, put it back through the road-end landing owner (LandedOn -> RoadPitches.LandEnd); where another road
        // stands there at another height or the road cannot reach it within its landing and grade limits, refuse the piece.
        if (!followTerrain && levelledOn is { Count: > 0 } && densePoints.Count > 1)
        {
            bool any = false;
            foreach (var (atStart, height, overlap) in levelledOn)
            {
                float target = Mathf.Max(height, minHeight);
                bool movedEnd = false;
                for (int i = 0; i < densePoints.Count; i++)
                {
                    float fromEnd = atStart ? distanceFromStart[i] : pathTotal - distanceFromStart[i];
                    if (fromEnd > overlap + 1e-3f) continue;
                    if (FloatBits.Abs(finalHeights[i] - target) <= 0.01f) continue;
                    if (heldPoints != null && heldPoints[i] && !StairLayout.Walkable(finalHeights[i], target))
                    {
                        SetRefusal(LevelledOnARoadRefusal, PlannerRefusalKind.AnotherRoadInTheWay);
                        RefusedAt = densePoints[i];
                        DevBuild.Say(FormattableString.Invariant($"Road refused: a structure's levelled end at {target:F2} lies on a road at {finalHeights[i]:F2} at ({densePoints[i].x:F1}, {densePoints[i].y:F1})"));
                        return null;
                    }
                    finalHeights[i] = target;
                    movedEnd = true;
                }
                if (!movedEnd) continue;
                bool[]? roadHeld = heldPoints != null ? OnMetRoads(densePoints, width, ownSurfaceOnly: true) : null;
                bool[]? sharedHere = heldPoints != null ? OnMetRoads(densePoints, width) : null;
                if (!LandedOn(densePoints, finalHeights, distanceFromStart, pathTotal, atStart, overlap, rules, ref edgeGrades, ref landedEnds, roadHeld, sharedHere))
                {
                    if (heldPoints != null)
                        for (int i = 0; i < densePoints.Count; i++)
                        {
                            float fromEnd = atStart ? distanceFromStart[i] : pathTotal - distanceFromStart[i];
                            if (fromEnd <= overlap + RoadPitches.StructureLanding(rules) + 1e-3f && heldPoints[i] && !StairLayout.Walkable(finalHeights[i], target))
                            {
                                SetRefusal(LevelledOnARoadRefusal, PlannerRefusalKind.AnotherRoadInTheWay);
                                RefusedAt = densePoints[i];
                                DevBuild.Say(FormattableString.Invariant($"Road refused: a structure's levelled end at {target:F2} lies on a road at {finalHeights[i]:F2} at ({densePoints[i].x:F1}, {densePoints[i].y:F1})"));
                                return null;
                            }
                        }
                    SetRefusal("a structure's end cannot be met within the grade cap", PlannerRefusalKind.TooSteep);
                    DevBuild.Say("Road refused: a structure's levelled end cannot be met within its edges' grade limits");
                    return null;
                }
                any = true;
            }
            if (any)
            {
                ApplyFloor(finalHeights, minHeight);
                if (WorstOverLimit(densePoints, finalHeights, edgeGrades, RoadPitches.LimitCap(RoadGrade.Configured, edgeGrades), segmentLength) >= 0)
                {
                    SetRefusal("a structure's end cannot be met within the grade cap", PlannerRefusalKind.TooSteep);
                    DevBuild.Say("Road refused: a structure's levelled end cannot be met within its edges' grade limits");
                    return null;
                }
            }
        }

        if (!followTerrain && turns != null && landings != null && landings.Contains(true) && !RoadSwitchbacks.Separated(densePoints, finalHeights, width,
                rules.StairTurns || tightTurns ? landings : null, surfaceOnly: rules.StairTurns || tightTurns, widths: shapeWidths))
        { SetRefusal(SwitchbackRefusal.LegsTooClose, PlannerRefusalKind.TooSteep); DevBuild.Say("Road refused: switchback legs blend at different heights"); return null; }
        // Held: at a road it meets (HoldToNetwork) and along a structure's JoinOverlap / meeting point (LevelledEnds).
        List<bool>? heldOnPlan = heldPoints != null && System.Array.IndexOf(heldPoints, true) >= 0 ? new List<bool>(heldPoints) : null;
        if (!followTerrain && levelledOn is { Count: > 0 } && densePoints.Count > 1)
            foreach (var (atStart, _, overlap) in levelledOn)
                for (int i = 0; i < densePoints.Count; i++)
                {
                    float fromEnd = atStart ? distanceFromStart[i] : pathTotal - distanceFromStart[i];
                    if (fromEnd > overlap + 1e-3f) continue;
                    heldOnPlan ??= new List<bool>(new bool[densePoints.Count]);
                    heldOnPlan[i] = true;
                }
        return new PlannedPath(densePoints, finalHeights, width, totalLength, followTerrain)
        {
            Widths = shapeWidths, Junctions = junctions, ShapedFrom = new List<Vector2>(shapedFrom),
            Grades = edgeGrades == null ? null : new List<float>(edgeGrades), Held = heldOnPlan, Landed = landedEnds,
            LocationLandingStart = locationStart && !joinedStart && rules.JunctionLanding > 0f,
            LocationLandingEnd = locationEnd && !joinedEnd && rules.JunctionLanding > 0f,
        };
    }

    /// <summary>No point of a road below <paramref name="floor"/> (a raised ford's surface, dry land's floor): the one place
    /// the floor is put back, after the grade limiter and again after the road is held to the roads it meets.</summary>
    private static void ApplyFloor(List<float> heights, float floor)
    {
        if (floor > float.NegativeInfinity)
            for (int k = 0; k < heights.Count; k++)
                heights[k] = Mathf.Max(heights[k], floor);
    }

    /// <summary>Store a planned road. Nothing here can fail; every decision
    /// was made in PlanRoadPath.</summary>
    /// <param name="intoLocation">A road carried on into a location's footprint onto its landing: its points level and paint there,
    /// in that location alone (its target, <see cref="PlannedPath.Locations"/>). A road's points inside its own end's or start's
    /// footprint are stored into it whatever this says: the only road there is the location's own, carried on over the ground
    /// it only paints (<see cref="RoadNetworkGenerator.KeepOutEdge"/>), and the terrain writer leaves every other point
    /// there alone (<see cref="AddPlan"/>).</param>
    public static void Commit(PlannedPath plan, int addition = 0, bool intoLocation = false)
    {
        Dictionary<Vector2i, List<RoadPoint>> tempPoints = new Dictionary<Vector2i, List<RoadPoint>>();
        AddPlan(tempPoints, plan, addition, intoLocation);
        if (plan.LocationLandingStart) DevBuild.Count(ref s_locationLandingsStored);
        if (plan.LocationLandingEnd) DevBuild.Count(ref s_locationLandingsStored);
        MergePoints(tempPoints,plan.TotalLength,true);
        if (plan.Junctions != null && DevBuild.Timings) lock (m_recordGate) Junctions.AddRange(plan.Junctions);
        RoadNetworkGenerator.IslandActivity?.Committed(plan.TotalLength);
    }

    /// <summary>A plan's points as road points, the one loop a generated road (<see cref="Commit"/>) and a manual road
    /// (<see cref="CommitAppend"/>) are stored by: each point at its own width (a switchback's turns are wider), and each
    /// stored into the location it was planned into (<see cref="RoadPoint.location"/>), by the plan's targets
    /// (<see cref="PlannedPath.Locations"/>): every point of a road carried on into a location (<paramref name="intoLocation"/>) into
    /// that location, and another road's point inside its own end's, start's or carried-into (Targets.Into: the road before a wade onto a landing, PlanWayIn) footprint, or
    /// outside it within its reach there (RoadLocationEntry.InsideReach: a road along its own target's rim), into that one. A point inside any
    /// other location's footprint is stored into none: the terrain writer leaves that location's ground alone.</summary>
    private static void AddPlan(Dictionary<Vector2i, List<RoadPoint>> into, PlannedPath plan, int addition, bool intoLocation)
    {
        foreach (RoadPoint rp in PointsOf(plan, intoLocation))
            AddRoadPoint(into, rp.p, rp.w, rp.h, rp.paintOnly, addition, intoLocation: rp.intoLocation, location: rp.intoLocation ? rp.location : null,
                unpainted: rp.unpainted, mound: rp.mound);
    }

    /// <summary>A plan's points as they are stored (<see cref="AddPlan"/>), <paramref name="intoLocation"/> as a road into its
    /// location: each its width and height, a waded stretch paint only, and into the location it is planned into. Not stored: what
    /// reads a road's write before it is (RoadNetworkGenerator.UnderAPlannedStructure) reads these.</summary>
    internal static List<RoadPoint> PointsOf(PlannedPath plan, bool intoLocation)
    {
        var points = new List<RoadPoint>(plan.Points.Count);
        for (int i = 0; i < plan.Points.Count; i++)
        {
            // A point whose write reaches into its own target's footprint (InsideReach, the writer's reach in there) is into
            // that target: along the rim the road's band inside it is levelled with the road, not left to the location.
            Vector2? location = intoLocation ? plan.Locations.Location : plan.FollowTerrain ? null
                : plan.Locations.Holding(plan.Points[i], RoadLocationEntry.InsideReach(plan.WidthAt(i)));
            points.Add(new RoadPoint(plan.Points[i], plan.WidthAt(i), plan.Heights[i], plan.FollowTerrain,
                intoLocation: intoLocation || location.HasValue, location: location,
                unpainted: plan.Unpainted != null && i < plan.Unpainted.Count && plan.Unpainted[i], mound: plan.Mound));
        }
        return points;
    }

    /// <summary>
    /// The commit path of a generated road: its pieces stored together, and never a stretch riding a road already stored
    /// (RoadRide, the one owner: the generator keeps only a road's own pieces, RoadRide.Own, before it gets here). A ridden
    /// stretch that reaches this point anyway is a defect upstream: the unit suite throws on it; a game logs it, counts it
    /// (RoadRide.CaughtAtCommit) and stores the road without it. <paramref name="ownChecked"/>: the pieces are what
    /// RoadRide.Own kept a moment ago, against the network as it stands; the ride is not replayed on them (a whole ride per
    /// commit), in the game and the unit suite alike. Returns the metres it added to the network's committed length, for the
    /// road's laid record (<see cref="RecordLaid"/>).
    /// </summary>
    public static float CommitRoad(List<PlannedPath> pieces, bool intoLocation = false, System.Action<PlannedPath>? committed = null,
        IReadOnlyList<RoadRide.Segment>? decks = null, bool ownChecked = false)
    {
        if (!ownChecked && RoadRide.Doubled(pieces, decks) is Vector2 at)
        {
            DevBuild.Count(ref RoadRide.m_caught);
#if ROADS_TESTS
            if (RoadRide.ThrowWhenCaught) throw new System.InvalidOperationException(System.FormattableString.Invariant($"a road stored along a road already stored (a double road) at ({at.x:F1}, {at.y:F1})"));
#endif
            Log.LogWarning(System.FormattableString.Invariant($"Road pieces ride a road already stored at ({at.x:F1}, {at.y:F1}): stored without that stretch"));
            pieces = RoadRide.Own(pieces, out _, decks);
        }
        float? length = 0f;
        foreach (PlannedPath plan in pieces)
        {
            Commit(plan, intoLocation: intoLocation);
            length = AddCommittedLength(length, plan.TotalLength);
            committed?.Invoke(plan);
        }
        return length!.Value;
    }

    /// <summary>Road points levelled to the given heights, stored without planning; painted unless
    /// <paramref name="unpainted"/> (a staircase's start pad, which is never painted); a mound's ground, not road, where
    /// <paramref name="mound"/> (<see cref="RoadPoint.mound"/>).</summary>
    public static void CommitLevelled(IList<Vector2> points, IList<float> heights, float width, bool unpainted = false, bool mound = false)
    {
        var temp = new Dictionary<Vector2i, List<RoadPoint>>();
        for (int i = 0; i < points.Count; i++)
            AddRoadPoint(temp, points[i], width, heights[i], false, unpainted: unpainted, mound: mound);
        MergePoints(temp);
    }

    /// <summary>A staircase's earthwork, stored with the road it climbs: a
    /// cut-only point per cut (x, z, the height to lower the ground to).</summary>
    public static void CommitCuts(IReadOnlyList<Vector3> cuts, float width)
    {
        var temp = new Dictionary<Vector2i, List<RoadPoint>>();
        foreach (Vector3 c in cuts)
            AddRoadPoint(temp, new Vector2(c.x, c.z), width, c.y, paintOnly: false, cutOnly: true);
        MergePoints(temp);
    }

    /// <summary>A cut as <see cref="CommitCuts"/> stores it: a cut-only point (x, z, the height to lower the ground to),
    /// <paramref name="width"/> wide. Not stored.</summary>
    internal static RoadPoint CutPoint(Vector3 cut, float width) => new(new Vector2(cut.x, cut.z), width, cut.y, cutOnly: true);

    /// <summary>
    /// The one rule for which stored cuts a staircase's pieces taken away take back: every cut-only
    /// point this island sees within <c>reach</c> of one of <c>near</c> that <c>taken</c> picks. What the commit takes
    /// (<see cref="TakeBack"/>) and what the finished-ground predictor leaves out before it is (RoadTerrainModifier.AsStored).
    /// </summary>
    internal sealed class CutsTakenBack
    {
        private readonly IReadOnlyList<Vector2> m_near;
        private readonly float m_reach;
        private readonly Func<RoadPoint, bool> m_taken;
        /// <summary>The grid cells the commit visits: round each of <c>near</c>, as far as <c>reach</c> and a cell.</summary>
        internal readonly HashSet<Vector2i> Cells = new();

        internal CutsTakenBack(IReadOnlyList<Vector2> near, float reach, Func<RoadPoint, bool> taken)
        {
            (m_near, m_reach, m_taken) = (near, reach, taken);
            int rings = Mathf.CeilToInt(reach / GridSize) + 1;
            foreach (Vector2 q in near)
            {
                Vector2i home = GetRoadGrid(q.x, q.y);
                for (int y = home.y - rings; y <= home.y + rings; y++)
                    for (int x = home.x - rings; x <= home.x + rings; x++)
                        Cells.Add(new Vector2i(x, y));
            }
        }

        /// <summary>Whether <paramref name="rp"/>, read by island worker <paramref name="me"/>, is taken back.</summary>
        internal bool Takes(in RoadPoint rp, int me)
        {
            if (!rp.cutOnly || !CrossIslandReads.Sees(me, rp.island) || !m_taken(rp)) return false;
            foreach (Vector2 q in m_near)
                if (Vector2.Distance(rp.p, q) <= m_reach) return true;
            return false;
        }
    }

    /// <summary>
    /// What some islands' forgetting takes (RoadNetworkGenerator.ForgetNetworkOn, <see cref="ForgetOn"/>): the one rule every
    /// store's records are judged by, made once per forgetting. A laid road goes by its tag or a point on the islands' land,
    /// never by anything else (<see cref="RoadGoes"/>). A record at a point goes (<see cref="Takes"/>) when it stands on that
    /// land, or, unless a kept laid road's line is as near (a junction with a kept road, a bridge head on a kept island's
    /// bank), when it is within its reach of a gone road's line (<see cref="LaidRoad.Pieces"/>: a beach's band over the shallow
    /// line, a bank whose nearest island cell is water) or over the water of a crossing gone by its banks
    /// (<see cref="SpansGone"/>, a road wide along the span). A network read without its laid record has no lines: by its land
    /// and the spans alone.
    /// </summary>
    internal sealed class Going
    {
        private readonly Func<int, bool> m_byTag;
        private readonly Func<Vector2, bool> m_onLand;
        private readonly LaidLines m_gone, m_kept;
        private readonly List<(Vector2 from, Vector2 to)> m_spans = new();

        /// <summary>Nothing goes: what stands is only tagged anew (RoadNetworkGenerator.KeepLoadedNetworkApart).</summary>
        internal static readonly Going Nothing = new();
        private Going()
        {
            m_byTag = _ => false;
            m_onLand = _ => false;
            m_gone = m_kept = new LaidLines(Array.Empty<LaidRoad>());
        }

        /// <summary>The records tagged by the islands <paramref name="byTag"/> takes, nothing else, whatever stands beside them:
        /// islands hidden while they build (every record of theirs carries their tag), with others being built meanwhile.</summary>
        internal static Going Hidden(Func<int, bool> byTag) => new(byTag);
        private Going(Func<int, bool> byTag) : this() { m_byTag = byTag; HiddenAlone = true; }

        /// <summary>Whether only hidden islands' records go (<see cref="Hidden"/>).</summary>
        internal bool HiddenAlone { get; }

        internal Going(Func<int, bool> byTag, Func<Vector2, bool> onLand)
        {
            m_byTag = byTag;
            m_onLand = onLand;
            lock (m_recordGate)
            {
                m_gone = new LaidLines(s_laid.FindAll(RoadGoes));
                m_kept = new LaidLines(s_laid.FindAll(laid => !RoadGoes(laid)));
            }
        }

        /// <summary>Whether records of this island worker's tag go, wherever they stand.</summary>
        internal bool ByTag(int tag) => m_byTag(tag);

        private bool RoadGoes(LaidRoad laid) =>
            m_byTag(laid.Island) || Array.Exists(laid.Pieces, piece => Array.Exists(piece, p => m_onLand(p)));

        /// <summary>Whether this laid road goes (its tag, or a point on the islands' land).</summary>
        internal bool Goes(LaidRoad laid) => RoadGoes(laid);

        /// <summary>The crossings gone by their banks: what stands over their water, a road wide along each span, goes with them.</summary>
        internal void SpansGone(IEnumerable<(Vector2 from, Vector2 to)> spans) => m_spans.AddRange(spans);

        /// <summary>Whether a record at <paramref name="p"/>, reaching <paramref name="reach"/> round it, goes.</summary>
        internal bool Takes(Vector2 p, float reach)
        {
            if (m_onLand(p)) return true;
            // What goes near it is asked first: most records stand near nothing that goes, and near many roads that are kept.
            return (m_gone.Within(p, reach) || OverAGoneSpan(p)) && !m_kept.Within(p, reach);
        }

        private bool OverAGoneSpan(Vector2 p)
        {
            foreach (var (from, to) in m_spans)
                if (Geometry2D.DistanceToSegment(p, from, to) <= RoadConstants.RoadWidth) return true;
            return false;
        }
    }

    /// <summary><see cref="ForgetOn(Going, int?)"/> with the rule made of <paramref name="byTag"/> and <paramref name="byPlace"/>
    /// (the islands' land), no crossing's span gone.</summary>
    internal static int ForgetOn(Func<int, bool> byTag, Func<Vector2, bool> byPlace, int? tag) => ForgetOn(new Going(byTag, byPlace), tag);

    /// <summary>The cuts <paramref name="back"/> takes leave the network; how many stored records went.</summary>
    internal static int TakeBack(CutsTakenBack back)
    {
        int me = CrossIslandReads.Me;
        bool hidden = CrossIslandReads.IsHidden(me);
        return RemovePoints(back.Cells, rp =>
        {
            if (!back.Takes(rp, me)) return false;
            OwnPointOnly(me, hidden, rp);
            return true;
        });
    }

    /// <summary>
    /// The stored points <paramref name="going"/> takes (its tag; else <see cref="Going.Takes"/> within the point's own half
    /// width: on the islands' land, or with its gone road or over a gone crossing's water where no kept road is as near) leave the
    /// network, with every laid road it takes (<see cref="Going.Goes"/>: by tag or a point on the land only)
    /// (RoadNetworkGenerator.ForgetNetworkOn: the islands an island set's regeneration builds again, by place; a generation's
    /// islands that failed, by tag; islands hidden while they build, by tag alone, while others are being built, <see cref="Going.Hidden"/>). With <paramref name="tag"/> what is left is the head's
    /// network to grow, whatever format it was read from, its points and laid roads tagged <paramref name="tag"/>
    /// (<see cref="RoadPoint.island"/>, CrossIslandReads); without, it keeps its tags. Either way each kept laid road keeps its phase and the island that laid it (<see cref="LaidRoad.LaidBy"/>), and the record its laying turn, so the laid order is unchanged. Where
    /// anything went, its committed length is the kept laid roads' (<see cref="KeptLength"/>); unknown where it was unknown (a
    /// released build's network) or the record does not cover it (a save's record unread). How many stored records went.
    /// </summary>
    internal static int ForgetOn(Going going, int? tag)
    {
        // What a hidden island (CrossIslandReads.Hide) loses is not the published network's: its length stays as it is.
        int publishedGone = 0;
        ForgetChanged();
        int removed = ReferenceEquals(going, Going.Nothing) ? 0 : RemovePoints(new List<Vector2i>(m_roadPoints.Keys), rp =>
        {
            bool goes = going.ByTag(rp.island) || going.Takes(rp.p, rp.w * 0.5f);
            if (goes && !CrossIslandReads.IsHidden(rp.island)) publishedGone++;
            return goes;
        });
        bool roadsWent = false;
        float? keptLength = null;
        if (ReferenceEquals(going, Going.Nothing))
        {
            // The same roads in the same order, filed as they are.
            if (tag is int whose) RetagLaid(whose);
        }
        else if (going.HiddenAlone) EmptyLaid(going);
        else lock (m_recordGate)
        {
            var kept = s_laid.FindAll(laid => !laid.Emptied && !going.Goes(laid));
            roadsWent = s_laid.Exists(laid => going.Goes(laid) && !CrossIslandReads.IsHidden(laid.Island));
            if (kept.Count != s_laid.Count || tag != null)
            {
                int phase = s_laidPhase;
                bool phaseIslands = s_laidPhaseIslands;
                bool covers = s_laidCoversLength;
                ClearLaid();
                foreach (LaidRoad laid in kept) AddLaid(new LaidRoad(laid.Pieces, tag ?? laid.Island, laid.Phase, laid.LaidBy, laid.Label, laid.Manual, laid.Length));
                s_laidPhase = phase; s_laidPhaseIslands = phaseIslands;
                s_laidCoversLength = covers;
            }
            keptLength = KeptLength();
        }
        RoadNetworkGenerator.IslandNetworkChanged();
        m_roadCacheLock.EnterWriteLock();
        try
        {
            if (tag is int retag)
            {
                foreach (RoadPoint[] cell in m_roadPoints.Values)
                    for (int i = 0; i < cell.Length; i++) cell[i].island = retag;
                LoadedFromReleasedFormat = false;
            }
            // An island forgotten after its length was folded in (its publish failed before its show) takes that length back too.
            bool foldedGone = s_folded.RemoveWhere(going.ByTag) > 0;
            if ((publishedGone > 0 || roadsWent || foldedGone) && m_committedPathLength.HasValue) m_committedPathLength = keptLength;
            foreach (int hidden in new List<int>(s_stagedLength.Keys))
                if (going.ByTag(hidden)) s_stagedLength.Remove(hidden);
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
        if (tag != null) ForgetSaved();
        return removed;
    }

    /// <summary>The one removal of stored points: in <paramref name="cells"/>, every point <paramref name="taken"/> picks
    /// (<see cref="TakeBack"/>, <see cref="ForgetOn"/>). How many stored records went.</summary>
    private static int RemovePoints(IEnumerable<Vector2i> cells, Func<RoadPoint, bool> taken)
    {
        int removed = 0;
        RoadNetworkGenerator.IslandNetworkChanged();
        m_roadCacheLock.EnterWriteLock();
        try
        {
            int cellsWithRoads = s_cellsWithRoads;
            foreach (Vector2i cell in cells)
            {
                if (!m_roadPoints.TryGetValue(cell, out var points)) continue;
                var kept = Array.FindAll(points, rp => !taken(rp));
                if (kept.Length == points.Length) continue;
                removed += points.Length - kept.Length;
                if (kept.Length > 0) m_roadPoints[cell] = kept;
                else if (m_roadPoints.TryRemove(cell, out _)) cellsWithRoads--;
            }
            m_storedPointRecords -= removed;
            s_cellsWithRoads = cellsWithRoads;
        }
        finally
        {
            m_roadCacheLock.ExitWriteLock();
        }
        return removed;
    }

    /// <summary>
    /// Stored road points moved to new heights (RoadStairRuns.LayLanding, a structure's end landing: another road raised to
    /// it): each point in <paramref name="changes"/>, as it was read, goes to its height in every cell it is filed in; a point
    /// two changes name goes to the higher. A point no longer stored as it was read is left. Returns how many stored records
    /// moved.
    /// </summary>
    internal static int SetRoadHeights(IReadOnlyList<(RoadPoint at, float to)> changes) => SetRoadHeights(new Raises(changes));

    /// <summary><see cref="SetRoadHeights(IReadOnlyList{ValueTuple{RoadPoint, float}})"/> by <paramref name="raises"/>, each of
    /// its stages applied in turn to what the one before it left (<see cref="Raises"/>), once.</summary>
#if ROADS_TESTS
    /// <summary>Every set of raises written to the network on this thread (<see cref="SetRoadHeights(Raises)"/>): a test's record.</summary>
    [ThreadStatic] internal static List<Raises>? t_raisesWritten;
#endif

    internal static int SetRoadHeights(Raises raises)
    {
#if ROADS_TESTS
        t_raisesWritten?.Add(raises);
#endif
        if (raises.Count == 0) return 0;
        RoadNetworkGenerator.IslandNetworkChanged();
        m_roadCacheLock.EnterWriteLock();
        try { return RaiseBy(m_roadPoints, raises, null); }
        finally { m_roadCacheLock.ExitWriteLock(); }
    }

    /// <summary>
    /// The road points stored at exactly <paramref name="at"/> (a road's own points, as a staircase's end records its road:
    /// StairRoad), in order, as they stand now: at the heights <see cref="SetRoadHeights"/> and an append's raise moved them
    /// to. Null where any of them is not stored. Lock-free like every point lookup; read in the point's own cell.
    /// </summary>
    internal static RoadPoint[]? StoredAt(IReadOnlyList<Vector2> at)
    {
        var found = new RoadPoint[at.Count];
        int me = CrossIslandReads.Me;
        for (int i = 0; i < at.Count; i++)
        {
            Vector2 p = at[i];
            if (!m_roadPoints.TryGetValue(GetRoadGrid(p.x, p.y), out var cell)) return null;
            bool stored = false;
            foreach (RoadPoint rp in cell)
                if (rp.IsRoad && rp.p.x == p.x && rp.p.y == p.y && CrossIslandReads.Sees(me, rp.island)) { found[i] = rp; stored = true; break; }
            if (!stored) return null;
        }
        return found;
    }

    /// <summary><see cref="SetRoadHeights"/> on <paramref name="cells"/> (the caller holds the grid's write lock). A cell's
    /// array is always replaced, never changed in place: other threads read a committed array without the lock. With
    /// <paramref name="addition"/> (an append) each moved point becomes the append's, so a terrain compiler stamped before it
    /// writes the point again.</summary>
    /// <param name="captured">Each point moved, with its height and append before: what an undo puts back and a client is sent.</param>
    private static int RaiseBy(IDictionary<Vector2i, RoadPoint[]> cells, Raises raises, int? addition,
        List<RaisedPointEntry>? captured = null)
    {
        int moved = 0;
        int me = CrossIslandReads.Me;
        bool hidden = CrossIslandReads.IsHidden(me);
        foreach (Vector2i cell in raises.Cells)
        {
            if (!cells.TryGetValue(cell, out var points)) continue;
            RoadPoint[]? copy = null;
            for (int k = 0; k < points.Length; k++)
            {
                if (!raises.To(points[k], me, out float to)) continue;
                OwnPointOnly(me, hidden, points[k]);
                float oldH = points[k].h;
                int oldAddition = points[k].addition;
                int newAddition = addition is int a ? a : oldAddition;
                RoadPoint[] into = copy ??= (RoadPoint[])points.Clone();
                into[k].h = to;
                if (addition is int a2) into[k].addition = a2;
                captured?.Add(new RaisedPointEntry(cell, points[k].p, oldH, oldAddition, to, newAddition, points[k].w, points[k].IsRoad));
                moved++;
            }
            if (copy != null) cells[cell] = copy;
        }
        return moved;
    }

    /// <summary>
    /// The one rule for which stored point a list of raises moves and to what height: what the commit does
    /// (<see cref="SetRoadHeights"/>, an append's raise) and what the finished-ground predictor reads before the road is
    /// stored (RoadTerrainModifier.AsStored). A change names a point as it was read: a stored road point
    /// (<see cref="RoadPoint.IsRoad"/>, on an island this worker sees) at its position and at its height within 1e-4 of the
    /// change's, whatever its width, goes to the highest height the changes naming it ask. Changes are grouped by source
    /// height in their order (the first within 1e-4 takes the next), so two readers of one list agree. In stages (a road's
    /// crossings' raises, then its landing's: RoadNetworkGenerator.CrossingGround.Raises), each stage is applied to the
    /// heights the one before it left, as they were written one after the other.
    /// </summary>
    internal sealed class Raises
    {
        private readonly List<Dictionary<Vector2, List<(float from, float to)>>> m_stages = new();
        /// <summary>The grid cells the commit visits for these changes: each change's own cell and the rings its width reaches.</summary>
        internal readonly HashSet<Vector2i> Cells = new();
        /// <summary>Every point the changes name, as it was read.</summary>
        internal readonly List<RoadPoint> Sources = new();
        internal int Count => Sources.Count;

        internal Raises(IReadOnlyList<(RoadPoint at, float to)> changes) : this(new[] { changes }) { }

        internal Raises(IReadOnlyList<IReadOnlyList<(RoadPoint at, float to)>> stages)
        {
            foreach (var changes in stages) Stage(changes);
        }

        private void Stage(IReadOnlyList<(RoadPoint at, float to)> changes)
        {
            var byPoint = new Dictionary<Vector2, List<(float from, float to)>>();
            m_stages.Add(byPoint);
            foreach (var (at, to) in changes)
            {
                Sources.Add(at);
                if (!byPoint.TryGetValue(at.p, out var list)) byPoint[at.p] = list = new List<(float from, float to)>();
                int e = list.FindIndex(x => FloatBits.Abs(x.from - at.h) < 1e-4f);
                if (e >= 0) list[e] = (list[e].from, Mathf.Max(list[e].to, to));
                else list.Add((at.h, to));
                Vector2i home = GetRoadGrid(at.p.x, at.p.y);
                int rings = Mathf.CeilToInt(at.w / GridSize) + 1;
                for (int y = home.y - rings; y <= home.y + rings; y++)
                    for (int x = home.x - rings; x <= home.x + rings; x++)
                        Cells.Add(new Vector2i(x, y));
            }
        }

        /// <summary>Whether these changes move <paramref name="stored"/>, read by island worker <paramref name="me"/>, and to
        /// what height (<paramref name="to"/>).</summary>
        internal bool To(in RoadPoint stored, int me, out float to)
        {
            to = stored.h;
            if (!stored.IsRoad || !CrossIslandReads.Sees(me, stored.island)) return false;
            bool moved = false;
            foreach (var byPoint in m_stages)
            {
                if (!byPoint.TryGetValue(stored.p, out var list)) continue;
                float h = to;
                int e = list.FindIndex(x => FloatBits.Abs(x.from - h) < 1e-4f);
                if (e < 0) continue;
                to = list[e].to;
                moved = true;
            }
            return moved;
        }
    }

    /// <summary>Plan a road and store it, for the caller that lays one road in
    /// one piece. False means it was refused and nothing was stored.</summary>
    public static bool AddRoadPath(List<Vector2> path, float width, WorldGenerator worldGen, RoadRules rules,
        float? startGround = null, float? endGround = null,
        bool followTerrain = false, float minHeight = float.NegativeInfinity)
    {
        PlannedPath? plan = PlanRoadPath(path, width, worldGen, rules, startGround, endGround, followTerrain, minHeight);
        if (plan == null) return false;
        Commit(plan);
        return true;
    }

    /// <summary>
    /// Called after all roads are generated, and after a network is loaded from
    /// the save, to compute the network version: a hash of the world seed and
    /// every stored road point (position, width, height, paint-only flag)
    /// in canonical order (cells by coordinate, points by position, width,
    /// height, flag), each record
    /// mixed into the running value, so it is the same after generation and
    /// after a save/load round trip (which carries exactly the stored points)
    /// and changes whenever any road moves or changes height (balanced height
    /// changes too: records are mixed in order, never summed).
    /// RoadTerrainModifier stamps it on each zone's terrain compiler to tell
    /// zones that already carry the current roads from zones that still need
    /// them.
    /// </summary>
    public static void FinalizeRoadNetwork()
    {
        int worldSeed = WorldGenerator.instance?.GetSeed() ?? 0;
        m_roadCacheLock.EnterWriteLock();
        try { RoadNetworkVersion=ComputeRoadNetworkVersion(m_roadPoints,worldSeed); }
        finally { m_roadCacheLock.ExitWriteLock(); }
        DevBuild.Say($"Road network finalized: version={RoadNetworkVersion}, stored-records={StoredPointRecords}, cells={GridCellsWithRoads}");
    }
    // Caller owns the grid write lock; no locking getters or callbacks inside the hash publication.
    private static int ComputeRoadNetworkVersion(IReadOnlyDictionary<Vector2i,RoadPoint[]> geometry,int worldSeed, List<int>? appendParents = null)
    {
#if ROADS_TESTS
        BeforeVersionCalculation?.Invoke();
#endif
        uint hash = 2166136261u; // FNV offset basis
        int storedPoints = 0;
        int cells = 0;

        // The published network's version: an island hidden while it builds is not in it (a save leaves it out, and the
        // stamps of what the game wrote stay current).
        CrossIslandReads.View view = CrossIslandReads.Capture();
        var keys = new List<Vector2i>(geometry.Keys);
        keys.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        var records = new List<RoadPoint>();
        foreach (var key in keys)
        {
            records.Clear();
            AddSeen(records, geometry[key], view);
            if (records.Count == 0 && !view.SeesAll) continue;
            cells++;
            Mix(ref hash, key.x);
            Mix(ref hash, key.y);
            records.Sort(CompareRecords);
            foreach (var rp in records)
            {
                storedPoints++;
                Mix(ref hash, rp.p.x.GetHashCode());
                Mix(ref hash, rp.p.y.GetHashCode());
                Mix(ref hash, rp.w.GetHashCode());
                Mix(ref hash, rp.h.GetHashCode());
                // A road-only network mixes exactly what it always did.
                Mix(ref hash, rp.Kind);
                // The location an into-location point may change the ground of: another location is another network.
                if (rp.intoLocation)
                {
                    Mix(ref hash, rp.savedLocation.x.GetHashCode());
                    Mix(ref hash, rp.savedLocation.y.GetHashCode());
                }
            }
        }

        Mix(ref hash, worldSeed);
        Mix(ref hash, storedPoints);
        Mix(ref hash, cells);
        int version = unchecked((int)hash);
        if (version == 0)
            version = 1; // 0 means "no network"
        return appendParents == null ? version : Unrepeated(version, appendParents);
    }

    /// <summary>The version of a network whose points alone give <paramref name="ofPoints"/>, after <paramref name="parents"/>: another
    /// one where it had that version before (an undo brought its points back), so none comes twice. From these alone, so a load and a
    /// client work out the same.</summary>
    private static int Unrepeated(int ofPoints, List<int> parents)
    {
        int version = ofPoints;
        while (version == 0 || parents.Contains(version)) version = Again(version, parents.Count);
        return version;
    }

    private static int Again(int version, int parents)
    {
        uint hash = unchecked((uint)version);
        Mix(ref hash, parents);
        Mix(ref hash, 0x52455654); // "REVT"
        return unchecked((int)hash);
    }

    /// <summary>The network's version from its points alone: the one it had before where an undo brought those points back
    /// (<see cref="Unrepeated"/>). What a build that knows no undo works out (<see cref="PeerFormat.VersionsNeverRepeat"/>), so what
    /// every saved record names the network by.</summary>
    internal static int VersionOfPointsAlone()
    {
        m_roadCacheLock.EnterReadLock();
        try { return VersionOfPointsAlone(RoadNetworkVersion, s_appendParents); }
        finally { m_roadCacheLock.ExitReadLock(); }
    }

    private static int VersionOfPointsAlone(int version, List<int> parents)
    {
        foreach (int p in parents)
            if (p != 0 && Unrepeated(p, parents) == version) return p;
        return version;
    }

    /// <summary>The append block's versions as they are saved: where an undo brought an earlier version's points back, that version and the
    /// network's own change places. A build that knows no undo then finds its version of the network nowhere in the block, so what it
    /// appends never puts one there twice, and finds the network's own, which the zones carry, where it stands for those roads.
    /// <see cref="ReadParents"/> puts them back.</summary>
    private static List<int> SavedParents(List<int> parents, int version, int ofPoints) =>
        version == ofPoints ? parents : parents.ConvertAll(p => p == ofPoints ? version : p);

    /// <summary>The append block's versions as they stood, from those saved: <see cref="SavedParents"/> undone, for the network and for
    /// every version in the block a build that knows no undo went on from. Where such a build brought a version's points back
    /// (the same road added again), the version stays the later network's, which its zones were last written for, and the earlier
    /// gets one no network has: so none stands there twice.</summary>
    /// <param name="version">What the network's points alone give; then its version.</param>
    /// <param name="neverRepeats">Whether the build it comes from gives a network whose points it had before another version
    /// (<see cref="PeerFormat.VersionsNeverRepeat"/>).</param>
    private static List<int> ReadParents(List<int> saved, ref int version, bool neverRepeats)
    {
        var parents = new List<int>(saved.Count + 1);
        for (int k = 0; k <= saved.Count; k++)
        {
            bool own = k == saved.Count;
            int at = own ? version : saved[k], again = Again(at, k), i = at != 0 && (!own || neverRepeats) ? parents.IndexOf(again) : -1;
            if (i >= 0)
            {
                parents[i] = at;
                if (Unrepeated(at, parents) == again) at = again;
                else parents[i] = again;
            }
            if (parents.IndexOf(at) is >= 0 and var earlier)
            {
                int other = at;
                do other = Again(other, -1); while (other == 0 || parents.Contains(other));
                parents[earlier] = other;
            }
            if (own) version = at;
            else parents.Add(at);
        }
        return parents;
    }

    /// <summary>The points of <paramref name="cell"/> <paramref name="view"/> sees, in their stored order, added to
    /// <paramref name="into"/>.</summary>
    private static void AddSeen(List<RoadPoint> into, RoadPoint[] cell, CrossIslandReads.View view)
    {
        if (view.SeesAll) { into.AddRange(cell); return; }
        foreach (RoadPoint rp in cell) if (view.Sees(rp.island)) into.Add(rp);
    }

    private static int CompareRecords(RoadPoint a, RoadPoint b)
    {
        int c = a.p.x.CompareTo(b.p.x);
        if (c != 0) return c;
        c = a.p.y.CompareTo(b.p.y);
        if (c != 0) return c;
        c = a.w.CompareTo(b.w);
        if (c != 0) return c;
        c = a.h.CompareTo(b.h);
        if (c != 0) return c;
        c = a.paintOnly.CompareTo(b.paintOnly);
        if (c != 0) return c;
        c = a.cutOnly.CompareTo(b.cutOnly);
        if (c != 0) return c;
        c = a.intoLocation.CompareTo(b.intoLocation);
        if (c != 0) return c;
        c = a.unpainted.CompareTo(b.unpainted);
        if (c != 0) return c;
        c = a.mound.CompareTo(b.mound);
        if (c != 0 || !a.intoLocation) return c;
        c = a.savedLocation.x.CompareTo(b.savedLocation.x);
        return c != 0 ? c : a.savedLocation.y.CompareTo(b.savedLocation.y);
    }

    /// <summary>FNV-1a step over the four bytes of value, then an avalanche so neighbouring records do not cancel.</summary>
    private static void Mix(ref uint hash, int value)
    {
        unchecked
        {
            uint v = (uint)value;
            for (int i = 0; i < 4; i++)
            {
                hash ^= (v >> (8 * i)) & 0xFFu;
                hash *= 16777619u;
            }
            hash ^= hash >> 15;
            hash *= 0x2C1B3C6Du;
            hash ^= hash >> 12;
        }
    }

    /// <summary>The waypoints' straight legs, a point every <paramref name="segmentLength"/> metres or less: a line the bend owner
    /// (RoadSwitchbacks.Shape) gave no turns for whose rounded corners (RoadSwitchbacks.RoundKeptCorners) would enter a
    /// Location's clearance.</summary>
    internal static List<Vector2> Densify(List<Vector2> waypoints, float segmentLength)
    {
        var result = new List<Vector2>();
        for (int i = 0; i < waypoints.Count - 1; i++)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(waypoints[i], waypoints[i + 1]) / segmentLength));
            for (int s = 0; s < steps; s++) result.Add(Vector2.Lerp(waypoints[i], waypoints[i + 1], s / (float)steps));
        }
        result.Add(waypoints[waypoints.Count - 1]);
        return result;
    }

    /// <summary>
    /// Simple moving average height smoothing.
    /// Creates smooth road surfaces by averaging heights in a sliding window.
    /// </summary>
    internal static List<float> SmoothHeights(List<float> heights, int windowSize)
    {
        if (heights.Count < 2) return new List<float>(heights);

        List<float> smoothed = new List<float>(heights.Count);
        int halfWindow = windowSize / 2;


        for (int i = 0; i < heights.Count; i++)
        {
            float sum = 0f;
            int count = 0;
            int windowStart = Mathf.Max(0, i - halfWindow);
            int windowEnd = Mathf.Min(heights.Count - 1, i + halfWindow);

            for (int j = windowStart; j <= windowEnd; j++)
            {
                sum += heights[j];
                count++;
            }
            
            float smoothedHeight = sum / count;
            if (windowStart > i - halfWindow || windowEnd < i + halfWindow)
            {
                // Within half a window of either end the window is one-sided,
                // and the mean of a one-sided window on a slope is the height
                // some way back along the road: the road arrived at its ends
                // on a ledge (uphill) or a hump (downhill) as high as the
                // slope times the missing half window. Fit a line through the
                // window instead and read it at this point, which smooths the
                // same bumps but is exact on a slope. Mid-road the window is
                // symmetric and the line's value there is the mean, so the
                // mean's arithmetic is kept unchanged.
                smoothedHeight = LineFitAt(heights, windowStart, windowEnd, i, smoothedHeight);
            }
            smoothed.Add(smoothedHeight);
        }
        
        return smoothed;
    }

    /// <summary>
    /// Least-squares line through heights[start..end] against the point index,
    /// evaluated at index at; the mean is returned when the window has fewer
    /// than two points.
    /// </summary>
    private static float LineFitAt(List<float> heights, int start, int end, int at, float mean)
    {
        int n = end - start + 1;
        if (n < 2)
            return mean;

        double sx = 0, sxx = 0, sh = 0, sxh = 0;
        for (int j = start; j <= end; j++)
        {
            double x = j - at;
            double h = heights[j];
            sx += x;
            sxx += x * x;
            sh += h;
            sxh += x * h;
        }

        double det = n * sxx - sx * sx;
        if (det <= 0)
            return mean;
        return (float)((sxx * sh - sx * sxh) / det);
    }

    /// <summary>Where a road met one already laid: two measurements of one held stretch, each at its own worst point.
    /// <see cref="Pull"/>: how far the stretch was pulled from the road's own profile (metres, + up), greatest
    /// in size, at <see cref="PullAt"/> (RoadNetworkGenerator.HeldOffProfile). <see cref="Fill"/>: how far the held road
    /// stands over the ground the road it meets left there (+ fill, - cut), greatest, at <see cref="FillAt"/>: a large one
    /// is a junction ridge (RoadNetworkGenerator.HeldRidges). The two need not be at the same point: a stretch can be
    /// pulled furthest on the other road's surface, where it adds no fill, and stand on its most fill at the edge of
    /// that road's reach. NaN where the measurement is not known (no ground given, or not on this piece).</summary>
    public readonly struct Junction
    {
        public readonly Vector2 PullAt, FillAt;
        public readonly float Pull, Fill;
        /// <summary>Where along the new road: "start", "end" (a held stretch touching that end) or "middle".</summary>
        public readonly string Where;
        public Junction(Vector2 pullAt, float pull, Vector2 fillAt, float fill, string where = "middle")
        { PullAt = pullAt; Pull = pull; FillAt = fillAt; Fill = fill; Where = where; }

        /// <summary>This junction as kept on a piece cut from its road: each measurement whose point lies on the piece
        /// (<paramref name="on"/>), the other unknown (NaN); null when neither does.</summary>
        internal Junction? On(System.Predicate<Vector2> on)
        {
            bool pull = on(PullAt), fill = on(FillAt);
            if (!pull && !fill) return null;
            return new Junction(PullAt, pull ? Pull : float.NaN, FillAt, fill ? Fill : float.NaN, Where);
        }

        /// <summary>This junction on its road run the other way (PlannedPath.Reversed): "start" and "end" swapped.</summary>
        internal Junction Reversed() =>
            new(PullAt, Pull, FillAt, Fill, Where == "start" ? "end" : Where == "end" ? "start" : Where);

        /// <summary><paramref name="junctions"/> as kept on a piece cut from their road (<see cref="On"/>); null when none is.</summary>
        internal static List<Junction>? On(List<Junction>? junctions, System.Predicate<Vector2> on)
        {
            if (junctions == null) return null;
            List<Junction>? kept = null;
            foreach (var j in junctions)
                if (j.On(on) is Junction k) (kept ??= new List<Junction>()).Add(k);
            return kept;
        }
    }

    /// <summary>Every junction of the roads committed this generation (under m_recordGate), for the
    /// generation summary: recorded only with PROCEDURALROADS_TIMINGS (<see cref="DevBuild.Timings"/>).</summary>
    public static readonly List<Junction> Junctions = new();

    /// <summary>How many held stretches a road may let go before it is refused.</summary>
    internal const int HeldLetGoRounds = 4;

    /// <summary>A road's step: how far apart its planned points lie at most (the dense spacing, a quarter of its width), and
    /// the shortest run its grade is judged over (<see cref="WorstOverLimit"/>).</summary>
    internal static float RoadStep(float width) => width / 4f;

    /// <summary>
    /// The index of the step of a held profile furthest over its own limit, or -1: every edge judged against
    /// <see cref="RoadGrade.EdgeLimit"/> (the schedule the landing acceptance kept: a rest, a landing, a pitch; the cap where
    /// none is given), an edge between two held points too (held to the surface of the roads it meets,
    /// <see cref="SurfaceReader"/>, it is this road's step). Judged over at least one road step (<paramref name="step"/>, the
    /// dense spacing): the rise from the point that far back, against the rise each edge between may make, so a centimetre
    /// of stored height over a two-centimetre edge (a held point, a levelled end's split) is not read as a 50 % climb. Float
    /// slack only (<see cref="HeldCapMargin"/>). Where <paramref name="judged"/> is given, only the runs touching one of its
    /// points are judged (a structure's levelled end put back). No edge is judged at another limit than its own: a stretch a
    /// road shares with one it meets (<see cref="OnMetRoads"/>) is that road's, and its schedule says so (RoadPitches.AcceptLanding
    /// keeps no landing or rest of this road's on it, and lays a joined end's landing before it). The one judge of a finished
    /// profile's grade. With <paramref name="over"/>, every step over its limit is added to it (its index), not only the worst. With
    /// <paramref name="built"/>, judged as the built ground is (RoadGrade.BuiltRiseAllowance, RoadGrade.BuiltRunAllowance): a run's rise may
    /// exceed what its edges allow by the rise allowance and its limit over the run allowance.
    /// </summary>
    internal static int WorstOverLimit(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, IReadOnlyList<float>? edgeGrades,
        float cap, float step, bool[]? judged = null, List<int>? over = null, bool built = false)
    {
        int worst = -1;
        float furthest = 0f;
        int n = System.Math.Min(points.Count, heights.Count);
        for (int i = 1; i < n; i++)
        {
            float run = 0f, allowed = 0f;
            bool touches = judged == null || judged[i];
            int j = i;
            while (j > 0 && (run < step || j == i))
            {
                float edge = Vector2.Distance(points[j - 1], points[j]);
                run += edge;
                allowed += RoadGrade.EdgeLimit(edgeGrades, j, cap) * edge;
                j--;
                if (judged != null && judged[j]) touches = true;
            }
            if (!touches || run < 0.001f) continue;
            if (built) allowed += RoadGrade.BuiltRiseAllowance + allowed / run * RoadGrade.BuiltRunAllowance;
            float past = (FloatBits.Abs(heights[i] - heights[j]) - allowed) / run;
            if (past > HeldCapMargin) over?.Add(i);
            if (past > HeldCapMargin && past > furthest) { furthest = past; worst = i; }
        }
        return worst;
    }

    /// <summary>Whether a let-go point would lie on another road's surface (within the two half widths): a road kept at its
    /// own height there would cross that one at a different level, two surfaces mixing, and is refused instead (seen
    /// beside the mountain cave entry at 1950,705).</summary>
    internal static bool LetGoOntoRoad(List<Vector2> points, bool[] letGo, float width)
    {
        for (int i = 0; i < points.Count; i++)
            if (letGo[i] && TryGetRoadHeightWithin(points[i], width, out _, out float near, out float other) && OnItsSurface(near, width, other))
                return true;
        return false;
    }

    /// <summary>Whether a point of a road <paramref name="width"/> wide, <paramref name="near"/> from the nearest point of a
    /// road <paramref name="other"/> wide, lies on that road's surface: within the two half widths, the two surfaces sharing
    /// ground (<see cref="LetGoOntoRoad"/>, <see cref="OnMetRoads"/>).</summary>
    internal static bool OnItsSurface(float near, float width, float other) => near < (width + other) / 2f;

    /// <summary>Let go of the held stretch nearest step <paramref name="i"/> (its whole run of held points): the one
    /// the road's own profile was eased toward and could not reach. False when nothing is held.</summary>
    private static bool LetGoAround(int i, bool[] held, bool[] letGo)
    {
        int at = -1;
        for (int d = 0; d < held.Length && at < 0; d++)
        {
            if (i - 1 - d >= 0 && held[i - 1 - d]) at = i - 1 - d;
            else if (i + d < held.Length && held[i + d]) at = i + d;
        }
        if (at < 0) return false;
        for (int k = at; k >= 0 && held[k]; k--) letGo[k] = true;
        for (int k = at; k < held.Length && held[k]; k++) letGo[k] = true;
        return true;
    }
    /// <summary>Float slack only: a held road's steps are held to the
    /// grade cap itself, with no allowance over it.</summary>
    internal const float HeldCapMargin = 1e-3f;

    /// <summary>The points of a road planned along <paramref name="points"/> (<paramref name="width"/> wide) that lie on the
    /// surface of a road already laid (<see cref="OnItsSurface"/>), read as the road is held to it (<see cref="HoldToNetwork"/>:
    /// the same reader, <see cref="SurfaceReader"/>, over the same band): a stretch the two share is that road's own, where this
    /// road cannot keep a height of its own (<see cref="LetGoOntoRoad"/>). Null where none does. The landing acceptance keeps
    /// no limit of this road's on it, and a joined end's landing begins where the road leaves it (RoadPitches.AcceptLanding).</summary>
    internal static bool[]? OnMetRoads(List<Vector2> points, float width, bool ownSurfaceOnly = false)
    {
        if (!m_initialized || points.Count == 0) return null;
        float band = RoadProfile.Footprint(width);
        SurfaceReader surface = (t_profileSurface ??= new SurfaceReader()).Reset();
        bool[]? on = null;
        for (int i = 0; i < points.Count; i++)
            if (surface.Read(points[i], band, out _, out float near, out float nearWidth)
                && (ownSurfaceOnly ? near <= nearWidth * 0.5f + 1e-3f : OnItsSurface(near, width, nearWidth)))
                (on ??= new bool[points.Count])[i] = true;
        return on;
    }

    [System.ThreadStatic] private static List<Vector2>? t_landingWay;
    [System.ThreadStatic] private static List<bool>? t_landingShared;

    /// <summary>Whether a road coming in along <paramref name="way"/> (from the point it meets the network, outward) has
    /// room for its junction landing where it leaves the road it meets, as the planner lays and judges it: the points on that
    /// road's surface from the junction on are the shared stretch (<see cref="OnItsSurface"/>, <see cref="RoadPitches.SharedRun"/>,
    /// the reading <see cref="OnMetRoads"/> gives the planner), and over the <see cref="RoadRules.JunctionLanding"/> metres
    /// before it every point the road would be held at (within the band <see cref="HoldToNetwork"/> holds over) stands within
    /// <see cref="RoadPitches.JunctionLandingGrade"/> of the height where the road leaves that road. A point past the band is
    /// the road's own, and the landing eases to it. Read every road step (<see cref="RoadStep"/>), stopping as soon as the
    /// verdict is known: the join search asks it on its arrivals (RoadPathfinder.ArrivesLevel). <paramref name="decided"/> is
    /// false where the way ends before the verdict is known (still on the met road, or within the landing): the caller may
    /// give it more of the way in; with none left, the result stands.</summary>
    internal static bool RoomToLandBefore(IReadOnlyList<Vector2> way, float width, RoadRules rules) => RoomToLandBefore(way, width, rules, out _);

    internal static bool RoomToLandBefore(IReadOnlyList<Vector2> way, float width, RoadRules rules, out bool decided)
    {
        decided = true;
        if (!m_initialized || way.Count < 2) return true;
        float band = RoadProfile.Footprint(width), step = RoadStep(width);
        SurfaceReader surface = (t_profileSurface ??= new SurfaceReader()).Reset();
        var points = t_landingWay ??= new List<Vector2>();
        var shared = t_landingShared ??= new List<bool>();
        points.Clear(); shared.Clear();
        float leaveHeight = 0f, leaveAt = 0f, along = 0f;
        bool landing = false;
        for (int seg = 1; seg < way.Count; seg++)
        {
            Vector2 a = way[seg - 1], b = way[seg];
            float len = Vector2.Distance(a, b);
            int n = Mathf.Max(1, Mathf.CeilToInt(len / step));
            for (int k = seg == 1 ? 0 : 1; k <= n; k++)
            {
                Vector2 p = Vector2.Lerp(a, b, k / (float)n);
                if (points.Count > 0) along += Vector2.Distance(points[points.Count - 1], p);
                bool read = surface.Read(p, band, out float h, out float near, out float nearWidth);
                if (!landing)
                {
                    bool on = read && OnItsSurface(near, width, nearWidth);
                    points.Add(p); shared.Add(on);
                    if (on || points.Count == 1) leaveHeight = h;
                    if (on) continue;
                    // Left the met road: the landing begins at the last shared point (none: the junction itself).
                    landing = true;
                    leaveAt = RoadPitches.SharedRun(points, shared, atStart: true);
                }
                else points.Add(p);
                if (!read) return true;
                float from = along - leaveAt;
                if (from > rules.JunctionLanding) return true;
                if (FloatBits.Abs(h - leaveHeight) > RoadPitches.JunctionLandingGrade * from + HeldCapMargin) return false;
            }
        }
        decided = false;
        return true;
    }

    /// <summary>
    /// Where a road comes within reach of a road already laid -- running along it, crossing it,
    /// or the mouth where it joins -- it takes that road's height there: the nearest point's
    /// within its width and the terrain blend on both sides, as far as the terrain writer mixes
    /// the two. Elsewhere it keeps its own profile, eased to and from those held stretches within
    /// each edge's own grade limit, as the grade limiter gave them (<paramref name="edgeGrades"/>:
    /// a rest or a turn landing gentler than the cap, never steeper; <see cref="RoadGrade.Limit"/>),
    /// else at <paramref name="cap"/>; held no lower than <paramref name="floor"/>. The road already laid is never
    /// changed, so the same ground never carries two road surfaces.
    /// </summary>
    internal static List<Junction>? HoldToNetwork(List<Vector2> points, List<float> heights, float width, float cap,
        System.Func<Vector2, float>? ground = null, bool joinedStart = false, bool joinedEnd = false, bool[]? heldOut = null,
        bool[]? letGo = null, IReadOnlyList<float>? edgeGrades = null, float floor = float.NegativeInfinity, List<int>? underFloor = null)
    {
        if (!m_initialized || points.Count == 0) return null;
        float band = RoadProfile.Footprint(width);
        int n = points.Count;
        var held = new bool[n];
        bool any = false;
        List<Junction>? junctions = null;
        // The held stretch being measured: its greatest pull (in size) and greatest fill, each at its own point.
        bool inStretch = false;
        Vector2 pullAt = default, fillAt = default;
        float worstPull = 0f, worstFill = float.NaN;
        int stretchFrom = 0;
        string Where(int to) => stretchFrom == 0 ? (joinedStart ? "start on a road" : "start at a location")
            : to == n - 1 ? (joinedEnd ? "end on a road" : "end at a location") : "middle";
        // The met road's surface, read for this whole profile off one copy of the network (the one reader).
        SurfaceReader surface = (t_profileSurface ??= new SurfaceReader()).Reset();
        for (int i = 0; i < n; i++)
        {
            if ((letGo == null || !letGo[i]) && surface.Read(points[i], band, out float h, out float near, out float nearWidth))
            {
                // Never below this road's own floor (a raised ford's surface, dry land's floor): held to a road below it,
                // it stands on the floor, and its junction record says so. Where the two surfaces touch and that road stands
                // more than a step under the floor, the two do not meet: noted (underFloor) for the caller to let go or refuse.
                if (h < floor && !StairLayout.Walkable(h, floor) && near < (width + nearWidth) / 2f) underFloor?.Add(i);
                h = Mathf.Max(h, floor);
                // Per held stretch, the point the road was pulled furthest from its own profile.
                float pull = h - heights[i];
                // Its fill over the ground the road it meets already left there: that road's own surface
                // within its width, blended out to the ground before roads (RoadNetworkGenerator.GroundBeforeRoads, or the plan's own ground where the caller gave one) over the terrain margin. Against
                // the natural ground, a road running along one laid on a fill counted that road's own
                // embankment as a new junction ridge, and was refused for a ridge it did not make.
                float under = ground == null ? float.NaN
                    : Mathf.Lerp(ground(points[i]), h, RoadProfile.LevelBlend(near, nearWidth));
                // And, measured on its own, the point it stands on the most fill: not where it was pulled furthest.
                float fill = h - under;
                if (!inStretch)
                {
                    inStretch = true; stretchFrom = i;
                    pullAt = fillAt = points[i]; worstPull = pull; worstFill = fill;
                }
                else
                {
                    if (FloatBits.Abs(pull) > FloatBits.Abs(worstPull)) { pullAt = points[i]; worstPull = pull; }
                    if (fill > worstFill) { fillAt = points[i]; worstFill = fill; }
                }
                heights[i] = h; held[i] = true; any = true;
            }
            else if (inStretch)
            {
                (junctions ??= new List<Junction>()).Add(new Junction(pullAt, worstPull, fillAt, worstFill, Where(i - 1)));
                inStretch = false;
            }
        }
        if (inStretch) (junctions ??= new List<Junction>()).Add(new Junction(pullAt, worstPull, fillAt, worstFill, Where(n - 1)));
        if (heldOut != null) System.Array.Copy(held, heldOut, System.Math.Min(n, heldOut.Length));
        if (!any) return junctions;
        // Ease the road's own stretches to the held ones, both ways, each edge within its own limit;
        // its two ends keep the heights they have to meet.
        held[0] = held[n - 1] = true;
        for (int i = 1; i < n; i++)
        {
            if (held[i]) continue;
            float rise = RoadGrade.EdgeLimit(edgeGrades, i, cap) * Vector2.Distance(points[i - 1], points[i]);
            heights[i] = Mathf.Clamp(heights[i], heights[i - 1] - rise, heights[i - 1] + rise);
        }
        for (int i = n - 2; i >= 0; i--)
        {
            if (held[i]) continue;
            float rise = RoadGrade.EdgeLimit(edgeGrades, i + 1, cap) * Vector2.Distance(points[i + 1], points[i]);
            heights[i] = Mathf.Clamp(heights[i], heights[i + 1] - rise, heights[i + 1] + rise);
        }
        return junctions;
    }

    private static int DetectOverlap(List<Vector2> points, float width)
    {
        if (!m_initialized || s_cellsWithRoads == 0)
            return 0;

        int overlapCount = 0;
        float searchRadius = width * RoadConstants.OverlapSearchRadiusMultiplier;
        int me = CrossIslandReads.Me;

        foreach (var point in points)
        {
            Vector2i grid = GetRoadGrid(point.x, point.y);
            
            {
                if (m_roadPoints.TryGetValue(grid, out var existingPoints))
                {
                    foreach (var rp in existingPoints)
                    {
                        if (!rp.Walked) continue; // a staircase's cut or a mound is not a road to meet
                        if (!CrossIslandReads.Sees(me, rp.island)) continue;
                        if (Vector2.Distance(rp.p, point) < searchRadius)
                        {
                            overlapCount++;
                            break;
                        }
                    }
                }
            }
        }

        return overlapCount;
    }

    private static void BlendWithExistingRoads(List<Vector2> points, List<float> heights, float width)
    {
        if (!m_initialized || s_cellsWithRoads == 0)
            return;

        float blendRadius = width * RoadConstants.OverlapBlendRadiusMultiplier;
        int me = CrossIslandReads.Me;

        for (int i = 0; i < points.Count; i++)
        {
            Vector2i grid = GetRoadGrid(points[i].x, points[i].y);
            
            {
                if (m_roadPoints.TryGetValue(grid, out var existingPoints))
                {
                    float totalWeight = 1.0f;
                    float weightedSum = heights[i];
                    
                    foreach (var rp in existingPoints)
                    {
                        if (!rp.Walked) continue; // nor a height to blend toward
                        if (!CrossIslandReads.Sees(me, rp.island)) continue;
                        float dist = Vector2.Distance(rp.p, points[i]);
                        if (dist < blendRadius)
                        {
                            float weight = 1.0f - (dist / blendRadius);
                            weightedSum += rp.h * weight;
                            totalWeight += weight;
                        }
                    }
                    
                    if (totalWeight > 1.0f)
                        heights[i] = weightedSum / totalWeight;
                }
            }
        }
    }

    private static void AddRoadPoint(Dictionary<Vector2i, List<RoadPoint>> roadPoints, Vector2 p, float width, float height, bool paintOnly, int addition = 0, bool cutOnly = false, bool intoLocation = false,
        bool unpainted = false, Vector2? location = null, bool mound = false)
    {
        Vector2i grid = GetRoadGrid(p.x, p.y);
        int radius = Mathf.CeilToInt(width / GridSize);

        for (int y = grid.y - radius; y <= grid.y + radius; y++)
        {
            for (int x = grid.x - radius; x <= grid.x + radius; x++)
            {
                Vector2i cellGrid = new Vector2i(x, y);
                if (InsideRoadGrid(cellGrid, p, width))
                {
                    if (!roadPoints.TryGetValue(cellGrid, out var list))
                    {
                        list = new List<RoadPoint>();
                        roadPoints.Add(cellGrid, list);
                    }
                    list.Add(new RoadPoint(p, width, height, paintOnly, addition, cutOnly, intoLocation, unpainted, location, mound) { island = CrossIslandReads.Tag });
                }
            }
        }
    }

    /// <summary>Whether <paramref name="rp"/>, read in <paramref name="cell"/> by a gather over the cells within
    /// <paramref name="rings"/> of <paramref name="centre"/>, is a copy the gather reads in another of them: a point is filed
    /// in every cell its width reaches (<see cref="AddRoadPoint"/>), always in its own (<see cref="GetRoadGrid"/>), so a
    /// gather takes it from its own cell alone. One whose own cell lies outside the cells read is taken from each that holds
    /// it, as before. The one rule that each stored point enters a gather once (<see cref="GetRoadPointsInZone"/>, the
    /// terrain writer's fit; <see cref="GetRoadPointsNearPosition"/>): a copy weighed a point twice in a zone's fit.</summary>
    private static bool CopyGathered(in RoadPoint rp, Vector2i cell, Vector2i centre, int rings)
    {
        Vector2i home = GetRoadGrid(rp.p.x, rp.p.y);
        return (home.x != cell.x || home.y != cell.y)
            && System.Math.Abs(home.x - centre.x) <= rings && System.Math.Abs(home.y - centre.y) <= rings;
    }

    private static bool InsideRoadGrid(Vector2i grid, Vector2 p, float r)
    {
        Vector2 gridCenter = new Vector2(grid.x * GridSize, grid.y * GridSize);
        Vector2 delta = p - gridCenter;
        float halfGrid = GridSize / 2f;
        return FloatBits.Abs(delta.x) < r + halfGrid && FloatBits.Abs(delta.y) < r + halfGrid;
    }

    private static void MergePoints(Dictionary<Vector2i, List<RoadPoint>> tempPoints,float? committedLength=null,bool initialize=false)
    {
        RoadNetworkGenerator.IslandNetworkChanged();
        m_roadCacheLock.EnterWriteLock();
        try
        {
            int added=0;
            foreach(var points in tempPoints.Values) added=checked(added+points.Count);
            int total=checked(m_storedPointRecords+added);
            // A hidden island's length waits for its show: the published network's is the game's.
            int tag=CrossIslandReads.Tag;
            bool staged=committedLength.HasValue && CrossIslandReads.IsHidden(tag);
            float? length=staged ? m_committedPathLength : AddCommittedLength(m_committedPathLength,committedLength);
            float stagedLength=0f;
            if(staged) stagedLength=AddCommittedLength(s_stagedLength.TryGetValue(tag, out float was) ? was : 0f,committedLength)!.Value;
            NoteFiled(tempPoints);
            int cells=s_cellsWithRoads;
            foreach (var kvp in tempPoints)
            {
                if (m_roadPoints.TryGetValue(kvp.Key, out var existing))
                {
                    var combined = new RoadPoint[existing.Length + kvp.Value.Count];
                    Array.Copy(existing, combined, existing.Length);
                    kvp.Value.CopyTo(combined, existing.Length);
                    m_roadPoints[kvp.Key] = combined;
                }
                else
                {
                    m_roadPoints[kvp.Key] = kvp.Value.ToArray();
                    cells++;
                }
            }
            
#if ROADS_TESTS
            BeforeStatisticsPublication?.Invoke();
#endif
            m_storedPointRecords=total;
            m_committedPathLength=length;
            if(staged) s_stagedLength[tag]=stagedLength;
            // A first cut or levelled support is a real, queryable grid too, before settlement or a save/load.
            if(initialize || added>0) m_initialized=true;
            s_cellsWithRoads = cells;
        }
        finally
        {
            m_roadCacheLock.ExitWriteLock();
        }
    }

    private static float? AddCommittedLength(float? current,float? addition)
    {
        if(!addition.HasValue) return current;
        if(!ManualRoadDraft.IsFinite(addition.Value) || addition.Value<0) throw new ArgumentException("Invalid committed path length.");
        if(!current.HasValue) return null;
        float result=current.Value+addition.Value;
        if(!ManualRoadDraft.IsFinite(result)) throw new OverflowException("Committed path length overflow.");
        return result;
    }

    /// <summary>The points stored in one 64 m grid cell (<see cref="GetRoadGrid"/>), or null: RoadRide reads its lines from
    /// these. Lock-free like every point lookup.</summary>
    internal static RoadPoint[]? CellPoints(Vector2i cell) => m_roadPoints.TryGetValue(cell, out var points) ? points : null;

    public static Vector2i GetRoadGrid(float wx, float wy)
    {
        int x = Mathf.FloorToInt((wx + GridSize / 2f) / GridSize);
        int y = Mathf.FloorToInt((wy + GridSize / 2f) / GridSize);
        return new Vector2i(x, y);
    }

    /// <summary>The road weight at a point: how much of a road covers it and how wide that road is.
    /// Lock-free: a commit replaces a cell's array, never edits it.</summary>
    public static void GetRoadWeight(float wx, float wy, out float weight, out float width)
    {
        Vector2i grid = GetRoadGrid(wx, wy);

        RoadPoint[]? points;
        m_roadPoints.TryGetValue(grid, out points);

        if (points == null)
        {
            weight = 0f;
            width = 0f;
            return;
        }
        GetWeight(points, wx, wy, out weight, out width);
    }

    /// <summary>Whether <see cref="GetRoadWeight"/> gives this point a weight above zero: the first point of the cell that
    /// weighs anything answers, without the widest weight being sought.</summary>
    public static bool AnyRoadAt(float wx, float wy)
    {
        if (!m_roadPoints.TryGetValue(GetRoadGrid(wx, wy), out RoadPoint[]? points)) return false;
        Vector2 pos = new Vector2(wx, wy);
        int me = CrossIslandReads.Me;
        int skipped = 0;
        for (int i = 0; i < points.Length; i++)
        {
            RoadPoint rp = points[i];
            if (!rp.Walked) continue;
            float sqrDist = Vector2.SqrMagnitude(rp.p - pos);
            float halfWidth = rp.w * 0.5f;
            if (!(sqrDist < halfWidth * halfWidth)) continue;
            if (!CrossIslandReads.Sees(me, rp.island)) { skipped = rp.island; continue; }
            float normalizedDist = Mathf.Sqrt(sqrDist) / halfWidth;
            if (normalizedDist < RoadConstants.EdgeFalloffStart) return true;
            // The same arithmetic as GetWeight: at the very edge the falloff can round to nothing.
            float edgeT = (normalizedDist - RoadConstants.EdgeFalloffStart) / (1f - RoadConstants.EdgeFalloffStart);
            if (1f - Smoothstep(edgeT) > 0f) return true;
        }
        if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Points, skipped, pos);
        return false;
    }

    private static void GetWeight(RoadPoint[] points, float wx, float wy, out float weight, out float width)
    {
        Vector2 pos = new Vector2(wx, wy);
        float bestWeight = 0f;
        float bestWidth = 0f;
        int me = CrossIslandReads.Me;

        for (int i = 0; i < points.Length; i++)
        {
            RoadPoint rp = points[i];
            if (!rp.Walked) continue; // a staircase's cut or a mound is not painted road
            if (!CrossIslandReads.Sees(me, rp.island)) continue;
            float sqrDist = Vector2.SqrMagnitude(rp.p - pos);
            float halfWidth = rp.w * 0.5f;
            float halfWidthSqr = halfWidth * halfWidth;

            if (sqrDist < halfWidthSqr)
            {
                float dist = Mathf.Sqrt(sqrDist);
                float normalizedDist = dist / halfWidth;
                
                float pointWeight;
                if (normalizedDist < RoadConstants.EdgeFalloffStart)
                {
                    pointWeight = 1f;
                }
                else
                {
                    float edgeT = (normalizedDist - RoadConstants.EdgeFalloffStart) / (1f - RoadConstants.EdgeFalloffStart);
                    pointWeight = 1f - Smoothstep(edgeT);
                }

                if (pointWeight > bestWeight)
                {
                    bestWeight = pointWeight;
                    bestWidth = rp.w;
                }
            }
        }

        weight = bestWeight;
        width = bestWidth;
    }

    private static float Smoothstep(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// How far outside a zone a road point can still change the zone's
    /// terrain: its leveled footprint (half the width plus the blend margin),
    /// or its full width, whichever is more. A zone's own compiler holds its
    /// border vertices, and the zone next door holds the same vertices in its
    /// own; both must see every point that reaches them, or they compute
    /// different heights for the same place and the road steps at the seam.
    /// The full width alone, used before, fell short for roads narrower than
    /// 4 m (a 2 m road reaches 3 m). From 4 m up the two agree and nothing changes.
    /// </summary>
    public static float ZoneReach(float width) =>
        Mathf.Max(width, RoadTerrainModifier.GatherRadius(width));

    /// <summary>Whether the zone at <paramref name="zonePos"/> gathers a road point for its terrain write: the point within
    /// its reach of the zone's square (<see cref="ZoneReach"/>; a staircase's cut only its cut and batter and a vertex
    /// spacing, <see cref="RoadTerrainModifier.CutReach"/>: gathered wider, a zone it never touches waits for it forever,
    /// unstamped). <see cref="GetRoadPointsInZone"/>'s test, and the finished-ground predictor's for a road not stored yet
    /// (<see cref="RoadTerrainModifier.AsStored"/>).</summary>
    internal static bool Gathers(Vector3 zonePos, in RoadPoint rp)
    {
        float reach = RoadConstants.HalfZoneSize + (rp.cutOnly ? RoadTerrainModifier.CutReach(rp.w) + RoadTerrainModifier.CutGatherPad : ZoneReach(rp.w));
        return rp.p.x >= zonePos.x - reach && rp.p.x <= zonePos.x + reach && rp.p.y >= zonePos.z - reach && rp.p.y <= zonePos.z + reach;
    }

    /// <summary>Every road point that can change the zone's terrain (within its reach of the zone: <see cref="ZoneReach"/>, a
    /// staircase's cut its own), each stored point once (<see cref="CopyGathered"/>): the points the terrain writer fits the
    /// zone's vertices from.</summary>
    public static List<RoadPoint> GetRoadPointsInZone(Vector2s zoneID)
    {
        List<RoadPoint> result = new List<RoadPoint>();
        
        if (!m_initialized)
            return result;

        Vector3 zonePos = ZoneSystem.GetZonePos(zoneID);
        Vector2i grid = GetRoadGrid(zonePos.x, zonePos.z);
        int me = CrossIslandReads.Me;

        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    Vector2i checkGrid = new Vector2i(grid.x + dx, grid.y + dy);
                    if (m_roadPoints.TryGetValue(checkGrid, out var points))
                    {
                        foreach (var rp in points)
                        {
                            if (!CrossIslandReads.Sees(me, rp.island)) continue;
                            if (Gathers(zonePos, rp) && !CopyGathered(rp, checkGrid, grid, 1)) result.Add(rp);
                        }
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Every zone for which GetRoadPointsInZone is not empty (of a point an append after the first <paramref name="after"/>
    /// brought; -1: of any): the zones a road writes terrain into. Read from the points: a zone gathers from the cells round it
    /// alone, so each cell's points are asked of its own zone and the eight round it, by that gather's own test
    /// (<see cref="Gathers"/>), until each is known.
    /// </summary>
    public static HashSet<Vector2s> GetZonesWithRoadPoints(int after = -1)
    {
        var zones = new HashSet<Vector2s>();
        if (!m_initialized)
            return zones;

        CrossIslandReads.View view = CrossIslandReads.Capture();
        var round = new List<(Vector2s zone, Vector3 at)>(9);
        m_roadCacheLock.EnterReadLock();
        try
        {
            foreach (KeyValuePair<Vector2i, RoadPoint[]> cell in CellsSince(after))
            {
#if ROADS_TESTS
                System.Threading.Interlocked.Add(ref PointsCountedForTests, cell.Value.Length);
#endif
                round.Clear();
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        var zone = new Vector2s(cell.Key.x + dx, cell.Key.y + dy);
                        if (!zones.Contains(zone)) round.Add((zone, ZoneSystem.GetZonePos(zone)));
                    }
                foreach (RoadPoint rp in cell.Value)
                {
                    if (round.Count == 0) break;
                    if (rp.addition <= after || !view.Sees(rp.island)) continue;
                    for (int i = round.Count - 1; i >= 0; i--)
                        if (Gathers(round[i].at, rp)) { zones.Add(round[i].zone); round.RemoveAt(i); }
                }
            }
        }
        finally
        {
            m_roadCacheLock.ExitReadLock();
        }
        return zones;
    }

    /// <summary>
    /// The surface of the road nearest (<paramref name="x"/>, <paramref name="z"/>) within <paramref name="reach"/>, or NaN
    /// where there is none: the finished ground a player stands on there, known before its zone loads (for aiming a
    /// teleport through cli_call; the generator's ground lies far over a road's cut).
    /// </summary>
    public static float RoadHeightAt(float x, float z, float reach) =>
        TryGetRoadHeightWithin(new Vector2(x, z), reach, out float height) ? height : float.NaN;

    /// <summary>The stored height of the nearest road point within <paramref name="reach"/>, without allocating a
    /// census; false when there is none.</summary>
    public static bool TryGetRoadHeightWithin(Vector2 position, float reach, out float height) =>
        TryGetRoadHeightWithin(position, reach, out height, out _, out _);

    /// <summary><see cref="TryGetRoadHeightWithin(Vector2, float, out float)"/> on the network as it will stand once a road's
    /// <paramref name="proposed"/> changes are made: the nearest road point at the height they raise it to.</summary>
    internal static bool TryGetRoadHeightWithin(Vector2 position, float reach, out float height, RoadNetworkGenerator.Proposed? proposed) =>
        TryGetRoadHeightWithin(position, reach, out height, out _, out _, proposed);

    /// <param name="distance">How far the nearest road point is.</param>
    /// <param name="width">That point's road width.</param>
    public static bool TryGetRoadHeightWithin(Vector2 position, float reach, out float height, out float distance, out float width) =>
        TryGetRoadHeightWithin(position, reach, out height, out distance, out width, null, painted: false);

    /// <param name="painted">Only painted road: not the unpainted ground levelled under a structure's start pad.</param>
    internal static bool TryGetRoadHeightWithin(Vector2 position, float reach, out float height, out float distance, out float width,
        bool painted) =>
        TryGetRoadHeightWithin(position, reach, out height, out distance, out width, null, painted);

    private static bool TryGetRoadHeightWithin(Vector2 position, float reach, out float height, out float distance, out float width,
        RoadNetworkGenerator.Proposed? proposed, bool painted = false) =>
        (t_surface ??= new SurfaceReader()).Reset(proposed).Read(position, reach, out height, out distance, out width, painted);

    /// <summary>A thread's own <see cref="SurfaceReader"/> for one read (<see cref="TryGetRoadHeightWithin(Vector2, float, out float, out float, out float)"/>),
    /// and one for a profile read point by point (<see cref="HoldToNetwork"/>), so neither allocates once warm.</summary>
    [System.ThreadStatic] private static SurfaceReader? t_surface, t_profileSurface;

    /// <summary>
    /// The one reader of a met road's height: the road nearest a position within a reach, its walked surface (<see cref="RoadPoint.Walked"/>:
    /// a waded ford's painted bed too, which a road ending on it was never held to and stood 0.8 m over), and its surface there as the
    /// terrain writer fits it (<see cref="RoadTerrainModifier.SurfaceAlong"/>: the line along the road through its points that
    /// reach its nearest one, read at that point and carried along the road to the position's place along it). Not the
    /// nearest point's own height: a road held to another at its own spacing read that road in steps of that road's spacing,
    /// past the cap. Only that road's points enter the fit: a neighbour within a step of the cap of the nearest point's
    /// height over their distance (<see cref="RoadGrade.Configured"/>, float slack only), never a road crossing or passing at
    /// another height, whose surface the fit would otherwise mix in. Every reader of the fact reads it here: a road held to the
    /// network (<see cref="HoldToNetwork"/>), the height a road's joined end meets (<see cref="PlanRoadPathCore"/>), the join
    /// search's level arrival (RoadPathfinder.ArrivesLevel), a road beside another (RoadBeside), the end reader before a road
    /// is stored (RoadTerrainModifier.RoadHeightNear), <see cref="RoadHeightAt"/>, a junction fill's height on the road it meets
    /// (RoadJunctionFillet) and a crossing's bank height on the network's lines (RoadRide.Lines).
    /// The network is read from one local copy of the grid for the reader's whole profile, and each road point it reads is laid
    /// out for the fit once per profile (<see cref="RoadTerrainModifier.FitPoints"/>), with nothing allocated per read once warm
    /// (it runs in the search, under the game's Mono).
    /// </summary>
    internal sealed class SurfaceReader
    {
        private ConcurrentDictionary<Vector2i, RoadPoint[]>? m_cells;
        private List<RoadPoint>? m_over;
        private bool m_ready;
        private RoadNetworkGenerator.Proposed? m_proposed;
        private int m_me;
        private readonly RoadTerrainModifier.FitPoints m_fit = new();
        private readonly Dictionary<Vector3, int> m_laid = new(LaidKey.Instance);
        private int[] m_only = new int[16];
        private int[] m_stamp = new int[16];
        private int m_read;

        /// <summary>Starts a profile on the network as it stands (once a road's <paramref name="proposed"/> changes are made,
        /// where given): one local copy of the grid for every read until the next reset.</summary>
        internal SurfaceReader Reset(RoadNetworkGenerator.Proposed? proposed = null)
        {
            m_cells = m_roadPoints; m_over = null; m_ready = m_initialized;
            return Begin(proposed);
        }

        /// <summary>Starts a profile over <paramref name="points"/> alone (the network as it will stand once a road not stored
        /// yet is: RoadTerrainModifier.RoadHeightNear).</summary>
        internal SurfaceReader ResetOver(List<RoadPoint> points)
        {
            m_cells = null; m_over = points; m_ready = true;
            return Begin(null);
        }

        private SurfaceReader Begin(RoadNetworkGenerator.Proposed? proposed)
        {
            m_proposed = proposed; m_me = CrossIslandReads.Me;
            m_fit.Clear(); m_laid.Clear();
            return this;
        }

        private RoadPoint Raised(RoadPoint point) => m_proposed != null ? m_proposed.AsRaised(point, m_me) : point;

        /// <summary>The road nearest <paramref name="position"/> within <paramref name="reach"/>: its surface there
        /// (<paramref name="height"/>), how far its nearest point is (<paramref name="distance"/>) and that point's road
        /// width (<paramref name="width"/>); false when there is none. With <paramref name="painted"/>, only painted road
        /// counts (not an unpainted start pad levelled under a staircase's first pieces).</summary>
        internal bool Read(Vector2 position, float reach, out float height, out float distance, out float width, bool painted = false)
        {
            height = 0f; distance = float.PositiveInfinity; width = 0f;
            if (!m_ready || reach < 0) return false;
            float best = reach * reach;
            bool found = false;
            RoadPoint nearest = default;
            int skipped = 0;
            if (m_over != null)
            {
                foreach (var point in m_over)
                {
                    float d = (point.p - position).sqrMagnitude;
                    if (d <= best && point.Walked && (!painted || !point.unpainted)) { best = d; found = true; nearest = point; }
                }
            }
            else
            {
                int radius = RingRadius(reach);
                Vector2i center = GetRoadGrid(position.x, position.y);
                for (int x = -radius; x <= radius; x++)
                    for (int y = -radius; y <= radius; y++)
                        if (m_cells!.TryGetValue(new Vector2i(center.x + x, center.y + y), out var points))
                            foreach (var point in points)
                            {
                                float d = (point.p - position).sqrMagnitude;
                                if (d <= best && point.Walked && (!painted || !point.unpainted))
                                {
                                    if (!CrossIslandReads.Sees(m_me, point.island)) { skipped = point.island; continue; }
                                    best = d; found = true; nearest = point;
                                }
                            }
                if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Points, skipped, position);
            }
            if (!found) return false;
            distance = Mathf.Sqrt(best);
            width = nearest.w;
            RoadPoint at = Raised(nearest);
            // Its road's points that may reach it in the fit, each once (a point is filed in every cell within its width).
            if (++m_read == int.MaxValue) { System.Array.Clear(m_stamp, 0, m_stamp.Length); m_read = 1; }
            int count = 0;
            float cap = RoadGrade.Configured;
            if (m_over != null)
            {
                foreach (var point in m_over)
                    if (!painted || !point.unpainted) Neighbour(point, at, cap, ref count);
            }
            else
            {
                // The widest a point's fit reaches, in cells round the nearest point's own; a cell farther off is passed over.
                float far = RoadTerrainModifier.FitReach(Mathf.Max(width, s_widestFit));
                int radius = Mathf.CeilToInt(far / GridSize);
                Vector2i center = GetRoadGrid(at.p.x, at.p.y);
                for (int x = -radius; x <= radius; x++)
                    for (int y = -radius; y <= radius; y++)
                    {
                        var cell = new Vector2i(center.x + x, center.y + y);
                        float bx = Mathf.Max(0f, FloatBits.Abs(at.p.x - cell.x * GridSize) - GridSize / 2f);
                        float by = Mathf.Max(0f, FloatBits.Abs(at.p.y - cell.y * GridSize) - GridSize / 2f);
                        if (bx * bx + by * by > far * far || !m_cells!.TryGetValue(cell, out var points)) continue;
                        foreach (var point in points)
                            if (CrossIslandReads.Sees(m_me, point.island) && (!painted || !point.unpainted)) Neighbour(point, at, cap, ref count);
                    }
            }
            height = RoadTerrainModifier.SurfaceAlong(m_fit, m_only, count, at.p, position);
            return true;
        }

        /// <summary>Takes <paramref name="point"/> into the fit at <paramref name="at"/> where it is walked road of the same kind
        /// (levelled road with levelled road, a wade's painted bed with its bed), may reach it
        /// (<see cref="RoadTerrainModifier.FitReach(float, float)"/>) and is on its road: within the cap of its height over
        /// their distance.</summary>
        private void Neighbour(RoadPoint point, in RoadPoint at, float cap, ref int count)
        {
            if (!point.Walked || point.Levelled != at.Levelled) return;
            float d2 = (point.p - at.p).sqrMagnitude;
            float far = RoadTerrainModifier.FitReach(point.w);
            if (d2 >= far * far) return;
            point = Raised(point);
            if (FloatBits.Abs(point.h - at.h) > cap * Mathf.Sqrt(d2) + HeldCapMargin) return;
            var key = new Vector3(point.p.x, point.p.y, point.h);
            if (!m_laid.TryGetValue(key, out int k))
            {
                k = m_fit.Add(point);
                m_laid[key] = k;
                if (m_stamp.Length <= k) System.Array.Resize(ref m_stamp, System.Math.Max(2 * m_stamp.Length, k + 1));
            }
            if (m_stamp[k] == m_read) return;
            m_stamp[k] = m_read;
            if (m_only.Length <= count) System.Array.Resize(ref m_only, 2 * m_only.Length);
            m_only[count++] = k;
        }

        /// <summary><see cref="m_laid"/>'s comparer: a point's place and height, each compared as float.Equals compares it (as the
        /// game's Vector3.Equals and the offline double's field by field do), hashed on all three. The offline double has no hash of
        /// its own, so a lookup boxed the key and hashed it by reflection on its first field alone.</summary>
        private sealed class LaidKey : IEqualityComparer<Vector3>
        {
            public static readonly LaidKey Instance = new();
            public bool Equals(Vector3 a, Vector3 b) => a.x.Equals(b.x) && a.y.Equals(b.y) && a.z.Equals(b.z);
            public int GetHashCode(Vector3 p) => unchecked((p.x.GetHashCode() * 73856093) ^ (p.y.GetHashCode() * 19349663) ^ (p.z.GetHashCode() * 83492791));
        }
    }

    /// <param name="minHeight">Only road whose surface stands this high or higher ...</param>
    /// <param name="maxHeight">... and this high or lower.</param>
    /// <param name="painted">Only painted road: not the unpainted ground levelled under a structure's start
    /// (<see cref="RoadPoint.unpainted"/>: a staircase's start pad, the ground under a deck's end).</param>
    public static bool TryGetRoadWithin(Vector2 position, float reach, out Vector2 nearest, System.Func<Vector2, bool>? allowed = null,
        float minHeight = float.NegativeInfinity, float maxHeight = float.PositiveInfinity, bool painted = false) =>
        TryGetNearestPoint(position, reach, out nearest, new PointMatch(minHeight, maxHeight, painted), allowed);

    /// <summary>The ground a road meeting the network is judged on (at grade, arriving level, branching off a trunk): the
    /// levelled ground before roads (RoadNetworkGenerator.GroundBeforeRoads: the ground the game renders, as the Locations placed before roads leave it), which the roads' junctions are measured
    /// over. One owner for the join search (RoadPathfinder) and the trunk branch (RoadNetworkGenerator.TrunkBranch): the
    /// search read the world generator's raw height, which differs near biome borders.</summary>
    internal static float JunctionGround(Vector2 p, WorldGenerator world) => RoadNetworkGenerator.GroundBeforeRoads(p.x, p.y, world);

    /// <summary>
    /// The nearest road point within <paramref name="reach"/> whose surface is within
    /// <paramref name="maxStep"/> of <paramref name="groundHere"/>, the ground a road arriving here
    /// stands on: a junction a road can join at grade. One on a fill or in a cut beside it is not
    /// (a junction at 896,4416 created a large earthwork ridge that
    /// looked bad: junctions are planned where the terrain can support them).
    /// </summary>
    public static bool TryGetRoadAtGradeWithin(Vector2 position, float reach, float groundHere, float maxStep, out Vector2 nearest,
        System.Func<Vector2, bool>? allowed = null) =>
        TryGetNearestPoint(position, reach, out nearest, new PointMatch(groundHere, maxStep), allowed);

    /// <summary>
    /// If <paramref name="junction"/> lies within <paramref name="maxReach"/> along a stored road of a true non-location,
    /// non-structure dead-end (and is not already at a dead-end), snaps the join target onto that dead-end so a joining road
    /// meets the end cleanly as one smooth bend instead of leaving a short ~2–8 m T-junction dead-end nub.
    /// Returns false (keeping <paramref name="junction"/>) when no such dead-end exists, or when the dead-end fails
    /// <paramref name="allowed"/>, location clearance, or grade (<paramref name="maxStep"/>).
    /// </summary>
    internal static bool TrySnapNearDeadEnd(Vector2 junction, float maxReach, float groundHere, float maxStep,
        System.Func<Vector2, bool>? allowed, out Vector2 deadEnd)
    {
        Vector2 snapped = junction;
        bool Takes(Vector2 end, float height)
        {
            if (maxStep > 0f && !float.IsNaN(groundHere) && FloatBits.Abs(height - groundHere) > maxStep) return false;
            if (!TryGetRoadWithin(end, 0.5f, out Vector2 exact, allowed, painted: true)) return false;
            snapped = exact;
            return true;
        }
        bool found = LooseEnd(junction, maxReach, Takes, unbranched: false, out _);
        deadEnd = found ? snapped : junction;
        return found;
    }

    /// <summary>How long a stub, at most, a road a player or an admin asks for goes on from its end to spare (<see cref="StubPast"/>).</summary>
    internal const float StubReach = 32f;

    /// <summary>
    /// The metres of road a road that joins at <paramref name="at"/> leaves past it, to a loose end (<see cref="LooseEnd"/>) within
    /// <see cref="StubReach"/>, and that end: a road from there is as good to its player as one from here that much shorter. Zero where there is none, at the
    /// end itself, and where a road joins the stretch already, whose stub it is.
    /// </summary>
    internal static float StubPast(Vector2 at, out Vector2 end)
    {
        Vector2 there = at;
        bool Takes(Vector2 p, float height) { there = p; return true; }
        float left = LooseEnd(at, StubReach, Takes, unbranched: true, out float metres) ? metres : 0f;
        end = there;
        return left;
    }

    /// <summary>Road or a structure off the road's own line at <paramref name="p"/>, on ground a road joining here would lie on.</summary>
    private static bool RoadBesideLine(RoadRide.Lines lines, Vector2 p, Vector2 along, float height)
    {
        Vector2 across = new(-along.y, along.x);
        return lines.Nearest(p + across * 2.5f, 1.75f, out _, height: height, paintOnly: false, structures: true)
            || lines.Nearest(p - across * 2.5f, 1.75f, out _, height: height, paintOnly: false, structures: true);
    }

    /// <summary>Whether a road that ends at <paramref name="end"/>, heading <paramref name="outward"/>, ends loose there (<see cref="LooseEnd"/>): no road or
    /// structure goes on ahead or branches off, nor is it in a location's footprint or clearance (door arrivals and trimmed arrivals). A survey asks the
    /// server's answer beside the roads (<see cref="UseLooseEnds"/>).</summary>
    private static bool EndsLoose(RoadRide.Lines lines, Vector2 end, Vector2 outward, float height) =>
        !lines.Nearest(end + outward * 2.25f, 1.75f, out _, height: height, paintOnly: false, structures: true)
        && !RoadBesideLine(lines, end, outward, height)
        && (t_looseEnds is { } told ? told.Exists(p => (p - end).sqrMagnitude < 1f)
            : !RoadLocationProtection.Contains(end) && !RoadLocationProtection.BlocksSegment(end, end, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), default));

    [System.ThreadStatic] private static List<Vector2>? t_looseEnds;

    /// <summary>On this thread, until disposed: only these ends are loose, as the server that builds the road told them (<see cref="LooseEndsNear"/>).</summary>
    internal static System.IDisposable UseLooseEnds(List<Vector2> told)
    {
        List<Vector2>? before = t_looseEnds;
        t_looseEnds = told;
        return new Undoing(() => t_looseEnds = before);
    }

    /// <summary>Which laid ends are loose, or not (null), each worked out the first time a snapshot reaches it on this network (<see cref="RoadNetworkVersion"/>) with these
    /// locations (<see cref="RoadLocationProtection.Revision"/>). Main thread.</summary>
    private static readonly Dictionary<Vector2, Vector2?> s_looseEnds = new();
    private static (int network, int locations) s_looseEndsOf;

    /// <summary>The loose ends (<see cref="LooseEnd"/>) of the laid roads in the square <paramref name="reach"/> either way of <paramref name="centre"/>, at most so many.
    /// Main thread.</summary>
    internal static List<Vector2> LooseEndsNear(Vector2 centre, float reach, int most)
    {
        var loose = new List<Vector2>();
        if (!m_initialized) return loose;
        List<Vector2> ends = LaidEndsNear(centre, reach * 1.5f).ConvertAll(laid => laid.Point);
        ends.RemoveAll(p => Mathf.Abs(p.x - centre.x) > reach || Mathf.Abs(p.y - centre.y) > reach);
        RoadLocationProtection.Prime();
        // Without the locations none is known to be loose, and nothing is kept of it.
        if (RoadLocationProtection.InstalledButUnprepared) return loose;
        var now = (RoadNetworkVersion, RoadLocationProtection.Revision);
        if (s_looseEndsOf != now) s_looseEnds.Clear();
        s_looseEndsOf = now;
        List<Vector2> ask = ends.FindAll(p => !s_looseEnds.ContainsKey(p));
        RoadRide.Lines? lines = ask.Count > 0 ? RoadRide.Around(ask, 2f * RoadConstants.RoadWidth) : null;
        foreach (Vector2 at in ask)
            s_looseEnds[at] = lines!.Nearest(at, 1f, out RoadRide.Hit end, paintOnly: false, structures: false) && end.HasHeading
                && (EndsLoose(lines, end.At, end.Dir, end.Height) || EndsLoose(lines, end.At, -end.Dir, end.Height)) ? end.At : null;
        foreach (Vector2 at in ends)
            if (loose.Count < most && s_looseEnds[at] is Vector2 end) loose.Add(end);
        return loose;
    }

    /// <summary>
    /// Whether a road planned along <paramref name="points"/> goes on, at its start or its end, from another road's loose end there (<see cref="LooseEnd"/>),
    /// so that the slope runs on (<see cref="RoadRules.RunsOnFromLooseEnds"/>): not where it turns back there as a road turns on a switchback
    /// (<see cref="RoadSwitchbacks.Switchback"/>), which is level. <paramref name="climbed"/>: how far that road climbs to the end (over 0) or falls to it
    /// without a rest, as <see cref="RoadPitches.PlacePitches"/> goes on from it.
    /// </summary>
    internal static bool GoesOn(IReadOnlyList<Vector2> points, bool atStart, RoadRules rules, out float climbed)
    {
        climbed = 0f;
        if (!rules.RunsOnFromLooseEnds || !m_initialized || points.Count < 2) return false;
        float width = RoadConstants.RoadWidth, back = rules.EaseEveryMax + 2f * rules.EaseMax;
        Vector2 at = points[atStart ? 0 : points.Count - 1], next = at;
        for (int k = 1; k < points.Count && Vector2.Distance(at, next) < width; k++) next = points[atStart ? k : points.Count - 1 - k];
        var lines = RoadRide.Around(new[] { at }, back + width * 2f);
        if (!lines.Nearest(at, 1f, out RoadRide.Hit end, paintOnly: false, structures: false) || !end.HasHeading) return false;
        foreach (float sign in new[] { 1f, -1f })
        {
            Vector2 outward = end.Dir * sign;
            if (!EndsLoose(lines, end.At, outward, end.Height)) continue;
            Vector2 on = (next - at).normalized;
            if (System.Math.Acos(Mathf.Clamp(Vector2.Dot(on, outward), -1f, 1f)) >= RoadSwitchbacks.Switchback) return false;
            // The other road, back from its end.
            var line = new List<Vector2> { end.At };
            var heights = new List<float> { end.Height };
            Vector2 dir = -outward, cur = end.At;
            float h = end.Height;
            for (float walked = 0f; walked < back;)
            {
                if (!lines.Nearest(cur + dir, width * 0.5f, out RoadRide.Hit there, dir, h, paintOnly: false, structures: false)
                    || Vector2.Dot(there.At - cur, dir) < 0.25f) break;
                walked += Vector2.Distance(cur, there.At);
                (cur, h) = (there.At, there.Height);
                if (there.HasHeading) dir = Vector2.Dot(there.Dir, dir) >= 0f ? there.Dir : -there.Dir;
                line.Add(cur); heights.Add(h);
            }
            climbed = -RoadPitches.Unrested(line, heights, fromStart: true);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a road ends loose within <paramref name="maxReach"/> metres along it from <paramref name="at"/>, at the nearest end
    /// <paramref name="takes"/> says (null: any; its height given with it), and how far that is. Loose: no road or structure goes on from
    /// there or joins it, and it is at no location. False at a loose end itself. The one answer to what a road's loose end is.
    /// <paramref name="unbranched"/>: with no road or structure joining on the way there either.
    /// </summary>
    private static bool LooseEnd(Vector2 at, float maxReach, System.Func<Vector2, float, bool>? takes, bool unbranched, out float metres)
    {
        metres = 0f;
        if (!m_initialized || maxReach <= 0.5f) return false;
        if (RoadLocationProtection.Contains(at)) return false;

        float width = RoadConstants.RoadWidth;
        using RoadRide.Lease lease = RoadRide.RentAround(at, maxReach + width * 2f);
        RoadRide.Lines lines = lease.Lines;
        if (!lines.Nearest(at, width * 0.5f, out RoadRide.Hit startHit, paintOnly: false, structures: false) || !startHit.HasHeading)
            return false;

        float bestDist = float.PositiveInfinity;
        for (int dirIdx = 0; dirIdx < 2; dirIdx++)
        {
            float sign = dirIdx == 0 ? 1f : -1f;
            Vector2 cur = startHit.At;
            float curH = startHit.Height;
            Vector2 stepDir = startHit.Dir * sign;
            float walked = 0f;
            bool hitEnd = false;

            while (walked <= maxReach + 0.5f)
            {
                Vector2 probe = cur + stepDir * 1f;
                bool found = lines.Nearest(probe, width * 0.5f, out RoadRide.Hit next, stepDir, curH, paintOnly: false, structures: true);
                if (found && next.Structure) { hitEnd = false; break; }
                if (found && Vector2.Dot(next.At - cur, stepDir) >= 0.25f)
                {
                    walked += Vector2.Distance(cur, next.At);
                    cur = next.At;
                    curH = next.Height;
                    if (next.HasHeading)
                        stepDir = Vector2.Dot(next.Dir, stepDir) >= 0f ? next.Dir : -next.Dir;
                    if (unbranched && RoadBesideLine(lines, cur, stepDir, curH)) break;
                    continue;
                }
                hitEnd = true;
                break;
            }

            if (!hitEnd) continue;
            // Already right at a dead-end in this direction: keep the current junction rather than snapping to the opposite end of a tiny segment.
            if (walked <= 0.5f) return false;
            if (walked > maxReach) continue;

            if (!EndsLoose(lines, cur, stepDir, curH)) continue;
            if (walked >= bestDist || takes != null && !takes(cur, curH)) continue;
            bestDist = walked;
        }

        if (float.IsPositiveInfinity(bestDist)) return false;
        metres = bestDist;
        return true;
    }

    /// <summary>Which stored points <see cref="TryGetNearestPoint"/> looks for: walked ones between two heights (painted ones alone
    /// where asked), or road at grade. A value, not a delegate: it is asked at every point the searches and layouts judge.</summary>
    private readonly struct PointMatch
    {
        private readonly bool m_atGrade, m_painted;
        private readonly float m_low, m_high, m_ground, m_step;
        internal PointMatch(float low, float high, bool painted) { m_atGrade = false; m_painted = painted; m_low = low; m_high = high; m_ground = m_step = 0f; }
        internal PointMatch(float ground, float step) { m_atGrade = true; m_painted = false; m_low = m_high = 0f; m_ground = ground; m_step = step; }
        internal bool Takes(in RoadPoint point) => m_atGrade ? point.IsRoad && FloatBits.Abs(point.h - m_ground) <= m_step
            : point.Walked && !(m_painted && point.unpainted) && point.h >= m_low && point.h <= m_high;
    }

    private static bool TryGetNearestPoint(Vector2 position, float reach, out Vector2 nearest,
        PointMatch match, System.Func<Vector2, bool>? allowed)
    {
        nearest = position;
        if (!m_initialized || reach < 0) return false;
        float best = reach * reach;
        bool found = false;
        int me = CrossIslandReads.Me;
        int skipped = 0;
        int radius = RingRadius(reach);
        Vector2i center = GetRoadGrid(position.x, position.y);
        for (int x = -radius; x <= radius; x++)
            for (int y = -radius; y <= radius; y++)
                if (m_roadPoints.TryGetValue(new Vector2i(center.x + x, center.y + y), out var points))
                    foreach (var point in points)
                    {
                        float distance = (point.p - position).sqrMagnitude;
                        if (distance <= best && match.Takes(point))
                        {
                            if (!CrossIslandReads.Sees(me, point.island)) { skipped = point.island; continue; }
                            if (allowed == null || allowed(point.p)) { best = distance; nearest = point.p; found = true; }
                        }
                    }
        if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Points, skipped, position);
        return found;
    }

    /// <summary>Every road point within <paramref name="radius"/> of <paramref name="worldPos"/>, nearest first, each stored
    /// point once (<see cref="CopyGathered"/>).</summary>
    public static List<RoadPoint> GetRoadPointsNearPosition(Vector3 worldPos, float radius)
    {
        CellsRead.Recorder? reading = t_reading;
        List<RoadPoint> result = PointsNear(worldPos, radius, reading);
        reading?.Asked(worldPos, radius, AskedFilter.All, false, result);
        return result;
    }

    private static readonly List<RoadPoint> s_emptyRoadPoints = new(0);

    /// <summary>
    /// The stored roads' own points (<see cref="RoadPoint.IsRoad"/>) within <paramref name="radius"/> of <paramref name="at"/>,
    /// nearest first, for a reader that reads nothing of them unless one stands within <paramref name="within"/> of it (a
    /// structure end's landing, which raises the roads on its ground and on along them: RoadStairRuns.RaiseOnTheGround). A verdict
    /// recorded (<see cref="CellsRead"/>) is so judged again only where a road on that ground, or one it reaches, changed.
    /// </summary>
    internal static List<RoadPoint> RoadsOnGround(Vector3 at, float radius, float within)
    {
        List<RoadPoint> onLanding = RoadsRead(at, within, AskedFilter.All, allowEmptyShared: true);
        if (onLanding.Count == 0) return onLanding;
        return RoadsRead(at, radius, AskedFilter.Within(at.x, at.z, within * within), allowEmptyShared: true);
    }

    /// <summary>
    /// Whether stored roads (<see cref="RoadPoint.IsRoad"/>) within <paramref name="radius"/> of <paramref name="centre"/>
    /// cross an end's steps (StructureEnds.StepsOnARoad), recorded in <see cref="CellsRead"/> with a value-type filter
    /// (zero closure or delegate allocation).
    /// </summary>
    internal static bool RoadsCrossSteps(Vector2 centre, float radius, Vector2 edge, Vector2 outward, float run, float half)
    {
        var filter = AskedFilter.CrossesSteps(edge.x, edge.y, outward.x, outward.y, run, half);
        List<RoadPoint> result = RoadsRead(new Vector3(centre.x, 0f, centre.y), radius, filter, allowEmptyShared: true);
        return result.Count > 0 && filter.Evaluate(result);
    }

    /// <summary>
    /// The stored roads' own points (<see cref="RoadPoint.IsRoad"/>) within <paramref name="radius"/> of <paramref name="at"/>,
    /// nearest first, for a reader that reads nothing of them unless <paramref name="reads"/> holds of them (<see cref="RoadsOnGround"/>:
    /// one stands on a landing's ground; StructureEnds.StepsOnARoad: they cross an end's steps). A verdict recorded
    /// (<see cref="CellsRead"/>) is so judged again only where what the reader reads changed.
    /// </summary>
    internal static List<RoadPoint> RoadsRead(Vector3 at, float radius, Func<List<RoadPoint>, bool> reads) =>
        RoadsRead(at, radius, AskedFilter.FromDelegate(reads), allowEmptyShared: false);

    private static List<RoadPoint> RoadsRead(Vector3 at, float radius, in AskedFilter filter, bool allowEmptyShared)
    {
        CellsRead.Recorder? reading = t_reading;
        List<RoadPoint> result = PointsNear(at, radius, reading, allowEmptyShared);
        if (result.Count > 0) result.RemoveAll(rp => !rp.IsRoad);
        reading?.Asked(at, radius, filter, true, result);
        return result;
    }

    private static List<RoadPoint> PointsNear(Vector3 worldPos, float radius, CellsRead.Recorder? reading, bool allowEmptyShared = false)
    {
        int me = CrossIslandReads.Me;
        int skipped = 0;

        if (!m_initialized && reading == null)
            return allowEmptyShared ? s_emptyRoadPoints : new List<RoadPoint>();

        Vector2 pos2D = new Vector2(worldPos.x, worldPos.z);
        float radiusSq = radius * radius;
        float rPad = radius + 1e-3f;
        Vector2i minGrid = GetRoadGrid(worldPos.x - rPad, worldPos.z - rPad);
        Vector2i maxGrid = GetRoadGrid(worldPos.x + rPad, worldPos.z + rPad);

        List<RoadPoint>? result = null;
        for (int gy = minGrid.y; gy <= maxGrid.y; gy++)
        {
            for (int gx = minGrid.x; gx <= maxGrid.x; gx++)
            {
                Vector2i checkGrid = new Vector2i(gx, gy);
                bool stored = m_roadPoints.TryGetValue(checkGrid, out var points);
                // Recorded with the array read (CellsRead): a verdict worked out from these points stands while it is there.
                reading?.Note(checkGrid, stored ? points : null);
                if (stored && m_initialized)
                {
                    for (int i = 0; i < points.Length; i++)
                    {
                        RoadPoint rp = points[i];
                        if ((rp.p - pos2D).sqrMagnitude <= radiusSq)
                        {
                            // Every point lives in its own home cell; reading it there alone visits each point once.
                            Vector2i home = GetRoadGrid(rp.p.x, rp.p.y);
                            if (home.x == gx && home.y == gy)
                            {
                                if (CrossIslandReads.Sees(me, rp.island)) (result ??= new List<RoadPoint>()).Add(rp);
                                else skipped = rp.island;
                            }
                        }
                    }
                }
            }
        }

        if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Points, skipped, pos2D);
        if (result == null) return allowEmptyShared ? s_emptyRoadPoints : new List<RoadPoint>();
        if (result.Count > 1) result.Sort((a, b) => (a.p - pos2D).sqrMagnitude.CompareTo((b.p - pos2D).sqrMagnitude));
        return result;
    }

    /// <summary>Value-type predicate for <see cref="CellsRead"/> queries so <see cref="RoadsOnGround"/> and
    /// <see cref="RoadsCrossSteps"/> retain zero closure objects or delegates per cached gate.</summary>
    internal readonly struct AskedFilter
    {
        private enum Kind : byte { All, Within, CrossesSteps, Custom }
        private readonly Kind m_kind;
        private readonly float m_x0, m_z0, m_x1, m_z1, m_a, m_b;
        private readonly Func<List<RoadPoint>, bool>? m_custom;

        private AskedFilter(Kind kind, float x0, float z0, float x1, float z1, float a, float b, Func<List<RoadPoint>, bool>? custom)
        {
            m_kind = kind; m_x0 = x0; m_z0 = z0; m_x1 = x1; m_z1 = z1; m_a = a; m_b = b; m_custom = custom;
        }

        internal static readonly AskedFilter All = new(Kind.All, 0f, 0f, 0f, 0f, 0f, 0f, null);
        internal static AskedFilter Within(float x, float z, float withinSq) => new(Kind.Within, x, z, 0f, 0f, withinSq, 0f, null);
        internal static AskedFilter CrossesSteps(float edgeX, float edgeZ, float outX, float outZ, float run, float half) =>
            new(Kind.CrossesSteps, edgeX, edgeZ, outX, outZ, run, half, null);
        internal static AskedFilter FromDelegate(Func<List<RoadPoint>, bool>? reads) =>
            reads == null ? All : new(Kind.Custom, 0f, 0f, 0f, 0f, 0f, 0f, reads);

        /// <summary>Whether taking points away never makes it hold where it did not (a caller's own test may be anything).</summary>
        internal bool MorePointsOnlyAdd => m_kind != Kind.Custom;

        internal bool Evaluate(List<RoadPoint> points)
        {
            switch (m_kind)
            {
                case Kind.All:
                    return true;
                case Kind.Within:
                {
                    Vector2 from = new(m_x0, m_z0);
                    for (int i = 0; i < points.Count; i++)
                        if ((points[i].p - from).sqrMagnitude <= m_a) return true;
                    return false;
                }
                case Kind.CrossesSteps:
                {
                    Vector2 edge = new(m_x0, m_z0);
                    Vector2 outward = new(m_x1, m_z1);
                    Vector2 across = new(m_z1, -m_x1);
                    bool left = false, right = false;
                    for (int i = 0; i < points.Count; i++)
                    {
                        Vector2 d = points[i].p - edge;
                        float along = Vector2.Dot(d, outward), side = Vector2.Dot(d, across);
                        if (along < 0f || along > m_a) continue;
                        if (side > m_b) right = true;
                        else if (side < -m_b) left = true;
                        if (left && right) return true;
                    }
                    return false;
                }
                default:
                    return m_custom!(points);
            }
        }
    }

    /// <summary>
    /// The stored roads a verdict read through <see cref="GetRoadPointsNearPosition"/> and <see cref="RoadsOnGround"/> while it
    /// was recorded (<see cref="Reading"/>): each question asked (a point, a radius, what of the answer the reader reads) with what
    /// it answered, and each grid cell read with the array it held. A cell's array is replaced at every write, never changed in
    /// place (<see cref="Raise"/>, <see cref="MergePoints"/>, an append, a removal; a clear empties the grid), so while every cell
    /// read holds the same array every question answers as it did; where a cell changed, each question is asked again and
    /// compared. While every answer is the same, so is the verdict (StructureEnds.Gates: a crossing's gates read the roads their
    /// landings raise, RoadStairRuns.RaiseOnTheGround). Asked again on this island with no write since it last held
    /// (RoadNetworkGenerator.IslandNetworkVersion: another island's writes are to roads this one does not read), nothing is read.
    /// A question answered with nothing (most of them: no road stands at a landing yet) is not kept by itself: one box holds all of
    /// them, and a road point new inside it has the verdict worked out again, whether or not that question would have read it.
    /// Frozen into compact flat arrays on exit from <see cref="Reading"/> (using thread-local scratch while recording) so cached
    /// gates retain no per-gate Dictionary or List overhead.
    /// </summary>
    internal sealed class CellsRead
    {
        private struct CellSnap
        {
            public Vector2i Cell;
            public RoadPoint[]? Points;
            public CellSnap(Vector2i cell, RoadPoint[]? points) { Cell = cell; Points = points; }
        }

        internal readonly struct AskedEntry
        {
            public readonly Vector3 At;
            public readonly float Radius;
            public readonly AskedFilter Filter;
            public readonly bool Roads;
            public readonly long Answer;
            public AskedEntry(Vector3 at, float radius, in AskedFilter filter, bool roads, long answer)
            { At = at; Radius = radius; Filter = filter; Roads = roads; Answer = answer; }
        }

        internal sealed class Recorder
        {
            internal readonly Dictionary<Vector2i, RoadPoint[]?> Cells = new(RoadGridComparer.Instance);
            internal readonly List<AskedEntry> AskedList = new();
            internal int HeldAt;

            internal void Reset()
            {
                Cells.Clear();
                AskedList.Clear();
                HeldAt = RoadNetworkGenerator.IslandNetworkVersion;
            }

            internal void Note(Vector2i cell, RoadPoint[]? points)
            {
                if (!Cells.ContainsKey(cell)) Cells[cell] = points;
            }

            internal void Asked(Vector3 at, float radius, in AskedFilter filter, bool roads, List<RoadPoint> answer) =>
                AskedList.Add(new AskedEntry(at, radius, filter, roads, ComputeAnswer(answer, filter)));

            internal CellsRead Freeze()
            {
                if (Cells.Count == 0 && AskedList.Count == 0) return Empty;
                CellSnap[] cells = Cells.Count == 0 ? Array.Empty<CellSnap>() : new CellSnap[Cells.Count];
                int i = 0;
                foreach (var kv in Cells) cells[i++] = new CellSnap(kv.Key, kv.Value);
                float x0 = float.PositiveInfinity, z0 = float.PositiveInfinity, x1 = float.NegativeInfinity, z1 = float.NegativeInfinity;
                List<AskedEntry>? answered = null;
                foreach (AskedEntry q in AskedList)
                {
                    if (q.Answer != 0L || !q.Filter.MorePointsOnlyAdd) { (answered ??= new()).Add(q); continue; }
                    x0 = Mathf.Min(x0, q.At.x - q.Radius); x1 = Mathf.Max(x1, q.At.x + q.Radius);
                    z0 = Mathf.Min(z0, q.At.z - q.Radius); z1 = Mathf.Max(z1, q.At.z + q.Radius);
                }
                return new CellsRead(cells, answered == null ? Array.Empty<AskedEntry>() : answered.ToArray(), (x0, z0, x1, z1), AskedList.Count, HeldAt);
            }
        }

        private sealed class RecorderScratch : RoadNetworkGenerator.GenerationScratch
        {
            [ThreadStatic] private static RecorderScratch? t_mine;
            private readonly List<Recorder> m_stack = new();
            private int m_depth;

            internal static Recorder Rent()
            {
                RecorderScratch? s = t_mine;
                if (s == null || s.Released) t_mine = s = new RecorderScratch();
                if (s.m_depth == s.m_stack.Count) s.m_stack.Add(new Recorder());
                Recorder r = s.m_stack[s.m_depth++];
                r.Reset();
                return r;
            }

            internal static void Return()
            {
                if (t_mine is RecorderScratch s && s.m_depth > 0)
                {
                    Recorder r = s.m_stack[--s.m_depth];
                    r.Cells.Clear();
                    r.AskedList.Clear();
                }
            }

            internal override void Clear()
            {
                m_stack.Clear();
                m_depth = 0;
            }
        }

        private static readonly CellsRead Empty = new(Array.Empty<CellSnap>(), Array.Empty<AskedEntry>(), default, 0, 0);
        private readonly CellSnap[] m_cells;
        /// <summary>The questions something answered.</summary>
        private readonly AskedEntry[] m_asked;
        /// <summary>The box round every question nothing answered (empty where there was none).</summary>
        private readonly (float x0, float z0, float x1, float z1) m_nothingIn;
        private int m_heldAt;

        private CellsRead(CellSnap[] cells, AskedEntry[] asked, (float x0, float z0, float x1, float z1) nothingIn, int count, int heldAt)
        {
            m_cells = cells;
            m_asked = asked;
            m_nothingIn = nothingIn;
            Count = count;
            m_heldAt = heldAt;
        }

        /// <summary>How many questions were asked.</summary>
        internal int Count { get; }

        /// <summary>What a question answered, as far as its reader reads it, whatever the order the points came in: nothing where
        /// <paramref name="filter"/> does not hold of them (the reader then reads none of them), else the points, each by its
        /// position, height, width, island and kind.</summary>
        private static long ComputeAnswer(List<RoadPoint> points, in AskedFilter filter)
        {
            if (points.Count == 0 || !filter.Evaluate(points)) return 0L;
            long sum = points.Count;
            for (int i = 0; i < points.Count; i++)
            {
                RoadPoint rp = points[i];
                ulong h = 1469598103934665603UL;
                h = (h ^ (uint)FloatBits.ToInt(rp.p.x)) * 1099511628211UL;
                h = (h ^ (uint)FloatBits.ToInt(rp.p.y)) * 1099511628211UL;
                h = (h ^ (uint)FloatBits.ToInt(rp.h)) * 1099511628211UL;
                h = (h ^ (uint)FloatBits.ToInt(rp.w)) * 1099511628211UL;
                h = (h ^ (uint)rp.island) * 1099511628211UL;
                h = (h ^ (uint)rp.Kind) * 1099511628211UL;
                sum += (long)(h ^ (h >> 29));
            }
            return sum;
        }

        private static bool StoodIn(RoadPoint[]? points, in RoadPoint rp)
        {
            if (points == null) return false;
            foreach (RoadPoint had in points) if (had.p == rp.p && had.Kind == rp.Kind && had.island == rp.island) return true;
            return false;
        }

        /// <summary>Whether every question answers as it did (a road point new where nothing was answered: taken as not).</summary>
        internal bool Unchanged()
        {
            if (Count == 0) return true;
            int now = RoadNetworkGenerator.IslandNetworkVersion;
            if (Volatile.Read(ref m_heldAt) == now) return true;
            lock (m_cells)
            {
                bool same = true;
                for (int i = 0; i < m_cells.Length; i++)
                {
                    m_roadPoints.TryGetValue(m_cells[i].Cell, out var points);
                    if (!ReferenceEquals(points, m_cells[i].Points)) { same = false; break; }
                }
                if (!same)
                {
                    int me = CrossIslandReads.Me;
                    foreach (CellSnap c in m_cells)
                        if (m_roadPoints.TryGetValue(c.Cell, out var stored) && !ReferenceEquals(stored, c.Points))
                            foreach (RoadPoint rp in stored)
                                if (rp.p.x >= m_nothingIn.x0 && rp.p.x <= m_nothingIn.x1 && rp.p.y >= m_nothingIn.z0 && rp.p.y <= m_nothingIn.z1
                                    && CrossIslandReads.Sees(me, rp.island) && !StoodIn(c.Points, rp)) return false;
                    for (int i = 0; i < m_asked.Length; i++)
                    {
                        ref readonly AskedEntry q = ref m_asked[i];
                        List<RoadPoint> again = PointsNear(q.At, q.Radius, null);
                        if (q.Roads && again.Count > 0) again.RemoveAll(rp => !rp.IsRoad);
                        if (ComputeAnswer(again, q.Filter) != q.Answer) return false;
                    }
                    // The same answers: the cells as they now stand.
                    for (int i = 0; i < m_cells.Length; i++)
                        m_cells[i].Points = m_roadPoints.TryGetValue(m_cells[i].Cell, out var points) ? points : null;
                }
                Volatile.Write(ref m_heldAt, now);
                return true;
            }
        }

        /// <summary><paramref name="verdict"/> worked out with what it reads recorded in <paramref name="read"/> (and in the
        /// recording this one runs inside, if any).</summary>
        internal static T Reading<T>(Func<T> verdict, out CellsRead read)
        {
            Recorder? outer = t_reading;
            Recorder mine = RecorderScratch.Rent();
            t_reading = mine;
            try { return verdict(); }
            finally
            {
                t_reading = outer;
                if (outer != null)
                {
                    foreach (var kv in mine.Cells) outer.Note(kv.Key, kv.Value);
                    outer.AskedList.AddRange(mine.AskedList);
                }
                read = mine.Freeze();
                RecorderScratch.Return();
            }
        }
    }
    [ThreadStatic] private static CellsRead.Recorder? t_reading;

    #region ZDO Persistence

    /// <summary>
    /// Every stored road point, copied out under the read lock. Unordered and
    /// without the road each belongs to: the grid keeps a set per cell.
    /// </summary>
    public static List<RoadPoint> SnapshotAllRoadPoints()
    {
        CrossIslandReads.View view = CrossIslandReads.Capture();
        m_roadCacheLock.EnterReadLock();
        try
        {
            var all = new List<RoadPoint>();
            foreach (var cell in m_roadPoints.Values)
            {
                if (view.SeesAll) { all.AddRange(cell); continue; }
                foreach (var rp in cell) if (view.Sees(rp.island)) all.Add(rp);
            }
            return all;
        }
        finally
        {
            m_roadCacheLock.ExitReadLock();
        }
    }

    /// <summary>
    /// Every stored non-cut road point visible to this thread (<see cref="CrossIslandReads.Me"/>), copied out under the
    /// read lock as <see cref="RoadTopology.SourcePoint"/>s for island-local component analysis: cell by cell in cell order,
    /// each cell's in the order stored, never in the grid dictionary's own order (which follows how every island's cells
    /// were added, and how often it grew): the same network reads the same list, whichever process built it or read it back
    /// (IslandImage, a stitch resumed from its checkpoint).
    /// </summary>
    internal static List<RoadTopology.SourcePoint> SnapshotVisibleRoadPoints()
    {
        int me = CrossIslandReads.Me;
        m_roadCacheLock.EnterReadLock();
        try
        {
            var visible = new List<RoadTopology.SourcePoint>();
            var cells = new List<KeyValuePair<Vector2i, RoadPoint[]>>(m_roadPoints);
            cells.Sort((a, b) => a.Key.x != b.Key.x ? a.Key.x.CompareTo(b.Key.x) : a.Key.y.CompareTo(b.Key.y));
            foreach (var entry in cells)
                foreach (var rp in entry.Value)
                    if (!rp.cutOnly && CrossIslandReads.Sees(me, rp.island))
                        visible.Add(new RoadTopology.SourcePoint(rp.p, rp.h, rp.w, rp.IsRoad));
            return visible;
        }
        finally
        {
            m_roadCacheLock.ExitReadLock();
        }
    }

    /// <summary>
    /// Serialize the entire road network to a byte array for global persistence, always in the one current format,
    /// [<see cref="SavedFormat"/>][<see cref="SavedEncoding"/>][cellCount], then per cell (in grid order) [x][y][count] and
    /// per point [px][py][w][h] floats, [paintOnly][cutOnly][intoLocation][unpainted][mound] bools, an into-location point's location (its
    /// centre, two floats), [addition] int; then the append block [count][parent ids] (count 0 when nothing was appended);
    /// then [known-length byte 0 or 1][committed planned-path length:float]. A released build (1.4.x) reads format 1 only
    /// and refuses this one whole. Each cell's bytes are kept as last written (<see cref="SavedParts{T}"/>: a cell's array is
    /// replaced, never edited), so a save writes only the cells changed since the last; written ahead off the main thread as the
    /// network changes (RoadNetworkPersistence.SaveAhead). Any thread, none waiting for another: the grid's lock is held only to copy which cells there are.
    /// </summary>
    public static byte[]? SerializeAllRoadPoints()
    {
        Dictionary<RoadPoint[], int> known = System.Threading.Volatile.Read(ref s_cellIslands);
        CrossIslandReads.View view = CrossIslandReads.Capture();
        List<KeyValuePair<Vector2i, RoadPoint[]>> ordered;
        var tail = new MemoryStream();
        List<int> parents;
        int version;
        float? length;
        m_roadCacheLock.EnterReadLock();
        try
        {
            ordered = new List<KeyValuePair<Vector2i, RoadPoint[]>>(m_roadPoints);
            (parents, version, length) = (new List<int>(s_appendParents), RoadNetworkVersion, m_committedPathLength);
        }
        finally
        {
            m_roadCacheLock.ExitReadLock();
        }
        using (var end = new BinaryWriter(tail, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            parents = SavedParents(parents, version, VersionOfPointsAlone(version, parents));
            end.Write(parents.Count);
            foreach (int parent in parents) end.Write(parent);
            end.Write((byte)(length.HasValue?1:0));
            end.Write(length ?? 0f);
        }
        // Cells in a fixed order, so the saved bytes depend on the network only:
        // the grid's own order is its hash table's, and islands fill it in parallel.
        ordered.Sort((a, b) => a.Key.x != b.Key.x ? a.Key.x.CompareTo(b.Key.x) : a.Key.y.CompareTo(b.Key.y));
        // The published network only: an island hidden while it builds is not saved or sent.
        var cells = new Dictionary<RoadPoint[], Vector2i>(ordered.Count);
        var islands = new Dictionary<RoadPoint[], int>(ordered.Count);
        var parts = new List<RoadPoint[]>(ordered.Count);
        foreach (var kvp in ordered)
        {
            RoadPoint[]? seen = kvp.Value;
            if (!known.TryGetValue(kvp.Value, out int island)) island = IslandOf(kvp.Value);
            islands[kvp.Value] = island;
            if (island >= 0) { if (!view.Sees(island)) seen = null; }
            else if (!view.SeesAll)
            {
                var points = new List<RoadPoint>();
                AddSeen(points, kvp.Value, view);
                seen = points.Count == 0 ? null : points.Count == kvp.Value.Length ? kvp.Value : points.ToArray();
            }
            if (seen == null) continue;
            cells[seen] = kvp.Key;
            parts.Add(seen);
        }
        System.Threading.Interlocked.CompareExchange(ref s_cellIslands, islands, known);
        // Zero cells is a saved network too. Writing its header replaces
        // an older nonempty blob and distinguishes it from no saved data.
        return s_savedCells.Bytes(parts, (writer, points) =>
        {
            Vector2i cell = cells[points];
            writer.Write(cell.x);
            writer.Write(cell.y);
            writer.Write(points.Length);
            foreach (var rp in points)
            {
                writer.Write(rp.p.x);
                writer.Write(rp.p.y);
                writer.Write(rp.w);
                writer.Write(rp.h);
                writer.Write(rp.paintOnly);
                writer.Write(rp.cutOnly);
                writer.Write(rp.intoLocation);
                writer.Write(rp.unpainted);
                writer.Write(rp.mound);
                if (rp.intoLocation) { writer.Write(rp.savedLocation.x); writer.Write(rp.savedLocation.y); }
                writer.Write(rp.addition);
            }
        }, _ =>
        {
            var head = new MemoryStream();
            using (var writer = new BinaryWriter(head)) { writer.Write(SavedFormat); writer.Write(SavedEncoding); writer.Write(parts.Count); }
            return head.ToArray();
        }, tail.ToArray());

        static int IslandOf(RoadPoint[] points)
        {
            for (int i = 1; i < points.Length; i++) if (points[i].island != points[0].island) return -1;
            return points.Length == 0 ? 0 : points[0].island;
        }
    }

    /// <summary>The cells as last saved, and the island every point of each is of (-1 where they differ): the serializer's alone,
    /// each replaced whole.</summary>
    private static readonly SavedParts<RoadPoint[]> s_savedCells = new();
    private static Dictionary<RoadPoint[], int> s_cellIslands = new();

#if ROADS_TESTS
    internal static IEnumerable<RoadPoint[]> CellsForTests => m_roadPoints.Values;
#endif

    /// <summary>What the last save kept, let go of: the grid is empty, or its points were given another island in place.</summary>
    internal static void ForgetSaved()
    {
        s_savedCells.Clear();
        s_savedLaid.Clear();
        System.Threading.Volatile.Write(ref s_cellIslands, new Dictionary<RoadPoint[], int>());
    }
    /// <summary>
    /// The format this build writes the network in (<see cref="SerializeAllRoadPoints"/>): a number distinct from the
    /// released build's 1, so that build refuses it whole instead of misreading it.
    /// </summary>
    internal const int SavedFormat = 4;

    /// <summary>The geometry encoding under <see cref="SavedFormat"/>, the second number of the record; no other is read.</summary>
    internal const int SavedEncoding = 8;

    /// <summary>The format a released build (1.4.x) wrote: read as it was written, never written by this build.</summary>
    internal const int ReleasedFormat = 1;

    /// <summary>
    /// Why the last <see cref="DeserializeAllRoadPoints"/> refused its data: the format and
    /// geometry encoding it read, and the check that failed or the exception that stopped it.
    /// Null after a successful read. The unreadable-save error names it, so a refusal says what this build could not read.
    /// </summary>
    public static string? LastReadRefusal { get; private set; }

    /// <summary>A saved network read (<see cref="DeserializeAllRoadPoints(byte[], PeerFormat?)"/>).</summary>
    public static bool DeserializeAllRoadPoints(byte[] data) => DeserializeAllRoadPoints(data, null);

    /// <summary>
    /// Deserialize the entire road network from a byte array: the released format 1 as a released build wrote it, or this
    /// build's own format (<see cref="SavedFormat"/>, encoding <see cref="SavedEncoding"/>); any other is refused.
    /// Clears existing data and replaces with loaded data.
    /// False (and <see cref="LastReadRefusal"/> says why) when the data is refused. With <paramref name="from"/>, a network
    /// the server sent this client in that format (RoadNetworkSync), read by the same checks; a client holds no location instances (the
    /// server's), so an into-location point keeps its saved location and is bound to none, unwarned: a client writes no
    /// ground, and the network's version (the saved location) is the server's, worked out as a build of that format does
    /// (<see cref="PeerFormat.VersionsNeverRepeat"/>).
    /// </summary>
    internal static bool DeserializeAllRoadPoints(byte[] data, PeerFormat? from)
    {
        bool received = from != null;
        LastReadRefusal = null;
        int format = 0, encoding = 0;
        bool Refuse(string why)
        {
            LastReadRefusal = $"format {format}, encoding {encoding}: {why}";
            return false;
        }
        if (data == null || data.Length == 0)
            return Refuse("no data");

        // Left open by the reader, so a refusal can say how far the read got.
        var ms = new MemoryStream(data);
        try
        {
            using var reader = new BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true);
            
            format=reader.ReadInt32();
            encoding=format==SavedFormat ? reader.ReadInt32() : format;
            // A released build (1.4.x, format 1) clamped widths and saved
            // averaged heights, but never checked them. One bad point there
            // costs that point, not the world its whole network.
            bool released = format == ReleasedFormat;
            if (!released && (format != SavedFormat || encoding != SavedEncoding))
                return Refuse($"a format this build does not know (it reads the released format {ReleasedFormat}, and format {SavedFormat} with encoding {SavedEncoding})");
            
            int cellCount = reader.ReadInt32();
            if (cellCount < 0 || cellCount > 1000000)
                return Refuse($"cell count {cellCount} out of range");
            
            var loadedPoints = new Dictionary<Vector2i, RoadPoint[]>(cellCount);
            int totalPoints = 0;
            int dropped = 0;
            // An into-location point's location, bound once per saved centre to this world's location by its identity: the saved
            // centre is the identity the plan carried (RoadLocationProtection.Targets), found again exactly
            // (LocationPrefabLevelling.LocationOf), never resolved again with a tolerance. One gone from the world is no
            // location, and its points are let into no footprint.
            var locations = new Dictionary<(float, float), Vector2>();
            
            for (int c = 0; c < cellCount; c++)
            {
                int gridX = reader.ReadInt32();
                int gridY = reader.ReadInt32();
                int pointCount = reader.ReadInt32();
                
                if (pointCount < 0 || pointCount > 100000)
                    return Refuse($"point count {pointCount} at cell ({gridX},{gridY}) out of range");
                
                var points = new List<RoadPoint>(pointCount);
                for (int i = 0; i < pointCount; i++)
                {
                    float px = reader.ReadSingle();
                    float py = reader.ReadSingle();
                    float w = reader.ReadSingle();
                    float h = reader.ReadSingle();
                    bool paintOnly = !released && reader.ReadBoolean();
                    bool cutOnly = !released && reader.ReadBoolean();
                    bool intoLocation = !released && reader.ReadBoolean();
                    bool unpainted = !released && reader.ReadBoolean();
                    bool mound = !released && reader.ReadBoolean();
                    Vector2? location = null;
                    Vector2 savedLocation = default;
                    if (intoLocation)
                    {
                        float sx = reader.ReadSingle(), sy = reader.ReadSingle();
                        savedLocation = new Vector2(sx, sy);
                        Vector2 bound = RoadPoint.NoLocation;
                        if (!received && !(float.IsNaN(sx) && float.IsNaN(sy)) && !locations.TryGetValue((sx, sy), out bound))
                        {
                            bound = LocationPrefabLevelling.LocationOf(savedLocation, out _) ? savedLocation : RoadPoint.NoLocation;
                            locations[(sx, sy)] = bound;
                            if (float.IsNaN(bound.x))
                                Log.LogWarning($"[LOAD] saved road location ({sx}, {sy}) not found; its road points enter no footprint");
                        }
                        location = bound;
                    }
                    int addition = released ? 0 : reader.ReadInt32();
                    if (!ManualRoadDraft.IsFinite(px) || !ManualRoadDraft.IsFinite(py) ||
                        !ManualRoadDraft.IsFinite(w) || w <= 0 || !ManualRoadDraft.IsFinite(h) || addition < 0)
                    {
                        if (!released)
                            return Refuse($"point {i} of cell ({gridX},{gridY}) has position ({px},{py}), width {w}, height {h}, " +
                                          $"addition {addition}: a non-finite value, no width or a negative addition");
                        dropped++;
                        continue;
                    }
                    // This build's formats hold a point to the world (RoadConstants.InWorld); a released one keeps its
                    // reading above.
                    if (!released && !RoadConstants.InWorld(new Vector2(px, py)))
                        return Refuse($"point {i} of cell ({gridX},{gridY}) at ({px},{py}) lies outside the world");
                    points.Add(new RoadPoint(new Vector2(px, py), w, h, paintOnly, addition, cutOnly, intoLocation, unpainted, location, mound) { savedLocation = savedLocation });
                }
                
                var key=new Vector2i(gridX,gridY);
                if (points.Count == 0 && pointCount > 0) continue;   // every point of the cell was dropped
                if (loadedPoints.TryGetValue(key, out var earlier))
                {
                    // A released build read a cell listed twice as one cell (it filed each point under its grid
                    // cell), so a released blob keeps both lists; in this build's own formats a repeat is damage.
                    if (!released) return Refuse($"cell ({gridX},{gridY}) appears twice");
                    points.InsertRange(0, earlier);
                }
                loadedPoints[key]=points.ToArray();
                totalPoints=checked(totalPoints+points.Count - (earlier?.Length ?? 0));
            }
            
            var parents = new List<int>();
            if (!released)
            {
                int count = reader.ReadInt32();
                if (count < 0 || count > ManualRoadDraft.MaxAppends)
                    return Refuse($"append block holds {count} parent(s) (0 to {ManualRoadDraft.MaxAppends} expected)");
                for (int i = 0; i < count; i++)
                {
                    parents.Add(reader.ReadInt32());
                }
                foreach (var cell in loadedPoints.Values)
                    foreach (var point in cell)
                        if (point.addition > count) return Refuse($"a point names append {point.addition} of {count}");
            }
            float? length=totalPoints==0 ? 0f : (float?)null;
            if(!released)
            {
                byte known=reader.ReadByte();
                float metres=reader.ReadSingle();
                bool canonicalZero=BitConverter.ToInt32(BitConverter.GetBytes(metres),0)==0;
                if(known>1 || !ManualRoadDraft.IsFinite(metres) || metres<0 || (known==0 && !canonicalZero)
                    || (totalPoints==0 && (known!=1 || !canonicalZero)))
                    return Refuse($"planned-path length record (known {known}, {metres} m) does not fit {totalPoints} point(s)");
                length=known==1 ? metres : (float?)null;
            }
            if (ms.Position != ms.Length) return Refuse($"{ms.Length - ms.Position} byte(s) left over after the network");
            int worldSeed=WorldGenerator.instance?.GetSeed() ?? 0;
            var cells = NewCells(loadedPoints);
            RoadNetworkGenerator.IslandNetworkChanged();
            m_roadCacheLock.EnterWriteLock();
            try
            {
                int networkVersion=ComputeRoadNetworkVersion(cells,worldSeed);
                parents = ReadParents(parents, ref networkVersion, from?.VersionsNeverRepeat ?? true);
                s_appendParents=parents;
                s_appendReach = new Dictionary<int, HashSet<Vector2s>>();
                s_appendCells.Clear();
                ForgetChanged();
                s_revertAdditions.Clear();
                s_narrowestFiled = 0f;
                float widest = 0f;
                foreach (var cell in loadedPoints) foreach (var point in cell.Value) if (point.IsRoad && point.w > widest) widest = point.w;
                s_widestFit = widest;
                m_roadPoints = cells;
                m_initialized = true;
                s_cellsWithRoads = loadedPoints.Count;
                m_storedPointRecords=totalPoints;
                m_committedPathLength=length;
                RoadNetworkVersion=networkVersion;
                LoadedFromReleasedFormat=released;
            }
            finally
            {
                m_roadCacheLock.ExitWriteLock();
            }
            
            if (dropped > 0)
                Log.LogWarning($"The saved road network (format 1, from a released build) held {dropped} point(s) with a " +
                               "non-finite position or height, or no width; they were left out and the rest of the network loaded.");
            DevBuild.Say($"Deserialized {cellCount} grid cells, {totalPoints} stored records");
            return true;
        }
        catch (System.Exception ex)
        {
            return Refuse($"{ex.GetType().Name} at byte {ms.Position} of {data.Length}: {ex.Message}");
        }
    }

    #endregion
}
