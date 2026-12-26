using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Small cuts where the ground covers a walk (one owner): a row of a piece is cut out where the ground covers more than half of
/// it or any of it deeper than StairCover.TreadEdge, to CutBelowSurface under the walk; the treads near either end are kept clear of
/// other earthwork; where a staircase is kept off earthwork (an approach) a piece's and a turn's wedge's burial is read over its
/// whole walking surface (Cover, the one reading the search, the approach's refusal and the tests share).
/// </summary>
public static partial class StairLayout
{
    /// <summary>Where the ground covers a walking surface it is lowered to this far below
    /// it (a small earthwork to expose it, if required, but at a cost: hugging is preferred). The cost is the search's
    /// burial cost; the cut is what that cost pays for.</summary>
    public const float CutBelowSurface = 0.15f;

    /// <summary>Ground up to this far above the line of a stair's step nosings (or a
    /// floor's top) is flush with it, not covering it: a tread lies a step below the line.</summary>
    public const float CoverTolerance = 0.1f;

    /// <summary>Cut points stand this far apart across and along a piece.</summary>
    public const float CutSpacing = 0.5f;

    /// <summary>How far round each cut point the ground is lowered. Cut points
    /// stand 0.5 m apart and terrain vertices 1 m apart, so this reaches every
    /// vertex under the cut stretch (half the 1 m diagonal is 0.71 m).</summary>
    public const float CutRadius = 0.75f;
    /// <summary>The width a staircase's cut is committed at: twice its radius.</summary>
    public const float CutWidth = CutRadius * 2f;

    /// <summary>Walked-surface sample spacing, matching <see cref="CutSpacing"/> (0.5 m): Valheim's heightmap is a 1 m bilinear
    /// vertex grid, so 0.5 m reads every vertex and midpoint across a 2 x 2 m piece (25 points, covering edges and corners)
    /// during both layout search and finished-plan <see cref="Cover"/> verification.</summary>
    internal const float SurfaceSpacing = CutSpacing;

    /// <summary>The walking height <paramref name="along"/> metres on from a piece's back edge (a stair rises along it), less
    /// <paramref name="below"/>. One expression, rounded once: the game's Mono works floats wider than float and rounds at the
    /// store, so taking <paramref name="below"/> off a rounded walk height can move the last bit.</summary>
    internal static float WalkHeight(bool stair, float height, float along, float below = 0f) => height + (stair ? PieceRise * along / PieceRun : 0f) - below;

    private static Vector3 WalkPoint(bool stair, Vector2 back, Vector2 dir, Vector2 right, float height, float along, float side)
    {
        Vector2 p = back + dir * along + right * side;
        return new Vector3(p.x, WalkHeight(stair, height, along), p.y);
    }

    /// <summary>The complete walked surface, its boundary included, whether or not cuts were emitted.
    /// Uses the same surface transform as AddCuts and the kit's actual filler dimensions.</summary>
    internal static IEnumerable<Vector3> WalkingSurface(StairPiece piece)
    {
        if (piece.Kind == StairPieceKind.Support) yield break;
        var (back, heading, across, depth, height) = Footprint(piece);
        foreach (Vector3 sample in WalkingSurface(piece.Kind == StairPieceKind.Stair, back, heading, height, across, depth)) yield return sample;
    }

    /// <summary>Appends <see cref="WalkingSurface(StairPiece)"/>'s points directly to <paramref name="dst"/> without an
    /// iterator allocation.</summary>
    internal static void AppendWalkingSurface(StairPiece piece, List<Vector3> dst)
    {
        if (piece.Kind == StairPieceKind.Support) return;
        var (back, heading, across, depth, height) = Footprint(piece);
        bool stair = piece.Kind == StairPieceKind.Stair;
        Vector2 dir = Forward(heading), right = Right(heading);
        for (float along = 0f; along <= depth + 0.001f; along += SurfaceSpacing)
            for (float side = -across / 2f; side <= across / 2f + 0.001f; side += SurfaceSpacing)
                dst.Add(WalkPoint(stair, back, dir, right, height, along, side));
    }

    /// <summary>A walked piece's footprint as its walking surface is read (<see cref="WalkingSurface(StairPiece)"/>): its back
    /// edge's centre, the heading it is walked on, its size across and along that heading (a filler's its kit's), and its
    /// walking height at its back edge (a stair's low edge, a floor's top). Every flat piece's size is its kit's
    /// (<see cref="StairKit.FlatOf"/>, the one owner): a filler's, and a floor laid of a smaller piece (a join's column of the
    /// kit's <see cref="StairKit.HalfFloor"/>), as well as a 2 x 2 floor's.</summary>
    internal static (Vector2 back, float heading, float across, float depth, float height) Footprint(StairPiece piece)
    {
        StairKit kit = StairKit.OfPrefab(piece.Prefab);
        bool stair = piece.Kind == StairPieceKind.Stair;
        float across = PieceRun, depth = PieceRun;
        if (!stair) { FillerKind flat = kit.FlatOf(piece.Prefab); across = flat.Across; depth = flat.Depth; }
        float heading = stair ? Wrap(piece.YawDegrees + 180f) : piece.YawDegrees;
        Vector2 back = new Vector2(piece.Position.x, piece.Position.z) - Forward(heading) * (depth / 2f);
        return (back, heading, across, depth, piece.Position.y + (stair ? 0f : kit.FloorTop));
    }

    /// <summary>Whether a piece is a whole floor (<see cref="Footprint"/> a piece square both ways): a row's lane a reader
    /// may carry a join or a road on from, not a join's column of smaller pieces.</summary>
    internal static bool WholeFloor(StairPiece piece)
    {
        if (piece.Kind != StairPieceKind.Landing) return false;
        var (_, _, across, depth, _) = Footprint(piece);
        return across >= PieceRun - 0.01f && depth >= PieceRun - 0.01f;
    }

    private static IEnumerable<Vector3> WalkingSurface(bool stair, Vector2 back, float heading, float height, float across, float depth)
    {
        Vector2 dir = Forward(heading), right = Right(heading);
        for (float along = 0f; along <= depth + 0.001f; along += SurfaceSpacing)
            for (float side = -across / 2f; side <= across / 2f + 0.001f; side += SurfaceSpacing)
                yield return WalkPoint(stair, back, dir, right, height, along, side);
    }

    /// <summary>
    /// How deep the ground stands over a walked piece, point by point (one owner of "a walked piece is buried in the ground"
    /// where no earthwork uncovers it: an approach's search, its refusal and the tests' oracle all read this): the ground
    /// less the walking height at every point of <see cref="WalkingSurface(StairPiece)"/>, its edges included. Read at the
    /// piece's inside only (the search read 0.5–1.5 m along, 0.9 m across; the refusal its cut rows), a stair just past a
    /// switchback pad at the Mountain tower had its side edge 0.53 m under the tower's raised corner while every inside
    /// point stood clear. The edges are read where they are, with no inset: the edge is where a player sees the slope come
    /// through the piece. Positive where the ground covers the surface.
    /// </summary>
    internal static IEnumerable<(Vector3 at, float depth)> Cover(IEnumerable<Vector3> surface, Func<float, float, float> ground)
    {
        foreach (Vector3 s in surface) yield return (s, ground(s.x, s.z) - s.y);
    }

    /// <summary>Whether the ground over a walking surface's box (<paramref name="back"/>, <paramref name="across"/> by
    /// <paramref name="depth"/>, padded a centimetre past the surface loop's overshoot) can stand at most <paramref name="atMost"/>
    /// over its lowest point (<paramref name="height"/>, its top at its back: a stair's rises from there), by the most the ground can
    /// read anywhere in the box (RoadStairRuns.HighestOver, false where that is not known), with a millimetre for the rounding of a
    /// point's weighted mean (wider on the game's Mono). Where it holds, no point of the surface can be read deeper than
    /// <paramref name="atMost"/>, so reading them cannot change <see cref="DeepestOver"/>'s answer.</summary>
    private static bool BoundedClear(Vector2 back, Vector2 dir, Vector2 right, float across, float depth, float height, Func<float, float, float> ground, float atMost)
    {
        Vector2 a = back + right * (-across / 2f), b = back + right * (across / 2f), c = a + dir * depth, d = b + dir * depth;
        const float pad = 0.01f;
        float minX = Mathf.Min(Mathf.Min(a.x, b.x), Mathf.Min(c.x, d.x)) - pad, maxX = Mathf.Max(Mathf.Max(a.x, b.x), Mathf.Max(c.x, d.x)) + pad;
        float minZ = Mathf.Min(Mathf.Min(a.y, b.y), Mathf.Min(c.y, d.y)) - pad, maxZ = Mathf.Max(Mathf.Max(a.y, b.y), Mathf.Max(c.y, d.y)) + pad;
        float hi = RoadStairRuns.HighestOver(ground, minX, maxX, minZ, maxZ);
        return hi - height + 0.001f <= atMost;
    }

    /// <summary>The deepest the ground stands over the walking surface <see cref="WalkingSurface(bool, Vector2, float, float, float, float)"/>
    /// lays out (<see cref="Cover"/>), 0 where it stands clear everywhere, read no further once deeper than
    /// <paramref name="enough"/> (the search's refusal: the rest cannot change it); the same lattice point for point, read with plain loops: the search reads every candidate piece and wedge so,
    /// and an iterator per reading was garbage on the worker threads.</summary>
    internal static float DeepestOver(bool stair, Vector2 back, float heading, float height, float across, float depth,
        Func<float, float, float> ground, float enough = float.PositiveInfinity, float ignoreAtMost = 0f, float spacing = SurfaceSpacing)
    {
        Vector2 dir = Forward(heading), right = Right(heading);
        float deepest = 0f;
        // Ground nowhere deeper than ignoreAtMost anywhere its box can read: callers ignoring up to ignoreAtMost see 0.
        if (BoundedClear(back, dir, right, across, depth, height, ground, ignoreAtMost)) return 0f;
        var lattice = ground.Target as RoadStairRuns.LatticeGround;
        RoadStairRuns.GroundScratch? scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
        // When stopping at a finite refusal cap, sample the corners, edge midpoints and centre first (each is an exact lattice
        // point when depth is a multiple of 2*spacing and half-width is a multiple of spacing) to reject buried
        // pieces in at most 9 ground reads.
        float half = across * 0.5f;
        if (enough < float.PositiveInfinity
            && FloatBits.Abs(depth / (2f * spacing) - Mathf.Round(depth / (2f * spacing))) < 1e-4f
            && FloatBits.Abs(half / spacing - Mathf.Round(half / spacing)) < 1e-4f)
        {
            for (int a = 0; a <= 2; a++)
            {
                float along = a == 0 ? 0f : a == 1 ? depth * 0.5f : depth;
                for (int s = -1; s <= 1; s++)
                {
                    Vector3 pt = WalkPoint(stair, back, dir, right, height, along, s * half);
                    float g = lattice != null ? RoadStairRuns.GroundAt(scratch!, pt.x, pt.z, lattice.World) : ground(pt.x, pt.z);
                    float d = g - pt.y;
                    if (d > enough) return d;
                }
            }
        }
        for (float along = 0f; along <= depth + 0.001f; along += spacing)
            for (float side = -half; side <= half + 0.001f; side += spacing)
            {
                Vector3 s = WalkPoint(stair, back, dir, right, height, along, side);
                float g = lattice != null ? RoadStairRuns.GroundAt(scratch!, s.x, s.z, lattice.World) : ground(s.x, s.z);
                deepest = Mathf.Max(deepest, g - s.y);
                if (deepest > enough) return deepest;
            }
        return deepest;
    }

    /// <summary>Whether every point of <see cref="WalkingSurface(bool, Vector2, float, float, float, float)"/> satisfies
    /// <paramref name="allowed"/>, walked with plain loops to avoid per-candidate iterator allocations.</summary>
    internal static bool AllOnSurface(bool stair, Vector2 back, float heading, float height, float across, float depth,
        Func<Vector3, bool> allowed)
    {
        Vector2 dir = Forward(heading), right = Right(heading);
        float half = across * 0.5f;
        // Pre-screen the four corners and centre (exact lattice points when depth and half are multiples of SurfaceSpacing)
        // so blocked approach rows reject in at most 5 checks instead of scanning up to 45 points.
        if (FloatBits.Abs(depth / (2f * SurfaceSpacing) - Mathf.Round(depth / (2f * SurfaceSpacing))) < 1e-4f
            && FloatBits.Abs(half / SurfaceSpacing - Mathf.Round(half / SurfaceSpacing)) < 1e-4f)
        {
            if (!allowed(WalkPoint(stair, back, dir, right, height, 0f, -half))) return false;
            if (!allowed(WalkPoint(stair, back, dir, right, height, 0f, half))) return false;
            if (!allowed(WalkPoint(stair, back, dir, right, height, depth, -half))) return false;
            if (!allowed(WalkPoint(stair, back, dir, right, height, depth, half))) return false;
            if (!allowed(WalkPoint(stair, back, dir, right, height, depth * 0.5f, 0f))) return false;
        }
        for (float along = 0f; along <= depth + 0.001f; along += SurfaceSpacing)
            for (float side = -half; side <= half + 0.001f; side += SurfaceSpacing)
                if (!allowed(WalkPoint(stair, back, dir, right, height, along, side))) return false;
        return true;
    }

    /// <summary>How deep the ground stands over the fillers of the wedge a turn of <paramref name="turn"/> heading steps off a
    /// piece walking <paramref name="from"/> opens, pivoting on <paramref name="pivot"/> (StairFiller.Choose's fillers, as the
    /// kit lays them, read round the origin and moved to the pivot, allocating nothing: StairFiller.Around and At, as
    /// Route.WedgeHeld reads them; level with the piece before, its top <paramref name="height"/>): each over its whole walking
    /// surface, its edges included (<see cref="DeepestOver"/>). Read before at the wedge's middle and its open side only, a
    /// filler at the Mountain tower stood 0.72 m into the slope at its edge.</summary>
    internal static float WedgeBuried(Vector2 pivot, float from, float height, int turn, float width, bool offFloor, FillerKind[]? fillers,
        Func<float, float, float> ground, float enough = float.PositiveInfinity) =>
        WedgeBuried(pivot, height, StairFiller.Around(from, turn, width, offFloor, fillers), ground, enough);

    /// <summary><see cref="WedgeBuried(Vector2, float, float, int, float, bool, FillerKind[]?, Func{float, float, float}, float)"/> with <paramref name="around"/> already resolved.</summary>
    internal static float WedgeBuried(Vector2 pivot, float height, FillerPiece[] around, Func<float, float, float> ground, float enough = float.PositiveInfinity, float ignoreAtMost = 0f, float spacing = SurfaceSpacing)
    {
        float deepest = 0f;
        for (int i = 0; i < around.Length; i++)
        {
            FillerPiece filler = StairFiller.At(around[i], pivot);
            float bound = deepest > ignoreAtMost ? deepest : ignoreAtMost;
            deepest = Mathf.Max(deepest, DeepestOver(false, filler.Back, filler.Heading, height, filler.Across, filler.Depth, ground, enough, bound, spacing));
            if (deepest > enough) break;
        }
        return deepest;
    }

    /// <summary>How far from either end a staircase's treads are kept clear of earthwork
    /// that is not its own. A road meeting a staircase is held at the staircase's end height
    /// and runs on from there, its blend and fill reaching several metres past its edge; with
    /// nothing to stop it, it would cover the last steps. As set (RoadRules, the config's; tests vary it).</summary>
    internal static float EndGuardReach => RoadRules.Ambient.EndGuardReach;

    public const float DefaultEndGuardReach = 8f;

    /// <summary>Cut points under every tread and landing within <see cref="EndGuardReach"/> of the foot or the top ALONG THE
    /// WALK (a lower leg of a folded flight, however near the top across the ground, is not
    /// its end), whether the natural ground covers them or not: the terrain writer lowers ground (a road's fill included) to a
    /// cut, and never raises it. <paramref name="walk"/>: where each walked step's pieces start in the plan and how far the walk
    /// had come there (the plan's own walked length), the last entry the walk's end; a step's pieces are that far along at their
    /// middle.</summary>
    private static void GuardEnds(StairPlan plan, StairKit kit, IReadOnlyList<(int piece, float walked)> walk, Func<float, float, float> ground, int sunkPieces)
    {
        if (!(EndGuardReach > 0f) || walk.Count < 2) return;
        float start = walk[0].walked, end = walk[walk.Count - 1].walked;
        for (int k = 0; k + 1 < walk.Count; k++)
        {
            float along = (walk[k].walked + walk[k + 1].walked) / 2f - start;
            // The sunk foot is buried on purpose (the flight comes up out of the road): left as it is.
            for (int i = Math.Max(walk[k].piece, sunkPieces); i < walk[k + 1].piece; i++)
            {
                StairPiece piece = plan.Pieces[i];
                bool stair = piece.Kind == StairPieceKind.Stair;
                if (!stair && piece.Kind != StairPieceKind.Landing) continue;
                float heading = stair ? Wrap(piece.YawDegrees + 180f) : piece.YawDegrees;
                float baseHeight = stair ? piece.Position.y : piece.Position.y + kit.FloorTop;
                GuardPiece(plan.Cuts, ref plan.MaxCut, stair, new Vector2(piece.Position.x, piece.Position.z), heading, baseHeight, along, end - start - along, ground);
            }
        }
    }

    /// <summary>One 2 m piece's guard cuts (<see cref="GuardEnds"/>): every row of it, centred on <paramref name="centre"/>,
    /// walked on <paramref name="heading"/>, when it lies within <see cref="EndGuardReach"/> of either end along the walk
    /// (<paramref name="fromFoot"/>, <paramref name="fromTop"/>).</summary>
    private static void GuardPiece(List<Vector3> cuts, ref float maxCut, bool stair, Vector2 centre, float heading, float baseHeight,
        float fromFoot, float fromTop, Func<float, float, float> ground)
    {
        if (fromFoot > EndGuardReach && fromTop > EndGuardReach) return;
        Vector2 dir = Forward(heading);
        AddCuts(cuts, ref maxCut, stair, centre - dir * (PieceRun / 2f), dir, Right(heading), baseHeight, PieceRun, PieceRun, ground, guard: true);
    }

    /// <summary>
    /// The cuts of the floor a top would take off an exit edge at <paramref name="edge"/>, walked out on
    /// <paramref name="dir"/> at <paramref name="height"/>, <paramref name="width"/> wide: every row of each of its lanes (as
    /// AddRow lays them) cut to <see cref="CutBelowSurface"/> under its walk whatever covers it, the one stair excavation
    /// (<see cref="AddCuts"/>) by <see cref="GuardEnds"/>' rule for the walked pieces by a top. With <paramref name="rise"/>, the
    /// walk ramps by it over the floor's size from <paramref name="height"/> at its near edge (a lip's blend, RoadStairRuns.LipCuts).
    /// Into <paramref name="cuts"/>; returns the deepest cut.
    /// </summary>
    internal static float FloorCuts(List<Vector3> cuts, Vector2 edge, Vector2 dir, float height, float width, Func<float, float, float> ground,
        float rise = 0f)
    {
        float maxCut = 0f;
        Vector2 right = new Vector2(dir.y, -dir.x);
        int lanes = Lanes(width);
        for (int lane = 0; lane < lanes; lane++)
            AddCuts(cuts, ref maxCut, false, edge + right * ((lane - (lanes - 1) / 2f) * PieceRun), dir, right, height, PieceRun, PieceRun, ground, guard: true, rise: rise);
        return maxCut;
    }

    /// <summary>
    /// Where the ground swallows this piece's walking surface, cut points at the
    /// height that exposes it. The piece is looked at in rows across it, every
    /// <see cref="CutSpacing"/> along; a row is cut, across its whole width,
    /// when the ground covers more than half of it, or buries any part of it
    /// deeper than <see cref="StairCover.TreadEdge"/>. An edge only grazed by the
    /// slope is left alone (it is fine if some of the stairs are covered, just not all of them; a stair 0.5 m into a bank
    /// has too much terrain overlap). The one owner of stair excavation (docs/OWNERS.md): every staircase's pieces
    /// (<see cref="AddPiece"/>, <see cref="GuardEnds"/>), a deck flight's too. Into
    /// <paramref name="cuts"/>, the deepest cut kept in <paramref name="maxCut"/>. <paramref name="rise"/>: a floor's walk ramping
    /// by it over its depth (<see cref="FloorCuts"/>' blend); 0 for every laid piece.
    /// </summary>
    private sealed class CutRowScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly List<(Vector2 p, float g)> Row = new(8);
        public readonly List<Vector3> CutsBuf = new();
        internal override void Clear() { Row.Clear(); CutsBuf.Clear(); CutsBuf.TrimExcess(); }
        [ThreadStatic] private static CutRowScratch? t_mine;
        private static CutRowScratch Scratch() => t_mine is { Released: false } m ? m : t_mine = new CutRowScratch();
        internal static List<(Vector2 p, float g)> Mine() => Scratch().Row;
        internal static List<Vector3> MineCuts() => Scratch().CutsBuf;
    }

    /// <summary>Populates <see cref="StairPlan.Cuts"/> and <see cref="StairPlan.MaxCut"/> on a straight flight laid with
    /// <c>skipCuts: true</c> (<see cref="LayFlight"/>): identical cuts and <c>MaxCut</c> to laying with cuts enabled.</summary>
    internal static void EmitFlightCuts(StairPlan plan, StairKit kit, Func<float, float, float> ground)
    {
        int lanes = Lanes(plan.Width);
        int sunk = plan.SunkPieces;
        int totalPieces = plan.Pieces.Count;
        float totalWalked = plan.WalkedLength;
        List<Vector3> buf = CutRowScratch.MineCuts();
        buf.Clear();
        try
        {
            for (int i = sunk; i < totalPieces; i++)
            {
                StairPiece piece = plan.Pieces[i];
                bool stair = piece.Kind == StairPieceKind.Stair;
                if (!stair && piece.Kind != StairPieceKind.Landing) continue;
                float heading = stair ? Wrap(piece.YawDegrees + 180f) : piece.YawDegrees;
                float baseHeight = stair ? piece.Position.y : piece.Position.y + kit.FloorTop;
                Vector2 dir = Forward(heading), right = Right(heading);
                Vector2 back = new Vector2(piece.Position.x, piece.Position.z) - dir * (PieceRun / 2f);
                AddCuts(buf, ref plan.MaxCut, stair, back, dir, right, baseHeight, PieceRun, PieceRun, ground);
            }
            if (EndGuardReach > 0f && lanes > 0)
            {
                for (int i = sunk; i < totalPieces; i++)
                {
                    StairPiece piece = plan.Pieces[i];
                    bool stair = piece.Kind == StairPieceKind.Stair;
                    if (!stair && piece.Kind != StairPieceKind.Landing) continue;
                    int stepIdx = (i - sunk) / lanes;
                    float along = stepIdx * PieceRun + PieceRun * 0.5f;
                    float heading = stair ? Wrap(piece.YawDegrees + 180f) : piece.YawDegrees;
                    float baseHeight = stair ? piece.Position.y : piece.Position.y + kit.FloorTop;
                    GuardPiece(buf, ref plan.MaxCut, stair, new Vector2(piece.Position.x, piece.Position.z), heading, baseHeight, along, totalWalked - along, ground);
                }
            }
            if (buf.Count > 0)
            {
                if (plan.Cuts.Capacity < plan.Cuts.Count + buf.Count) plan.Cuts.Capacity = plan.Cuts.Count + buf.Count;
                plan.Cuts.AddRange(buf);
            }
        }
        finally
        {
            buf.Clear();
        }
    }

    /// <summary>Exact lattice-bound pre-screen for whether a straight flight laid with <c>skipCuts: true</c> can exceed
    /// <paramref name="cap"/>: returns <c>false</c> without reading cut samples when <see cref="BoundedClear"/> proves every
    /// non-sunk piece is within <paramref name="cap"/>; otherwise returns <c>true</c> so the caller emits exact cuts through <see cref="EmitFlightCuts"/>.</summary>
    internal static bool StraightFlightMayExceedCutCap(StairPlan plan, StairKit kit, Func<float, float, float> ground, float cap)
    {
        if (float.IsPositiveInfinity(cap)) return false;
        int sunk = plan.SunkPieces;
        for (int i = sunk; i < plan.Pieces.Count; i++)
        {
            StairPiece piece = plan.Pieces[i];
            bool stair = piece.Kind == StairPieceKind.Stair;
            if (!stair && piece.Kind != StairPieceKind.Landing) continue;
            float heading = stair ? Wrap(piece.YawDegrees + 180f) : piece.YawDegrees;
            float baseHeight = stair ? piece.Position.y : piece.Position.y + kit.FloorTop;
            Vector2 dir = Forward(heading), right = Right(heading);
            Vector2 back = new Vector2(piece.Position.x, piece.Position.z) - dir * (PieceRun / 2f);
            if (!BoundedClear(back, dir, right, PieceRun, PieceRun, baseHeight - CutBelowSurface, ground, cap))
                return true;
        }
        return false;
    }

    private static void AddCuts(List<Vector3> cuts, ref float maxCut, bool stair, Vector2 laneStart, Vector2 dir, Vector2 right, float baseHeight,
        float across, float depth, Func<float, float, float> ground, bool guard = false, float rise = 0f)
    {
        // When not guarding and flat-ramped, a box bound proving ground <= baseHeight + CoverTolerance skips all 16 ground reads.
        if (!guard && rise == 0f && BoundedClear(laneStart, dir, right, across, depth, baseHeight, ground, CoverTolerance))
            return;
        List<(Vector2 p, float g)> row = CutRowScratch.Mine();
        for (float along = CutSpacing / 2f; along < depth; along += CutSpacing)
        {
            float surface = WalkPoint(stair, laneStart, dir, right, baseHeight, along, 0f).y;
            // A ramp (FloorCuts' blend): each row cut under the walk's highest within a cut's reach (CutRadius) of it, so no cut reads lower
            // than the walk anywhere it reaches (a falling ramp's first rows would drag the ground off the floor before it down).
            if (rise != 0f) surface += rise * Mathf.Clamp01((along + (rise < 0f ? -CutRadius : CutRadius)) / depth);
            row.Clear();
            int covered = 0;
            float deepest = float.NegativeInfinity;
            for (float side = -across / 2f + CutSpacing / 2f; side < across / 2f; side += CutSpacing)
            {
                Vector3 walk = WalkPoint(stair, laneStart, dir, right, baseHeight, along, side);
                Vector2 p = new Vector2(walk.x, walk.z);
                float g = ground(p.x, p.y);
                row.Add((p, g));
                if (g > surface + CoverTolerance) covered++;
                deepest = Mathf.Max(deepest, g - surface);
            }
            if (!guard && covered * 2 <= row.Count && deepest <= StairCover.TreadEdge) continue;
            float target = surface - CutBelowSurface;
            for (int r = 0; r < row.Count; r++)
            {
                var (p, g) = row[r];
                // A guard row (GuardEnds) is cut whatever the natural ground: what covers it is another road's earthwork.
                if (g <= target && !guard) continue;
                cuts.Add(new Vector3(p.x, target, p.y));
                if (g > target) maxCut = Mathf.Max(maxCut, g - target);
            }
        }
    }

    /// <summary>Whether <paramref name="cut"/> stands under <paramref name="piece"/>'s footprint (<see cref="Footprint"/>): one of
    /// the cuts <see cref="AddCuts"/> lays for it, its points all inside it. What a cut back above a row keeps
    /// (<see cref="TrimAbove"/>).</summary>
    internal static bool CutUnder(StairPiece piece, Vector3 cut)
    {
        var (back, heading, across, depth, _) = Footprint(piece);
        Vector2 d = new Vector2(cut.x, cut.z) - back;
        float along = Vector2.Dot(d, Forward(heading)), side = Vector2.Dot(d, Right(heading));
        return along > 0f && along < depth && FloatBits.Abs(side) < across / 2f;
    }
}
