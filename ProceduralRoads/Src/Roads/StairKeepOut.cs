using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The structure bodies a staircase's walk keeps out of, the one owner
/// of that data. A flight off a deck (StructureEnds.Flight) keeps out of (<see cref="ForFlight"/>):
/// <list type="bullet">
/// <item>its own structure's bodies as its solve builds them: a Dvergr viaduct's (DvergrViaduct.Solve, whole: its piers, deck and
/// parapets and arches; a pier standing on a rock (DvergrViaduct.PierRock) is no rock body but the pier continued down through
/// it, its virtual pier, DvergrViaduct.VirtualPier), any other
/// kit's every piece it may be laid with (BridgeStructures.EveryPieceItMayLay: its kit is chosen only as it is first built),
/// but its ends' own looks past its deck's edges (end steps and their parapets), which its ends decide as this flight is, and
/// but its joint where it leaves the deck (<see cref="Leaving"/>: the deck it walks off, the railing or parapet at its
/// edge);</item>
/// <item>every structure laid in the network before its road that its island sees (RoadNetworkGenerator.LaidStructures), whole;</item>
/// <item>every staircase laid before it that its island sees (StairStructures.Runs): its supports (StairSupport's pillars,
/// stacked blocks and walls), the bodies under another staircase's walk.</item>
/// </list>
/// A body is a piece's measured box (BuriedPieces.BoundsOf) turned as it is laid (<see cref="BodyOf"/>); a flair (a vine, a
/// light) and a ruin's debris are none (<see cref="IsBody"/>). What is kept out is a staircase's walking boxes (StairClearance:
/// every step, floor and filler, from just over its walk to a walker's headroom over it, RockClearances.Bottom and Top,
/// StairLayout.AddClearance): a railing, a rail or a support beside or under the walk may pass through a body. Read by the two
/// that judge where a staircase may stand and nothing else: the search's per-step keep-out (StairLayout's Route.LanesAllowed and
/// Route.WedgeAllowed) and the road's check after it (RoadStairRuns.Blocked). No clearance of its own past the walking box.
/// </summary>
internal sealed class StairKeepOut
{
    /// <summary>One body: a box upright, its footprint a rectangle about <see cref="Centre"/> with <see cref="HalfU"/> along
    /// <see cref="U"/> and <see cref="HalfV"/> across it, from <see cref="Low"/> to <see cref="High"/>; <see cref="Kind"/> the
    /// piece it is (for the refusal's words and the audit).</summary>
    internal readonly struct Box
    {
        public readonly Vector2 Centre, U;
        public readonly float HalfU, HalfV, Low, High;
        private readonly byte m_kind;
        /// <summary>What laid it, for the refusal's words and the audit: a structure's piece, or a staircase's
        /// support, walk or railing (<see cref="OfStaircase"/>).</summary>
        public readonly Source From;
        public StructurePieceKind Kind => (StructurePieceKind)m_kind;
        public Box(Vector2 centre, Vector2 u, float halfU, float halfV, float low, float high, StructurePieceKind kind = StructurePieceKind.ViaductPier,
            Source from = Source.Structure)
        {
            Centre = centre; U = u; HalfU = halfU; HalfV = halfV; Low = low; High = high; m_kind = checked((byte)kind); From = from;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal float ExtentX() => FloatBits.Abs(U.x) * HalfU + FloatBits.Abs(U.y) * HalfV;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal float ExtentZ() => FloatBits.Abs(U.y) * HalfU + FloatBits.Abs(U.x) * HalfV;

        public Box As(Source from) => new(Centre, U, HalfU, HalfV, Low, High, Kind, from);
    }

    /// <summary>What a body is of: a structure's piece, or a staircase's support, walking box or railing
    /// (<see cref="OfStaircase"/>).</summary>
    internal enum Source : byte { Structure, Support, Walk, Railing }

    /// <summary>Compact parametric representation of a Dvergr viaduct drawn deck model (1 deck slab + N piers of the shared
    /// <see cref="DvergrViaduct.PierKeepOutTemplate"/>), replacing a materialized 51..251-element <see cref="Box"/> array and its
    /// spatial grid index while reproducing every box in exact order.</summary>
    private sealed class ViaductModel
    {
        public readonly Box Deck;
        public readonly Vector2 FromBank, Dir, Side;
        public readonly float DeckHeight, Floor;
        public readonly float[] Piers;
        public readonly float PierHalfX, PierHalfZ;

        public ViaductModel(Box deck, Vector2 fromBank, Vector2 dir, float deckHeight, float floor, float[] piers)
        {
            Deck = deck;
            FromBank = fromBank;
            Dir = dir;
            Side = new Vector2(-dir.y, dir.x);
            DeckHeight = deckHeight;
            Floor = floor;
            Piers = piers;
            PierHalfX = FloatBits.Abs(dir.x) * DvergrViaduct.PierKeepOutMaxAlong + FloatBits.Abs(Side.x) * DvergrViaduct.PierKeepOutMaxAcross + 1e-2f;
            PierHalfZ = FloatBits.Abs(dir.y) * DvergrViaduct.PierKeepOutMaxAlong + FloatBits.Abs(Side.y) * DvergrViaduct.PierKeepOutMaxAcross + 1e-2f;
        }

        public int Count => 1 + Piers.Length * DvergrViaduct.PierKeepOutTemplate.Length;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Box PierBox(Vector2 pierAt, in DvergrViaduct.PierPart part) =>
            new(pierAt + Dir * part.Du + Side * part.V, Dir, part.HalfU, part.HalfV,
                float.IsNegativeInfinity(part.Underside) ? float.NegativeInfinity : DeckHeight + part.Underside,
                Floor, StructurePieceKind.ViaductPier);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Box RawBox(int i)
        {
            if (i == 0) return Deck;
            DvergrViaduct.PierPart[] template = DvergrViaduct.PierKeepOutTemplate;
            int n = i - 1;
            int p = n / template.Length;
            int k = n - p * template.Length;
            return PierBox(FromBank + Dir * Piers[p], in template[k]);
        }
    }

    private readonly Box[] m_boxes;
    private readonly ViaductModel? m_viaduct;
    private int BoxCount => m_viaduct != null ? m_viaduct.Count : m_boxes.Length;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private Box RawBox(int i) => m_viaduct != null ? m_viaduct.RawBox(i) : m_boxes[i];
    /// <summary>This set's number, made in order this generation (<see cref="ForFlight"/>'s key for the sets it is made of).</summary>
    private readonly long m_id = System.Threading.Interlocked.Increment(ref s_ids);
    private static long s_ids;
    /// <summary>The bodies' footprint bounds (its boxes' reach): a walking box outside meets none.</summary>
    private float m_minX, m_maxX, m_minZ, m_maxZ;
    /// <summary>Whether any kept box is another staircase's walking box (<see cref="Source.Walk"/>): false when only structures
    /// or supports stand in this set (e.g. a viaduct's piers), so support-over-walk queries skip immediately.</summary>
    private readonly bool m_hasWalks;
    internal bool HasWalks => m_hasWalks;
    /// <summary>The sets this one is the union of, in order (<see cref="Union"/>); null where it is one set itself.</summary>
    private StairKeepOut[]? m_parts;

    /// <summary>The sets this one is made of, in the order its bodies are read (<see cref="Union"/>): itself where it is one.</summary>
    internal IReadOnlyList<StairKeepOut> Parts => m_parts ?? new[] { this };

    /// <summary>What these bodies are made of, by the sets' numbers this generation (<see cref="Parts"/>): the same parts, the
    /// same bodies, whichever object holds them. A layout's key compares it (RoadStairRuns.AmongBodies.SameBodies).</summary>
    internal string PartsKey
    {
        get
        {
            if (m_partsKey != null) return m_partsKey;
            var key = new System.Text.StringBuilder();
            foreach (StairKeepOut p in Parts) key.Append(p.m_id).Append(',');
            return m_partsKey = key.ToString();
        }
    }
    private string? m_partsKey;

    /// <summary><see cref="PartsKey"/> of <paramref name="bodies"/>, empty for none.</summary>
    internal static string PartsKeyOf(StairKeepOut? bodies) => bodies?.PartsKey ?? "";

    /// <summary>A layout kept by what its search read: the box round every walking box a search asked about
    /// (<see cref="MetAt(in StairClearance, out StructurePieceKind, out Source)"/>) while <see cref="Reading"/> records it on this
    /// thread. Empty where it asked about none.</summary>
    internal sealed class ReadBox
    {
        internal float X0 = float.PositiveInfinity, Z0 = float.PositiveInfinity, X1 = float.NegativeInfinity, Z1 = float.NegativeInfinity;

        internal void Grow(float x0, float x1, float z0, float z1)
        {
            if (x0 < X0) X0 = x0;
            if (x1 > X1) X1 = x1;
            if (z0 < Z0) Z0 = z0;
            if (z1 > Z1) Z1 = z1;
        }

        /// <summary>Whether <paramref name="set"/>'s bodies may reach into this box (touching counts): a set that does not met
        /// none of the walking boxes read.</summary>
        internal bool Reaches(StairKeepOut set) =>
            !(set.m_maxX < X0 || set.m_minX > X1 || set.m_maxZ < Z0 || set.m_minZ > Z1);
    }

    [ThreadStatic] private static ReadBox? t_read;

    /// <summary><paramref name="lay"/> run with every walking box it asks about recorded in <paramref name="read"/> (a lay inside
    /// it adds its own to it too).</summary>
    internal static T Reading<T>(Func<T> lay, out ReadBox read)
    {
        ReadBox? outer = t_read;
        var mine = new ReadBox();
        t_read = mine;
        try { return lay(); }
        finally
        {
            t_read = outer;
            outer?.Grow(mine.X0, mine.X1, mine.Z0, mine.Z1);
            read = mine;
        }
    }

    /// <summary>Whether a search that read <paramref name="read"/> among <paramref name="laid"/>'s bodies reads the same among
    /// <paramref name="now"/>'s: the sets that reach into it are the same sets in the same order. Every walking box it asked
    /// about then meets the same body first (a set reaching nowhere near meets none of them), so the search lays the same
    /// layout: a bound read from the search itself, verdict-neutral.</summary>
    internal static bool SameWhereRead(StairKeepOut laid, StairKeepOut now, ReadBox read)
    {
        if (ReferenceEquals(laid, now)) return true;
        IReadOnlyList<StairKeepOut> a = laid.Parts, b = now.Parts;
        int i = 0, j = 0;
        while (true)
        {
            while (i < a.Count && !read.Reaches(a[i])) i++;
            while (j < b.Count && !read.Reaches(b[j])) j++;
            if (i == a.Count || j == b.Count) return i == a.Count && j == b.Count;
            if (!ReferenceEquals(a[i], b[j])) return false;
            i++;
            j++;
        }
    }
    /// <summary>Packed spatial index over <see cref="m_boxes"/>, built lazily on the first query that passes the AABB check
    /// when more than <see cref="DirectScanBoxes"/> boxes are kept. Shared across <see cref="Leaving"/> and <see cref="Without"/>
    /// views through <see cref="m_indexOwner"/>.</summary>
    private sealed class CellIndex
    {
        public readonly long[] Keys;
        public readonly int[] Starts;
        public readonly ushort[]? SmallBoxes;
        public readonly int[]? LargeBoxes;

        public CellIndex(long[] keys, int[] starts, ushort[]? smallBoxes, int[]? largeBoxes)
        {
            Keys = keys;
            Starts = starts;
            SmallBoxes = smallBoxes;
            LargeBoxes = largeBoxes;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public int BoxAt(int k) => SmallBoxes != null ? SmallBoxes[k] : LargeBoxes![k];
    }

    private readonly StairKeepOut? m_indexOwner;
    private readonly bool m_useIndex;
    private volatile CellIndex? m_index;

    private CellIndex EnsureIndex()
    {
        StairKeepOut owner = m_indexOwner ?? this;
        CellIndex? idx = owner.m_index;
        if (idx != null) return idx;
        lock (owner)
        {
            idx = owner.m_index;
            if (idx != null) return idx;
            return owner.m_index = BuildIndex(owner.m_boxes);
        }
    }

    private static CellIndex BuildIndex(Box[] boxes)
    {
        int pairs = 0;
        for (int i = 0; i < boxes.Length; i++)
        {
            Box b = boxes[i];
            float ex = b.ExtentX(), ez = b.ExtentZ();
            pairs += (Cell(b.Centre.x + ex) - Cell(b.Centre.x - ex) + 1) * (Cell(b.Centre.y + ez) - Cell(b.Centre.y - ez) + 1);
        }
        var pairKeys = new long[pairs];
        var pairBoxes = new int[pairs];
        int n = 0;
        for (int i = 0; i < boxes.Length; i++)
        {
            Box b = boxes[i];
            float ex = b.ExtentX(), ez = b.ExtentZ();
            for (int cx = Cell(b.Centre.x - ex); cx <= Cell(b.Centre.x + ex); cx++)
                for (int cz = Cell(b.Centre.y - ez); cz <= Cell(b.Centre.y + ez); cz++)
                {
                    pairKeys[n] = Geometry2D.CellKey(cx, cz);
                    pairBoxes[n++] = i;
                }
        }
        var sorted = (long[])pairKeys.Clone();
        Array.Sort(sorted);
        int cells = 0;
        for (int k = 0; k < sorted.Length; k++)
            if (k == 0 || sorted[k] != sorted[k - 1]) sorted[cells++] = sorted[k];
        var cellKeys = new long[cells];
        Array.Copy(sorted, cellKeys, cells);
        var cellStarts = new int[cells + 1];
        for (int p = 0; p < pairs; p++)
        {
            int c = Array.BinarySearch(cellKeys, pairKeys[p]);
            pairKeys[p] = c;
            cellStarts[c]++;
        }
        int running = 0;
        for (int k = 0; k < cells; k++)
        {
            running += cellStarts[k];
            cellStarts[k] = running;
        }
        cellStarts[cells] = pairs;
        if (boxes.Length <= ushort.MaxValue)
        {
            var small = new ushort[pairs];
            for (int p = pairs - 1; p >= 0; p--)
                small[--cellStarts[(int)pairKeys[p]]] = (ushort)pairBoxes[p];
            return new CellIndex(cellKeys, cellStarts, small, null);
        }
        var large = new int[pairs];
        for (int p = pairs - 1; p >= 0; p--)
            large[--cellStarts[(int)pairKeys[p]]] = pairBoxes[p];
        return new CellIndex(cellKeys, cellStarts, null, large);
    }

    /// <summary>The side of an index cell (<see cref="m_cellKeys"/>): an index, not a rule. Any size gives the same verdicts.</summary>
    private const float IndexCell = 8f;

    /// <summary>At or below this many kept boxes (every deck model: 1 deck + piers), skip building the 8 m spatial grid
    /// (<see cref="m_cellKeys"/> empty) and scan boxes directly in index order. Both <see cref="StairKeepOut(IEnumerable{Box})"/>
    /// and <see cref="Without"/> use this same threshold on kept box count so views and copies always match.</summary>
    private const int DirectScanBoxes = 16;

    /// <summary>No bodies: a walk kept out of this meets none (StructureEnds.ShortFlight's down, where none of the parts reaches its
    /// walk and null would read the road staircases' whole set instead, RoadStairRuns.Blocked).</summary>
    internal static readonly StairKeepOut None = new(Array.Empty<Box>());

    /// <summary>The boxes of <see cref="m_boxes"/> this set leaves out (ascending), or null for none: a set made of another's
    /// boxes but a few (<see cref="Leaving"/>) holds the other's boxes and index and only what it drops, not a copy.</summary>
    private readonly int[]? m_dropped;

    private bool Dropped(int i) => m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0;

    /// <summary>The boxes of <see cref="m_boxes"/> this set keeps only the part of under a walk (<see cref="Clipped"/>; ascending),
    /// and their clipped tops, or null/negative for none: a single clipped box (the common case of a deck clipped at its end)
    /// stores its index and top inline with no array allocations.</summary>
    private readonly int m_clipSingleIndex = -1;
    private readonly float m_clipSingleTop;
    private readonly int[]? m_clipped;
    private readonly float[]? m_clipTops;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private Box ApplyClip(int i, in Box b)
    {
        if (m_clipSingleIndex == i) return Clipped(b, m_clipSingleTop);
        if (m_clipped != null)
        {
            int c = Array.BinarySearch(m_clipped, i);
            if (c >= 0) return Clipped(b, m_clipTops![c]);
        }
        return b;
    }

    /// <summary>Box <paramref name="i"/> of <see cref="m_boxes"/> as this set has it: its part under the walk where it is clipped.</summary>
    private Box At(int i)
    {
        Box b = RawBox(i);
        return ApplyClip(i, in b);
    }

    /// <summary>This set's boxes, in order (those it leaves out not among them).</summary>
    private IEnumerable<Box> KeptBoxes()
    {
        int n = BoxCount;
        for (int i = 0; i < n; i++)
            if (!Dropped(i)) yield return At(i);
    }

    internal IReadOnlyList<Box> Boxes => m_viaduct == null && m_dropped == null && m_clipSingleIndex < 0 && m_clipped == null ? m_boxes : new List<Box>(KeptBoxes());

    /// <summary><paramref name="of"/>'s bodies but its boxes <paramref name="dropped"/> (ascending, of <paramref name="of"/>'s
    /// boxes): its boxes and index shared, read as a set of the kept boxes alone (in their order, each cell's in theirs,
    /// its bounds theirs), so it meets as the copy of them would.</summary>
    private StairKeepOut(StairKeepOut of, int[] dropped, int clipSingleIndex, float clipSingleTop, int[]? clipped, float[]? clipTops)
    {
        m_clipSingleIndex = clipSingleIndex;
        m_clipSingleTop = clipSingleTop;
        m_clipped = clipped;
        m_clipTops = clipTops;
        m_boxes = of.m_boxes;
        m_viaduct = of.m_viaduct;
        m_useIndex = m_viaduct == null && of.m_boxes.Length - dropped.Length > DirectScanBoxes;
        m_indexOwner = m_useIndex ? (of.m_indexOwner ?? of) : null;
        m_dropped = dropped.Length == 0 ? null : dropped;
        if (m_dropped == null)
        {
            // Clipping only lowers a box's top, never changing 2D footprint bounds or Source.
            m_minX = of.m_minX; m_maxX = of.m_maxX;
            m_minZ = of.m_minZ; m_maxZ = of.m_maxZ;
            m_hasWalks = of.m_hasWalks;
            return;
        }
        m_minX = m_minZ = float.PositiveInfinity;
        m_maxX = m_maxZ = float.NegativeInfinity;
        bool hasWalks = false;
        int n = BoxCount;
        for (int i = 0; i < n; i++)
        {
            if (Dropped(i)) continue;
            Box b = At(i);
            if (b.From == Source.Walk) hasWalks = true;
            float ex = b.ExtentX(), ez = b.ExtentZ();
            Grow(b.Centre.x - ex, b.Centre.x + ex, b.Centre.y - ez, b.Centre.y + ez);
        }
        m_hasWalks = hasWalks;
    }

    private StairKeepOut(ViaductModel viaduct)
    {
        m_boxes = Array.Empty<Box>();
        m_viaduct = viaduct;
        m_minX = m_minZ = float.PositiveInfinity;
        m_maxX = m_maxZ = float.NegativeInfinity;
        float dex = viaduct.Deck.ExtentX(), dez = viaduct.Deck.ExtentZ();
        Grow(viaduct.Deck.Centre.x - dex, viaduct.Deck.Centre.x + dex, viaduct.Deck.Centre.y - dez, viaduct.Deck.Centre.y + dez);
        DvergrViaduct.PierPart[] template = DvergrViaduct.PierKeepOutTemplate;
        for (int p = 0; p < viaduct.Piers.Length; p++)
        {
            Vector2 pierAt = viaduct.FromBank + viaduct.Dir * viaduct.Piers[p];
            for (int k = 0; k < template.Length; k++)
            {
                Box b = viaduct.PierBox(pierAt, in template[k]);
                float ex = b.ExtentX(), ez = b.ExtentZ();
                Grow(b.Centre.x - ex, b.Centre.x + ex, b.Centre.y - ez, b.Centre.y + ez);
            }
        }
        m_hasWalks = false;
        m_useIndex = false;
    }

    internal StairKeepOut(IEnumerable<Box> boxes) : this(CopyBoxes(boxes), takeOwnership: true) { }

    private static Box[] CopyBoxes(IEnumerable<Box> boxes)
    {
        if (boxes is ICollection<Box> col)
        {
            if (col.Count == 0) return Array.Empty<Box>();
            var arr = new Box[col.Count];
            col.CopyTo(arr, 0);
            return arr;
        }
        return new List<Box>(boxes).ToArray();
    }

    private StairKeepOut(Box[] boxes, bool takeOwnership)
    {
        m_boxes = takeOwnership ? boxes : CopyBoxes(boxes);
        m_minX = m_minZ = float.PositiveInfinity;
        m_maxX = m_maxZ = float.NegativeInfinity;
        bool hasWalks = false;
        for (int i = 0; i < m_boxes.Length; i++)
        {
            Box b = m_boxes[i];
            if (b.From == Source.Walk) hasWalks = true;
            float ex = b.ExtentX(), ez = b.ExtentZ();
            Grow(b.Centre.x - ex, b.Centre.x + ex, b.Centre.y - ez, b.Centre.y + ez);
        }
        m_hasWalks = hasWalks;
        m_useIndex = m_boxes.Length > DirectScanBoxes;
    }

    private static int Cell(float v) => Mathf.FloorToInt(v / IndexCell);

    /// <summary>An index cell's key in <see cref="m_cellKeys"/>: its x in the high half, its z in the low.</summary>

    private void Grow(float x0, float x1, float z0, float z1)
    {
        m_minX = Mathf.Min(m_minX, x0); m_maxX = Mathf.Max(m_maxX, x1);
        m_minZ = Mathf.Min(m_minZ, z0); m_maxZ = Mathf.Max(m_maxZ, z1);
    }

    /// <summary>Whether the walking box <paramref name="walk"/> meets any body: its footprint overlaps a box's and their heights
    /// overlap. Touching is not meeting.</summary>
    internal bool Meets(in StairClearance walk) => MetAt(walk, out _, out _) != null;

    /// <summary>Whether <paramref name="walk"/> meets any body in <paramref name="boxes"/> directly without allocating a <see cref="StairKeepOut"/> index.</summary>
    internal static bool MeetsAny(IReadOnlyList<Box> boxes, in StairClearance walk)
    {
        Vector2 c = new(walk.Centre.x, walk.Centre.z), f = StairLayout.Forward(walk.YawDegrees), r = StairLayout.Right(walk.YawDegrees);
        float hz = walk.Half.z, hx = walk.Half.x;
        if (t_read != null)
        {
            float ex = FloatBits.Abs(f.x) * hz + FloatBits.Abs(r.x) * hx, ez = FloatBits.Abs(f.y) * hz + FloatBits.Abs(r.y) * hx;
            t_read.Grow(c.x - ex, c.x + ex, c.y - ez, c.y + ez);
        }
        float low = walk.Centre.y - walk.Half.y, high = BridgeStructures.PassUnderTop(walk) - 1e-3f;
        for (int i = 0; i < boxes.Count; i++)
        {
            Box b = boxes[i];
            if (!(b.High > low && b.Low < high)) continue;
            if (Overlap(c, f, r, hz, hx, b)) return true;
        }
        return false;
    }

    /// <summary>Zero-allocation single-body test: whether <paramref name="body"/> intersects <paramref name="walk"/>'s pass-under
    /// headroom box (RockClearances.Bottom to BridgeStructures.PassUnderTop) by more than <see cref="StairLayout.OverlapTolerance"/>
    /// seen from above (flush-touching faces on diagonal switchbacks are not overlaps).</summary>
    internal static bool BodyMeetsWalk(in Box body, in StairClearance walk)
    {
        float low = walk.Centre.y - walk.Half.y, high = BridgeStructures.PassUnderTop(walk);
        if (!(body.High > low && body.Low < high - 1e-3f)) return false;
        Vector2 c = new(walk.Centre.x, walk.Centre.z), f = StairLayout.Forward(walk.YawDegrees), r = StairLayout.Right(walk.YawDegrees);
        return Overlap(c, f, r, walk.Half.z, walk.Half.x, body, StairLayout.OverlapTolerance);
    }

    /// <summary>Whether any body in <paramref name="boxes"/> intersects <paramref name="walk"/> via <see cref="BodyMeetsWalk"/>.</summary>
    internal static bool AnyBodyMeetsWalk(IReadOnlyList<Box> boxes, in StairClearance walk)
    {
        for (int i = 0; i < boxes.Count; i++)
            if (BodyMeetsWalk(boxes[i], walk)) return true;
        return false;
    }

    /// <summary>Whether any kept <see cref="Source.Walk"/> box could stand within <paramref name="reach"/> of <paramref name="centre"/>.</summary>
    internal bool HasWalksNear(Vector2 centre, float reach)
    {
        t_read?.Grow(centre.x - reach, centre.x + reach, centre.y - reach, centre.y + reach);
        return m_hasWalks && !(centre.x + reach <= m_minX || centre.x - reach >= m_maxX || centre.y + reach <= m_minZ || centre.y - reach >= m_maxZ);
    }

    /// <summary>Whether any kept <see cref="Source.Walk"/> box (another laid staircase's walking box) lies under the footprint
    /// (<paramref name="centre"/>, <paramref name="heading"/>, <paramref name="across"/> by <paramref name="depth"/>) below
    /// <paramref name="topY"/>: used by the stair search to refuse placing a staircase whose supports would drop onto a lower
    /// staircase's walk.</summary>
    internal bool HasWalkUnder(Vector2 centre, float heading, float across, float depth, float topY)
    {
        if (!m_hasWalks) return false;
        Vector2 f = StairLayout.Forward(heading), r = StairLayout.Right(heading);
        float hz = depth * 0.5f, hx = across * 0.5f;
        float ex = FloatBits.Abs(f.x) * hz + FloatBits.Abs(r.x) * hx, ez = FloatBits.Abs(f.y) * hz + FloatBits.Abs(r.y) * hx;
        t_read?.Grow(centre.x - ex, centre.x + ex, centre.y - ez, centre.y + ez);
        if (centre.x + ex <= m_minX || centre.x - ex >= m_maxX || centre.y + ez <= m_minZ || centre.y - ez >= m_maxZ) return false;
        if (!m_useIndex)
        {
            for (int i = 0; i < m_boxes.Length; i++)
            {
                if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                Box b = At(i);
                if (b.From != Source.Walk || !(b.Low < topY)) continue;
                if (FloatBits.Abs(b.Centre.x - centre.x) >= b.ExtentX() + ex || FloatBits.Abs(b.Centre.y - centre.y) >= b.ExtentZ() + ez) continue;
                if (Overlap(centre, f, r, hz, hx, b, StairLayout.OverlapTolerance)) return true;
            }
            return false;
        }
        CellIndex idx = EnsureIndex();
        for (int cx = Cell(centre.x - ex); cx <= Cell(centre.x + ex); cx++)
            for (int cz = Cell(centre.y - ez); cz <= Cell(centre.y + ez); cz++)
            {
                int at = Array.BinarySearch(idx.Keys, Geometry2D.CellKey(cx, cz));
                if (at < 0) continue;
                for (int k = idx.Starts[at], end = idx.Starts[at + 1]; k < end; k++)
                {
                    int i = idx.BoxAt(k);
                    if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                    Box b = At(i);
                    if (b.From != Source.Walk || !(b.Low < topY)) continue;
                    if (FloatBits.Abs(b.Centre.x - centre.x) >= b.ExtentX() + ex || FloatBits.Abs(b.Centre.y - centre.y) >= b.ExtentZ() + ez) continue;
                    if (Overlap(centre, f, r, hz, hx, b, StairLayout.OverlapTolerance)) return true;
                }
            }
        return false;
    }

    /// <summary>Whether any support body in <paramref name="supports"/> intersects any kept <see cref="Source.Walk"/> box
    /// (another laid staircase's pass-under walking box).</summary>
    internal bool SupportMeetsWalk(IReadOnlyList<Box> supports) => !float.IsNaN(HighestWalkMetBy(supports));

    /// <summary>Highest <see cref="Box.High"/> (<see cref="BridgeStructures.PassUnderTop(in StairClearance)"/>) among kept
    /// <see cref="Source.Walk"/> boxes intersected by <paramref name="support"/>, or NaN when none is met.</summary>
    internal float HighestWalkMetBy(in Box support)
    {
        if (!m_hasWalks) return float.NaN;
        float highest = float.NaN;
        CheckWalkMetBy(in support, ref highest);
        return highest;
    }

    /// <summary>Highest <see cref="Box.High"/> (<see cref="BridgeStructures.PassUnderTop(in StairClearance)"/>) among kept
    /// <see cref="Source.Walk"/> boxes intersected by any support body in <paramref name="supports"/>, or NaN when none is met
    /// (the supports kept clear of a lower walk, or arch-bridged over it).</summary>
    internal float HighestWalkMetBy(IReadOnlyList<Box> supports)
    {
        if (!m_hasWalks || supports.Count == 0) return float.NaN;
        float highest = float.NaN;
        for (int sIdx = 0; sIdx < supports.Count; sIdx++)
        {
            Box s = supports[sIdx];
            CheckWalkMetBy(in s, ref highest);
        }
        return highest;
    }

    private void CheckWalkMetBy(in Box s, ref float highest)
    {
        Vector2 u = s.U, v = new(-u.y, u.x);
        float ex = s.ExtentX(), ez = s.ExtentZ();
        t_read?.Grow(s.Centre.x - ex, s.Centre.x + ex, s.Centre.y - ez, s.Centre.y + ez);
        if (s.Centre.x + ex <= m_minX || s.Centre.x - ex >= m_maxX || s.Centre.y + ez <= m_minZ || s.Centre.y - ez >= m_maxZ) return;
        if (!m_useIndex)
        {
            for (int i = 0; i < m_boxes.Length; i++)
            {
                if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                Box b = At(i);
                if (b.From != Source.Walk || !(s.High > b.Low && s.Low < b.High - 1e-3f)) continue;
                if (FloatBits.Abs(b.Centre.x - s.Centre.x) >= b.ExtentX() + ex || FloatBits.Abs(b.Centre.y - s.Centre.y) >= b.ExtentZ() + ez) continue;
                if (Overlap(s.Centre, u, v, s.HalfU, s.HalfV, b, StairLayout.OverlapTolerance)
                    && (float.IsNaN(highest) || b.High > highest))
                    highest = b.High;
            }
            return;
        }
        CellIndex idx = EnsureIndex();
        for (int cx = Cell(s.Centre.x - ex); cx <= Cell(s.Centre.x + ex); cx++)
            for (int cz = Cell(s.Centre.y - ez); cz <= Cell(s.Centre.y + ez); cz++)
            {
                int at = Array.BinarySearch(idx.Keys, Geometry2D.CellKey(cx, cz));
                if (at < 0) continue;
                for (int k = idx.Starts[at], end = idx.Starts[at + 1]; k < end; k++)
                {
                    int i = idx.BoxAt(k);
                    if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                    Box b = At(i);
                    if (b.From != Source.Walk || !(s.High > b.Low && s.Low < b.High - 1e-3f)) continue;
                    if (FloatBits.Abs(b.Centre.x - s.Centre.x) >= b.ExtentX() + ex || FloatBits.Abs(b.Centre.y - s.Centre.y) >= b.ExtentZ() + ez) continue;
                    if (Overlap(s.Centre, u, v, s.HalfU, s.HalfV, b, StairLayout.OverlapTolerance)
                        && (float.IsNaN(highest) || b.High > highest))
                        highest = b.High;
                }
            }
    }

    /// <summary>Where <paramref name="walk"/> meets a body (the body's centre), or null;
    /// <paramref name="kind"/> the body met.</summary>
    internal Vector2? MetAt(in StairClearance walk, out StructurePieceKind kind) => MetAt(walk, out kind, out _);

    /// <summary><see cref="MetAt(in StairClearance, out StructurePieceKind)"/>, and what laid the body met (<paramref name="from"/>).</summary>
    internal Vector2? MetAt(in StairClearance walk, out StructurePieceKind kind, out Source from)
    {
        kind = default;
        from = Source.Structure;
        Vector2 c = new(walk.Centre.x, walk.Centre.z), f = StairLayout.Forward(walk.YawDegrees), r = StairLayout.Right(walk.YawDegrees);
        float hz = walk.Half.z, hx = walk.Half.x;
        float ex = FloatBits.Abs(f.x) * hz + FloatBits.Abs(r.x) * hx, ez = FloatBits.Abs(f.y) * hz + FloatBits.Abs(r.y) * hx;
        t_read?.Grow(c.x - ex, c.x + ex, c.y - ez, c.y + ez);
        if (c.x + ex <= m_minX || c.x - ex >= m_maxX || c.y + ez <= m_minZ || c.y - ez >= m_maxZ) return null;
        float low = walk.Centre.y - walk.Half.y, high = BridgeStructures.PassUnderTop(walk) - 1e-3f;
        if (m_viaduct is ViaductModel v)
        {
            if (m_dropped == null || Array.BinarySearch(m_dropped, 0) < 0)
            {
                Box d = ApplyClip(0, in v.Deck);
                if (d.High > low && d.Low < high
                    && FloatBits.Abs(d.Centre.x - c.x) < d.ExtentX() + ex && FloatBits.Abs(d.Centre.y - c.y) < d.ExtentZ() + ez
                    && Overlap(c, f, r, hz, hx, d))
                { kind = d.Kind; from = d.From; return d.Centre; }
            }
            if (v.Floor > low)
            {
                DvergrViaduct.PierPart[] template = DvergrViaduct.PierKeepOutTemplate;
                int tLen = template.Length;
                for (int p = 0; p < v.Piers.Length; p++)
                {
                    Vector2 pierAt = v.FromBank + v.Dir * v.Piers[p];
                    if (FloatBits.Abs(pierAt.x - c.x) >= v.PierHalfX + ex || FloatBits.Abs(pierAt.y - c.y) >= v.PierHalfZ + ez) continue;
                    int baseIdx = 1 + p * tLen;
                    for (int k = 0; k < tLen; k++)
                    {
                        int i = baseIdx + k;
                        if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                        Box raw = v.PierBox(pierAt, in template[k]);
                        Box b = ApplyClip(i, in raw);
                        if (!(b.High > low && b.Low < high)) continue;
                        if (FloatBits.Abs(b.Centre.x - c.x) >= b.ExtentX() + ex || FloatBits.Abs(b.Centre.y - c.y) >= b.ExtentZ() + ez) continue;
                        if (Overlap(c, f, r, hz, hx, b)) { kind = b.Kind; from = b.From; return b.Centre; }
                    }
                }
            }
            return null;
        }
        if (m_boxes.Length > 0)
        {
            if (!m_useIndex)
            {
                for (int i = 0; i < m_boxes.Length; i++)
                {
                    if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                    Box b = At(i);
                    if (!(b.High > low && b.Low < high)) continue;
                    if (FloatBits.Abs(b.Centre.x - c.x) >= b.ExtentX() + ex || FloatBits.Abs(b.Centre.y - c.y) >= b.ExtentZ() + ez) continue;
                    if (Overlap(c, f, r, hz, hx, b)) { kind = b.Kind; from = b.From; return b.Centre; }
                }
                return null;
            }
            CellIndex idx = EnsureIndex();
            for (int cx = Cell(c.x - ex); cx <= Cell(c.x + ex); cx++)
                for (int cz = Cell(c.y - ez); cz <= Cell(c.y + ez); cz++)
                {
                    int at = Array.BinarySearch(idx.Keys, Geometry2D.CellKey(cx, cz));
                    if (at < 0) continue;
                    for (int k = idx.Starts[at], end = idx.Starts[at + 1]; k < end; k++)
                    {
                        int i = idx.BoxAt(k);
                        if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                        Box b = At(i);
                        if (!(b.High > low && b.Low < high)) continue;
                        if (FloatBits.Abs(b.Centre.x - c.x) >= b.ExtentX() + ex || FloatBits.Abs(b.Centre.y - c.y) >= b.ExtentZ() + ez) continue;
                        if (Overlap(c, f, r, hz, hx, b)) { kind = b.Kind; from = b.From; return b.Centre; }
                    }
                }
        }
        return null;
    }

    /// <summary>How far round a plan's walked pieces the room beyond its ends reaches at most (<see cref="MayMeetBeyond"/>).</summary>
    internal const float BeyondReach = StairEnds.BeyondDepth + StairLayout.PieceRun * 2f;

    /// <summary>Conservative AABB pre-check for <see cref="RoadStairRuns.BeyondMet"/>: whether any non-dropped body in this
    /// keep-out can overlap the room beyond any walked piece of <paramref name="plan"/>. False proves <see cref="FirstMet"/> on
    /// every beyond box will return null, so the caller can skip reading ends.</summary>
    internal bool MayMeetBeyond(StairPlan plan, RoadRules rules)
    {
        if (t_read != null) return true;
        if (BoxCount == 0) return false;
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
        float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
        bool any = false;
        var pieces = plan.Pieces;
        for (int i = 0; i < pieces.Count; i++)
        {
            StairPiece p = pieces[i];
            if (!p.Walked) continue;
            any = true;
            Vector3 pos = p.Position;
            if (pos.x < minX) minX = pos.x;
            if (pos.x > maxX) maxX = pos.x;
            if (pos.z < minZ) minZ = pos.z;
            if (pos.z > maxZ) maxZ = pos.z;
            if (pos.y < minY) minY = pos.y;
            if (pos.y > maxY) maxY = pos.y;
        }
        if (!any) return false;
        float padXZ = BeyondReach;
        minX -= padXZ; maxX += padXZ;
        minZ -= padXZ; maxZ += padXZ;
        if (maxX <= m_minX || minX >= m_maxX || maxZ <= m_minZ || minZ >= m_maxZ) return false;
        float slopeReach = rules.GradeCap * StairEnds.BeyondDepth + 2.5f;
        float lowY = RockClearances.Bottom(minY - slopeReach);
        float highY = RockClearances.Top(maxY + slopeReach);
        if (m_viaduct is ViaductModel v)
        {
            if (m_dropped == null || Array.BinarySearch(m_dropped, 0) < 0)
            {
                Box d = ApplyClip(0, in v.Deck);
                if (d.High > lowY && d.Low < highY)
                {
                    float dex = d.ExtentX(), dez = d.ExtentZ();
                    if (d.Centre.x + dex > minX && d.Centre.x - dex < maxX && d.Centre.y + dez > minZ && d.Centre.y - dez < maxZ)
                        return true;
                }
            }
            if (v.Floor > lowY)
            {
                DvergrViaduct.PierPart[] template = DvergrViaduct.PierKeepOutTemplate;
                int tLen = template.Length;
                for (int p = 0; p < v.Piers.Length; p++)
                {
                    Vector2 pierAt = v.FromBank + v.Dir * v.Piers[p];
                    if (pierAt.x + v.PierHalfX <= minX || pierAt.x - v.PierHalfX >= maxX || pierAt.y + v.PierHalfZ <= minZ || pierAt.y - v.PierHalfZ >= maxZ) continue;
                    int baseIdx = 1 + p * tLen;
                    for (int k = 0; k < tLen; k++)
                    {
                        int i = baseIdx + k;
                        if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                        Box raw = v.PierBox(pierAt, in template[k]);
                        Box b = ApplyClip(i, in raw);
                        if (b.High <= lowY || b.Low >= highY) continue;
                        float ex = b.ExtentX(), ez = b.ExtentZ();
                        if (b.Centre.x + ex > minX && b.Centre.x - ex < maxX && b.Centre.y + ez > minZ && b.Centre.y - ez < maxZ)
                            return true;
                    }
                }
            }
            return false;
        }
        if (!m_useIndex)
        {
            for (int i = 0; i < m_boxes.Length; i++)
            {
                if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                Box b = At(i);
                if (b.High <= lowY || b.Low >= highY) continue;
                float ex = b.ExtentX(), ez = b.ExtentZ();
                if (b.Centre.x + ex > minX && b.Centre.x - ex < maxX && b.Centre.y + ez > minZ && b.Centre.y - ez < maxZ)
                    return true;
            }
            return false;
        }
        CellIndex idx = EnsureIndex();
        for (int cx = Cell(minX); cx <= Cell(maxX); cx++)
            for (int cz = Cell(minZ); cz <= Cell(maxZ); cz++)
            {
                int at = Array.BinarySearch(idx.Keys, Geometry2D.CellKey(cx, cz));
                if (at < 0) continue;
                for (int k = idx.Starts[at], end = idx.Starts[at + 1]; k < end; k++)
                {
                    int i = idx.BoxAt(k);
                    if (m_dropped != null && Array.BinarySearch(m_dropped, i) >= 0) continue;
                    Box b = At(i);
                    if (b.High <= lowY || b.Low >= highY) continue;
                    float ex = b.ExtentX(), ez = b.ExtentZ();
                    if (b.Centre.x + ex > minX && b.Centre.x - ex < maxX && b.Centre.y + ez > minZ && b.Centre.y - ez < maxZ)
                        return true;
                }
            }
        return false;
    }

    /// <summary>The first of <paramref name="walks"/> that meets a body, said with what and where ("a viaduct's pier at (x, z)");
    /// or null.</summary>
    internal string? FirstMet(IEnumerable<StairClearance> walks) => FirstMet(walks, out _);

    /// <summary><see cref="FirstMet(IEnumerable{StairClearance})"/>, and where (<paramref name="at"/>).</summary>
    internal string? FirstMet(IEnumerable<StairClearance> walks, out Vector2 at)
    {
        at = default;
        foreach (StairClearance w in walks)
            if (MetAt(w, out StructurePieceKind kind, out Source from) is Vector2 met)
            {
                at = met;
                return FormattableString.Invariant($"{Said(kind, from)} at ({met.x:F1}, {met.y:F1})");
            }
        return null;
    }

    /// <summary>The refusal's words for a walk in a viaduct's pier or the rock under it (<see cref="FirstMet"/>).</summary>
    internal const string InAPier = "a viaduct's pier";

    /// <summary>The refusal's words for a walk in a structure's body (RoadStairRuns.Refusal.InAStructure, its tally).</summary>
    internal const string InABody = "a structure's body";

    /// <summary>The refusal's words for a walk in another staircase's walk (<see cref="OfStaircase"/>).</summary>
    internal const string InAWalk = "another staircase's walk";

    /// <summary>The refusal's words for a walk in another staircase's railing (<see cref="OfStaircase"/>).</summary>
    internal const string InARailing = "another staircase's railing";

    /// <summary>A body met, in words, by what laid it (<see cref="FirstMet"/>).</summary>
    internal static string Said(StructurePieceKind kind, Source from) => from switch
    {
        Source.Walk => InAWalk,
        Source.Railing => InARailing,
        _ => Said(kind),
    };

    /// <summary>A body met, in words (<see cref="FirstMet"/>).</summary>
    internal static string Said(StructurePieceKind kind) => kind switch
    {
        StructurePieceKind.ViaductPier or StructurePieceKind.ViaductRock => InAPier,
        StructurePieceKind.ViaductDeck => "a viaduct's deck",
        StructurePieceKind.ViaductParapet => "a viaduct's arch or parapet",
        StructurePieceKind.Post => "a bridge's post or pier",
        StructurePieceKind.Beam => "a bridge's beam",
        StructurePieceKind.Deck => "a bridge's deck",
        StructurePieceKind.Stair or StructurePieceKind.StairStep or StructurePieceKind.StairFloor => "a structure's end step",
        StructurePieceKind.StairSupport => "another staircase's support",
        _ => InABody,
    };

    /// <summary>How many of <paramref name="walks"/> meet a body.</summary>
    internal int CountMet(IEnumerable<StairClearance> walks)
    {
        int n = 0;
        foreach (StairClearance w in walks) if (Meets(w)) n++;
        return n;
    }

    /// <summary>Two upright rectangles overlap (separating axes): the walk's about <paramref name="c"/> (half <paramref name="hz"/>
    /// along <paramref name="f"/>, <paramref name="hx"/> along <paramref name="r"/>) and the box's, with optional edge tolerance.</summary>
    private static bool Overlap(Vector2 c, Vector2 f, Vector2 r, float hz, float hx, Box b, float tolerance = 0f)
    {
        Vector2 u = b.U, v = new(-b.U.y, b.U.x), d = b.Centre - c;
        float bu = b.HalfU, bv = b.HalfV;
        bool Separated(Vector2 axis) =>
            FloatBits.Abs(Vector2.Dot(d, axis)) >= hz * FloatBits.Abs(Vector2.Dot(f, axis)) + hx * FloatBits.Abs(Vector2.Dot(r, axis))
                + bu * FloatBits.Abs(Vector2.Dot(u, axis)) + bv * FloatBits.Abs(Vector2.Dot(v, axis)) - tolerance;
        return !(Separated(f) || Separated(r) || Separated(u) || Separated(v));
    }

    // ---------------------------------------------------------------- a piece's body

    /// <summary>Whether <paramref name="piece"/> is a body a walk keeps out of: every piece a structure lays but a flair (a vine, a
    /// light: no support, no clearance), a ruin's debris on the riverbed, and a pier's rock (its pier is continued down through it instead,
    /// DvergrViaduct.VirtualPier).</summary>
    internal static bool IsBody(StructurePiece piece) =>
        piece.Kind is not (StructurePieceKind.Flair or StructurePieceKind.Debris or StructurePieceKind.ViaductRock);

    /// <summary>The body of <paramref name="piece"/>: its prefab's measured box (BuriedPieces.BoundsOf) turned as it is laid.
    /// Turned about the vertical alone: the box itself, along its own x (StairLayout.Right of its yaw, as SupportGraph.Piece turns
    /// it). Pitched or rolled: the box round it on the world's axes (StructurePlans.BodyBounds). A piece
    /// whose bounds are not measured is its origin (as StructurePlans.BodyBox reads it).</summary>
    internal static Box BodyOf(StructurePiece piece)
    {
        Vector3 at = piece.Position;
        if (!BuriedPieces.BoundsOf(piece.Prefab, out Vector3 min, out Vector3 max))
            return new Box(new Vector2(at.x, at.z), new Vector2(1f, 0f), 0f, 0f, at.y, at.y, piece.Kind);
        if (piece.PitchDegrees == 0f && piece.RollDegrees == 0f)
        {
            Vector2 x = StairLayout.Right(piece.YawDegrees), z = StairLayout.Forward(piece.YawDegrees);
            Vector3 mid = (min + max) * 0.5f, half = (max - min) * 0.5f;
            Vector2 centre = new Vector2(at.x, at.z) + x * mid.x + z * mid.z;
            return new Box(centre, x, half.x, half.z, at.y + mid.y - half.y, at.y + mid.y + half.y, piece.Kind);
        }
        StructurePlans.BodyBounds(piece, out Vector3 low, out Vector3 high);
        return new Box(new Vector2((low.x + high.x) * 0.5f, (low.z + high.z) * 0.5f), new Vector2(1f, 0f),
            (high.x - low.x) * 0.5f, (high.z - low.z) * 0.5f, low.y, high.y, piece.Kind);
    }

    /// <summary>The bodies of <paramref name="pieces"/> (<see cref="IsBody"/>, <see cref="BodyOf"/>), those <paramref name="keep"/>
    /// keeps; null for none.</summary>
    internal static StairKeepOut? OfPieces(IEnumerable<StructurePiece> pieces, Func<StructurePiece, bool>? keep = null,
        IEnumerable<(StructurePiece piece, float low, float high)>? columns = null)
    {
        var boxes = new List<Box>();
        var seen = new HashSet<(string, Vector3, float, float, float)>();
        foreach (StructurePiece p in pieces)
        {
            if (!IsBody(p) || (keep != null && !keep(p))) continue;
            // The same piece laid in two of the solves read (a bridge weathered and whole) is one body.
            if (!seen.Add((p.Prefab, p.Position, p.YawDegrees, p.PitchDegrees, p.RollDegrees))) continue;
            boxes.Add(BodyOf(p));
        }
        // A piece's footprint over heights of its own (a virtual pier's footing continued down through its rock).
        if (columns != null)
            foreach (var (p, low, high) in columns)
            {
                if (keep != null && !keep(p) || !(high > low)) continue;
                Box b = BodyOf(p);
                boxes.Add(new Box(b.Centre, b.U, b.HalfU, b.HalfV, low, high, b.Kind));
            }
        return boxes.Count == 0 ? null : new StairKeepOut(boxes);
    }

    // ---------------------------------------------------------------- a structure's bodies

    /// <summary>A staircase's supports made this generation, by the staircase and how many pieces it had.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<StairRun, (int count, StairKeepOut? bodies)> s_supports = new();

    /// <summary>The network's parts a walk keeps out of as this thread's island sees them (<see cref="ForWalk(WorldGenerator, RoadCrossing?, StructureEnds.End?, (float, float, float, float)?, out string)"/>):
    /// the structures laid (RoadNetworkGenerator.LaidStructures, in the order laid) with their bodies whole, and the staircases
    /// (StairStructures.Runs) with theirs (<see cref="OfStaircase"/>), unmerged. Read again only where those its island sees
    /// changed (<see cref="PartsChanged"/>: a staircase or a structure laid on its island or on none, or the network replaced),
    /// not on every walk: a cache, verdict-neutral (a staircase's bodies are read again where its pieces changed, as
    /// <see cref="OfStaircase"/> keeps them).</summary>
    private sealed class NetworkParts
    {
        /// <summary>With what else stands there for the search asking (GoesRound.Standing).</summary>
        public readonly (WorldGenerator world, int me, long version, object? standing) Key;
        public readonly RoadCrossing[] Laid;
        private readonly (StairKeepOut? bodies, bool solved)[] m_laid;
        private readonly (Vector2 low, Vector2 high)[] m_laidIn;
        private readonly WorldGenerator m_world;
        /// <summary>The rules they are read under: a walk under others, but for how long it searches, reads them again.</summary>
        public readonly RoadRules Rules;
        public readonly StairRun[] Runs;
        private readonly int[] m_counts;
        private readonly StairKeepOut?[] m_bodies;
        /// <summary>The bodies of the walks asked of these parts (<see cref="ForWalk(WorldGenerator, RoadCrossing?, StructureEnds.End?, (float, float, float, float)?, out string)"/>),
        /// by their own structure, end and region, with their road's crossings asked: kept across the sites met while the network stands.</summary>
        public readonly Dictionary<(RoadCrossing?, Vector2?, Vector2?, float?, (float, float, float, float)?), (StairKeepOut? bodies, string parts, RoadCrossing[]? mine)> Walks = new();

        public NetworkParts((WorldGenerator world, int me, long version, object? standing) key, WorldGenerator world, RoadRules rules)
        {
            Key = key;
            Laid = RoadNetworkGenerator.LaidStructures().ToArray();
            m_laid = new (StairKeepOut?, bool)[Laid.Length];
            m_laidIn = Array.ConvertAll(Laid, BridgeStructures.BoxOf);
            m_world = world;
            Rules = rules;
            IReadOnlyList<StairRun> runs = StairStructures.Runs;
            Runs = new StairRun[runs.Count];
            for (int i = 0; i < Runs.Length; i++) Runs[i] = runs[i];
            m_counts = new int[Runs.Length];
            m_bodies = new StairKeepOut?[Runs.Length];
            for (int i = 0; i < Runs.Length; i++) m_counts[i] = -1;
        }

        /// <summary>The <paramref name="i"/>th structure's bodies, whole, solved as a walk first comes near it: null too where nothing of it
        /// can reach into <paramref name="region"/> (x0, z0, x1, z1; null: everywhere), read from the box it stands in
        /// (BridgeStructures.BoxOf) without solving it. Solved late or early it is the same: no road laid after it changes the ground
        /// under it (RoadNetworkGenerator.UnderAPlannedStructure), and a generated one that shares its crossing has it solved before
        /// it is stored (RoadNetworkGenerator.SolveShared). A manual road that shares one lets go of its bodies: the next reads it as it
        /// stands. An island built on from a checkpoint has none of them kept: one it asks for is solved on the ground as the checkpoint
        /// left it, a road sharing the crossing stored before it included.</summary>
        public StairKeepOut? LaidBodies(int i, (float x0, float z0, float x1, float z1)? region)
        {
            if (m_laid[i].solved) return m_laid[i].bodies;
            if (!ForUncachedParts && region is var (x0, z0, x1, z1)
                && (m_laidIn[i].high.x <= x0 || m_laidIn[i].low.x >= x1 || m_laidIn[i].high.y <= z0 || m_laidIn[i].low.y >= z1)) return null;
            m_laid[i] = (OfLaid(Laid[i], m_world, Rules), true);
            return m_laid[i].bodies;
        }

        /// <summary>The <paramref name="i"/>th staircase's bodies (<see cref="OfStaircase"/>), read again where its pieces changed.</summary>
        public StairKeepOut? StaircaseBodies(int i, WorldGenerator world, RoadRules rules)
        {
            StairRun run = Runs[i];
            if (run.Pieces.Count != m_counts[i]) { m_bodies[i] = OfStaircase(run, world, rules); m_counts[i] = run.Pieces.Count; }
            return m_bodies[i];
        }

        private int[]? m_walked;

        /// <summary>Forgets <see cref="Walks"/> where a staircase's pieces changed since they were kept (as <see cref="StaircaseBodies"/> reads it again).</summary>
        public void ForgetWalksIfPiecesChanged()
        {
            if (m_walked == null) { m_walked = new int[Runs.Length]; for (int i = 0; i < Runs.Length; i++) m_walked[i] = Runs[i].Pieces.Count; return; }
            bool changed = false;
            for (int i = 0; i < Runs.Length; i++)
                if (Runs[i].Pieces.Count != m_walked[i]) { m_walked[i] = Runs[i].Pieces.Count; changed = true; }
            if (changed) Walks.Clear();
        }
    }

    /// <summary>This thread's <see cref="NetworkParts"/>, a worker's generation scratch: its key holds the generation's world, so
    /// the release after generation (RoadNetworkGenerator.ReleaseGenerationResources) drops it from every worker, idle or not.</summary>
    private sealed class PartsScratch : RoadNetworkGenerator.GenerationScratch
    {
        public NetworkParts? Network;
        internal override void Clear() => Network = null;
    }

    [ThreadStatic] private static PartsScratch? t_network;

    /// <summary>The parts' changes (<see cref="PartsChanged"/>): every one, and by the island that made them (0: none, or the
    /// network replaced, which every island sees).</summary>
    private static long s_partsChanges;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, System.Runtime.CompilerServices.StrongBox<long>> s_islandChanges = new();

    private static long ChangesOf(int island) => s_islandChanges.TryGetValue(island, out System.Runtime.CompilerServices.StrongBox<long>? box) ? System.Threading.Volatile.Read(ref box.Value) : 0;

    /// <summary>The changes to the parts island <paramref name="me"/> sees (<see cref="CrossIslandReads.Sees(int, int)"/>):
    /// every one on no island's thread (0), its own and none's on its own.</summary>
    private static long PartsVersion(int me) => me == 0 ? System.Threading.Volatile.Read(ref s_partsChanges) : ChangesOf(me) * 1_000_003L + ChangesOf(0);

    /// <summary>The staircases (StairStructures.Runs) or the structures laid (RoadNetworkGenerator.LaidStructures) changed, made
    /// on island <paramref name="tag"/> (<see cref="CrossIslandReads.Tag"/>; 0 for none, or the whole network replaced): every
    /// thread that sees it reads the parts again (<see cref="NetworkParts"/>). Called after the change is made.</summary>
    internal static void PartsChanged(int tag)
    {
        System.Threading.Interlocked.Increment(ref s_islandChanges.GetOrAdd(tag, _ => new System.Runtime.CompilerServices.StrongBox<long>()).Value);
        // An island hidden while it builds changes its own parts only: the reads off a worker see none of it until its show
        // (StructurePlans.IslandShown), when the public revision moves once.
        if (CrossIslandReads.IsHidden(tag)) return;
        System.Threading.Interlocked.Increment(ref s_partsChanges);
    }

#if ROADS_TESTS
    /// <summary>Tests only: read the network's parts afresh on every walk (no <see cref="NetworkParts"/> kept).</summary>
    internal static bool ForUncachedParts { get; set; }
#else
    /// <summary>The game always keeps the network's parts (the tests' oracle reads them afresh).</summary>
    private static bool ForUncachedParts => false;
#endif

    private static NetworkParts NetworkPartsOf(WorldGenerator world, RoadRules rules)
    {
        int me = CrossIslandReads.Me;
        var key = (world, me, PartsVersion(me), GoesRound.Standing);
        PartsScratch? scratch = t_network;
        if (!ForUncachedParts && scratch?.Network is NetworkParts had && had.Key.Equals(key) && had.Rules.SameButEffort(rules)) return had;
        var made = new NetworkParts(key, world, rules);
        if (!ForUncachedParts)
        {
            if (scratch == null || scratch.Released) t_network = scratch = new PartsScratch();
            scratch.Network = made;
        }
        return made;
    }

    /// <summary>Forget every structure's bodies (with the generation's layouts, RoadStairRuns.ResetCache).</summary>
    internal static void Reset()
    {
        PartsChanged(0);
        t_network = null;
        IslandMemos.Reset();
        s_supports.Clear();
        s_staircases.Clear();
        s_readOnce = new();
        s_unions.Clear();
        RoadStairRuns.ForgetFlightBodies();
        t_keepOutScratch?.Clear();
    }

    /// <summary>This thread's island is built (RoadNetworkGenerator.LetGoOfIsland): this thread's last walk's parts and flight, made on
    /// it, are let go of. The bodies the island's searches kept go with its memos (<see cref="IslandMemos.End"/>).</summary>
    internal static void ForgetThreadWalk()
    {
        // Emptied, not only dropped: the run holds it to its end (RoadNetworkGenerator.GenerationScratch).
        t_network?.Clear();
        t_keepOutScratch?.Clear();
    }

    /// <summary>A manual road is done with, off the islands (ManualRoads.ForgetSearch): this thread's last walk, and the bodies of the
    /// staircases it sees, read again as they stand by the next.</summary>
    internal static void ForgetWalks() => ForgetWalks(CrossIslandReads.Sees);

    /// <summary>This thread's island <paramref name="island"/> is built (RoadNetworkGenerator.LetGoOfIsland): its last walk, and the bodies of
    /// the island's staircases.</summary>
    internal static void ForgetIsland(int island) => ForgetWalks(of => of == island);

    private static void ForgetWalks(Func<int, bool> island)
    {
        ForgetThreadWalk();
        s_unions.Clear();
        foreach (StairRun run in s_staircases.Keys) if (island(run.Island)) s_staircases.TryRemove(run, out _);
        foreach (StairRun run in s_supports.Keys) if (island(run.Island)) s_supports.TryRemove(run, out _);
    }

    /// <summary>The bodies a flight off <paramref name="own"/>'s deck at its end <paramref name="at"/> keeps out of (the class's
    /// list): its own structure's but its ends' looks (<see cref="OfStructure"/>, deck) and but what it leaves the deck through
    /// (<see cref="Leaving"/>), every structure laid before its road that its island sees, whole
    /// (RoadNetworkGenerator.LaidStructures; one at its own site is its own), and every staircase's supports its island sees
    /// (StairStructures.Runs). Null for none.</summary>
    internal static StairKeepOut? ForFlight(RoadCrossing own, StructureEnds.End at, WorldGenerator world, RoadRules rules) => ForWalk(world, own, at, out _, rules);

    /// <summary>The road's own crossings as it lays its staircases, set on this thread while they are laid
    /// (RoadStairRuns.Lay, StructureEnds.MeetEnds; restored after): the structures of its own a staircase's walk keeps out of
    /// (<see cref="OwnDeck"/>). Null: none known.</summary>
    [ThreadStatic] internal static IReadOnlyList<RoadCrossing>? RoadCrossings;

    /// <summary>The bodies a staircase's walk keeps out of (the class's list), the one source for every staircase, any width, up
    /// or down: a flight off <paramref name="own"/>'s deck at its end <paramref name="at"/> its own structure's but its ends'
    /// looks (<see cref="OfStructure"/>, deck) and but what it leaves the deck through (<see cref="Leaving"/>); every structure
    /// laid before its road that its island sees, whole (RoadNetworkGenerator.LaidStructures; one at its own site is its own);
    /// and its road's own other structures (<see cref="RoadCrossings"/>), by their decks' bodies
    /// (<see cref="OwnDeck"/>); and every staircase its island sees (StairStructures.Runs): its supports, its
    /// walk and railings (<see cref="OfStaircase"/>). Null for none. <paramref name="parts"/>: what it is made of, by the parts'
    /// numbers this generation, compared where a layout is kept by it (RoadStairRuns.PlanKey): the same parts, the same bodies.</summary>
    internal static StairKeepOut? ForWalk(WorldGenerator world, RoadCrossing? own, StructureEnds.End? at, out string parts, RoadRules rules) =>
        ForWalk(world, own, at, null, out parts, rules);

    /// <summary><see cref="ForWalk(WorldGenerator, RoadCrossing?, StructureEnds.End?, out string)"/>, but only the parts whose
    /// bodies reach into <paramref name="region"/> (x0, z0, x1, z1; null: every part): a search held to a corridor tries no walk
    /// outside it (<see cref="SearchRegion"/>), so the parts outside meet none of its walks and are left out of what keeps its
    /// layout, verdict-neutral (a structure laid far off does not lay it again). A search's region is asked again; one
    /// laid flight's or road's own (<paramref name="once"/>) is not, and is not kept (<see cref="NetworkParts.Walks"/>).</summary>
    internal static StairKeepOut? ForWalk(WorldGenerator world, RoadCrossing? own, StructureEnds.End? at, (float x0, float z0, float x1, float z1)? region,
        out string parts, RoadRules rules, bool once = false)
    {
        NetworkParts network = NetworkPartsOf(world, rules);
        IReadOnlyList<RoadCrossing>? mine = RoadCrossings;
        if (ForUncachedParts || once) return ForWalkOf(network, world, own, at, region, mine, out parts, rules);
        network.ForgetWalksIfPiecesChanged();
        var key = (own, at?.Edge, at?.Up, at?.Height, region);
        if (network.Walks.TryGetValue(key, out var had) && SameCrossings(had.mine, mine)) { parts = had.parts; return had.bodies; }
        StairKeepOut? bodies = ForWalkOf(network, world, own, at, region, mine, out parts, rules);
        if (network.Walks.Count >= WalksKept) network.Walks.Clear();
        network.Walks[key] = (bodies, parts, mine == null ? null : new List<RoadCrossing>(mine).ToArray());
        return bodies;
    }

    /// <summary>Whether a walk's own road's crossings kept (<paramref name="kept"/>) are those asked now (<paramref name="mine"/>), one by one.</summary>
    private static bool SameCrossings(RoadCrossing[]? kept, IReadOnlyList<RoadCrossing>? mine)
    {
        if (kept == null || mine == null) return kept == null && mine == null;
        if (kept.Length != mine.Count) return false;
        for (int i = 0; i < kept.Length; i++) if (!ReferenceEquals(kept[i], mine[i])) return false;
        return true;
    }

    /// <summary>How many walks' bodies one network's parts keep (<see cref="NetworkParts.Walks"/>) before they are forgotten: a cache's size, no rule.</summary>
    private const int WalksKept = 4096;

    private sealed class KeepOutScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly List<Box> Boxes = new();
        public readonly List<StairKeepOut?> Parts = new();
        public readonly System.Text.StringBuilder Key = new();
        /// <summary>The last flight's bodies made on this thread, and what they were made of: the same structures and staircases
        /// give the same object (a layout laid from a row is kept by it, RoadStairRuns.RowLay).</summary>
        public readonly List<StairKeepOut?> LastOf = new();
        public StairKeepOut? Last;
        public bool HasLast;

        internal override void Clear()
        {
            Boxes.Clear(); Boxes.TrimExcess();
            Parts.Clear(); Parts.TrimExcess();
            Key.Clear();
            LastOf.Clear(); LastOf.TrimExcess();
            Last = null;
            HasLast = false;
        }
    }

    [ThreadStatic] private static KeepOutScratch? t_keepOutScratch;

    private static KeepOutScratch KeepOutScratchMine()
    {
        KeepOutScratch? s = t_keepOutScratch;
        if (s == null || s.Released) t_keepOutScratch = s = new KeepOutScratch();
        return s;
    }

    /// <summary><see cref="ForWalk(WorldGenerator, RoadCrossing?, StructureEnds.End?, (float, float, float, float)?, out string)"/> read from <paramref name="network"/>'s parts.</summary>
    private static StairKeepOut? ForWalkOf(NetworkParts network, WorldGenerator world, RoadCrossing? own, StructureEnds.End? at,
        (float x0, float z0, float x1, float z1)? region, IReadOnlyList<RoadCrossing>? mine, out string parts, RoadRules rules)
    {
        KeepOutScratch scratch = KeepOutScratchMine();
        List<StairKeepOut?> list = scratch.Parts;
        list.Clear();
        // Only the parts there are, and with a region only those whose bodies reach into it.
        void Add(StairKeepOut? p)
        {
            if (p == null || region is (float x0, float z0, float x1, float z1) && (p.m_maxX <= x0 || p.m_minX >= x1 || p.m_maxZ <= z0 || p.m_minZ >= z1)) return;
            list.Add(p);
        }
        try
        {
            if (own != null && at is StructureEnds.End end) Add(Leaving(OfStructure(own, world, whole: false, rules), end));
            RoadCrossing[] laidBefore = network.Laid;
            for (int i = 0; i < laidBefore.Length; i++)
                if (own == null || !ReferenceEquals(laidBefore[i], own) && !RoadCrossing.SameBanks(laidBefore[i], own)) Add(network.LaidBodies(i, region));
            if (mine != null)
            {
                for (int m = 0; m < mine.Count; m++)
                {
                    RoadCrossing c = mine[m];
                    if (own != null && (ReferenceEquals(c, own) || RoadCrossing.SameBanks(c, own))) continue;
                    // One laid before (a crossing shared with a road laid before it) is read whole, as laid.
                    bool alreadyLaid = false;
                    for (int i = 0; i < laidBefore.Length; i++)
                        if (ReferenceEquals(laidBefore[i], c) || RoadCrossing.SameBanks(laidBefore[i], c)) { alreadyLaid = true; break; }
                    if (alreadyLaid) continue;
                    Add(OwnDeck(c, world, rules));
                }
            }
            for (int i = 0; i < network.Runs.Length; i++) Add(network.StaircaseBodies(i, world, rules));
            System.Text.StringBuilder key = scratch.Key;
            key.Clear();
            for (int i = 0; i < list.Count; i++) key.Append(list[i]!.m_id).Append(',');
            parts = key.ToString();
            // A flight off a deck held to its walk's region (StructureEnds.ShortFlightOf, down): the bodies of those parts there alone
            // (InRegion), not the parts' whole union, whose every box (its own deck's whole) was indexed anew for each such walk.
            if (own != null && region is (float rx0, float rz0, float rx1, float rz1)) return InRegion(list, rx0, rz0, rx1, rz1);
            if (scratch.HasLast && scratch.LastOf.Count == list.Count)
            {
                bool same = true;
                for (int i = 0; i < list.Count && same; i++) same = ReferenceEquals(list[i], scratch.LastOf[i]);
                if (same) return scratch.Last;
            }
            // The same parts on another thread (a layout laid ahead, another flight's site on the island) give the same object too.
            // A cache, kept small (an island's last few sets): verdict-neutral.
            if (s_unions.Count > UnionsKept) s_unions.Clear();
            scratch.LastOf.Clear();
            scratch.LastOf.AddRange(list);
            scratch.HasLast = true;
            scratch.Last = s_unions.GetOrAdd(parts, _ => Union(list!));
            return scratch.Last;
        }
        finally
        {
            list.Clear();
        }
    }

    /// <summary>The bodies <paramref name="plan"/>, a road staircase laid out now, may meet (<see cref="ForWalk"/> of no deck): those
    /// reaching where its walk or the room beyond its ends stands. Null for none, or without a world.</summary>
    internal static StairKeepOut? ForLaid(StairPlan plan, WorldGenerator? world, RoadRules rules) => world == null ? null
        : ForWalk(world, null, null, StructureEnds.WalkRegion(new[] { plan }, BeyondReach), out _, rules, once: true);

    /// <summary>The bodies a road staircase's walk keeps out of where it is laid now (<see cref="ForWalk"/>
    /// of no deck), and its <paramref name="parts"/>, null without a world (and parts empty), for a search from <paramref name="a"/> to <paramref name="b"/>
    /// <paramref name="width"/> wide held to <paramref name="corridor"/>: only the parts reaching into its region
    /// (<see cref="SearchRegion"/>).</summary>
    internal static StairKeepOut? ForRoadStairs(WorldGenerator? world, out string parts, IReadOnlyList<Vector2>? corridor, float width, Vector2 a, Vector2 b, RoadRules rules)
    {
        parts = "";
        return world != null ? ForWalk(world, null, null, SearchRegion(corridor, width, a, b), out parts, rules) : null;
    }

    /// <summary>Where a search held to <paramref name="corridor"/> may try a walk: every piece's middle stands within its corridor's
    /// half width of it (StairLayout.CorridorHalfFor, Route.InCorridor), and a walking box (a piece's, a turn's filler's) reaches
    /// no further from a middle so held than the staircase's width and a piece's run (StairLayout.ClearanceOf's box, a filler
    /// within a row of its pivot): the corridor's bounds and its ends <paramref name="a"/>, <paramref name="b"/>, grown by those.
    /// A bound from the search's own rules, not a rule: null (every part) where the search has no corridor.</summary>
    internal static (float, float, float, float)? SearchRegion(IReadOnlyList<Vector2>? corridor, float width, Vector2 a, Vector2 b)
    {
        if (corridor == null || corridor.Count == 0) return null;
        float x0 = Mathf.Min(a.x, b.x), x1 = Mathf.Max(a.x, b.x), z0 = Mathf.Min(a.y, b.y), z1 = Mathf.Max(a.y, b.y);
        foreach (Vector2 p in corridor)
        {
            x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x);
            z0 = Mathf.Min(z0, p.y); z1 = Mathf.Max(z1, p.y);
        }
        float reach = StairLayout.CorridorHalfFor() + width + StairLayout.PieceRun;
        return (x0 - reach, z0 - reach, x1 + reach, z1 + reach);
    }

    /// <summary>A structure of a staircase's own road (<see cref="RoadCrossings"/>): its deck's bodies
    /// (<see cref="OfStructure"/>, not whole: the pieces past its deck's edges, its ends' steps and their parapets, are decided
    /// with the road's ends, as a flight's own deck is read). Unlike a flight, which leaves the deck through its edge
    /// (<see cref="Leaving"/>), a road's staircase meets its structure's end on land, so no joint is left out: a stringer's end
    /// standing past the deck's edge into the staircase's walk is kept out of (e.g. a beam at (1161, 5912) standing 0.3 m proud of
    /// a road staircase's first tread). Null for none.</summary>
    internal static StairKeepOut? OwnDeck(RoadCrossing crossing, WorldGenerator world, RoadRules rules) => OfStructure(crossing, world, whole: false, rules);

    /// <summary>The road search's model of a structure's deck a short end's way of steps, up or down, keeps out of (StructureEnds.Priced: an end's way is priced in the search, laid at commit): the deck as a road under
    /// it reads it (BridgeStructures.UnderDeckOf), in the kit it is drawn in before the support rule reads it
    /// (BridgeStructures.Drawn: its own numbers, no solve): its walk between its ends' edges, its surface, half width and
    /// floor's depth, and the supports its kit's owner keeps roads out of (DvergrViaduct.PierKeepOut's piers, the first among
    /// them; BridgeLayout.StoneKeepOut), each from the ground or its underside up to the deck's floor. Its railings stand on the
    /// deck within its edges, where a flight leaving through the end (<see cref="Leaving"/>) never walks. At commit the chosen
    /// crossing is solved whole and the flight judged on its real pieces (<see cref="OfStructure"/>), refused where it meets
    /// one. Null where the crossing has no deck. Kept by the same key as <see cref="OfStructure"/>.</summary>
    internal static StairKeepOut? DeckModel(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (crossing == null || world == null || !BridgeStructures.HasDeck(crossing)) return null;
        float deck = BridgeStructures.DeckHeight(crossing, world, rules);
        static int B(float v) => TerrainFingerprint.Bits(v);
        var key = (B(crossing.FromBank.x), B(crossing.FromBank.y), B(crossing.ToBank.x), B(crossing.ToBank.y), B(crossing.Width), B(deck), crossing.RaiseAtMost);
        var models = IslandMemos.For(world, rules).Models;
        if (models.TryGet(key, out StairKeepOut? known)) return known;
#if ROADS_TESTS
        WorkedOutForTests?.Invoke((key, false), rules);
#endif
        return models.Add(key, BridgeStructures.UnderDeckOf(crossing, world, BridgeStructures.Drawn(crossing, world, rules), rules)?.Bodies);
    }

    /// <summary><see cref="DeckModel"/> of the deck <paramref name="d"/>: its bodies, or null for none.</summary>
    internal static StairKeepOut? ModelOf(BridgeStructures.UnderDeck? d)
    {
        if (d == null) return null;
        Vector2 along = d.Far.Edge - d.Near.Edge;
        Vector2 u = along.sqrMagnitude > 1e-6f ? along.normalized : d.Dir;
        float floor = d.Deck - d.Floor;
        Box deck = new((d.Near.Edge + d.Far.Edge) * 0.5f, u, along.magnitude * 0.5f, d.Half, floor, d.Deck, StructurePieceKind.ViaductDeck);
        if (d.ViaductPierAlongs != null)
            return new StairKeepOut(new ViaductModel(deck, d.ViaductFromBank, d.Dir, d.Deck, floor, d.ViaductPierAlongs));
        BridgeStructures.KeptOut[] list = d.Supports;
        var boxes = new Box[1 + list.Length];
        boxes[0] = deck;
        for (int i = 0; i < list.Length; i++)
        {
            BridgeStructures.KeptOut s = list[i];
            boxes[i + 1] = new Box(s.Centre, d.Dir, s.HalfAlong, s.HalfAcross, float.IsNegativeInfinity(s.Underside) ? float.NegativeInfinity : d.Deck + s.Underside,
                floor, StructurePieceKind.ViaductPier);
        }
        return new StairKeepOut(boxes, takeOwnership: true);
    }

    /// <summary>The bodies of <paramref name="parts"/> that reach into the region (x0, z0, x1, z1), in their order,
    /// in one set (<see cref="Parts"/>: those parts): for walks within the region it meets what <see cref="Union"/> of them meets, the
    /// same body first (a box reaching nowhere into the region meets none of them; the boxes kept keep their order, so each cell
    /// lists them as the union does). A bound read from the walk itself (StructureEnds.WalkRegion), verdict-neutral. Null for no parts.</summary>
    internal static StairKeepOut? InRegion(IReadOnlyList<StairKeepOut?> parts, float x0, float z0, float x1, float z1)
    {
        if (parts.Count == 0) return null;
        List<Box> boxes = KeepOutScratchMine().Boxes;
        boxes.Clear();
        var of = new StairKeepOut[parts.Count];
        for (int k = 0; k < parts.Count; k++)
        {
            StairKeepOut p = of[k] = parts[k]!;
            int n = p.BoxCount;
            for (int i = 0; i < n; i++)
            {
                if (p.Dropped(i)) continue;
                Box b = p.At(i);
                float ex = b.ExtentX(), ez = b.ExtentZ();
                if (b.Centre.x + ex <= x0 || b.Centre.x - ex >= x1 || b.Centre.y + ez <= z0 || b.Centre.y - ez >= z1) continue;
                boxes.Add(b);
            }
        }
        Box[] arr;
        if (boxes.Count == 0) arr = Array.Empty<Box>();
        else { arr = new Box[boxes.Count]; boxes.CopyTo(arr); }
        boxes.Clear();
        return new StairKeepOut(arr, takeOwnership: true) { m_parts = of };
    }

    /// <summary>The bodies of every one of <paramref name="parts"/> in one set (the one part itself where there is one); null for
    /// none.</summary>
    internal static StairKeepOut? Union(IReadOnlyList<StairKeepOut> parts)
    {
        if (parts.Count == 1) return parts[0];
        List<Box> boxes = KeepOutScratchMine().Boxes;
        boxes.Clear();
        for (int p = 0; p < parts.Count; p++)
        {
            StairKeepOut k = parts[p];
            int n = k.BoxCount;
            for (int i = 0; i < n; i++)
                if (!k.Dropped(i)) boxes.Add(k.At(i));
        }
        if (boxes.Count == 0) return null;
        var arr = new Box[boxes.Count];
        boxes.CopyTo(arr);
        boxes.Clear();
        var of = new StairKeepOut[parts.Count];
        for (int p = 0; p < parts.Count; p++) of[p] = parts[p];
        return new StairKeepOut(arr, takeOwnership: true) { m_parts = of };
    }

    /// <summary>The walking boxes a flight's joining piece may have where it leaves the deck at <paramref name="at"/>, as
    /// StructureEnds.OnTheDeck meets the deck: its row the flight's width (BridgeLayout.EndStairsWidth) across the end edge, its run
    /// past it, at the heading the flight leaves on (StructureEnds.Flight's: StairLayout.SnapHeading off the edge); a floor at
    /// the deck's surface, a stair up whose low edge is the deck's edge, or a stair down whose high edge is (each by
    /// StairLayout.ClearanceOf, the one walking box).</summary>
    internal static List<StairClearance> JoinWalks(StructureEnds.End at)
    {
        float heading = StairLayout.SnapHeading(StairLayout.Bearing(at.Edge, at.Edge - at.Up));
        Vector2 dir = StairLayout.Forward(heading);
        float width = BridgeLayout.EndStairsWidth, run = StairLayout.PieceRun;
        var walks = new List<StairClearance>();
        walks.Add(StairLayout.ClearanceOf(false, at.Edge, dir, heading, at.Height, width, run, 0));
        for (int i = 0; i < StairLayout.ClearanceStretches; i++)
        {
            walks.Add(StairLayout.ClearanceOf(true, at.Edge, dir, heading, at.Height, width, run, i));
            walks.Add(StairLayout.ClearanceOf(true, at.Edge + dir * run, -dir, StairLayout.Wrap(heading + 180f), at.Height - StairLayout.PieceRise, width, run, i));
        }
        return walks;
    }

    /// <summary>The flight's own structure's bodies <paramref name="own"/> but those of its joint where it leaves the deck at
    /// <paramref name="at"/>: a body reaching within StructureEnds.JoinOverlap of the end's edge onto the deck (the end's joint,
    /// End.Joint: the joining piece's stretch on the structure) and up to the height of the joining piece's walk there
    /// (<see cref="JoinWalks"/>, its lowest walking box's bottom): the deck it walks off and the railing or parapet at its edge,
    /// met flush by design (a flush face read through a float's rounding on a diagonal heading is no verdict). A body reaching
    /// down under that walk is left out from it up only: its part under it stays a body (<see cref="Clipped"/>). Its piers and the
    /// rest of its deck, arches and parapets are still kept out. Kept by the structure's bodies, the end and the island that asked,
    /// until that island is built (<see cref="IslandMemos"/>).</summary>
    internal static StairKeepOut? Leaving(StairKeepOut? own, StructureEnds.End at)
    {
        if (own == null) return null;
        static int B(float v) => TerrainFingerprint.Bits(v);
        var key = (own, B(at.Edge.x), B(at.Edge.y), B(at.Up.x), B(at.Up.y), B(at.Height));
        var leaving = IslandMemos.Mine.Leaving;
        return leaving.TryGet(key, out StairKeepOut? known) ? known : leaving.Add(key, Left());
        StairKeepOut? Left()
        {
            float walk = float.PositiveInfinity;
            foreach (StairClearance w in JoinWalks(at)) walk = Mathf.Min(walk, w.Centre.y - w.Half.y);
            // The boxes left out, by their number in own's (with those own leaves out itself): the set is own's boxes but these,
            // not a copy of the rest (a deck's model is a few thousand boxes and an end drops a handful: hundreds of thousands
            // of such sets were copies of their models).
            var dropped = new List<int>();
            // A joint's body reaching down under the joint's walk is left out only from that walk up: the part under it stays a
            // body (Clipped), so the flight's own lower walk turning back under its deck's end meets it (e.g. a black marble
            // switchback's landing at -6125.7,55.77,-2457.9 under its viaduct's end, where the deck's edge blocks would stand in
            // its walk).
            List<(int i, float top)>? clipped = null;
            int kept = 0, had = 0;
            int count = own.BoxCount;
            for (int i = 0; i < count; i++)
            {
                if (own.Dropped(i)) { dropped.Add(i); continue; }
                had++;
                Box b = own.At(i);
                Vector2 v = new(-b.U.y, b.U.x);
                float onto = Vector2.Dot(b.Centre - at.Edge, at.Up);
                float reach = FloatBits.Abs(Vector2.Dot(b.U, at.Up)) * b.HalfU + FloatBits.Abs(Vector2.Dot(v, at.Up)) * b.HalfV;
                if (onto - reach <= StructureEnds.JoinOverlap && b.High > walk)
                {
                    dropped.Add(i);
                    if (b.Low < walk) (clipped ??= new()).Add((i, walk));
                    continue;
                }
                kept++;
            }
            if (clipped == null) return kept == had ? own : Without(own, dropped);
            // Some kept in part: own's boxes and index, each clipped one read with its clipped top.
            if (own.m_clipSingleIndex >= 0 && dropped.BinarySearch(own.m_clipSingleIndex) < 0)
                clipped.Add((own.m_clipSingleIndex, own.m_clipSingleTop));
            for (int i = 0; own.m_clipped != null && i < own.m_clipped.Length; i++)
            {
                int n = own.m_clipped[i];
                if (dropped.BinarySearch(n) < 0) clipped.Add((n, own.m_clipTops![i]));
            }
            if (clipped.Count == 1)
            {
                int ci = clipped[0].i;
                float ctop = clipped[0].top;
                int idx = dropped.BinarySearch(ci);
                if (idx >= 0) dropped.RemoveAt(idx);
                return new StairKeepOut(own, dropped.Count == 0 ? Array.Empty<int>() : dropped.ToArray(), ci, ctop, null, null);
            }
            clipped.Sort((x, y) => x.i.CompareTo(y.i));
            var clippedAt = new int[clipped.Count];
            var clipTops = new float[clipped.Count];
            for (int i = 0; i < clipTops.Length; i++) (clippedAt[i], clipTops[i]) = clipped[i];
            dropped.RemoveAll(i => Array.BinarySearch(clippedAt, i) >= 0);
            return new StairKeepOut(own, dropped.Count == 0 ? Array.Empty<int>() : dropped.ToArray(), -1, 0f, clippedAt, clipTops);
        }
    }

    /// <summary><paramref name="b"/> up to <paramref name="top"/> alone (its footprint, kind and source as they are): the part of a
    /// joint's body under the joint's walk (<see cref="Leaving"/>).</summary>
    private static Box Clipped(in Box b, float top) => new(b.Centre, b.U, b.HalfU, b.HalfV, b.Low, top, b.Kind, b.From);

    /// <summary><paramref name="of"/>'s bodies but its boxes <paramref name="dropped"/> (ascending, by their number in
    /// <paramref name="of"/>'s boxes, those it leaves out itself among them): a set that meets as a copy of the rest would; null
    /// for none left.</summary>
    internal static StairKeepOut? Without(StairKeepOut of, IReadOnlyList<int> dropped)
    {
        if (dropped.Count >= of.BoxCount) return null;
        int[] d = dropped.Count == 0 ? Array.Empty<int>() : new int[dropped.Count];
        for (int i = 0; i < d.Length; i++) d[i] = dropped[i];
        return new StairKeepOut(of, d, of.m_clipSingleIndex, of.m_clipSingleTop, of.m_clipped, of.m_clipTops);
    }

    /// <summary>The flights' sets made this generation, by the sets they are made of (<see cref="ForFlight"/>).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, StairKeepOut?> s_unions = new();

    /// <summary>How many of <see cref="s_unions"/> are kept before it is emptied: a cache's size, no rule.</summary>
    private const int UnionsKept = 64;

    /// <summary>Reads the bodies of every structure and staircase laid that this thread sees, so the first staircase or bridge planned beside them
    /// does not wait for all of them (<see cref="NetworkParts"/>).</summary>
    internal static void ReadStructures(WorldGenerator world, RoadRules rules)
    {
        foreach (RoadCrossing laid in RoadNetworkGenerator.LaidStructures())
        {
            RoadLifecycleManager.ThrowIfCancellationRequested();
            OfLaid(laid, world, rules);
        }
        foreach (StairRun run in StairStructures.Runs)
        {
            RoadLifecycleManager.ThrowIfCancellationRequested();
            OfStaircase(run, world, rules);
        }
    }

    /// <summary>The bodies, whole, of the structure laid at <paramref name="laid"/>: an island's own are its memos' (<see cref="OfStructure"/>).</summary>
    private static StairKeepOut? OfLaid(RoadCrossing laid, WorldGenerator world, RoadRules rules) =>
        !BridgeStructures.HasDeck(laid) ? null
        : ReadOnce(laid, world, rules, BridgeStructures.StandsAsPlanned, static (at, w, r) => Built(at, w, r), out StairKeepOut? bodies) ? bodies
        : OfStructure(laid, world, whole: true, rules);

    /// <summary>Off the islands, the bodies of what is laid are read once for every search however long it runs, and again only where it or something
    /// round it changed (<paramref name="standing"/>), other places standing there for the search among it: a player's searches end their memos with every road, and a staircase's search with no corridor
    /// asks for all there is. False on an island, and while one is generated (its roads are stored uncounted).</summary>
    private static bool ReadOnce<T>(T laid, WorldGenerator world, RoadRules rules, Func<T, Func<bool>> standing, Func<T, WorldGenerator, RoadRules, StairKeepOut?> read,
        out StairKeepOut? bodies) where T : class
    {
        bodies = null;
        if (CrossIslandReads.Me != 0 || RoadNetworkGenerator.IsGenerating) return false;
        // Nothing that reads what is laid asks what a road laid by hand is planned with besides (RoadRules.OfAManualRoad), nor how long a search runs.
        rules = rules.OfAManualRoad();
        var slot = s_readOnce.GetValue(laid, static _ => new System.Runtime.CompilerServices.StrongBox<LaidRead?>());
        LaidRead? had = System.Threading.Volatile.Read(ref slot.Value);
        if (had == null || !ReferenceEquals(had.World, world) || !had.Rules.SameButEffort(rules) || !had.Stands())
        {
#if ROADS_TESTS
            System.Threading.Interlocked.Increment(ref ReadForTests);
#endif
            Func<bool> stands = standing(laid);
            System.Threading.Volatile.Write(ref slot.Value, had = new LaidRead(world, rules, stands, read(laid, world, rules)));
        }
        bodies = had.Bodies;
        return true;
    }

    private static volatile System.Runtime.CompilerServices.ConditionalWeakTable<object, System.Runtime.CompilerServices.StrongBox<LaidRead?>> s_readOnce = new();

#if ROADS_TESTS
    /// <summary>How many times what is laid was read (<see cref="ReadOnce"/>), not taken as it stood.</summary>
    internal static int ReadForTests;
#endif

    private sealed record LaidRead(WorldGenerator World, RoadRules Rules, Func<bool> Stands, StairKeepOut? Bodies);

    /// <summary>The bodies of the structure at <paramref name="crossing"/> as its solve builds them now (<see cref="Built"/>), kept
    /// until the island that asked is built (<see cref="IslandMemos"/>); null where it lays nothing.</summary>
    internal static StairKeepOut? OfStructure(RoadCrossing crossing, WorldGenerator world, bool whole, RoadRules rules)
    {
        if (crossing == null || world == null || !BridgeStructures.HasDeck(crossing)) return null;
        float deck = BridgeStructures.DeckHeight(crossing, world, rules);
        static int B(float v) => TerrainFingerprint.Bits(v);
        var key = (B(crossing.FromBank.x), B(crossing.FromBank.y), B(crossing.ToBank.x), B(crossing.ToBank.y), B(crossing.Width), B(deck), crossing.RaiseAtMost, whole);
        var structures = IslandMemos.For(world, rules).Structures;
        if (structures.TryGet(key, out StairKeepOut? known)) return known;
#if ROADS_TESTS
        WorkedOutForTests?.Invoke((key, true), rules);
#endif
        return structures.Add(key, Built(crossing, world, rules, whole));
    }

#if ROADS_TESTS
    /// <summary>Told of each structure whose bodies are worked out (<see cref="OfStructure"/>, <see cref="DeckModel"/>), not taken as kept.</summary>
    internal static Action<object, RoadRules>? WorkedOutForTests;
#endif

    /// <summary>The bodies of the structure at <paramref name="crossing"/> as its solve builds them now, made afresh (the audit's,
    /// on the finished ground, whole; <see cref="OfStructure"/> keeps them for a generation), or null where it lays nothing. A
    /// viaduct's own solve whole (DvergrViaduct.Solve: its pieces and its piers' virtual piers); any other kit's every piece it may be
    /// laid with (BridgeStructures.EveryPieceItMayLay). Not <paramref name="whole"/>: but the pieces past its deck's edges (its
    /// ends' steps and their parapets), its deck's alone.</summary>
    internal static StairKeepOut? Built(RoadCrossing crossing, WorldGenerator world, RoadRules rules, bool whole = true)
    {
        IEnumerable<StructurePiece> pieces;
        List<(StructurePiece, float, float)>? columns = null;
        if (BridgeStructures.IsViaduct(crossing, world, rules))
        {
            pieces = DvergrViaduct.Solve(crossing, world, world.GetSeed(), ruin: false, out DvergrViaduct.HoldReport report, rules, say: false);
            // Each pier on a rock continued down through it to the ground, its virtual pier, a body as the
            // pier is (the rock itself none: what of it a walk meets is carved in game, RoadRockHit.Judged).
            foreach (DvergrViaduct.PierRock rock in report.Rocks)
                foreach (StructurePiece footing in DvergrViaduct.VirtualPier(crossing, rock, out float low, out float high))
                    (columns ??= new()).Add((footing, low, high));
        }
        else pieces = new List<StructurePiece>(BridgeStructures.EveryPieceItMayLay(crossing, world, rules));
        Func<StructurePiece, bool>? keep = null;
        if (!whole)
        {
            var (near, far) = BridgeStructures.Ends(crossing, world, rules);
            keep = p =>
            {
                Vector2 at = BodyOf(p).Centre;
                return Vector2.Dot(at - near.Edge, near.Up) >= 0f && Vector2.Dot(at - far.Edge, far.Up) >= 0f;
            };
        }
        return OfPieces(pieces, keep, columns);
    }

    /// <summary>The supports of the staircase <paramref name="run"/> as it is laid (StairStructures: its pillars, stacked blocks and
    /// walls, StructurePieceKind.StairSupport), kept while it has as many pieces; null for none.</summary>
    internal static StairKeepOut? OfSupports(StairRun run)
    {
        int count = run.Pieces.Count;
        if (s_supports.TryGetValue(run, out var known) && known.count == count) return known.bodies;
        StairKeepOut? bodies = OfPieces(run.Pieces, p => p.Kind == StructurePieceKind.StairSupport);
        s_supports[run] = (count, bodies);
        return bodies;
    }

    /// <summary>A staircase laid before as another staircase's walk keeps out of it (<see cref="ForWalk"/>): its supports
    /// (<see cref="OfSupports"/>); its walk too, every walking box it stores (StairRun.Clearances, the boxes
    /// its own search was judged by: StairLayout.ClearanceOf), and its railings as its kit lays them (StairStructures.Dressing,
    /// the one call of a staircase's kit, on the finished ground as it stands: its posts and rails, StairRailing.Lay). Kept while
    /// it has as many pieces, off the islands while nothing round it changed too (<see cref="ReadOnce"/>); null for none. Its own road's staircases are not read here: they are this road's
    /// (RoadStairRuns.OverStairs).</summary>
    internal static StairKeepOut? OfStaircase(StairRun run, WorldGenerator? world, RoadRules rules)
    {
        if (world != null && ReadOnce(run, world, rules, StairStructures.StandsAsPlanned, StaircaseBodies, out StairKeepOut? read)) return read;
        int count = run.Pieces.Count;
        if (s_staircases.TryGetValue(run, out var known) && known.count == count) return known.bodies;
        StairKeepOut? bodies = StaircaseBodies(run, world, rules);
        s_staircases[run] = (count, bodies);
        return bodies;
    }

    /// <summary>A staircase's bodies as <see cref="OfStaircase"/> reads them (its supports, walk and railings),
    /// made afresh; null for none.</summary>
    internal static StairKeepOut? StaircaseBodies(StairRun run, WorldGenerator? world, RoadRules rules)
    {
        var boxes = new List<Box>();
        if (OfSupports(run) is StairKeepOut supports) boxes.AddRange(supports.KeptBoxes());
        foreach (StairClearance w in run.Clearances) boxes.Add(WalkBox(w));
        if (world != null)
            foreach (StructurePiece p in RailingsOf(run, world, rules)) boxes.Add(BodyOf(p).As(Source.Railing));
        return boxes.Count == 0 ? null : new StairKeepOut(boxes);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<StairRun, (int count, StairKeepOut? bodies)> s_staircases = new();

    /// <summary>A stored walking box as a body (<see cref="OfStaircase"/>): its footprint and heights as stored, along its own
    /// x (StairLayout.Right of its yaw) as <see cref="BodyOf"/> turns a piece's box.</summary>
    internal static Box WalkBox(in StairClearance w) =>
        new(new Vector2(w.Centre.x, w.Centre.z), StairLayout.Right(w.YawDegrees), w.Half.x, w.Half.z, w.Centre.y - w.Half.y, BridgeStructures.PassUnderTop(w),
            StructurePieceKind.StairStep, Source.Walk);

    /// <summary>A staircase's railings as its kit lays them now (StairStructures.Dressing, without the posts it shares with those
    /// it meets: those stand for both): its posts and rails (StairRailing.Lay's, StructurePieceKind.Post and Beam).</summary>
    internal static List<StructurePiece> RailingsOf(StairRun run, WorldGenerator world, RoadRules rules) =>
        StairStructures.Dressing(run, world, StructureGround.Vertices(world, rules), new StairSupport.Shortfall(), false)
            .FindAll(p => p.Kind is StructurePieceKind.Post or StructurePieceKind.Beam);

    // ---------------------------------------------------------------- the road's one list

    /// <summary>The refusal's words for a road whose staircase walks in a body (<see cref="WalkRefusal"/>).</summary>
    internal const string WalkInABody = "a staircase's walk in a structure or another staircase";

    /// <summary>Why a road's staircases may not be laid as planned, and where: a walking box of one of
    /// <paramref name="stairs"/> (its road staircases, approaches and entries) meets the bodies a road staircase keeps out of
    /// (<see cref="ForWalk"/>, its own road's <paramref name="crossings"/> among them), or one of a flight off one of its decks
    /// meets that flight's (<see cref="ForWalk"/> of its deck and end). The searches keep every walk out as they expand; this is
    /// the road's one final reading of the same rule (RoadNetworkGenerator.RoadRefusal). Null where none.</summary>
    internal static string? WalkRefusal(IEnumerable<RoadStairSpan> stairs, IReadOnlyList<RoadCrossing> crossings, WorldGenerator? world, out Vector2 at, RoadRules rules)
    {
        at = default;
        if (world == null) return null;
        IReadOnlyList<RoadCrossing>? was = RoadCrossings;
        RoadCrossings = crossings;
        try
        {
            // Only what stands where its walks do.
            var walks = StructureEnds.WalkRegion(stairs.Where(s => !s.Existing).Select(s => s.Plan)
                .Concat(crossings.Where(c => !c.Shared).SelectMany(c => new[] { c.FromEnd, c.ToEnd }).Select(e => e?.Flight?.Plan).OfType<StairPlan>()));
            StairKeepOut? bodies = ForWalk(world, null, null, walks, out _, rules, once: true);
            foreach (RoadStairSpan span in stairs)
            {
                if (span.Existing) continue;
                StairKeepOut? walkBodies = bodies;
                // A staircase off a viaduct's deck row (RoadCrossing.FromRowStairs / ToRowStairs) leaves its own crossing's
                // deck edge through that end's joint, just as a DeckFlight does: exempt that joint via the one ForWalk owner.
                if (span.DeckTop is { } deck)
                    foreach (RoadCrossing c in crossings)
                    {
                        if (c.FromRowStairs && c.FromEnd is StructureEnds.End fe && Vector2.Distance(fe.Edge, deck.Edge) <= 0.5f)
                        { walkBodies = ForWalk(world, c, fe, walks, out _, rules, once: true); break; }
                        if (c.ToRowStairs && c.ToEnd is StructureEnds.End te && Vector2.Distance(te.Edge, deck.Edge) <= 0.5f)
                        { walkBodies = ForWalk(world, c, te, walks, out _, rules, once: true); break; }
                    }
                if (walkBodies != null && walkBodies.FirstMet(span.Plan.Clearances, out at) is string met) return WalkInABody + ": " + met;
            }
            // Its own walk too: a staircase over its own lower rows only with a walker's headroom (StairLayout.OverItsOwnWalk).
            foreach (RoadStairSpan span in stairs)
                if (!span.Existing && StairLayout.OverItsOwnWalk(span.Plan, out string ownWalk) is Vector2 over)
                {
                    DevBuild.Count(ref RoadStairRuns.OverItsOwnWalkRefused);
                    at = over;
                    return FormattableString.Invariant($"{WalkInABody}: {StairLayout.OverItsOwnWalkSaid}: {ownWalk} at ({over.x:F1}, {over.y:F1})");
                }
            foreach (RoadCrossing c in crossings)
            {
                if (c.Shared) continue;
                foreach (StructureEnds.End? e in new[] { c.FromEnd, c.ToEnd })
                    if (e is StructureEnds.End { Flight: DeckFlight flight } end
                        && ForWalk(world, c, end, walks, out _, rules, once: true)?.FirstMet(flight.Plan.Clearances, out at) is string inFlight)
                        return WalkInABody + ": " + inFlight;
            }
            return null;
        }
        finally { RoadCrossings = was; }
    }

    // ---------------------------------------------------------------- a structure laid after a staircase

    /// <summary>The refusal's words for a structure whose bodies stand in a staircase's walk
    /// (<see cref="StructureRefusal"/>).</summary>
    internal const string ThroughAWalk = "a structure through a staircase's walk";

    /// <summary>Why a structure laid after the staircases in the network may not stand where it is planned,
    /// and where: its bodies, whole, as its solve builds them now (<see cref="OfStructure"/>), meet a walking box of a staircase
    /// its island sees (StairStructures.Runs, StairRun.Clearances) — the one keep-out read the other way (the staircase laid
    /// first). Its railings may still pass through. Null where none is met.</summary>
    internal static string? StructureRefusal(IEnumerable<RoadCrossing> crossings, WorldGenerator? world, out Vector2 at, RoadRules rules)
    {
        at = default;
        if (world == null) return null;
        IReadOnlyList<StairRun> runs = StairStructures.Runs;
        if (runs.Count == 0) return null;
        foreach (RoadCrossing c in crossings)
        {
            if (c.Shared || OfStructure(c, world, whole: true, rules) is not StairKeepOut bodies) continue;
            foreach (StairRun run in runs)
                foreach (StairClearance w in run.Clearances)
                    if (bodies.MetAt(w, out StructurePieceKind kind) is Vector2 met)
                    {
                        at = met;
                        return FormattableString.Invariant(
                            $"{ThroughAWalk}: {Said(kind)} at ({met.x:F1}, {met.y:F1}) in the staircase ({run.From.x:F0}, {run.From.y:F0})->({run.To.x:F0}, {run.To.y:F0})");
                    }
        }
        return null;
    }
}
