using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>A staircase on a road: path points <see cref="FromIndex"/> to
/// <see cref="ToIndex"/> are climbed on it. The road before it stops at
/// <see cref="FromPoint"/>, standing at <see cref="FromHeight"/>; the road after
/// it starts at <see cref="ToPoint"/> and <see cref="ToHeight"/>.</summary>
public sealed class RoadStairSpan
{
    public int FromIndex;
    public int ToIndex;
    public Vector2 FromPoint;
    public Vector2 ToPoint;
    public float FromHeight;
    public float ToHeight;
    public StairKit Kit = StairKit.Stone;
    public StairPlan Plan = new();
    /// <summary>The stretch of its road it was laid on (LayOnce), -1 where unknown.</summary>
    public int Stretch = -1;
    /// <summary>An earlier road laid this staircase: this road walks it and lays nothing.</summary>
    public bool Existing;
    /// <summary>Laid over this stretch and the one before (a merge): its foot is the earlier stretch's.</summary>
    public bool Merged;
    /// <summary>Its top is met by the next staircase of its road (over a crest, or carried on from), not by a road: no road's
    /// end is put past it (RoadStairRuns.RoadEndPast).</summary>
    internal bool TopMet;
    /// <summary>Where its own foot stands, where its road's end was put a ring's radius off it (RoadStairRuns.RoadEndAt,
    /// RoadEndPast): the next staircase of its road that meets it there (down into a valley and up out of it) meets that foot,
    /// and no road's end is left between the two.</summary>
    internal (Vector2 At, float Height)? OwnFoot;
    /// <summary>Its foot is where its road begins or ends (no road past it, nor another staircase meeting it there): the
    /// walker steps off it onto the ground (RoadStairRuns.ConnectionRefusal judges it by the end reader).</summary>
    internal bool NoRoadAtFoot;
    /// <summary>The viaduct deck end this staircase leaves off its end row (a stair gate's flight, RoadCrossing.FromRowStairs /
    /// ToRowStairs): propagated onto StairRun.DeckTop in RoadNetworkGenerator.RunOf so StairStructures.MetAtEnds and NoWayOff
    /// read the deck edge before the crossing is in the snapshot.</summary>
    internal (Vector2 Edge, Vector2 Up, float Height)? DeckTop;
    /// <summary>Its end meets another staircase of its road, no road between (RoadStairRuns.LayOnce's meet: set off from the one
    /// before over a crest, on a valley's shared floor or straight on from its end, or set off from so by the next).</summary>
    internal bool Chained;
    /// <summary>Its foot stands over a crossing's end and is carried on down to it (RoadStairRuns.EndUnderFoot): a flight off a
    /// bridge, as a flight off a viaduct's deck row is (<see cref="DeckTop"/>).</summary>
    internal bool OffACrossingsEnd;
}

/// <summary>
/// The staircases of a generated road. The pathfinder buys a step too steep for road as a stair step
/// and keeps the steps it bought; once the path has been trimmed and fitted to
/// its ends, the stretches of it that lie along those steps are found here,
/// joined where only a little road would lie between them, and each is laid
/// out by <see cref="StairLayout"/> in its biome's kit. The road is cut at them
/// as at a bridge: nothing is levelled or painted on a staircase. Pure logic.
/// </summary>
public static partial class RoadStairRuns
{
    /// <summary>
    /// Two staircases with less road than this between them are one: the
    /// stretch between is laid by the stair layout too, as floors and
    /// stairs hugging the ground (stone blocks rather than earthworks
    /// between two stair runs that are close together; 20 m is the working value).
    /// </summary>
    public const float StoneGap = 20f;
    /// <summary>A path point this close to a stair step lies on it (the path's
    /// ends are moved a little by trimming; its middle points are cell centres).</summary>
    public const float OnStep = 1f;
    /// <summary>Stair pieces and their landing earthwork keep this far off another location's footprint, metres.</summary>
    public const float LocationMargin = 1f;
    /// <summary>Stairs on generated roads are this wide: two lanes, 4 m, one wider stair (<see cref="StairWidth.TwoStairs"/>,
    /// <see cref="StairLanes"/>). A staircase that cannot be laid at its width is not laid narrower: 4 m only.</summary>
    public static float Width => StairWidth.TwoStairs.Metres;
    /// <summary>How wide <paramref name="plan"/> was laid (its own width once emitted, <see cref="Width"/> before).</summary>
    public static float WidthOf(StairPlan plan) => plan.Width > 0f ? plan.Width : Width;
    /// <summary>
    /// Where the ground between two staircases going the same way is steeper
    /// than this share of the road's grade cap, the road between them could
    /// not be built, and they are one staircase however far apart, up to
    /// <see cref="SteepGapReach"/>: 217 roads on one world were refused for
    /// "ends too far apart for the cap" between two staircases.
    /// </summary>
    public const float SteepGapShare = 0.8f;
    /// <summary>
    /// The longest road between two staircases going the same way that is still laid as one staircase
    /// (<see cref="SteepGapShare"/>); and so also the longest level going one staircase's layout may carry: a layout whose
    /// corridor leaves more than this over its climb is refused before its search (<see cref="LevelGoing"/>).
    /// </summary>
    public const float SteepGapReach = 80f;
    /// <summary>Per-leg search budget of a road staircase's layout, in pieces.</summary>
    public const int GenerationExpansions = 50000;
    /// <summary>Total search budget of a road staircase's layout, every leg and backtrack together.</summary>
    public const int GenerationTotalExpansions = 160000;
    /// <summary>Stall budget of a road staircase's layout: a leg gives up after this many pieces without getting any
    /// nearer the goal.</summary>
    public const int GenerationStall = 4000;
    /// <summary>Floor rows a generated staircase ends on at its top, for the road to meet; and the landing rows a road carried
    /// onto a staircase keeps at each end, its foot and its top alike (CarryEnd): the road meets that row, never runs through
    /// it.</summary>
    public const int TopLandings = 1;

    /// <summary>Layouts already made this generation, by ends and kit: a road's
    /// staircases are laid again on every retry and replan, and by every later
    /// road over the same face.</summary>
    private static readonly PlanCache s_plans = new();
    /// <summary>Layouts laid with their top pad kept off their own cuts, by their key and the pad.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(PlanKey, StairLayout.KeptPadArea), StairPlan> s_keptPadPlans = new();
    /// <summary>The longest stretch a generated road's staircase is laid out over. As set (RoadRules, the config's; tests vary it).</summary>
    internal static float MaxStairSpan => RoadRules.Ambient.MaxStairSpan;
    /// <summary>Whether a layout over level going (<see cref="LevelGoing"/>) is refused. On; as set (RoadRules, the config's; tests vary it).</summary>
    internal static bool RefuseLevelGoing => RoadRules.Ambient.RefuseLevelGoing;

    /// <summary>
    /// How much of a staircase from <paramref name="a"/> to <paramref name="b"/> along <paramref name="corridor"/> (the
    /// straight line where none is given) would be level going, not a climb: the corridor's length less a stair's run
    /// (<see cref="StairLayout.PieceRun"/>) for each stair's rise (<see cref="StairLayout.PieceRise"/>) of the ground's
    /// climb and drop walked along it (<see cref="CorridorGround"/>). Ends at a similar height with a valley or a ridge
    /// between are climbing: the ground's own climb and drop count, not only the ends'. Level going past
    /// <see cref="SteepGapReach"/> is longer than any staircase carries.
    /// </summary>
    internal static float LevelGoingLeft(Vector2 a, Vector2 b, IReadOnlyList<Vector2>? corridor, Func<float, float, float> ground)
    {
        var (length, climb, drop) = CorridorGround(a, b, corridor, ground);
        return length - (climb + drop) * StairLayout.PieceRun / StairLayout.PieceRise;
    }

    /// <summary>Whether a staircase's layout from <paramref name="a"/> to <paramref name="b"/> along
    /// <paramref name="corridor"/> carries more level going than <see cref="SteepGapReach"/> (<see cref="LevelGoingLeft"/>).</summary>
    internal static bool LevelGoing(Vector2 a, Vector2 b, IReadOnlyList<Vector2>? corridor, Func<float, float, float> ground) =>
        LevelGoingLeft(a, b, corridor, ground) > SteepGapReach;

    /// <summary>The ground along a layout's corridor, as its search follows it (a, the corridor's points, b; the straight
    /// line where it has none), read every <see cref="StairLayout.PieceRun"/> with the layout's own ground: its length, and
    /// its total climb and drop walked from a to b.</summary>
    internal static (float length, float climb, float drop) CorridorGround(Vector2 a, Vector2 b, IReadOnlyList<Vector2>? corridor,
        Func<float, float, float> ground)
    {
        float length = 0f, climb = 0f, drop = 0f, last = ground(a.x, a.y);
        Vector2 from = a;
        void Walk(Vector2 to)
        {
            float len = Vector2.Distance(from, to);
            if (len * len <= 0.01f) return;
            int n = Mathf.Max(1, Mathf.CeilToInt(len / StairLayout.PieceRun));
            for (int k = 1; k <= n; k++)
            {
                Vector2 p = Vector2.Lerp(from, to, k / (float)n);
                float h = ground(p.x, p.y);
                if (h > last) climb += h - last; else drop += last - h;
                last = h;
            }
            length += len;
            from = to;
        }
        if (corridor != null) foreach (Vector2 p in corridor) Walk(p);
        Walk(b);
        return (length, climb, drop);
    }
    /// <summary>The share of the allowance a road's staircase layout gets where another follows if it fails
    /// (held to the road's headings, then free in its cells; the last, free anywhere, gets it all): a half.
    /// As set (RoadRules, the config's; tests vary it).</summary>
    internal static int HeldShare => RoadRules.Ambient.HeldShare;

    /// <summary>
    /// The ground as locations will leave it (<see cref="PlacedLocations.GroundAt(float, float, WorldGenerator)"/>, its one owner)
    /// on a 1 m lattice, read between lattice points as the game's terrain mesh joins its vertices (<see cref="BuriedPieces.BetweenVertices"/>, two triangles a metre cell):
    /// the natural ground, and in the footprint of a location placed before its roads the ground it levels. Each
    /// worker thread keeps its own tiles of <see cref="TileSize"/> metres, plain
    /// arrays filled as they are first read: a layout asks the ground millions of
    /// times, and sampled afresh by each, the world generator's blended noise made
    /// one island take 401 s in game; shared through a concurrent
    /// dictionary, the lookups themselves were the cost (slower still).
    /// </summary>
    private const int TileShift = 4, TileSize = 1 << TileShift, TileArea = TileSize * TileSize;
    private const int TileSlotBits = 11, TileSlots = 1 << TileSlotBits;
    internal sealed class GroundScratch : RoadNetworkGenerator.GenerationScratch
    {
        /// <summary>Direct-mapped cache of <see cref="TileSlots"/> 16x16 m lattice tiles (capped at ~2 MB per worker thread).
        /// Field name kept as <c>Tiles</c> for GenerationScratchTests reflection.</summary>
        public float[]?[]? Tiles;
        public ulong[]? TileKeys;
        public int Generation;
        public WorldGenerator? World;
        public int LastI, LastK;
        public float[]? Last;
        /// <summary>The points this thread read last and what they read (<see cref="GroundAt"/>'s table: a direct-mapped slot per
        /// point's bits), made afresh with the tiles (<see cref="Fresh"/>).</summary>
        public ulong[]? MemoKeys;
        public float[]? MemoValues;
        internal override void Clear()
        {
            Tiles = null;
            TileKeys = null;
            World = null;
            Last = null;
            MemoKeys = null;
            MemoValues = null;
        }
    }

    [ThreadStatic] private static GroundScratch? t_ground;
    /// <summary>An island finished on this worker thread (RoadNetworkGenerator.LetGoOfIsland): drop this thread's ground
    /// lattice tiles (which belong to the finished island's coordinates) so idle workers hold nothing.</summary>
    internal static void ForgetThreadGround() => t_ground?.Clear();
    private static int s_generation;
    /// <summary>Changes whenever the ground the planners read may have (<see cref="ForgetGround"/>).</summary>
    internal static int GroundGeneration => s_generation;

    internal static float GroundAt(float x, float z, WorldGenerator world)
    {
        // The thread's tiles read once a call (a thread-static read is dear under the game's Mono), made afresh only where
        // they are stale (Fresh).
        GroundScratch? scratch = t_ground;
        if (scratch == null || scratch.Generation != s_generation || !ReferenceEquals(scratch.World, world))
        {
            Fresh(world);
            scratch = t_ground!;
        }
        return GroundAt(scratch, x, z, world);
    }

    /// <summary><see cref="GroundAt(float, float, WorldGenerator)"/> using a <see cref="GroundScratch"/> already checked by <see cref="FreshVertexReader"/>.</summary>
    internal static float GroundAt(GroundScratch scratch, float x, float z, WorldGenerator world)
    {
        // A point read again since its slot was last taken answers from the table: the same bits read the same corners the
        // same way. A third of a staircase search's reads repeat a point read just before (the support, ridge and fit readers
        // each read the same row).
        ulong key = ((ulong)(uint)FloatBits.ToInt(x) << 32) | (uint)FloatBits.ToInt(z);
        int slot = (int)((key * 0x9E3779B97F4A7C15UL) >> (64 - MemoBits));
        ulong[] memoKeys = scratch.MemoKeys!;
        float[] memoValues = scratch.MemoValues!;
        if (memoKeys[slot] == key && key != NoKey) return memoValues[slot];
        int x0 = Mathf.FloorToInt(x), z0 = Mathf.FloorToInt(z);
        float fx = x - x0, fz = z - z0;
        bool lowerTri = fx + fz <= 1f;
        int ti = TileOf(x0), tk = TileOf(z0), i = x0 & (TileSize - 1), k = z0 & (TileSize - 1);
        float h00 = 0f, h10, h01, h11 = 0f;
        // The cell's three active triangle corners in one tile (all but its last row and column): the tile found once.
        // BetweenVertices only reads (h00, h10, h01) when fx + fz <= 1 and (h11, h01, h10) otherwise.
        if (i + 1 < TileSize && k + 1 < TileSize)
        {
            float[] tile = scratch.Last != null && scratch.LastI == ti && scratch.LastK == tk ? scratch.Last : Tile(ti, tk);
            int at = k * TileSize + i;
            if (lowerTri) { h00 = tile[at]; if (float.IsNaN(h00)) h00 = Read(tile, at, x0, z0, world); }
            else { h11 = tile[at + TileSize + 1]; if (float.IsNaN(h11)) h11 = Read(tile, at + TileSize + 1, x0 + 1, z0 + 1, world); }
            h10 = tile[at + 1]; if (float.IsNaN(h10)) h10 = Read(tile, at + 1, x0 + 1, z0, world);
            h01 = tile[at + TileSize]; if (float.IsNaN(h01)) h01 = Read(tile, at + TileSize, x0, z0 + 1, world);
        }
        else
        {
            if (lowerTri) h00 = Lattice(x0, z0, world);
            else h11 = Lattice(x0 + 1, z0 + 1, world);
            h10 = Lattice(x0 + 1, z0, world);
            h01 = Lattice(x0, z0 + 1, world);
        }
        memoKeys[slot] = key;
        // Answered as stored, so a read and its repeat answer the same bits (the game's Mono may hold the mean wider until a store).
        memoValues[slot] = BuriedPieces.BetweenVertices(fx, fz, h00, h10, h01, h11);
        return memoValues[slot];
    }

    /// <summary>The size of <see cref="GroundAt"/>'s table of recent reads: 4096 slots, 48 KB a thread.</summary>
    private const int MemoBits = 12, MemoSlots = 1 << MemoBits;
    /// <summary>A slot holding no point (the bits of (NaN, NaN), never asked as a key).</summary>
    private const ulong NoKey = ulong.MaxValue;

    /// <summary>This thread's tiles, made afresh where the ground has changed since they were filled
    /// (<see cref="GroundGeneration"/>) or they are another world's.</summary>
    private static void Fresh(WorldGenerator world)
    {
        GroundScratch? scratch = t_ground;
        if (scratch == null || scratch.Generation != s_generation || !ReferenceEquals(scratch.World, world))
        {
            if (scratch == null || scratch.Released) t_ground = scratch = new GroundScratch();
            scratch.Tiles = new float[TileSlots][];
            scratch.TileKeys = new ulong[TileSlots];
            scratch.Generation = s_generation;
            scratch.World = world;
            scratch.Last = null;
            ulong[] keys = scratch.MemoKeys ??= new ulong[MemoSlots];
            scratch.MemoValues ??= new float[MemoSlots];
            for (int n = 0; n < keys.Length; n++) keys[n] = NoKey;
        }
    }

    /// <summary>
    /// The ground as locations will leave it at the lattice point (<paramref name="i"/>, <paramref name="k"/>), whole metres:
    /// <see cref="PlacedLocations.GroundAt(float, float, WorldGenerator)"/> there, to the bit, read once a thread until the
    /// ground next changes (<see cref="ForgetGround"/>): the ground before roads at a heightmap vertex
    /// (RoadNetworkGenerator.GroundBeforeRoads), which the earthwork cap reads at every vertex a road's surface covers, for
    /// every road it measures again.
    /// </summary>
    /// <summary>Ensures this thread's 1 m ground lattice is ready for <paramref name="world"/> and returns it so a hot loop
    /// can read vertices through <see cref="GroundAtVertex(GroundScratch, int, int, WorldGenerator)"/> without repeating the check.</summary>
    internal static GroundScratch FreshVertexReader(WorldGenerator world)
    {
        Fresh(world);
        return t_ground!;
    }

    internal static float GroundAtVertex(int i, int k, WorldGenerator world) =>
        GroundAtVertex(FreshVertexReader(world), i, k, world);

    /// <summary><see cref="GroundAtVertex(int, int, WorldGenerator)"/> using a <see cref="GroundScratch"/> already checked by <see cref="FreshVertexReader"/>.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static float GroundAtVertex(GroundScratch scratch, int i, int k, WorldGenerator world)
    {
        int ti = TileOf(i), tk = TileOf(k);
        float[] tile = scratch.Last != null && scratch.LastI == ti && scratch.LastK == tk ? scratch.Last : Tile(ti, tk);
        int at = (k - tk * TileSize) * TileSize + (i - ti * TileSize);
        float h = tile[at];
        if (float.IsNaN(h)) return Read(tile, at, i, k, world);
        t_vertexKnown++;
        return h;
    }

    /// <summary>Reads <see cref="GroundAtVertex"/> answered from this thread's lattice without reading the ground.</summary>
    [ThreadStatic] private static long t_vertexKnown;
    internal static long VertexReadsKnown => t_vertexKnown;

    /// <summary>The tile a lattice index falls in (rounded down; TileSize == 16 == 1 &lt;&lt; 4).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int TileOf(int i) => i >> TileShift;

    private static float Lattice(int i, int k, WorldGenerator world)
    {
        int ti = TileOf(i), tk = TileOf(k);
        return Read(Tile(ti, tk), (k - tk * TileSize) * TileSize + (i - ti * TileSize), i, k, world);
    }

    /// <summary>This thread's tile (<paramref name="ti"/>, <paramref name="tk"/>), made or reused in its direct-mapped slot.</summary>
    private static float[] Tile(int ti, int tk)
    {
        GroundScratch scratch = t_ground!;
        float[]? tile = scratch.Last != null && scratch.LastI == ti && scratch.LastK == tk ? scratch.Last : null;
        if (tile == null)
        {
            ulong key = (ulong)Geometry2D.CellKey(ti, tk);
            int slot = (int)((key * 0x9E3779B97F4A7C15UL) >> (64 - TileSlotBits));
            float[]?[] tiles = scratch.Tiles!;
            ulong[] tileKeys = scratch.TileKeys!;
            if (tiles[slot] is float[] hit && tileKeys[slot] == key)
            {
                tile = hit;
            }
            else
            {
                tile = tiles[slot] ?? (tiles[slot] = new float[TileArea]);
                for (int n = 0; n < TileArea; n++) tile[n] = float.NaN;
                tileKeys[slot] = key;
            }
            scratch.Last = tile;
            scratch.LastI = ti;
            scratch.LastK = tk;
        }
        return tile;
    }

    /// <summary>The lattice point (<paramref name="i"/>, <paramref name="k"/>), at <paramref name="at"/> in its tile: read
    /// from the ground as locations leave it the first time.</summary>
    private static float Read(float[] tile, int at, int i, int k, WorldGenerator world)
    {
        float h = tile[at];
        if (float.IsNaN(h)) tile[at] = h = PlacedLocations.GroundAt(i, k, world);
        return h;
    }

    /// <summary>Forget the lattice on every thread: the locations placed before their roads changed (<see cref="PlacedLocations"/>),
    /// or their footprints (RoadLocationProtection, which says whose ground a point is in), so the ground as they leave it did. Filled before they were made ready, a thread's tiles kept the natural ground in
    /// their footprints. The layouts already laid are kept: the locations are made ready as a generation is prepared, before
    /// any is laid.</summary>
    internal static void ForgetGround() => System.Threading.Interlocked.Increment(ref s_generation);

    /// <summary>
    /// The ground a staircase is laid out on (one owner): its search reads it, and its kit chooses its supports on it when it
    /// lays them (<see cref="StairStructures.Dresser"/>), so the search and the first build choose the same. A road's staircase
    /// and a way onto a placed location's landing, this lattice (<see cref="GroundAt"/>), which carries the location's preload in
    /// its footprint (<see cref="PlacedLocations.GroundAt(float, float, WorldGenerator)"/>). Chosen on the natural ground, a flight
    /// over a fill hung arches through it and one over a cut stood off it; chosen on the continuous ground, which differs from the
    /// lattice between its metres, a piece near the wall's height was arched where the search had priced a wall (or the other way
    /// round), and one it had refused could be laid hanging: a way onto a landing was searched on the location's own grid, the
    /// lattice's metres, out to the grid's edge, and dressed on the continuous ground past its footprint's.
    /// The one owner of ground readers (docs/OWNERS.md).
    /// </summary>
    private static volatile LatticeGround? s_planningGround;

    internal static void ClearPlanningGround() => s_planningGround = null;

    internal static Func<float, float, float> PlanningGround(WorldGenerator world)
    {
        LatticeGround? cached = s_planningGround;
        if (cached != null && ReferenceEquals(cached.World, world)) return cached.Delegate;
        cached = new LatticeGround(world);
        s_planningGround = cached;
        return cached.Delegate;
    }

    /// <summary>The planning lattice (<see cref="GroundAt"/>) as a named reader, so <see cref="HighestOver"/> can see the ground
    /// it bounds is the lattice.</summary>
    internal sealed class LatticeGround
    {
        internal readonly WorldGenerator World;
        internal readonly Func<float, float, float> Delegate;
        internal LatticeGround(WorldGenerator world) { World = world; Delegate = At; }
        internal float At(float x, float z) => GroundAt(x, z, World);
    }

    /// <summary>No lower than the most <paramref name="ground"/> can read anywhere in the box: on the planning lattice the
    /// highest vertex of every mesh cell the box touches (<see cref="GroundAt"/> reads a weighted mean of its cell's corners); through
    /// a road's end (RoadEndRing.RingGround) that, or the road's height where the box comes within a centimetre of the ring (a
    /// conservative reading of its own test, which the game's Mono may round differently at the edge). +inf where the ground is not
    /// one of those readers (a levelled or cut ground: no bound, every point read), or a vertex is not a number.</summary>
    internal static float HighestOver(Func<float, float, float> ground, float minX, float maxX, float minZ, float maxZ)
    {
        object? t = ground.Target;
        if (t is LatticeGround lattice)
            return HighestOver(FreshVertexReader(lattice.World), lattice.World, minX, maxX, minZ, maxZ);
        if (t is RoadEndRing.RingGround ring)
        {
            float inner = HighestOver(ring.Inner, minX, maxX, minZ, maxZ);
            float nx = Mathf.Clamp(ring.Centre.x, minX, maxX) - ring.Centre.x, nz = Mathf.Clamp(ring.Centre.y, minZ, maxZ) - ring.Centre.y;
            bool touches = nx * nx + nz * nz <= (ring.Reach + 0.01f) * (ring.Reach + 0.01f);
            return touches ? Mathf.Max(inner, ring.Height) : inner;
        }
        return float.PositiveInfinity;
    }

    /// <summary><see cref="HighestOver(Func{float, float, float}, float, float, float, float)"/> on a <see cref="GroundScratch"/> already checked by <see cref="FreshVertexReader"/>.</summary>
    internal static float HighestOver(GroundScratch scratch, WorldGenerator world, float minX, float maxX, float minZ, float maxZ)
    {
        int i0 = Mathf.FloorToInt(minX), i1 = Mathf.FloorToInt(maxX) + 1, k0 = Mathf.FloorToInt(minZ), k1 = Mathf.FloorToInt(maxZ) + 1;
        float hi = float.NegativeInfinity;
        int ti0 = TileOf(i0), tk0 = TileOf(k0);
        if (ti0 == TileOf(i1) && tk0 == TileOf(k1))
        {
            float[] tile = scratch.Last != null && scratch.LastI == ti0 && scratch.LastK == tk0 ? scratch.Last : Tile(ti0, tk0);
            int lx0 = i0 - ti0 * TileSize, lz0 = k0 - tk0 * TileSize;
            int nx = i1 - i0 + 1, nz = k1 - k0 + 1;
            long known = 0;
            for (int dz = 0; dz < nz; dz++)
            {
                int k = k0 + dz;
                int rowAt = (lz0 + dz) * TileSize + lx0;
                for (int dx = 0; dx < nx; dx++)
                {
                    int at = rowAt + dx;
                    float h = tile[at];
                    if (float.IsNaN(h)) h = Read(tile, at, i0 + dx, k, world);
                    else known++;
                    if (float.IsNaN(h)) { t_vertexKnown += known; return float.PositiveInfinity; }
                    if (h > hi) hi = h;
                }
            }
            t_vertexKnown += known;
            return hi;
        }
        for (int k = k0; k <= k1; k++)
            for (int i = i0; i <= i1; i++)
            {
                float h = GroundAtVertex(scratch, i, k, world);
                if (float.IsNaN(h)) return float.PositiveInfinity;
                if (h > hi) hi = h;
            }
        return hi;
    }

    /// <summary>The ground <paramref name="run"/> was laid out on: the planning lattice (<see cref="PlanningGround(WorldGenerator)"/>).</summary>
    internal static Func<float, float, float> PlanningGround(StairRun run, WorldGenerator world) => PlanningGround(world);

    /// <summary>
    /// The ground a staircase's layout is laid out on (<see cref="Plan"/>, <see cref="LocationLay"/>), and what names it in the
    /// layouts made this generation (<see cref="PlanCache"/>): the ground itself (<see cref="Read"/>) is made here from the
    /// fields that name it, so a key and the ground its layout was laid on cannot disagree. A road's staircase, this world's
    /// planning lattice (<see cref="PlanningGround(WorldGenerator)"/>); laid again from a
    /// crossing's end, that lattice levelled to the end's height along the road between the end and the foot
    /// (<see cref="Levelled"/>, <see cref="FromTheEndsHeight"/>); or a ground a caller
    /// gives, named by itself (<see cref="Own"/>, tests). Each is read as it stands, as the locations placed first leave it: a
    /// key takes in the lattice's generation (<see cref="GroundGeneration"/>) where its layout is laid, beside this.
    /// </summary>
    internal readonly struct LayoutGround : IEquatable<LayoutGround>
    {
        internal enum Source { Lattice, Levelled, Own }

        public readonly Source Of;
        /// <summary>The world whose planning lattice it is, or reads over.</summary>
        public readonly WorldGenerator? World;
        /// <summary>Levelled: the crossing end's foot and the staircase's, and the end's height.</summary>
        public readonly Vector2 Meet, Foot;
        public readonly float Height;
        /// <summary>Own: the ground given.</summary>
        public readonly Func<float, float, float>? Given;
        /// <summary>The ground itself.</summary>
        public readonly Func<float, float, float> Read;

        private LayoutGround(Source of, WorldGenerator? world, Vector2 meet, Vector2 foot, float height,
            Func<float, float, float>? given, Func<float, float, float> read)
        {
            (Of, World, Meet, Foot, Height, Given, Read) = (of, world, meet, foot, height, given, read);
        }

        /// <summary>The planning lattice of <paramref name="world"/>.</summary>
        public static LayoutGround Lattice(WorldGenerator world) =>
            new(Source.Lattice, world, default, default, 0f, null, PlanningGround(world));

        /// <summary>The planning lattice of <paramref name="world"/> levelled to <paramref name="height"/> a road's width across
        /// the road from <paramref name="meet"/> (a crossing end's foot) to <paramref name="foot"/> (a staircase's): no higher there.</summary>
        public static LayoutGround Levelled(WorldGenerator world, Vector2 meet, Vector2 foot, float height)
        {
            Func<float, float, float> ground = PlanningGround(world);
            float Levelled(float x, float z)
            {
                float g = ground(x, z);
                return Geometry2D.DistanceToSegment(new Vector2(x, z), meet, foot) <= RoadConstants.RoadWidth / 2f ? Mathf.Min(g, height) : g;
            }
            return new(Source.Levelled, world, meet, foot, height, null, Levelled);
        }

        /// <summary>A ground of the caller's own, named by itself.</summary>
        public static LayoutGround Own(Func<float, float, float> ground) =>
            new(Source.Own, null, default, default, 0f, ground, ground);

        private static int Bits(float v) => TerrainFingerprint.Bits(v);
        private static bool Same(float a, float b) => Bits(a) == Bits(b);
        private static bool Same(Vector2 a, Vector2 b) => Same(a.x, b.x) && Same(a.y, b.y);

        /// <summary>The same ground: the same source, world and fields, floats bit for bit, a given ground by reference.</summary>
        public bool Equals(LayoutGround o) =>
            Of == o.Of && ReferenceEquals(World, o.World) && Same(Meet, o.Meet) && Same(Foot, o.Foot) && Same(Height, o.Height)
            && ReferenceEquals(Given, o.Given);

        public override bool Equals(object? obj) => obj is LayoutGround o && Equals(o);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = (int)Of * 31 + (World == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(World));
                h = (h * 31 + Bits(Meet.x)) * 31 + Bits(Meet.y);
                h = (h * 31 + Bits(Foot.x)) * 31 + Bits(Foot.y);
                h = h * 31 + Bits(Height);
                return h * 31 + (Given == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Given));
            }
        }
    }

    /// <summary>The centre of the location a staircase onto a location's landing (<see cref="StairRun.KeepsLocationRocks"/>) comes into at
    /// its <see cref="StairRun.To"/> end (<see cref="IntoTheLocation(Vector2)"/>): the footprint that end stands in. Null for any other staircase, or where no
    /// footprint holds that end.</summary>
    internal static Vector2? LocationOf(StairRun run)
    {
        if (!run.KeepsLocationRocks) return null;
        return RoadLocationProtection.NearestFootprint(run.To, 0f, out RoadLocationProtection.Footprint f) ? IntoTheLocation(f.Centre) : null;
    }

    public static void ResetCache()
    {
        System.Threading.Interlocked.Increment(ref s_generation);
        s_planningGround = null;
        s_plans.Clear();
        s_rowStairsRefused.Clear();
        s_keptPadPlans.Clear();
        StairKeepOut.Reset();
        s_laid.Clear();
        s_laidUnder.Clear();
        StairLayout.ResetSupportRefusals();
        StairSupport.ResetCounts();
        ShapedOverCap = PadsKeptRelaid = PlainAfterPad = TrenchRefused = 0;
        Crests = ClimbedOn = TopFloors = FeetLowered = LaneStarts = LaneArrivals = SmallPieceJoins = SmallPieces = FeetLoweredToEnds = FeetSunkAtEnds = SunkStairsLaid = FeetFacedFreely = RidgesBridged = RidgesSnapped = OverItsOwnWalkRefused = BeyondBlocked = TopJoinsSnapped = TopJoinsClipped = TopJoinsAsTheyStand = TopJoinsClipSunk = TopJoinsRefused = ValleysMet = FootAprons = FeetFinished = RingEndsThrough = CrestStubs = ValleysSpanned = BackTracksJoined = BackTracksMerged = BackTracksRefused = FlightLandings = FeetStartedLower = RidgesToFeet = KitsRelaid = RidgeTopsRoaded = ApproachesNotFacingIn = ApproachFacingReruns = AimsBuried = LaidBesideTheirAim = BareTopsKept = MergesFreeSkipped = LoneShortFlightsRefused = 0;
        RoadFeetAcross = MergedFeetAcross = RoadTopsAcross = ApproachStartsAcross = ApproachLayoutsAcross = LocationChecksAcross = 0;
        Array.Clear(RingEnds, 0, RingEnds.Length);
        PadsAtFeet = PadsAtTops = 0;
        FootLandingsRaised = FeetCarriedOnto = TopsCarriedOnto = EndsCarried = EndsTried = RoadOntoCalls = RoadOntoUnplanned = CarriesReused = 0;
        Array.Clear(EndsByFloorRows, 0, EndsByFloorRows.Length);
        EndFloorsKept.Clear();
        PadsRefused.Clear();
        StairChain.ResetLog();
        Rejections.Clear();
        LayFailures.Clear();
        s_keptGroundSaid.Clear();
        s_described = 0;
    }

    /// <summary>
    /// The index ranges of <paramref name="path"/> to climb on stairs. A
    /// staircase only goes one way, so where the path turns from climbing to
    /// descending (over a ridge, through a gully) it is two staircases, and
    /// two are joined across a short gap only when they go the same way: a
    /// layout climbs from its lower end to its upper and cannot cross a crest.
    /// <paramref name="height"/> null: all one way.
    /// </summary>
    public static List<(int from, int to)> Find(IReadOnlyList<Vector2> path, IReadOnlyList<(Vector2 from, Vector2 to)> steps,
        Func<Vector2, float>? height = null, IReadOnlyList<RoadCrossing>? crossings = null)
    {
        var runs = new List<(int from, int to, int way)>();
        if (steps.Count == 0) return new List<(int, int)>();
        int Way(int a, int b) => height == null || height(path[b]) >= height(path[a]) ? 1 : -1;
        for (int i = 1; i < path.Count; i++)
        {
            if (!OnAStep(path[i - 1], path[i], steps)) continue;
            int way = Way(i - 1, i);
            if (runs.Count > 0 && runs[runs.Count - 1].to == i - 1 && runs[runs.Count - 1].way == way)
                runs[runs.Count - 1] = (runs[runs.Count - 1].from, i, way);
            else
                runs.Add((i - 1, i, way));
        }
        // Join runs with only a little road between them, going the same way, or
        // with road between them too steep to build.
        float steep = RoadGrade.Configured * SteepGapShare;
        for (int r = runs.Count - 1; r > 0; r--)
        {
            if (runs[r - 1].way != runs[r].way) continue;
            // Never merge two stair stretches across a river crossing or viaduct between them.
            if (crossings != null && crossings.Any(c => c.FromIndex < runs[r].from && c.ToIndex > runs[r - 1].to)) continue;
            float gap = 0f;
            for (int i = runs[r - 1].to + 1; i <= runs[r].from; i++) gap += Vector2.Distance(path[i - 1], path[i]);
            bool tooSteep = height != null && gap < SteepGapReach && gap > 0f
                && FloatBits.Abs(height(path[runs[r].from]) - height(path[runs[r - 1].to])) / gap > steep;
            if (gap >= StoneGap && !tooSteep) continue;
            if (runs[r - 1].to < runs[r].from && Way(runs[r - 1].to, runs[r].from) != runs[r].way) continue;
            runs[r - 1] = (runs[r - 1].from, runs[r].to, runs[r].way);
            runs.RemoveAt(r);
        }
        return runs.ConvertAll(r => (r.from, r.to));
    }

    /// <summary>
    /// How far apart a crest pair's two ends may stand for the road to be tried straight across the hump between them
    /// (<see cref="Humps"/>): six pathfinding cells. The search reads ground only cell to cell, 8 m apart, and over a hump a
    /// few cells across a single steep cell step buys a stair (the knoll at -6955,3372: 32.5, 36.0, 35.5, 31.0 at 8 m from
    /// end to end, its two staircases wound west up to a landing at 40 and back down); across more cells than this, the
    /// search's own grade reading has room to find the road, and a straight line takes the road far off its route.
    /// </summary>
    public const float HumpReach = 6f * RoadPathfinder.CellSize;

    /// <summary>
    /// The crest pairs of <paramref name="path"/>'s stair stretches (<see cref="Find"/>, the ground of
    /// <paramref name="world"/>): a stretch climbing to a point and the next coming down from it, both ends lower than that
    /// point, the two ends within <see cref="HumpReach"/> of each other. Each as the indices of its two ends, in path order.
    /// </summary>
    internal static List<(int from, int to)> Humps(List<Vector2> path, IReadOnlyList<(Vector2 from, Vector2 to)> steps, WorldGenerator world)
    {
        var humps = new List<(int, int)>();
        float Ground(Vector2 p) => GroundAt(p.x, p.y, world);
        List<(int from, int to)> stretches = Find(path, steps, Ground);
        for (int r = 1; r < stretches.Count; r++)
        {
            var (up, down) = (stretches[r - 1], stretches[r]);
            if (up.to != down.from) continue;
            float top = Ground(path[up.to]);
            if (Ground(path[up.from]) >= top || Ground(path[down.to]) >= top) continue;
            if (Vector2.Distance(path[up.from], path[down.to]) <= HumpReach) humps.Add((up.from, down.to));
        }
        return humps;
    }

    /// <summary>The stair steps of <paramref name="steps"/> that none of path[from..to]'s segments lies on: the steps a
    /// road keeps where that stretch is laid as road instead.</summary>
    internal static List<(Vector2 from, Vector2 to)> StepsOff(List<Vector2> path, int from, int to, IReadOnlyList<(Vector2 from, Vector2 to)> steps)
    {
        var kept = new List<(Vector2, Vector2)>();
        foreach (var step in steps)
        {
            bool on = false;
            for (int i = from + 1; i <= to && !on; i++) on = OnAStep(path[i - 1], path[i], new[] { step });
            if (!on) kept.Add(step);
        }
        return kept;
    }

    private static bool OnAStep(Vector2 a, Vector2 b, IReadOnlyList<(Vector2 from, Vector2 to)> steps)
    {
        foreach (var (from, to) in steps)
            if (Geometry2D.DistanceToSegment(a, from, to) <= OnStep && Geometry2D.DistanceToSegment(b, from, to) <= OnStep
                && Vector2.Distance(a, b) > 0.5f)
                return true;
        return false;
    }

    /// <summary>What a staircase refused for <see cref="OnKeptGround"/> is called in the logs (<see cref="Refusal.ExcludedZone"/>).</summary>
    internal const string ExcludedZone = "on ground the network keeps out of";

    /// <summary>Whether a staircase's bodies or cuts enter a location its road does not go to, or (while planning goes round
    /// kept zones) an avoided zone (<see cref="NetworkGround.StructureRefusal"/>). Its own location alone is exempt. Placement
    /// separately asks the writers' zones.</summary>
    internal static bool OnKeptGround(StairPlan plan, Vector2? location = null) =>
        GroundRefusal(plan, out _, location) != null;

    private static string? GroundRefusal(StairPlan plan, out Vector2 at, Vector2? location = null)
    {
        at = default;
        if (!NetworkCutoff.AvoidsAny)
        {
            var pieces = plan.Pieces;
            bool anyNear = false;
            for (int i = 0; i < pieces.Count; i++)
            {
                Vector3 pos = pieces[i].Position;
                if (!RoadLocationProtection.NoneWithin(new Vector2(pos.x, pos.z), DressedReach))
                {
                    anyNear = true;
                    break;
                }
            }
            if (!anyNear) return null;
        }
        return NetworkGround.StructureRefusal(plan.Pieces.Select(StairRun.LaidPiece), new[] { new RoadLocationProtection.Targets(null, location) }, out at, plan.Cuts);
    }

    /// <summary>
    /// Whether a staircase the lay hands on whole (<paramref name="span"/> on <paramref name="path"/>) enters ground its road's
    /// final check keeps it out of (ManualRoads' AddStairs, StairStructures.Refusal): read as that check reads it, by its one
    /// owner (StairStructures.LocationRefusal), against the same targets (<paramref name="targets"/>, the road's, as its
    /// PlannedPath holds them) and the same pieces, its walk first, then as its kit lays it, dressed on the planning ground
    /// (StairStructures.Dressing), with its cuts: a parapet or a support standing outside its walk in a location its road does
    /// not go to refuses it here, the lay trying another layout, never its road at the final check; nothing in a location its road goes to does. Not
    /// read where nothing it could enter stands near: no zone avoided, and no location's footprint within
    /// <see cref="DressedReach"/> of a walked piece.
    /// </summary>
    internal static bool OnKeptGround(RoadStairSpan span, List<Vector2> path, WorldGenerator world, RoadRules rules,
        RoadLocationProtection.Targets targets = default) =>
        KeptGroundRefusal(span, path, world, rules, targets) != null;

    /// <summary><see cref="OnKeptGround(RoadStairSpan, List{Vector2}, WorldGenerator, RoadRules, RoadLocationProtection.Targets)"/>
    /// said: null where it may be laid, else which reading refused it ("its walk or cuts" or "its kit's dressing") and the one
    /// owner's reason (NetworkGround.StructureRefusal: the piece's prefab and place, and the location's footprint or the zone).
    /// The same reading, the same quick answer where nothing it could enter stands near.</summary>
    internal static string? KeptGroundRefusal(RoadStairSpan span, List<Vector2> path, WorldGenerator world, RoadRules rules,
        RoadLocationProtection.Targets targets = default)
    {
        StairPlan plan = span.Plan;
        if (!NetworkCutoff.AvoidsAny && plan.Pieces.TrueForAll(p => p.Kind == StairPieceKind.Support
            || RoadLocationProtection.NoneWithin(new Vector2(p.Position.x, p.Position.z), DressedReach))) return null;
        bool onPath = span.FromIndex >= 0 && span.ToIndex < path.Count && span.FromIndex <= span.ToIndex;
        StairRun run = onPath
            ? RoadNetworkGenerator.RunOf(path[span.FromIndex], path[span.ToIndex], plan, span.Kit, atLocation: false, span.FromPoint, span.ToPoint, span: span)
            : RoadNetworkGenerator.RunOf(span.FromPoint, span.ToPoint, plan, span.Kit, atLocation: false, span: span);
        var own = new[] { targets };
        if (StairStructures.LocationRefusal(run, own, out _, cuts: plan.Cuts) is string walk) return "its walk or cuts: " + walk;
        List<StructurePiece> laid = StairStructures.Dressing(run, world, StructureGround.Vertices(world, rules), new StairSupport.Shortfall(), false);
        return laid.Count > 0 && StairStructures.LocationRefusal(run, own, out _, laid) is string dressing ? "its kit's dressing: " + dressing : null;
    }

    /// <summary>The lines <see cref="SayKeptGround"/> has said this generation: each once.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> s_keptGroundSaid = new(StringComparer.Ordinal);

    /// <summary>Log only, with DevBuild.RoadsLog: a staircase the lay refused as <see cref="ExcludedZone"/>, with the
    /// stretch, when (<paramref name="when"/>) and what refused it (<paramref name="refused"/>, <see cref="KeptGroundRefusal"/>);
    /// at Debug, each line once a generation (a road's lay is tried again and again over the same stretch).</summary>
    private static void SayKeptGround(RoadStairSpan span, string refused, string when)
    {
        if (!DevBuild.RoadsLog) return;
        string line = FormattableString.Invariant(
            $"[STAIRS] staircase ({span.FromPoint.x:F1}, {span.FromPoint.y:F1}) -> ({span.ToPoint.x:F1}, {span.ToPoint.y:F1}) over path [{span.FromIndex}..{span.ToIndex}] refused {when}, {ExcludedZone}: {refused}");
        if (s_keptGroundSaid.TryAdd(line, 0)) DevBuild.Say(line);
    }

    /// <summary>How far from a walked piece's centre its kit's dressing may stand, ground read under it included (a parapet's
    /// half course a metre past its edge, a cornice stepped out into a bank, the vertices under them), with room to spare:
    /// further from every location than this, a staircase's dressing enters none (<see cref="OnKeptGround(RoadStairSpan, List{Vector2}, WorldGenerator, RoadRules, RoadLocationProtection.Targets)"/>).</summary>
    internal const float DressedReach = 8f;

    /// <summary>Ends of a run closer than this to an existing run's ends are that run.</summary>
    public const float SameRunReach = 2f;

    /// <summary>
    /// Whether a stretch's end <paramref name="p"/> is an earlier run's end <paramref name="end"/>: within
    /// <see cref="SameRunReach"/> of it, or of that end as the network snap moves a waypoint there
    /// (<see cref="RoadNetworkGenerator.Snapped"/>, with the road's own rules): a road searched along the earlier road over its
    /// staircase is snapped onto that road (<see cref="RoadNetworkGenerator.PlanSearchedPath"/>), which meets a 4 m staircase's
    /// end off the run's own end (a top turned and carried on to its landing row). The snap moves a point by at most
    /// <see cref="RoadRules.RoadSnap"/>, so ends further off are never snapped to compare.
    /// </summary>
    internal static bool IsRunEnd(Vector2 end, Vector2 p, RoadRules rules)
    {
        float d = Vector2.Distance(end, p);
        if (d <= SameRunReach) return true;
        return d <= SameRunReach + rules.RoadSnap && Vector2.Distance(RoadNetworkGenerator.Snapped(end, rules), p) <= SameRunReach;
    }

    /// <summary>The run an earlier road laid between a stretch's ends (either way round, each matched by <see cref="IsRunEnd"/>),
    /// walked as it stands; null where none was.</summary>
    internal static StairRun? WalkedRun(Vector2 a, Vector2 b, RoadRules rules) => StairStructures.Between(a, b, (end, p) => IsRunEnd(end, p, rules));

    /// <summary>
    /// Every staircase of <paramref name="path"/> laid out (<see cref="LayOnce"/>), or null when one cannot be. The foot's
    /// ledge price (StairLayout's price for a foot stair standing out past a ledge's edge) only chooses among a staircase's
    /// starts: where every layout of a stretch priced so is unusable, the stretch is laid once more without it before the
    /// road gives it up and closes it to stairs (the price is a tie-break; uncapped, it cost one layout
    /// four Mistlands staircases outright).
    /// A stretch is laid in the kit its road's line guesses; where the staircase laid stands in the other kit's biome
    /// (<see cref="StairKit.ForPlan"/>), the road's staircases are laid again with that stretch in that kit. Where that
    /// road then fails, they are laid once more in their guesses, unchecked, as before: no road loses its stairs for a kit.
    /// </summary>
    /// <param name="locations">The locations the road is planned between (its targets, by identity): a road carried onto a
    /// staircase's end inside one of their footprints is planned with them (<see cref="CarryRoadOntoStairs"/>), as the road is.</param>
    /// <param name="stairsAddedAt">Feet, by their foot's path point (StairPlan.FootRaisedAt), laid with their stair added
    /// rather than kept on the shorter flight on a raised landing (StairLayout.StairsDownTo, <see cref="LandingRaised"/>):
    /// those of a road its raised landing could not be planned or built with (RoadNetworkGenerator.WithStairsAdded); every
    /// other foot as it would be.</param>
    public static List<RoadStairSpan>? Lay(List<Vector2> path, IReadOnlyList<(Vector2 from, Vector2 to)> steps,
        IReadOnlyList<RoadCrossing> crossings, WorldGenerator world, RoadRules rules, RoadLocationProtection.Targets locations = default, IReadOnlyCollection<Vector2>? stairsAddedAt = null) =>
        Lay(path, steps, crossings, world, rules, out _, locations, stairsAddedAt);

    /// <summary><see cref="Lay(List{Vector2}, IReadOnlyList{ValueTuple{Vector2, Vector2}}, IReadOnlyList{RoadCrossing}, WorldGenerator, RoadRules, RoadLocationProtection.Targets, IReadOnlyCollection{Vector2})"/>,
    /// with <paramref name="refused"/> what the lay ended on (<see cref="LayRefusal"/>: the layout the refusal ended on where none
    /// could be laid, LayOnce's, its last lay's, null for a lay that passed or a refusal for no layout of its own; why its last
    /// layout was refused; the stretch it could not lay): a result, read by whoever holds it (the road's next search,
    /// RoadNetworkGenerator.RoadPlan.StairsRefused; a manual road's refusal, RoadNetworkGenerator.RoadPlan.StairsOutOfBudget).</summary>
    internal static List<RoadStairSpan>? Lay(List<Vector2> path, IReadOnlyList<(Vector2 from, Vector2 to)> steps,
        IReadOnlyList<RoadCrossing> crossings, WorldGenerator world, RoadRules rules, out LayRefusal refused, RoadLocationProtection.Targets locations = default,
        IReadOnlyCollection<Vector2>? stairsAddedAt = null)
    {
        var said = new LayRefusal();
        refused = said;
        bool unpricedAnyway = StairLayout.UnpricedLedge;
        // Stretches started lower (StartLower) on this lay, and those laid again from where the search put them: a staircase
        // started lower that cannot be laid is laid as before, its road held to its foot.
        var lowered = new HashSet<int>();
        var kept = new HashSet<int>();
        // Each stretch's kit once decided: the kit its first staircase stood in, or failing that its guess.
        var kits = new Dictionary<int, StairKit>();
        var guesses = new Dictionary<int, StairKit>();
        bool check = true;
        // Ridge pairs (their first stretch) crossed by road over a top wider than a rest (RoadOverRidgeTops): met top to top on
        // a lay over such a top, or could not be laid so; laid again so. A pair met top to top on a lay that passed is asked to
        // cross by road one at a time (trying), from that lay's state (Passed); where its road over the top then cannot be laid,
        // that pair is kept met (metKept, never asked again) and the lay that passed is the road's as it was laid, never laid
        // again from the state the failed tries left.
        var overTheTop = new HashSet<int>();
        var metOverAWideTop = new HashSet<int>();
        var metKept = new HashSet<int>();
        var keptPads = new Dictionary<int, StairLayout.KeptPadArea>();
        t_keptPads = keptPads;
        var plainAfterPad = new HashSet<int>();
        t_plainAfterPad = plainAfterPad;
        t_padRelay = false;
        Passed? passed = null;
        int trying = -1;
        // Its own crossings, which its staircases keep their walk out of by their decks (StairKeepOut.OwnDeck).
        IReadOnlyList<RoadCrossing>? roadCrossings = StairKeepOut.RoadCrossings;
        StairKeepOut.RoadCrossings = crossings;
        // The locations its road goes to, which its layouts' pieces may enter as it chooses them (Usable, ChosenOnKeptGround).
        RoadLocationProtection.Targets targetsWas = t_layTargets;
        t_layTargets = locations;
        // Search counters (log only): the lay its searches belong to, W0 the first, each whole-road re-lay by its reason.
        string? tierWas = StairLayout.SearchTier, causeWas = StairLayout.SearchCause;
        DevBuild.Note(ref StairLayout.SearchTier, "W0");
        try
        {
            while (true)
            {
                lowered.Clear();
                metOverAWideTop.Clear();
                var tally = new LayTally();
                List<RoadStairSpan>? spans = LayOnce(path, steps, crossings, world, locations, unpricedAnyway, kept, lowered, kits, check, tally, stairsAddedAt, out var relay,
                    overTheTop, metOverAWideTop, rules, said);
                t_shaped = false;
                StairLayout.KeptPad = null;
                // A top pad dug away by its own cuts: laid again with it kept (LayOnce).
                if (t_padRelay) { t_padRelay = false; DevBuild.Note(ref StairLayout.SearchTier, "W6pad"); continue; }
                if (spans != null)
                {
                    int next = NextMetPair(metOverAWideTop, metKept, overTheTop);
                    if (next >= 0)
                    {
                        passed = new Passed(spans, tally, lowered.Count, metOverAWideTop, kits, guesses, check, kept, overTheTop, plainAfterPad);
                        trying = next;
                        overTheTop.Add(next);
                        DevBuild.Count(ref RidgeTopsRoaded); DevBuild.Note(ref StairLayout.SearchTier, "W1");
                        continue;
                    }
                }
                if (relay is (int stretch, StairKit guess, StairKit laid))
                {
                    guesses[stretch] = guess;
                    kits[stretch] = laid;
                    DevBuild.Count(ref KitsRelaid);
                    DevBuild.Note(ref StairLayout.SearchTier, "W2");
                    continue;
                }
                // A ridge pair whose shaped layouts arrived at the crest off-axis so neither BuildDown,
                // JoinCrest nor Merge could join them (CrestStubs): lay the first stretch plain first (so it meets the crest
                // cleanly while the second keeps shaping), then the second plain too if it still stubs, before W3kept drops
                // a lowered foot that the plain layout needs.
                if (spans == null && said.CrestStub && said.RidgePair >= 0
                    && (plainAfterPad.Add(said.RidgePair) || plainAfterPad.Add(said.RidgePair + 1)))
                {
                    DevBuild.Count(ref PlainAfterPad);
                    DevBuild.Note(ref StairLayout.SearchTier, "W7plain");
                    continue;
                }
                if (spans == null && lowered.Contains(said.StretchIndex) && kept.Add(said.StretchIndex)) { DevBuild.Note(ref StairLayout.SearchTier, "W3kept"); continue; }
                if (spans == null && guesses.Count > 0 && check)
                {
                    foreach (var g in guesses) kits[g.Key] = g.Value;
                    check = false;
                    DevBuild.Note(ref StairLayout.SearchTier, "W3unchecked");
                    continue;
                }
                // A ridge pair met top to top that could not be laid so, over a top wider than a rest: laid again with the road over it.
                if (spans == null && said.RidgePair >= 0 && said.RidgePairWide && !metKept.Contains(said.RidgePair) && overTheTop.Add(said.RidgePair))
                {
                    DevBuild.Count(ref RidgeTopsRoaded); DevBuild.Note(ref StairLayout.SearchTier, "W1");
                    continue;
                }
                // A lay that passed leaving a short flight on its own in mid-road (LoneShortFlight) is refused: its stretch is closed
                // to stairs and the road searched again. Where a road over a ridge's top left it so, that pair is kept met top to top
                // as the lay that passed had it (below), as where that road could not be laid.
                RoadStairSpan? lone = spans == null ? null : LoneShortFlight(spans, path.Count, rules);
                if (spans != null && lone == null)
                {
                    return Counted(spans, tally, lowered.Count);
                }
                if (lone != null && passed == null) return LoneRefused(lone, path, said);
                // A lay that failed with a pad-kept shaped layout in it (that stretch's or one after it)
                // is laid again with those stretches plain (the pad still kept), once; where the shaped layout already kept its pad,
                // no plain fallback is run.
                if (lone == null && keptPads.Count > 0 && keptPads.Keys.Any(k => !plainAfterPad.Contains(k)))
                {
                    foreach (int k in keptPads.Keys) plainAfterPad.Add(k);
                    DevBuild.Count(ref PlainAfterPad);
                    DevBuild.Note(ref StairLayout.SearchTier, "W7plain");
                    continue;
                }
                // The road over a top could not be laid, every way of laying it tried, where its pair was met top to top on a lay
                // that passed: the pair is kept met (the boardwalk kept only where no road can do its work), the state put back as
                // that lay had it, and the next pair met on it asked; with none, that lay is the road's, as it was laid.
                if (passed is Passed p)
                {
                    metKept.Add(trying);
                    if (DevBuild.RoadsLog)
                        DevBuild.Say(FormattableString.Invariant(
                            $"[STAIRS] ridge pair {trying} of the road from ({path[0].x:F1}, {path[0].y:F1}): road over its top not laid, its staircases met top to top as before"));
                    p.Restore(kits, guesses, ref check, kept, overTheTop, plainAfterPad);
                    trying = NextMetPair(p.MetOverAWideTop, metKept, overTheTop);
                    if (trying >= 0)
                    {
                        overTheTop.Add(trying);
                        DevBuild.Count(ref RidgeTopsRoaded); DevBuild.Note(ref StairLayout.SearchTier, "W1");
                        continue;
                    }
                    said.Plan = null;
                    if (LoneShortFlight(p.Spans, path.Count, rules) is RoadStairSpan alone) return LoneRefused(alone, path, said);
                    return Counted(p.Spans, p.Tally, p.Lowered);
                }
                return null;
            }
        }
        finally
        {
            LayoutsAhead.Drop(); StairLayout.UnpricedLedge = unpricedAnyway; t_shaped = false; t_keptPads = null; t_plainAfterPad = null; t_padRelay = false; StairLayout.KeptPad = null; StairKeepOut.RoadCrossings = roadCrossings; t_layTargets = targetsWas;
            DevBuild.Note(ref StairLayout.SearchTier, tierWas); DevBuild.Note(ref StairLayout.SearchCause, causeWas);
        }
    }

    /// <summary>The lowest ridge pair met top to top over a top wider than a rest on a lay (<paramref name="met"/>) not yet kept met
    /// nor crossed by road: the next asked to cross by road (<see cref="Lay"/>), -1 for none.</summary>
    private static int NextMetPair(IEnumerable<int> met, HashSet<int> metKept, HashSet<int> overTheTop)
    {
        int next = -1;
        foreach (int pair in met)
            if (!metKept.Contains(pair) && !overTheTop.Contains(pair) && (next < 0 || pair < next)) next = pair;
        return next;
    }

    /// <summary>Why a road's staircase is refused as a short flight on its own in mid-road (<see cref="LoneShortFlight"/>).</summary>
    internal const string LoneShortFlightSaid = "a short flight on its own in mid-road";

    /// <summary>Road staircases refused this generation as short flights on their own in mid-road (<see cref="LoneShortFlight"/>),
    /// each refusal of a lay once.</summary>
    public static int LoneShortFlightsRefused;

    /// <summary>
    /// The first of a road's staircases as laid (<paramref name="spans"/>, <see cref="Lay"/>) that is a short flight on its own in
    /// mid-road, or null: the one owner of that rule: a short
    /// flight off a bridge or joined to another flight of stairs is laid, one on its own is not. Short: climbing less than
    /// RoadRules.LoneFlightClimb (<see cref="Climb"/>, the climb a staircase onto a Location is judged by too). On its own: connected
    /// to no other flight of its road (<see cref="RoadStairSpan.Chained"/>, LayOnce's meet: over a crest, on a valley's shared floor,
    /// straight on, merged), and off no bridge (<see cref="RoadStairSpan.DeckTop"/>, a viaduct's deck row; <see
    /// cref="RoadStairSpan.OffACrossingsEnd"/>, its foot carried to a crossing's end). In mid-road: its road carries on past both its
    /// ends (a staircase onto a Location at its road's end is the Location's way in, judged by <see cref="ClimbsUnderAPlayer(StairPlan)"/>).
    /// A staircase an earlier road laid (<see cref="RoadStairSpan.Existing"/>) is walked as it stands. Refused (the lay's refusal
    /// names its stretch): the road is planned with that stretch as road on earthwork on the same line, the grade spread
    /// (RoadNetworkGenerator.PlanFromPath's AcrossLoneShortFlights, judged as a hump's road is); where that does not plan within the
    /// caps, searched again with the stretch closed to stairs (RoadNetworkGenerator's stair retries: round the side hill, another
    /// way, or the road refused); never protected.
    /// </summary>
    internal static RoadStairSpan? LoneShortFlight(IReadOnlyList<RoadStairSpan> spans, int pathCount, RoadRules rules)
    {
        if (!(rules.LoneFlightClimb > 0f)) return null;
        foreach (RoadStairSpan s in spans)
        {
            if (s.Existing || s.Chained || s.DeckTop != null || s.OffACrossingsEnd) continue;
            if (s.FromIndex <= 0 || s.ToIndex >= pathCount - 1 || s.NoRoadAtFoot) continue;
            if (Climb(s.Plan) < rules.LoneFlightClimb) return s;
        }
        return null;
    }

    /// <summary>A lay refused for <paramref name="lone"/> (<see cref="LoneShortFlight"/>): its stretch the one the road's next search
    /// closes to stairs (<see cref="LayRefusal.Stretch"/>), counted and logged.</summary>
    private static List<RoadStairSpan>? LoneRefused(RoadStairSpan lone, List<Vector2> path, LayRefusal said)
    {
        said.Plan = null;
        said.Why = Refusal.LoneShortFlight;
        said.Stretch = (lone.FromIndex, lone.ToIndex);
        said.StretchIndex = lone.Stretch;
        DevBuild.Count(ref LoneShortFlightsRefused);
        if (DevBuild.RoadsLog)
            DevBuild.Say(FormattableString.Invariant(
                $"[STAIRS] lone short flight ({lone.FromPoint.x:F1}, {lone.FromPoint.y:F1}) -> ({lone.ToPoint.x:F1}, {lone.ToPoint.y:F1}), path {lone.FromIndex}..{lone.ToIndex} of {path.Count}, climbing {Climb(lone.Plan):F1} m: refused, its stretch closed to stairs"));
        return Fail("", Refusal.LoneShortFlight);
    }

    /// <summary>A lay's spans, its feet's counts added to the generation's (<see cref="Lay"/>: the lay kept only; one laid again,
    /// a kit's relay, a foot laid as before, a pair crossed by road, is not counted).</summary>
    private static List<RoadStairSpan> Counted(List<RoadStairSpan> spans, LayTally tally, int startedLower)
    {
        DevBuild.Count(ref FeetStartedLower, startedLower);
        DevBuild.Count(ref FeetLowered, tally.FeetLowered);
        DevBuild.Count(ref FeetLoweredToEnds, tally.FeetLoweredToEnds);
        DevBuild.Count(ref FeetSunkAtEnds, tally.FeetSunkAtEnds);
        DevBuild.Count(ref SunkStairsLaid, tally.SunkStairsLaid);
        DevBuild.Count(ref FootAprons, tally.FootAprons);
        DevBuild.Count(ref FeetFinished, tally.FeetFinished);
        // Its own staircases' ends met by an outer lane (RoadEndRing.LaneAside: the row's middle off the circle), and its
        // small-piece joins (a floor of a piece smaller than a floor, StairKit.FlatOf).
        foreach (RoadStairSpan span in spans)
        {
            if (span.Existing) continue;
            StairPlan plan = span.Plan;
            if (plan.Ring is RoadEndRing ring)
            {
                Vector2? middle = plan.RingStart ?? (RoadEndRing.MetAtTop(plan) ? new Vector2(plan.End.x, plan.End.z) : null);
                if (middle is Vector2 m && FloatBits.Abs(Vector2.Distance(m, ring.Centre) - ring.Radius) > 0.05f)
                    DevBuild.Count(ref plan.RingStart.HasValue ? ref LaneStarts : ref LaneArrivals);
            }
            int small = plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing && !StairLayout.WholeFloor(p));
            if (small > 0) { DevBuild.Count(ref SmallPieceJoins); DevBuild.Count(ref SmallPieces, small); }
        }
        return spans;
    }

    /// <summary>A lay that passed with ridge pairs met top to top over tops wider than a rest (<see cref="Lay"/>): its spans and
    /// tally, the pairs met on it, and the state it was laid from, put back where the road over a pair's top cannot be laid.</summary>
    private sealed class Passed
    {
        public readonly List<RoadStairSpan> Spans;
        public readonly LayTally Tally;
        public readonly int Lowered;
        public readonly List<int> MetOverAWideTop;
        private readonly Dictionary<int, StairKit> _kits, _guesses;
        private readonly bool _check;
        private readonly HashSet<int> _kept, _overTheTop, _plain;

        public Passed(List<RoadStairSpan> spans, LayTally tally, int lowered, HashSet<int> metOverAWideTop, Dictionary<int, StairKit> kits,
            Dictionary<int, StairKit> guesses, bool check, HashSet<int> kept, HashSet<int> overTheTop, HashSet<int> plain)
        {
            (Spans, Tally, Lowered, MetOverAWideTop) = (spans, tally, lowered, new List<int>(metOverAWideTop));
            (_kits, _guesses, _check) = (new Dictionary<int, StairKit>(kits), new Dictionary<int, StairKit>(guesses), check);
            (_kept, _overTheTop, _plain) = (new HashSet<int>(kept), new HashSet<int>(overTheTop), new HashSet<int>(plain));
        }

        public void Restore(Dictionary<int, StairKit> kits, Dictionary<int, StairKit> guesses, ref bool check,
            HashSet<int> kept, HashSet<int> overTheTop, HashSet<int> plain)
        {
            kits.Clear(); foreach (var k in _kits) kits[k.Key] = k.Value;
            guesses.Clear(); foreach (var g in _guesses) guesses[g.Key] = g.Value;
            check = _check;
            kept.Clear(); kept.UnionWith(_kept);
            overTheTop.Clear(); overTheTop.UnionWith(_overTheTop);
            plain.Clear(); plain.UnionWith(_plain);
        }
    }

    /// <summary>
    /// Whether a stretch's staircase (path[<paramref name="from"/>..<paramref name="to"/>]) sets off from the end of the
    /// staircase before it, at <paramref name="end"/> (<paramref name="endHeight"/>, its path index <paramref name="endIndex"/>,
    /// <paramref name="reversed"/> where that one was laid down from its top), rather than from a road between them: straight
    /// on from that end (<see cref="MeetsEnd"/>), or one staircase over both across a steep gap
    /// (<see cref="MergesOverSteepGap"/>). The one test LayOnce decides it by, asked again by the carry onto that end
    /// (CarryRoadOntoStairs). Read before the stretch's own staircase is looked up: where it walks one an earlier road laid it
    /// sets off from neither, and the carry, asking first, keeps that end's floors.
    /// </summary>
    internal static bool SetsOffFrom(List<Vector2> path, bool reversed, int endIndex, Vector2 end, float endHeight, int from, int to,
        Func<float, float, float> ground) =>
        MeetsEnd(end, path[from]) || MergesOverSteepGap(path, reversed, endIndex, end, endHeight, from, to, ground);

    /// <summary>A staircase from <paramref name="a"/> sets off from the end of the one before at <paramref name="end"/>: within
    /// <see cref="StoneGap"/> of it, straight (on a winding road the two can stand that close however far the road between).</summary>
    internal static bool MeetsEnd(Vector2 end, Vector2 a) => Vector2.Distance(end, a) < StoneGap;

    /// <summary>One kit across two staircases joined end to end (over a crest, at a valley floor, or one straight on from the other,
    /// merged or not): the kit of an existing staircase, else the biome share rule (<see cref="StairKit.ForLine"/>) over their combined
    /// corridor (<paramref name="before"/>'s first path point to <paramref name="to"/>), the same whichever way the road travels.
    /// Returns the relay that lays one of them again in it: the staircase before (the stretch ending where it ends) where it stands in
    /// the other kit, else this one (<paramref name="k"/>, laid in <paramref name="kit"/>) where it differs from the one before; null
    /// where they already share one or a relay was asked of that stretch before.</summary>
    internal static (int stretch, StairKit guess, StairKit laid)? JoinedKitRelay(RoadStairSpan before, int k, StairKit kit, List<Vector2> path, int to,
        List<(int from, int to)> stretches, IReadOnlyDictionary<int, StairKit> kits, Func<float, float, Heightmap.Biome> biomeAt)
    {
        int beforeK = stretches.FindIndex(s => s.to == before.ToIndex);
        if (!before.Existing && beforeK >= 0 && !kits.ContainsKey(beforeK))
        {
            StairKit joined = StairKit.ForLine(path.GetRange(before.FromIndex, to - before.FromIndex + 1), biomeAt);
            if (before.Kit != joined) return (beforeK, before.Kit, joined);
        }
        return kit != before.Kit && !kits.ContainsKey(k) ? (k, kit, before.Kit) : null;
    }

    /// <summary>
    /// The road between the staircase before (its end at <paramref name="end"/>, <paramref name="endHeight"/>, path index
    /// <paramref name="endIndex"/>, <paramref name="reversed"/> where laid down from its top) and this stretch's
    /// path[<paramref name="from"/>..<paramref name="to"/>] too steep to build, judged from where the earlier one really ended
    /// (up to 3.5 m and half a metre off its path point), along the road: one staircase over both. Only two going the same way
    /// (one staircase cannot cross a crest or a pit), within <see cref="SteepGapReach"/>, steeper than
    /// <see cref="SteepGapShare"/> of the road's grade cap.
    /// </summary>
    internal static bool MergesOverSteepGap(List<Vector2> path, bool reversed, int endIndex, Vector2 end, float endHeight, int from, int to,
        Func<float, float, float> ground)
    {
        Vector2 a = path[from], b = path[to];
        if (reversed == (ground(b.x, b.y) > ground(a.x, a.y))) return false;
        float gap = Vector2.Distance(end, path[Mathf.Min(endIndex, from)]);
        for (int i = endIndex + 1; i <= from; i++) gap += Vector2.Distance(path[i - 1], path[i]);
        return gap < SteepGapReach && (FloatBits.Abs(ground(a.x, a.y) - endHeight) > RoadGrade.Configured * SteepGapShare * Mathf.Max(gap, 1f));
    }


    /// <summary>The stretches of the road being laid whose top pad is kept off their own cuts (<see cref="Lay"/>),
    /// and whether the last LayOnce found a new one (laid again).</summary>
    [ThreadStatic] private static Dictionary<int, StairLayout.KeptPadArea>? t_keptPads;
    [ThreadStatic] private static bool t_padRelay;
    /// <summary>Stretches past their pad-kept plain try, laid shaped (pad kept) (<see cref="Lay"/>).</summary>
    [ThreadStatic] private static HashSet<int>? t_plainAfterPad;
    /// <summary>Lays laid again shaped after a pad-kept plain layout failed.</summary>
    public static int PlainAfterPad;
    /// <summary>Stretches laid again with their top pad kept off their own cuts.</summary>
    public static int PadsKeptRelaid;
    /// <summary>Shaped rows refused as a trench (StairLayout.Trench).</summary>
    public static int TrenchRefused;
    [ThreadStatic] private static bool t_shaped;
    /// <summary>Whether a road's staircase asked for now has its buried rows shaped in:
    /// only on a stretch laid again shaped because its plain layouts failed (<see cref="Lay"/>).</summary>
    internal static bool Shapes => t_shaped;
    /// <summary>Search counters (log only): shaped layouts refused after their search for a cut past the terrain's cap (<see cref="LayOut"/>).</summary>
    public static int ShapedOverCap;

    /// <summary>Stretches laid again this generation in the kit their first staircase stood in (<see cref="Lay"/>).</summary>
    public static int KitsRelaid;

    /// <summary>Lays again this generation with a ridge crossed by road over a top wider than a rest: its staircases met top to
    /// top over it, or could not be laid so (<see cref="RoadOverRidgeTops"/>).</summary>
    public static int RidgeTopsRoaded;

    /// <summary>What one <see cref="LayOnce"/> did to its staircases' feet, added to the generation's counts
    /// (<see cref="FeetLowered"/>, <see cref="FeetLoweredToEnds"/>, <see cref="FootAprons"/>) only for the lay kept.</summary>
    private sealed class LayTally
    {
        public int FeetLowered, FeetLoweredToEnds, FeetSunkAtEnds, SunkStairsLaid, FootAprons, FeetFinished;
    }

    /// <summary>
    /// Every staircase of <paramref name="path"/> laid out, or null when one
    /// cannot be: the caller then builds the road without stairs, as before.
    /// Not laid either: a run that overlaps a river crossing, or whose layout
    /// (which finds its own way between the run's ends) passes through a
    /// location's footprint or water. A run an earlier road already laid between
    /// the same ends is walked, not laid again. The ground is the height the
    /// road itself is built to (the game's blended terrain), so the two meet.
    /// A stretch in <paramref name="kits"/> is laid in that kit; any other in the kit its road's line guesses, and, with
    /// <paramref name="check"/>, where its staircase stands in the other kit's biome none is laid: <paramref name="relay"/>
    /// names the stretch, its guess and the kit it stood in, for <see cref="Lay"/> to lay the road's staircases again.
    /// <paramref name="said"/>: the lay's own result (<see cref="LayRefusal"/>), filled as it goes: where none could be laid because a
    /// stretch's last layout (its own, or the one merged over two) was not usable, that layout (null for every other refusal),
    /// the last refusal its layouts were judged, and the stretch it was laying.
    /// </summary>
    private static List<RoadStairSpan>? LayOnce(List<Vector2> path, IReadOnlyList<(Vector2 from, Vector2 to)> steps,
        IReadOnlyList<RoadCrossing> crossings, WorldGenerator world, RoadLocationProtection.Targets locations, bool unpricedAnyway,
        HashSet<int> kept, HashSet<int> startedLower,
        IReadOnlyDictionary<int, StairKit> kits, bool check, LayTally tally, IReadOnlyCollection<Vector2>? stairsAddedAt, out (int stretch, StairKit guess, StairKit laid)? relay,
        IReadOnlyCollection<int> overTheTop, HashSet<int> metOverAWideTop, RoadRules rules, LayRefusal said)
    {
        relay = null;
        said.Plan = null;
        var spans = new List<RoadStairSpan>();
        float Ground(float x, float z) => GroundAt(x, z, world);
        // The same ground, named for the layouts laid on it (LayoutGround).
        LayoutGround lattice = LayoutGround.Lattice(world);
        Heightmap.Biome Biome(float x, float z) => RoadBiome.At(world, x, z);
        List<(int from, int to)> stretches = Find(path, steps, p => Ground(p.x, p.y), crossings);
        // The one owner of where each stretch is laid from and to (AsLaid asks it before a lay): off a deck's row, started lower, ended higher.
        var deckRows = new Dictionary<int, (RoadCrossing crossing, bool far)>();
        if (OffDecks(stretches, crossings, deckRows) is int bank)
        {
            said.Stretch = (Mathf.Max(0, bank - 1), Mathf.Min(path.Count - 1, bank + 1));
            said.Why = Refusal.NotReached;
            return Fail("a deck's end met for its row's staircase with no stretch off it");
        }
        MoveEnds(path, stretches, crossings, p => Ground(p.x, p.y), rules, kept.Contains, deckRows, (k, was, now, foot) =>
        {
            if (foot) startedLower.Add(k);
            if (!DevBuild.RoadsLog) return;
            Vector2 from = path[now.from != was.from ? was.from : was.to], to = path[now.from != was.from ? now.from : now.to];
            DevBuild.Say(foot
                ? FormattableString.Invariant($"[STAIRS] foot at ({from.x:F1}, {from.y:F1}) over a road that cannot climb to it on its ground: started lower, at ({to.x:F1}, {to.y:F1})")
                : FormattableString.Invariant($"[STAIRS] top at ({from.x:F1}, {from.y:F1}) under ground its road cannot climb on: ended higher, at ({to.x:F1}, {to.y:F1})"));
        });
        // The ridge pairs over a top wider than a rest Lay found met top to top or unable to be: each staircase laid to its own
        // rim and the road over the top between them (RoadOverRidgeTops).
        var rimTops = RoadOverRidgeTops(path, stretches, p => Ground(p.x, p.y), overTheTop);
        // The last stretch laid to meet the next top to top over a ridge (ridgeFirst), -1 for none.
        int ridgeFirstAt = -1;
        said.RidgePair = -1;
        said.RidgePairWide = false;
        said.CrestStub = false;
        for (int k = 0; k < stretches.Count; k++)
        {
            var (from, to) = stretches[k];
            said.StretchIndex = k;
            // Every stretch is shaped from its first search
            // (the one owner: the shaped face, StairLayout.CutFlight via the key's Shaped). A stretch whose top pad
            // its own cuts dug is laid again shaped first with its pad kept; plain (pad kept) only where that lay fails
            // (t_plainAfterPad: the stretches past their pad-kept shaped try).
            StairLayout.KeptPadArea kp = default;
            bool padKept = t_keptPads != null && t_keptPads.TryGetValue(k, out kp);
            bool plain = t_plainAfterPad != null && t_plainAfterPad.Contains(k);
            t_shaped = !plain;
            StairLayout.KeptPad = padKept ? kp : null;
            DevBuild.Note(ref StairLayout.SearchCause, "R7-primary");
            // What holds up each piece its layouts try, chosen once for the stretch (StretchAnswers).
            StretchAnswers? answers = StretchAnswers.ForAStretch();
            using StretchAnswers.Done answersDone = StretchAnswers.WhenDone(answers);
            StairLayout.UnpricedLedge = unpricedAnyway;
            // Up to a crest the next stretch's staircase comes down from: the two meet top to top over the ridge, the
            // first with no floor, crest or road on past its top (the two should snap together, with no road spur at the top).
            // A stretch off a deck's row pairs with none: the crossing stands between it and any stretch beyond.
            bool besideADeck = deckRows.ContainsKey(k) || deckRows.ContainsKey(k + 1);
            bool ridgeFirst = k + 1 < stretches.Count && !besideADeck && RidgePair(path, stretches[k], stretches[k + 1], p => Ground(p.x, p.y))
                && !rimTops.ContainsKey(k);
            // The ridge pair this stretch is laid in top to top, if any (its first stretch), and whether its top is wider than a
            // rest: where its staircases cannot be laid so, Lay lays them again with the road over the top (RoadOverRidgeTops).
            said.RidgePair = ridgeFirst ? k : ridgeFirstAt == k - 1 ? k - 1 : -1;
            said.RidgePairWide = said.RidgePair >= 0 && TopWiderThanARest(path, stretches[said.RidgePair], stretches[said.RidgePair + 1], p => Ground(p.x, p.y), rules);
            // Down to a valley's bottom the next stretch's staircase climbs out of: the two meet at their feet on a shared
            // floor, so the first's foot neither faces, lowers to nor stands beside a road (the same rule applies to valleys).
            bool valleyFirst = k + 1 < stretches.Count && !besideADeck && RidgePair(path, stretches[k], stretches[k + 1], p => -Ground(p.x, p.y));
            bool valleyMeet = false;
            // Whether this staircase is laid in the kit of the one it joins directly (one kit across the join, JoinedKit).
            bool joinedKit = false;
            // Its end on a deck's row (deckRows): top on deck (descending) or foot on deck (climbing); no road is built there.
            bool deckTop = false, deckFoot = false;
            (Vector2 Edge, Vector2 Up, float Height)? deckEndCoord = null;
            said.Stretch = (from, to);
            foreach (RoadCrossing c in crossings)
                if (c.FromIndex < to && c.ToIndex > from) return Fail("over a river crossing");
            Vector2 a = path[from], b = path[to];
            // Its top at its rim, the road across the ridge from there (RoadOverRidgeTops).
            bool upToRim = false, downFromRim = false;
            int roadTo = to;
            if (rimTops.TryGetValue(k, out var rimTop) && !deckRows.ContainsKey(k))
            {
                if (Ground(b.x, b.y) > Ground(a.x, a.y)) { b = rimTop.at; upToRim = true; }
                else { a = rimTop.at; downFromRim = true; }
            }
            // Saddle: met top to top at its crest, where that is not the shared path point; the second comes down from
            // the first's top there (straight on from the staircase before, below). Since this climb takes over the crest
            // segment up to the next stretch's start, RoadAround / OverRoad / BesideARoad skip it (no road is built there).
            else if (ridgeFirst && RidgeCrest(path, stretches[k], stretches[k + 1], p => Ground(p.x, p.y)) is var (crestAt, crestSide))
            {
                b = crestAt;
                upToRim = true;
                rimTop = (crestAt, crestSide);
                roadTo = stretches[k + 1].from;
            }
            // On a ridge pair's first climb, stretches[k + 1] descends off the crest (no ground road there), so RoadAround skips it;
            // valley pairs keep the far face in RoadAround so the first flight does not climb the opposite slope.
            t_roadAround = RoadAround(path, from, to, crossings, ridgeFirst ? stretches[k + 1].to : roadTo);
            bool IsUsable(StairPlan p, int uFrom, int uTo, Vector2? uMeet, StairKeepOut? keepOut = null, IReadOnlyList<RoadCrossing>? uCrossings = null) =>
                Usable(p, path, uFrom, uTo, world, spans, uMeet, rules, said, keepOut: keepOut, crossings: uCrossings);
            StairPlan plan = null!;
            int start = from;
            Vector2? meet = null;
            // Laid over both stretches from a ridge's crest and joined to the first's top there (Merge, JoinCrest).
            bool crestJoined = false;
            StairRun? existing = WalkedRun(a, b, rules);
            StairKit kit;
            // The ring at the road's end its foot sets off from (RoadEndRing, the one owner of where a staircase meets its road's
            // end), where the foot (the lower of x and y) is this stretch's road point: none where it meets another staircase
            // (the one before at its top, or the next on a shared floor in a valley), nor after a staircase it carries on from
            // (laid from a crest or with the one before: its road's end is put a ring's radius behind its foot, RoadEndAt).
            RoadEndRing? Ring(Vector2 x, Vector2 y) => valleyFirst || meet != null ? null : FootRingOf(path, start, to, x, y, Ground);
            var carrying = existing == null ? StairStructures.Carrying(a, b, OnStairReach) : null;
            if (carrying.HasValue && s_laid.TryGetValue(carrying.Value.run, out var carried))
            {
                StructurePiece footPiece = carrying.Value.nearA, topPiece = carrying.Value.nearB;
                // Both ends lie on a staircase an earlier road laid, a few metres from its
                // own ends: the road walks that one. Laid again, the copy ran into it and
                // took the road's stairs with it (433 layouts on RoadSeedA).
                spans.Add(new RoadStairSpan
                {
                    FromIndex = from, ToIndex = to, Existing = true, Kit = carried.kit, Plan = carried.plan,
                    FromPoint = new Vector2(footPiece.Position.x, footPiece.Position.z), FromHeight = Surface(footPiece),
                    ToPoint = new Vector2(topPiece.Position.x, topPiece.Position.z), ToHeight = Surface(topPiece),
                });
                continue;
            }
            if (existing != null)
            {
                // Walked as the earlier road laid it: the same plan, so the same heights to meet.
                if (!s_laid.TryGetValue(existing, out (StairPlan plan, StairKit kit) laid)) return Fail("walks a staircase not laid this generation");
                bool same = IsRunEnd(existing.From, a, rules);
                a = same ? existing.From : existing.To;
                b = same ? existing.To : existing.From;
                (plan, kit) = laid;
            }
            else
            {
                kit = kits.TryGetValue(k, out StairKit? decided) ? decided : StairKit.ForLine(path.GetRange(from, to - from + 1), Biome);
                // The road's own headings at the two ends: the staircase lines up with them
                // (within reason), and failing that is laid as it falls; either way none of
                // it may lie on the road it joins.
                float arriving = StairLayout.Bearing(from > 0 ? path[from - 1] : a, from > 0 ? a : path[from + 1]);
                float leaving = StairLayout.Bearing(to + 1 < path.Count ? b : path[to - 1], to + 1 < path.Count ? path[to + 1] : b);
                // One staircase over both stretches, in place of the one before and this.
                bool Merge()
                {
                    string? mergeWas = StairLayout.SearchCause;
                    Vector2[]? roadWas = t_roadAround;
                    DevBuild.Note(ref StairLayout.SearchCause, "R4-merge");
                    try { return MergeOnce(); }
                    finally { DevBuild.Note(ref StairLayout.SearchCause, mergeWas); t_roadAround = roadWas; }
                }
                bool MergeOnce()
                {
                    if (spans.Count == 0 || spans[spans.Count - 1].Existing || spans[spans.Count - 1].DeckTop != null) return false;
                    RoadStairSpan merged = spans[spans.Count - 1];
                    spans.RemoveAt(spans.Count - 1);
                    start = merged.FromIndex;
                    said.Stretch = (start, to);
                    t_roadAround = RoadAround(path, start, to, crossings, roadTo);
                    // The second over a ridge, its top the crest the one before climbed to (met there, no road between): the
                    // staircase laid over both stretches still meets that top, as the second it replaces did: searched down
                    // from the first's top edge, or snapped off the crest's floor (SnapOffCrest); else laid up to the crest
                    // and joined to the first's top there (JoinCrest), or not laid. Laid from the road's point at the crest
                    // with no meet, it set off from the ground there, its top floors a rise over the first's crest floor and
                    // nothing joining the two (at -9775.8,-528.5 the first's top was left 0.94 m under the merged one's floor).
                    RoadStairSpan? crestOf = spans.Count > 0 && merged.TopMet && merged.Plan.Reversed
                        && spans[spans.Count - 1] is { Plan.Reversed: false } upTo && upTo.ToIndex == merged.FromIndex ? spans[spans.Count - 1] : null;
                    a = crestOf != null ? crestOf.ToPoint : path[start];
                    meet = crestOf != null ? a : null;
                    var line = new List<Vector2>(path.GetRange(start, to - start + 1)) { b };
                    // Its kit guessed over both stretches: the one before's own was for it alone.
                    kit = kits.TryGetValue(k, out StairKit? mergedKit) ? mergedKit : StairKit.ForLine(line, Biome);
                    joinedKit = crestOf is { DeckTop: null } && !deckRows.ContainsKey(k);
                    if (crestOf != null)
                    {
                        if (DownFromCrest(crestOf, Ground, out bool floored) is StairContinuation crestRow)
                        {
                            if (floored) { a = crestRow.Edge; meet = a; }
                            StairPlan down = FromRow(RowLay.DownFrom(crestRow, b, kit, world, line, rules, FootFacing(path, start, to, Ground)));
                            if (down.Reached && IsUsable(down, start, roadTo, crestRow.Edge))
                            {
                                plan = down;
                                crestOf.ToPoint = a = crestRow.Edge;
                                meet = a;
                                DevBuild.Count(ref RidgesSnapped);
                                return true;
                            }
                            if (floored && SnapOffCrest(crestOf, crestRow, b, kit, line, path, start, to, world, spans, ref a, ref meet, rules, said, roadTo: roadTo) is StairPlan off)
                            {
                                plan = off;
                                DevBuild.Count(ref RidgesSnapped);
                                return true;
                            }
                        }
                    }
                    float mergedArriving = StairLayout.Bearing(start > 0 ? path[start - 1] : a, start > 0 ? a : path[start + 1]);
                    float? mergedFacing = FootFacing(path, start, to, Ground), mergedTop = TopFacing(path, start, to, Ground);
                    RoadEndRing? mergedRing = Ring(a, b);
                    int mergedTops = ridgeFirst || crestOf != null ? 0 : TopLandings;
                    plan = Plan(a, b, kit, lattice, mergedArriving, leaving, line, rules, topLandings: mergedTops, retried: true, facing: mergedFacing, topFacing: mergedTop, ring: mergedRing, answers: answers);
                    StairPlan heldFirst = plan;
                    if (!IsUsable(plan, start, roadTo, meet)) plan = Plan(a, b, kit, lattice, null, null, line, rules, topLandings: mergedTops, retried: mergedFacing.HasValue, facing: mergedFacing, topFacing: mergedTop, ring: mergedRing, answers: answers);
                    if (mergedFacing.HasValue && !IsUsable(plan, start, roadTo, meet))
                    {
                        // Both held layouts ran out of budget on this ground (StairPlan.OutOfBudget): the free one on the whole
                        // allowance is not laid. Measured on two worlds, 6 of 295 such free layouts reached and none was kept in
                        // the network; they were a tenth of all staircase search steps.
                        if (heldFirst.OutOfBudget && plan.OutOfBudget)
                        {
                            DevBuild.Count(ref MergesFreeSkipped);
                            return false;
                        }
                        DevBuild.Count(ref FeetFacedFreely);
                        plan = Plan(a, b, kit, lattice, null, null, line, rules, topLandings: mergedTops, ring: mergedRing, answers: answers);
                    }
                    if (!IsUsable(plan, start, roadTo, meet)) return false;
                    if (crestOf == null) return true;
                    crestJoined = plan.Reversed && !plan.BuiltDown && JoinCrest(meet!.Value);
                    return crestJoined;
                }
                // Down from the crest, the gap from the first one's top row to its own top laid as a flat run: the two meet
                // edge to edge, with no road between them. Returns whether they were joined (the plan's top moved to the crest).
                bool JoinCrest(Vector2 crest)
                {
                    RoadStairSpan over = spans[spans.Count - 1];
                    // Each top row: its far edge, the way it climbs there, what it is.
                    var firstTop = new StairContinuation(crest, over.Plan.EndHeading, over.ToHeight, over.Plan.LastRowKind);
                    var ownTop = new StairContinuation(new Vector2(plan.End.x, plan.End.z), plan.EndHeading, plan.End.y, plan.LastRowKind);
                    // On from the first's top to its own, or the other way where only that fits; up to CrestStubJoinReach, and a
                    // step apart in height at most (at 6678,2440, a stub of road about 2-3 m long on the crest between the two
                    // tops: short sections of road between two stairs are not allowed).
                    // Carried floors only as a short walkway: within the walkway cap over dry ground (StairLayout.JoinTops), else
                    // the gap is left to the road's crossings or another layout.
                    // Where no snapped run fits either way, one snapped to either top with its end floor over the other's (a
                    // refused join lost the pair: 50 of 51 over six worlds, tops off the rise, the other lower, or out of line).
                    // A join whose floors and the two tops' make one level run past a rest is none (JoinedPastARest).
                    TopJoin Either(bool clip)
                    {
                        var before = new StairLayout.PlanSnapshot(plan);
                        TopJoin on = StairLayout.JoinTops(plan, firstTop, ownTop, Ground, Width, kit, CrestStubJoinReach, null, clip);
                        if (on.Laid && (on = Rested(on)).Laid) return on;
                        TopJoin back = StairLayout.JoinTops(plan, ownTop, firstTop, Ground, Width, kit, CrestStubJoinReach, null, clip);
                        if (back.Laid) back = Rested(back);
                        return back.Laid || (float.IsNaN(on.Highest) && on.Why == StairLayout.OtherTopLower) ? back : on;
                        TopJoin Rested(TopJoin laid)
                        {
                            if (!JoinedPastARest(plan, over.Plan, Ground, rules)) return laid;
                            before.Restore(plan);
                            return new TopJoin(false, laid.Length, laid.Highest, LevelRunPastARest);
                        }
                    }
                    TopJoin joined = Either(false);
                    if (joined.Laid) DevBuild.Count(ref TopJoinsSnapped);
                    else
                    {
                        TopJoin clipped = Either(true);
                        joined = clipped.Laid ? clipped : new TopJoin(false, joined.Length, joined.Highest, joined.Why + "; clipped: " + clipped.Why);
                        if (clipped.Laid)
                        {
                            DevBuild.Count(ref TopJoinsClipped);
                            if (clipped.Length == 0f) DevBuild.Count(ref TopJoinsAsTheyStand);
                            if (clipped.Sunk) DevBuild.Count(ref TopJoinsClipSunk);
                        }
                    }
                    StairChain.LogTopJoin(crest, kit, joined);
                    if (!joined.Laid) { DevBuild.Count(ref TopJoinsRefused); return false; }
                    plan.End = new Vector3(crest.x, plan.End.y, crest.y);
                    DevBuild.Count(ref RidgesBridged);
                    return true;
                }
                // The way a staircase merged over two stretches lies: from the first's start to this one's end.
                List<Vector2> MergedCorridor() => new List<Vector2>(path.GetRange(start, to - start + 1)) { b };
                // Off a viaduct's deck where its end was met for it (deckRows): the one flight off a deck (DeckFlight, down or up,
                // searched with the flight's structure keep-out and height-aware road-past-foot headroom keep-out so search == build),
                // judged by StructureEnds.RowStairsRefused and Usable, and laid as this road's staircase with its road end finished
                // by the road staircase's own owners.
                if (deckRows.TryGetValue(k, out var deckOf))
                {
                    if (StructureEnds.RowStairsOf(deckOf.crossing, deckOf.far, world, rules) is not var (row, flightKit, bodies, deckEnd))
                    {
                        said.Why = Refusal.NotReached;
                        return Fail("off a deck's row: its end not met so");
                    }
                    kit = flightKit;
                    int roadIdx = deckOf.far ? to : from, beyondRoad = deckOf.far ? to + 1 : from - 1;
                    Vector2 roadEnd = deckOf.far ? b : a;
                    float roadEndH = Ground(roadEnd.x, roadEnd.y);
                    bool climbs = roadEndH > deckEnd.Height;
                    float? roadFacing = beyondRoad >= 0 && beyondRoad < path.Count ? RoadTravel(path, roadIdx, beyondRoad, into: !climbs) : null;
                    RoadClearance roadClear = RoadClearance.Of(path, from, to, roadEnd, roadEndH, BridgeLayout.EndStairsWidth, kit, crossings, Ground);
                    RowLay deckLay = DeckFlightLay(row, roadEnd, climbs, kit, world, rules, bodies, roadFacing, roadClear);
                    StairPlan off = DeckFlight(deckLay);
                    if (RowStairsRefusedCached(deckLay, deckEnd, off, climbs, kit, world, bodies, rules) is string refused)
                    {
                        DevBuild.Count(ref RowStairsRefusedCount);
                        string reasonKey = refused.Split(':')[0];
                        DevBuild.Tally(RowStairsRefusedBy, reasonKey);
                        if (DevBuild.RoadsLog)
                            DevBuild.Say(FormattableString.Invariant(
                                $"[STAIRGATE] staircase off the deck's row at ({row.Edge.x:F1}, {row.Edge.y:F1}) to ({roadEnd.x:F1}, {roadEnd.y:F1}) ({(climbs ? "up" : "down")}): {refused}"));
                        Refusal whyCode = !off.Reached ? Refusal.NotReached
                            : refused.Contains(StairLayout.OverItsOwnWalkSaid) ? Refusal.OverItsOwnWalk
                            : Refusal.InAStructure;
                        said.Why = whyCode;
                        string whyDetail = Said(whyCode);
                        return Fail(reasonKey == whyDetail ? "off a deck's row: " + reasonKey : "off a deck's row: " + reasonKey + ": " + whyDetail);
                    }
                    // Align plan.Reversed to path direction (from -> to):
                    // down + far: path goes deck -> foot (reversed = true, already true).
                    // down + near: path goes foot -> deck (reversed = false, flip).
                    // up + far: path goes deck -> top (reversed = false, already false).
                    // up + near: path goes top -> deck (reversed = true, flip).
                    if (!deckOf.far) off.Reversed = climbs;
                    if (!IsUsable(off, from, to, deckOf.far ? row.Edge : null, keepOut: bodies, uCrossings: crossings))
                    {
                        DevBuild.Count(ref RowStairsRefusedCount);
                        string whyText = Said(said.Why);
                        DevBuild.Tally(RowStairsRefusedBy, whyText);
                        if (DevBuild.RoadsLog)
                            DevBuild.Say(FormattableString.Invariant(
                                $"[STAIRGATE] staircase off the deck's row at ({row.Edge.x:F1}, {row.Edge.y:F1}) to ({roadEnd.x:F1}, {roadEnd.y:F1}) ({(climbs ? "up" : "down")}): refused as a road staircase: {whyText}"));
                        return Fail("off a deck's row: ", said.Why);
                    }
                    plan = off;
                    DevBuild.Count(ref RowStairsLaid);
                    if (DevBuild.RoadsLog)
                        DevBuild.Say(FormattableString.Invariant(
                            $"[STAIRGATE] staircase off the deck's row at ({row.Edge.x:F1}, {row.Edge.y:F1}) to ({roadEnd.x:F1}, {roadEnd.y:F1}) ({(climbs ? "up" : "down")}): laid {off.Pieces.Count} pieces, rise {off.Rise:F1} m, kit {kit.Name}"));
                    deckEndCoord = (deckEnd.Edge, deckEnd.Up, deckEnd.Height);
                    if (deckOf.far) { a = row.Edge; meet = a; if (climbs) deckFoot = true; else deckTop = true; }
                    else { b = row.Edge; if (climbs) deckFoot = true; else deckTop = true; }
                    goto Laid;
                }
                // The road between the staircase before it and this one too steep to
                // build, judged from where the earlier one really ended (up to 3.5 m and
                // half a metre off its path point): one staircase over both. 149 roads
                // on RoadSeedA lost their stairs there. Only two going the same way: one staircase cannot cross a crest or a
                // pit, and a pair going opposite ways is met by the crest and valley logic below (every such pair over six
                // worlds, 26 locations, was the first's own end standing a third to half a rise off the ground within 2 m of it).
                if (spans.Count > 0 && spans[spans.Count - 1] is { Existing: false } prev
                    && MergesOverSteepGap(path, prev.Plan.Reversed, prev.ToIndex, prev.ToPoint, prev.ToHeight, from, to, Ground))
                {
                    // Set off from its road's end's ring, as any staircase's foot (Merge lays it so).
                    if (!Merge()) { said.Plan = plan; return Fail("merged over a steep gap: ", said.Why); }
                    goto Laid;
                }
                // Set off from the end of the staircase before it, going the same way (the road dipping between their two
                // stretches, which Find therefore did not join): one staircase over both (Merge), as two going the same way
                // across a short gap are joined (Find) or over a steep one (above); the crest and valley logic below meets a pair
                // going opposite ways. Where no staircase over both is usable, this one is laid on from that one's end as before.
                // Carried on from the first's top instead, a straight hillside climb with a half-metre dip between its stretches
                // was laid as two, the second searched through a waypoint with a jog.
                if (spans.Count > 0 && spans[spans.Count - 1] is { Existing: false } sameWay && MeetsEnd(sameWay.ToPoint, a)
                    && sameWay.Plan.Reversed != (Ground(b.x, b.y) > Ground(a.x, a.y))
                    // Not the second over a ridge itself (its crest is met by Merge's own crest logic, which edits the first's top).
                    && !(sameWay.TopMet && sameWay.Plan.Reversed))
                {
                    var (keptStart, keptA, keptMeet, keptKit, keptFailed) = (start, a, meet, kit, said.Stretch);
                    if (Merge()) goto Laid;
                    // Not merged: the one before is put back as it was, and this one laid on from its end.
                    if (spans.Count == 0 || !ReferenceEquals(spans[spans.Count - 1], sameWay)) spans.Add(sameWay);
                    (start, a, meet, kit, said.Stretch) = (keptStart, keptA, keptMeet, keptKit, keptFailed);
                    plan = null!;
                    crestJoined = false;
                }
                // A shallow valley pair (the staircase before came down into a dip within StairChain.ValleyDepth of the lower
                // outer end, and this stretch climbs back out to an outer end at least one rise from the first's top: e.g. a
                // Mistlands descent dipping 2 m into a small gully and climbing 2 stairs back up to the road): try laying ONE
                // monotonic staircase directly across the shallow dip first (Merge), avoiding the bottom-gully hairpin and
                // unifying the kit. Where no single staircase is usable, restore the first and fall through to valleyMeet.
                if (!downFromRim && spans.Count > 0 && spans[spans.Count - 1] is { Existing: false, DeckTop: null } shallowValley
                    && shallowValley.Plan.Reversed && MeetsEnd(shallowValley.ToPoint, a)
                    && Ground(b.x, b.y) > Ground(a.x, a.y)
                    && StairChain.CrossesLevel(Mathf.Min(shallowValley.ToHeight, Ground(a.x, a.y)), shallowValley.FromHeight, Ground(b.x, b.y))
                    && FloatBits.Abs(shallowValley.FromHeight - Ground(b.x, b.y)) >= StairLayout.PieceRise)
                {
                    var (keptStart, keptA, keptMeet, keptKit, keptFailed) = (start, a, meet, kit, said.Stretch);
                    if (Merge()) goto Laid;
                    if (spans.Count == 0 || !ReferenceEquals(spans[spans.Count - 1], shallowValley)) spans.Add(shallowValley);
                    (start, a, meet, kit, said.Stretch) = (keptStart, keptA, keptMeet, keptKit, keptFailed);
                    plan = null!;
                    crestJoined = false;
                }
                // Straight on from the staircase before it (over a crest: one up, one
                // down): aimed at that one's end and arriving facing it, head-on. Laid
                // to the path point, the two tops ended inside each other.
                // Not down from its own rim: the road crosses the top to it (RoadOverRidgeTops).
                if (!downFromRim && spans.Count > 0 && MeetsEnd(spans[spans.Count - 1].ToPoint, a))
                {
                    RoadStairSpan before = spans[spans.Count - 1];
                    // Its end here is its top where it climbed this way, its foot where it came down this way: met by this one,
                    // no road there (a foot's road's end, put a ring's radius off it, is taken back to the foot).
                    // Two staircases physically joined end to end (over a crest, at a valley floor, or one straight on from the
                    // other) share one kit (JoinedKitRelay, checked where this one is laid): this one is laid in the one before's.
                    // A deck flight keeps its crossing's kit.
                    if (before.DeckTop == null && !deckRows.ContainsKey(k) && !deckRows.ContainsKey(k - 1))
                    {
                        kit = before.Kit;
                        joinedKit = true;
                    }
                    if (!before.Plan.Reversed) before.TopMet = true;
                    else if (before.OwnFoot is { } itsFoot) (before.ToPoint, before.ToHeight) = (itsFoot.At, itsFoot.Height);
                    a = before.ToPoint;
                    // It takes over the road between the two: none is built there.
                    start = before.ToIndex;
                    meet = a;
                    arriving = before.Plan.Reversed ? StairLayout.Wrap(before.Plan.StartHeading + 180f) : before.Plan.EndHeading;
                }
                var corridor = new List<Vector2> { a };
                // Laid to its rim, its corridor stops there: the path points past the rim are the road's.
                int corridorFrom = downFromRim ? Mathf.Max(start, rimTop.footSide) : start;
                int corridorTo = upToRim ? Mathf.Min(to, rimTop.footSide) : to;
                corridor.AddRange(path.GetRange(corridorFrom, corridorTo - corridorFrom + 1));
                corridor.Add(b);
                // Every layout sets off within 90 degrees of the way the road comes to its foot (StairLayout.FacingSteps), or
                // back beside the road for at most StairLayout.MostSetOffBack pieces first, and only as a last resort any way:
                // set off freely, the foot at Hildir_cave 1664,768 climbed back alongside the road that had arrived heading
                // the other way.
                float? facing = meet == null && !valleyFirst ? FootFacing(path, start, to, Ground) : null;
                // And its top arrives within 90 degrees of the way the road leaves it, straight on preferred.
                float? topFacing = meet == null && !ridgeFirst ? TopFacing(path, start, to, Ground) : null;
                // Down from the crest: from the first one's top stair, head-on, its own top on that stair's edge.
                StairContinuation? crestRow = null;
                // Whether the first's top is a floor on the crest. A staircase an earlier road built (Existing) is met as it is,
                // never edited: no floor is carried onto it nor flag set on its plan, which is the network's.
                bool crestFloored = false;
                // Only over a ridge (RidgePair, the one judge of a ridge's two staircases, as the first's ridgeFirst asks): two
                // going the same way with the road dipping between them meet no crest. Searched down from the first's top there,
                // a straight climb was split at a phantom crest, a floor carried onto the first's top and the second laid on
                // from it with a jog (a hillside climb with a half-metre dip between its two stretches).
                if (meet != null && RidgePair(path, (spans[spans.Count - 1].FromIndex, spans[spans.Count - 1].ToIndex), (from, to), p => Ground(p.x, p.y))
                    && DownFromCrest(spans[spans.Count - 1], Ground, out crestFloored) is StairContinuation crestOn)
                {
                    crestRow = crestOn;
                    if (crestFloored) { a = crestOn.Edge; meet = a; }
                }
                // Neither staircase meeting over a ridge has a road leaving its top: no road top-landing rows at the crest.
                int tops = ridgeFirst || crestRow.HasValue ? 0 : TopLandings;
                // Up out of a valley the staircase before came down into: from a floor shared at the bottom, carried on from it
                // as from a laid row, no road between their feet.
                // A staircase an earlier road built (Existing) is met as it is: not where its foot's sunk step would stand in the
                // shared floor (dropping it edits the network's plan), and never spanned across (that cuts its flight back).
                if (meet != null && spans[spans.Count - 1].Plan is StairPlan below && below.Reversed && below.Reached
                    && (!spans[spans.Count - 1].Existing || below.SunkPieces == 0)
                    && Ground(b.x, b.y) > Ground(a.x, a.y))
                {
                    RoadStairSpan before = spans[spans.Count - 1];
                    Vector2 foot = below.Foot is Vector3 f ? new Vector2(f.x, f.z) : before.ToPoint;
                    float valleyHeight = below.Foot is Vector3 g ? g.y : before.ToHeight;
                    // Up off a floor shared at the bottom (UpOffASharedFloor, the one owner of a valley meet: the approach's way in
                    // meets its valley so too).
                    DevBuild.Note(ref StairLayout.SearchCause, "R6-valley");
                    StairPlan? up = UpOffASharedFloor(below, foot, valleyHeight, Width, Ground,
                        off => FromRow(RowLay.Up(off, b, kit, world, TopFacing(path, start, to, Ground), corridor, rules)),
                        laid => IsUsable(laid, start, roadTo, meet), out float floor, out StairContinuation row, out bool second, out StairPlan? tried);
                    if (up != null)
                    {
                        plan = up;
                        valleyMeet = true;
                        if (DevBuild.RoadsLog)
                            DevBuild.Say(FormattableString.Invariant(
                                $"[STAIRS] valley at ({foot.x:F1}, {foot.y:F1}): shared floor on {floor:F1} at {valleyHeight:F2}, the second off it on {row.Heading:F1}{(second ? " past a second floor" : "")}"));
                        a = foot;
                        // Higher up, a straight span of floors from one flight to the other in line with both, the bottom
                        // and its turn cut off (a valley should avoid a switchback: smoother, with no 180 degree turn).
                        bool shallow = StairChain.CrossesLevel(valleyHeight, before.FromHeight, up.End.y);
                        if (!before.Existing && SpanTheValley(below, up, kit, Ground, valleyHeight, Width,
                                across => FromRow(RowLay.Up(across, b, kit, world, TopFacing(path, start, to, Ground), corridor, rules)),
                                (p, at) => SpanUsable(p, path, before, roadTo, world, spans, at, rules, said), out StairPlan spanned, out Vector2 spanFrom, level: shallow, said: said))
                        {
                            plan = spanned;
                            a = spanFrom;
                            meet = spanFrom;
                            // The first ends where the span starts: no road between.
                            before.ToPoint = spanFrom;
                            if (below.Foot is Vector3 spanFoot) before.ToHeight = spanFoot.y;
                        }
                        DevBuild.Count(ref ValleysMet);
                    }
                    if (!valleyMeet && DevBuild.RoadsLog)
                        DevBuild.Say(FormattableString.Invariant(
                            $"[STAIRS] valley at ({foot.x:F1}, {foot.y:F1}): from a shared floor, {(tried != null && tried.Reached ? "refused: " + Said(said.Why) : "not reached: " + tried?.Reason)}; laid from the first's foot instead"));
                }
                // Searched down from that top stair's edge: its own top stair back to back with it, exactly (just one stair up and
                // another down); where that finds no way down, laid up to it and a floor across the gap.
                DevBuild.Note(ref StairLayout.SearchCause, "R5-ridge");
                if (!valleyMeet)
                plan = crestRow.HasValue
                    ? FromRow(RowLay.DownFrom(crestRow.Value, b, kit, world, corridor, rules, FootFacing(path, start, to, Ground)))
                    : null!;
                StairPlan? offCrest = null;
                // A valley meet keeps the plan it laid; otherwise the ridge is snapped down, or laid up to.
                if (!valleyMeet)
                {
                    if (plan != null && plan.Reached && IsUsable(plan, start, roadTo, meet)) DevBuild.Count(ref RidgesSnapped);
                    else if (crestRow.HasValue && crestFloored
                        && (offCrest = SnapOffCrest(spans[spans.Count - 1], crestRow.Value, b, kit, corridor, path, start, to, world, spans, ref a, ref meet, rules, said, roadTo: roadTo)) != null)
                    {
                        plan = offCrest;
                        DevBuild.Count(ref RidgesSnapped);
                    }
                    else
                    {
                        if (plan != null && DevBuild.RoadsLog)
                            DevBuild.Say(FormattableString.Invariant(
                                $"[STAIRS] ridge at ({crestRow!.Value.Edge.x:F1}, {crestRow.Value.Edge.y:F1}): searched down, {(plan.Reached ? "refused: " + Said(said.Why) : "not reached: " + plan.Reason)}; laid up to it instead"));
                        plan = crestRow.HasValue ? Plan(crestRow.Value.Edge, b, kit, lattice, null, null, corridor, rules, topLandings: 0, after: crestRow, retried: true, relayPads: false, answers: answers) : null!;
                    }
                }
                RoadEndRing? ring = Ring(a, b);
                // The layouts tried after the first, in turn (Ladder): each laid as LayoutsAhead lays it ahead.
                var ladder = facing.HasValue || topFacing.HasValue ? FacedLadder : Ladder;
                // Held to the road's heading at its foot, a flight whose own way lay well off it swung round on its bottom steps (a
                // weird jog; it should start aligned with the road): laid again under the same holds with the swing refused in its
                // search, as a deck flight is (Unswung), from wherever on its ring that fits (merged over two stretches as well: its
                // foot is the first stretch's, MergedCorridor); kept where usable; else laid on its own heading (the road's heading
                // at its foot dropped), kept where usable and its own foot does not swing; else the layout as laid. A staircase the
                // road climbs and one it comes down alike, its foot taken from the plan
                // (UnswungRoadStaircase). Each layout is unswung as it is made, before it is judged, so what is judged is
                // what is handed on: judged swung and refused, a layout whose unswung relay is usable would be passed over (a swung
                // layout's wall support can stand in a location the unswung relay clears).
                StairPlan Unswing(StairPlan laid)
                {
                    if (laid == null || meet != null || valleyFirst) return laid!;
                    string? cause = StairLayout.SearchCause;
                    DevBuild.Note(ref StairLayout.SearchCause, "R10-unswung");
                    try
                    {
                        return UnswungRoadStaircase(laid, a, b, arriving, leaving,
                            (arrive, leave) => Plan(a, b, kit, lattice, arrive, leave, start == from ? corridor : MergedCorridor(),
                                rules, topLandings: tops, retried: true, facing: facing, topFacing: topFacing, ring: start == from ? ring : Ring(a, b), answers: answers, skipRelaxed: true),
                            relaid => IsUsable(relaid, start, roadTo, meet));
                    }
                    finally { DevBuild.Note(ref StairLayout.SearchCause, cause); }
                }
                StairPlan Rung(int i, bool plainOnly)
                {
                    var (rArriving, rLeaving, inCells, rRetried, faced) = ladder[i];
                    DevBuild.Note(ref StairLayout.SearchCause, "R7-rung" + i);
                    return Unswing(Plan(a, b, kit, lattice, rArriving, rLeaving, inCells ? corridor : null, rules, topLandings: tops, retried: rRetried, relayPads: meet == null,
                        facing: faced ? facing : null, topFacing: faced ? topFacing : null, ring: ring, answers: answers, skipRelaxed: plainOnly));
                }
                // plainOnly: no layout searched again relaxed.
                void LayLadder(bool plainOnly)
                {
                    if (plan == null || !IsUsable(plan, start, roadTo, meet))
                    {
                        // The ladder below laid ahead on spare workers while its first is laid (LayoutsAhead): free of the road's
                        // headings, then of its cells, then of its facing, as each is asked for below.
                        LayoutsAhead.Offer(a, b, kit, lattice, corridor, tops, meet == null, facing, topFacing, ring, ladder, rules, plainOnly);
                        DevBuild.Note(ref StairLayout.SearchCause, "R7-primary");
                        // The road's headings priced by its facing (StairLayout.OffRoadPrice), not held, in the road's cells (no price
                        // exists for those: kept a hold): the ladder's rung 0 is that search.
                        plan = Rung(0, plainOnly);
                    }
                    // The freer layouts where the first found nothing or nothing usable.
                    bool freeAsked = FreeLayoutsAsked(plan, p => IsUsable(p, start, roadTo, meet));
                    // Its own way between the ends: kept to the road's cells, a layout
                    // that stalls, or comes back onto its road or another staircase,
                    // would cost the whole road its stairs.
                    if (freeAsked && !IsUsable(plan, start, roadTo, meet)) plan = Rung(1, plainOnly);
                    // Its top on the road it hands to (only the joining piece may stand there): laid again to
                    // beside the road's start past it, on the side it comes in from, the road carrying on from there.
                    if (!IsUsable(plan, start, roadTo, meet) && meet == null && !ridgeFirst && said.Why == Refusal.OnItsRoad)
                    {
                        DevBuild.Note(ref StairLayout.SearchCause, "R8-besidetop");
                        StairPlan? besideTop = TopBesideItsRoad(path, start, to, a, b, kit, lattice, corridor, tops, facing, topFacing, world, spans, answers, rules, said, plainOnly);
                        if (besideTop != null) plan = Unswing(besideTop);
                    }
                    if (freeAsked && (facing.HasValue || topFacing.HasValue) && !IsUsable(plan, start, roadTo, meet))
                    {
                        DevBuild.Count(ref FeetFacedFreely);
                        string? faced = DevBuild.RoadsLog ? Said(said.Why) + " (" + plan.Reason + ")" : null;
                        plan = Rung(2, plainOnly);
                        if (faced != null)
                            DevBuild.Say(FormattableString.Invariant(
                                $"[STAIRS] foot facing {(facing.HasValue ? facing.Value.ToString("F0") : "-")}, top facing {(topFacing.HasValue ? topFacing.Value.ToString("F0") : "-")} at ({a.x:F1}, {a.y:F1}) -> ({b.x:F1}, {b.y:F1}): no layout facing the road usable: {faced}; laid any way, setting off {plan.StartHeading:F1}"));
                    }
                }
                // Every layout of the ladder searched plainly before any is searched again relaxed: a relaxed layout of the first may be
                // one the road is then refused with, where a plain one of the next is one it is built with. The relaxed searches take up
                // from the plain ones (PlainOf).
                LayLadder(plainOnly: true);
                if (!IsUsable(plan!, start, roadTo, meet)) LayLadder(plainOnly: false);
                LayoutsAhead.Drop();
                // Into the staircase before it, or onto the road between: one
                // staircase over both stretches instead. On a steep road with
                // short switchback legs, runs a leg apart piled into each other.
                if (!IsUsable(plan, start, roadTo, meet))
                {
                    if (!Merge()) { said.Plan = plan; return Fail("", said.Why, spans.Count > 0 ? ", merge too" : ""); }
                    // The staircase over both stretches unswung as every road staircase is (Unswing), its foot the first
                    // stretch's (MergedCorridor).
                    plan = Unswing(plan);
                }
                // Down from the crest, the gap from the first one's top row to its own top laid as a flat run (JoinCrest); a
                // staircase laid over both stretches from the crest was joined so already.
                if (meet is Vector2 crest && plan.Reversed && !plan.BuiltDown && !crestJoined && !JoinCrest(crest))
                {
                    // Neither: one staircase over both stretches instead, or none.
                    DevBuild.Count(ref CrestStubs);
                    if (!Merge()) { said.Plan = plan; said.CrestStub = true; return Fail("a road stub between its top and the staircase before it over the ridge, merge too"); }
                }
                // Whether the two double back where they meet: alongside each other (StairChain.BackTracks), or, over a crest or
                // through a pit (one of the two laid from its top, the other not), the road turning back however wide their
                // loop (StairChain.TurnsBack: its travel into the first's end and out of the second's).
                int pairFrom = spans.Count > 0 ? spans[spans.Count - 1].FromIndex : -1;
                bool turnsBack = meet != null && spans.Count > 0 && spans[spans.Count - 1].Plan.Reversed != plan.Reversed
                    && pairFrom > 0 && to + 1 < path.Count
                    && StairChain.TurnsBack(RoadTravel(path, pairFrom, pairFrom - 1, into: true), RoadTravel(path, to, to + 1, into: false));
                Vector2? backTrack = meet != null && spans.Count > 0 && (turnsBack || StairChain.BackTracks(spans[spans.Count - 1].Plan.Pieces, plan.Pieces, kit).Count > 0)
                    ? meet : null;
                // Over a ridge, the two joined lower down where their flights pass close, both tops taken away.
                if (meet != null && !valleyMeet && plan.Reversed && spans.Count > 0 && spans[spans.Count - 1] is { Existing: false, DeckTop: null } pair
                    && pair.Plan is { Reversed: false } && Vector2.Distance(pair.ToPoint, meet.Value) < StairLayout.PieceRun
                    && JoinLow(pair, plan, kit, Ground, Width, (p, at) => SpanUsable(p, path, pair, roadTo, world, spans, at, rules, said), out Vector2 low, turnsBack))
                {
                    pair.ToPoint = low;
                    pair.ToHeight = pair.Plan.End.y;
                    a = low;
                    meet = low;
                    if (backTrack is Vector2 joinedAt)
                    {
                        DevBuild.Count(ref BackTracksJoined);
                        StairChain.LogBackTrack(joinedAt, kit, pit: false, FormattableString.Invariant($"joined low at ({low.x:F1}, {low.y:F1})"));
                        backTrack = null;
                    }
                }
                // A chain doubling back alongside itself, over a crest or through a pit, is never laid: in a pit joined where the
                // two pass (over a crest JoinLow has tried), else one staircase over both stretches, else refused so the road
                // finds another way.
                if (backTrack is Vector2 doubled && (turnsBack || StairChain.BackTracks(spans[spans.Count - 1].Plan.Pieces, plan.Pieces, kit).Count > 0))
                {
                    RoadStairSpan prior = spans[spans.Count - 1];
                    bool pit = prior.Plan.Reversed && !plan.Reversed;
                    if (pit && !prior.Existing
                        && JoinHigh(prior.Plan, plan, kit, Ground, Width, (p, at) => SpanUsable(p, path, prior, roadTo, world, spans, at, rules, said), out Vector2 high))
                    {
                        prior.ToPoint = high;
                        if (prior.Plan.Foot is Vector3 highFoot) prior.ToHeight = highFoot.y;
                        a = high;
                        meet = high;
                        DevBuild.Count(ref BackTracksJoined);
                        StairChain.LogBackTrack(doubled, kit, pit, FormattableString.Invariant($"joined high at ({high.x:F1}, {high.y:F1})"));
                    }
                    else if (Merge())
                    {
                        DevBuild.Count(ref BackTracksMerged);
                        StairChain.LogBackTrack(doubled, kit, pit, "laid as one staircase over both stretches");
                    }
                    else
                    {
                        DevBuild.Count(ref BackTracksRefused);

                        StairChain.LogBackTrack(doubled, kit, pit, "refused: " + Said(said.Why));
                        said.Plan = plan;
                        return Fail($"a {(pit ? "pit" : "crest")} doubling back alongside itself, merge too");
                    }
                }
            }
            Laid:
            // A road staircase keeps one landing row at each end: the road carried on over the level floors at its foot and its
            // top up to that row, by one rule at both, where its road can be built there. An end it shares with another staircase keeps the layout's
            // own: set off from the one before (meet) or merged with it, over a crest (ridgeFirst), in a valley (valleyFirst,
            // and the second's end on the shared floor: valleyMeet; CarriedEnds), or where the next stretch's staircase sets off
            // from it (CarryRoadOntoStairs asks SetsOffFrom, the test the next stretch decides by). An end carried onto is not
            // moved after (TopOntoSurface, EndUnderFoot and LowerFoot leave it): the road there was judged where it is.
            var (footFree, topFree) = CarriedEnds(plan.Reversed, valleyFirst, ridgeFirst, valleyMeet);
            bool carries = existing == null && meet == null && !plan.BuiltDown;
            (int from, int to)? nextStretch = k + 1 < stretches.Count ? stretches[k + 1] : null;
            (Vector2 target, float? height)? rimAcross = null;
            if (rimTops.ContainsKey(k))
            {
                if (!plan.Reversed && rimTops.TryGetValue(k + 1, out var farRim))
                    rimAcross = (farRim.at, null);
                else if (plan.Reversed && spans.Find(s => s.Stretch == k - 1 && !s.TopMet) is RoadStairSpan prevRim)
                    rimAcross = (prevRim.ToPoint, prevRim.ToHeight);
                else if (plan.Reversed && rimTops.TryGetValue(k - 1, out var nearRim))
                    rimAcross = (nearRim.at, null);
            }
            // Its foot: the finish table's carry row (StairLayout.EndHead, a foot's), the foot's levellers after it below.
            if (carries && footFree && !deckFoot)
                plan = CarryRoadOntoStairs(plan, path, start, to, foot: true, top: false, spans, crossings, nextStretch, world, Ground, locations, rules, rimAcross);
            // Its top, by the one finish table (FinishRoadTop): met by its road, its extra top floor rows trimmed to its landing
            // row where its road meets it so (the met row), met as laid, or under ground that stands over it, out over the lip and
            // a crest onto it, the road starting on the surface past it.
            bool finishTop = existing == null && !ridgeFirst && !deckTop && (meet == null || valleyMeet || deckFoot);
            Func<StairPlan, StairPlan?>? trimTop = carries && topFree && !deckTop
                ? p => CarryRoadOntoStairs(p, path, start, to, foot: false, top: true, spans, crossings, nextStretch, world, Ground, locations, rules, rimAcross)
                : null;
            bool topMoved = false;
            Vector2 past = default;
            float pastHeight = 0f;
            if (finishTop || trimTop != null)
                topMoved = FinishRoadTop(ref plan, path, plan.Reversed ? start - 1 : to + 1, Ground, trimTop,
                    p => WhyTopNotMet(p, path, start, to, spans, crossings, nextStretch, world, Ground, locations, rules, rimAcross) == null, finishTop, out past, out pastHeight,
                    rules, (p, added) => TopFits(p, added, path, start, to, world, spans, meet, rules, said));
            // The plan climbs from the lower end, exactly, to its own end near the higher.
            Vector2 end = new Vector2(plan.End.x, plan.End.z);
            float endHeight = plan.End.y;
            if (topMoved) (end, endHeight) = (past, pastHeight);
            if (deckTop && deckEndCoord is { } dt) (end, endHeight) = (dt.Edge, dt.Height);
            // Its foot over a road that cannot climb to it within the cap: stairs on down toward the road. Set off from its
            // road's end's ring, the foot is where it set off on the ring, at the road's end's height.
            Vector2 footAt = plan.Reversed ? b : a;
            float footHeight = Ground(footAt.x, footAt.y);
            if (existing == null && plan.RingStart is Vector2 onRing) footAt = onRing;
            // Carried on to the floor row kept at its foot, the road ends at that floor's height.
            if (existing == null && plan.FootFloorsTrimmed > 0 && plan.Foot is Vector3 carriedTo) footHeight = carriedTo.y;
            // Searched down from a crest, its foot is where the search came down near the road, not the path point.
            if (plan.BuiltDown && plan.Foot is Vector3 down) (footAt, footHeight) = (new Vector2(down.x, down.z), down.y);
            // Climbing up off a deck's end row: its foot is the deck's edge at the deck's height.
            if (deckFoot && deckEndCoord is { } df) (footAt, footHeight) = (df.Edge, df.Height);
            // A short stretch of road from a crossing's end, levelled at the end's height all the way: the stairs carried on
            // down toward the end to that height, along the end's line, and the stretch they then stand on is theirs. Where
            // they cannot be, the road is not planned with that stretch (RoadNetworkGenerator.PlanPieces: no stub of road).
            // A short stretch of road from a crossing's end, levelled at the end's height all the way (RoadSpatialGrid.LevelledEnds):
            // the staircase's foot is brought to that height. Straight on, the stairs are carried on down toward the end
            // along its line, and the stretch they then stand on is theirs; else the staircase is laid again from its foot at
            // the end's height, on the ground the road levels there. Where neither is laid, the road is not planned with that
            // stretch (RoadNetworkGenerator.PlanPieces: no stub of road between two structures).
            // A foot met on a stair sunk into the road at a crossing's end: the road meets it at the end's height, not at the foot.
            // Its top attached to a crest another staircase met: never moved, nor its foot carried on to a
            // crossing's end (its foot's stairs follow the plan's start heading, away from the road's end).
            bool crestHeld = meet != null;
            bool sunkAtEnd = false;
            // Its foot over a crossing's end: a flight off a bridge (RoadStairSpan.OffACrossingsEnd, read by LoneShortFlight).
            bool offACrossingsEnd = false;
            if (existing == null && !valleyFirst && !crestHeld && !deckFoot && plan.FootFloorsTrimmed == 0
                && EndUnderFoot(path, footAt, plan.Reversed ? to : start, plan.Reversed ? 1 : -1, crossings, world, footHeight, rules) is (int endIndex, StructureEnds.End under))
            {
                offACrossingsEnd = true;
                Vector2 outward = -under.Up, across = new(-outward.y, outward.x);
                float wasOut = Vector2.Dot(footAt - under.Meet, outward);
                StairPlan toEnd = plan.Copy();
                // The foot carried on down toward the end's height by whole stairs, on the end's line, nearer the end than it
                // was (the same where only a stair is sunk under it); a sunk stair's slope comes up out of the road outward of
                // the end's foot, clear of the structure's joining piece.
                var toRoad = StairLayout.FootToRoad(toEnd, Ground, Width, under.MeetHeight);
                bool Fits(Vector3 foot, bool sunk)
                {
                    Vector2 there = new(foot.x, foot.z);
                    float nowOut = Vector2.Dot(there - under.Meet, outward);
                    float clear = sunk ? (foot.y - under.MeetHeight) / StairLayout.PieceRise * StairLayout.PieceRun : 0f;
                    return nowOut >= clear && (nowOut < wasOut || sunk && nowOut <= wasOut + 1e-3f)
                        && FloatBits.Abs(Vector2.Dot(there - under.Meet, across)) <= RoadConstants.RoadWidth / 2f
                        && !OnKeptGround(toEnd) && KeepsItsRingLowered(toEnd, foot);
                }
                void Carry(Vector3 foot, float meets)
                {
                    plan = toEnd;
                    float nowOut = Vector2.Dot(new Vector2(foot.x, foot.z) - under.Meet, outward);
                    (footAt, footHeight) = (new Vector2(foot.x, foot.z), meets);
                    if (plan.Reversed) { while (to < endIndex && Vector2.Dot(path[to] - under.Meet, outward) > nowOut) to++; }
                    else { while (start > endIndex && Vector2.Dot(path[start] - under.Meet, outward) > nowOut) start--; }
                    DevBuild.Add(ref tally.FeetLoweredToEnds);
                }
                // Carried down to within a walker's step of the end (StairLayout.Walkable: the road between is levelled at the
                // end's height, so the step is the road's onto the foot); else laid again from the end's height
                // (FromTheEndsHeight); else, the foot more than a step off the end, a stair sunk into the road under it, the walk
                // meeting the road on its slope (StairLayout.FootToRoad); else the road is not planned with that stretch.
                if (toRoad is (Vector3 within, float meetsAt, false, _) && Fits(within, false))
                    Carry(within, meetsAt);
                else if (FromTheEndsHeight(path, start, to, kit, under, footAt, world, spans, rules, said) is StairPlan again)
                {
                    plan = again;
                    footHeight = under.MeetHeight;
                    if (plan.Foot is Vector3 f) footAt = new Vector2(f.x, f.z);
                    DevBuild.Add(ref tally.FeetLoweredToEnds);
                }
                else if (toRoad is (Vector3 over, float road, true, bool laid) && Fits(over, true))
                {
                    Carry(over, road);
                    sunkAtEnd = true;
                    DevBuild.Add(ref tally.FeetSunkAtEnds);
                    if (laid) DevBuild.Add(ref tally.SunkStairsLaid);
                }
            }
            int beyond = plan.Reversed ? to + 1 : start - 1;
            bool roadPast = beyond >= 0 && beyond < path.Count;
            // The foot's end, classified once, for the foot finishers below and the span: a staircase an earlier
            // road laid (existing) is met where that road met it, and nothing is finished on it; a foot another staircase shares
            // (the first of a valley's two, valleyFirst; or met at the plan's own foot, meet with the plan not reversed: the
            // valley's second, a staircase carried on from the one before) keeps the shared floor's; any other foot is its own.
            // Its own foot onto the road that carries on past it (roadPast) is finished onto that road: lowered toward it
            // (LowerFoot), its bank cut (CutFootApron), its road's end on its ring or a ring's radius out (RoadEndAt,
            // RoadEndPast). So is the foot of a staircase down from a crest another staircase met (meet, the plan reversed):
            // its crest stays as it was met, the finishers adding only at its foot. Its own foot with no road past it
            // (NoRoadAtFoot) is finished onto nothing: no road is made for it and no bank cut, but it is finished by the end
            // rule onto the ground past it, as a top is (FinishFootOntoNothing).
            bool ownFootEnd = existing == null && !valleyFirst && !deckFoot && !(crestHeld && !plan.Reversed);
            bool footOnRoad = ownFootEnd && roadPast;
            // A foot set off from its road's end's ring moved down toward its road re-chooses its road's end there, as a foot
            // searched down to its road does (RingPast, RoadEndPast's one rule: a ring's radius out from the moved foot, its
            // middle or an outer lane on the circle, the road's travel read into the new end), and keeps the move only where
            // one is found that it does not cross (the ring is picked again, not carried along from the one it set off from: a
            // foot lowered into a gully would stand its row in the carried ring's lane). The ring judges
            // it, as it judges any foot, straight on or turned (no straight/turned split; held to straight on, the first of a
            // valley's two staircases, 44 degrees off its road, kept its foot up the valley's side and the road went down into
            // the valley between the two, 23 m, where lowered they met on a floor shared at the bottom).
            bool KeepsItsRingLowered(StairPlan moved, Vector3 foot)
            {
                if (moved.Ring is not RoadEndRing ring || !moved.RingStart.HasValue) return true;
                int at = moved.Reversed ? to : start, step = moved.Reversed ? 1 : -1;
                if (at + step < 0 || at + step >= path.Count) return true;
                Vector2 setOff = new(foot.x, foot.z), back = Back(path, at, step, TravelReach);
                StairPlan unringed = moved.Copy();
                (unringed.Ring, unringed.RingStart) = (null, null);
                if (RingPast(unringed, setOff, StairLayout.Wrap(moved.StartHeading + 180f), back, foot.y, top: false, ring.Through) is not Vector2 end)
                    return false;
                (moved.Ring, moved.RingStart) = (new RoadEndRing(end, StairLayout.Bearing(back, end), foot.y, ring.Through), setOff);
                return !moved.Ring.Value.Intrudes(moved);
            }
            // The plan is this road's own (PlanCache hands out copies), so it is edited without a lock.
            // A foot met on a stair sunk into the road at a crossing's end is met: never lowered again past it.
            if (footOnRoad && !sunkAtEnd)
            {
                Vector3? lowered = plan.FootLowered > 0 ? plan.Foot : null;
                if (lowered == null)
                {
                    int footIndex = plan.Reversed ? to : start, backStep = plan.Reversed ? 1 : -1;
                    Vector2 backAt = Back(path, footIndex, backStep, FootBackReach);
                    StairPlan trial = plan.Copy();
                    // A leftover over a step and up to half a rise keeps the shorter flight where the road's earthwork may
                    // raise its landing to the foot (LandingRaised); else the stair is added (StairLayout.StairsDownTo).
                    lowered = StairLayout.LowerFoot(trial, Ground, Width, Ground(backAt.x, backAt.y),
                        Vector2.Distance(backAt, plan.RingStart.HasValue ? RoadEndAt(plan, footAt) : footAt),
                        RoadGrade.Configured, rules, stairsAddedAt != null && stairsAddedAt.Contains(path[footIndex]) ? null
                            : (foot, fill) => LandingRaised(trial, foot, path, footIndex, backStep, world, locations, rules));
                    if (trial.FootRaised > 0f) trial.FootRaisedAt = path[footIndex];
                    if (lowered is Vector3 low && !KeepsItsRingLowered(trial, low)) lowered = null;
                    if (lowered != null) { plan = trial; DevBuild.Add(ref tally.FeetLowered); }
                    else if (trial.FootRaised > 0f && trial.FootLowered == 0) plan = trial;
                }
                if (lowered is Vector3 f) { footAt = new Vector2(f.x, f.z); footHeight = f.y; }
            }
            // Its foot against a bank: a small level apron cut there for the road to meet (outside any location's footprint:
            // the commit skips cuts inside one), once per plan; only where a road carries on past the foot to meet it.
            if (footOnRoad && plan.FootApron == 0 && StairLayout.CutFootApron(plan, Ground, Width, RoadGrade.Configured, rules) > 0)
                DevBuild.Add(ref tally.FootAprons);
            // Its own foot with no road past it: finished by the end rule onto the ground past it (StairLayout.FinishFoot, the
            // order a top is finished in), once per plan (a plan finished so is cached as laid and handed out finished).
            if (ownFootEnd && !roadPast && FinishFootOntoNothing(plan, path, start, to, world, spans, meet, rules, said) is Vector3 finishedAt)
            {
                (footAt, footHeight) = (new Vector2(finishedAt.x, finishedAt.z), finishedAt.y);
                DevBuild.Add(ref tally.FeetFinished);
            }
            // Its own foot with no road past it stepped off onto a road all the same: the road it joins at the path's end, not
            // its own, the foot standing in it with no ring of its own (RoadEndRing) there and no road of its own to meet it.
            // Not laid: its stretch is closed to stairs and the road searched again, as for any staircase that cannot be laid
            // (the road's final check refuses such a foot, NoWayOff: each end is met by its road).
            if (ownFootEnd && !roadPast && OntoAnotherRoad(plan, (x, z) => GroundAt(x, z, world), rules))
            {
                said.Why = Refusal.OntoAnotherRoad;
                return Fail("its foot onto a road not its own");
            }
            // Where the road ends at its foot (RoadEndRing): the centre of the ring it set off from, moved with the foot where
            // that was moved since (RoadEndAt); at a foot the staircase decided (searched down from a crest), a ring's radius out
            // from it where the road keeps out of it (RoadEndPast; its top's likewise, once every staircase is laid). A staircase
            // an earlier road laid is met where that road met it.
            (Vector2, float)? ownFoot = null;
            if (existing != null)
            {
                Vector2 Met(Vector2 near) => new[] { existing.FromMeet, existing.ToMeet }.Where(m => m.HasValue).Select(m => m!.Value)
                    .Where(m => Vector2.Distance(m, near) <= JoiningStep + 1f).OrderBy(m => Vector2.Distance(m, near)).DefaultIfEmpty(near).First();
                (footAt, end) = (Met(footAt), Met(end));
            }
            else
            {
                if (footOnRoad)
                {
                    ownFoot = (footAt, footHeight);
                    footAt = plan.RingStart.HasValue ? RoadEndAt(plan, footAt)
                        : RoadEndPast(plan, footAt, StairLayout.Wrap(plan.StartHeading + 180f), Back(path, plan.Reversed ? to : start, plan.Reversed ? 1 : -1, TravelReach), footHeight, top: false);
                }
            }
            var span = plan.Reversed
                ? new RoadStairSpan { FromIndex = start, ToIndex = to, FromPoint = end, FromHeight = endHeight, ToPoint = footAt, ToHeight = footHeight, Kit = kit, Plan = plan }
                : new RoadStairSpan { FromIndex = start, ToIndex = to, FromPoint = footAt, FromHeight = footHeight, ToPoint = end, ToHeight = endHeight, Kit = kit, Plan = plan };
            span.Existing = existing != null;
            span.OwnFoot = ownFoot;
            span.OffACrossingsEnd = offACrossingsEnd;
            span.NoRoadAtFoot = ownFootEnd && !roadPast;
            span.Merged = start != from;
            // Its top the crest the staircase before it met, or the one before's met by this one, or a viaduct's deck row: no road at it.
            span.TopMet = ridgeFirst || deckTop || (crestHeld && plan.Reversed && !deckFoot);
            span.DeckTop = deckEndCoord;
            // What holds it up is laid by its kit at first build, its walls down to the ground the terrain writer leaves
            // under the road's cut (StairSupport), not on a guess at the road's cut here.
            // Whole or not at all: what was added after its layout was judged (a top carried on, a foot lowered, an apron
            // cut) must still pass the planning ground owner.
            if (existing == null && KeptGroundRefusal(span, path, world, rules, locations) is string keptOut)
            {
                SayKeptGround(span, keptOut, "as laid");
                said.Why = Refusal.ExcludedZone;
                return Fail("", Refusal.ExcludedZone);
            }
            // Joined end to end with the staircase before it (over a crest, at a valley floor, straight on, or merged over a crest):
            // one kit across the join, the biome share rule over their combined corridor (JoinedKitRelay); laid again in it where
            // either stands in the other.
            if (check && existing == null && joinedKit && meet != null && spans.Count > 0 && spans[spans.Count - 1] is { DeckTop: null } joinedTo
                && JoinedKitRelay(joinedTo, k, kit, path, to, stretches, kits, Biome) is { } joinRelay)
            {
                relay = joinRelay;
                return null;
            }
            // Built in the kit its own pieces stand in, not its road's: a layout that left its road for another way between
            // its ends is laid again in that kit (Lay), once. A deck-row flight keeps its crossing's FlightKit (e.g. BlackMarble),
            // and a pair joined end to end keeps its unified kit (JoinedKit).
            if (check && existing == null && !kits.ContainsKey(k) && !deckRows.ContainsKey(k) && !joinedKit && StairKit.ForPlan(plan, Biome) is var stood && stood != kit)
            {
                relay = (k, kit, stood);
                return null;
            }
            // No stair in it (its floors only, on the road's own level ground): no staircase. It adds nothing, and the road
            // just runs on over the stretch (or ends there). A deck-row flight must have stairs.
            if (existing == null && !plan.Pieces.Exists(p => p.Kind == StairPieceKind.Stair))
            {
                if (deckRows.ContainsKey(k)) { said.Why = Refusal.NotReached; return Fail("off a deck's row: no stair"); }
                if (DevBuild.RoadsLog)
                    DevBuild.Say(FormattableString.Invariant(
                        $"[STAIRS] no stair at ({a.x:F1}, {a.y:F1}) -> ({b.x:F1}, {b.y:F1}): {plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing)} floor(s) only, left to its road"));
                continue;
            }
            // The second over a ridge, met top to top with the one before over a top wider than a rest (TopWiderThanARest): the
            // pair is laid again with the road over the top between them (RoadOverRidgeTops, Lay), the road doing the work of a
            // boardwalk across the top, whether or not the two walk level further than a rest (StairEnds.LevelRuns, the final
            // check's reading, refuses them where they do). Met so they are kept only where the road over the top cannot be
            // laid (Lay). A top of a rest or less stays a staircase's, met top to top or not at all.
            if (ridgeFirstAt == k - 1 && spans.Count > 0 && !span.Existing && !spans[spans.Count - 1].Existing
                && TopWiderThanARest(path, stretches[k - 1], stretches[k], p => Ground(p.x, p.y), rules))
                metOverAWideTop.Add(k - 1);
            span.Stretch = k;
            // Set off from the staircase before it (meet: over a crest, on a valley's shared floor, straight on from its end, or
            // merged with the one before that over a crest): the two are one chain, each a flight connected to another. Off a
            // deck's row, meet is the deck's edge: a flight off a bridge (DeckTop), chained to no staircase by it.
            if (meet != null && !deckRows.ContainsKey(k) && spans.Count > 0)
                span.Chained = spans[spans.Count - 1].Chained = true;
            spans.Add(span);
            if (ridgeFirst) ridgeFirstAt = k;
        }
        // At a top the staircase decided, where the road carries on from it (not the next staircase), the road starts a ring's
        // radius out from its exit (RoadEndPast): its top meets the road on the ring there. Done once every staircase is laid,
        // so the next staircase meets a top where it really ends.
        foreach (RoadStairSpan s in spans)
        {
            if (s.Existing || s.TopMet) continue;
            bool reversed = s.Plan.Reversed;
            int top = reversed ? s.FromIndex : s.ToIndex, past = reversed ? top - 1 : top + 1;
            if (past < 0 || past >= path.Count) continue;
            Vector2 exit = reversed ? s.FromPoint : s.ToPoint;
            Vector2 road = RoadEndPast(s.Plan, exit, s.Plan.EndHeading, Back(path, top, past - top, TravelReach), reversed ? s.FromHeight : s.ToHeight, top: true);
            if (reversed) s.FromPoint = road; else s.ToPoint = road;
            // A top whose start pad its own cuts dig away (RoadEndRing.PadUnder, the final check's judge, on the
            // ring its road starts on here) is laid again with that pad kept off its own faces, as a Location's ground is
            // (StairLayout.KeptPad, read where the face is walked out, StairLayout.Face), once per stretch.
            if (s.Plan.Cuts.Count > 0 && t_keptPads != null && s.Stretch >= 0
                && (t_plainAfterPad == null || !t_plainAfterPad.Contains(s.Stretch)))
            {
                Func<Vector2, float> before = RoadNetworkGenerator.GroundBeforeRoads(world);
                float h = reversed ? s.FromHeight : s.ToHeight;
                var ring = new RoadEndRing(road, StairLayout.Bearing(Back(path, top, past - top, TravelReach), road), h);
                if (RoadEndRing.PadUnder(s.Plan, ring, true, (x, z) => before(new Vector2(x, z)), rules.EarthworkLimit, out string why) == null
                    && why.StartsWith(RoadEndRing.DugAway, StringComparison.Ordinal))
                {
                    if (!t_keptPads.ContainsKey(s.Stretch))
                    {
                        t_keptPads[s.Stretch] = new StairLayout.KeptPadArea(ring.Centre, ring.RoadsEnd, s.Plan.End.y);
                        DevBuild.Count(ref PadsKeptRelaid);
                        if (DevBuild.RoadsLog)
                            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(FormattableString.Invariant(
                                $"[BENCH] top pad at ({ring.Centre.x:F1}, {ring.Centre.y:F1}) {why}: stretch {s.Stretch} laid again with its pad kept off its own cuts"));
                        t_padRelay = true;
                    }
                    else
                    {
                        // Kept-pad shaped relay moved the top onto another dug-away pad: fail this lay so RoadStairRuns.Lay
                        // falls through to W7plain (plain layout with pad kept).
                        said.StretchIndex = s.Stretch;
                        return Fail("top pad " + why);
                    }
                }
            }
        }
        // Validate the road over the top for each ridge pair asked to cross by road (RoadOverRidgeTops): the two staircases must
        // actually leave more than a rest between them (else a short road stub, no better than meeting on the crest), and the road
        // between their top road ends must pass RoadOnto (grade cap, trench/ridge, water, start pad), else the pair falls back to
        // its met-on-the-crest lay (Passed).
        if (!t_padRelay && overTheTop.Count > 0)
        {
            Lazy<List<StairRun>> laidRuns = Runs(spans);
            float rest = StairLayout.RestFloorsOf(rules) * StairLayout.PieceRun;
            foreach (int pair in overTheTop)
            {
                RoadStairSpan? upSpan = spans.Find(s => s.Stretch == pair && !s.TopMet);
                RoadStairSpan? downSpan = spans.Find(s => s.Stretch == pair + 1 && !s.TopMet);
                if (upSpan == null || downSpan == null) continue;
                float minSq = float.PositiveInfinity;
                foreach (StairPiece u in upSpan.Plan.Pieces)
                {
                    if (!u.Walked) continue;
                    foreach (StairPiece d in downSpan.Plan.Pieces)
                    {
                        if (!d.Walked) continue;
                        float dx = u.Position.x - d.Position.x, dz = u.Position.z - d.Position.z;
                        float sq = dx * dx + dz * dz;
                        if (sq < minSq) minSq = sq;
                    }
                }
                if (minSq <= rest * rest)
                {
                    said.StretchIndex = pair;
                    return Fail("road over the ridge top: tops within a rest");
                }
                var topLine = new List<Vector2> { upSpan.ToPoint };
                for (int i = upSpan.ToIndex + 1; i < downSpan.FromIndex; i++) topLine.Add(path[i]);
                topLine.Add(downSpan.FromPoint);
                if (RoadOnto(upSpan.Plan, upSpan.ToPoint, upSpan.ToHeight, topLine, atTop: true, laidRuns, crossings, world, Ground, locations, rules, farHeight: downSpan.FromHeight) is string topRefused)
                {
                    said.StretchIndex = pair;
                    return Fail("road over the ridge top: " + topRefused);
                }
            }
        }
        // Whole or not at all, as the lay leaves them: each of its staircases read again by the planning ground owner, as each
        // was when laid, for a staircase edited after it was laid (the crest's floor carried onto the first over a ridge as the
        // second is laid, DownFromCrest and SnapOffCrest) stands where the road's final check reads it. What was added to it
        // since it was judged is judged too, as a top's finish is (AddedSinceJudgedFits): no crest floor, crest run or lowered
        // foot on another road or in water.
        foreach (RoadStairSpan s in spans)
        {
            if (s.Existing) continue;
            string? keptOut = KeptGroundRefusal(s, path, world, rules, locations);
            if (keptOut != null) SayKeptGround(s, keptOut, "read again whole");
            Refusal why = keptOut != null ? Refusal.ExcludedZone : Refusal.None;
            if (why == Refusal.None)
            {
                said.Why = Refusal.None;
                if (AddedSinceJudgedFits(s, path, world, rules, said)) continue;
                why = said.Why;
            }
            said.Stretch = (s.FromIndex, s.ToIndex);
            said.StretchIndex = s.Stretch;
            said.Why = why;
            return Fail("", why);
        }
        return spans;
    }

    /// <summary>Plans laid on the network this generation, by run, so a later road walking
    /// a run meets it at the heights it was laid at.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<StairRun, (StairPlan plan, StairKit kit)> s_laid = new();

    /// <summary>The layout each key gives once a road laid from it is accepted (<see cref="Laid"/>): the plan as that road edited
    /// it, and whether its search paid the foot's ledge price. A decision of the laid network, held here beside the runs, not in
    /// the layout cache (<see cref="PlanCache"/>), which only remembers what a key lays out and may forget it: every later road
    /// asking that key this generation is handed a copy of this (<see cref="PlanCache.TryGetValue"/>).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<PlanKey, (StairPlan Plan, bool Paid)> s_laidUnder = new();

    /// <summary>The plan a run was laid from, if laid this generation (tests).</summary>
    internal static StairPlan? LaidPlan(StairRun run) => s_laid.TryGetValue(run, out var laid) ? laid.plan : null;

    /// <summary>The plan and kit <paramref name="run"/> was laid from this generation (<see cref="s_laid"/>), whole
    /// (CheckpointCodec.WriteFields), for its island's checkpoint (IslandImage, beside the run: StairStructures.WriteIsland).</summary>
    internal static void WriteLaid(System.IO.BinaryWriter w, StairRun run)
    {
        bool laid = s_laid.TryGetValue(run, out var had);
        w.Write(laid);
        if (!laid) return;
        CheckpointCodec.WriteFields(w, had.plan);
        CheckpointCodec.WriteFields(w, had.kit);
    }

    /// <summary>A run's laid plan and kit read back (<see cref="WriteLaid"/>), or null where it was not laid this generation: read
    /// only. Its reader lays it again (<see cref="LaidAgain"/>) once the whole record it came in has read (StairStructures.ReadIsland),
    /// so a refusal later in the record leaves no plan behind.</summary>
    internal static (StairPlan plan, StairKit kit)? ReadLaid(System.IO.BinaryReader r)
    {
        if (!r.ReadBoolean()) return null;
        StairPlan plan = CheckpointCodec.ReadFields<StairPlan>(r) ?? throw new System.IO.InvalidDataException("a laid staircase with no plan");
        StairKit kit = CheckpointCodec.ReadFields<StairKit>(r) ?? throw new System.IO.InvalidDataException("a laid staircase with no kit");
        return (plan, kit);
    }

    /// <summary><paramref name="run"/> laid this generation again from the plan and kit read back for it (<see cref="ReadLaid"/>), so a
    /// later road walking it meets it at the heights it was laid at. Not <see cref="Laid"/>: nothing is counted again, and the
    /// layout its key gives is not committed (<see cref="LaidUnderNotKept"/>).</summary>
    internal static void LaidAgain(StairRun run, StairPlan plan, StairKit kit)
    {
        RoadNetworkGenerator.IslandNetworkChanged();
        s_laid[run] = (plan, kit);
    }

    /// <summary><paramref name="gone"/>, runs that left the network (StairStructures.ForgetOn: a drained or failed island's, the
    /// islands an island set builds again), no longer laid this generation, and the layouts their accepted roads committed
    /// (<see cref="s_laidUnder"/>, <see cref="LaidUnderBy"/>) no longer the layouts their keys give: a road asking such a key
    /// later this generation (a drained island built again from its start) lays it out afresh, as the first road did, instead of
    /// being handed the plan as a road that left the network edited it. Every read of a laid plan is by a run in the network,
    /// so nothing read them. With no hidden island the runs that go are a failed island's at the generation's end (its keys,
    /// positional on its own land, are not asked again) or a loaded network's (never laid this generation): nothing changes.</summary>
    internal static void ForgetLaid(IEnumerable<StairRun> gone)
    {
        var runs = new List<StairRun>(gone);
        foreach (PlanKey key in LaidUnderBy(runs)) s_laidUnder.TryRemove(key, out _);
        foreach (StairRun run in runs) s_laid.TryRemove(run, out _);
    }

    /// <summary>The keys whose layout (<see cref="s_laidUnder"/>) is the plan one of <paramref name="runs"/> was laid from
    /// (<see cref="s_laid"/>, the same plan by reference, as <see cref="Laid"/> committed it): what those runs' accepted roads
    /// decided their keys give (<see cref="ForgetLaid"/>, <see cref="LaidUnderNotKept"/>).</summary>
    private static List<PlanKey> LaidUnderBy(IEnumerable<StairRun> runs)
    {
        var plans = new List<StairPlan>();
        foreach (StairRun run in runs) if (s_laid.TryGetValue(run, out var laid)) plans.Add(laid.plan);
        var keys = new List<PlanKey>();
        if (plans.Count == 0) return keys;
        foreach (var kv in s_laidUnder) if (plans.Exists(p => ReferenceEquals(p, kv.Value.Plan))) keys.Add(kv.Key);
        return keys;
    }

#if ROADS_TESTS
    /// <summary>How many runs are laid this generation (tests: a refused image leaves none of its own).</summary>
    internal static int LaidCountForTests => s_laid.Count;
#endif

    /// <summary>
    /// The one store an island's checkpoint does not keep (IslandImage.LaidLayoutsNotKept): how many keys give
    /// the layout an accepted road of <paramref name="runs"/> was laid from (<see cref="s_laidUnder"/>, committed by
    /// <see cref="Laid"/>: <see cref="LaidUnderBy"/>, the entries whose plan is one of these runs' laid plans). A
    /// <see cref="PlanKey"/> holds what its layout was read on (ground, bodies, the road's end ring, the generation), so after a
    /// resume a later road of the island asking such a key lays it out again instead of being handed the edited plan: there, and
    /// only there, a resumed island may differ from one built without a stop. The entries
    /// are not kept, never stale: a drained attempt's go with its runs (<see cref="ForgetLaid"/>), so the island's next attempt
    /// in the same session lays such a key out afresh too, as one built without a stop did. A key made island-stable would
    /// change this count and <see cref="WriteLaid"/>/<see cref="ReadLaid"/> only.
    /// </summary>
    internal static int LaidUnderNotKept(IEnumerable<StairRun> runs) => LaidUnderBy(runs).Count;

    /// <summary>What <see cref="Laid"/> would change for some runs, as it stood before they were laid (<see cref="BeforeLaying"/>),
    /// to put back (<see cref="Unlay"/>).</summary>
    internal sealed class Laying
    {
        internal readonly List<StairRun> Runs = new();
        internal readonly List<(PlanKey key, (StairPlan Plan, bool Paid)? was)> Under = new();
    }

    /// <summary>The laid record for <paramref name="laying"/> (each run and the plan it is laid from) as it stands now.</summary>
    internal static Laying BeforeLaying(IEnumerable<(StairRun run, StairPlan plan)> laying)
    {
        var before = new Laying();
        foreach (var (run, plan) in laying)
        {
            before.Runs.Add(run);
            if (s_plans.KeyOf(plan) is PlanKey key)
                before.Under.Add((key, s_laidUnder.TryGetValue(key, out var was) ? was : null));
        }
        return before;
    }

    /// <summary>Runs laid since <see cref="BeforeLaying"/> taken back: no longer laid this generation, and each key's layout the one
    /// it gave before (a manual road refused after its staircases were laid, RoadNetworkGenerator.AppendManualRoad).</summary>
    internal static void Unlay(Laying before)
    {
        foreach (StairRun run in before.Runs) s_laid.TryRemove(run, out _);
        for (int i = before.Under.Count - 1; i >= 0; i--)
        {
            var (key, was) = before.Under[i];
            if (was is { } had) s_laidUnder[key] = had;
            else s_laidUnder.TryRemove(key, out _);
        }
        RoadNetworkGenerator.IslandNetworkChanged();
    }

    /// <summary>
    /// Layouts made this generation, by ends and kit, each kept as laid out: a road is handed a copy, from the cache
    /// (<see cref="TryGetValue"/>) or of the layout it has just made (the indexer stores a copy and leaves the road its
    /// own), and whatever the road edits on it (a span cutting a flight back, a foot dropped into a shared floor, a crest's
    /// floor, a top carried out, a foot lowered) stays on that copy until the road is accepted, when <see cref="Laid"/>
    /// commits it as its key's layout (s_laidUnder, the laid network's; this cache may forget it). Edited in place, a refused road left its edits for its own retry and every later road
    /// over the same cells.
    /// </summary>
    private sealed class PlanCache
    {
        private readonly GenerationCache<PlanKey, (StairPlan Plan, bool Paid)> m_plans = new("plans", 0, CacheEviction.None, 2500);
        /// <summary>The key each plan handed out was cached under, and the generation it belongs to.</summary>
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<StairPlan, Handed> m_handed = new();
        private int m_generation;
        /// <summary>Whether the layout cached under a key paid the foot's ledge price (Lay's tie-break).</summary>
        /// <summary>StairLayout.LedgePrices when this thread last missed the cache, before it laid out the plan it caches next.</summary>
        [ThreadStatic] private static int t_pricesBefore;

        private sealed class Handed
        {
            public readonly PlanKey Key;
            public readonly int Generation;
            public readonly bool Paid;
            public Handed(PlanKey key, int generation, bool paid) { Key = key; Generation = generation; Paid = paid; }
        }

        public bool TryGetValue(PlanKey key, out StairPlan plan)
        {
            // A key an accepted road was laid from gives that road's plan (s_laidUnder), whatever this cache still holds.
            if (!s_laidUnder.TryGetValue(key, out var kept) && !m_plans.TryGet(key, out kept))
            {
                // Laid for the same call among bodies the same where its search read them: handed out as
                // if laid now (stored under this key, as its own search would have stored it).
                if (m_among.Find(key, out StairPlan? same, out bool samePaid)) { plan = Store(key, same!, samePaid, among: false); return true; }
                t_pricesBefore = StairLayout.LedgePrices;
                plan = null!;
                return false;
            }
            plan = kept.Plan.Copy();
            m_handed.Add(plan, new Handed(key, m_generation, kept.Paid));
            return true;
        }

        /// <summary>Caches a copy of <paramref name="value"/>; the road keeps <paramref name="value"/> itself.</summary>
        public StairPlan this[PlanKey key]
        {
            set => Store(key, value, StairLayout.LedgePrices != t_pricesBefore);
        }

        /// <summary>As the indexer, for a layout laid on another thread (<see cref="LayoutsAhead"/>), which says whether its
        /// search <paramref name="paid"/> the foot's ledge price. Returns <paramref name="value"/>. <paramref name="among"/>: kept
        /// too by the bodies its search read (<see cref="LayOut"/>'s <see cref="StairKeepOut.Reading"/>), for the same call among
        /// others (<see cref="AmongBodies{T}"/>).</summary>
        public StairPlan Store(PlanKey key, StairPlan value, bool paid, bool among = true)
        {
            StairPlan copy = value.Copy();
            m_plans.Set(key, (copy, paid));
            m_handed.Add(value, new Handed(key, m_generation, paid));
            if (s_read.TryGetValue(value, out StairKeepOut.ReadBox? read))
            {
                if (key.SkipRelaxed) s_read.Add(copy, read);
                if (among) m_among.Add(key, read, value, paid);
            }
            return value;
        }

        /// <summary>The layout cached under <paramref name="key"/> as its search gave it (a copy, not handed out), or null.</summary>
        public PlainLaid? Plain(PlanKey key)
        {
            if (!m_plans.TryGet(key, out var kept) || kept.Plan.FromUntrusted) return null;
            bool read = s_read.TryGetValue(kept.Plan, out StairKeepOut.ReadBox? box);
            if (key.KeepOut != null && !read) return null;
            return new PlainLaid(kept.Plan.Copy(), kept.Paid, box);
        }

        /// <summary>Whether a layout is cached under <paramref name="key"/>, or would be handed out for it (nothing handed out).</summary>
        public bool Has(PlanKey key) => s_laidUnder.ContainsKey(key) || m_plans.Contains(key) || m_among.Has(key);

        /// <summary>The layouts laid this generation, by their calls but the bodies they kept out of.</summary>
        private readonly AmongBodies<PlanKey> m_among = new();
        private readonly AmongBodies<RowLay> m_rowsAmong = new();
        private readonly AmongBodies<LocationLay> m_locationLaysAmong = new();

        /// <summary>Layouts found again among other bodies this generation (<see cref="AmongBodies{T}"/>): road staircases, laid
        /// on from a row, approach legs. Measuring only.</summary>
        public (int plans, int rows, int locations) FoundAmongBodies => (m_among.Found, m_rowsAmong.Found, m_locationLaysAmong.Found);

        /// <summary>An accepted road's plan, as it edited it, becomes the layout its key gives: the laid network's
        /// (<see cref="s_laidUnder"/>), not this cache's, so forgetting a cached layout never forgets the road's edits.</summary>
        public void Commit(StairPlan plan)
        {
            if (m_handed.TryGetValue(plan, out Handed? h) && h.Generation == m_generation) s_laidUnder[h.Key] = (plan, h.Paid);
        }

        /// <summary>The key <see cref="Commit"/> would make <paramref name="plan"/> the layout of, if any.</summary>
        public PlanKey? KeyOf(StairPlan plan) =>
            m_handed.TryGetValue(plan, out Handed? h) && h.Generation == m_generation ? h.Key : null;

        /// <summary>
        /// Each staircase end's carry decided this generation (<see cref="CarryEnd"/>): a layout handed out again on a retry or
        /// replan comes back to the same end with the same road, and would ask <see cref="RoadOnto"/>'s owners the same
        /// question again. Kept beside the layouts, keyed by what the decision reads
        /// (<see cref="CarryKey"/>), and forgotten with them.
        /// </summary>
        private readonly GenerationCache<CarryKey, CarryDecision> m_carries = new("carries", 0, CacheEviction.None, 250);

        public bool TryGetCarry(CarryKey key, out CarryDecision decision) => m_carries.TryGet(key, out decision!);

        public void Carried(CarryKey key, CarryDecision decision) => m_carries.Set(key, decision);

        /// <summary>Layouts laid straight on from a row already laid (<see cref="FromRow"/>), by the call that lays them
        /// (<see cref="RowLay"/>).</summary>
        private readonly GenerationCache<RowLay, StairPlan> m_rows = new("rows", 0, CacheEviction.None, 2500);

        /// <summary>
        /// The layout <paramref name="lay"/> makes, handed out as a copy as <see cref="TryGetValue"/> hands one out: laid once
        /// a generation, a copy of it kept as laid out, and the road given the layout itself or a copy of the one kept. Never
        /// committed as its road edited it (<see cref="Commit"/>): what its road adds to it (a valley's shared floor, a second
        /// floor on) is added again to each copy, as it was to each layout laid afresh. The foot's ledge price is not noted for
        /// <see cref="Lay"/>'s tie-break from these, as it never was.
        /// </summary>
        public StairPlan Laid(RowLay lay) => Laid(m_rows, m_rowsAmong, lay, lay.Lay);

        /// <summary>How many layouts laid on from a row are kept (tests).</summary>
        public int Rows => m_rows.Count;

        /// <summary>The legs of the ways onto placed locations' landings (<see cref="FromLocation"/>), by the call that lays them
        /// (<see cref="LocationLay"/>).</summary>
        private readonly GenerationCache<LocationLay, StairPlan> m_locationLays = new("legs", 0, CacheEviction.None, 2500);

        /// <summary>Whether <paramref name="lay"/> is already cached (exact or among unchanged bodies).</summary>
        public bool HasLocation(LocationLay lay) =>
            m_locationLays.TryGet(lay, out _) || m_locationLaysAmong.Find(lay, out _, out _);

        /// <summary>The layout <paramref name="lay"/> makes, handed out as one laid on from a row is (<see cref="Laid(RowLay)"/>):
        /// its approach edits its own copy (finished over its ledge, stopped at the lip, a floor out onto the location).</summary>
        public StairPlan Laid(LocationLay lay, StretchAnswers? answers)
        {
            if (m_locationLays.TryGet(lay, out StairPlan? cached)) return cached.Copy();
            if (m_locationLaysAmong.Find(lay, out StairPlan? same, out _))
            {
                m_locationLays.Set(lay, same!.Copy());
                return same;
            }
            if (LayoutsAhead.TakeLocation(lay, out StairPlan? aheadPlan, out StairKeepOut.ReadBox? aheadRead, out bool aheadTurned) && aheadPlan != null && aheadRead != null)
                return Keep(aheadPlan, aheadRead, aheadTurned);
            int turned = StairLayout.EndsTurnedAway;
            StairPlan plan = StairKeepOut.Reading(() => lay.Lay(answers?.On(lay.Bounds.Ground, lay.Generation)), out StairKeepOut.ReadBox read);
            return Keep(plan, read, turned != StairLayout.EndsTurnedAway);

            StairPlan Keep(StairPlan laid, StairKeepOut.ReadBox among, bool endTurned)
            {
                KeepAs(lay);
                // A climb whose held end turned nothing away: the same search as with its end not held (searched the other way, the
                // hold is its root's, StairLayout.BuildOnce).
                if (lay.Leaving.HasValue && !laid.Reversed && !endTurned) KeepAs(lay.EndNotHeld());
                return laid;
                void KeepAs(LocationLay call)
                {
                    m_locationLays.Set(call, laid.Copy());
                    m_locationLaysAmong.Add(call, among, laid, false);
                }
            }
        }

        /// <summary>The bodies of <paramref name="boxes"/>, one set for the same boxes this generation: a layout kept out of a leg laid
        /// again the same is the same call.</summary>
        public StairKeepOut Bodies(List<StairKeepOut.Box> boxes) => m_bodies.GetOrAdd(new BoxesKey(boxes), _ => new StairKeepOut(boxes));
        private readonly System.Collections.Concurrent.ConcurrentDictionary<BoxesKey, StairKeepOut> m_bodies = new();

        /// <summary>Boxes compared bit for bit, in order.</summary>
        private readonly struct BoxesKey : IEquatable<BoxesKey>
        {
            private readonly int[] m_bits;
            private readonly int m_hash;
            public BoxesKey(List<StairKeepOut.Box> boxes)
            {
                var bits = new List<int>(boxes.Count * 10);
                void Add(float v) => bits.Add(TerrainFingerprint.Bits(v));
                foreach (StairKeepOut.Box b in boxes)
                {
                    Add(b.Centre.x); Add(b.Centre.y); Add(b.U.x); Add(b.U.y); Add(b.HalfU); Add(b.HalfV); Add(b.Low); Add(b.High);
                    bits.Add((int)b.Kind); bits.Add((int)b.From);
                }
                m_bits = bits.ToArray();
                int h = m_bits.Length;
                foreach (int bit in m_bits) unchecked { h = h * 31 + bit; }
                m_hash = h;
            }
            public bool Equals(BoxesKey o) => m_hash == o.m_hash && m_bits.SequenceEqual(o.m_bits);
            public override bool Equals(object? obj) => obj is BoxesKey o && Equals(o);
            public override int GetHashCode() => m_hash;
        }

        /// <summary>How many approach legs are kept (tests).</summary>
        public int LocationLays => m_locationLays.Count;

        private static StairPlan Laid<T>(GenerationCache<T, StairPlan> kept, AmongBodies<T> among, T lay,
            Func<StairPlan> make) where T : class, AmongBodies<T>.IKey
        {
            if (kept.TryGet(lay, out StairPlan? cached)) return cached.Copy();
            // Laid for the same call among bodies the same where its search read them, as if laid now.
            if (among.Find(lay, out StairPlan? same, out _))
            {
                kept.Set(lay, same!.Copy());
                return same;
            }
            StairPlan plan = StairKeepOut.Reading(make, out StairKeepOut.ReadBox read);
            kept.Set(lay, plan.Copy());
            among.Add(lay, read, plan, false);
            return plan;
        }

        public void Clear()
        {
            m_plans.Clear();
            m_carries.Clear();
            m_rows.Clear();
            m_locationLays.Clear();
            m_among.Clear();
            m_rowsAmong.Clear();
            m_locationLaysAmong.Clear();
            m_bodies.Clear();
            System.Threading.Interlocked.Increment(ref m_generation);
        }
    }

    /// <summary>The one comparison of the bodies a layout's walk keeps out of, for every layout's key (a road staircase, one laid on
    /// from a row, a deck flight, an approach leg; searched up or down): <paramref name="exact"/>, the same parts
    /// (StairKeepOut.PartsKey: the same sets, whichever object holds them); otherwise both with bodies, or both without
    /// (<see cref="AmongBodies{T}"/> then matches where its search read them).</summary>
    private static bool SameBodies(StairKeepOut? a, StairKeepOut? b, bool exact) =>
        exact || a == null || b == null
            ? string.Equals(StairKeepOut.PartsKeyOf(a), StairKeepOut.PartsKeyOf(b), StringComparison.Ordinal)
            : true;

    /// <summary>
    /// The layouts laid this generation by the call that laid them but for the bodies their walk kept out
    /// of, each with those bodies and where its search read them (StairKeepOut.Reading: the box round every walking box it asked
    /// about). A call asked again among other bodies, the same where that search read them (StairKeepOut.SameWhereRead: the same
    /// sets reach into it, in order), is handed the layout laid, as its own search would lay it again: a structure or staircase
    /// laid on the island away from where a search went no longer lays it again. Kept as laid, never as a road edited it.
    /// </summary>
    private sealed class AmongBodies<T> where T : class, AmongBodies<T>.IKey
    {
        /// <summary>A layout's call: <see cref="SameButBodies"/> it and another but the bodies (its hash leaves them out), and the
        /// bodies it keeps out of (<see cref="Bodies"/>), or null where it is compared only as it is.</summary>
        internal interface IKey
        {
            bool SameButBodies(T other);
            StairKeepOut? Bodies { get; }
        }

        private sealed class ButBodies : IEqualityComparer<T>
        {
            public bool Equals(T? a, T? b) => ReferenceEquals(a, b) || a != null && b != null && a.SameButBodies(b);
            public int GetHashCode(T key) => key.GetHashCode();
        }

        private sealed class Laid
        {
            public readonly StairKeepOut Bodies;
            public readonly StairKeepOut.ReadBox Read;
            public readonly StairPlan Plan;
            public readonly bool Paid;
            public Laid(StairKeepOut bodies, StairKeepOut.ReadBox read, StairPlan plan, bool paid) { Bodies = bodies; Read = read; Plan = plan; Paid = paid; }
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<T, List<Laid>> m_laid = new(new ButBodies());
        private int m_found;

        /// <summary>Layouts handed out again among other bodies this generation (measuring only).</summary>
        public int Found => m_found;

        /// <summary>Keeps a copy of <paramref name="plan"/>, laid for <paramref name="key"/> with its search reading <paramref name="read"/>.</summary>
        public void Add(T key, StairKeepOut.ReadBox read, StairPlan plan, bool paid)
        {
            if (key.Bodies is not StairKeepOut bodies) return;
            List<Laid> list = m_laid.GetOrAdd(key, _ => new List<Laid>());
            var laid = new Laid(bodies, read, plan.Copy(), paid);
            lock (list) list.Add(laid);
        }

        /// <summary>A copy of the layout laid for <paramref name="key"/>'s call among bodies the same where its search read them,
        /// and whether its search paid the foot's ledge price; false where none was.</summary>
        public bool Find(T key, out StairPlan? plan, out bool paid)
        {
            Laid? laid = Match(key);
            plan = laid?.Plan.Copy();
            paid = laid?.Paid ?? false;
            if (laid == null) return false;
            DevBuild.Count(ref m_found);
            return true;
        }

        /// <summary>Whether <see cref="Find"/> finds one (nothing handed out).</summary>
        public bool Has(T key) => Match(key) != null;

        private Laid? Match(T key)
        {
            if (key.Bodies is not StairKeepOut bodies || !m_laid.TryGetValue(key, out List<Laid>? list)) return null;
            lock (list)
                foreach (Laid laid in list)
                    if (StairKeepOut.SameWhereRead(laid.Bodies, bodies, laid.Read)) return laid;
            return null;
        }

        public void Clear()
        {
            m_laid.Clear();
            m_found = 0;
        }
    }

    /// <summary>Where each layout <see cref="LayOut"/> laid this generation read bodies (StairKeepOut.Reading),
    /// by the layout as it was handed back, on whichever thread laid it (a layout laid ahead too).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StairPlan, StairKeepOut.ReadBox> s_read = new();

    /// <summary>
    /// A road staircase laid straight on from a row already laid, through the layouts made this generation
    /// (<see cref="PlanCache"/>), as every other road staircase is laid through them (<see cref="Plan"/>): up from it (a valley's
    /// second off the shared floor, the span across a valley: <see cref="SpanTheValley"/>), or searched down from it (the
    /// second over a ridge, from the first's top stair or off the crest's floor: <see cref="SnapOffCrest"/>). A road's
    /// staircases are laid again on every trial of an approach (RoadNetworkGenerator.PlanFromPath), retry and replan: laid
    /// afresh each time, one island's 150 trials of the whole road laid 1292 such layouts up and 1904 down (23 s).
    /// </summary>
    private static StairPlan FromRow(RowLay lay) => s_plans.Laid(lay);
    /// <summary>A deck flight's search allowance: the held share of a road staircase's (<see cref="HeldShare"/>, as a valley's
    /// second is laid on), of the allowance in the record its search runs with
    /// (<see cref="RoadRules.StairLegExpansions"/>, <see cref="RoadRules.StairTotalExpansions"/>, <see cref="RoadRules.StairStall"/>).</summary>
    private static int FlightLegs(RoadRules rules) => rules.StairLegExpansions / rules.HeldShare;
    private static int FlightTotal(RoadRules rules) => rules.StairTotalExpansions / rules.HeldShare;
    private static int FlightStall(RoadRules rules) => rules.StairStall / rules.HeldShare;

    /// <summary>StructureEnds.Flight: the one flight off a viaduct's deck, down to the road
    /// below it or up to the road above it (<paramref name="climbs"/>, the direction a parameter:
    /// up and down read the same numbers and checks), from the deck's end <paramref name="row"/> to <paramref name="roadEnd"/> on the
    /// road (<see cref="RowLay"/>, as a road's flight laid on from a row: the second over a ridge searched down from the first's top,
    /// a valley's second climbed off the shared floor), the deck's width (BridgeLayout.EndStairsWidth) whatever this generation's
    /// staircases are, on the one allowance (FlightLegs, FlightTotal, FlightStall), through the layouts made this generation (a
    /// road's ends are met on every trial). Its deck end is straight off the row either way: down, the first stair carries straight
    /// on off the deck's edge a rise lower, its top tread the deck's surface (StairLayout.BuildDown); up, its first piece's back edge
    /// on the row's far edge at the deck's surface, the flight's whole width on the deck's edge (StairLayout.Build's after, under
    /// StairLayout.StraightOffTheRow). Its road end is laid as a road staircase's end of its kind: a foot down (sunk, the foot's
    /// rule and swing remedy, RowLay.Lay's Downward), a top up (TopLandings floors, none where a top meets a row: StairLayout.Build).
    /// A climb laid up to the row (StairLayout.Build's after) arrives only near it, turned off it, so a flight down is searched
    /// down from the row.</summary>
    /// <remarks>Its walk kept out of <paramref name="keepOut"/>'s bodies as it is searched (StairLayout.KeptOut).
    /// Its buried rows shaped in rather than refused (StairLayout.CutFlight, set where it
    /// is laid). <paramref name="facing"/>, the road's heading at its road end (<see cref="RoadTravel"/>: arriving at a foot, leaving
    /// a top), held as the call's <see cref="RowLay.Leaving"/>, then laid free where that does not reach (RowLay.Lay's Faced).</remarks>
    internal static StairPlan DeckFlight(StairContinuation row, Vector2 roadEnd, bool climbs, StairKit kit, WorldGenerator world,
        RoadRules rules, StairKeepOut? keepOut = null, float? facing = null, RoadClearance? roadClear = null) =>
        DeckFlight(DeckFlightLay(row, roadEnd, climbs, kit, world, rules, keepOut, facing, roadClear));

    private static RowLay DeckFlightLay(StairContinuation row, Vector2 roadEnd, bool climbs, StairKit kit, WorldGenerator world,
        RoadRules rules, StairKeepOut? keepOut, float? facing, RoadClearance? roadClear) =>
        new(!climbs, row, roadEnd, kit, world, BridgeLayout.EndStairsWidth, FlightLegs(rules), FlightTotal(rules), FlightStall(rules),
            facing, null, TopLandings, sunkFoot: true, StairCover.RoadStaircase, relayPads: false,
            GroundGeneration, StairLayout.UnpricedLedge, rules.EndGuardReach, straightOff: true, cut: true, deck: true, keepOut: keepOut,
            restFloors: StairLayout.RestFloorsOf(rules), roadClear: roadClear);

    private static StairPlan DeckFlight(RowLay lay)
    {
        // Search counters (log only): a deck flight's searches.
        DevBuild.Note(ref StairLayout.SearchCause, "flight");
        return FromRow(lay);
    }

    private readonly struct RowStairsRefusedKey : IEquatable<RowStairsRefusedKey>
    {
        public readonly RowLay Lay;
        public readonly int EdgeX, EdgeY, UpX, UpY, Height;
        public readonly object? PlanningStamp;
        public readonly int Hash;

        public RowStairsRefusedKey(RowLay lay, StructureEnds.End deckEnd, object? planningStamp)
        {
            Lay = lay;
            EdgeX = TerrainFingerprint.Bits(deckEnd.Edge.x);
            EdgeY = TerrainFingerprint.Bits(deckEnd.Edge.y);
            UpX = TerrainFingerprint.Bits(deckEnd.Up.x);
            UpY = TerrainFingerprint.Bits(deckEnd.Up.y);
            Height = TerrainFingerprint.Bits(deckEnd.Height);
            PlanningStamp = planningStamp;
            unchecked
            {
                int h = lay.GetHashCode();
                h = h * 31 + EdgeX;
                h = h * 31 + EdgeY;
                h = h * 31 + UpX;
                h = h * 31 + UpY;
                h = h * 31 + Height;
                h = h * 31 + (planningStamp != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(planningStamp) : 0);
                Hash = h;
            }
        }

        public bool Equals(RowStairsRefusedKey o) =>
            Hash == o.Hash && EdgeX == o.EdgeX && EdgeY == o.EdgeY && UpX == o.UpX && UpY == o.UpY && Height == o.Height
            && ReferenceEquals(PlanningStamp, o.PlanningStamp) && Lay.Equals(o.Lay);
        public override bool Equals(object? obj) => obj is RowStairsRefusedKey o && Equals(o);
        public override int GetHashCode() => Hash;
    }

    /// <summary>Cached <see cref="StructureEnds.RowStairsRefused"/> verdict per generation keyed by the exact
    /// <see cref="RowLay"/>, deck end, rules, and planning stamp (empty string marks pass; cleared in <see cref="ResetCache"/>).</summary>
    private static readonly GenerationCache<RowStairsRefusedKey, string> s_rowStairsRefused = new("rowStairsRefused", 2048, CacheEviction.ClearAll, 1000);

    private static string? RowStairsRefusedCached(RowLay lay, StructureEnds.End deckEnd, StairPlan off, bool climbs,
        StairKit kit, WorldGenerator world, StairKeepOut? bodies, RoadRules rules)
    {
        if (!RoadSpatialGrid.RemembersPlans || RoadLocationProtection.LineRead.IsReading)
            return StructureEnds.RowStairsRefused(deckEnd, off, climbs, kit, world, bodies, rules);
        s_rowStairsRefused.Enter(0, roadRules: rules);
        var key = new RowStairsRefusedKey(lay, deckEnd, NetworkCutoff.PlanningStamp);
        if (s_rowStairsRefused.TryGet(key, out string? cached))
            return cached.Length == 0 ? null : cached;
        string? refused = StructureEnds.RowStairsRefused(deckEnd, off, climbs, kit, world, bodies, rules);
        s_rowStairsRefused.Set(key, refused ?? "");
        return refused;
    }

    /// <summary>How many layouts laid on from a row this generation are kept (tests).</summary>
    internal static int RowLaysKept => s_plans.Rows;

    /// <summary>
    /// One layout laid on from a row (<see cref="FromRow"/>), and its key in <see cref="PlanCache"/>: the call itself, every
    /// argument <see cref="Lay"/> passes to <see cref="StairLayout.Build"/> or <see cref="StairLayout.BuildDown"/>, held here and
    /// compared bit for bit, and what else the layout reads as it stands when the call is made: the ground (this world's
    /// planning lattice, <see cref="GroundAt"/>, at its <see cref="GroundGeneration"/>), the ledge price setting
    /// (StairLayout.UnpricedLedge) and the end guard's reach (StairLayout.EndGuardReach). The settings a generation keeps
    /// (the kits, the caps) are the cache's own lifetime: it is cleared with each generation (<see cref="ResetCache"/>).
    /// </summary>
    internal sealed class RowLay : IEquatable<RowLay>, AmongBodies<RowLay>.IKey
    {
        public readonly bool Down;
        public readonly StairContinuation Row;
        public readonly Vector2 To;
        public readonly StairKit Kit;
        public readonly WorldGenerator World;
        public readonly float Width;
        public readonly int Legs, Total, Stall;
        /// <summary>Climbed up from the row: the road's heading leaving its top. Searched down from it (a deck flight, or the second over a ridge,
        /// as StairLayout.FootStep holds it): the road's heading arriving at its foot (StairLayout.BuildDown's footFacing).</summary>
        public readonly float? Leaving;
        public readonly Vector2[]? Corridor;
        public readonly int TopLandings;
        public readonly bool SunkFoot;
        public readonly float MaxBuried;
        public readonly bool RelayPads;
        public readonly int Ground;
        public readonly bool UnpricedLedge;
        public readonly float EndGuardReach;
        /// <summary>The flags of a flight off a viaduct's deck it was asked under (StairLayout.StraightOffTheRow, CutFlight), part of the key and set again where it is laid.</summary>
        /// <see cref="Deck"/>: it is a flight off a structure's deck (DeckFlight, up or down: StructureEnds.Flight's), laid under
        /// StairLayout.OffADeck.
        public readonly bool StraightOff, Cut, Deck;
        /// <summary>The structure bodies the flight's walk keeps out of, set again where it is laid
        /// (StairLayout.KeptOut); the same structures and staircases give one (StairKeepOut.ForFlight), compared as the same.</summary>
        public readonly StairKeepOut? KeepOut;
        public readonly int RestFloors;
        /// <summary>Height-aware road-headroom keep-out for a deck-row staircase (<see cref="RoadClearance"/>): keeps the layout
        /// search clear of the road past its foot and existing network roads where player headroom would be violated while letting
        /// high flights pass over roads with full headroom.</summary>
        public readonly RoadClearance? RoadClear;
        private readonly int m_hash;

        internal RowLay(bool down, StairContinuation row, Vector2 to, StairKit kit, WorldGenerator world, float width, int legs, int total,
            int stall, float? leaving, IReadOnlyList<Vector2>? corridor, int topLandings, bool sunkFoot, float maxBuried, bool relayPads,
            int ground, bool unpricedLedge, float endGuardReach, bool straightOff = false, bool cut = false, bool deck = false, StairKeepOut? keepOut = null,
            int? restFloors = null, RoadClearance? roadClear = null)
        {
            (Down, Row, To, Kit, World, Width, Legs, Total, Stall, Leaving) = (down, row, to, kit, world, width, legs, total, stall, leaving);
            Corridor = corridor?.ToArray();
            (TopLandings, SunkFoot, MaxBuried, RelayPads, Ground, UnpricedLedge, EndGuardReach) =
                (topLandings, sunkFoot, maxBuried, relayPads, ground, unpricedLedge, endGuardReach);
            (StraightOff, Cut, Deck, KeepOut, RoadClear) = (straightOff, cut, deck, keepOut, roadClear);
            RestFloors = restFloors ?? StairLayout.RestFloors;
            unchecked
            {
                int h = Bits(To.x) * 31 + Bits(To.y);
                h = (h * 31 + Bits(Row.Edge.x)) * 31 + Bits(Row.Edge.y);
                h = (h * 31 + Bits(Row.Height)) * 31 + (Corridor?.Length ?? -1);
                m_hash = h * 2 + (Down ? 1 : 0);
                m_hash = m_hash * 8 + (Deck ? 4 : 0) + (StraightOff ? 2 : 0) + (Cut ? 1 : 0);
                if (RoadClear != null) m_hash = m_hash * 31 + RoadClear.GetHashCode();
            }
        }

        /// <summary>Up from <paramref name="row"/> to <paramref name="to"/> (StairLayout.Build's after) on a held share of the
        /// allowance, as LayOnce lays a valley's second. <paramref name="topFacing"/>, the road's heading leaving its top
        /// (<see cref="TopFacing"/>), held as <see cref="Leaving"/> as a deck flight up's is, then laid free where that does not
        /// reach (<see cref="Lay"/>'s Faced), the mirror of <see cref="DownFrom"/>'s foot.</summary>
        public static RowLay Up(StairContinuation row, Vector2 to, StairKit kit, WorldGenerator world, float? topFacing, IReadOnlyList<Vector2>? corridor, RoadRules rules) =>
            new(false, row, to, kit, world, RoadStairRuns.Width, rules.StairLegExpansions / rules.HeldShare, rules.StairTotalExpansions / rules.HeldShare, rules.StairStall / rules.HeldShare,
                topFacing, corridor, RoadStairRuns.TopLandings, sunkFoot: true, StairCover.RoadStaircase, relayPads: false,
                GroundGeneration, StairLayout.UnpricedLedge, rules.EndGuardReach, cut: Shapes,
                keepOut: StairKeepOut.ForRoadStairs(world, out _, corridor, RoadStairRuns.Width, row.Edge, to, rules), restFloors: StairLayout.RestFloorsOf(rules));

        /// <summary>Searched down from <paramref name="row"/> to <paramref name="to"/> (StairLayout.BuildDown) on the whole
        /// allowance, as LayOnce lays the second over a ridge. <paramref name="footFacing"/>, the road's heading arriving
        /// at its foot (<see cref="FootFacing"/>), held as <see cref="Leaving"/> as a deck flight down's is, then laid free where that
        /// does not reach (<see cref="Lay"/>'s Faced).</summary>
        public static RowLay DownFrom(StairContinuation row, Vector2 to, StairKit kit, WorldGenerator world, IReadOnlyList<Vector2>? corridor, RoadRules rules, float? footFacing = null) =>
            new(true, row, to, kit, world, RoadStairRuns.Width, rules.StairLegExpansions, rules.StairTotalExpansions, rules.StairStall,
                footFacing, corridor, 0, sunkFoot: true, StairCover.RoadStaircase, relayPads: true,
                GroundGeneration, StairLayout.UnpricedLedge, rules.EndGuardReach, cut: Shapes,
                keepOut: StairKeepOut.ForRoadStairs(world, out _, corridor, RoadStairRuns.Width, row.Edge, to, rules), restFloors: StairLayout.RestFloorsOf(rules));

        /// <summary>The layout itself, from this call's arguments alone.</summary>
        public StairPlan Lay()
        {
            WorldGenerator world = World;
            float Planning(float x, float z) => GroundAt(x, z, world);
            // Searched down, the stair sunk below the foot it finishes at stands where the finished layout's walked line may
            // (WalkedPieceBlocked, the one rule Blocked reads after): a crest's flight that came in turned off its road laid it
            // in the sea past the foot, refused after the search, where a dry way down was there to be found.
            GroundScratch dryScratch = FreshVertexReader(world);
            bool Dry(Vector2 p) => WalkedPointClear(p, world, dryScratch);
            List<Vector2>? corridor = Corridor == null ? null : new List<Vector2>(Corridor);
            // The flags this call was made under, on whichever thread lays it (a layout laid ahead is laid on another).
            bool straight = StairLayout.StraightOffTheRow, cut = StairLayout.CutFlight, deck = StairLayout.OffADeck;
            StairKeepOut? kept = StairLayout.KeptOut;
            Func<Vector2, bool>? laneKeep = StairLayout.LaneKeep;
            Func<Vector2, float, float, float, bool>? roadKeep = StairLayout.RoadKeep;
            StairLayout.KeptOut = KeepOut;
            StairLayout.OffADeck = Deck;
            StairLayout.StraightOffTheRow = StraightOff;
            StairLayout.CutFlight = Cut;
            if (RoadClear != null)
            {
                StairLayout.LaneKeep = Dry;
                StairLayout.RoadKeep = RoadClear.Clear;
            }
            try
            {
                StairPlan DownOnce(float? facing, bool holdSwing) =>
                    StairLayout.BuildDown(Row, To, Planning, Width, Kit, Legs, Total, Stall, MaxBuried, SunkFoot, corridor, sunkAllowed: Dry, footFacing: facing, holdSwing: holdSwing, restFloors: RestFloors);
                // Climbed on from the row (StairLayout.Build's after): its top is held to the road's heading leaving it as a road
                // staircase's is (Build's topFacing, the mirror of BuildDown's footFacing), a deck flight's and a valley's second's
                // alike.
                StairPlan UpOnce(float? facing) =>
                    StairLayout.Build(Row.Edge, To, Planning, Width, Kit, Legs, null, null, corridor, Total, Stall, TopLandings, SunkFoot,
                        MaxBuried, after: Row, relayPads: RelayPads, topFacing: facing, restFloors: RestFloors);
                // The one facing rule of every flight laid on from a row, down or up (the direction is the layout asked for): its
                // road end laid as a road staircase's is (LayOnce): held to the road's heading there first (Leaving: arriving at a
                // foot, leaving a top), then laid any way where nothing held reaches (FeetFacedFreely). The facing the layout was
                // laid under comes back with it.
                (StairPlan flight, float? facing) Faced(Func<float?, StairPlan> lay)
                {
                    StairPlan held = lay(Leaving);
                    if (held.Reached || !Leaving.HasValue) return (held, Leaving);
                    return (lay(null), null);
                }
                // A flight whose foot swings (SwingsAtItsFoot) laid once more, held to none, kept only where that reaches.
                StairPlan Downward()
                {
                    var (flight, facing) = Faced(f => DownOnce(f, false));
                    // The one remedy (Unswung): laid again under its facing, the swing refused in its search, kept where it reaches.
                    // No own-heading step: a flight off a deck never had one (its only relay was the held one), and laid facing
                    // none it already is, by Faced, where nothing facing the road reaches.
                    return flight.Foot is Vector3 end
                        ? Unswung(flight, new Vector2(end.x, end.z), hold => DownOnce(facing, hold), unswung => unswung.Reached)
                        : flight;
                }
                StairPlan Once() => Down ? Downward() : Faced(UpOnce).flight;
                StairPlan laid = Once();
                // Shaped, no cut past the terrain's cap anywhere (as LayOut's and a deck flight's).
                if (Cut && laid.Reached && laid.MaxCut > RoadRules.OfNetwork.ShapedLimit)
                    laid = new StairPlan { Reason = FormattableString.Invariant($"a cut {laid.MaxCut:F1} m deep, past the terrain's cap") };
                return laid;
            }
            finally { StairLayout.StraightOffTheRow = straight; StairLayout.CutFlight = cut; StairLayout.OffADeck = deck; StairLayout.KeptOut = kept; StairLayout.LaneKeep = laneKeep; StairLayout.RoadKeep = roadKeep; }
        }

        private static int Bits(float v) => TerrainFingerprint.Bits(v);
        private static bool Same(float a, float b) => Bits(a) == Bits(b);
        private static bool Same(Vector2 a, Vector2 b) => Same(a.x, b.x) && Same(a.y, b.y);

        public bool Equals(RowLay? o) => Matches(o, bodies: true);

        /// <summary>The same call but the bodies its walk keeps out of (AmongBodies).</summary>
        bool AmongBodies<RowLay>.IKey.SameButBodies(RowLay other) => Matches(other, bodies: false);

        /// <summary>The bodies its walk keeps out of (StairLayout.KeptOut where it is laid), or null.</summary>
        StairKeepOut? AmongBodies<RowLay>.IKey.Bodies => KeepOut;

        private bool Matches(RowLay? o, bool bodies)
        {
            if (o is null) return false;
            if (ReferenceEquals(this, o)) return true;
            if (m_hash != o.m_hash || Down != o.Down || !ReferenceEquals(Kit, o.Kit) || !ReferenceEquals(World, o.World)) return false;
            if (!Same(Row.Edge, o.Row.Edge) || !Same(Row.Heading, o.Row.Heading) || !Same(Row.Height, o.Row.Height) || Row.Kind != o.Row.Kind || Row.Rows != o.Row.Rows) return false;
            if (!Same(To, o.To) || !Same(Width, o.Width) || Legs != o.Legs || Total != o.Total || Stall != o.Stall) return false;
            if (Leaving.HasValue != o.Leaving.HasValue || Leaving is float l && !Same(l, o.Leaving!.Value)) return false;
            if (TopLandings != o.TopLandings || SunkFoot != o.SunkFoot || !Same(MaxBuried, o.MaxBuried) || RelayPads != o.RelayPads) return false;
            if (StraightOff != o.StraightOff || Cut != o.Cut || Deck != o.Deck) return false;
            if (!SameBodies(KeepOut, o.KeepOut, exact: bodies)) return false;
            if (Ground != o.Ground || UnpricedLedge != o.UnpricedLedge || !Same(EndGuardReach, o.EndGuardReach) || RestFloors != o.RestFloors) return false;
            if ((RoadClear == null) != (o.RoadClear == null) || (RoadClear != null && !RoadClear.Equals(o.RoadClear))) return false;
            if (Corridor == null || o.Corridor == null) return Corridor == null && o.Corridor == null;
            if (Corridor.Length != o.Corridor.Length) return false;
            for (int i = 0; i < Corridor.Length; i++) if (!Same(Corridor[i], o.Corridor[i])) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is RowLay o && Equals(o);
        public override int GetHashCode() => m_hash;
    }

    /// <summary>
    /// What holds up each piece a road's stretch's layouts try, as chosen on each ground they are laid on
    /// (<see cref="StairSupport.Answers"/>): made for one stretch (<see cref="LayOnce"/>) and handed to every layout laid for
    /// it (<see cref="Plan"/>): the layout held to the road's headings, the ladder after it, the one beside the road's start,
    /// the one merged over two stretches; and made for one way onto a placed location's landing (PlanPlacedLocationApproach), handed
    /// to every leg it lays (<see cref="LocationLay"/>), every aim and start of both its passes. Those search the same face again, and asked StairSupport.Choose again for most of
    /// the pieces the one before had tried. A ground is named as its layouts' keys name it (<see cref="LayoutGround"/>, at
    /// its <see cref="GroundGeneration"/>). A layout laid ahead on another worker (<see cref="LayoutsAhead"/>)
    /// chooses its own, which are the same.
    /// </summary>
    internal sealed class StretchAnswers
    {
        private readonly List<(LayoutGround ground, int generation, StairSupport.Answers answers)> m_on = new(1);

        /// <summary>A stretch's answers.</summary>
        public static StretchAnswers? ForAStretch() => new StretchAnswers();

        /// <summary>A way onto a placed location's landing's answers (PlanPlacedLocationApproach): those of the arrival it is asked
        /// for (<see cref="ForAnArrival"/>, every rung, target and start of it, on this thread) where one is being planned, else
        /// its own (<see cref="ForAStretch"/>).</summary>
        public static StretchAnswers? ForAnApproach() => t_arrival ?? new StretchAnswers();

        /// <summary>The answers of the arrival this thread is planning (<see cref="ForAnArrival"/>), or null.</summary>
        [System.ThreadStatic] private static StretchAnswers? t_arrival;

        /// <summary>For the arrival a road's end is planned onto a placed location by (RoadNetworkGenerator.PlanArrival and its
        /// PlanEntry: every rung, target and start), one set of answers its approaches share (<see cref="ForAnApproach"/>), until
        /// the returned scope is disposed; an arrival already being planned on this thread keeps its own. Each start's approach
        /// searches the same slope to the same landing again; Choose reads nothing but its kit, walk and ground, so an answer
        /// asked again is the one first chosen, to the bit, whichever start asked first. This thread's alone: a layout laid ahead
        /// on another worker chooses its own.</summary>
        public static ArrivalScope ForAnArrival()
        {
            if (t_arrival != null) return default;
            t_arrival = new StretchAnswers();
            return new ArrivalScope(true);
        }

        /// <summary>Ends <see cref="ForAnArrival"/>'s sharing where it began it, letting go of its answers' tables.</summary>
        public readonly struct ArrivalScope : IDisposable
        {
            private readonly bool m_began;
            internal ArrivalScope(bool began) => m_began = began;
            public void Dispose() { if (m_began) { t_arrival?.Release(); t_arrival = null; } }
        }

        /// <summary>Lets go of every ground's tables (<see cref="StairSupport.Answers.Release"/>). Answers are asked only on the
        /// thread that made them: a stretch's and an approach's are passed down its own Plan calls, an arrival's is this thread's
        /// (<see cref="ForAnArrival"/>), and a layout laid ahead on another worker is laid with none (LayoutsAhead.Offer's LayOut).</summary>
        private void Release() { foreach (var (_, _, answers) in m_on) answers.Release(); }

        /// <summary>Lets go of <paramref name="answers"/>' tables when the stretch or approach that asked for them is done
        /// (disposed), unless they are the arrival's this thread shares (<see cref="ForAnApproach"/>), which its scope lets go of.</summary>
        public static Done WhenDone(StretchAnswers? answers) => new(answers);

        /// <summary><see cref="WhenDone"/>'s.</summary>
        public readonly struct Done : IDisposable
        {
            private readonly StretchAnswers? m_answers;
            internal Done(StretchAnswers? answers) => m_answers = answers;
            public void Dispose() { if (m_answers != null && !ReferenceEquals(m_answers, t_arrival)) m_answers.Release(); }
        }

        public StairSupport.Answers On(LayoutGround ground, int generation)
        {
            foreach (var (g, n, answers) in m_on)
                if (n == generation && g.Equals(ground)) return answers;
            var made = new StairSupport.Answers();
            m_on.Add((ground, generation, made));
            return made;
        }
    }

    /// <summary>
    /// A layout's key from <see cref="Plan"/> in <see cref="PlanCache"/>: the call itself, every argument Plan lays the layout
    /// from (its ends, kit, headings, corridor, burial cap, landings, foot height, the row it carries on from, its allowance,
    /// whether it relays a pad, its apron, ring and location), held here and compared bit for bit, the ground it is laid on
    /// named in full (<see cref="LayoutGround"/>), and what else it reads as it stands when the call is made: the ground's
    /// <see cref="GroundGeneration"/>, the refusals' settings (<see cref="MaxStairSpan"/>, <see cref="RefuseLevelGoing"/>),
    /// the ledge price setting (StairLayout.UnpricedLedge) and the end guard's reach (StairLayout.EndGuardReach), as
    /// <see cref="RowLay"/>: nothing rounded, so two calls that differ at all are never handed one layout (the search holds a
    /// heading as given, not snapped: StairLayout.Route.EndHeading, Facing, TopFacing).
    /// </summary>
    internal sealed class PlanKey : IEquatable<PlanKey>, AmongBodies<PlanKey>.IKey
    {
        public readonly Vector2 A, B;
        public readonly StairKit Kit;
        public readonly LayoutGround Ground;
        public readonly float? Arriving, Leaving;
        public readonly Vector2[]? Corridor;
        public readonly float MaxBuried;
        public readonly int TopLandings;
        public readonly float? FootHeight;
        public readonly StairContinuation? After;
        public readonly int Legs, Total, Stall;
        public readonly bool RelayPads;
        public readonly float? Facing, TopFacing;
        public readonly (Vector2 centre, float radius)? Apron;
        public readonly RoadEndRing? Ring;
        public readonly Vector2? IntoLocation;
        public readonly float MaxSpan;
        public readonly bool RefuseLevel;
        public readonly int Generation;
        public readonly bool UnpricedLedge;
        public readonly float EndGuardReach;
        /// <summary>The width the requesting thread lays at (<see cref="RoadStairRuns.Width"/>), so a layout laid ahead on
        /// another thread, or cached, is laid and found at it.</summary>
        internal readonly float Width;
        /// <summary>The stretch's ends and its road's segments near them (RoadStairRuns.t_roadAround), or null.</summary>
        internal readonly Vector2[]? Road;
        /// <summary>Whether its buried rows are shaped in (<see cref="RoadStairRuns.Shapes"/>), read on the
        /// requesting thread, so a layout laid ahead on another, or cached, is laid and found so.</summary>
        internal readonly bool Shaped;
        /// <summary>The bodies its walk keeps out of where it is asked (StairKeepOut.ForRoadStairs, read on the
        /// requesting thread, so a layout laid ahead on another is laid by them), and what they are made of, compared: the same
        /// structures and staircases, the same layout. Null and empty where there are none.</summary>
        public readonly StairKeepOut? KeepOut;
        /// <summary>Laid again for a swing at its foot (<see cref="RoadStairRuns.Unswung"/>): its search refuses a foot that swings
        /// (StairLayout.HoldSwing), read on the requesting thread.</summary>
        internal readonly bool HoldsSwing;
        public bool SkipRelaxed;
        public readonly int RestFloors;
        /// <summary>This call with its relaxed retry skipped (its hash leaves that out). The one place <see cref="SkipRelaxed"/> is set on a key already made: its own copy.</summary>
        internal PlanKey Plainly()
        {
            var plainly = (PlanKey)MemberwiseClone();
            plainly.SkipRelaxed = true;
            return plainly;
        }
        private readonly int m_hash;

        internal PlanKey(Vector2 a, Vector2 b, StairKit kit, LayoutGround ground, float? arriving, float? leaving, IReadOnlyList<Vector2>? corridor,
            float maxBuried, int topLandings, float? footHeight, StairContinuation? after, int legs, int total, int stall, bool relayPads,
            float? facing, float? topFacing, (Vector2 centre, float radius)? apron, RoadEndRing? ring, Vector2? intoLocation,
            float maxSpan, bool refuseLevel, int generation, bool unpricedLedge, float endGuardReach, StairKeepOut? keepOut, int? restFloors = null,
            bool skipRelaxed = false)
        {
            (A, B, Kit, Ground, Arriving, Leaving) = (a, b, kit, ground, arriving, leaving);
            Corridor = corridor?.ToArray();
            (MaxBuried, TopLandings, FootHeight, After, Legs, Total, Stall, RelayPads) = (maxBuried, topLandings, footHeight, after, legs, total, stall, relayPads);
            (Facing, TopFacing, Apron, Ring, IntoLocation) = (facing, topFacing, apron, ring, intoLocation);
            (MaxSpan, RefuseLevel, Generation, UnpricedLedge, EndGuardReach) = (maxSpan, refuseLevel, generation, unpricedLedge, endGuardReach);
            Width = RoadStairRuns.Width;
            Shaped = RoadStairRuns.Shapes;
            HoldsSwing = t_holdSwing;
            SkipRelaxed = skipRelaxed;
            KeepOut = keepOut;
            RestFloors = restFloors ?? StairLayout.RestFloors;
            // The road round the stretch, for the stretch's own ends only.
            Road = t_roadAround is Vector2[] r && Same(r[0], a) && Same(r[1], b) ? r : null;
            unchecked
            {
                int h = Bits(A.x) * 31 + Bits(A.y);
                h = (h * 31 + Bits(B.x)) * 31 + Bits(B.y);
                h = (h * 31 + Ground.GetHashCode()) * 31 + Generation;
                m_hash = (h * 31 + (Corridor?.Length ?? -1)) * 2 + (Shaped ? 1 : 0);
            }
        }

        private static int Bits(float v) => TerrainFingerprint.Bits(v);
        private static bool Same(float a, float b) => Bits(a) == Bits(b);
        private static bool Same(Vector2 a, Vector2 b) => Same(a.x, b.x) && Same(a.y, b.y);
        private static bool Same(float? a, float? b) => a.HasValue == b.HasValue && (!a.HasValue || Same(a.Value, b!.Value));
        private static bool Same(Vector2? a, Vector2? b) => a.HasValue == b.HasValue && (!a.HasValue || Same(a.Value, b!.Value));
        private static bool Same(StairContinuation? a, StairContinuation? b) =>
            a.HasValue == b.HasValue && (a is not StairContinuation r || b is StairContinuation o
                && Same(r.Edge, o.Edge) && Same(r.Heading, o.Heading) && Same(r.Height, o.Height) && r.Kind == o.Kind && r.Rows == o.Rows);
        private static bool Same(RoadEndRing? a, RoadEndRing? b) =>
            a.HasValue == b.HasValue && (a is not RoadEndRing r || b is RoadEndRing o
                && Same(r.Centre, o.Centre) && Same(r.Travel, o.Travel) && Same(r.Height, o.Height) && Same(r.Radius, o.Radius) && r.Through == o.Through);
        private static bool Same((Vector2 centre, float radius)? a, (Vector2 centre, float radius)? b) =>
            a.HasValue == b.HasValue && (a is not { } p || b is { } q && Same(p.centre, q.centre) && Same(p.radius, q.radius));

        public bool Equals(PlanKey? o) => Matches(o, bodies: true);

        /// <summary>The same call but the bodies its walk keeps out of (AmongBodies).</summary>
        bool AmongBodies<PlanKey>.IKey.SameButBodies(PlanKey other) => Matches(other, bodies: false);

        /// <summary>A road staircase's bodies (StairKeepOut.ForRoadStairs), or null where there are none.</summary>
        StairKeepOut? AmongBodies<PlanKey>.IKey.Bodies => KeepOut;

        private bool Matches(PlanKey? o, bool bodies)
        {
            if (o is null) return false;
            if (ReferenceEquals(this, o)) return true;
            if (m_hash != o.m_hash || !ReferenceEquals(Kit, o.Kit) || !Same(A, o.A) || !Same(B, o.B) || !Ground.Equals(o.Ground)) return false;
            if (!Same(Arriving, o.Arriving) || !Same(Leaving, o.Leaving) || !Same(MaxBuried, o.MaxBuried) || TopLandings != o.TopLandings) return false;
            if (!Same(FootHeight, o.FootHeight) || !Same(After, o.After) || Legs != o.Legs || Total != o.Total || Stall != o.Stall) return false;
            if (RelayPads != o.RelayPads || !Same(Facing, o.Facing) || !Same(TopFacing, o.TopFacing) || !Same(Apron, o.Apron)) return false;
            if (!Same(Ring, o.Ring) || !Same(IntoLocation, o.IntoLocation) || !Same(MaxSpan, o.MaxSpan) || RefuseLevel != o.RefuseLevel) return false;
            if (Generation != o.Generation || UnpricedLedge != o.UnpricedLedge || !Same(EndGuardReach, o.EndGuardReach) || !Same(Width, o.Width) || Shaped != o.Shaped || HoldsSwing != o.HoldsSwing || SkipRelaxed != o.SkipRelaxed || RestFloors != o.RestFloors) return false;
            if (!SameBodies(KeepOut, o.KeepOut, exact: bodies)) return false;
            if ((Road == null) != (o.Road == null) || Road != null && (Road.Length != o.Road!.Length || Road.Where((p, i) => !Same(p, o.Road[i])).Any())) return false;
            if (Corridor == null || o.Corridor == null) return Corridor == null && o.Corridor == null;
            if (Corridor.Length != o.Corridor.Length) return false;
            for (int i = 0; i < Corridor.Length; i++) if (!Same(Corridor[i], o.Corridor[i])) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is PlanKey o && Equals(o);
        public override int GetHashCode() => m_hash;
    }

    private static StairPlan Plan(Vector2 a, Vector2 b, StairKit kit, LayoutGround ground, float? arriving, float? leaving, List<Vector2>? corridor,
        RoadRules rules, float maxBuried = StairCover.RoadStaircase, int topLandings = TopLandings, float? footHeight = null, StairContinuation? after = null,
        bool retried = false, bool relayPads = true, float? facing = null, float? topFacing = null, (Vector2 centre, float radius)? apron = null,
        RoadEndRing? ring = null, Vector2? intoLocation = null, StretchAnswers? answers = null, bool skipRelaxed = false)
    {
        // answers: what holds up each piece as the stretch's other layouts chose it on this ground (StretchAnswers); the
        // layout is the same with them or without.
        // apron: a staircase onto a location's apron, whose search keeps every piece and its top's exit edge within its lip (WithinLip),
        // arriving on it facing into the location (intoLocation, IntoTheLocation).
        // A layout another follows if it fails (retried: held to the road's headings, then free in the road's
        // cells, then free anywhere between the ends) is tried on a share of the allowance; the last gets all
        // of it. Failing held layouts spent the full allowance
        // first, the largest part of the slowest island's staircases (191 s in game).
        int share = ShareOf(retried, rules);
        // The call itself, every input bit for bit, as it stands now (PlanKey).
        var key = KeyOf(a, b, kit, ground, arriving, leaving, corridor, maxBuried, topLandings, footHeight, after, share, relayPads, facing, topFacing,
            apron, ring, intoLocation, rules, skipRelaxed);
        // A layout with its top pad kept off its own cuts is its own, never cached nor laid ahead (the key
        // does not hold the pad).
        // Kept by the key and the pad (s_keptPadPlans), handed out as copies, as the plan cache hands its plans out.
        if (StairLayout.KeptPad is StairLayout.KeptPadArea keptPad)
        {
            if (s_keptPadPlans.TryGetValue((key, keptPad), out StairPlan? keptCached)) return keptCached.Copy();
            StairPlan keptPlan = Unlaid(a, b, corridor, ground, rules) is string unlaid ? new StairPlan { Reason = unlaid }
                : LayOut(key, arriving, leaving, corridor, maxBuried, topLandings, footHeight, after, relayPads, facing, topFacing, apron, ring, intoLocation,
                    answers?.On(key.Ground, key.Generation));
            s_keptPadPlans[(key, keptPad)] = keptPlan;
            return keptPlan.Copy();
        }
        if (s_plans.TryGetValue(key, out StairPlan? cached)) return cached;
        if (Unlaid(a, b, corridor, ground, rules) is string refused) return s_plans[key] = new StairPlan { Reason = refused };
        PlainLaid? plain = PlainOf(key);
        if (plain is { Answers: true })
        {
            if (plain.Read != null) s_read.Add(plain.Plan, plain.Read);
            return s_plans.Store(key, plain.Plan, plain.Paid);
        }
        long began = DevBuild.TimedFrom;
        // Laid ahead on a spare worker (LayoutsAhead): the same layout, stored here as if laid now.
        bool ahead = LayoutsAhead.Take(key, out StairPlan? laidAhead, out bool paid);
        StairPlan plan = ahead ? laidAhead! : LayOut(key, arriving, leaving, corridor, maxBuried, topLandings, footHeight, after, relayPads, facing, topFacing, apron, ring, intoLocation,
            answers?.On(key.Ground, key.Generation), plain);
        DevBuild.Searched(SearchKind.StairLayout, plan.Reached, !plan.Reached, plan.Pieces.Count, began);
        return ahead ? s_plans.Store(key, plan, paid) : s_plans[key] = plan;
    }

    /// <summary>A call's layout laid with its relaxed retry skipped, whether its search paid the foot's ledge price and where it read
    /// bodies: what the same call with the retry takes up from.</summary>
    private sealed class PlainLaid
    {
        public readonly StairPlan Plan;
        public readonly bool Paid;
        public readonly StairKeepOut.ReadBox? Read;
        public PlainLaid(StairPlan plan, bool paid, StairKeepOut.ReadBox? read) { Plan = plan; Paid = paid; Read = read; }
        /// <summary>Whether it is the layout with the retry too: a search that reached is never searched again relaxed.</summary>
        public bool Answers => Plan.Reached || Plan.RefusedReached;
    }

    /// <summary>The layout <paramref name="key"/>'s call was laid with its relaxed retry skipped, if it was; null for a call that skips it.</summary>
    private static PlainLaid? PlainOf(PlanKey key) => key.SkipRelaxed ? null : s_plans.Plain(key.Plainly());

    /// <summary>The share of the allowance <see cref="Plan"/> gives a layout another follows if it fails (<see cref="RoadRules.HeldShare"/>).</summary>
    private static int ShareOf(bool retried, RoadRules rules) => retried ? rules.HeldShare : 1;

    /// <summary><see cref="Plan"/>'s key for its call (<see cref="PlanKey"/>), its allowance <paramref name="share"/>d as Plan
    /// shares it, and what else it reads as it stands now.</summary>
    private static PlanKey KeyOf(Vector2 a, Vector2 b, StairKit kit, LayoutGround ground, float? arriving, float? leaving, List<Vector2>? corridor,
        float maxBuried, int topLandings, float? footHeight, StairContinuation? after, int share, bool relayPads, float? facing, float? topFacing,
        (Vector2 centre, float radius)? apron, RoadEndRing? ring, Vector2? intoLocation, RoadRules rules, bool skipRelaxed = false) =>
        new PlanKey(a, b, kit, ground, arriving, leaving, corridor, maxBuried, topLandings, footHeight, after,
            rules.StairLegExpansions / share, rules.StairTotalExpansions / share, rules.StairStall / share, relayPads, facing, topFacing, apron, ring, intoLocation,
            rules.MaxStairSpan, rules.RefuseLevelGoing, GroundGeneration, StairLayout.UnpricedLedge, rules.EndGuardReach,
            StairKeepOut.ForRoadStairs(ground.World, out _, corridor, Width, a, b, rules), StairLayout.RestFloorsOf(rules), skipRelaxed);

    /// <summary>Why <see cref="Plan"/> lays no layout between <paramref name="a"/> and <paramref name="b"/>, or null.</summary>
    private static string? Unlaid(Vector2 a, Vector2 b, List<Vector2>? corridor, LayoutGround ground, RoadRules rules)
    {
        // A stretch longer than any staircase laid is not laid out: none over 133 m was on the
        // layouts offline (208 m on RoadSeedD), and the 19 over 150 m that were tried (to 878 m, the road's
        // steps bought one by one along a whole slope) all failed, spending their allowances: 50 s of the
        // 83 s of failed layouts on that world.
        // Nor is level going longer than the road between two staircases still laid as one (SteepGapReach): the layouts
        // over it, a long winding stretch whose ground climbs little for its length, all failed offline, spending their
        // allowances. Ends at a similar height with a valley or a ridge between count as climbing.
        float span = Vector2.Distance(a, b);
        if (span > rules.MaxStairSpan)
            return FormattableString.Invariant($"{span:F0} m, longer than a staircase is laid ({rules.MaxStairSpan:F0} m)");
        if (rules.RefuseLevelGoing && LevelGoingLeft(a, b, corridor, ground.Read) is var level && level > SteepGapReach)
            return FormattableString.Invariant($"level going: {level:F0} m left over the corridor's climb, more than a staircase carries ({SteepGapReach:F0} m)");
        return null;
    }

    /// <summary>The layout <see cref="Plan"/> lays for <paramref name="key"/> (its ends, kit, ground and allowances), on this
    /// thread: <see cref="StairLayout.Build"/>.</summary>
    private static StairPlan LayOut(PlanKey key, float? arriving, float? leaving, List<Vector2>? corridor, float maxBuried, int topLandings,
        float? footHeight, StairContinuation? after, bool relayPads, float? facing, float? topFacing, (Vector2 centre, float radius)? apron,
        RoadEndRing? ring, Vector2? intoLocation, StairSupport.Answers? answers = null, PlainLaid? plain = null)
    {
        using PlayerRoadSearchReport.Way.Doing doing = PlayerRoadSearchReport.Way.At(PlayerRoadStep.Staircase);
        Func<Vector2, float>? onApron = apron is { } kept ? ApronDepth(kept.centre, kept.radius) : null;
        Func<Vector2, bool>? withinLip = onApron == null ? null : p => WithinLip(onApron(p));
        // A staircase's lanes kept at every width, in its search, out of what the road's check refuses after it (Blocked's
        // walked pieces: water, another location), on the ground Usable judges them by.
        Func<Vector2, bool>? keep = StairLayout.LaneKeep;
        Func<Vector2, bool>? dry = null, off = null;
        if (key.Ground.World is WorldGenerator w)
        {
            GroundScratch dryScratch = FreshVertexReader(w);
            dry = p => WalkedPointClear(p, w, dryScratch);
        }
        if (key.Road is Vector2[] around) off = p => OffItsRoad(p, around);
        StairLayout.LaneKeep = dry != null && off != null ? p => off(p) && dry(p) : off ?? dry;
        // A road's staircase has its buried rows shaped in as a cut deck flight's are (StairLayout.CutFlight;
        // never an approach, Route.Shapes).
        bool cut = StairLayout.CutFlight;
        StairLayout.CutFlight = cut || key.Shaped;
        StairPlan laid;
        // Its walk kept out of the bodies its key was asked with (StairKeepOut.ForRoadStairs), on whichever
        // thread lays it; off, KeptOut stays as it was.
        StairKeepOut? keptOut = StairLayout.KeptOut;
        bool heldSwing = StairLayout.HoldSwing;
        bool skipRelaxed = StairLayout.SkipRelaxedRetry;
        int relaxedDiv = StairLayout.RelaxedBudgetDivisor;
        StairLayout.HoldSwing = key.HoldsSwing;
        StairLayout.SkipRelaxedRetry = key.SkipRelaxed;
        StairLayout.RelaxedBudgetDivisor = 2;
        if (key.KeepOut != null) StairLayout.KeptOut = key.KeepOut;
        // Where its search reads bodies, kept with the layout for the same call among others (AmongBodies).
        StairKeepOut.ReadBox read;
        try
        {
            StairPlan Once() => StairLayout.Build(key.A, key.B, key.Ground.Read, key.Width, key.Kit, key.Legs, arriving, leaving, corridor, key.Total,
                key.Stall, topLandings, sunkFoot: true, maxBuried: maxBuried, footHeight: footHeight, after: after, relayPads: relayPads, facing: facing, topFacing: topFacing,
                allowed: withinLip, exitAllowed: withinLip, ring: ring, intoLocation: intoLocation, answers: answers, restFloors: key.RestFloors, plain: plain?.Plan);
            laid = StairKeepOut.Reading(Once, out read);
            // Taken up from its plain search, it read and paid what that one did.
            if (plain?.Read is StairKeepOut.ReadBox before) read.Grow(before.X0, before.X1, before.Z0, before.Z1);
            if (plain is { Paid: true }) StairLayout.PaidBefore();
        }
        finally { StairLayout.LaneKeep = keep; StairLayout.CutFlight = cut; StairLayout.KeptOut = keptOut; StairLayout.HoldSwing = heldSwing; StairLayout.SkipRelaxedRetry = skipRelaxed; StairLayout.RelaxedBudgetDivisor = relaxedDiv; }
        // Shaped, no cut past the terrain's cap anywhere (RoadConstants.TerrainDeltaMax, as a deck flight's, StructureEnds.Flight).
        if (key.Shaped && laid.Reached && laid.MaxCut > RoadRules.OfNetwork.ShapedLimit)
        {
            DevBuild.Count(ref ShapedOverCap);
            laid = new StairPlan { Reason = FormattableString.Invariant($"a cut {laid.MaxCut:F1} m deep, past the terrain's cap"), RefusedReached = true };
        }
        laid.Allowance = key.Total;
        if (key.KeepOut != null) s_read.Add(laid, read);
        return laid;
    }

    /// <summary>A staircase's search keeps each lane's walked piece off its own road outside the stretch it replaces, past the
    /// joining step at either end (OnRoadSegment, the rule OverRoad reads after the search). The stretch's ends, then its road's
    /// segments near them (<see cref="RoadAround"/>), set by Lay for the stretch on this thread and carried in the layout's key
    /// (PlanKey.Road), so a layout laid ahead or cached is laid for that road.</summary>
    [ThreadStatic] private static Vector2[]? t_roadAround;

    /// <summary>How far from a stretch's end its road's segments are carried (<see cref="RoadAround"/>): past a 4 m staircase's
    /// corridor.</summary>
    private const float RoadAroundReach = 30f;

    /// <summary>Whether path segment <paramref name="segmentIndex"/> (from path[i-1] to path[i]) lies inside a structure crossing
    /// (a bridge, viaduct, or spanned ford deck in the air, not ground road).</summary>
    private static bool OnStructureCrossing(int segmentIndex, IReadOnlyList<RoadCrossing>? crossings)
    {
        if (crossings == null) return false;
        for (int c = 0; c < crossings.Count; c++)
        {
            RoadCrossing x = crossings[c];
            if (segmentIndex > x.FromIndex && segmentIndex <= x.ToIndex
                && (x.Kind == CrossingKind.Bridge || x.Style == FordStyle.Span))
                return true;
        }
        return false;
    }

    /// <summary>Whether path segment <paramref name="segmentIndex"/> (from path[i-1] to path[i]) is already replaced by one of
    /// this road's earlier staircases (judged by <see cref="OverStairs"/>, not as ground road).</summary>
    private static bool OnStairSpan(int segmentIndex, IReadOnlyList<RoadStairSpan>? before)
    {
        if (before == null) return false;
        for (int s = 0; s < before.Count; s++)
            if (segmentIndex > before[s].FromIndex && segmentIndex <= before[s].ToIndex)
                return true;
        return false;
    }

    /// <summary>
    /// Height-aware road-headroom keep-out for a deck-row staircase search (<see cref="RowLay"/>, <see cref="DeckFlight"/>):
    /// blocks walked pieces that would violate player headroom over the road past its foot or an already-laid network road, while
    /// letting high flights pass over roads with full player headroom. Reuses the single <see cref="OverRoad"/> /
    /// <see cref="RoadHeadroomRange"/> / <see cref="RockClearances.Top"/> rule so search == build.
    /// </summary>
    internal sealed class RoadClearance : IEquatable<RoadClearance>
    {
        private readonly Vector2 m_roadEnd;
        private readonly float m_roadEndHeight, m_width;
        private readonly bool m_canHangOver;
        private readonly Vector2[] m_segments;
        private readonly float[] m_heights;
        private readonly bool m_checkNetwork;
        private readonly int m_island, m_networkVersion, m_hash;

        private RoadClearance(Vector2 roadEnd, float roadEndHeight, float width, bool canHangOver, Vector2[] segments, float[] heights,
            bool checkNetwork, int island, int networkVersion)
        {
            m_roadEnd = roadEnd; m_roadEndHeight = roadEndHeight; m_width = width; m_canHangOver = canHangOver;
            m_segments = segments; m_heights = heights;
            m_checkNetwork = checkNetwork; m_island = island; m_networkVersion = networkVersion;
            unchecked
            {
                int h = TerrainFingerprint.Bits(roadEnd.x) * 31 + TerrainFingerprint.Bits(roadEnd.y);
                h = h * 31 + TerrainFingerprint.Bits(roadEndHeight);
                h = h * 31 + TerrainFingerprint.Bits(width);
                h = h * 31 + segments.Length;
                h = (h * 31 + (canHangOver ? 2 : 0) + (checkNetwork ? 1 : 0)) * 31 + island;
                m_hash = h * 31 + networkVersion;
            }
        }

        internal static RoadClearance Of(List<Vector2> path, int from, int to, Vector2 roadEnd, float roadEndHeight, float width,
            StairKit kit, IReadOnlyList<RoadCrossing>? crossings, Func<float, float, float> ground)
        {
            Vector2 a = path[from], b = path[to];
            float reach = Mathf.Max(RoadAroundReach, Vector2.Distance(a, b) + RoadAroundReach);
            var segs = new List<Vector2>();
            var hs = new List<float>();
            for (int i = 1; i < path.Count; i++)
            {
                if (i > from && i <= to) continue;
                if (OnStructureCrossing(i, crossings)) continue;
                Vector2 s0 = path[i - 1], s1 = path[i];
                if (Geometry2D.DistanceToSegment(a, s0, s1) > reach && Geometry2D.DistanceToSegment(b, s0, s1) > reach) continue;
                segs.Add(s0); segs.Add(s1);
                hs.Add(ground(s0.x, s0.y)); hs.Add(ground(s1.x, s1.y));
            }
            bool net = RoadSpatialGrid.IsInitialized;
            int island = CrossIslandReads.Me;
            int version = net ? RoadNetworkGenerator.IslandNetworkVersion : 0;
            bool canHangOver = StairSupport.CanHangOverWalk(kit, width);
            return new RoadClearance(roadEnd, roadEndHeight, width, canHangOver, segs.ToArray(), hs.ToArray(), net, island, version);
        }

        /// <summary>Whether a walked piece at <paramref name="p"/> with body underside <paramref name="bodyLow"/>, top surface
        /// <paramref name="top"/>, and laid heading <paramref name="heading"/> keeps clear of road headroom (joining step at the
        /// road end exempt). Where the kit and width can hang clear of a road underneath (StairSupport.CanHangOverWalk), high
        /// pass-overs with full player headroom are allowed; where dressing walls straight down to the ground under the piece
        /// (e.g. wide black-marble rows), any piece standing over a road segment would drop a support wall into its headroom and
        /// is kept clear so search == build with OverRoad + StairStructures.Dressing.</summary>
        internal bool Clear(Vector2 p, float bodyLow, float top, float heading)
        {
            if (JoinsAt(p, m_roadEnd, heading, m_width) <= JoiningStep && FloatBits.Abs(top - m_roadEndHeight) <= JunctionHeight)
                return true;
            float lowest = m_canHangOver ? RoadHeadroomLowest(bodyLow) : float.NegativeInfinity;
            for (int i = 0; i + 1 < m_segments.Length; i += 2)
            {
                Vector2 s0 = m_segments[i], s1 = m_segments[i + 1];
                if (!OnRoadSegment(p, s0, s1)) continue;
                if (!m_canHangOver) return false;
                Vector2 d = s1 - s0;
                float t = d.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - s0, d) / d.sqrMagnitude) : 0f;
                float roadH = Mathf.Lerp(m_heights[i], m_heights[i + 1], t);
                if (roadH > lowest) return false;
            }
            if (m_checkNetwork && RoadSpatialGrid.TryGetRoadWithin(p, OnRoad, out _, minHeight: lowest, maxHeight: float.PositiveInfinity))
                return false;
            return true;
        }

        private static bool Same(float a, float b) => TerrainFingerprint.Bits(a) == TerrainFingerprint.Bits(b);
        private static bool Same(Vector2 a, Vector2 b) => Same(a.x, b.x) && Same(a.y, b.y);

        public bool Equals(RoadClearance? o)
        {
            if (o is null) return false;
            if (ReferenceEquals(this, o)) return true;
            if (m_hash != o.m_hash || m_canHangOver != o.m_canHangOver || m_checkNetwork != o.m_checkNetwork || m_island != o.m_island || m_networkVersion != o.m_networkVersion) return false;
            if (!Same(m_roadEnd, o.m_roadEnd) || !Same(m_roadEndHeight, o.m_roadEndHeight) || !Same(m_width, o.m_width)) return false;
            if (m_segments.Length != o.m_segments.Length) return false;
            for (int i = 0; i < m_segments.Length; i++)
                if (!Same(m_segments[i], o.m_segments[i]) || !Same(m_heights[i], o.m_heights[i])) return false;
            return true;
        }
        public override bool Equals(object? obj) => obj is RoadClearance o && Equals(o);
        public override int GetHashCode() => m_hash;
    }

    /// <summary>The stretch's ends, then each segment of its road outside it within
    /// <see cref="RoadAroundReach"/> of either end, as pairs.</summary>
    private static Vector2[] RoadAround(List<Vector2> path, int from, int to, IReadOnlyList<RoadCrossing>? crossings = null, int? skipTo = null)
    {
        Vector2 a = path[from], b = path[to];
        int end = skipTo ?? to;
        var around = new List<Vector2> { a, b };
        for (int i = 1; i < path.Count; i++)
        {
            if (i > from && i <= end) continue;
            if (OnStructureCrossing(i, crossings)) continue;
            if (Geometry2D.DistanceToSegment(a, path[i - 1], path[i]) > RoadAroundReach && Geometry2D.DistanceToSegment(b, path[i - 1], path[i]) > RoadAroundReach) continue;
            around.Add(path[i - 1]); around.Add(path[i]);
        }
        return around.ToArray();
    }

    /// <summary>Whether a walked piece at <paramref name="p"/> lies on the road segment <paramref name="s0"/> to <paramref name="s1"/>
    /// (within <see cref="OnRoad"/> of its centreline): <see cref="OverRoad"/>'s rule, read by the staircase search.</summary>
    internal static bool OnRoadSegment(Vector2 p, Vector2 s0, Vector2 s1) => Geometry2D.DistanceToSegment(p, s0, s1) < OnRoad;

    /// <summary>The road's surface on its segment <paramref name="s0"/> to <paramref name="s1"/> abreast of <paramref name="p"/>:
    /// between its two points' heights on <paramref name="ground"/> (as <see cref="OverRoad"/> reads the road's ends), the road's own
    /// line, not the ground under <paramref name="p"/> (a road on a fill or in a cut).</summary>
    private static float SurfaceAlong(Vector2 p, Vector2 s0, Vector2 s1, Func<float, float, float> ground)
    {
        Vector2 d = s1 - s0;
        float t = d.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - s0, d) / d.sqrMagnitude) : 0f;
        return Mathf.Lerp(ground(s0.x, s0.y), ground(s1.x, s1.y), t);
    }

    /// <summary>Whether a lane's walked piece at <paramref name="p"/> keeps off <paramref name="around"/>'s
    /// road (<see cref="RoadAround"/>), at any height within the joining step of either end.</summary>
    internal static bool OffItsRoad(Vector2 p, Vector2[] around)
    {
        if (Vector2.Distance(p, around[0]) <= JoiningStep || Vector2.Distance(p, around[1]) <= JoiningStep) return true;
        for (int i = 2; i + 1 < around.Length; i += 2)
            if (OnRoadSegment(p, around[i], around[i + 1])) return false;
        return true;
    }

    /// <summary>Metres from either end of a staircase where it may meet its road.</summary>
    public const float JunctionReach = 6f;
    /// <summary>How far from the end the piece that joins the road (and the sunk step under it) stands: only it may lie on
    /// a road's surface.</summary>
    public const float JoiningStep = 3.2f;

    /// <summary>How far a walked piece at <paramref name="p"/> stands from a staircase's end <paramref name="end"/> (the middle of
    /// its row there, the staircase heading <paramref name="heading"/> at it), for the joining step (<see cref="JoiningStep"/>):
    /// from its own lane's end (the end's lane centres across the row: a lane's joining piece 3.2 m along its lane is 3.35 m
    /// from the axis end, and was read past the step).</summary>
    internal static float JoinsAt(Vector2 p, Vector2 end, float heading, float width)
    {
        Vector2 half = StairLayout.Right(heading) * ((width - StairLayout.PieceRun) / 2f);
        return Geometry2D.DistanceToSegment(p, end - half, end + half);
    }

    /// <summary>
    /// The ends of a staircase where its joining step (and its sunk step, and the supports under them) may stand on a road: the
    /// one owner of that exemption, for its own pieces (<see cref="OverRoad"/>) and the pieces added past where it was judged
    /// (<see cref="AddedFits"/>: a lowered foot, or a foot carried toward a crossing's end, at a junction). At its foot, and at
    /// a road staircase's top, within the joining step of the end (<see cref="JoinsAt"/>); at an approach's top (its one road
    /// end), within the junction's reach; at the road's level there (a support at any height, under the joining pieces).
    /// </summary>
    internal readonly struct JoinEnds
    {
        private readonly Vector2 a, b;
        private readonly float ha, hb, headingA, headingB, joinsA, joinsB, width;
        private readonly bool atA, atB;

        /// <summary>Path-order ends <paramref name="a"/> (the stretch's first) and <paramref name="b"/>, at the road's heights
        /// there; <paramref name="oneEnd"/>: an approach's stretch, the road's end alone, tested once; <paramref name="foot"/>,
        /// <paramref name="top"/>: whether its foot's end, its top's, is tested.</summary>
        internal JoinEnds(StairPlan plan, Vector2 a, float ha, Vector2 b, float hb, bool oneEnd, bool approach, bool foot = true, bool top = true)
        {
            (this.a, this.b, this.ha, this.hb) = (a, b, ha, hb);
            atA = plan.Reversed ? top : foot;
            atB = (plan.Reversed ? foot : top) && !(oneEnd && atA);
            float topJoins = approach ? JunctionReach : JoiningStep;
            joinsA = !plan.Reversed ? JoiningStep : topJoins;
            joinsB = plan.Reversed ? JoiningStep : topJoins;
            headingA = plan.Reversed ? plan.EndHeading : plan.StartHeading;
            headingB = plan.Reversed ? plan.StartHeading : plan.EndHeading;
            width = WidthOf(plan);
        }

        /// <summary>Over path[from..to], at the heights of <paramref name="ground"/> there (<see cref="OverRoad"/>'s ends).</summary>
        internal static JoinEnds Of(StairPlan plan, List<Vector2> path, int from, int to, Func<float, float, float> ground) =>
            new(plan, path[from], ground(path[from].x, path[from].y), path[to], ground(path[to].x, path[to].y), from == to, to <= from);

        /// <summary>A laid span's foot, at the point and height its road meets it (<see cref="AddedSinceJudgedFits"/>): what is
        /// added past where a staircase was judged at its foot (a foot lowered, or carried toward a crossing's end) meets its
        /// road there; at its top, what is added is a crest's (carried onto it, or a crest join's run), met by a staircase, and
        /// stands on no road (a top's own finish is judged as it is added, at the top's end, <see cref="TopOf"/>).</summary>
        internal static JoinEnds FootOf(RoadStairSpan span) =>
            new(span.Plan, span.FromPoint, span.FromHeight, span.ToPoint, span.ToHeight, false, span.ToIndex <= span.FromIndex, top: false);

        /// <summary>A staircase's top over path[from..to], at the heights of <paramref name="ground"/> there: what its top's
        /// finish adds (<see cref="TopFits"/>) meets its road there by the rule its own joining step does (<see cref="Of"/>).</summary>
        internal static JoinEnds TopOf(StairPlan plan, List<Vector2> path, int from, int to, Func<float, float, float> ground) =>
            new(plan, path[from], ground(path[from].x, path[from].y), path[to], ground(path[to].x, path[to].y), from == to, to <= from, foot: false);

        /// <summary>Whether a piece at <paramref name="p"/>, its walking top at <paramref name="top"/>, is the joining step at
        /// either end (a <paramref name="support"/> at any height).</summary>
        internal bool Joins(Vector2 p, bool support, float top) =>
            (atA && JoinsAt(p, a, headingA, width) <= joinsA && (support || FloatBits.Abs(top - ha) <= JunctionHeight))
            || (atB && JoinsAt(p, b, headingB, width) <= joinsB && (support || FloatBits.Abs(top - hb) <= JunctionHeight));
    }

    /// <summary>Near a junction, a piece this close to the road's level there meets the road; higher, it is over it.</summary>
    public const float JunctionHeight = 2f;
    /// <summary>A walked piece's centre closer than this to the road's centreline lies on the road.</summary>
    public const float OnRoad = 3f;

    /// <param name="said">The lay it is judged for (<see cref="LayRefusal"/>), which keeps its refusal; null for none.</param>
    /// <param name="ground">The road's ground the layout was laid on, where not the generator's (a stretch levelled to a
    /// crossing's end).</param>
    /// <param name="keepOut">The bodies its walk keeps out of, where not a road staircase's (StairKeepOut.ForRoadStairs): a
    /// staircase off a viaduct deck's row keeps out of what a flight off that deck does (StairKeepOut.ForFlight).</param>
    /// <param name="crossings">This road's crossings, so <see cref="OverRoad"/> and <see cref="BesideARoad"/> skip structure
    /// crossing spans in the air (decks are judged via <see cref="StairKeepOut"/>, not as ground road).</param>
    private static bool Usable(StairPlan plan, List<Vector2> path, int from, int to, WorldGenerator world, List<RoadStairSpan> before, Vector2? meet,
        RoadRules rules, LayRefusal? said, Func<float, float, float>? ground = null, StairKeepOut? keepOut = null, IReadOnlyList<RoadCrossing>? crossings = null)
    {
        ground ??= (x, z) => GroundAt(x, z, world);
        Refusal why = !plan.Reached ? Refusal.NotReached
            : Blocked(plan, world, out Refusal blocked, rules, ground: (x, z) => GroundAt(x, z, world), keepOut: keepOut) != "" ? blocked
            : OverRoad(plan, path, from, to, ground, world: world, rules: rules, crossings: crossings, before: before) ? Refusal.OnItsRoad
            // Into the ring at the road's end it set off from (RoadEndRing): across its road.
            : plan.Ring is RoadEndRing ring && plan.RingStart.HasValue && ring.Intrudes(plan) ? Refusal.AcrossItsRoad
            : OverStairs(plan, before, meet) ? Refusal.OnAnotherStaircase
            : BesideARoad(plan, path, from, to, ground, crossings, before) ? Refusal.BesideARoad
            // Its pieces as its kit lays them in a location its road does not go to: not chosen, the next layout tried (read as
            // the lay hands it on and its road's final check reads it: ChosenOnKeptGround, one owner, the same targets).
            : ChosenOnKeptGround(plan, path, from, to, world, rules) ? Refusal.ExcludedZone : Refusal.None;
        said?.Judged(why);
        if (DevBuild.RoadsLog) Rejections.AddOrUpdate(why == Refusal.NotReached ? "not reached: " + ReasonKind(plan.Reason) : Said(why), 1, (_, n) => n + 1);
        if (why != Refusal.None) return false;
        plan.Judged = plan.Pieces.ToArray();
        return true;
    }

    /// <summary>The locations the road being laid goes to (<see cref="Lay"/>'s targets), which a layout's pieces may enter as
    /// <see cref="Usable"/> chooses it; none outside a lay.</summary>
    [ThreadStatic] private static RoadLocationProtection.Targets t_layTargets;

    /// <summary>
    /// Whether a layout <see cref="Usable"/> is choosing over path[from..to] has its walk, cuts or kit's dressing in a location
    /// its road does not go to (<see cref="KeptGroundRefusal"/>, the one reading the lay hands a staircase on by, which reads
    /// it as its road's final check does, with the road's targets): such a layout is not chosen and the next is tried, so a
    /// staircase is refused whole only where no layout fits. Read in the kit it was laid out in,
    /// between the path points it is chosen for, as the lay reads a span on its path. What is added past it after it is chosen
    /// (a top carried on, a foot lowered, an apron cut) is read where the lay hands it on.
    /// </summary>
    private static bool ChosenOnKeptGround(StairPlan plan, List<Vector2> path, int from, int to, WorldGenerator world, RoadRules rules)
    {
        if (from < 0 || to < 0 || from >= path.Count || to >= path.Count) return false;
        var span = new RoadStairSpan { FromIndex = from, ToIndex = to, FromPoint = path[from], ToPoint = path[to], Kit = StairKit.Of(plan.Kit), Plan = plan };
        if (KeptGroundRefusal(span, path, world, rules, t_layTargets) is not string refused) return false;
        SayKeptGround(span, refused, "as its layout was chosen");
        return true;
    }

    /// <summary>
    /// Whether the pieces added to <paramref name="span"/>'s staircase since it was last judged (<see cref="StairPlan.Judged"/>:
    /// a ridge's crest floors carried onto the first as the second is laid, DownFromCrest and SnapOffCrest; a crest join's
    /// run, JoinCrest; stairs on down from a foot, LowerFoot; a foot carried toward a crossing, FootToRoad) may be laid, by the
    /// one owner of pieces added past where a staircase was judged (<see cref="AddedFits"/>, as a top's finish's are): not in
    /// water or a location, on another road, or on its own road away from its stretch and the road its additions stand on
    /// past either end (<see cref="AddedReach"/>); its joining step where its road meets its foot may stand on a road, as its own
    /// pieces may (<see cref="JoinEnds"/>: a foot lowered at a junction). Other staircases' walks are read by the road's final
    /// check (StairKeepOut.WalkRefusal). True where nothing was added, or the staircase was never judged.
    /// </summary>
    internal static bool AddedSinceJudgedFits(RoadStairSpan span, List<Vector2> path, WorldGenerator world, RoadRules rules, LayRefusal? said)
    {
        StairPlan plan = span.Plan;
        if (plan.Judged == null || AllJudged(plan)) return true;
        var judged = new HashSet<(Vector3, string, float)>();
        foreach (StairPiece p in plan.Judged) judged.Add(JudgedKey(p));
        List<StairPiece> added = plan.Pieces.FindAll(p => p.Kind != StairPieceKind.Support && !judged.Contains(JudgedKey(p)));
        if (added.Count == 0) return true;
        // Each end's stretch as far as what was added nearer it reaches (a crest floor at the top reaches nothing past the foot);
        // an approach's one road end, both ways.
        int low = span.FromIndex, high = span.ToIndex;
        if (span.FromIndex == span.ToIndex) { low = AddedReach(added, path, low, -1); high = AddedReach(added, path, high, 1); }
        else
        {
            // Nearer the end the road meets it at (its FromPoint, ToPoint: the end carried off its path point), as JoinEnds reads it.
            Vector2 a = span.FromPoint, b = span.ToPoint;
            static Vector2 At(StairPiece p) => new(p.Position.x, p.Position.z);
            List<StairPiece> nearA = added.FindAll(p => Vector2.Distance(At(p), a) <= Vector2.Distance(At(p), b)),
                nearB = added.FindAll(p => Vector2.Distance(At(p), a) > Vector2.Distance(At(p), b));
            if (nearA.Count > 0) low = AddedReach(nearA, path, low, -1);
            if (nearB.Count > 0) high = AddedReach(nearB, path, high, 1);
        }
        return AddedFits(added, path, low, high, world, new List<RoadStairSpan>(), null, rules, said, plan.Kit, JoinEnds.FootOf(span));
    }

    /// <summary>A piece as <see cref="StairPlan.Judged"/> knows it: where it stands, what it is and which way it faces (a plan's
    /// copies share no piece objects).</summary>
    private static (Vector3, string, float) JudgedKey(StairPiece p) => (p.Position, p.Prefab, p.YawDegrees);

    /// <summary>Whether every piece of <paramref name="plan"/> is the one it was judged as, piece for piece (nothing added since).</summary>
    private static bool AllJudged(StairPlan plan)
    {
        if (plan.Judged!.Length != plan.Pieces.Count) return false;
        for (int i = 0; i < plan.Pieces.Count; i++)
            if (!ReferenceEquals(plan.Judged[i], plan.Pieces[i])) return false;
        return true;
    }

    /// <summary>
    /// <paramref name="checkedPieces"/>, judged as added (<see cref="TopFits"/>, <see cref="FinishFootOntoNothing"/>: a finish
    /// checks only what it adds), judged beside what was judged before (<see cref="StairPlan.Judged"/>, in the plan's order):
    /// what was added before them and never judged stays unjudged, for <see cref="AddedSinceJudgedFits"/>. Left null where the
    /// staircase was never judged.
    /// </summary>
    internal static void JudgedToo(StairPlan plan, IEnumerable<StairPiece> checkedPieces)
    {
        if (plan.Judged == null) return;
        var judged = new HashSet<(Vector3, string, float)>();
        foreach (StairPiece p in plan.Judged) judged.Add(JudgedKey(p));
        foreach (StairPiece p in checkedPieces) judged.Add(JudgedKey(p));
        plan.Judged = plan.Pieces.FindAll(p => judged.Contains(JudgedKey(p))).ToArray();
    }

    /// <summary>How far along <paramref name="path"/> from <paramref name="end"/>, stepping <paramref name="step"/>, the road
    /// pieces <paramref name="added"/> past a staircase's end replace reaches: as far as they reach from it, and as far again
    /// as a piece may stand off the road and still be on it (<see cref="OnRoad"/>): the road starting again at the last
    /// piece's far edge is the one it meets, not one it lands on. The stretch <see cref="AddedFits"/> lets them stand on.</summary>
    internal static int AddedReach(List<StairPiece> added, List<Vector2> path, int end, int step)
    {
        float reach = 0f;
        foreach (StairPiece piece in added)
            reach = Mathf.Max(reach, Vector2.Distance(new Vector2(piece.Position.x, piece.Position.z), path[end]) + StairLayout.PieceRun / 2f + OnRoad);
        int at = end + step;
        while (at + step >= 0 && at + step < path.Count && Vector2.Distance(path[at], path[end]) < reach) at += step;
        return Mathf.Clamp(at, 0, path.Count - 1);
    }

    /// <summary>Layouts refused this generation over their own walk within a walker's headroom (StairLayout.OverItsOwnWalk, in
    /// <see cref="Blocked"/> and StairKeepOut.WalkRefusal).</summary>
    public static int OverItsOwnWalkRefused;

    /// <summary>A refusal in words, for the log.</summary>
    internal static string Said(Refusal why) => why switch
    {
        Refusal.None => "laid",
        Refusal.NotReached => "not reached",
        Refusal.WaterOrLocation => "water or a location",
        Refusal.ExcludedZone => ExcludedZone,
        Refusal.OnItsRoad => "on its road",
        Refusal.OnAnotherStaircase => "on another staircase",
        Refusal.AcrossItsRoad => AcrossItsRoad,
        Refusal.OntoAnotherRoad => FootOntoAnotherRoad,
        Refusal.InAStructure => StairKeepOut.InABody,
        Refusal.OverItsOwnWalk => StairLayout.OverItsOwnWalkSaid,
        Refusal.LoneShortFlight => LoneShortFlightSaid,
        _ => "beside a road",
    };

    /// <summary>With DevBuild.RoadsLog: layouts tried this generation, by what became of them.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Rejections = new();

    /// <summary>With DevBuild.RoadsLog: roads that gave up all their stairs this generation, by the staircase
    /// that stopped them.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> LayFailures = new();

    /// <summary>With DevBuild.RoadsLog: the first refusals of a generation, described, for the log.</summary>
    private static int s_described;

    /// <summary>Lay gives up the road's stairs: <paramref name="what"/>, then the refusal and <paramref name="after"/>,
    /// tallied with DevBuild.RoadsLog (no string is built without it).</summary>
    private static List<RoadStairSpan>? Fail(string what, Refusal? why = null, string after = "")
    {
        if (DevBuild.RoadsLog) LayFailures.AddOrUpdate(what + (why is Refusal r ? Said(r) : "") + after, 1, (_, n) => n + 1);
        return null;
    }

    /// <summary>
    /// Whether a staircase over path[from..to] runs beside a road (within <see cref="RoadBeside.Current"/>, at the road width
    /// setting) at that road's height for <see cref="RoadBeside.MostStairPieces"/> or more walked pieces in a row, away from its own ends (at -5853,5918 a staircase ran parallel to a road, mostly flat pieces:
    /// better to connect further up the road, or avoid running parallel even if it costs POIs). Its own
    /// road outside the stretch (at the ground's height) and the network's roads count.
    /// </summary>
    internal static bool BesideARoad(StairPlan plan, List<Vector2> path, int from, int to, Func<float, float, float> ground,
        IReadOnlyList<RoadCrossing>? crossings = null, IReadOnlyList<RoadStairSpan>? before = null)
    {
        Vector2 a = path[from], b = path[to];
        float reach = RoadBeside.Current;
        int run = 0;
        foreach (StairPiece piece in plan.Pieces)
        {
            if (piece.Kind != StairPieceKind.Stair && piece.Kind != StairPieceKind.Landing) continue;
            var p = new Vector2(piece.Position.x, piece.Position.z);
            float top = StairLayout.TopSurface(piece);
            if (Vector2.Distance(p, a) <= reach || Vector2.Distance(p, b) <= reach) { run = 0; continue; }
            bool beside = false;
            for (int i = 1; i < path.Count && !beside; i++)
            {
                if (i > from && i <= to) continue;
                if (OnStructureCrossing(i, crossings) || OnStairSpan(i, before)) continue;
                if (Geometry2D.DistanceToSegment(p, path[i - 1], path[i]) >= reach) continue;
                Vector2 q = Vector2.Lerp(path[i - 1], path[i], 0.5f);
                beside = RoadBeside.AtItsHeight(ground(q.x, q.y), top);
            }
            if (!beside) beside = RoadBeside.NearAtItsHeight(p, top);
            run = beside ? run + 1 : 0;
            if (run >= RoadBeside.MostStairPieces) return true;
        }
        return false;
    }

    /// <summary>Why a staircase's layout could not be laid (<see cref="Usable"/>).</summary>
    internal enum Refusal { None, NotReached, WaterOrLocation, ExcludedZone, OnItsRoad, OnAnotherStaircase, BesideARoad, AcrossItsRoad, OntoAnotherRoad, InAStructure, OverItsOwnWalk, LoneShortFlight }

    /// <summary>
    /// What a lay of a road's staircases ended on where it could not lay them (<see cref="Lay"/>), or a laid staircase refused
    /// across its road once the road is planned (<see cref="Refuse"/>): a result, one per lay, filled as the lay goes and handed
    /// back to whoever holds it (RoadNetworkGenerator.RoadPlan.StairsRefused), never left on the thread (no ambient
    /// or static state carries a fact between calls).
    /// </summary>
    internal sealed class LayRefusal
    {
        /// <summary>Where none could be laid because a stretch's last layout (its own, or the one merged over two) was not
        /// usable, that layout; null for every other refusal and a lay that passed (StairPlan.OutOfBudget read on it,
        /// RoadNetworkGenerator.RoadPlan.StairsOutOfBudget).</summary>
        public StairPlan? Plan;
        /// <summary>Why the last layout or addition the lay judged was refused (<see cref="Usable"/>, <see cref="AddedFits"/>, the
        /// commit's checks), <see cref="Refusal.None"/> where none was.</summary>
        public Refusal Why;
        /// <summary>The path indices of the stretch whose staircase could not be laid (a merge's whole stretch where it was
        /// merging): the stretch the road's next search closes to stairs.</summary>
        public (int from, int to) Stretch;
        /// <summary>The stretch (its index among the path's stretches) the lay was laying when it gave up: the one
        /// <see cref="Lay"/> lays again kept where the search put it, or shaped.</summary>
        internal int StretchIndex;
        /// <summary>The ridge pair (its first stretch) the stretch the lay is laying is laid in top to top, -1 for none.</summary>
        internal int RidgePair = -1;
        /// <summary>Whether that ridge pair's top is wider than a rest (<see cref="TopWiderThanARest"/>).</summary>
        internal bool RidgePairWide;
        /// <summary>Whether the lay ended on a ridge pair that could neither BuildDown, JoinCrest nor Merge (CrestStubs).</summary>
        internal bool CrestStub;

        /// <summary>A layout or addition judged <paramref name="why"/>: kept as the lay's last refusal unless it passed.</summary>
        internal void Judged(Refusal why)
        {
            if (why != Refusal.None) Why = why;
        }
    }

    /// <summary>Pieces this close to where two staircases meet head-on may touch.</summary>
    public const float MeetReach = 3f;
    /// <summary>A road end this close to a walked piece of a laid staircase is on it.</summary>
    public const float OnStairReach = 4f;

    /// <summary>The walking surface at a walked piece's centre.</summary>
    internal static float Surface(StructurePiece piece)
    {
        if (piece.Kind == StructurePieceKind.StairStep) return piece.Position.y + StairLayout.StepMiddle;
        return piece.Position.y + StairKit.FloorTopOf(piece.Prefab);
    }

    /// <summary>Walked pieces closer than this across, and this close in height, are one inside the other.</summary>
    public const float StairOverlap = 1.8f;

    /// <summary>Whether a walked piece lies inside a walked piece of this road's
    /// earlier staircases or of one already in the network.</summary>
    private static bool OverStairs(StairPlan plan, List<RoadStairSpan> before, Vector2? meet)
    {
        var others = new List<Vector3>();
        foreach (RoadStairSpan span in before)
            foreach (StairPiece p in span.Plan.Pieces)
                if (p.Kind != StairPieceKind.Support) others.Add(p.Position);
        // The laid staircases near any of its pieces, read once: asked piece by piece, every
        // candidate layout on every island worker took the shared lock once a piece.
        var walked = new List<Vector2>();
        foreach (StairPiece piece in plan.Pieces)
            if (piece.Kind != StairPieceKind.Support) walked.Add(new Vector2(piece.Position.x, piece.Position.z));
        List<StructurePiece> laid = StairStructures.PiecesNearAny(walked, StairOverlap);
        foreach (StairPiece piece in plan.Pieces)
        {
            if (piece.Kind == StairPieceKind.Support) continue;
            var at = new Vector2(piece.Position.x, piece.Position.z);
            // Where two staircases meet head-on their last pieces touch.
            if (meet.HasValue && Vector2.Distance(at, meet.Value) <= MeetReach) continue;
            foreach (Vector3 o in others)
                if (Vector2.Distance(at, new Vector2(o.x, o.z)) < StairOverlap && FloatBits.Abs(o.y - piece.Position.y) < 2f)
                {
                    if (DevBuild.RoadsLog) Describe($"{piece.Kind} at {piece.Position} inside this road's earlier staircase piece at {o} ({before.Count} before, meet {meet})");
                    return true;
                }
            foreach (StructurePiece o in laid)
                if (o.Kind != StructurePieceKind.StairSupport && FloatBits.Abs(o.Position.y - piece.Position.y) < 2f
                    && Vector2.Distance(at, new Vector2(o.Position.x, o.Position.z)) < StairOverlap)
                {
                    if (DevBuild.RoadsLog) Describe($"{piece.Kind} at {piece.Position} inside laid staircase piece {o.Kind} at {o.Position}");
                    return true;
                }
        }
        return false;
    }

    /// <summary>Lowest road surface height whose pass-under headroom box (BridgeStructures.PassUnderTop) meets a piece underside
    /// at <paramref name="bodyLow"/> (shared by <see cref="RoadHeadroomRange"/> and <see cref="RoadClearance"/>).</summary>
    internal static float RoadHeadroomLowest(float bodyLow) => bodyLow - BridgeStructures.PassUnderTop(0f) + 1e-3f;

    /// <summary>The road surface heights whose pass-under walking box (RockClearances.Bottom to BridgeStructures.PassUnderTop,
    /// 2.00 m clear) meets <paramref name="body"/> (StairKeepOut.BodyOf): a walked piece's underside under the road's pass-under
    /// box top (or the road above it, in its fill); a support anywhere in the box. Shared by <see cref="OverRoad"/> and
    /// <see cref="FlightUnderOf"/>.</summary>
    internal static void RoadHeadroomRange(in StairKeepOut.Box body, bool isSupport, out float lowest, out float highest)
    {
        lowest = RoadHeadroomLowest(body.Low);
        highest = isSupport ? body.High - RockClearances.Bottom(0f) - 1e-3f : float.PositiveInfinity;
    }

    /// <summary>Whether a road standing at <paramref name="roadHeight"/> has its walking box met by <paramref name="body"/>
    /// (<see cref="RoadHeadroomRange"/>).</summary>
    internal static bool BodyInRoadHeadroom(in StairKeepOut.Box body, bool isSupport, float roadHeight)
    {
        RoadHeadroomRange(body, isSupport, out float lowest, out float highest);
        return roadHeight > lowest && roadHeight < highest;
    }

    /// <summary>
    /// Whether a piece of the staircase stands on or over the road it joins, or a road in the network, away from the two
    /// junctions, where that road does not keep a player's headroom under it: the one pass-under rule
    /// (BridgeStructures.PassUnder's): the road's walking box at its surface there (RockClearances.Bottom to
    /// RockClearances.Top) meets the piece's body (StairKeepOut.BodyOf, as laid). A walked piece passes only wholly over that box
    /// (an arch or a cornice over the road); a support meets it wherever it stands on the road. At a junction, within the joining
    /// step of a road's end at its level, where a staircase meets its road is the ring's (<see cref="RoadEndRing"/>).
    /// </summary>
    /// <param name="where">Offline bench only (the verdicts dump): where the first piece on a road stands, said.</param>
    /// <param name="world">With <paramref name="rules"/>, where a walked piece passes over a road: the world its kit dresses it in
    /// (StairStructures.Dressing on the finished ground, as its road's support verdict reads it, StairStructures.Refusal), whose
    /// supports (walls, columns, arches, cornices) are judged as the plan's own are. Null: the plan's pieces alone (a test).</param>
    internal static bool OverRoad(StairPlan plan, List<Vector2> path, int from, int to, Func<float, float, float> ground, List<string>? where = null,
        WorldGenerator? world = null, RoadRules? rules = null, IReadOnlyList<RoadCrossing>? crossings = null, IReadOnlyList<RoadStairSpan>? before = null)
    {
        Vector2 a = path[from], b = path[to];
        float ha = ground(a.x, a.y), hb = ground(b.x, b.y);
        // An approach's path[from..to] is the road's end alone: its one end is its foot (or, laid down from the road, its
        // top), tested once.
        JoinEnds ends = JoinEnds.Of(plan, path, from, to, ground);
        bool passesOver = false;
        foreach (StairPiece piece in plan.Pieces)
        {
            bool support = piece.Kind == StairPieceKind.Support;
            var p = new Vector2(piece.Position.x, piece.Position.z);
            // Its top walking surface: a stair rises a step from its base.
            float top = StairLayout.TopSurface(piece);
            // Only the joining step (and its sunk step) may stand on the road, at the foot and at a road staircase's top
            // (an approach's path[from..to] is the road's end alone); near a junction, only at the road's level there (a
            // support there, under the joining pieces).
            if (ends.Joins(p, support, top)) continue;
            if (Meets(StairRun.LaidPiece(piece), support, piece.Kind.ToString(), top)) return true;
        }
        // A walked piece over a road with a player's headroom under it is held up by its kit's dressing (StairStructures.Dressing):
        // its supports are judged by the same rule, read only where one passes (the dressing is laid once, here).
        if (!passesOver || world == null || rules == null) return false;
        StairRun run = StairRun.FromPlan(a, b, WidthOf(plan), plan, StairKit.Named(plan.Kit));
        foreach (StructurePiece dressed in StairStructures.Dressing(run, world, StructureGround.Vertices(world, rules), new StairSupport.Shortfall(), false))
        {
            if (dressed.Kind != StructurePieceKind.StairSupport) continue;
            var p = new Vector2(dressed.Position.x, dressed.Position.z);
            if (ends.Joins(p, true, dressed.Position.y)) continue;
            if (Meets(dressed, true, "dressed support", dressed.Position.y)) return true;
        }
        return false;

        // The piece's body, and the road surfaces whose walking box meets it (BridgeStructures.PassUnder's rule): a walked
        // piece's underside under a road's box top, or the road above it (in its fill); a support anywhere in the box.
        bool Meets(StructurePiece laid, bool isSupport, string kind, float top)
        {
            var p = new Vector2(laid.Position.x, laid.Position.z);
            StairKeepOut.Box body = StairKeepOut.BodyOf(laid);
            RoadHeadroomRange(body, isSupport, out float lowest, out float highest);
            bool InBox(float road) => road > lowest && road < highest;
            for (int i = 1; i < path.Count; i++)
            {
                if (i > from && i <= to) continue; // the stretch the staircase replaces
                if (OnStructureCrossing(i, crossings) || OnStairSpan(i, before)) continue; // a structure deck span or earlier staircase, not ground road
                if (!OnRoadSegment(p, path[i - 1], path[i])) continue;
                if (!InBox(SurfaceAlong(p, path[i - 1], path[i], ground)))
                {
                    passesOver |= !isSupport;
                    continue;
                }
                where?.Add(FormattableString.Invariant($"{kind} {Vector2.Distance(p, a):F1} m from a {Vector2.Distance(p, b):F1} from b {top - ha:F1} over a {top - hb:F1} over b on segment {(i <= from ? "before" : "after")} {(i <= from ? from - i + 1 : i - to)} off {Geometry2D.DistanceToSegment(p, path[i - 1], path[i]):F1}"));
                if (DevBuild.RoadsLog)
                    Describe($"{kind} at {p} y {laid.Position.y:F2} on road {path[i - 1]}->{path[i]} (segment {i}, stair {from}..{to} of {path.Count}, ends {a} {ha:F2} {b} {hb:F2})");
                return true;
            }
            // Nor on a road already in the network: checked against its own road
            // only, a staircase was laid across another (broken stairs, overlapping roads).
            if (!RoadSpatialGrid.IsInitialized) return false;
            if (RoadSpatialGrid.TryGetRoadWithin(p, OnRoad, out Vector2 other, minHeight: lowest, maxHeight: highest))
            {
                where?.Add(FormattableString.Invariant($"{kind} {Vector2.Distance(p, a):F1} m from a {Vector2.Distance(p, b):F1} from b on a network road {Vector2.Distance(p, other):F1} off"));
                if (DevBuild.RoadsLog) Describe($"{kind} at {p} on a network road at {other}");
                return true;
            }
            if (!isSupport && RoadSpatialGrid.TryGetRoadWithin(p, OnRoad, out _)) passesOver = true;
            return false;
        }
    }

    /// <summary>A laid staircase as a road under or beside it reads it (<see cref="FlightUnderOf"/>, <see cref="OnAFlight"/>,
    /// RoadPathfinder.UnderStaircases): its walked pieces, its foot and top rows where a road may meet it, and its support
    /// bodies (layout supports in <see cref="StairRun.Pieces"/> and dressed supports from BuiltStairs.Of when already built,
    /// else StairStructures.Dressing, read through StairKeepOut.BodyOf and StairKeepOut.OfPieces).</summary>
    internal sealed class FlightUnder
    {
        public readonly (Vector2 p, float surface, StairKeepOut.Box body)[] Walked;
        public readonly (Vector2 p, float surface)[] Ends;
        public readonly StairKeepOut? Supports;
        public readonly float MinX, MaxX, MinZ, MaxZ;

        public FlightUnder(StairRun run, WorldGenerator? world, RoadRules rules, BuiltStair? saved)
        {
            var walked = new List<(Vector2 p, float surface, StairKeepOut.Box body)>();
            var supportPieces = new List<StructurePiece>();
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
            foreach (StructurePiece piece in run.Pieces)
            {
                if (piece.Kind == StructurePieceKind.StairSupport) { supportPieces.Add(piece); continue; }
                var p = new Vector2(piece.Position.x, piece.Position.z);
                float surface = Surface(piece);
                StairKeepOut.Box body = StairKeepOut.BodyOf(piece);
                walked.Add((p, surface, body));
                low = Mathf.Min(low, surface);
                high = Mathf.Max(high, surface);
                minX = Mathf.Min(minX, p.x - OnRoad); maxX = Mathf.Max(maxX, p.x + OnRoad);
                minZ = Mathf.Min(minZ, p.y - OnRoad); maxZ = Mathf.Max(maxZ, p.y + OnRoad);
            }
            if (saved != null)
            {
                foreach (StructurePiece built in saved.PiecesForPlan())
                    if (built.Kind == StructurePieceKind.StairSupport) supportPieces.Add(built);
            }
            else if (world != null)
            {
                foreach (StructurePiece dressed in StairStructures.Dressing(run, world, StructureGround.Vertices(world, rules), new StairSupport.Shortfall(), false))
                    if (dressed.Kind == StructurePieceKind.StairSupport) supportPieces.Add(dressed);
            }
            Supports = supportPieces.Count > 0 ? StairKeepOut.OfPieces(supportPieces) : null;
            if (Supports != null)
                foreach (StairKeepOut.Box b in Supports.Boxes)
                {
                    Vector2 v = new(-b.U.y, b.U.x);
                    float ex = FloatBits.Abs(b.U.x) * b.HalfU + FloatBits.Abs(v.x) * b.HalfV + RoadConstants.RoadWidth;
                    float ez = FloatBits.Abs(b.U.y) * b.HalfU + FloatBits.Abs(v.y) * b.HalfV + RoadConstants.RoadWidth;
                    minX = Mathf.Min(minX, b.Centre.x - ex); maxX = Mathf.Max(maxX, b.Centre.x + ex);
                    minZ = Mathf.Min(minZ, b.Centre.y - ez); maxZ = Mathf.Max(maxZ, b.Centre.y + ez);
                }
            var ends = new List<(Vector2 p, float surface)>();
            bool flat = high - low <= 0.1f;
            bool hasEnds = (run.From - run.To).sqrMagnitude > 1e-4f;
            foreach (var w in walked)
            {
                if (!(w.surface <= low + 0.1f || w.surface >= high - 0.1f)) continue;
                if (flat && hasEnds && Vector2.Distance(w.p, run.From) > StairLayout.PieceRun && Vector2.Distance(w.p, run.To) > StairLayout.PieceRun) continue;
                ends.Add((w.p, w.surface));
            }
            Walked = walked.ToArray();
            Ends = ends.ToArray();
            MinX = minX; MaxX = maxX; MinZ = minZ; MaxZ = maxZ;
        }

        public bool AtEnd(Vector2 q, float h)
        {
            foreach (var e in Ends)
                if (Vector2.Distance(e.p, q) <= JoiningStep && FloatBits.Abs(e.surface - h) <= JunctionHeight) return true;
            return false;
        }

        public bool MeetsPoint(Vector2 q, float h, float width, Vector2 dir)
        {
            if (q.x < MinX || q.x > MaxX || q.y < MinZ || q.y > MaxZ) return false;
            if (AtEnd(q, h)) return false;
            foreach (var w in Walked)
                if (Vector2.Distance(q, w.p) < OnRoad && w.surface >= h - JunctionHeight && BodyInRoadHeadroom(w.body, isSupport: false, h))
                    return true;
            return Supports != null && Supports.MetAt(BridgeStructures.WalkBox(q, h, width, dir), out _) != null;
        }
    }

    private sealed class FlightUnderEntry
    {
        public readonly int Count;
        public readonly Surroundings Near;
        public readonly WorldGenerator? World;
        public readonly object? Dresser;
        public readonly BuiltStair? Saved;
        public readonly RoadRules Rules;
        public readonly FlightUnder Bodies;
        public FlightUnderEntry(int count, WorldGenerator? world, object? dresser, BuiltStair? saved, RoadRules rules, Surroundings near, FlightUnder bodies)
        {
            Count = count; World = world; Dresser = dresser; Saved = saved; Rules = rules; Near = near; Bodies = bodies;
        }
    }

    /// <summary>What a staircase's dressing, or a bridge's plan, reads round it, as it stood when this was made (before it): its box
    /// and <see cref="Reach"/> round it.</summary>
    internal sealed class Surroundings
    {
        /// <summary>A zone's width: past anything a structure's supports stand on or a staircase meets end to end.</summary>
        private const float Reach = 64f;
        private readonly Vector2 m_low, m_high;
        private readonly int m_changes;
        private volatile int m_version;
        /// <summary>The places standing there for the search that asked (RoadLocationProtection.UseKeepOutOverlay).</summary>
        private readonly RoadLocationProtection.LineRead m_places;

        internal Surroundings(StairRun run) : this(BoxOf(run)) { }

        internal Surroundings((Vector2 low, Vector2 high) box)
        {
            var (low, high) = box;
            var reach = new Vector2(Reach, Reach);
            m_low = low - reach; m_high = high + reach;
            m_places = RoadLocationProtection.LineRead.PlacesWithin(m_low, m_high);
            m_version = StructureGround.Version;
            m_changes = StructureGround.ChangesNear(m_low, m_high);
        }

        /// <summary>Whether nothing changed there since (StructureGround.ChangesNear), however much elsewhere, and the places standing there for
        /// the search asking are the same.</summary>
        internal bool Stand
        {
            get
            {
                if (!m_places.Unchanged()) return false;
                int version = StructureGround.Version;
                if (m_version == version) return true;
                if (StructureGround.ChangesNear(m_low, m_high) != m_changes) return false;
                m_version = version;
                return true;
            }
        }
    }

    private sealed class FlightUnderSlot
    {
        public volatile FlightUnderEntry? Entry;
    }

    private static volatile System.Runtime.CompilerServices.ConditionalWeakTable<StairRun, FlightUnderSlot> s_flightUnder = new();

    /// <summary>Cached <see cref="FlightUnder"/> for a laid staircase: built once per run, saved built site, world, dresser,
    /// rules (but for their searches' budgets, which no laid staircase reads), and what is near it (StructureGround.ChangesNear: the ground held, roads and staircases joining or taken back; the places standing there for a search) while its
    /// layout pieces stand; held weakly so temporary candidate runs are GC-eligible, and invalidated on StairStructures.Reset /
    /// Swap / Replace, StairKeepOut.Reset, a generation's settling, and whenever BuiltStairs.Of changes.</summary>
    internal static FlightUnder FlightUnderOf(StairRun run, WorldGenerator? world, RoadRules rules)
    {
        int count = run.Pieces.Count;
        BuiltStair? saved = BuiltStairs.Of(run);
        object? dresser = saved == null && world != null ? StairStructures.Dressing : null;
        FlightUnderSlot slot = s_flightUnder.GetOrCreateValue(run);
        FlightUnderEntry? known = slot.Entry;
        if (known != null && known.Count == count && ReferenceEquals(known.Saved, saved)
            && (saved != null || (ReferenceEquals(known.World, world) && ReferenceEquals(known.Dresser, dresser)
                && (world == null || known.Near.Stand) && known.Rules.SameButEffort(rules))))
            return known.Bodies;
        var near = new Surroundings(run);
        var built = new FlightUnder(run, world, rules, saved);
        slot.Entry = new FlightUnderEntry(count, world, dresser, saved, rules, near, built);
        return built;
    }

    /// <summary>The box a staircase's ends and pieces stand in.</summary>
    internal static (Vector2 low, Vector2 high) BoxOf(StairRun run)
    {
        float minX = Mathf.Min(run.From.x, run.To.x), maxX = Mathf.Max(run.From.x, run.To.x);
        float minZ = Mathf.Min(run.From.y, run.To.y), maxZ = Mathf.Max(run.From.y, run.To.y);
        foreach (StructurePiece piece in run.Pieces)
        {
            minX = Mathf.Min(minX, piece.Position.x); maxX = Mathf.Max(maxX, piece.Position.x);
            minZ = Mathf.Min(minZ, piece.Position.z); maxZ = Mathf.Max(maxZ, piece.Position.z);
        }
        return (new Vector2(minX, minZ), new Vector2(maxX, maxZ));
    }

    /// <summary>Forget every laid staircase's cached pass-under bodies (StairStructures.Reset / Replace, a generation's settling, StairKeepOut.Reset).</summary>
    internal static void ForgetFlightBodies() => s_flightUnder = new();

    /// <summary>Forget one laid staircase's cached pass-under bodies (StairStructures.Swap).</summary>
    internal static void ForgetFlightBody(StairRun run) => s_flightUnder.Remove(run);

    /// <summary>
    /// Whether a road, its <paramref name="points"/> standing at <paramref name="heights"/>, runs on or under a walked piece or
    /// dressed support of a staircase standing in the network (<see cref="StairStructures"/>): asked of the one pass-under judge
    /// (<see cref="FlightUnderOf"/>: walked pieces and dressed supports via StairStructures.Dressing / StairKeepOut.BodyOf against
    /// the road's player headroom box, RockClearances). The other half of <see cref="OverRoad"/>, which holds a staircase off the
    /// roads laid before it: this holds a road off the staircases laid before it, and RoadPathfinder.UnderStaircases asks the
    /// exact same judge in the search. As there, the road may run on under the joining pieces only where it meets the run's end:
    /// its points within <see cref="JoiningStep"/> of the foot or top row, level with it.
    /// <paramref name="at"/>: the first road point on the flight.
    /// </summary>
    internal static bool OnALaidFlight(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, out Vector2 at,
        WorldGenerator? world = null, RoadRules? rules = null) =>
        OnAFlight(StairStructures.Runs, points, heights, out at, world, rules) != null;

    /// <summary><see cref="OnALaidFlight"/> against <paramref name="runs"/> too: staircases laid with the road, not yet in
    /// the network.</summary>
    internal static bool OnAFlight(IReadOnlyList<StairRun> runs, IReadOnlyList<Vector2> points, IReadOnlyList<float> heights,
        WorldGenerator? world = null, RoadRules? rules = null) =>
        OnALaidFlight(points, heights, out _, world, rules) || OnAFlight(runs, points, heights, out _, world, rules) != null;

    /// <summary><see cref="OnALaidFlight"/> against <paramref name="runs"/>: the first run the road is on or under the
    /// flight or dressed supports of, or null.</summary>
    private static StairRun? OnAFlight(IReadOnlyList<StairRun> runs, IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, out Vector2 at,
        WorldGenerator? world = null, RoadRules? rules = null)
    {
        at = default;
        if (points.Count == 0) return null;
        WorldGenerator? w = world ?? RoadNetworkGenerator.GenerationWorld;
        RoadRules r = rules ?? RoadRules.OfNetwork;
        float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (Vector2 q in points)
        {
            minX = Mathf.Min(minX, q.x); maxX = Mathf.Max(maxX, q.x);
            minZ = Mathf.Min(minZ, q.y); maxZ = Mathf.Max(maxZ, q.y);
        }
        foreach (StairRun run in runs)
        {
            // One standing far off is passed over before its bodies are worked out.
            if (Mathf.Max(run.From.x, run.To.x) + RunReachMost < minX || Mathf.Min(run.From.x, run.To.x) - RunReachMost > maxX
                || Mathf.Max(run.From.y, run.To.y) + RunReachMost < minZ || Mathf.Min(run.From.y, run.To.y) - RunReachMost > maxZ) continue;
            FlightUnder flight = FlightUnderOf(run, w, r);
            if (flight.MaxX < minX || flight.MinX > maxX || flight.MaxZ < minZ || flight.MinZ > maxZ) continue;
            for (int i = 0; i < points.Count; i++)
            {
                if (!flight.MeetsPoint(points[i], heights[i], RoadConstants.RoadWidth, DirectionAt(points, i))) continue;
                at = points[i];
                return run;
            }
        }
        return null;
    }

    /// <summary>No piece or support of a staircase stands further than this from the box round its two ends, metres.</summary>
    internal const float RunReachMost = 192f;

    private static Vector2 DirectionAt(IReadOnlyList<Vector2> points, int i)
    {
        if (points.Count < 2) return new Vector2(1f, 0f);
        Vector2 d = points[Mathf.Min(i + 1, points.Count - 1)] - points[Mathf.Max(i - 1, 0)];
        float m = d.magnitude;
        return m > 1e-4f ? d * (1f / m) : new Vector2(1f, 0f);
    }

    /// <summary>What the plan stands in, by its walked line and every piece body and cut, if anything: "water at (x, z)" or
    /// "another location at (x, z)" (the refusal says what it hit, and where).</summary>
    /// <param name="ground">The ground the plan is laid on, when known (a placed approach's real
    /// ground): water is judged by it, not by the world generator's height, which at a shore can be
    /// metres lower (TrollCave02 at -1793,6330: refused for "water" 12 m from the cave where
    /// the real ground stood at 31.7, above the sea).</param>
    /// <summary>What a walked piece at <paramref name="p"/>, the one before it at <paramref name="last"/>, stands in (<see cref="Blocked"/>'s
    /// walked line, the one rule: water by <see cref="RoadWater.BuiltDry"/>, another location within <see cref="LocationMargin"/>), or
    /// null.</summary>
    internal static string? WalkedPieceBlocked(Vector2 last, Vector2 p, WorldGenerator world, Vector2? location, Func<float, float, float>? ground)
    {
        if (!RoadWater.BuiltDry(ground != null ? ground(p.x, p.y) : RoadWater.Ground(world, p)))
            return FormattableString.Invariant($"water at ({p.x:F1}, {p.y:F1})");
        if (RoadLocationProtection.BlocksSegment(last, p, LocationMargin, new RoadLocationProtection.Targets(null, location)))
            return FormattableString.Invariant($"another location at ({p.x:F1}, {p.y:F1})");
        return null;
    }

    /// <summary>Allocation-free predicate mirror of <see cref="WalkedPieceBlocked"/> for a single walked lane centre
    /// against dry planning ground and location footprints (used by <see cref="StairLayout.LaneKeep"/>).</summary>
    internal static bool WalkedPointClear(Vector2 p, WorldGenerator world, GroundScratch? scratch = null)
    {
        float h = scratch != null ? GroundAt(scratch, p.x, p.y, world) : GroundAt(p.x, p.y, world);
        return RoadWater.BuiltDry(h) && !RoadLocationProtection.BlocksSegment(p, p, LocationMargin, default);
    }

    /// <summary>Staircases refused this generation for a body laid in the room beyond an end (<see cref="BeyondMet"/>); log only.</summary>
    internal static int BeyondBlocked;

    /// <summary>What laid body stands in the room beyond every way off one of <paramref name="plan"/>'s ends has (StairEnds.End.Beyond:
    /// the room beyond each edge the walker steps off by onto the ground), read by
    /// <paramref name="keepOut"/> (StairKeepOut: other staircases' walks, railings and supports, structures' bodies) as a staircase's
    /// walking boxes are; null where none does: one way off clear keeps the end, as the end reader keeps any way off it finds (and an
    /// end with nothing to keep out, StairEnds.End.Beyond null: onto a road, joined to the next staircase, no way off, or floors laid
    /// past reaching its zone). The first body met is said.</summary>
    internal static string? BeyondMet(StairPlan plan, StairKeepOut keepOut, Func<float, float, float> ground, RoadRules rules)
    {
        if (!keepOut.MayMeetBeyond(plan, rules)) return null;
        var (top, foot) = Ends(plan, AfterItsCuts(plan, ground), rules);
        foreach (StairEnds.End? end in new[] { top, foot })
        {
            if (end?.Beyond is not { Count: > 0 } ways) continue;
            string? first = null;
            foreach (StairClearance[] boxes in ways)
            {
                string? met = keepOut.FirstMet(boxes);
                if (met == null) { first = null; break; }
                first ??= met;
            }
            if (first != null) return $"{StairEnds.NoRoomBeyond} ({(end.Top ? "top" : "foot")}): {first}";
        }
        return null;
    }

    internal static string Blocked(StairPlan plan, WorldGenerator world, RoadRules rules, Vector2? location = null, Func<float, float, float>? ground = null)
        => Blocked(plan, world, out _, rules, location, ground, beyond: false);

    /// <param name="beyond">Whether the room beyond its ends is kept out of the bodies too (a whole plan; not a finish's added
    /// pieces alone, the five-argument overload's).</param>
    /// <param name="verdictOnly">Whether only blocked or not is read (a deck flight's price, StructureEnds.ShortFlight): its walked
    /// line and the ground under it are asked before the bodies, the room beyond its ends and its own walk, the cheap checks that
    /// refuse most first. The verdict is the same either way; the refusal said may be another of those it meets.</param>
    internal static string Blocked(StairPlan plan, WorldGenerator world, out Refusal why, RoadRules rules, Vector2? location = null,
        Func<float, float, float>? ground = null, bool keptGroundFirst = false, StairKeepOut? keepOut = null, bool beyond = true,
        bool verdictOnly = false, bool straight = false)
    {
        // Every staircase's walk, not a deck flight's alone, out of the bodies laid before it (StairKeepOut.ForWalk): those where it, or
        // the room beyond its ends, stands.
        keepOut ??= StairKeepOut.ForLaid(plan, world, rules);
        if (verdictOnly)
        {
            if (OnTheGround(plan, world, out why, location, ground, groundRead: false) is string onGround) return onGround;
            return InBodies(plan, world, out why, rules, ground, keepOut, beyond, straight) ?? "";
        }
        if (InBodies(plan, world, out why, rules, ground, keepOut, beyond, straight) is string inBodies) return inBodies;
        // The placed approach has always asked this first while avoiding zones. Keep that ordering, and reuse the answer.
        bool groundRead = keptGroundFirst && NetworkCutoff.AvoidsAny;
        if (groundRead && GroundRefusal(plan, out _, location) != null)
        {
            why = Refusal.ExcludedZone;
            return ExcludedZone;
        }
        return OnTheGround(plan, world, out why, location, ground, groundRead) ?? "";
    }

    /// <summary><see cref="Blocked"/>'s bodies: what of <paramref name="keepOut"/> its walking boxes, or the room beyond its ends,
    /// meet, or its own walk over its lower rows; null where none.</summary>
    private static string? InBodies(StairPlan plan, WorldGenerator world, out Refusal why, RoadRules rules, Func<float, float, float>? ground,
        StairKeepOut? keepOut, bool beyond, bool straight = false)
    {
        // Every walking box of its layout (steps, floors, fillers: StairClearance) out of a structure's bodies
        // (StairKeepOut, the bodies its search kept its walk out of as it expanded); a railing, rail or support may pass through them.
        if (keepOut?.FirstMet(plan.Clearances) is string inAPier)
        {
            why = Refusal.InAStructure;
            return inAPier;
        }
        // The room beyond each end the walker steps off by (StairEnds.RoomBeyond: free of any laid
        // piece, other staircases', structures' and railings), out of the same bodies, its ends read as the end reader reads them
        // (TopEnd, FootEnd, on the ground its own cuts leave). A body overhead with a walker's headroom (a viaduct's deck over a
        // road or a staircase passing under it) meets no walking box.
        if (beyond && keepOut != null && BeyondMet(plan, keepOut, ground ?? PlanningGround(world), rules) is string cramped)
        {
            DevBuild.Count(ref BeyondBlocked);
            why = Refusal.InAStructure;
            return cramped;
        }
        // Its own walk: over its own lower rows only with a walker's headroom (StairLayout.OverItsOwnWalk).
        // A single-heading straight flight advances monotonically one piece-run per row and cannot overlap its own walk.
        if (!straight && StairLayout.OverItsOwnWalk(plan, out string ownWalk) is Vector2 over)
        {
            DevBuild.Count(ref OverItsOwnWalkRefused);
            why = Refusal.OverItsOwnWalk;
            if (DevBuild.RoadsLog) Describe(FormattableString.Invariant($"own walk: {ownWalk} at ({over.x:F1}, {over.y:F1})"));
            return FormattableString.Invariant($"{StairLayout.OverItsOwnWalkSaid}: {ownWalk} at ({over.x:F1}, {over.y:F1})");
        }
        why = Refusal.None;
        return null;
    }

    /// <summary><see cref="Blocked"/>'s ground: its walked line out of water and every location's footprint, then (unless
    /// <paramref name="groundRead"/>: asked already) its pieces and the ground under them; null where it stands clear.</summary>
    private static string? OnTheGround(StairPlan plan, WorldGenerator world, out Refusal why, Vector2? location, Func<float, float, float>? ground,
        bool groundRead)
    {
        why = Refusal.WaterOrLocation;
        Vector2? last = null;
        foreach (StairPiece piece in plan.Pieces)
        {
            if (piece.Kind != StairPieceKind.Stair && piece.Kind != StairPieceKind.Landing) continue;
            var p = new Vector2(piece.Position.x, piece.Position.z);
            if (WalkedPieceBlocked(last ?? p, p, world, location, ground) is string hit) return hit;
            last = p;
        }
        // By its bodies and the ground its pieces stand on, every piece of its layout, as a bridge's are (the one ground
        // owner, NetworkGround.StructureRefusal): its walked pieces' line keeps its margin above; its supports and fillers and
        // the ground under them keep out of every location but its own, and out of every zone the network goes round, too.
        if (!groundRead && GroundRefusal(plan, out Vector2 inside, location) is string refused)
        {
            // Another location's footprint is a location, as the walked line's check says; a zone the network goes round is kept ground.
            why = refused.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal) ? Refusal.WaterOrLocation : Refusal.ExcludedZone;
            return FormattableString.Invariant(
                $"{(refused.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal) ? "another location" : "a zone the network goes round")} at ({inside.x:F1}, {inside.y:F1}): {refused}");
        }
        why = Refusal.None;
        return null;
    }

    private static void Describe(string what)
    {
        if (System.Threading.Interlocked.Increment(ref s_described) <= 25)
            DevBuild.Say("[STAIRS] refused: " + what);
    }

    /// <summary>Record the plan a run was laid from (called as the run joins the network): its road was accepted, so the
    /// plan, as that road edited it, becomes the layout its key gives (<see cref="s_laidUnder"/>).</summary>
    public static void Laid(StairRun run, StairPlan plan, StairKit kit)
    {
        RoadNetworkGenerator.IslandNetworkChanged();
        s_laid[run] = (plan, kit);
        s_plans.Commit(plan);
        if (plan.FootFloorsTrimmed > 0) DevBuild.Count(ref FeetCarriedOnto);
        if (plan.FootRaised > 0f)
        {
            DevBuild.Count(ref FootLandingsRaised);
            if (DevBuild.RoadsLog && plan.Foot is Vector3 f)
                DevBuild.Say(FormattableString.Invariant(
                    $"[FOOT] landing raised {plan.FootRaised:F2} m to the foot at ({f.x:F1}, {f.z:F1}), {plan.FootLowered} stair(s) lowered (StairLayout.StairsDownTo)"));
        }
        if (plan.TopFloorsTrimmed > 0) DevBuild.Count(ref TopsCarriedOnto);
        RoadNetworkGenerator.IslandActivity?.BuiltStaircases(1);
    }

    /// <summary>How a staircase met its road's end, for the log: from the ring it was laid against (its centre and the travel
    /// it read), or at an end it decided itself.</summary>
    internal static string Laid(StairPlan plan) => plan.Ring is RoadEndRing ring
        ? FormattableString.Invariant($"laid {(plan.RingStart.HasValue ? "from" : "onto")} its ring at ({ring.Centre.x:F1}, {ring.Centre.y:F1}) on a travel of {ring.Travel:F1}{(ring.Through ? ", through" : "")}")
        : "its ends its own";

    /// <summary>Roads log only (decides nothing): how far onto its landing an approach's top comes, read by the landing's own
    /// depth (<see cref="PlacedLocationShape.LandingRegion.Depth"/>, 0 off it): its last ascending stair row's exit edge
    /// (<see cref="StairLayout.RowExit"/>), and the deepest exit edge of any walked piece (a crest's or a floor's past it).</summary>
    internal static (float rowExit, float deepest) LipGap(StairPlan plan, PlacedLocationShape.LandingRegion landing, float width)
    {
        float rowExit = 0f, deepest = 0f;
        int lastUp = -1;
        for (int i = plan.SunkPieces; i < plan.Pieces.Count; i++)
        {
            StairPiece p = plan.Pieces[i];
            if (p.Sunk || p.Kind is not (StairPieceKind.Stair or StairPieceKind.Landing or StairPieceKind.Filler)) continue;
            deepest = Mathf.Max(deepest, landing.Depth(StairLayout.ExitOf(p).edge));
            // The highest row's first stair (a crest's reversed stair stands at the same height after it).
            if (p.Kind == StairPieceKind.Stair && (lastUp < 0 || p.Position.y > plan.Pieces[lastUp].Position.y + 0.01f)) lastUp = i;
        }
        if (lastUp >= 0) rowExit = landing.Depth(StairLayout.RowExit(plan, lastUp, width, out _).edge);
        return (rowExit, deepest);
    }

    /// <summary>A layout's reason for not reaching, without its numbers, and
    /// whether it gave up on the last leg (the goal's height and heading) or on
    /// the way: the tally that says which rule loses a road its stairs.</summary>
    internal static string ReasonKind(string reason)
    {
        if (reason.Length == 0) return "no reason";
        var m = System.Text.RegularExpressions.Regex.Match(reason, @"\(waypoint (\d+) of (\d+)\)");
        string where = !m.Success ? "one leg" : m.Groups[1].Value == m.Groups[2].Value ? "last leg" : "on the way";
        string kind = System.Text.RegularExpressions.Regex.Replace(reason, @"\s*\(waypoint \d+ of \d+\)", "");
        kind = System.Text.RegularExpressions.Regex.Replace(kind, @"\d+", "#");
        return $"{kind}, {where}";
    }
}
