using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// What holds a staircase's walking pieces up (one owner): the style each piece is held by, chosen from the natural ground
/// alone (<see cref="Choose"/>), which the search prices and the kit lays at first build (<see cref="Lay"/>), so both agree.
/// Hand-built 2x2 prototypes:
/// <list type="bullet">
/// <item>stone up to <see cref="WallHeight"/> over the ground under its downhill edge: a wall under its downhill half,
/// 1 m courses of stone_wall_2x1 laid along the flight, each course staggered a metre (running bond), 1x1 at the ends;
/// a landing's open end walled across, the courses interlocking at the corner with 2x1s turned along the other wall
/// </item>
/// <item>stone higher: a stone_wall_2x1 under each metre of the piece (both halves of a stair, so the full
/// 2 x 2 stair is held) and a stone_arch under it, the arch's tall 1x1 end sunk into the slope; where that end is
/// short of the slope, a corbel steps out 2 m and down 1 m a course, at most <see cref="ArchCourses"/> courses (about
/// 6 m); further, the piece is refused and its route avoided;</item>
/// <item>black marble: a blackmarble_2x1x1 under each stair's lower half and stepped cornice columns (blackmarble_out_1)
/// under both halves, each course 2 m lower and 1 m further into the slope, down to the ground, the lowest course's 1 m
/// block in it, up to <see cref="CorniceCourses"/> courses and at most <see cref="MostHungCourses"/> hung over the first
/// that touches the ground (deeper, the game's support rule breaks them: refused); under the 2 x 2 floor at a square turn's outer corner, one
/// blackmarble_outcorner a course in their place, each a metre in on both its faces from the one above (<see cref="CornerEnd"/>).
/// A piece whose columns would stand free of the slope (<see cref="StandsFree"/>) is walled straight down to the ground
/// instead, as stone is, in black marble's own blocks (blackmarble_2x1x1, blackmarble_1x1: <see cref="LayWalls"/>), where
/// the game's support rule holds it (<see cref="MostStraightCourses"/>, <see cref="WallReaches"/>).</item>
/// </list>
/// No pillars. A piece whose downhill edge lies on the ground needs nothing. Whatever is laid is read with the game's
/// support rule (<see cref="HoldUp"/>: nothing falls).
/// </summary>
public static partial class StairSupport
{
    /// <summary>Stone stands on a wall up to this height of its underside over the ground under its downhill edge (4 to
    /// 5 m); higher, it is held from the slope.</summary>
    public const float WallHeight = 4.5f;
    /// <summary>Stone's arch, then corbel courses stepping 2 m out each: their ends at 1, 3 and 5 m from the piece's
    /// centre line, within the 6 m given to the corbel, and on to <see cref="StoneCourses"/>.</summary>
#if ROADS_TESTS
    public static int ArchCourses => ForArchCourses ?? StoneCourses;
    /// <summary>Tests: the arch courses read in place of <see cref="StoneCourses"/>, to lay a chain past the cap (StoneCourseCapTests).</summary>
    internal static int? ForArchCourses = null;
#else
    public const int ArchCourses = StoneCourses;
#endif
    /// <summary>The most arch-and-block courses the game's support rule holds a walking
    /// piece on (StoneCourseCapTests, the kit's own chain).</summary>
    public const int StoneCourses = 4;

    /// <summary>Maximum clear opening in metres between flanking piers that a walled stone or black marble staircase may span
    /// with opposing arches over a lower walk or road (matching BridgeLayout.StoneKit's 6 m opening: 2 m arch + 2 m open crown
    /// + 2 m arch).</summary>
    public const int ArchSpanMaxGap = 6;

    /// <summary>Checks whether a candidate support body intrudes into an external lower walk (another laid staircase or a road)
    /// below <paramref name="ownerUnderside"/>, returning the highest pass-under headroom top hit, or NaN when clear.</summary>
    internal delegate float ExternalWalkHit(in StairKeepOut.Box body, float ownerUnderside);

    private delegate float WalkHitProbe(in StairKeepOut.Box body, int owner, float ownerUnderside);
    /// <summary>Black marble's cornice courses are 2 m: 13 at most, as deep as the viaduct's support ceiling stood (26 m)
    /// when they were set. A column that touches the slope as it steps down holds at any of them (each course that touches
    /// it is grounded); one hung out from a steeper face holds only <see cref="MostHungCourses"/> over the first that
    /// touches it.</summary>
    public const int CorniceCourses = 13;

    /// <summary>
    /// Most cornice courses a column hangs over the first of its courses that touches the ground, by the game's support rule
    /// (<see cref="SupportGraph"/>): each course keeps 0.708 of the one under it (black marble losing 1/8 a metre, centres
    /// 2.24 m apart: 2 m down, 1 m across), and the walking piece on the column's top 0.68 of it at the least (a stair's lower
    /// half, through its block). Every one of them is to hold at <see cref="DvergrViaduct.HoldMargin"/> times marble's least
    /// (100), the model's over-reading of a cornice taken off (<see cref="ViaductSupport.Overread"/>): six hung courses
    /// leave the top at 189 and the stair over it at 128 by its lower half (149 by its upper); a seventh, the top at 134 and the
    /// stair at 106 (both under the margin; an eighth, 95: the top falls). Seen on
    /// black marble corners (fix/bm-outcorner-line, ACornersColumnHungFromTheGroundHoldsByTheGamesSupportRule): more than
    /// seven hung courses fall. A corner's column of outcorners, stepping in on both faces (centres 2.45 m apart), keeps 0.68
    /// a course: six hung leave its top at 150 and the corner floor on the column alone at 1.20 times its least, with the
    /// staircase round it 1.65 (BlackMarbleCornerTests.ACornersColumnHungFromTheGroundHoldsByTheGamesSupportRule), so the
    /// ceiling holds for corners too. Deeper, the piece is refused and the search holds it otherwise or lays the staircase
    /// another way (StairCorniceDepthTests).
    /// </summary>
    public const int MostHungCourses = 6;
    /// <summary>A wall's courses go on until the lowest is sunk this far into the ground at every corner (as columns were). The one owner of Supports, foundations and burial (docs/OWNERS.md).</summary>
    public const float Bury = 0.25f;
    /// <summary>Most courses a wall cell stands: a wall's height of air under its piece (<see cref="WallHeight"/>) and the
    /// deepest a road's earthwork lowers the ground under it (<see cref="RoadConstants.TerrainDeltaMin"/>), and some.
    /// Stopped at the old wall height's 8, a stair walled 4 m over the slope beside a 5 m road cut ended a metre over it.</summary>
    public static int MostCourses => s_mostCourses;
    private static readonly int s_mostCourses = Mathf.CeilToInt(WallHeight - RoadConstants.TerrainDeltaMin) + 3;

    /// <summary>Walking pieces <see cref="Lay"/> met that nothing within reach holds, left unheld, since the generation began
    /// (<see cref="ResetCounts"/>; each said where its staircase is dressed, <see cref="StairStructures.Dresser"/>).</summary>
    private static int s_unheld;

    /// <summary>Wall cells laid that stopped at <see cref="MostCourses"/> short of the finished ground, since the generation
    /// began (as <see cref="Unheld"/>).</summary>
    private static int s_shortWalls;

    /// <summary>Support pieces left out because the game's support rule would break them (<see cref="HoldUp"/>), and walking
    /// pieces it holds under <see cref="DvergrViaduct.HoldMargin"/> times their least, since the generation began (as
    /// <see cref="Unheld"/>).</summary>
    private static int s_fell, s_weak;

    /// <summary>Forget <see cref="Unheld"/>, <see cref="ShortWalls"/>, <see cref="Fell"/> and <see cref="Weak"/>: a generation
    /// begins (RoadStairRuns.ResetCache).</summary>
    internal static void ResetCounts()
    {
        System.Threading.Interlocked.Exchange(ref s_unheld, 0);
        System.Threading.Interlocked.Exchange(ref s_shortWalls, 0);
        System.Threading.Interlocked.Exchange(ref s_fell, 0);
        System.Threading.Interlocked.Exchange(ref s_weak, 0);
    }

    /// <summary>What one <see cref="Lay"/> could not hold up as the search priced it, for its caller to say where: each walking
    /// piece left unheld (the middle of its underside), each wall cell stopped short (its lowest course's top), each support
    /// piece left out because the game's support rule breaks it, each walking piece the rule breaks (under its material's
    /// least: <see cref="Falling"/>), and each walking piece the rule holds, but under <see cref="DvergrViaduct.HoldMargin"/>
    /// times its least (their positions).</summary>
    public sealed class Shortfall
    {
        public readonly List<Vector3> Unheld = new();
        public readonly List<Vector3> ShortWalls = new();
        public readonly List<Vector3> Fell = new();
        /// <summary>Walking pieces the game's support rule breaks as laid (<see cref="ViaductSupport.Held.Falls"/>): a staircase
        /// with any is not laid (<see cref="StairKit.Dress"/>).</summary>
        public readonly List<Vector3> Falling = new();
        public readonly List<Vector3> Weak = new();
        /// <summary>Support pieces standing in the staircase's own walk where nothing else its kit lays holds the piece clear of
        /// it (allowed, and logged; <see cref="HangClearOfItsWalk"/>).</summary>
        public readonly List<Vector3> InItsWalk = new();
        public bool Any => Unheld.Count > 0 || ShortWalls.Count > 0 || Fell.Count > 0 || Falling.Count > 0 || Weak.Count > 0 || InItsWalk.Count > 0;

        /// <summary>Everything <paramref name="other"/> says, added to this.</summary>
        internal void Add(Shortfall other)
        {
            Unheld.AddRange(other.Unheld);
            ShortWalls.AddRange(other.ShortWalls);
            Fell.AddRange(other.Fell);
            Falling.AddRange(other.Falling);
            Weak.AddRange(other.Weak);
            InItsWalk.AddRange(other.InItsWalk);
        }
    }

    // Search prices, in the search's units (a metre walked costs 2): up to WallHeight, by the mean air under the walking
    // surface as columns were, whatever holds it; higher, held from the
    // slope, at the old cantilever's base price, and more for each corbel or cornice course.
    public const float WallPrice = 3f, ArchPrice = 2f, CorbelCoursePrice = 2f, CorniceCoursePrice = 0.25f;
    /// <summary>A piece over <see cref="WallHeight"/> is priced as held from the slope only on a face this steep or steeper
    /// (rise over run across it, wall side to a metre past its outer edge), and then only where that is cheaper than its
    /// air; on a gentler face, by its air or its holding, whichever is dearer. Priced flat everywhere, the search climbed
    /// ordinary 1:1 faces high off the ground on purpose (as the old cantilevers, which only a face of 2:1 held out).</summary>
    public const float HeldFromGrade = 2f;

    public enum Style { Ground, Wall, Arch, Cornice, Post }

    /// <summary>How one walking piece is held: <see cref="Side"/> its wall side (+1 to its right, -1 left; 0 for a piece with
    /// both edges in the ground), <see cref="Courses"/>
    /// the deepest course any of its metres needs, <see cref="Refused"/> where nothing within reach holds it.</summary>
    public readonly struct Choice
    {
        public readonly Style Style;
        public readonly int Side, Courses;
        public readonly float Price;
        public readonly bool Refused;
        public Choice(Style style, int side, int courses, float price, bool refused = false)
        { Style = style; Side = side; Courses = courses; Price = price; Refused = refused; }
    }

    /// <summary>A walking piece's footprint: its back edge's middle, heading, depth along and width across, and underside.</summary>
    public readonly struct Walk : IEquatable<Walk>
    {
        public readonly Vector2 Back;
        public readonly float Heading, Depth, Across, Underside;
        /// <summary>How thick the piece is under its walking surface (a stair's none, 0: its slope is its walking surface).</summary>
        public readonly float Thickness;
        public readonly bool Stair;
        public readonly bool Sunk;
        /// <summary>Its heading's forward and right, worked out once: <see cref="Choose"/> asks for a point on it a few dozen
        /// times a piece the search tries, each a sine and a cosine when worked out afresh.</summary>
        public readonly Vector2 Dir, Right;
        public Walk(Vector2 back, float heading, float depth, float across, float underside, bool stair, float thickness, bool sunk = false)
        {
            Thickness = thickness; Back = back; Heading = heading; Depth = depth; Across = across; Underside = underside; Stair = stair; Sunk = sunk;
            Dir = StairLayout.Forward(heading); Right = StairLayout.Right(heading);
        }
        /// <summary>Whether they are one footprint, by what it is made of (its directions follow its heading). Its own, as a struct
        /// without one is compared through reflection, boxing every field.</summary>
        public bool Equals(Walk other) => Back.x.Equals(other.Back.x) && Back.y.Equals(other.Back.y) && Heading.Equals(other.Heading) && Depth.Equals(other.Depth)
            && Across.Equals(other.Across) && Underside.Equals(other.Underside) && Thickness.Equals(other.Thickness) && Stair == other.Stair && Sunk == other.Sunk;
        public override bool Equals(object? obj) => obj is Walk other && Equals(other);
        public override int GetHashCode() => (Back.x, Back.y, Heading, Underside).GetHashCode();
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Vector2 At(float along, float across) => Back + Dir * along + Right * across;
        /// <summary>The walking surface <paramref name="along"/> it: a stair's rises its metre over its run; a floor's stands a
        /// thickness over its underside, by <paramref name="thickness"/>. The one formula of a walk's surface.</summary>
        private float SurfaceBy(float along, float thickness) => Stair ? Underside + StairLayout.PieceRise * along / Depth : Underside + thickness;
        /// <summary>The walking surface <paramref name="along"/> it by the piece's own thickness (<see cref="Thickness"/>).</summary>
        public float Walking(float along) => SurfaceBy(along, Thickness);
        /// <summary>The walking surface <paramref name="along"/> it by the thickness of <paramref name="kit"/>'s floors: where a
        /// rail or a support is judged by the kit it is laid in, not the piece's own.</summary>
        public float Surface(float along, StairKit kit) => SurfaceBy(along, kit.FloorThickness);
    }

    /// <summary>A stair's footprint: origin at its foot's height, centred, a <see cref="StairLayout.PieceRun"/> square; it climbs
    /// toward its local -z (StairLayout.AddPiece). A staircase's step, and a bridge's end step, laid the same way
    /// (BridgeLayout.EndStep).</summary>
    public static Walk StairWalk(StructurePiece piece)
    {
        float heading = StairLayout.Wrap(piece.YawDegrees + 180f);
        return new Walk(new Vector2(piece.Position.x, piece.Position.z) - StairLayout.Forward(heading) * (StairLayout.PieceRun / 2f), heading,
            StairLayout.PieceRun, StairLayout.PieceRun, piece.Position.y, true, 0f, piece.Sunk);
    }

    /// <summary>The walking pieces of a staircase's layout as footprints, null for any other piece.</summary>
    public static Walk? WalkOf(StructurePiece piece, StairKit kit)
    {
        Vector2 at = new Vector2(piece.Position.x, piece.Position.z);
        switch (piece.Kind)
        {
            case StructurePieceKind.StairStep:
                return StairWalk(piece);
            case StructurePieceKind.StairFloor:
            case StructurePieceKind.StairFiller:
            {
                FillerKind flat = kit.FlatOf(piece.Prefab);
                float heading = piece.Prefab == kit.Floor ? piece.YawDegrees : StairLayout.Wrap(piece.YawDegrees + 180f);
                float underside = piece.Position.y + kit.FloorTop - kit.FloorThickness;
                return new Walk(at - StairLayout.Forward(heading) * (flat.Depth / 2f), heading, flat.Depth, flat.Across, underside, false, kit.FloorThickness);
            }
            default: return null;
        }
    }

    /// <summary>
    /// The one choice of how a piece is held, from the natural <paramref name="ground"/>: the search prices it and the kit lays
    /// it (<see cref="Lay"/>). The wall side is the one whose ground stands higher at its edge and out to the corbels' reach,
    /// the downhill side the other. Black marble is priced by its deepest cornice course whether the piece turns out a square
    /// turn's corner or not (which the pieces after it decide): a corner's column of outcorners, stepping back from its
    /// open end too, goes down to its own block in the ground (CornerCourse), about as deep.
    /// The one owner of Supports, foundations and burial (docs/OWNERS.md).
    /// </summary>
    public static Choice Choose(StairKit kit, Walk w, Func<float, float, float> ground) => Choose(kit, w, ground, false);

    /// <summary>
    /// The inside (wall-side) edge-to-ground distance within which the search trusts the kit
    /// and skips the reads that can only refuse (a cornice's hung courses, a refusal-only caller's whole course search).
    /// Both kits are trusted at every height; the style still follows the existing rules (stone's wall up to
    /// <see cref="WallHeight"/>, then arches). Safety stays with the full check on the finished layout (StairLayout.Build),
    /// which refuses and re-searches untrusted. The sweep (an on-demand tool, not a gate test:
    /// KitTrustTests.TheSweepReportsWhereTodaysRulesRefuse with KITTRUST_SWEEP set) reports where today's rules refuse: stone
    /// at about 3.75 m (WallHeight and ArchCourses are look numbers, not derived; to be derived from the support model) and
    /// black marble at about 17.9 m; the ledge breaks any distance, which is why the final check stays.
    /// </summary>
    internal static float TrustedInside() => float.PositiveInfinity;

    /// <summary>A walk's inside (wall-side) edge-to-ground distance: the most its underside stands over the ground under its
    /// wall-side edge (<see cref="WallSide"/>), at Choose's samples; 0 or less where that edge is in the ground.</summary>
    internal static float InsideGap(Walk w, Func<float, float, float> ground) => InsideGap(w, WallSide(w, ground), ground);

    /// <summary><see cref="InsideGap(Walk, Func{float, float, float})"/> on an explicit wall <paramref name="side"/>.</summary>
    internal static float InsideGap(Walk w, int side, Func<float, float, float> ground)
    {
        var lattice = ground.Target as RoadStairRuns.LatticeGround;
        RoadStairRuns.GroundScratch? scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
        float half = w.Across / 2f, gap = float.NegativeInfinity;
        for (int i = 1; i <= 3; i++)
        {
            Vector2 p = w.At(w.Depth * i / 4f, side * half);
            float g = lattice != null ? RoadStairRuns.GroundAt(scratch!, p.x, p.y, lattice.World) : ground(p.x, p.y);
            gap = Mathf.Max(gap, w.Underside - g);
        }
        return gap;
    }

    /// <summary>Whether something within reach holds <paramref name="w"/> up (not <see cref="Choice.Refused"/>), for a caller that
    /// asks nothing else (a turn's wedge, a finish's row): with <paramref name="trust"/>, a piece whose edges both stand within
    /// <see cref="TrustedInside"/> of the ground, or whose wall-side edge does, is held without its course search; otherwise
    /// <see cref="Choose"/>'s own verdict.</summary>
    internal static bool Holds(StairKit kit, Walk w, Func<float, float, float> ground, bool trust)
    {
        if (kit.IsWooden) return !Choose(kit, w, ground, false).Refused;
        // Stone (no cornices, so nothing for trust to skip but this verdict) is asked its own verdict (StoneHolds): over
        // its wall's height, held only where its arch or a corbel reaches the slope.
        if (!kit.Cornices) return StoneHolds(w, ground);
        return HoldsWalk(kit, w, ground, trust);
    }

    /// <summary>
    /// <see cref="Choose"/>'s verdict on stone, its price unread (no mean air, no face): a piece
    /// whose downhill edge stands within <see cref="WallHeight"/> of the ground is walled; higher, it is held where an arch or a
    /// corbel course within <see cref="ArchCourses"/> is sunk in the slope at every metre of it (the corbel line, 1 m down a 2 m
    /// course out from the piece's edge), each 2 m lane of a wide row by itself. The same reads, so the
    /// same verdict (StoneCourseCapTests).
    /// </summary>
    internal static bool StoneHolds(Walk w, Func<float, float, float> ground)
    {
        var lattice = ground.Target as RoadStairRuns.LatticeGround;
        RoadStairRuns.GroundScratch? scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
        if (!StoneHeldWalk(w, ground, lattice, scratch)) return false;
        if (!StairLayout.IsRow(w.Across)) return true;
        int lanes = StairLayout.Lanes(w.Across);
        for (int k = 0; k < lanes; k++)
            if (!StoneHeldWalk(Lane(w, k, lanes), ground, lattice, scratch)) return false;
        return true;
    }

    private static (float rightGap, float leftGap) EdgeGaps(Walk w, Func<float, float, float> ground,
        RoadStairRuns.LatticeGround? lattice, RoadStairRuns.GroundScratch? scratch)
    {
        float half = w.Across / 2f, rightGap = 0f, leftGap = 0f;
        float[] edge = EdgeReads;
        for (int i = 1; i <= 3; i++)
        {
            float along = w.Depth * i / 4f;
            Vector2 r = w.At(along, half), l = w.At(along, -half);
            float gr = lattice != null ? RoadStairRuns.GroundAt(scratch!, r.x, r.y, lattice.World) : ground(r.x, r.y);
            float gl = lattice != null ? RoadStairRuns.GroundAt(scratch!, l.x, l.y, lattice.World) : ground(l.x, l.y);
            edge[2 * (i - 1)] = gr; edge[2 * (i - 1) + 1] = gl;
            rightGap = Mathf.Max(rightGap, w.Underside - gr);
            leftGap = Mathf.Max(leftGap, w.Underside - gl);
        }
        return (rightGap, leftGap);
    }

    private static bool StoneHeldWalk(Walk w, Func<float, float, float> ground,
        RoadStairRuns.LatticeGround? lattice, RoadStairRuns.GroundScratch? scratch)
    {
        var (rightGap, leftGap) = EdgeGaps(w, ground, lattice, scratch);
        if (rightGap <= WallHeight && leftGap <= WallHeight) return true;
        int side = WallSideKnownEdges(w, ground, lattice, scratch);
        float height = side > 0 ? leftGap : rightGap;
        if (height <= WallHeight) return true;
        for (int row = 0; row < ArchRowCount(w); row++)
            if (ArchCourse(w, ArchRow(row), side, ground, lattice, scratch) < 0) return false;
        return true;
    }

    private static bool HoldsWalk(StairKit kit, Walk w, Func<float, float, float> ground, bool trust)
    {
        if (!trust) return !Choose(kit, w, ground, false).Refused;
        float trusted = TrustedInside();
        if (float.IsPositiveInfinity(trusted)) return true;
        var lattice = ground.Target as RoadStairRuns.LatticeGround;
        RoadStairRuns.GroundScratch? scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
        var (rightGap, leftGap) = EdgeGaps(w, ground, lattice, scratch);
        if (rightGap <= trusted && leftGap <= trusted) return true;
        int side = WallSideKnownEdges(w, ground, lattice, scratch);
        float height = side > 0 ? leftGap : rightGap, inside = side > 0 ? rightGap : leftGap;
        if (height <= 0f || inside <= trusted) return true;
        if ((!kit.Cornices || kit.Walled) && height <= WallHeight) return true;
        return !Choose(kit, w, ground, false).Refused;
    }

    /// <summary><see cref="Choose"/>; with <paramref name="trust"/> (the search's), a piece whose wall-side
    /// edge stands within <see cref="TrustedInside"/> of the ground is never refused, its hung courses unread and, under a
    /// wall's height, its cornice courses too (its price is its air there; <see cref="Choice.Courses"/> is then 0, which only
    /// <see cref="Lay"/> reads, and Lay chooses untrusted). Its face is read only where a price asks it.</summary>
    internal static Choice Choose(StairKit kit, Walk w, Func<float, float, float> ground, bool trust, bool needSide = true, float[]? knownMeanGround = null)
    {
        RoadStairRuns.LatticeGround? lattice = null;
        RoadStairRuns.GroundScratch? scratch = null;
        Choice whole = ChooseWalk(kit, w, ground, trust, needSide, knownMeanGround, ref lattice, ref scratch, out float rightGap, out float leftGap, out float centreGap);
        // Stone holds a wide row lane by lane (a kit held by its lanes; black marble, its cornices laid by row, by its row) (Lay chooses each 2 m lane by itself, no cornice row), so a
        // row is refused where any lane is (in game: a 4 m row's downhill lane left unheld, 6238,-1202).
        if (whole.Refused || kit.Cornices || kit.IsWooden || !StairLayout.IsRow(w.Across)) return whole;
        int lanes = StairLayout.Lanes(w.Across);
        // A 2-lane row's lane edges are (-half, 0) and (0, +half): ChooseWalk already read all three lines. When every edge
        // stands well inside WallHeight (1 mm margin for float rounding between Lane.At and w.At), both lanes are walled.
        if (lanes == 2 && rightGap <= WallHeight - 1e-3f && leftGap <= WallHeight - 1e-3f && centreGap <= WallHeight - 1e-3f)
            return whole;
        if (lattice == null && (lattice = ground.Target as RoadStairRuns.LatticeGround) != null)
            scratch = RoadStairRuns.FreshVertexReader(lattice.World);
        // Each lane's verdict only (StoneHeldWalk, Choose's own reads without its price): the row is priced as one.
        for (int k = 0; k < lanes; k++)
            if (!StoneHeldWalk(Lane(w, k, lanes), ground, lattice, scratch)) return new Choice(Style.Arch, whole.Side, ArchCourses, 0f, refused: true);
        return whole;
    }

    /// <summary>The <paramref name="k"/>th 2 m lane, from its left, of a row <paramref name="w"/> of <paramref name="lanes"/>.</summary>
    internal static Walk Lane(Walk w, int k, int lanes) =>
        new(w.Back + w.Right * (StairLayout.PieceRun * (k + 0.5f - lanes / 2f)), w.Heading, w.Depth, StairLayout.PieceRun, w.Underside, w.Stair, w.Thickness);

    /// <summary>Zero-read coarse support screen when trusted, side is not needed, and Fit's 9 samples (±0.9*half and centre)
    /// already settle Ground/Wall/Cornice/Post within <see cref="WallHeight"/>. When <paramref name="requireRowSafe"/> is true
    /// (the table-bypassing fast path), also enforces the 2-lane row safety margin matching <see cref="Choose"/>.</summary>
    private static bool TryCoarseChoice(StairKit kit, Walk w, float[] knownMeanGround, bool requireRowSafe,
        out Choice choice, out float rightGap, out float leftGap, out float centreGap, out float meanGap)
    {
        leftGap = 0f; centreGap = 0f; rightGap = 0f; meanGap = 0f;
        int idx = 0;
        for (int i = 1; i <= 3; i++)
        {
            float along = w.Depth * i / 4f;
            float surf = w.Surface(along, kit);
            float gl = knownMeanGround[idx++];
            float gc = knownMeanGround[idx++];
            float gr = knownMeanGround[idx++];
            leftGap = Mathf.Max(leftGap, w.Underside - gl);
            centreGap = Mathf.Max(centreGap, w.Underside - gc);
            rightGap = Mathf.Max(rightGap, w.Underside - gr);
            meanGap += Mathf.Max(0f, surf - gl) + Mathf.Max(0f, surf - gc) + Mathf.Max(0f, surf - gr);
        }
        meanGap /= 9f;
        float air = WallPrice * meanGap;
        if (rightGap <= 0f && leftGap <= 0f)
        {
            if (!requireRowSafe || kit.Cornices || kit.IsWooden || !StairLayout.IsRow(w.Across)
                || (StairLayout.Lanes(w.Across) == 2 && centreGap <= WallHeight - 1e-3f))
            { choice = new Choice(Style.Ground, 0, 0, air); return true; }
            choice = default; return false;
        }
        if (kit.IsWooden)
        {
            choice = Mathf.Max(leftGap, rightGap) <= BridgeLayout.RailedMaxColumn
                ? new Choice(Style.Post, 0, 0, air)
                : new Choice(Style.Post, 0, 0, 0f, refused: true);
            return true;
        }
        if (rightGap <= WallHeight && leftGap <= WallHeight)
        {
            if (kit.Cornices)
            {
                if (float.IsPositiveInfinity(TrustedInside()))
                { choice = new Choice(kit.Walled ? Style.Wall : Style.Cornice, 0, 0, air); return true; }
                choice = default; return false;
            }
            if (!requireRowSafe || !StairLayout.IsRow(w.Across)
                || (StairLayout.Lanes(w.Across) == 2 && rightGap <= WallHeight - 1e-3f && leftGap <= WallHeight - 1e-3f && centreGap <= WallHeight - 1e-3f))
            { choice = new Choice(Style.Wall, 0, 0, air); return true; }
        }
        choice = default;
        return false;
    }

    private static Choice ChooseWalk(StairKit kit, Walk w, Func<float, float, float> ground, bool trust, bool needSide, float[]? knownMeanGround,
        ref RoadStairRuns.LatticeGround? lattice, ref RoadStairRuns.GroundScratch? scratch,
        out float rightGap, out float leftGap, out float centreGap)
    {
        float half = w.Across / 2f, meanGap = 0f;
        rightGap = 0f; leftGap = 0f; centreGap = 0f;
        // Trusted search coarse screen (one owner, two resolutions): when Fit already read ±0.9*half and centre and the caller
        // does not need Side, use those outer samples to screen Ground/Wall/Cornice within WallHeight with 0 extra ground reads;
        // pieces over WallHeight fall through to exact ±half edge reads, and PlanHeld verifies the finished layout untrusted.
        if (trust && !needSide && knownMeanGround != null)
        {
            if (TryCoarseChoice(kit, w, knownMeanGround, requireRowSafe: false, out Choice coarseChoice, out rightGap, out leftGap, out centreGap, out meanGap))
                return coarseChoice;
            // Over WallHeight: fall through to exact edge reads and course search (meanGap already computed).
            lattice = ground.Target as RoadStairRuns.LatticeGround;
            scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
            float[] edge = EdgeReads;
            rightGap = 0f; leftGap = 0f;
            for (int i = 1; i <= 3; i++)
            {
                float along = w.Depth * i / 4f;
                Vector2 r = w.At(along, half), l = w.At(along, -half);
                float gr = lattice != null ? RoadStairRuns.GroundAt(scratch!, r.x, r.y, lattice.World) : ground(r.x, r.y);
                float gl = lattice != null ? RoadStairRuns.GroundAt(scratch!, l.x, l.y, lattice.World) : ground(l.x, l.y);
                edge[2 * (i - 1)] = gr; edge[2 * (i - 1) + 1] = gl;
                rightGap = Mathf.Max(rightGap, w.Underside - gr);
                leftGap = Mathf.Max(leftGap, w.Underside - gl);
            }
        }
        else
        {
            lattice = ground.Target as RoadStairRuns.LatticeGround;
            scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
            float[] edge = EdgeReads;
            int knownIdx = 0;
            for (int i = 1; i <= 3; i++)
            {
                float along = w.Depth * i / 4f;
                Vector2 r = w.At(along, half), l = w.At(along, -half);
                float gr = lattice != null ? RoadStairRuns.GroundAt(scratch!, r.x, r.y, lattice.World) : ground(r.x, r.y);
                float gl = lattice != null ? RoadStairRuns.GroundAt(scratch!, l.x, l.y, lattice.World) : ground(l.x, l.y);
                edge[2 * (i - 1)] = gr; edge[2 * (i - 1) + 1] = gl;
                rightGap = Mathf.Max(rightGap, w.Underside - gr);
                leftGap = Mathf.Max(leftGap, w.Underside - gl);
                float surf = w.Surface(along, kit);
                if (knownMeanGround != null)
                {
                    for (int s = -1; s <= 1; s++)
                    {
                        float gm = knownMeanGround[knownIdx++];
                        if (s == 0) centreGap = Mathf.Max(centreGap, w.Underside - gm);
                        meanGap += Mathf.Max(0f, surf - gm);
                    }
                }
                else
                {
                    for (int s = -1; s <= 1; s++)
                    {
                        Vector2 p = w.At(along, s * half * 0.9f);
                        float gm = lattice != null ? RoadStairRuns.GroundAt(scratch!, p.x, p.y, lattice.World) : ground(p.x, p.y);
                        if (s == 0) centreGap = Mathf.Max(centreGap, w.Underside - gm);
                        meanGap += Mathf.Max(0f, surf - gm);
                    }
                }
            }
            meanGap /= 9f;
        }
        float air = WallPrice * meanGap;
        // A piece whose downhill edge is in the ground needs nothing laid, but is priced by the air under its walking surface
        // all the same: free, a stair whose upper steps stand out of the slope would cost nothing
        // more than one lying in it, and the search's feet and joins would wander. Both edges in it, whichever is downhill: the
        // search tries most pieces so, and the slope out to the corbels' reach is not read for them.
        if (rightGap <= 0f && leftGap <= 0f) return new Choice(Style.Ground, 0, 0, air);
        // When trusted and the caller does not read Side (nor distinguish Ground from Wall/Cornice), a piece whose edges both
        // stand within WallHeight needs no WallSide slope read to know its verdict and price.
        if (trust && !needSide)
        {
            if (kit.IsWooden)
                return Mathf.Max(leftGap, rightGap) <= BridgeLayout.RailedMaxColumn
                    ? new Choice(Style.Post, 0, 0, air)
                    : new Choice(Style.Post, 0, 0, 0f, refused: true);
            if (rightGap <= WallHeight && leftGap <= WallHeight)
            {
                if (!kit.Cornices) return new Choice(Style.Wall, 0, 0, air);
                if (float.IsPositiveInfinity(TrustedInside())) return new Choice(kit.Walled ? Style.Wall : Style.Cornice, 0, 0, air);
            }
        }
        int side = WallSideKnownEdges(w, ground, lattice, scratch);
        float height = side > 0 ? leftGap : rightGap;
        bool trusted = trust && (side > 0 ? rightGap : leftGap) <= TrustedInside();
        float face = trust ? 0f : Face(w, side, ground, lattice, scratch);
        if (height <= 0f) return new Choice(Style.Ground, side, 0, air);
        // A wooden kit's posts (StairKit.Post), as a wooden bridge's end steps are carried: a column down to the ground under the
        // piece's middle, never taller than the wood support ceiling (BridgeLayout.RailedMaxColumn); past it, nothing holds it.
        if (kit.IsWooden)
            return Mathf.Max(leftGap, rightGap) <= BridgeLayout.RailedMaxColumn
                ? new Choice(Style.Post, side, 0, air)
                : new Choice(Style.Post, side, 0, 0f, refused: true);
        // Black marble's cornices (a kit walled too, the gallery's, only over its walls' height).
        if (kit.Cornices && (!kit.Walled || height > WallHeight))
        {
            if (trusted && height <= WallHeight) return new Choice(Style.Cornice, side, 0, air);
            if (trust) face = Face(w, side, ground, lattice, scratch);
            int most = 0;
            for (int row = 0; row < CorniceRowCount(w); row++)
            {
                var (along, top) = CorniceRow(w, row);
                int c = CorniceCourse(w, along, top, side, ground, lattice, scratch);
                if (c < 0 || (!trusted && HungCourses(w, along, top, side, ground, false, lattice, scratch) > MostHungCourses))
                    return new Choice(Style.Cornice, side, CorniceCourses, 0f, refused: true);
                most = Math.Max(most, c);
            }
            return new Choice(Style.Cornice, side, most + 1, height <= WallHeight ? air : Held(air, ArchPrice + CorniceCoursePrice * (most + 1), face));
        }
        if (height <= WallHeight) return new Choice(Style.Wall, side, 0, air);
        if (trust) face = Face(w, side, ground, lattice, scratch);
        int deepest = 0;
        for (int row = 0; row < ArchRowCount(w); row++)
        {
            int c = ArchCourse(w, ArchRow(row), side, ground, lattice, scratch);
            if (c < 0)
                return new Choice(Style.Arch, side, ArchCourses, 0f, refused: true);
            deepest = Math.Max(deepest, c);
        }
        return new Choice(Style.Arch, side, deepest + 1, Held(air, ArchPrice + CorbelCoursePrice * deepest, face));
    }

    /// <summary>The six ground reads at a walk's edges (along 1/4, 2/4 and 3/4 of its depth; right, then left) that the last
    /// <see cref="EdgeGaps"/> or <see cref="ChooseWalk"/> on this thread made.</summary>
    [ThreadStatic] private static float[]? t_edgeReads;
    private static float[] EdgeReads => t_edgeReads ??= new float[6];

    /// <summary><see cref="WallSide"/> for the walk whose edges <see cref="EdgeGaps"/> or <see cref="ChooseWalk"/> just read
    /// (<see cref="EdgeReads"/>): its first course's points are those edge points to the bit (half + 0 and -half - 0), so their
    /// reads are taken from there, each a float as the ground returned it, and the rest read and summed in WallSide's order:
    /// the same sums, so the same side.</summary>
    private static int WallSideKnownEdges(Walk w, Func<float, float, float> ground,
        RoadStairRuns.LatticeGround? lattice, RoadStairRuns.GroundScratch? scratch)
    {
        float[] edge = EdgeReads;
        float half = w.Across / 2f, right = 0f, left = 0f;
        for (int i = 1; i <= 3; i++)
        {
            float along = w.Depth * i / 4f;
            for (int c = 0; c < ArchCourses; c++)
            {
                if (c == 0)
                {
                    right += edge[2 * (i - 1)]; left += edge[2 * (i - 1) + 1];
                    continue;
                }
                Vector2 rc = w.At(along, half + 2f * c), lc = w.At(along, -half - 2f * c);
                right += lattice != null ? RoadStairRuns.GroundAt(scratch!, rc.x, rc.y, lattice.World) : ground(rc.x, rc.y);
                left += lattice != null ? RoadStairRuns.GroundAt(scratch!, lc.x, lc.y, lattice.World) : ground(lc.x, lc.y);
            }
        }
        return right >= left ? 1 : -1;
    }

    /// <summary>A walk's wall side (+1 its right, -1 its left): the side whose ground stands higher at its edge and out to the
    /// corbels' reach, read along it (<see cref="Choose"/>'s; a wide staircase's row reads it once across all its lanes,
    /// <see cref="StairLanes"/>).</summary>
    internal static int WallSide(Walk w, Func<float, float, float> ground)
    {
        float half = w.Across / 2f, right = 0f, left = 0f;
        for (int i = 1; i <= 3; i++)
        {
            float along = w.Depth * i / 4f;
            for (int c = 0; c < ArchCourses; c++)
            {
                Vector2 rc = w.At(along, half + 2f * c), lc = w.At(along, -half - 2f * c);
                right += ground(rc.x, rc.y); left += ground(lc.x, lc.y);
            }
        }
        return right >= left ? 1 : -1; // the wall side
    }

    /// <summary>
    /// The answers <see cref="Choose"/> gave on one ground, for the walks a road's stretch's layouts ask it again: a stretch's
    /// staircase is searched several times over the same face (held to its road's headings, then free of them, of its cells,
    /// of its facing, merged with the one before), and each search tries most of the pieces the one before it tried. Choose
    /// reads nothing but its kit, its walk and the ground, so a walk asked again on the same ground is answered as it was
    /// first chosen, to the bit; only the reading is not done again. Its caller names the ground (RoadStairRuns.Plan: a layout's
    /// ground and the generation of the lattice under it) and keeps one a stretch (RoadStairRuns.LayOnce), as the search keeps
    /// its own open queue; the ground the search reads past a road's end, levelled to the road there
    /// (<see cref="RoadEndRing.RoadsGround"/>), and the kit each have their own answers (<see cref="On"/>).
    /// </summary>
    public sealed class Answers
    {
        private readonly List<Answered> m_answered = new(1);

        /// <summary>The answers for <paramref name="kit"/> on this ground, levelled past <paramref name="ring"/>'s road end where
        /// the search reads it so (<see cref="RoadEndRing.RoadsGround"/>), null where it is read as it stands.</summary>
        internal Answered On(RoadEndRing? ring, StairKit kit)
        {
            foreach (Answered a in m_answered)
                if (a.Is(ring, kit)) return a;
            var made = new Answered(ring, kit);
            m_answered.Add(made);
            return made;
        }

        /// <summary>Lets go of every kit's table (<see cref="Answered.Release"/>): the stretch, approach or arrival they were kept
        /// for is done.</summary>
        internal void Release() { foreach (Answered a in m_answered) a.Release(); }
    }

    /// <summary>Walks this thread's searches asked again and answered from <see cref="Answers"/> (tests).</summary>
    [ThreadStatic] private static long t_reused;
    internal static long AnswersReused => t_reused;

    /// <summary>One kit's answers on one ground (<see cref="Answers.On"/>), by walk, every field of it to the bit.</summary>
    public sealed class Answered
    {
        private readonly RoadEndRing? m_ring;
        private readonly StairKit m_kit;
        /// <summary>Each walk's answers, its choice and whether it holds, in one generation table (GenerationTables), let go of
        /// with its stretch.</summary>
        private readonly GenerationTable<WalkBits, Answer> m_table = new();
        private int m_chosen;
        /// <summary>True once a non-coarse (exact ±half) choice was stored in <see cref="m_table"/> (which may differ from
        /// <see cref="TryCoarseChoice"/> at the exact ±half edge). While false, <see cref="TryCoarseChoice"/> can return directly
        /// without hashing or probing <see cref="m_table"/>.</summary>
        private bool m_hasExactChoice;
        /// <summary>Walks chosen on this ground, each once (tests).</summary>
        internal int Chosen => m_chosen;

        /// <summary>Lets go of the table (its stretch, approach or arrival is done); asked again, it answers afresh.</summary>
        internal void Release() { m_table.Release(); m_chosen = 0; m_hasExactChoice = false; }

        internal Answered(RoadEndRing? ring, StairKit kit) { m_ring = ring; m_kit = kit; }

        internal bool Is(RoadEndRing? ring, StairKit kit)
        {
            if (!ReferenceEquals(kit, m_kit) || ring.HasValue != m_ring.HasValue) return false;
            if (ring is not RoadEndRing r || m_ring is not RoadEndRing o) return true;
            return Bits(r.Centre.x) == Bits(o.Centre.x) && Bits(r.Centre.y) == Bits(o.Centre.y) && Bits(r.Travel) == Bits(o.Travel)
                && Bits(r.Height) == Bits(o.Height) && Bits(r.Radius) == Bits(o.Radius) && r.Through == o.Through;
        }

        /// <summary><see cref="StairSupport.Choose"/> for <paramref name="w"/> of this kit on <paramref name="ground"/> (the ground
        /// these answers were given on), answered as first chosen where it was asked before.</summary>
        internal Choice Choose(Walk w, Func<float, float, float> ground, bool trust = false, bool needSide = true, float[]? knownMeanGround = null)
        {
            if (!m_hasExactChoice && trust && !needSide && knownMeanGround != null
                && TryCoarseChoice(m_kit, w, knownMeanGround, requireRowSafe: true, out Choice fast0, out _, out _, out _, out _))
                return fast0;
            var key = new WalkBits(w);
            bool had = m_table.TryGet(key, out Answer known);
            if (had && known.HasChoice && (!needSide || (!known.Coarse && (known.Choice.Side != 0 || known.Choice.Style == Style.Ground))))
            {
                t_reused++;
                return known.Choice;
            }
            if (trust && !needSide && knownMeanGround != null
                && TryCoarseChoice(m_kit, w, knownMeanGround, requireRowSafe: true, out Choice fast, out _, out _, out _, out _))
                return fast;
            Choice chosen = StairSupport.Choose(m_kit, w, ground, trust, needSide, knownMeanGround);
            bool coarse = trust && !needSide && knownMeanGround != null;
            if (!coarse) m_hasExactChoice = true;
            m_table.Set(key, new Answer(chosen, true, had && known.HasHold, had && known.Held, coarse));
            m_chosen++;
            return chosen;
        }

        /// <summary><see cref="StairSupport.Holds"/> trusted, answered from a choice already made for the walk where
        /// there is one.</summary>
        internal bool Holds(Walk w, Func<float, float, float> ground)
        {
            if (m_kit.Cornices && !m_kit.IsWooden && float.IsPositiveInfinity(TrustedInside()))
                return true;
            var key = new WalkBits(w);
            bool had = m_table.TryGet(key, out Answer known);
            if (had && known.HasChoice) { t_reused++; return !known.Choice.Refused; }
            if (had && known.HasHold) { t_reused++; return known.Held; }
            bool held = StairSupport.Holds(m_kit, w, ground, true);
            m_table.Set(key, new Answer(known.Choice, false, true, held));
            return held;
        }
    }

    /// <summary>One walk's answers (<see cref="Answered"/>): its choice where one was made, whether it holds where that was asked.
    /// Packed into 8 bytes (instead of 24) to shrink <see cref="GenerationTable{TKey,TValue}"/> entries by ~27% without losing
    /// any bit of <see cref="Choice"/>.</summary>
    private readonly struct Answer
    {
        private const byte StyleMask = 0x07;
        private const byte FlagRefused = 0x08;
        private const byte FlagHasChoice = 0x10;
        private const byte FlagHasHold = 0x20;
        private const byte FlagHeld = 0x40;
        private const byte FlagCoarse = 0x80;

        private readonly float m_price;
        private readonly short m_courses;
        private readonly sbyte m_side;
        private readonly byte m_flags;

        public bool HasChoice => (m_flags & FlagHasChoice) != 0;
        public bool HasHold => (m_flags & FlagHasHold) != 0;
        public bool Held => (m_flags & FlagHeld) != 0;
        public bool Coarse => (m_flags & FlagCoarse) != 0;
        public Choice Choice => new((Style)(m_flags & StyleMask), m_side, m_courses, m_price, (m_flags & FlagRefused) != 0);

        public Answer(Choice choice, bool hasChoice, bool hasHold, bool held, bool coarse = false)
        {
            m_price = choice.Price;
            m_courses = (short)choice.Courses;
            m_side = (sbyte)choice.Side;
            m_flags = (byte)(((int)choice.Style & StyleMask)
                | (choice.Refused ? FlagRefused : 0)
                | (hasChoice ? FlagHasChoice : 0)
                | (hasHold ? FlagHasHold : 0)
                | (held ? FlagHeld : 0)
                | (coarse ? FlagCoarse : 0));
        }
    }

    private static int Bits(float v) => TerrainFingerprint.Bits(v);

    /// <summary>A walk's every field, as bits (<see cref="Answered"/>'s key): what <see cref="Choose"/> reads of it. Its forward and
    /// right are not held: <see cref="Walk"/>'s one constructor works them out from its heading (StairLayout.Forward and Right of
    /// the heading's own bits), so the heading's bits decide them. A third less to hold a key: the stretches' answers allocate tens
    /// of GB of entry arrays over a world's generation (grown by doubling, dropped with their stretch).</summary>
    private readonly struct WalkBits : IEquatable<WalkBits>
    {
        private readonly int m_x, m_z, m_heading, m_depth, m_across, m_underside, m_thickness;
        private readonly bool m_stair;

        public WalkBits(Walk w)
        {
            m_x = Bits(w.Back.x); m_z = Bits(w.Back.y); m_heading = Bits(w.Heading); m_depth = Bits(w.Depth); m_across = Bits(w.Across);
            m_underside = Bits(w.Underside); m_thickness = Bits(w.Thickness); m_stair = w.Stair;
        }

        public bool Equals(WalkBits o) =>
            m_x == o.m_x && m_z == o.m_z && m_heading == o.m_heading && m_underside == o.m_underside && m_depth == o.m_depth
            && m_across == o.m_across && m_thickness == o.m_thickness && m_stair == o.m_stair;

        public override bool Equals(object? obj) => obj is WalkBits o && Equals(o);

        public override int GetHashCode()
        {
            unchecked
            {
                uint h = (uint)m_x;
                h = h * 31u + (uint)m_z;
                h = h * 31u + (uint)m_heading;
                h = h * 31u + (uint)m_underside;
                h = h * 31u + (uint)m_depth;
                h = h * 31u + (uint)m_across;
                h = h * 31u + (m_stair ? 1u : 0u);
                h *= 2654435769u;
                return (int)(h ^ (h >> 16));
            }
        }
    }

    private static float Held(float air, float held, float face) => face >= HeldFromGrade ? Mathf.Min(air, held) : Mathf.Max(air, held);

    /// <summary>The face's grade across a piece: the rise from a metre past its downhill edge to a metre past its wall-side
    /// edge, over that run, the mean along it.</summary>
    private static float Face(Walk w, int side, Func<float, float, float> ground,
        RoadStairRuns.LatticeGround? lattice = null, RoadStairRuns.GroundScratch? scratch = null)
    {
        if (lattice == null && (lattice = ground.Target as RoadStairRuns.LatticeGround) != null)
            scratch = RoadStairRuns.FreshVertexReader(lattice.World);
        float half = w.Across / 2f, run = w.Across + 2f, rise = 0f;
        for (int i = 1; i <= 3; i++)
        {
            float along = w.Depth * i / 4f;
            Vector2 wall = w.At(along, side * (half + 1f)), drop = w.At(along, -side * (half + 1f));
            float gw = lattice != null ? RoadStairRuns.GroundAt(scratch!, wall.x, wall.y, lattice.World) : ground(wall.x, wall.y);
            float gd = lattice != null ? RoadStairRuns.GroundAt(scratch!, drop.x, drop.y, lattice.World) : ground(drop.x, drop.y);
            rise += gw - gd;
        }
        return rise / 3f / run;
    }

    /// <summary>The metres an arch and its block hold, each with its top at the piece's underside: every metre of it. The
    /// prototype held a stair's lower half only; its upper half is held too. A stair's underside is flat (its
    /// bottom snap points are at its foot's height at both ends), so both blocks meet it at the same height. Counted and
    /// indexed rather than enumerated: the search chooses for every piece and every turn's filler it tries
    /// (<see cref="Choose"/>), and an enumerator a call was garbage on each.</summary>
    private static int ArchRowCount(Walk w) => Mathf.Max(0, Mathf.CeilToInt(w.Depth - 0.5f));

    /// <summary>The <paramref name="row"/>th metre of <see cref="ArchRowCount"/>: its middle, along the piece.</summary>
    private static float ArchRow(int row) => 0.5f + row;

    /// <summary>The first arch course (0 the arch under the piece, then corbels stepping 2 m out and 1 m down) whose tall
    /// 1x1 end is wholly in the slope at the metre <paramref name="along"/>, or -1 where none within reach is.</summary>
    private static int ArchCourse(Walk w, float along, int side, Func<float, float, float> ground,
        RoadStairRuns.LatticeGround? lattice = null, RoadStairRuns.GroundScratch? scratch = null)
    {
        if (lattice == null && (lattice = ground.Target as RoadStairRuns.LatticeGround) != null)
            scratch = RoadStairRuns.FreshVertexReader(lattice.World);
        for (int c = 0; c < ArchCourses; c++)
        {
            float faceTop = w.Underside - 1f - c, reach = FillerShift(w) + StairLayout.PieceRun / 2f + 2f * c;
            bool sunk = true;
            for (int e = -1; e <= 1; e += 2)
            {
                Vector2 p = w.At(along + e * 0.45f, side * reach);
                float g = lattice != null ? RoadStairRuns.GroundAt(scratch!, p.x, p.y, lattice.World) : ground(p.x, p.y);
                if (g < faceTop) { sunk = false; break; }
            }
            if (sunk) return c;
        }
        return -1;
    }

    /// <summary>A black marble piece's cornice columns: the metre along and the top they hold up. A stair: its upper half at
    /// its underside, its lower half under the block there (a metre lower); a flat piece: each metre at its underside
    /// (<see cref="ArchRow"/>). Counted and indexed, as <see cref="ArchRowCount"/>.</summary>
    private static int CorniceRowCount(Walk w) => w.Stair ? 2 : ArchRowCount(w);

    /// <summary>The <paramref name="row"/>th column of <see cref="CorniceRowCount"/>.</summary>
    private static (float along, float top) CorniceRow(Walk w, int row) =>
        w.Stair ? (row == 0 ? (1.5f, w.Underside) : (0.5f, w.Underside - 1f)) : (ArchRow(row), w.Underside);

    /// <summary>How far a support <paramref name="width"/> across stands toward the wall from a piece's middle line: flush
    /// with the piece's downhill edge, square to it. A 2 m support (a cornice's column, an arch and its block): none under a
    /// 2 m wide piece, whose width it spans; half a metre under a 1 x 1 filler, so it lies under the block and a metre into
    /// the wall side, rather than sticking out half a metre either side (in game: a turn's 1 x 1 fillers, black marble,
    /// then stone at -4786.5,1728.1). A 1 m wall: half a metre downhill under a 2 m piece (the middle of its downhill half);
    /// none under a 1 x 1 filler, right under it rather than a quarter metre off (-1924.8,6713.1).</summary>
    private static float FillerShift(Walk w, float width = StairLayout.PieceRun) => (width - w.Across) / 2f;

    /// <summary>The cornice course (2 m each, 1 m further into the slope each) whose lower 1 m block is wholly in the ground,
    /// or -1 past the support ceiling.</summary>
    private static int CorniceCourse(Walk w, float along, float top, int side, Func<float, float, float> ground,
        RoadStairRuns.LatticeGround? lattice = null, RoadStairRuns.GroundScratch? scratch = null)
    {
        if (lattice == null && (lattice = ground.Target as RoadStairRuns.LatticeGround) != null)
            scratch = RoadStairRuns.FreshVertexReader(lattice.World);
        for (int c = 0; c < CorniceCourses; c++)
        {
            float blockTop = top - 1f - 2f * c;
            bool sunk = true;
            // The block: a metre square on the wall side of the column's line, c metres into the slope.
            for (int e = -1; e <= 1; e += 2)
                for (int k = 0; k <= 1; k++)
                {
                    Vector2 p = w.At(along + e * 0.45f, side * (c + FillerShift(w) + k * 0.95f + 0.025f));
                    float g = lattice != null ? RoadStairRuns.GroundAt(scratch!, p.x, p.y, lattice.World) : ground(p.x, p.y);
                    if (g < blockTop) { sunk = false; break; }
                }
            if (sunk) return c;
        }
        return -1;
    }

    /// <summary>How many of a cornice column's courses hang over the first that touches the ground: its box (2 m across, a
    /// metre along, 2 m tall), grown <see cref="SupportGraph.Reach"/> as the game grows it, meets the ground on its middle
    /// line or its wall-side edge (an estimate at those samples, on the layout's ground, by the one contact verdict:
    /// <see cref="SupportGraph.Against"/>). The column's courses down to its sunk one (<see cref="CorniceCourse"/>) all touch by
    /// then; the slope's face is read at them only. <paramref name="across"/> (<see cref="StandsFree"/>: whether the column backs
    /// onto the slope): the ground is read across the slope only, the samples past the piece's own ends along it left out (the
    /// box grown <see cref="SupportGraph.Reach"/> reaches past them, onto the ground under the pieces before and after it, where
    /// the slope rises along the flight). The search's support estimate (<see cref="Choose"/>) reads every sample.</summary>
    private static int HungCourses(Walk w, float along, float top, int side, Func<float, float, float> ground, bool across = false,
        RoadStairRuns.LatticeGround? lattice = null, RoadStairRuns.GroundScratch? scratch = null)
    {
        if (lattice == null && (lattice = ground.Target as RoadStairRuns.LatticeGround) != null)
            scratch = RoadStairRuns.FreshVertexReader(lattice.World);
        float r = SupportGraph.Reach;
        for (int c = 0; c < CorniceCourses; c++)
        {
            float bottom = top - 2f - 2f * c, middle = c + FillerShift(w);
            for (int e = -1; e <= 1; e++)
                for (int k = 0; k <= 1; k++)
                {
                    float a = along + e * (0.5f + r);
                    if (across && (a < -0.01f || a > w.Depth + 0.01f)) continue;
                    Vector2 p = w.At(a, side * (middle + k * (1f + r)));
                    float g = lattice != null ? RoadStairRuns.GroundAt(scratch!, p.x, p.y, lattice.World) : ground(p.x, p.y);
                    if (SupportGraph.Against(g, g, bottom, bottom) is SupportGraph.Terrain.Meets or SupportGraph.Terrain.Under) return c;
                }
        }
        return CorniceCourses;
    }

    /// <summary>
    /// The pieces that hold a staircase's walking pieces up, laid at its first build: each piece held in the style
    /// <see cref="Choose"/> chooses on the <paramref name="natural"/> ground (the ground its layout was searched and priced
    /// on); what is laid stands on the <paramref name="finished"/> ground (the game's vertices after the network's
    /// earthwork, the game's mesh between them): walls down to it, arches, corbels and cornices out and down to the first
    /// course sunk in it (the planned courses where none within reach is, for the support rule to judge), and the support
    /// rule grounds each piece on it alone (<see cref="SupportGraph.OnTerrain"/>). Straight runs of walled pieces share one wall in running bond, and a
    /// walled floor's open end is walled across, bonded at its corners (<see cref="LayWalls"/>).
    /// A support piece that would stand in a walking piece is left out, and one wholly under the ground where the staircase
    /// stands without it (<see cref="BuriedPieces.Omit"/>). A walking piece nothing
    /// within reach holds (refused, which the search never lays: an older build's saved layout) is left unheld and counted
    /// (<see cref="Unheld"/>), not hung with an arch's first course or every cornice course down to the support ceiling;
    /// it and every wall cell stopped short (<see cref="ShortWalls"/>) are added to <paramref name="shortfall"/>, for the
    /// caller to say where. Last, the whole is read with the game's support rule (<see cref="HoldUp"/>): a support piece it
    /// would break is left out, never laid to fall, and a walking piece it breaks is said (<see cref="Shortfall.Falling"/>).
    /// </summary>
    public static List<StructurePiece> Lay(StairKit kit, IReadOnlyList<StructurePiece> walking, Func<float, float, float> natural,
        Func<int, int, float> finished, Shortfall? shortfall = null, List<StructurePiece>? vines = null,
        Func<float, float, Heightmap.Biome>? biomeAt = null, float width = StairLayout.PieceRun) =>
        Lay(kit, walking, natural, finished, shortfall, vines, biomeAt, width, null);

    internal static List<StructurePiece> Lay(StairKit kit, IReadOnlyList<StructurePiece> walking, Func<float, float, float> natural,
        Func<int, int, float> finished, Shortfall? shortfall, List<StructurePiece>? vines,
        Func<float, float, Heightmap.Biome>? biomeAt, float width, ExternalWalkHit? externalWalkHit)
    {
        var laid = new List<StructurePiece>();
        Func<float, float, float> ground = (x, z) => BuriedPieces.MeshHeight(x, z, finished);
        var hung = vines != null && biomeAt != null && kit.Vines ? new List<(StructurePiece host, StructurePiece vine)>() : null;
        // The walls' open faces, each a wall and the side its face is on (a piece's own wall's downhill face; a wide row standing
        // free of the slope, both its outer faces), for their vines (HangVines).
        var faces = new List<(Walk w, int face)>();
        var walls = new List<(Walk w, int downhill)>();
        var walks = new List<Walk>();
        var walkPieces = new List<StructurePiece>();
        foreach (StructurePiece piece in walking)
            if (WalkOf(piece, kit) is Walk w) { walks.Add(w); walkPieces.Add(piece); }
        List<(StairClearance box, int walk)>? ownWalkBoxes = walks.Count >= 2 ? WalkBoxesOf(walks) : null;
        WalkHitProbe? walkHit = ownWalkBoxes != null || externalWalkHit != null
            ? (in StairKeepOut.Box b, int owner, float ownerUnderside) =>
            {
                float highest = float.NaN;
                if (ownWalkBoxes != null)
                {
                    for (int i = 0; i < ownWalkBoxes.Count; i++)
                    {
                        var (box, walk) = ownWalkBoxes[i];
                        if (walk == owner) continue;
                        float top = BridgeStructures.PassUnderTop(box);
                        if (ownerUnderside < top - 1e-3f) continue;
                        if (StairKeepOut.BodyMeetsWalk(b, box) && (float.IsNaN(highest) || top > highest))
                            highest = top;
                    }
                }
                if (externalWalkHit != null)
                {
                    float ext = externalWalkHit(b, ownerUnderside);
                    if (!float.IsNaN(ext) && (float.IsNaN(highest) || ext > highest))
                        highest = ext;
                }
                return highest;
            }
            : null;
        // A staircase wider than a stair is one wider stair (StairLanes): a row of cornice-held lanes is held as one walk,
        // its wall side read once across the row, the cornice columns under its outside (downhill) lane only, and each inside
        // lane walled under its uphill half, flush with the stair's uphill edge, down to the columns as they step in under it (or the ground). One
        // stair wide: each piece is held by itself, as before.
        var lane = new Dictionary<int, (bool outside, int side)>();
        // Black marble's pieces whose columns would stand free of the slope (StandsFree): walled straight down to the ground in the
        // kit's own blocks, as stone's walls are (LayWalls, at most MostStraightCourses courses: WallReaches). A wide row's lanes
        // are walled as its cornice row walls them: the outside lane under its downhill half, each inside lane under its uphill
        // half; where its outside lane's columns stand free and every lane's wall reaches the ground.
        var straight = new Dictionary<int, int>();
        var standing = new List<(Walk w, int downhill)>();
        var stoneRowLanes = new HashSet<int>();
        var stoneStraight = new Dictionary<int, int>();
        var stoneArchCap = new Dictionary<int, int>();
        if (kit.Cornices)
            foreach (List<int> row in StairLanes.Rows(walks, width))
            {
                Walk joined = StairLanes.Joined(walks, row);
                int side = WallSide(joined, natural);
                int outside = side > 0 ? row[0] : row[row.Count - 1];
                foreach (int i in row) lane[i] = (i == outside, side);
                if (CornerEnd(walks[outside], side, walks) != 0) continue;
                // A wide row backed against a hillside keeps its cornices where no cornice course emerges into open air
                // past its uphill edge (!PastItsRow) and its uphill edge stands within WallHeight of the slope.
                // Also keep cornices when a plumb wall would block a lower walk/road that
                // the cornices clear over.
                if (!(PastItsRow(walks[outside], side, row, walks, ground)
                    || (StandsFree(walks[outside], side, walks, ground) && InsideGap(joined, side, ground) > WallHeight))) continue;
                if (walkHit != null
                    && row.Exists(i => WallHitsWalk(walks[i], i == outside ? -side : side, i, finished, walkHit))
                    && CornicesClearWalk(walks[outside], outside, side, row, walks, ground, finished, walkHit))
                    continue;
                if (row.TrueForAll(i => WallReaches(walks[i], i == outside ? -side : side, walks, finished)))
                    foreach (int i in row) straight[i] = i == outside ? -side : side;
            }
        else if (!kit.IsWooden)
            // On a wide stone row whose arch corbels would jut past the inside edge into open air (e.g. a
            // curling switchback turn well), wall the inside lane(s) plumb flush with the inside edge down to the ground
            // (within MostStoneStraightCourses and clear of any lower walk) and keep the outside lane's dramatic stone_arch
            // courses tucked under the row (capped at c = 1, resting on the inside plumb wall). Steep exterior cliff walls
            // whose arches never expose flat tops in open air keep all of their arches untouched.
            foreach (List<int> row in StairLanes.Rows(walks, width))
            {
                foreach (int i in row) stoneRowLanes.Add(i);
                Walk joined = StairLanes.Joined(walks, row);
                int side = WallSide(joined, natural);
                int outside = side > 0 ? row[0] : row[row.Count - 1];
                bool anyExposed = false;
                bool insideCanWall = true;
                Choice outsideChoice = Choose(kit, walks[outside], natural);
                foreach (int i in row)
                {
                    Choice lc = i == outside ? outsideChoice : Choose(kit, walks[i], natural);
                    if (i != outside && (lc.Refused || lc.Style == Style.Ground)) insideCanWall = false;
                    if (!lc.Refused && lc.Style == Style.Arch && ArchTopsExposed(walks[i], lc.Side, walks, ground))
                        anyExposed = true;
                }
                if (!anyExposed || !insideCanWall) continue;
                if (row.TrueForAll(i => i == outside
                    || (WallReaches(walks[i], side, walks, finished, MostStoneStraightCourses)
                        && !WallHitsWalk(walks[i], side, i, finished, walkHit))))
                {
                    foreach (int i in row)
                        if (i != outside) stoneStraight[i] = side;
                    if (!outsideChoice.Refused && outsideChoice.Style == Style.Arch && outsideChoice.Side == side
                        && ArchTopsExposed(walks[outside], side, walks, ground))
                        stoneArchCap[outside] = 1;
                }
            }
        var inside = new List<(Walk w, int downhill)>();
        var owners = new Dictionary<StructurePiece, int>();
        var refusedOverWalk = new List<(int k, Walk w, int side)>();
        for (int k = 0; k < walks.Count; k++)
        {
            Walk w = walks[k];
            Choice choice = Choose(kit, w, natural);
            if (choice.Refused)
            {
                // A stone/blackmarble piece passing > WallHeight directly over a lower walk or road
                // (e.g. a 6 m deep spiral overpass) may still be spanned by an arch opening between flanking piers.
                if (walkHit != null && kit.ArchSpanPrefab != null)
                {
                    var probe = new StairKeepOut.Box(w.At(w.Depth * 0.5f, 0f), w.Right, w.Across * 0.5f, w.Depth * 0.5f,
                        w.Underside - MostCourses, w.Underside, StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
                    float hit = walkHit(probe, k, w.Underside);
                    if (!float.IsNaN(hit) && w.Underside - kit.ArchSpanHeight >= hit - 1e-3f)
                    {
                        refusedOverWalk.Add((k, w, choice.Side));
                        continue;
                    }
                }
                DevBuild.Count(ref s_unheld);
                Vector2 middle = w.At(w.Depth / 2f, 0f);
                shortfall?.Unheld.Add(new Vector3(middle.x, w.Underside, middle.y));
                continue;
            }
            if (!kit.Cornices && !kit.IsWooden && choice.Style != Style.Ground && stoneStraight.TryGetValue(k, out int stoneDownhill))
            {
                standing.Add((w, stoneDownhill));
                continue;
            }
            if (!kit.Cornices && !kit.IsWooden && choice.Style == Style.Arch && !stoneRowLanes.Contains(k)
                && ArchTopsExposed(w, choice.Side, walks, ground)
                && WallReaches(w, choice.Side, walks, finished, MostStoneStraightCourses)
                && !WallHitsWalk(w, choice.Side, k, finished, walkHit))
            {
                standing.Add((w, choice.Side));
                continue;
            }
            if (choice.Style == Style.Cornice && straight.TryGetValue(k, out int straightDownhill))
            {
                // Free of the slope, both the row's outer faces are open: the outside lane's wall's downhill face and an inside
                // lane's wall's uphill face (flush with the stair's uphill edge), each hung by the same rules (HangVines).
                standing.Add((w, straightDownhill));
                faces.Add((w, straightDownhill));
                continue;
            }
            if (choice.Style == Style.Cornice && !lane.ContainsKey(k) && CornerEnd(w, choice.Side, walks) == 0
                && !OverCornicedRow(w, walks, lane, straight)
                && StandsFree(w, choice.Side, walks, ground) && WallReaches(w, -choice.Side, walks, finished)
                && !(walkHit != null && WallHitsWalk(w, -choice.Side, k, finished, walkHit)
                    && CornicesClearWalk(w, k, choice.Side, null, walks, ground, finished, walkHit)))
            {
                standing.Add((w, -choice.Side));
                faces.Add((w, -choice.Side));
                continue;
            }
            if (choice.Style == Style.Cornice && lane.TryGetValue(k, out var l))
            {
                // Walled under its uphill half, its face flush with the stair's uphill edge (a wall's "downhill" side is the one it
                // stands flush with: here the wall side).
                if (!l.outside) { inside.Add((w, l.side)); continue; }
                if (choice.Side != l.side) choice = new Choice(Style.Cornice, l.side, CorniceCourses, choice.Price);
            }
            int laidBefore = laid.Count;
            switch (choice.Style)
            {
                case Style.Wall: walls.Add((w, -choice.Side)); faces.Add((w, -choice.Side)); break;
                case Style.Arch: LayArches(laid, w, choice, ground, stoneArchCap.TryGetValue(k, out int archCap) ? archCap : int.MaxValue); break;
                case Style.Cornice: LayCornices(laid, w, choice, walks, ground, hung); break;
                case Style.Post: if (Posted(kit, w, walks)) LayPost(kit, laid, w, ground); break;
            }
            for (int j = laidBefore; j < laid.Count; j++) owners[laid[j]] = k;
        }
        // Align any arch-bridgeable over-walk pieces (whose Choice was Refused only because the valley under the lower walk
        // exceeds WallHeight) with their flanking walled piers' downhill side so StraightRuns joins them into one WallLine.
        if (refusedOverWalk.Count > 0)
        {
            var wallTargets = kit.Cornices && !kit.Walled ? standing : walls;
            foreach (var (k, w, side) in refusedOverWalk)
            {
                int downhill = side != 0 ? -side : -1;
                float bestDist = float.PositiveInfinity;
                Vector2 wm = w.At(w.Depth * 0.5f, 0f);
                foreach (var (ow, od) in wallTargets)
                {
                    if (!SameLine(ow, w)) continue;
                    Vector2 d = wm - ow.At(ow.Depth * 0.5f, 0f);
                    if (FloatBits.Abs(Vector2.Dot(d, ow.Right)) > 0.05f) continue;
                    float dist = FloatBits.Abs(Vector2.Dot(d, ow.Dir));
                    if (dist <= ArchSpanMaxGap + StairLayout.PieceRun && dist < bestDist)
                    {
                        bestDist = dist;
                        downhill = od;
                    }
                }
                wallTargets.Add((w, downhill));
            }
        }
        // A wall standing in a lower walk (own staircase, another staircase, or a road) is held from the slope instead where its
        // kit can.
        HangClearOfItsWalk(kit, laid, owners, walls, standing, faces, walks, natural, ground, finished, width, walkHit);
        // Stone hanging corbels that dip into a lower walk: try the opposite hillside side if clear, else record blocking lower
        // courses for optional pruning under SupportGraph HoldMargin verification.
        List<(int walk, List<StructurePiece> pruned)>? prunedCorbels = walkHit != null && kit.ArchSpanPrefab != null && !kit.Cornices && !kit.IsWooden
            ? ResolveBlockedCorbels(kit, laid, owners, walks, natural, ground, walkHit)
            : null;
        // The inside lanes' walls rest on the outside lane's columns where they have stepped in under them.
        List<StructurePiece> columns = laid.FindAll(p => p.Prefab == Cornice || p.Prefab == OutCorner);
        var wallGroups = new List<WallGroup>
        {
            new(walls, null, true, MostCourses),
            new(standing, null, true, kit.Cornices ? MostStraightCourses : MostStoneStraightCourses),
            new(inside, (cell, top) => ColumnTopUnder(columns, cell, top), false, MostCourses),
        };
        int nonWallCount = laid.Count;
        List<BridgedGap>? gaps = null;
        List<StructurePiece> keep = BuildSupportKeep(kit, walking, laid, nonWallCount, wallGroups, walks, finished, shortfall, width,
            walkHit, null, out gaps);
        if ((gaps != null && gaps.Count > 0) || (prunedCorbels != null && prunedCorbels.Count > 0))
            keep = VerifyBridgedStability(kit, walking, walkPieces, laid, nonWallCount, owners, wallGroups, walks, finished, shortfall, width,
                walkHit, keep, gaps, prunedCorbels);
        HoldUp(walking, keep, finished, shortfall);
        if (shortfall != null && keep.Count > 0 && walks.Count >= 2)
            RecordSupportsInOwnWalk(keep, owners, walks, shortfall);
        if (hung != null) HangVines(kit, walks, keep, hung, faces, finished, biomeAt!, vines!);
        return keep;
    }

    private static List<StructurePiece> BuildSupportKeep(StairKit kit, IReadOnlyList<StructurePiece> walking, List<StructurePiece> laid,
        int nonWallCount, List<WallGroup> wallGroups, IReadOnlyList<Walk> walks, Func<int, int, float> finished, Shortfall? shortfall,
        float width, WalkHitProbe? walkHit, HashSet<int>? rejectedGaps, out List<BridgedGap>? gaps)
    {
        if (laid.Count > nonWallCount) laid.RemoveRange(nonWallCount, laid.Count - nonWallCount);
        LayWalls(kit, laid, wallGroups, walks, finished, shortfall, width, count: true, walkHit: walkHit, rejectedGaps: rejectedGaps, gaps: out gaps);
        var keep = new List<StructurePiece>();
        var seen = new HashSet<(string, float, float, float, float, float, float)>();
        List<StructurePiece> outcorners = laid.FindAll(p => p.Prefab == OutCorner);
        foreach (StructurePiece p in laid)
            if (!InWalking(p, walking, kit)
                && !(p.Prefab == Cornice && InOutcorner(p, outcorners)) && seen.Add((p.Prefab, p.Position.x, p.Position.y, p.Position.z, p.PitchDegrees, p.YawDegrees, p.RollDegrees)))
                keep.Add(p);
        // A support wholly in the finished ground left out where the staircase stands without it (BuriedPieces.Omit).
        var staircase = new List<StructurePiece>(walking);
        staircase.AddRange(keep);
        var supports = new HashSet<StructurePiece>(keep);
        foreach (StructurePiece p in BuriedPieces.Omit(staircase, finished, pieces => Holding(pieces, finished), supports.Contains))
            keep.Remove(p);
        return keep;
    }

    /// <summary>Verify with real Valheim SupportGraph physics that every arch-overpass piece and every
    /// walking piece over a bridged gap (or pruned corbel) stands at or above <see cref="DvergrViaduct.HoldMargin"/>. Any gap or
    /// pruned corbel that fails stability is reverted cleanly back to solid supports so Option 1 refuses it.</summary>
    private static List<StructurePiece> VerifyBridgedStability(StairKit kit, IReadOnlyList<StructurePiece> walking, List<StructurePiece> walkPieces,
        List<StructurePiece> laid, int nonWallCount, Dictionary<StructurePiece, int> owners, List<WallGroup> wallGroups,
        IReadOnlyList<Walk> walks, Func<int, int, float> finished, Shortfall? shortfall, float width, WalkHitProbe? walkHit,
        List<StructurePiece> keep, List<BridgedGap>? gaps, List<(int walk, List<StructurePiece> pruned)>? prunedCorbels)
    {
        var all = new List<StructurePiece>(walking.Count + keep.Count);
        all.AddRange(walking);
        all.AddRange(keep);
        var shareOf = new Dictionary<StructurePiece, float>(all.Count);
        var keptSet = new HashSet<StructurePiece>(keep);
        foreach (ViaductSupport.Held h in Holding(all, finished))
            shareOf[h.Piece] = h.Share;

        bool HoldsMargin(StructurePiece p) => shareOf.TryGetValue(p, out float s) && s >= DvergrViaduct.HoldMargin;

        HashSet<int>? rejected = null;
        if (gaps != null)
        {
            for (int gi = 0; gi < gaps.Count; gi++)
            {
                BridgedGap g = gaps[gi];
                bool ok = true;
                foreach (StructurePiece ap in g.ArchPieces)
                    if (keptSet.Contains(ap) && !HoldsMargin(ap)) { ok = false; break; }
                if (ok)
                    foreach (int wk in g.AffectedWalks)
                        if (wk >= 0 && wk < walkPieces.Count && !HoldsMargin(walkPieces[wk])) { ok = false; break; }
                if (!ok) (rejected ??= new HashSet<int>()).Add(g.Id);
            }
        }
        bool restoredCorbels = false;
        if (prunedCorbels != null)
        {
            foreach (var (wk, pruned) in prunedCorbels)
            {
                if (wk >= 0 && wk < walkPieces.Count && HoldsMargin(walkPieces[wk])) continue;
                laid.InsertRange(nonWallCount, pruned);
                foreach (StructurePiece cp in pruned) owners[cp] = wk;
                nonWallCount += pruned.Count;
                restoredCorbels = true;
            }
        }
        if (rejected == null && !restoredCorbels) return keep;
        return BuildSupportKeep(kit, walking, laid, nonWallCount, wallGroups, walks, finished, shortfall, width,
            walkHit, rejected, out _);
    }

    private sealed class BridgedGap
    {
        public readonly int Id;
        public readonly List<StructurePiece> ArchPieces = new();
        public readonly HashSet<int> AffectedWalks = new();
        public BridgedGap(int id) { Id = id; }
    }

    /// <summary>When a stone piece held by <see cref="LayArches"/> has corbel pieces dipping into a lower
    /// walk, try hanging from the opposite side if clear; otherwise prune only the walk-blocking lower corbel courses whose upper
    /// piece has arch headroom, returning them for <see cref="VerifyBridgedStability"/> to keep or revert.</summary>
    private static List<(int walk, List<StructurePiece> pruned)>? ResolveBlockedCorbels(StairKit kit, List<StructurePiece> laid,
        Dictionary<StructurePiece, int> owners, IReadOnlyList<Walk> walks, Func<float, float, float> natural,
        Func<float, float, float> ground, WalkHitProbe walkHit)
    {
        var byWalk = new Dictionary<int, List<StructurePiece>>();
        foreach (StructurePiece p in laid)
        {
            if (!owners.TryGetValue(p, out int k)) continue;
            if (!byWalk.TryGetValue(k, out List<StructurePiece>? list)) byWalk[k] = list = new List<StructurePiece>();
            list.Add(p);
        }
        List<(int walk, List<StructurePiece> pruned)>? prunedAll = null;
        foreach (var kv in byWalk)
        {
            int k = kv.Key;
            List<StructurePiece> list = kv.Value;
            Walk w = walks[k];
            var blocking = new List<StructurePiece>();
            float maxHit = float.NegativeInfinity;
            foreach (StructurePiece p in list)
            {
                float hit = walkHit(StairKeepOut.BodyOf(p), k, w.Underside);
                if (!float.IsNaN(hit)) { blocking.Add(p); maxHit = Mathf.Max(maxHit, hit); }
            }
            if (blocking.Count == 0) continue;
            // Try opposite hillside side first.
            int currentSide = Choose(kit, w, natural).Side;
            int otherSide = -currentSide;
            int deepest = 0;
            bool reaches = true;
            for (int row = 0; row < ArchRowCount(w) && reaches; row++)
            {
                int c = ArchCourse(w, ArchRow(row), otherSide, natural);
                reaches = c >= 0;
                deepest = Math.Max(deepest, c);
            }
            if (reaches)
            {
                var alt = new List<StructurePiece>();
                LayArches(alt, w, new Choice(Style.Arch, otherSide, deepest + 1, 0f), ground);
                if (alt.Count > 0 && alt.TrueForAll(p => float.IsNaN(walkHit(StairKeepOut.BodyOf(p), k, w.Underside))))
                {
                    foreach (StructurePiece old in list) { laid.Remove(old); owners.Remove(old); }
                    laid.AddRange(alt);
                    foreach (StructurePiece np in alt) owners[np] = k;
                    continue;
                }
            }
            if (w.Underside - kit.ArchSpanHeight < maxHit - 1e-3f) continue;
            foreach (StructurePiece bp in blocking) { laid.Remove(bp); owners.Remove(bp); }
            (prunedAll ??= new()).Add((k, blocking));
        }
        return prunedAll;
    }

    /// <summary>Whether <paramref name="w"/> in <paramref name="kit"/> can bridge over a lower walk whose
    /// pass-under headroom top is <paramref name="lowerPassUnderTop"/> via an arch opening (kit has an arch span piece and
    /// underside clears <paramref name="lowerPassUnderTop"/> by at least <see cref="StairKit.ArchSpanHeight"/>).</summary>
    internal static bool CanBridgeWalk(StairKit kit, Walk w, Func<float, float, float> natural, float lowerPassUnderTop)
    {
        if (kit.ArchSpanPrefab == null || kit.IsWooden) return false;
        if (kit.Cornices && StairLayout.IsRow(w.Across)) return false;
        if (w.Underside - kit.ArchSpanHeight < lowerPassUnderTop - 1e-3f) return false;
        // BridgeWalkGaps only bridges WallLine runs (Style.Wall, Refused-over-walk, or single-lane Black Marble standing walls);
        // slope-hung stone corbels (Style.Arch) and wide Black Marble cornice rows cannot be spanned by opposing wall arches.
        Choice c = Choose(kit, w, natural);
        return c.Refused || c.Style == Style.Wall || (kit.Cornices && c.Style == Style.Cornice);
    }

    /// <summary>
    /// The bodies (StairKeepOut.BodyOf) of what holds <paramref name="w"/> up where it hangs from the slope, as <see cref="Lay"/>
    /// lays them (<see cref="LayArches"/>: stone's blocks, arches and corbels, each 2 m lane of a wide row by its own choice;
    /// <see cref="LayCornices"/>: black marble's columns), chosen on <paramref name="ground"/> (<see cref="Choose"/>): what a walk
    /// under the piece keeps its player box out of (the one pass-under rule; the stair search's own-walk pass,
    /// StairLayout.CrossesItself). Null where what holds it stands on the ground under it, so nothing walks under it: a wall, a
    /// post, both edges in the ground, a black marble column standing free of the slope (walled straight down), a wide black
    /// marble row (its inside lanes walled down onto the columns), a square turn's corner; or where nothing holds it. The list is the
    /// thread's own, good until it asks again.
    /// </summary>
    /// <summary>Whether <paramref name="kit"/> at <paramref name="width"/> can hold a piece up by hanging from the slope
    /// without walling or posting straight down onto a walk or road underneath (<see cref="HangingBodies"/>): false for wooden
    /// kits and for wide black-marble rows (whose inside lanes are walled down onto the columns/ground).</summary>
    internal static bool CanHangOverWalk(StairKit kit, float width) => !kit.IsWooden && !(kit.Cornices && StairLayout.IsRow(width));

    internal static List<StairKeepOut.Box>? HangingBodies(StairKit kit, Walk w, Func<float, float, float> natural,
        Func<float, float, float>? finished = null)
    {
        if (!CanHangOverWalk(kit, w.Across)) return null;
        using Preview preview = Preview.Begin();
        Func<float, float, float> ground = finished ?? natural;
        SupportPreviewScratch scratch = SupportPreviewScratch.Mine();
        List<StructurePiece> laid = scratch.Pieces;
        laid.Clear();
        if (kit.Cornices)
        {
            Choice c = Choose(kit, w, natural);
            Walk[] alone = scratch.Alone1;
            alone[0] = w;
            if (c.Refused || c.Style != Style.Cornice || CornerEnd(w, c.Side, alone) != 0) return null;
            LayCornices(laid, w, c, alone, ground);
        }
        else
        {
            int lanes = StairLayout.IsRow(w.Across) ? StairLayout.Lanes(w.Across) : 1;
            for (int k = 0; k < lanes; k++)
            {
                Walk lane = lanes > 1 ? Lane(w, k, lanes) : w;
                Choice c = Choose(kit, lane, natural);
                if (c.Refused || c.Style != Style.Arch) return null;
                LayArches(laid, lane, c, ground);
            }
        }
        List<StairKeepOut.Box> bodies = scratch.Hanging;
        bodies.Clear();
        for (int i = 0; i < laid.Count; i++) bodies.Add(StairKeepOut.BodyOf(laid[i]).As(StairKeepOut.Source.Support));
        return bodies;
    }

    /// <summary>Zero-allocation walk-hit test passed into <see cref="SupportBoxesOf(StairKit, Walk, Func{float, float, float}, Func{float, float, float}?, in SupportWalkTest)"/>
    /// to avoid per-row closure and single-element array allocations.</summary>
    internal readonly struct SupportWalkTest
    {
        private readonly byte m_mode; // 0 none, 1 keepOut, 2 piece, 3 func
        private readonly StairKeepOut? m_keepOut;
        private readonly Func<StairKeepOut.Box, bool>? m_func;
        private readonly bool m_stair;
        private readonly Vector2 m_back;
        private readonly float m_heading, m_baseHeight, m_across, m_depth;

        internal bool HasTest => m_mode != 0;

        internal static SupportWalkTest None => default;
        internal static SupportWalkTest OfKeepOut(StairKeepOut keepOut) => new(1, keepOut, null, false, default, 0f, 0f, 0f, 0f);
        internal static SupportWalkTest OfPiece(bool stair, Vector2 back, float heading, float baseHeight, float across, float depth) =>
            new(2, null, null, stair, back, heading, baseHeight, across, depth);
        internal static SupportWalkTest OfDelegate(Func<StairKeepOut.Box, bool>? hits) =>
            hits == null ? default : new(3, null, hits, false, default, 0f, 0f, 0f, 0f);

        private SupportWalkTest(byte mode, StairKeepOut? keepOut, Func<StairKeepOut.Box, bool>? func,
            bool stair, Vector2 back, float heading, float baseHeight, float across, float depth)
        {
            m_mode = mode; m_keepOut = keepOut; m_func = func;
            m_stair = stair; m_back = back; m_heading = heading; m_baseHeight = baseHeight; m_across = across; m_depth = depth;
        }

        internal bool Hits(in StairKeepOut.Box b) => m_mode switch
        {
            1 => !float.IsNaN(m_keepOut!.HighestWalkMetBy(in b)),
            2 => StairLayout.SupportMeetsPiece(in b, m_stair, m_back, m_heading, m_baseHeight, m_across, m_depth),
            3 => m_func!(b),
            _ => false,
        };
    }

    /// <summary>
    /// The support bodies <see cref="Lay"/> lays under <paramref name="w"/>: chosen on <paramref name="natural"/>
    /// and built down to <paramref name="finished"/> (defaulting to <paramref name="natural"/>), matching <see cref="Lay"/>'s own
    /// separation of <see cref="Choose"/> on natural ground vs wall/arch/cornice/post geometry on finished cut ground
    /// (walls, posts, arches/corbels, cornices, wide black-marble inside walls; empty for <see cref="Style.Ground"/>, null if
    /// <see cref="Choice.Refused"/>). Used by search-time overlap checks (StairLayout's FillerAndRowPass, FillersPass, and
    /// SupportsClearOfWalks) so a piece whose actual wall/post/arch/cornice would drop through a lower walk is refused during
    /// search, while a piece on ground or whose 1 m wall stands clear of the lower walk passes (search == build). The list is the
    /// thread's own, good until it asks again.
    /// </summary>
    internal static List<StairKeepOut.Box>? SupportBoxesOf(StairKit kit, Walk w, Func<float, float, float> natural,
        Func<float, float, float>? finished = null, Func<StairKeepOut.Box, bool>? hitsWalk = null) =>
        SupportBoxesOf(kit, w, natural, finished, SupportWalkTest.OfDelegate(hitsWalk));

    internal static List<StairKeepOut.Box>? SupportBoxesOf(StairKit kit, Walk w, Func<float, float, float> natural,
        Func<float, float, float>? finished, in SupportWalkTest hitsWalk)
    {
        Func<float, float, float> ground = finished ?? natural;
        using Preview preview = Preview.Begin();
        SupportPreviewScratch scratch = SupportPreviewScratch.Mine();
        // The thread's own lists: the bodies are read before its next ask (the summary).
        List<StairKeepOut.Box> bodies = scratch.Bodies;
        bodies.Clear();
        // No lambda here captures anything: the search asks this for every row it tries, and one would make all of it a heap object.
        StairKeepOut.Box? MakeWallBox(Walk lane, int downhill, float floor = float.NaN)
        {
            float shift = downhill * ((lane.Across - 1f) * 0.5f);
            Vector2 c = lane.At(lane.Depth * 0.5f, shift);
            float g = ground(c.x, c.y);
            float bottom = !float.IsNaN(floor) ? (float.IsNaN(g) ? floor : Mathf.Max(g - Bury, floor)) : (float.IsNaN(g) ? float.NaN : g - Bury);
            if (float.IsNaN(bottom) || !(lane.Underside > bottom)) return null;
            return new StairKeepOut.Box(c, lane.Right, 0.5f, lane.Depth * 0.5f, bottom, lane.Underside,
                StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
        }
        void AddWallBox(Walk lane, int downhill, float floor = float.NaN)
        {
            if (MakeWallBox(lane, downhill, floor) is StairKeepOut.Box b) bodies.Add(b);
        }
        void AddPostBox(Walk lane)
        {
            Vector2 c = lane.At(lane.Depth * 0.5f, 0f);
            float g = ground(c.x, c.y);
            if (!(lane.Underside > g)) return;
            float hx = 0.1f, hz = 0.1f;
            if (kit.Post != null && BuriedPieces.BoundsOf(kit.Post, out Vector3 min, out Vector3 max))
            { hx = (max.x - min.x) * 0.5f; hz = (max.z - min.z) * 0.5f; }
            bodies.Add(new StairKeepOut.Box(c, lane.Right, hx, hz, g, lane.Underside,
                StructurePieceKind.StairSupport, StairKeepOut.Source.Support));
        }
        int lanes = StairLayout.IsRow(w.Across) ? StairLayout.Lanes(w.Across) : 1;
        if (kit.Cornices && lanes > 1)
        {
            int side = WallSide(w, natural);
            int outside = side > 0 ? 0 : lanes - 1;
            scratch.EnsureLanes(lanes, out Walk[] rowWalks, out List<int> rowIdx, out Choice[] choices);
            for (int k = 0; k < lanes; k++)
            {
                rowWalks[k] = Lane(w, k, lanes);
                rowIdx.Add(k);
                choices[k] = Choose(kit, rowWalks[k], natural);
                if (choices[k].Refused) return null;
            }
            bool wideStraight = CornerEnd(rowWalks[outside], side, rowWalks) == 0
                && (PastItsRow(rowWalks[outside], side, rowIdx, rowWalks, ground)
                    || (StandsFree(rowWalks[outside], side, rowWalks, ground) && InsideGap(w, side, ground) > WallHeight));
            List<StructurePiece>? cornicePreview = null;
            List<StructurePiece> cols = scratch.Columns;
            if (wideStraight && hitsWalk.HasTest)
            {
                bool wallHits = false;
                for (int k = 0; k < lanes && !wallHits; k++)
                    if (choices[k].Style == Style.Cornice && MakeWallBox(rowWalks[k], k == outside ? -side : side) is StairKeepOut.Box wb && hitsWalk.Hits(in wb))
                        wallHits = true;
                if (wallHits)
                {
                    cornicePreview = scratch.CornicePreview;
                    cornicePreview.Clear();
                    Choice oc = choices[outside];
                    LayCornices(cornicePreview, rowWalks[outside], oc.Side == side ? oc : new Choice(Style.Cornice, side, CorniceCourses, oc.Price), rowWalks, ground);
                    CollectColumns(cornicePreview, cols);
                    bool cornicesClear = !AnyHits(cornicePreview, in hitsWalk);
                    for (int k = 0; k < lanes && cornicesClear; k++)
                    {
                        if (k == outside || choices[k].Style != Style.Cornice) continue;
                        Walk lane = rowWalks[k];
                        float colTop = InsideColumnFloor(cols, lane, side);
                        if (MakeWallBox(lane, side, colTop) is StairKeepOut.Box ib && hitsWalk.Hits(in ib)) cornicesClear = false;
                    }
                    if (cornicesClear) wideStraight = false;
                }
            }
            List<StructurePiece> laid = scratch.Pieces;
            laid.Clear();
            if (!wideStraight && choices[outside].Style == Style.Cornice)
            {
                if (cornicePreview != null) laid.AddRange(cornicePreview);
                else
                {
                    Choice oc = choices[outside];
                    LayCornices(laid, rowWalks[outside], oc.Side == side ? oc : new Choice(Style.Cornice, side, CorniceCourses, oc.Price), rowWalks, ground);
                }
            }
            List<StructurePiece>? columns = null;
            if (!wideStraight) { CollectColumns(laid, cols); columns = cols; }
            for (int k = 0; k < lanes; k++)
            {
                Walk lane = rowWalks[k];
                Choice c = choices[k];
                if (c.Style == Style.Ground) continue;
                if (c.Style == Style.Wall) { AddWallBox(lane, -c.Side); continue; }
                if (wideStraight) { AddWallBox(lane, k == outside ? -side : side); continue; }
                if (k != outside)
                {
                    float colTop = columns != null ? InsideColumnFloor(columns, lane, side) : float.NaN;
                    AddWallBox(lane, side, colTop);
                }
            }
            for (int i = 0; i < laid.Count; i++) bodies.Add(StairKeepOut.BodyOf(laid[i]).As(StairKeepOut.Source.Support));
            return bodies;
        }
        List<StructurePiece> pieces = scratch.Pieces;
        pieces.Clear();
        for (int k = 0; k < lanes; k++)
        {
            Walk lane = lanes > 1 ? Lane(w, k, lanes) : w;
            Choice c = Choose(kit, lane, natural);
            if (c.Refused) return null;
            switch (c.Style)
            {
                case Style.Ground: break;
                case Style.Wall: AddWallBox(lane, -c.Side); break;
                case Style.Post: AddPostBox(lane); break;
                case Style.Arch: LayArches(pieces, lane, c, ground); break;
                case Style.Cornice:
                {
                    Walk[] alone = scratch.Alone1;
                    alone[0] = lane;
                    if (CornerEnd(lane, c.Side, alone) == 0 && StandsFree(lane, c.Side, alone, ground))
                    {
                        if (hitsWalk.HasTest && MakeWallBox(lane, -c.Side) is StairKeepOut.Box wb && hitsWalk.Hits(in wb))
                        {
                            List<StructurePiece> cand = scratch.CornicePreview;
                            cand.Clear();
                            LayCornices(cand, lane, c, alone, ground);
                            if (!AnyHits(cand, in hitsWalk))
                            { pieces.AddRange(cand); break; }
                        }
                        AddWallBox(lane, -c.Side);
                    }
                    else
                        LayCornices(pieces, lane, c, alone, ground);
                    break;
                }
            }
        }
        for (int i = 0; i < pieces.Count; i++) bodies.Add(StairKeepOut.BodyOf(pieces[i]).As(StairKeepOut.Source.Support));
        return bodies;

        static void CollectColumns(List<StructurePiece> src, List<StructurePiece> dst)
        {
            dst.Clear();
            for (int i = 0; i < src.Count; i++)
            {
                string prefab = src[i].Prefab;
                if (prefab == Cornice || prefab == OutCorner) dst.Add(src[i]);
            }
        }

        static bool AnyHits(List<StructurePiece> laid, in SupportWalkTest hits)
        {
            for (int i = 0; i < laid.Count; i++)
            {
                StairKeepOut.Box box = StairKeepOut.BodyOf(laid[i]).As(StairKeepOut.Source.Support);
                if (hits.Hits(in box)) return true;
            }
            return false;
        }
    }

    private sealed class SupportPreviewScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly List<StairKeepOut.Box> Bodies = new(16);
        public readonly List<StairKeepOut.Box> Hanging = new(16);
        public readonly List<StructurePiece> Pieces = new(16);
        public readonly List<StructurePiece> CornicePreview = new(16);
        public readonly List<StructurePiece> Columns = new(16);
        public readonly Walk[] Alone1 = new Walk[1];
        private Walk[]? m_rowWalks;
        private readonly List<int> m_rowIdx = new(4);
        private Choice[]? m_choices;

        public void EnsureLanes(int lanes, out Walk[] rowWalks, out List<int> rowIdx, out Choice[] choices)
        {
            if (m_rowWalks == null || m_rowWalks.Length != lanes)
            {
                m_rowWalks = new Walk[lanes];
                m_choices = new Choice[lanes];
            }
            m_rowIdx.Clear();
            rowWalks = m_rowWalks;
            rowIdx = m_rowIdx;
            choices = m_choices!;
        }

        internal override void Clear()
        {
            Bodies.Clear(); Bodies.TrimExcess();
            Hanging.Clear(); Hanging.TrimExcess();
            Pieces.Clear(); Pieces.TrimExcess();
            CornicePreview.Clear(); CornicePreview.TrimExcess();
            Columns.Clear(); Columns.TrimExcess();
            Alone1[0] = default;
            m_rowWalks = null;
            m_rowIdx.Clear(); m_rowIdx.TrimExcess();
            m_choices = null;
        }

        [ThreadStatic] private static SupportPreviewScratch? t_mine;

        public static SupportPreviewScratch Mine()
        {
            if (t_mine == null || t_mine.Released) t_mine = new SupportPreviewScratch();
            return t_mine;
        }

        public static void ForgetThread() => t_mine?.Clear();
    }

    internal static void ForgetThreadScratch() => SupportPreviewScratch.ForgetThread();

    /// <summary>The staircase's walking boxes (StairLayout.ClearanceOf), each paired with the index of the walk it stands over.</summary>
    private static List<(StairClearance box, int walk)> WalkBoxesOf(IReadOnlyList<Walk> walks)
    {
        var boxes = new List<(StairClearance box, int walk)>(walks.Count * 2);
        for (int k = 0; k < walks.Count; k++)
        {
            Walk o = walks[k];
            float baseHeight = o.Stair ? o.Underside : o.Underside + o.Thickness;
            for (int i = 0; i < (o.Stair ? StairLayout.ClearanceStretches : 1); i++)
                boxes.Add((StairLayout.ClearanceOf(o.Stair, o.Back, o.Dir, o.Heading, baseHeight, o.Across, o.Depth, i), k));
        }
        return boxes;
    }

    /// <summary>The walk a support body stands under: the highest whose footprint holds its middle and whose underside is over its top.</summary>
    private static int WalkUnder(in StairKeepOut.Box b, IReadOnlyList<Walk> walks)
    {
        int best = -1;
        for (int k = 0; k < walks.Count; k++)
        {
            Walk o = walks[k];
            Vector2 d = b.Centre - o.Back;
            float along = Vector2.Dot(d, o.Dir), across = Vector2.Dot(d, o.Right);
            if (along < -0.05f || along > o.Depth + 0.05f || FloatBits.Abs(across) > o.Across / 2f + 0.05f || o.Underside < b.High - 0.05f) continue;
            if (best < 0 || o.Underside > walks[best].Underside) best = k;
        }
        return best;
    }

    /// <summary>
    /// Records every final laid support piece (walls, standing walls, inside-lane walls,
    /// arches/corbels, cornices, posts) whose body blocks a walking box of its own staircase (StairKeepOut.BodyMeetsWalk).
    /// Refused at generation/commit by StairStructures.Refusal so no new staircase drops supports through its own lower flight.
    /// </summary>
    private static void RecordSupportsInOwnWalk(IReadOnlyList<StructurePiece> keep, Dictionary<StructurePiece, int> owners,
        IReadOnlyList<Walk> walks, Shortfall shortfall)
    {
        List<(StairClearance box, int walk)> boxes = WalkBoxesOf(walks);
        foreach (StructurePiece p in keep)
        {
            StairKeepOut.Box b = StairKeepOut.BodyOf(p);
            int owner = owners.TryGetValue(p, out int known) ? known : WalkUnder(b, walks);
            float ownerUnderside = owner >= 0 ? walks[owner].Underside : float.NegativeInfinity;
            foreach (var (box, walk) in boxes)
            {
                // Sunk foot steps are added after search (AddSunkFoot) and excluded by StairPiece.Walked / OverItsOwnWalk /
                // CrossesItself; WalkBoxesOf still keeps them so WallInLowerWalk and HangClearOfItsWalk avoid them where
                // possible, while the refusal gate matches the search's walked pieces.
                if (walk == owner || walks[walk].Sunk || !StairKeepOut.BodyMeetsWalk(b, box)) continue;
                if (ownerUnderside >= BridgeStructures.PassUnderTop(box) - 1e-3f
                    || b.High > walks[walk].Walking(walks[walk].Depth) + 0.01f)
                {
                    shortfall.InItsWalk.Add(p.Position);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// A walled piece passing over another walking piece of
    /// its staircase whose wall stands in that piece's walking box (a player's headroom over it, StairLayout.ClearanceOf; met as
    /// any walk meets a body, StairKeepOut.BodyMeetsWalk) is held from the slope instead where its kit can, with no part of that
    /// in its walk either: stone by its arch and corbels (<see cref="LayArches"/>, where <see cref="ArchCourse"/> reaches the
    /// slope at every metre of it), black marble standing free of the slope by its cornice columns (<see cref="LayCornices"/>, as
    /// <see cref="Choose"/> chose them). Its walls are read as <see cref="LayWalls"/> lays them (all of them at once, uncounted),
    /// each block given to the walk over it. Any support still standing in the staircase's own walk after finalization is recorded
    /// in <see cref="Shortfall.InItsWalk"/> by <see cref="RecordSupportsInOwnWalk"/> and refused at generation.
    /// </summary>
    private static void HangClearOfItsWalk(StairKit kit, List<StructurePiece> laid, Dictionary<StructurePiece, int> owners,
        List<(Walk w, int downhill)> walls, List<(Walk w, int downhill)> standing, List<(Walk w, int face)> faces,
        IReadOnlyList<Walk> walks, Func<float, float, float> natural, Func<float, float, float> ground,
        Func<int, int, float> finished, float width, WalkHitProbe? walkHit)
    {
        if (walls.Count + standing.Count == 0 || walkHit == null) return;
        bool InWalk(StructurePiece p, int holds) => !float.IsNaN(walkHit(StairKeepOut.BodyOf(p), holds, walks[holds].Underside));
        bool Clear(List<StructurePiece> pieces, int holds) => pieces.TrueForAll(p => !InWalk(p, holds));
        // Which walled walks have their OWN wall column (strictly under their own footprint, never a running-bond stretcher
        // straddling from an adjacent walk) dropping into a lower walk.
        var inWalk = new HashSet<int>();
        void CheckOwnWall(List<(Walk w, int downhill)> list)
        {
            foreach (var (w, downhill) in list)
            {
                int k = -1;
                for (int i = 0; i < walks.Count; i++) if (walks[i].Equals(w)) { k = i; break; }
                if (k < 0) continue;
                Vector2 c = w.At(w.Depth * 0.5f, -downhill * FillerShift(w, 1f));
                float g = ground(c.x, c.y);
                if (float.IsNaN(g) || !(w.Underside > g)) continue;
                var col = new StairKeepOut.Box(c, w.Right, 0.5f, w.Depth * 0.5f, g - Bury, w.Underside,
                    StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
                if (!float.IsNaN(walkHit(col, k, w.Underside))) inWalk.Add(k);
            }
        }
        CheckOwnWall(walls);
        CheckOwnWall(standing);
        if (inWalk.Count == 0) return;
        foreach (int k in inWalk)
        {
            Walk w = walks[k];
            int wi = walls.FindIndex(e => e.w.Equals(w)), si = standing.FindIndex(e => e.w.Equals(w));
            var hung = new List<StructurePiece>();
            if (wi >= 0 && !kit.Cornices && !kit.IsWooden)
            {
                // Stone: its arch and corbels, where they reach the slope at every metre (Choose's own reading past a wall's height);
                // try wall-side first, then opposite side if clear.
                int wallSide = -walls[wi].downhill;
                foreach (int side in new[] { wallSide, -wallSide })
                {
                    int deepest = 0;
                    bool reaches = true;
                    for (int row = 0; row < ArchRowCount(w) && reaches; row++)
                    {
                        int c = ArchCourse(w, ArchRow(row), side, ground);
                        reaches = c >= 0;
                        deepest = Math.Max(deepest, c);
                    }
                    if (!reaches) continue;
                    var cand = new List<StructurePiece>();
                    LayArches(cand, w, new Choice(Style.Arch, side, deepest + 1, 0f), ground);
                    if (cand.Count > 0 && Clear(cand, k)) { hung = cand; break; }
                }
                if (hung.Count == 0) continue;
            }
            else if (si >= 0 && kit.Cornices)
            {
                // Black marble walled where its columns stand free of the slope: its columns, as chosen.
                Choice c = Choose(kit, w, natural);
                if (c.Refused || c.Style != Style.Cornice) continue;
                LayCornices(hung, w, c, walks, ground);
            }
            else continue;
            if (hung.Count == 0 || !Clear(hung, k)) continue;
            laid.AddRange(hung);
            foreach (StructurePiece hp in hung) owners[hp] = k;
            if (wi >= 0) walls.RemoveAt(wi); else standing.RemoveAt(si);
            faces.RemoveAll(f => f.w.Equals(w));
        }
    }

    /// <summary>Whether a wooden kit's piece held by posts (<see cref="Style.Post"/>) has its own column: every floor, and every
    /// <see cref="StairKit.PostEvery"/>th stair counted in whole stairs from the staircase's lowest (StairLayout.StairsDownTo) (the Dvergr wood kit's every
    /// second, as its bridge's bents stand).</summary>
    private static bool Posted(StairKit kit, Walk w, IReadOnlyList<Walk> walks)
    {
        if (!w.Stair || kit.PostEvery <= 1) return true;
        float lowest = float.PositiveInfinity;
        foreach (Walk o in walks) if (o.Stair) lowest = Mathf.Min(lowest, o.Underside);
        return StairLayout.StairsDownTo(w.Underside - lowest) % kit.PostEvery == 0;
    }

    /// <summary>A wooden kit's column (<see cref="StairKit.Post"/>) under a piece's middle, from its underside down to the ground,
    /// the one column a wooden bridge carries its end steps on (BridgeLayout.EmitColumn, to its foot: none where the underside already
    /// meets the ground within the game's support growth), its kit's post and length.</summary>
    private static void LayPost(StairKit kit, List<StructurePiece> laid, Walk w, Func<float, float, float> ground)
    {
        Vector2 middle = w.At(w.Depth / 2f, 0f);
        var column = new List<StructurePiece>();
        BridgeLayout.EmitColumn(column, middle, ground(middle.x, middle.y), w.Underside, w.Heading, 1f, kit.Post!, kit.PostSegment, toFoot: true);
        foreach (StructurePiece post in column) post.Kind = StructurePieceKind.StairSupport;
        laid.AddRange(column);
    }

    /// <summary>
    /// Black marble's vines (<see cref="StairKit.Vines"/>), hung through their one owner (<see cref="Vines"/>) as the Dvergr
    /// viaduct hangs its own: a curtain under a walking piece there at <see cref="Vines.CurtainChance"/> (its roll keyed by the
    /// piece, <see cref="StairWear.RoleVine"/>), whatever holds the piece up. Held by cornices, down the downhill face of one
    /// cornice column (its first, <see cref="CorniceRow"/> 0), a vine on each course's corbel slope (<see cref="Vines.OnCorbel"/>),
    /// each only while its cornice is still laid. Held by a wall (one standing free of the slope walled straight down, a
    /// walled kit's wall), down each open face of the wall at the piece's middle (<paramref name="faces"/>: a wall and the side
    /// its face is on, the face a parameter, every face hung by the same rules and numbers: a piece's own wall's downhill face;
    /// a wide row standing free of the slope, both its outer faces, its outside lane's downhill one and its inside lane's
    /// uphill one; an inside face under a walk hangs none), a vine where each cornice course's would be, 2 m apart from a metre under the
    /// piece (<see cref="Vines.OnFace"/>), each only where it touches a wall block still laid (<see cref="Vines.Touches(StructurePiece, StructurePiece)"/>)
    /// and its leaves' face is under no walk. Ornaments only, hung after the support rule has read the staircase
    /// (<see cref="HoldUp"/>) and never read by it. A vine is hung only with its origin at or over the finished ground
    /// (<see cref="Vines.StairGroundClear"/>; none where it is not known), and with no part of it in the headroom over any
    /// walked surface (<see cref="RoadRockPolicy.ClearanceHeight"/>); its leaves may lie on the ground. A vine grows only where
    /// the game's biome at its own location is one vanilla's vines grow in (<see cref="RoadRules.Vines"/>): a staircase
    /// climbing out of the Mistlands into the Mountains is bare up there. With no biome to read (<paramref name="biomeAt"/>
    /// null), none is hung.
    /// </summary>
    private static void HangVines(StairKit kit, IReadOnlyList<Walk> walks, List<StructurePiece> keep,
        List<(StructurePiece host, StructurePiece vine)> hung, List<(Walk w, int face)> faces, Func<int, int, float> finished,
        Func<float, float, Heightmap.Biome> biomeAt, List<StructurePiece> vines)
    {
        var kept = new HashSet<StructurePiece>(keep);
        foreach (var (host, vine) in hung)
            if (kept.Contains(host)) Hang(vine);
        if (faces.Count == 0) return;
        List<StructurePiece> blocks = keep.FindAll(p => p.Prefab == kit.WallStretcher || p.Prefab == kit.WallHeader);
        foreach (var (w, face) in faces)
        {
            if (!Vines.Curtain(StairWear.Roll(new Vector3(w.Back.x, w.Underside, w.Back.y), StairWear.RoleVine))) continue;
            Vector2 at = w.At(w.Depth / 2f, face * w.Across / 2f), front = at + w.Right * (face * Vines.Front);
            bool under = false;
            foreach (Walk o in walks) under |= Over(o, front);
            if (under) continue;
            float g = BuriedPieces.MeshHeight(at.x, at.y, finished);
            for (int c = 0; Vines.Clears(w.Underside - 1f - 2f * c, g, Vines.StairGroundClear); c++)
            {
                StructurePiece vine = Vines.OnFace(at, w.Underside - 1f - 2f * c, w.Heading - face * 90f);
                if (blocks.Exists(b => Vines.Touches(vine, b))) Hang(vine);
            }
        }

        void Hang(StructurePiece vine)
        {
            float ground = BuriedPieces.MeshHeight(vine.Position.x, vine.Position.z, finished);
            if (!Vines.Clears(vine.Position.y, ground, Vines.StairGroundClear) || !RoadRules.For(biomeAt(vine.Position.x, vine.Position.z)).Vines
                || InHeadroom(kit, walks, vine)) return;
            vines.Add(vine);
        }
    }

    /// <summary>Whether any part of a vine's leaves (<see cref="Vines.Leaves"/>) stands over a walked piece's footprint between its
    /// walking surface and the top of a walker's box over it (<see cref="RockClearances.Top"/>, as over a road). Only the walks the leaves can reach are read:
    /// a walk whose footprint lies farther from the vine than its leaves reach (each of their half-extents added, a bound past
    /// any of their points) and its own half-extents (and <see cref="Over"/>'s slack) holds none of them.</summary>
    private static bool InHeadroom(StairKit kit, IReadOnlyList<Walk> walks, StructurePiece vine)
    {
        var origin = new Vector2(vine.Position.x, vine.Position.z);
        float leaves = Vines.HalfAcross + Mathf.Max(Vines.Below, Vines.Above) + Vines.Front;
        List<Walk>? near = null;
        foreach (Walk w in walks)
        {
            float reach = leaves + (w.Depth + w.Across) / 2f + 0.02f;
            if ((w.At(w.Depth / 2f, 0f) - origin).sqrMagnitude <= reach * reach) (near ??= new List<Walk>()).Add(w);
        }
        if (near == null) return false;
        foreach (Vector3 q in Vines.Leaves(vine))
        {
            var at = new Vector2(q.x, q.z);
            foreach (Walk w in near)
            {
                if (!Over(w, at)) continue;
                float surface = w.Surface(Mathf.Clamp(Vector2.Dot(at - w.Back, w.Dir), 0f, w.Depth), kit);
                if (q.y > surface - 0.01f && q.y < RockClearances.Top(surface)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The laid staircase as the game's support rule holds it (<see cref="Holding"/>), whatever was laid under it, nothing
    /// included: every support piece of <paramref name="supports"/> the rule breaks (<see cref="ViaductSupport.Held.Falls"/>,
    /// the one verdict: under its material's least once the model's over-reading is taken off; the game breaks it, dropping
    /// its stone) left out, again until none is, as the game breaks one after another; each counted (<see cref="Fell"/>).
    /// Then the walking pieces, which are never left out: one the rule breaks (<see cref="ViaductSupport.Held.Falls"/>) is
    /// said in <see cref="Shortfall.Falling"/>, for the kit to hold the staircase otherwise or not lay it
    /// (<see cref="StairKit.Dress"/>); one held under <see cref="DvergrViaduct.HoldMargin"/> times its least is counted
    /// (<see cref="Weak"/>) and said. The search keeps both from happening (<see cref="MostHungCourses"/>); this is what reads
    /// a layout the search did not (an older build's, or a road's cut under a wall or a stair the search could not see).
    /// </summary>
    private static void HoldUp(IReadOnlyList<StructurePiece> walking, List<StructurePiece> supports,
        Func<int, int, float> finished, Shortfall? shortfall)
    {
        var mine = new HashSet<StructurePiece>(supports);
        for (int round = 0; round < 64; round++)
        {
            var all = new List<StructurePiece>(walking);
            all.AddRange(supports);
            var fell = new HashSet<StructurePiece>();
            var weak = new List<StructurePiece>();
            var falling = new List<StructurePiece>();
            foreach (ViaductSupport.Held h in Holding(all, finished))
            {
                if (mine.Contains(h.Piece)) { if (h.Falls) fell.Add(h.Piece); }
                else if (h.Falls) falling.Add(h.Piece);
                else if (h.Share < DvergrViaduct.HoldMargin) weak.Add(h.Piece);
            }
            if (fell.Count > 0)
            {
                foreach (StructurePiece p in fell)
                {
                    DevBuild.Count(ref s_fell);
                    shortfall?.Fell.Add(p.Position);
                }
                supports.RemoveAll(fell.Contains);
                continue;
            }
            foreach (StructurePiece p in falling) shortfall?.Falling.Add(p.Position);
            foreach (StructurePiece p in weak)
            {
                DevBuild.Count(ref s_weak);
                shortfall?.Weak.Add(p.Position);
            }
            return;
        }
    }

    /// <summary>
    /// Prune masonry parapet railing pieces (<see cref="StairKit.RailingKind.Parapet"/>) that the game's support rule
    /// (<see cref="Holding"/>) would break or leave below <see cref="DvergrViaduct.HoldMargin"/> (for example over a deep
    /// cornice-held drop where parapet blocks or courses hang off a stair near the support margin). Iterates to a fixed
    /// point; never removes walking pieces, supports, or adjacent <paramref name="beside"/> structure pieces.
    /// </summary>
    internal static void HoldParapet(IReadOnlyList<StructurePiece> body, List<StructurePiece> railing,
        Func<int, int, float> finished, IReadOnlyList<StructurePiece>? beside = null)
    {
        if (railing.Count == 0) return;
        var mine = new HashSet<StructurePiece>(railing);
        for (int round = 0; round < 64; round++)
        {
            var all = new List<StructurePiece>(body.Count + railing.Count + (beside?.Count ?? 0));
            all.AddRange(body);
            if (beside != null) all.AddRange(beside);
            all.AddRange(railing);
            var weak = new HashSet<StructurePiece>();
            foreach (ViaductSupport.Held h in Holding(all, finished))
                if (mine.Contains(h.Piece) && (h.Falls || h.Share < DvergrViaduct.HoldMargin))
                    weak.Add(h.Piece);
            if (weak.Count == 0) return;
            railing.RemoveAll(weak.Contains);
        }
    }

    private static void LayArches(List<StructurePiece> laid, Walk w, Choice choice, Func<float, float, float> ground, int maxCourse = int.MaxValue)
    {
        float yaw = choice.Side > 0 ? w.Heading : StairLayout.Wrap(w.Heading + 180f); // the arch's tall end (+x) to the wall
        for (int row = 0; row < ArchRowCount(w); row++)
        {
            float along = ArchRow(row);
            int last = ArchCourse(w, along, choice.Side, ground);
            if (last < 0) last = choice.Courses - 1;
            if (last > maxCourse) last = maxCourse;
            for (int c = 0; c <= last; c++)
            {
                Vector2 at = w.At(along, choice.Side * (2f * c + FillerShift(w)));
                laid.Add(Support("stone_wall_2x1", at, w.Underside - 0.5f - c, w.Heading));
                laid.Add(Support("stone_arch", at, w.Underside - 1.5f - c, yaw));
            }
        }
    }

    private static void LayCornices(List<StructurePiece> laid, Walk w, Choice choice, IReadOnlyList<Walk> walks,
        Func<float, float, float> ground, List<(StructurePiece host, StructurePiece vine)>? hung = null)
    {
        // The cornice's lower block is on its local -x: turned so that faces the wall.
        float yaw = choice.Side > 0 ? StairLayout.Wrap(w.Heading + 180f) : w.Heading;
        if (w.Stair) laid.Add(Support("blackmarble_2x1x1", w.At(0.5f, 0f), w.Underside - 0.5f, w.Heading));
        int end = CornerEnd(w, choice.Side, walks);
        if (end != 0)
        {
            // A square turn's outer corner: an outcorner a course, the first centred under the floor. Its block is on its
            // local -x and -z, its 2 m top overhanging +x and +z: turned so those face the open downhill side and the open
            // end (in game: blackmarble_outcorner at -9322.984,104.275,-789.888 turned 292.5, under a floor turned 292.5).
            // Each course below steps a metre in on both faces, into the slope and back from the open end, so its top's outer
            // edges stand flush under the block of the one above, as a straight column's do on its one face (in game, a
            // staircase at 1576,-6160 stepped into the slope only, its lower outcorner half a block or so too far
            // out, not lined up with the bottom of the one above it). It goes down to its own block in the ground, the
            // courses Choose priced where none within the support ceiling is.
            Vector2 outward = w.Right * -choice.Side + w.Dir * end;
            float cornerYaw = Mathf.Atan2(outward.x, outward.y) * Mathf.Rad2Deg - 45f;
            int last = CornerCourse(w, choice.Side, end, ground);
            if (last < 0) last = choice.Courses - 1;
            for (int c = 0; c <= last; c++)
                laid.Add(Support(OutCorner, CornerAt(w, choice.Side, end, c), w.Underside - 1f - 2f * c, cornerYaw));
            return;
        }
        // The viaduct's curtains: one column of a piece, there at its chance (HangVines).
        bool curtain = hung != null && Vines.Curtain(StairWear.Roll(new Vector3(w.Back.x, w.Underside, w.Back.y), StairWear.RoleVine));
        for (int row = 0; row < CorniceRowCount(w); row++)
        {
            var (along, top) = CorniceRow(w, row);
            int last = CorniceCourse(w, along, top, choice.Side, ground);
            if (last < 0) last = choice.Courses - 1;
            for (int c = 0; c <= last; c++)
            {
                StructurePiece cornice = Support(Cornice, w.At(along, choice.Side * (c + FillerShift(w))), top - 1f - 2f * c, yaw);
                laid.Add(cornice);
                if (curtain && row == 0) hung!.Add((cornice, Vines.OnCorbel(cornice)));
            }
        }
    }

    /// <summary>
    /// Whether black marble's cornice columns under <paramref name="w"/> (<see cref="CorniceRow"/>, stepping a metre into the slope
    /// on its <paramref name="side"/> a course) would stand free of it: each column's courses meet the ground only at its foot, the
    /// course sunk in it (<see cref="CorniceCourse"/>, a course or more down) and the one over it (on level ground its foot
    /// touches beside its block), none higher touching the slope as it steps in (<see cref="HungCourses"/>, the one contact read,
    /// read across the slope only: the ground rising along the flight past the piece's ends is no bank it backs onto). Such a column, stepping out over the ground under it, reaches out both
    /// ways for nothing (as by a 13 m flight off a 24 m viaduct at 5888,78,-3721): a straight column holds it
    /// instead (walled straight down: <see cref="WallReaches"/>). One whose courses back onto the slope, or that ends on its first course, keeps
    /// its cornices.
    /// <para>A turn's floor (a walked floor over its middle on another heading: a small turn's two floors, one on each walk's
    /// heading) is read on both headings and stands free only where it does on both (at
    /// 9497,-322, read on its own heading only, the slope off its side would read as clear, and a side a cornice fits be walled).</para>
    /// </summary>
    internal static bool StandsFree(Walk w, int side, IReadOnlyList<Walk> walks, Func<float, float, float> ground)
    {
        if (!StandsFreeOn(w, side, ground)) return false;
        if (w.Stair) return true;
        Vector2 middle = w.At(w.Depth / 2f, 0f);
        foreach (Walk o in walks)
            if (!o.Stair && FloatBits.Abs(Mathf.DeltaAngle(o.Heading, w.Heading)) > 0.01f
                && FloatBits.Abs(o.Underside - w.Underside) <= 0.01f && Over(o, middle)
                && !StandsFreeOn(new Walk(middle - o.Dir * (w.Depth / 2f), o.Heading, w.Depth, w.Across, w.Underside, false, w.Thickness), side, ground))
                return false;
        return true;
    }

    /// <summary><see cref="StandsFree"/> on <paramref name="w"/>'s own heading.</summary>
    internal static bool StandsFreeOn(Walk w, int side, Func<float, float, float> ground)
    {
        for (int row = 0; row < CorniceRowCount(w); row++)
        {
            var (along, top) = CorniceRow(w, row);
            int last = CorniceCourse(w, along, top, side, ground);
            int hung = HungCourses(w, along, top, side, ground, across: true);
            if (last < 1 || hung < 1 || hung < last - 1) return false;
        }
        return true;
    }

    /// <summary>Whether a turn's piece sits on a wide row that kept its cornices (a lane not walled straight down in
    /// <paramref name="straight"/>): a turn's outer floor over that row's floor, or a turn's wedge (fillers between two rows of
    /// stairs, a small turn without a floor) adjoining that row's lane at either of its ends (<see cref="EndAdjoined"/>'s
    /// reads). It keeps its cornices too, never sticking a lone straight wall between corniced rows (such as a
    /// 22.5 degree turn's wedge between two corniced stair rows, Mistlands at 4228,-4958 on the test world, which would
    /// otherwise be walled 12 courses down beside their cornices).</summary>
    private static bool OverCornicedRow(Walk w, IReadOnlyList<Walk> walks,
        Dictionary<int, (bool outside, int side)> lane, Dictionary<int, int> straight)
    {
        if (w.Stair) return false;
        Vector2 middle = w.At(w.Depth / 2f, 0f);
        Vector2 nearL = w.At(-0.25f, -w.Across / 4f), nearR = w.At(-0.25f, w.Across / 4f);
        Vector2 farL = w.At(w.Depth + 0.25f, -w.Across / 4f), farR = w.At(w.Depth + 0.25f, w.Across / 4f);
        for (int j = 0; j < walks.Count; j++)
        {
            if (!lane.ContainsKey(j) || straight.ContainsKey(j)) continue;
            Walk o = walks[j];
            if (!o.Stair && FloatBits.Abs(Mathf.DeltaAngle(o.Heading, w.Heading)) > 0.01f
                && FloatBits.Abs(o.Underside - w.Underside) <= 0.01f && Over(o, middle))
                return true;
            if (FloatBits.Abs(o.Underside - w.Underside) <= StairLayout.PieceRise + 0.01f
                && (Over(o, nearL) || Over(o, nearR) || Over(o, farL) || Over(o, farR)))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a wide row's (<paramref name="row"/>, <see cref="StairLanes"/>) outside lane <paramref name="w"/> has a cornice
    /// course that reaches past the row's own uphill edge into OPEN AIR (ground below the cornice's top past <c>edge</c>, so the
    /// back of the cornice would stick out past the inside wall). Courses that step past the uphill edge into solid
    /// hillside/cliff (ground at or above the cornice top) are buried in the cliff and never trigger a flat plumb wall.
    /// A row one lane wide has no inside wall: none.
    /// </summary>
    private static bool PastItsRow(Walk w, int side, List<int> row, IReadOnlyList<Walk> walks, Func<float, float, float> ground)
    {
        if (row.Count < 2) return false;
        Walk joined = StairLanes.Joined(walks, row);
        float edge = side * Vector2.Dot(joined.Back - w.Back, w.Right) + joined.Across / 2f;
        bool allPast = true;
        for (int r = 0; r < CorniceRowCount(w); r++)
        {
            var (along, top) = CorniceRow(w, r);
            int last = CorniceCourse(w, along, top, side, ground);
            if (last < 0 || last + FillerShift(w) < edge - 0.01f) { allPast = false; continue; }
            for (int c = 0; c <= last; c++)
            {
                if (c + FillerShift(w) < edge - 0.01f) continue;
                float courseTop = top - 2f * c;
                for (int e = -1; e <= 1; e += 2)
                    for (int k = 0; k <= 1; k++)
                    {
                        Vector2 p = w.At(along + e * 0.45f, side * (c + FillerShift(w) + k * 0.95f + 0.025f));
                        if (ground(p.x, p.y) < courseTop - 0.05f) return true;
                    }
            }
        }
        return allPast && InsideGap(joined, side, ground) > WallHeight;
    }

    /// <summary>
    /// Whether <see cref="LayArches"/> on <paramref name="w"/> toward <paramref name="side"/> would lay any
    /// corbel course (<c>c &gt;= 1</c>) whose flat <c>stone_wall_2x1</c> top stands exposed to open air (neither covered from
    /// above by an overlying walking piece of the staircase nor buried in the finished ground). On steep exterior cliff walls,
    /// an outside lane's <c>c = 1</c> corbel sits covered under the inside lane and deeper courses enter the cliff slope; on
    /// the inside of a curling switchback turn, corbel courses jut ~2 m out into the open turn well with exposed flat tops.
    /// </summary>
    internal static bool ArchTopsExposed(Walk w, int side, IReadOnlyList<Walk> walks, Func<float, float, float> ground)
    {
        for (int row = 0; row < ArchRowCount(w); row++)
        {
            float along = ArchRow(row);
            int last = ArchCourse(w, along, side, ground);
            if (last < 1) continue;
            for (int c = 1; c <= last; c++)
            {
                float top = w.Underside - c;
                float across = side * (2f * c + FillerShift(w));
                // Check the corbel block's centre (1 m out) and outer half (1.5 m out): on a steep exterior cliff face
                // the slope rises above top by the block's centre, whereas a corbel jutting into an open turn well stands
                // exposed across its centre and outer half.
                for (int s = 0; s <= 1; s++)
                {
                    Vector2 p = w.At(along, across + side * (s * 0.5f));
                    if (ground(p.x, p.y) >= top - 0.05f) continue;
                    bool covered = false;
                    for (int i = 0; i < walks.Count; i++)
                    {
                        Walk o = walks[i];
                        if (o.Underside >= top - 0.01f && o.Underside <= w.Underside + 2.01f && Over(o, p))
                        { covered = true; break; }
                    }
                    if (!covered) return true;
                }
            }
        }
        return false;
    }

    /// <summary>Whether a plumb straight wall under <paramref name="w"/> flush with <paramref name="downhill"/> would stand
    /// in any lower walking box (own staircase, another staircase, or a road via <paramref name="walkHit"/>).</summary>
    private static bool WallHitsWalk(Walk w, int downhill, int self, Func<int, int, float> finished, WalkHitProbe? walkHit)
    {
        if (walkHit == null) return false;
        float shift = downhill * ((w.Across - 1f) * 0.5f);
        Vector2 c = w.At(w.Depth * 0.5f, shift);
        float g = BuriedPieces.MeshHeight(c.x, c.y, finished);
        if (float.IsNaN(g) || !(w.Underside > g)) return false;
        var wallBox = new StairKeepOut.Box(c, w.Right, 0.5f, w.Depth * 0.5f, g - Bury, w.Underside,
            StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
        return !float.IsNaN(walkHit(wallBox, self, w.Underside));
    }

    /// <summary>Whether keeping cornices (and, for a wide row, inside walls resting on the cornice columns) clears all lower
    /// walks/roads probed by <paramref name="walkHit"/> (never replace cornices with a plumb wall that blocks a
    /// lower walk/road when cornices clear over it).</summary>
    private static bool CornicesClearWalk(Walk outsideWalk, int outsideIdx, int side, List<int>? row, IReadOnlyList<Walk> walks,
        Func<float, float, float> ground, Func<int, int, float> finished, WalkHitProbe walkHit)
    {
        var preview = new List<StructurePiece>();
        LayCornices(preview, outsideWalk, new Choice(Style.Cornice, side, CorniceCourses, 0f), walks, ground);
        foreach (StructurePiece p in preview)
            if (!float.IsNaN(walkHit(StairKeepOut.BodyOf(p), outsideIdx, outsideWalk.Underside)))
                return false;
        if (row == null) return true;
        List<StructurePiece> columns = preview.FindAll(p => p.Prefab == Cornice || p.Prefab == OutCorner);
        foreach (int i in row)
        {
            if (i == outsideIdx) continue;
            Walk w = walks[i];
            float shift = side * ((w.Across - 1f) * 0.5f);
            Vector2 c = w.At(w.Depth * 0.5f, shift);
            float g = BuriedPieces.MeshHeight(c.x, c.y, finished);
            float colTop = InsideColumnFloor(columns, w, side);
            float bottom = !float.IsNaN(colTop) ? (float.IsNaN(g) ? colTop : Mathf.Max(g - Bury, colTop)) : (float.IsNaN(g) ? float.NaN : g - Bury);
            if (float.IsNaN(bottom) || !(w.Underside > bottom)) continue;
            var wallBox = new StairKeepOut.Box(c, w.Right, 0.5f, w.Depth * 0.5f, bottom, w.Underside,
                StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
            if (!float.IsNaN(walkHit(wallBox, i, w.Underside))) return false;
        }
        return true;
    }

    /// <summary>The lowest <see cref="ColumnTopUnder"/> across every 1 m cell along an inside lane's wall (NaN if any cell
    /// has no cornice column underneath it, meaning the wall continues to the ground there).</summary>
    private static float InsideColumnFloor(IReadOnlyList<StructurePiece> columns, Walk lane, int side)
    {
        float shift = side * ((lane.Across - 1f) * 0.5f);
        int count = ArchRowCount(lane);
        if (count == 0) return float.NaN;
        float lowest = float.PositiveInfinity;
        for (int r = 0; r < count; r++)
        {
            float colTop = ColumnTopUnder(columns, lane.At(ArchRow(r), shift), lane.Underside);
            if (float.IsNaN(colTop)) return float.NaN;
            if (colTop < lowest) lowest = colTop;
        }
        return float.IsPositiveInfinity(lowest) ? float.NaN : lowest;
    }

    /// <summary>
    /// Whether the wall <see cref="LayWalls"/> would lay under <paramref name="w"/>'s <paramref name="downhill"/> half, and across a
    /// floor's open ends (<see cref="WallLine"/>: 1 m courses of the kit's blocks in running bond, as stone's), reaches the finished
    /// ground within <paramref name="most"/> courses at every cell: where it does, a black marble piece standing free of
    /// the slope (<see cref="StandsFree"/>) or a stone piece with exposed corbel tops (<see cref="ArchTopsExposed"/>) is walled
    /// straight down to it; deeper, or where the ground under a cell is not known, it keeps its cornices or arches. Read only: nothing is counted.
    /// </summary>
    private static bool WallReaches(Walk w, int downhill, IReadOnlyList<Walk> walks, Func<int, int, float> finished, int most = MostStraightCourses)
    {
        var one = new List<(Walk w, int downhill)> { (w, downhill) };
        var lines = new List<WallLine> { WallLine.Along(one) };
        lines.AddRange(EndWalls(one, walks));
        foreach (WallLine line in lines)
            for (int i = 0; i < line.Tops.Count; i++)
            {
                var (_, known, stopped) = line.CellCourses(i, finished, null, most);
                if (!known || stopped) return false;
            }
        return true;
    }

    /// <summary>
    /// Most courses a black marble piece standing free of the slope (<see cref="StandsFree"/>) is walled down
    /// (<see cref="WallReaches"/>): by the game's support rule (<see cref="SupportGraph"/>, <see cref="SupportGraph.Marble"/>
    /// losing 1/8 a metre straight up) a stair on such a wall of blackmarble_2x1x1 and blackmarble_1x1 holds at
    /// <see cref="DvergrViaduct.HoldMargin"/> times marble's least up to this many (StairStraightColumnTests: on level ground the
    /// stair reads 1.26 on 15 courses, 1.07 on 16, the wall under its downhill half only). Deeper, the piece keeps its cornice
    /// columns, which the search priced.
    /// </summary>
    public const int MostStraightCourses = 15;

    /// <summary>
    /// Most courses a stone piece whose arch corbels would expose flat tops in open air
    /// (<see cref="ArchTopsExposed"/>) is walled straight down (<see cref="WallReaches"/>): by the game's support rule
    /// (<see cref="SupportGraph"/>, <see cref="SupportGraph.Stone"/>) a 4 m row's inside lane walled straight down holds both
    /// itself and the outside lane's two-course arch resting on that wall at <see cref="DvergrViaduct.HoldMargin"/> times
    /// stone's least up to this many courses. Deeper, the piece keeps its arches, which the search priced.
    /// </summary>
    public const int MostStoneStraightCourses = 10;

    /// <summary>Black marble's corner cornice: a 2 x 2 top over a 1 m block in one quarter, 2 m tall (the rip: its top
    /// snap points at the four corners of a 2 m square, its bottom ones round the 1 m square on its local -x, -z).</summary>
    private const string OutCorner = "blackmarble_outcorner";
    /// <summary>Black marble's straight cornice: a 2 m top across over a 1 m block on its local -x, a metre along.</summary>
    private const string Cornice = "blackmarble_out_1";

    /// <summary>The middle of a corner floor's <paramref name="course"/>th outcorner: under the floor's middle, then a metre
    /// toward the wall side and a metre back from the open <paramref name="end"/> a course (<see cref="CornerEnd"/>).</summary>
    private static Vector2 CornerAt(Walk w, int side, int end, int course) => w.At(w.Depth / 2f - end * course, side * course);

    /// <summary>The first course of a corner floor's outcorners (<see cref="CornerAt"/>) whose block, the metre square
    /// quarter toward the wall side and away from the open end, is wholly in the ground, or -1 past the support ceiling.
    /// </summary>
    private static int CornerCourse(Walk w, int side, int end, Func<float, float, float> ground)
    {
        for (int c = 0; c < CorniceCourses; c++)
        {
            float blockTop = w.Underside - 2f - 2f * c, along = w.Depth / 2f - end * c, across = side * c;
            bool sunk = true;
            for (int a = 0; a <= 1 && sunk; a++)
                for (int k = 0; k <= 1; k++)
                {
                    Vector2 p = w.At(along - end * (a * 0.95f + 0.025f), across + side * (k * 0.95f + 0.025f));
                    if (ground(p.x, p.y) < blockTop) { sunk = false; break; }
                }
            if (sunk) return c;
        }
        return -1;
    }

    /// <summary>
    /// Whether a straight cornice lies wholly in an outcorner of the same course: its top in the outcorner's 2 x 2 top and
    /// its block in the outcorner's block. A corner's column, stepping back from its open end, stands a course down where
    /// the cornices of the piece behind it stand; laid twice, their faces would flicker.
    /// </summary>
    private static bool InOutcorner(StructurePiece cornice, IReadOnlyList<StructurePiece> outcorners)
    {
        Vector2 at = new Vector2(cornice.Position.x, cornice.Position.z);
        Vector2 cx = StairLayout.Right(cornice.YawDegrees), cz = StairLayout.Forward(cornice.YawDegrees);
        foreach (StructurePiece o in outcorners)
        {
            if (FloatBits.Abs(o.Position.y - cornice.Position.y) > 0.01f) continue;
            Vector2 oat = new Vector2(o.Position.x, o.Position.z), ox = StairLayout.Right(o.YawDegrees), oz = StairLayout.Forward(o.YawDegrees);
            // A corner of the cornice (its local x, z) within the outcorner's -1..most on both its local axes: 1 its top, 0
            // its block.
            bool Within(float x, float z, float most)
            {
                Vector2 d = at + cx * x + cz * z - oat;
                float lx = Vector2.Dot(d, ox), lz = Vector2.Dot(d, oz);
                return lx >= -1.02f && lx <= most + 0.02f && lz >= -1.02f && lz <= most + 0.02f;
            }
            bool top = true, block = true;
            for (int j = -1; j <= 1; j += 2)
            {
                top &= Within(-1f, 0.5f * j, 1f) && Within(1f, 0.5f * j, 1f);
                block &= Within(-1f, 0.5f * j, 0f) && Within(0f, 0.5f * j, 0f);
            }
            if (top && block) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a black marble 2 x 2 floor is a square turn's outer corner, and which end: +1 its far end, -1 its near end,
    /// where the way comes on at one end and goes off at its wall side (a walked piece adjoins each), and its other end and
    /// its downhill side are open; 0 for any other piece. A turn whose outer corner is on the wall side is held as a straight
    /// piece: the piece on its downhill side holds it. A square turn laid by hand: the stair arrives at the corner floor's
    /// near end, the switchback's other floor beside it on the wall side, its far end and downhill side open.
    /// </summary>
    private static int CornerEnd(Walk w, int side, IReadOnlyList<Walk> walks)
    {
        if (!IsFloor(w)) return 0;
        float past = 0.25f, half = w.Across / 2f;
        bool Side(int s) => Adjoined(w, walks, w.At(w.Depth / 4f, s * (half + past)), w.At(w.Depth * 3f / 4f, s * (half + past)));
        if (Side(-side) || !Side(side)) return 0;
        bool far = EndAdjoined(w, walks, 1), near = EndAdjoined(w, walks, -1);
        return far == near ? 0 : far ? -1 : 1;
    }

    /// <summary>A 2 x 2 floor (a landing, a rest, a turn's wedge), not a stair or a narrower filler.</summary>
    private static bool IsFloor(Walk w) => !w.Stair && w.Across >= StairLayout.PieceRun && w.Depth >= StairLayout.PieceRun;

    /// <summary>Whether a walked piece adjoins a piece's far (<paramref name="end"/> +1) or near (-1) end.</summary>
    private static bool EndAdjoined(Walk w, IReadOnlyList<Walk> walks, int end)
    {
        float along = end > 0 ? w.Depth + 0.25f : -0.25f;
        return Adjoined(w, walks, w.At(along, -w.Across / 4f), w.At(along, w.Across / 4f));
    }

    /// <summary>Whether either point lies on a walked piece next to <paramref name="w"/>: one whose underside is within a
    /// rise of its own (a stair arriving, one leaving from its walking surface, a floor or filler level with it).</summary>
    private static bool Adjoined(Walk w, IReadOnlyList<Walk> walks, Vector2 a, Vector2 b)
    {
        foreach (Walk o in walks)
            if (FloatBits.Abs(o.Underside - w.Underside) <= StairLayout.PieceRise + 0.01f && (Over(o, a) || Over(o, b))) return true;
        return false;
    }

    /// <summary>Walled pieces in straight runs: one heading, the same downhill side, each starting where the last ended.</summary>
    private static List<List<(Walk w, int downhill)>> StraightRuns(List<(Walk w, int downhill)> walls)
    {
        var runs = new List<List<(Walk w, int downhill)>>();
        var used = new bool[walls.Count];
        for (int i = 0; i < walls.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var run = new List<(Walk w, int downhill)> { walls[i] };
            for (bool grew = true; grew;)
            {
                grew = false;
                for (int j = 0; j < walls.Count; j++)
                {
                    if (used[j] || walls[j].downhill != walls[i].downhill || !SameLine(run[0].w, walls[j].w)) continue;
                    if (Vector2.Distance(run[run.Count - 1].w.At(run[run.Count - 1].w.Depth, 0f), walls[j].w.Back) < 0.05f) run.Add(walls[j]);
                    else if (Vector2.Distance(walls[j].w.At(walls[j].w.Depth, 0f), run[0].w.Back) < 0.05f) run.Insert(0, walls[j]);
                    else continue;
                    used[j] = true; grew = true;
                }
            }
            runs.Add(run);
        }
        return runs;
    }

    private static bool SameLine(Walk a, Walk b) =>
        FloatBits.Abs(StairLayout.Wrap(a.Heading - b.Heading + 180f) - 180f) < 0.5f && FloatBits.Abs(a.Across - b.Across) < 0.01f;

    /// <summary>
    /// The walls (one owner): one flush with the downhill edge of each straight run, under its downhill half or the whole of
    /// a 1 x 1 filler (<see cref="FillerShift"/>), and one across each walled floor's open end (a
    /// landing's end, a square turn's wedge), under both its halves, side by side floors' ends one wall. Each is a line of
    /// metre cells, each from the underside of the piece over it down in 1 m courses until the lowest is sunk
    /// <see cref="Bury"/> into the finished ground at every corner, never a course wholly under it; each course laid in 2x1
    /// stretchers along the line, staggered a metre course to course, a 1x1 where a stretcher does not fit.
    /// <para>Where a wall across an end meets a run's wall (their shared cell, the corner) the courses interlock: on a course
    /// where the run's stretcher runs through the corner the end wall starts past it; on one where the run would close at
    /// the corner with a 1x1, the end wall takes the corner with a 2x1 turned along it, and the run's course stops short.
    /// From there the end wall lays its stretchers on along the end, and any other run's corner a stretcher of it covers,
    /// that run leaves. Without it a 90 degree wall corner (the switchback at -1902,6630)
    /// misses blocks.</para>
    /// <para>Where two runs meet at an angled bend, each is carried on to, or cut back to, where their faces meet (<see cref="Bends"/>).</para>
    /// <para>All of a staircase's walls in one call (<paramref name="groups"/>: each kind with what its cells rest on, whether
    /// its floors' ends are walled across and its most courses), so runs of different kinds meet at their bends.</para>
    /// </summary>
    private static void LayWalls(StairKit kit, List<StructurePiece> laid, List<WallGroup> groups, IReadOnlyList<Walk> walks,
        Func<int, int, float> finished, Shortfall? shortfall, float width, bool count = true) =>
        LayWalls(kit, laid, groups, walks, finished, shortfall, width, count, null, null, out _);

    private static void LayWalls(StairKit kit, List<StructurePiece> laid, List<WallGroup> groups, IReadOnlyList<Walk> walks,
        Func<int, int, float> finished, Shortfall? shortfall, float width, bool count, WalkHitProbe? walkHit,
        HashSet<int>? rejectedGaps, out List<BridgedGap>? gaps)
    {
        gaps = null;
        var runs = new List<WallLine>();
        var ends = new List<WallLine>();
        var of = new Dictionary<WallLine, WallGroup>();
        foreach (WallGroup g in groups)
        {
            foreach (List<(Walk w, int downhill)> run in StraightRuns(g.Walls)) { var line = WallLine.Along(run); runs.Add(line); of[line] = g; }
            if (g.EndWalls) foreach (WallLine end in EndWalls(g.Walls, walks)) { ends.Add(end); of[end] = g; }
        }
        Bends(runs, walks, width);
        var lines = new List<WallLine>(runs);
        lines.AddRange(ends);
        bool canBridge = walkHit != null && kit.ArchSpanPrefab != null;
        foreach (WallLine line in lines) line.Course(finished, canBridge ? null : shortfall, of[line].Rests, of[line].Most, count && !canBridge);
        List<StructurePiece>? archSpans = null;
        if (canBridge)
        {
            gaps = BridgeWalkGaps(kit, runs, ends, walks, finished, walkHit!, rejectedGaps, out archSpans);
            if (count)
                foreach (WallLine line in lines)
                    for (int i = 0; i < line.Tops.Count; i++)
                    {
                        if (line.Left.Contains(i)) continue;
                        var (bottom, _, stopped) = line.CellCourses(i, finished, of[line].Rests, of[line].Most);
                        if (!stopped) continue;
                        DevBuild.Count(ref s_shortWalls);
                        Vector2 cell = line.Cell(i);
                        shortfall?.ShortWalls.Add(new Vector3(cell.x, line.Tops[i] - bottom - 1f, cell.y));
                    }
        }
        // Each end wall's cells that are a run's too: the corners.
        var corners = new Dictionary<(WallLine, int), (WallLine run, int cell)>();
        foreach (WallLine end in ends)
            for (int i = 0; i < end.Tops.Count; i++)
                foreach (WallLine run in runs)
                    for (int j = 0; j < run.Tops.Count; j++)
                        if (Vector2.Distance(end.Cell(i), run.Cell(j)) < 0.05f && FloatBits.Abs(end.Tops[i] - run.Tops[j]) < 0.01f)
                            corners[(end, i)] = (run, j);
        // Course by course at world heights, so the walls meeting at a corner are laid together.
        var courseTops = new List<float>();
        foreach (WallLine line in lines)
            for (float top = line.Highest; top > line.Lowest + 0.01f; top -= 1f)
                if (!courseTops.Exists(t => FloatBits.Abs(t - top) < 0.01f)) courseTops.Add(top);
        courseTops.Sort((a, b) => b.CompareTo(a));
        var blocks = new Dictionary<WallLine, List<StructurePiece>>();
        foreach (WallLine line in lines) blocks[line] = new List<StructurePiece>();
        foreach (float courseTop in courseTops)
        {
            // The corners each run leaves to an end wall this course.
            var taken = new Dictionary<WallLine, HashSet<int>>();
            foreach (WallLine run in runs) taken[run] = new HashSet<int>();
            bool Runs((WallLine run, int cell) c) => c.run.OnCourse(courseTop) && c.run.InCourse(c.cell, courseTop);
            bool RunsThrough((WallLine run, int cell) c) =>
                Runs(c) && Bond(c.run, courseTop, taken[c.run]).Exists(b => b.cells == 2 && (b.i == c.cell || b.i + 1 == c.cell));
            foreach (WallLine end in ends)
            {
                if (!end.OnCourse(courseTop)) continue;
                for (int i = 0; i < end.Tops.Count;)
                {
                    if (!end.InCourse(i, courseTop)) { i++; continue; }
                    bool corner = corners.TryGetValue((end, i), out var here);
                    if (corner && RunsThrough(here)) { i++; continue; }
                    if (i + 1 < end.Tops.Count && end.InCourse(i + 1, courseTop))
                    {
                        blocks[end].Add(end.Block(i, 2, courseTop, kit));
                        if (corner) taken[here.run].Add(here.cell);
                        if (corners.TryGetValue((end, i + 1), out var next)) taken[next.run].Add(next.cell);
                        i += 2;
                        continue;
                    }
                    if (!corner || !Runs(here)) blocks[end].Add(end.Block(i, 1, courseTop, kit)); // a corner's lone cell is the run's own
                    i++;
                }
            }
            foreach (WallLine run in runs)
                if (run.OnCourse(courseTop))
                    foreach (var (i, cells) in Bond(run, courseTop, taken[run])) blocks[run].Add(run.Block(i, cells, courseTop, kit));
        }
        foreach (WallLine line in lines) laid.AddRange(blocks[line]);
        if (archSpans != null) laid.AddRange(archSpans);
    }

    /// <summary>Open arch-overpass gaps in walled runs (and matching floor end-walls) where vertical wall
    /// cells would drop through a lower walk or road, flanking each gap with solid piers/banks and spanning it with opposing
    /// <see cref="StairKit.ArchSpanPrefab"/> pieces (up to <see cref="ArchSpanMaxGap"/> m clear opening, every arch piece clear of
    /// <see cref="BridgeStructures.PassUnderTop"/>).</summary>
    private static List<BridgedGap>? BridgeWalkGaps(StairKit kit, List<WallLine> runs, List<WallLine> ends, IReadOnlyList<Walk> walks,
        Func<int, int, float> finished, WalkHitProbe walkHit, HashSet<int>? rejectedGaps, out List<StructurePiece>? archSpans)
    {
        archSpans = null;
        List<BridgedGap>? gaps = null;
        int nextGapId = 0;
        float archH = kit.ArchSpanHeight;

        int CellOwner(WallLine line, int i)
        {
            var col = new StairKeepOut.Box(line.Cell(i), line.Dir, 0.5f, 0.5f, line.Tops[i] - 1f, line.Tops[i],
                StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
            return WalkUnder(col, walks);
        }

        // Precompute blocked cells for every run so adjacent-pier queries know which other wall cells are clear.
        var runBlocked = new Dictionary<WallLine, bool[]>(runs.Count);
        var runHitTop = new Dictionary<WallLine, float[]>(runs.Count);
        var runOwners = new Dictionary<WallLine, int[]>(runs.Count);
        bool anyBlocked = false;
        foreach (WallLine run in runs)
        {
            int n = run.Tops.Count;
            var blocked = new bool[n];
            var hitTop = new float[n];
            var cellOwners = new int[n];
            for (int i = 0; i < n; i++)
            {
                hitTop[i] = float.NaN;
                cellOwners[i] = -1;
                if (run.Left.Contains(i) || run.Bottom[i] < 0) continue;
                int owner = CellOwner(run, i);
                cellOwners[i] = owner;
                var col = new StairKeepOut.Box(run.Cell(i), run.Dir, 0.5f, 0.5f, run.Tops[i] - run.Bottom[i] - 1f, run.Tops[i],
                    StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
                float hit = walkHit(col, owner, run.Tops[i]);
                if (!float.IsNaN(hit)) { blocked[i] = true; hitTop[i] = hit; anyBlocked = true; }
            }
            runBlocked[run] = blocked;
            runHitTop[run] = hitTop;
            runOwners[run] = cellOwners;
        }
        var endBlocked = new Dictionary<WallLine, bool[]>(ends.Count);
        var endHitTop = new Dictionary<WallLine, float[]>(ends.Count);
        var endOwners = new Dictionary<WallLine, int[]>(ends.Count);
        foreach (WallLine end in ends)
        {
            int n = end.Tops.Count;
            var blocked = new bool[n];
            var hitTop = new float[n];
            var cellOwners = new int[n];
            for (int i = 0; i < n; i++)
            {
                hitTop[i] = float.NaN;
                cellOwners[i] = -1;
                if (end.Left.Contains(i) || end.Bottom[i] < 0) continue;
                int owner = CellOwner(end, i);
                cellOwners[i] = owner;
                var col = new StairKeepOut.Box(end.Cell(i), end.Dir, 0.5f, 0.5f, end.Tops[i] - end.Bottom[i] - 1f, end.Tops[i],
                    StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
                float hit = walkHit(col, owner, end.Tops[i]);
                if (!float.IsNaN(hit)) { blocked[i] = true; hitTop[i] = hit; anyBlocked = true; }
            }
            endBlocked[end] = blocked;
            endHitTop[end] = hitTop;
            endOwners[end] = cellOwners;
        }
        if (!anyBlocked) return null;

        bool IsGroundedBank(Vector2 at, Vector2 dir, float topY, int owner)
        {
            float g = BuriedPieces.MeshHeight(at.x, at.y, finished);
            if (float.IsNaN(g) || g < topY - archH - SupportGraph.Reach) return false;
            var probe = new StairKeepOut.Box(at, dir, 0.5f, 0.5f, topY - archH, topY,
                StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
            return float.IsNaN(walkHit(probe, owner, topY));
        }

        bool HasAdjacentClearPier(WallLine self, Vector2 at, float topY)
        {
            foreach (WallLine other in runs)
            {
                if (ReferenceEquals(other, self)) continue;
                bool[] ob = runBlocked[other];
                for (int j = 0; j < other.Tops.Count; j++)
                    if (!ob[j] && !other.Left.Contains(j) && other.Bottom[j] >= 0
                        && FloatBits.Abs(other.Tops[j] - topY) <= StairLayout.PieceRise + 0.01f
                        && Vector2.Distance(other.Cell(j), at) <= 1.25f)
                        return true;
            }
            return false;
        }

        bool IsAdjoinedTurnPiece(int walkIdx)
        {
            if (walkIdx < 0 || walkIdx >= walks.Count) return false;
            Walk w = walks[walkIdx];
            int touching = 0;
            if (EndAdjoined(w, walks, 1)) touching++;
            if (EndAdjoined(w, walks, -1)) touching++;
            float half = w.Across * 0.5f;
            if (Adjoined(w, walks, w.At(w.Depth * 0.25f, half + 0.25f), w.At(w.Depth * 0.75f, half + 0.25f))) touching++;
            if (Adjoined(w, walks, w.At(w.Depth * 0.25f, -half - 0.25f), w.At(w.Depth * 0.75f, -half - 0.25f))) touching++;
            return touching >= 2;
        }

        foreach (WallLine run in runs)
        {
            int n = run.Tops.Count;
            bool[] blocked = runBlocked[run];
            float[] hitTop = runHitTop[run];
            int[] cellOwners = runOwners[run];

            bool IsClearPierCell(int idx) => idx >= 0 && idx < n && !run.Left.Contains(idx) && run.Bottom[idx] >= 0 && !blocked[idx];
            bool HasNearSupport(int g0) =>
                (g0 > 0 && IsClearPierCell(g0 - 1))
                || (g0 == 0 && (IsGroundedBank(run.At(-0.5f), run.Dir, run.Tops[0], cellOwners[0])
                    || HasAdjacentClearPier(run, run.At(-0.5f), run.Tops[0])));
            bool HasFarSupport(int g1) =>
                (g1 + 1 < n && IsClearPierCell(g1 + 1))
                || (g1 + 1 == n && (IsGroundedBank(run.At(n + 0.5f), run.Dir, run.Tops[n - 1], cellOwners[n - 1])
                    || HasAdjacentClearPier(run, run.At(n + 0.5f), run.Tops[n - 1])));
            bool SameTop(int a, int b) => FloatBits.Abs(run.Tops[a] - run.Tops[b]) < 0.01f;

            for (int i = 0; i < n;)
            {
                if (!blocked[i]) { i++; continue; }
                int g0 = i;
                while (i + 1 < n && blocked[i + 1]) i++;
                int g1 = i;
                i++;

                int gapId = nextGapId++;
                if (rejectedGaps != null && rejectedGaps.Contains(gapId)) continue;

                // Widen 1 m -> 2 m or 3 m -> 4 m where a same-height adjacent cell leaves a solid pier outside, so opposing
                // 2 m arches meet symmetrically; also avoid splitting a 2 m stair step across a gap edge.
                int len = g1 - g0 + 1;
                if (len == 1 || len == 3)
                {
                    if (g0 > 0 && IsClearPierCell(g0 - 1) && SameTop(g0 - 1, g0) && HasNearSupport(g0 - 1)) g0--;
                    else if (g1 + 1 < n && IsClearPierCell(g1 + 1) && SameTop(g1, g1 + 1) && HasFarSupport(g1 + 1)) g1++;
                    len = g1 - g0 + 1;
                }
                if (len >= 2 && len < ArchSpanMaxGap && !SameTop(g0, g0 + 1) && g0 > 0 && IsClearPierCell(g0 - 1) && SameTop(g0 - 1, g0) && HasNearSupport(g0 - 1))
                { g0--; len++; }
                if (len >= 2 && len < ArchSpanMaxGap && !SameTop(g1 - 1, g1) && g1 + 1 < n && IsClearPierCell(g1 + 1) && SameTop(g1, g1 + 1) && HasFarSupport(g1 + 1))
                { g1++; len++; }

                if (len > ArchSpanMaxGap) continue;
                bool hasNear = HasNearSupport(g0), hasFar = HasFarSupport(g1);
                if (len >= 3 && !(hasNear && hasFar)) continue;
                if (len <= 2 && !hasNear && !hasFar)
                {
                    bool adjoinedTurn = n <= 2 && cellOwners[g0] >= 0 && IsAdjoinedTurnPiece(cellOwners[g0]);
                    if (!adjoinedTurn) continue;
                }

                // Every blocked cell in the gap must have vertical clearance for the arch height above PassUnderTop.
                bool headroomOk = true;
                for (int c = g0; c <= g1; c++)
                    if (!float.IsNaN(hitTop[c]) && run.Tops[c] - archH < hitTop[c] - 1e-3f) { headroomOk = false; break; }
                if (!headroomOk) continue;

                var candArches = new List<StructurePiece>();
                void AddArchBay(int c0, int c1, float yaw)
                {
                    float archTop = Mathf.Min(run.Tops[c0], run.Tops[c1]);
                    Vector2 at = run.At((c0 + c1 + 1) * 0.5f);
                    candArches.Add(Support(kit.ArchSpanPrefab!, at, archTop - archH * 0.5f, yaw));
                    if (kit.WallHeader != null)
                    {
                        if (run.Tops[c0] > archTop + 0.01f)
                            candArches.Add(Support(kit.WallHeader, run.Cell(c0), run.Tops[c0] - 0.5f, run.Heading));
                        if (run.Tops[c1] > archTop + 0.01f)
                            candArches.Add(Support(kit.WallHeader, run.Cell(c1), run.Tops[c1] - 0.5f, run.Heading));
                    }
                }
                if (len == 2)
                {
                    if (hasNear) AddArchBay(g0, g0 + 1, StairLayout.Wrap(run.Heading + 90f));
                    else if (hasFar) AddArchBay(g0, g0 + 1, StairLayout.Wrap(run.Heading - 90f));
                }
                else if (len == 3)
                {
                    AddArchBay(g0, g0 + 1, StairLayout.Wrap(run.Heading + 90f));
                }
                else if (len >= 4)
                {
                    AddArchBay(g0, g0 + 1, StairLayout.Wrap(run.Heading + 90f));
                    AddArchBay(g1 - 1, g1, StairLayout.Wrap(run.Heading - 90f));
                }

                bool archesClear = true;
                foreach (StructurePiece ap in candArches)
                {
                    StairKeepOut.Box b = StairKeepOut.BodyOf(ap);
                    int apOwner = WalkUnder(b, walks);
                    float apTop = apOwner >= 0 ? walks[apOwner].Underside : run.Tops[g0];
                    if (!float.IsNaN(walkHit(b, apOwner, apTop))) { archesClear = false; break; }
                }
                if (!archesClear) continue;

                var gap = new BridgedGap(gapId);
                for (int c = g0; c <= g1; c++)
                {
                    run.Left.Add(c);
                    run.Bottom[c] = -1;
                    if (cellOwners[c] >= 0) gap.AffectedWalks.Add(cellOwners[c]);
                }
                gap.ArchPieces.AddRange(candArches);
                (gaps ??= new List<BridgedGap>()).Add(gap);
                (archSpans ??= new List<StructurePiece>()).AddRange(candArches);
            }
        }

        // End walls across floors whose cells drop into a lower walk: omit cells that have arch headroom (verified by
        // VerifyBridgedStability so an ungrounded end-wall floor is still reverted and refused).
        foreach (WallLine end in ends)
        {
            bool[] blocked = endBlocked[end];
            float[] hitTop = endHitTop[end];
            int[] cellOwners = endOwners[end];
            for (int i = 0; i < end.Tops.Count;)
            {
                if (!blocked[i]) { i++; continue; }
                int g0 = i;
                while (i + 1 < end.Tops.Count && blocked[i + 1]) i++;
                int g1 = i;
                i++;
                int gapId = nextGapId++;
                if (rejectedGaps != null && rejectedGaps.Contains(gapId)) continue;
                bool ok = g1 - g0 + 1 <= ArchSpanMaxGap;
                for (int c = g0; c <= g1 && ok; c++)
                    if (end.Tops[c] - archH < hitTop[c] - 1e-3f) ok = false;
                if (!ok) continue;
                var gap = new BridgedGap(gapId);
                for (int c = g0; c <= g1; c++)
                {
                    end.Left.Add(c);
                    end.Bottom[c] = -1;
                    if (cellOwners[c] >= 0) gap.AffectedWalks.Add(cellOwners[c]);
                }
                (gaps ??= new List<BridgedGap>()).Add(gap);
            }
        }
        return gaps;
    }

    /// <summary>One kind of wall <see cref="LayWalls"/> lays: the walled pieces and the side each is flush with, what a cell
    /// rests on short of the ground (an inside lane's wall on the outside lane's columns, <see cref="ColumnTopUnder"/>; null:
    /// the ground), whether its floors' open ends are walled across, and the most courses a cell is walled down.</summary>
    private readonly record struct WallGroup(List<(Walk w, int downhill)> Walls, Func<Vector2, float, float>? Rests, bool EndWalls, int Most);

    /// <summary>The highest top under <paramref name="top"/> of the cornice columns (<paramref name="columns"/>: straight cornices
    /// and corner outcorners, each its 2 m top a course over its origin) whose top covers <paramref name="cell"/>'s middle; NaN
    /// for none. Where an inside lane's wall stops (<see cref="StairLanes"/>): on the outside lane's column, butted on its top.</summary>
    private static float ColumnTopUnder(IReadOnlyList<StructurePiece> columns, Vector2 cell, float top)
    {
        float best = float.NaN;
        foreach (StructurePiece c in columns)
        {
            float at = c.Position.y + 1f;
            if (at > top - 0.01f || (!float.IsNaN(best) && at <= best)) continue;
            Vector2 d = cell - new Vector2(c.Position.x, c.Position.z);
            float x = Vector2.Dot(d, StairLayout.Right(c.YawDegrees)), z = Vector2.Dot(d, StairLayout.Forward(c.YawDegrees));
            float alongReach = c.Prefab == OutCorner ? 1f : 0.5f;
            if (FloatBits.Abs(x) <= 1.01f && FloatBits.Abs(z) <= alongReach + 0.01f) best = at;
        }
        return best;
    }

    /// <summary>
    /// The corner interlock at an angled bend (one to <see cref="StairLayout.MaxStairTurnSteps"/> heading steps, the turns
    /// between two stairs; a square corner is an end wall's, <see cref="LayWalls"/>): two runs on the same open face of a
    /// staircase, one ending where the other starts. A wide staircase turns on its inside corner and its wedge's fillers each
    /// hold themselves (walled under their own downhill half, often inside the staircase), so on the bend's outer face each
    /// run stopped at its own piece's end and left an open notch up to the wedge's width, and on its inner face a run ran on
    /// past the other's face into its wall. Each run's face now ends where the two face lines meet, the bend's angle read
    /// from the two headings: a run that falls short is carried on along its own line, a whole cell at a time in the kit's
    /// own blocks and running bond, until its face reaches the meeting point (each carried cell up to the underside of the
    /// walked piece over it, the run's own end's where none is within a rise of it); a run's cells wholly past it are left
    /// out (<see cref="WallLine.Left"/>) where the other run's cells cover them (<see cref="WallLine.CoveredBy"/>; one it leaves
    /// uncovered is kept, or the inner face would open at the corner). Their tops are within a rise (<see cref="StairLayout.PieceRise"/>, as
    /// <see cref="Adjoined"/>); a run beside walked pieces all along its face (a lane's wall inside the staircase) is no face.
    /// Each run's end meets at most one other run's start, the nearest. The two runs meet within a row's width times the
    /// tangent of half the bend of the corners its face turns on (a row pivots on its inside corner; <paramref name="width"/>,
    /// the staircase's), or a piece's run (<see cref="StairLayout.PieceRun"/>: the wedge's fillers at the old heading reach no
    /// further past it), whichever is more. Every run of the staircase, whichever wall it is (a kit's wall, a piece standing
    /// free, a wide row's inside lane resting on its columns): a bend's two faces are often two kinds.
    /// </summary>
    private static void Bends(List<WallLine> runs, IReadOnlyList<Walk> walks, float width)
    {
        var met = new List<(WallLine a, WallLine b, float ta, float tb, float reach)>();
        foreach (WallLine a in runs)
            foreach (WallLine b in runs)
            {
                if (ReferenceEquals(a, b)) continue;
                float turn = StairLayout.Wrap(b.Heading - a.Heading + 180f) - 180f;
                int steps = Mathf.RoundToInt(FloatBits.Abs(turn) / StairLayout.HeadingStep);
                if (steps < 1 || steps > StairLayout.MaxStairTurnSteps
                    || FloatBits.Abs(FloatBits.Abs(turn) - steps * StairLayout.HeadingStep) > 0.5f) continue;
                if (Vector2.Dot(a.Outward, b.Outward) <= 0f) continue;
                if (FloatBits.Abs(a.Tops[a.Tops.Count - 1] - b.Tops[0]) > StairLayout.PieceRise + 0.01f) continue;
                // Where the two face lines meet: ta along a's face from its start, tb along b's.
                Vector2 da = a.Dir, db = b.Dir, w = b.FaceStart - a.FaceStart;
                float den = da.x * db.y - da.y * db.x;
                float ta = (w.x * db.y - w.y * db.x) / den, tb = (w.x * da.y - w.y * da.x) / den;
                float reach = Mathf.Max(FloatBits.Abs(ta - a.Tops.Count), FloatBits.Abs(tb));
                if (reach > Mathf.Max(width * (float)Math.Tan(steps * StairLayout.HeadingStep * Math.PI / 360.0), StairLayout.PieceRun) + 0.01f || !a.IsFace(walks) || !b.IsFace(walks)) continue;
                met.Add((a, b, ta, tb, reach));
            }
        met.Sort((x, y) => x.reach.CompareTo(y.reach));
        var pairs = new List<(WallLine a, WallLine b, float ta, float tb)>();
        foreach (var (a, b, ta, tb, _) in met)
            if (!pairs.Exists(p => ReferenceEquals(p.a, a)) && !pairs.Exists(p => ReferenceEquals(p.b, b))) pairs.Add((a, b, ta, tb));
        // Carried first: ends on (cells added after a run's own leave its start where the meeting points were read from), then
        // starts back.
        foreach (var (a, _, ta, _) in pairs)
        {
            int count = a.Tops.Count;
            float end = a.Tops[count - 1];
            for (int k = count; k < ta - 0.01f; k++) a.Tops.Add(CarriedTop(a, k, end, walks));
        }
        foreach (var (_, b, _, tb) in pairs)
        {
            if (tb >= 0f) continue;
            int back = Mathf.CeilToInt(-tb - 0.01f);
            if (back == 0) continue;
            var carried = new List<float>(back);
            for (int k = -back; k < 0; k++) carried.Add(CarriedTop(b, k, b.Tops[0], walks));
            var left = new List<int>(b.Left);
            b.Left.Clear();
            foreach (int i in left) b.Left.Add(i + back);
            b.Start -= b.Dir * back;
            b.Shift = back;
            b.Tops.InsertRange(0, carried);
        }
        // Then left out: a run's cells wholly past the meeting point (an end) or wholly before it (a start), where the other
        // run's cells cover them (at the bend's inner face the other run's wall stands there; a cell it leaves uncovered is
        // kept, or the face would open at the corner).
        foreach (var (a, b, ta, _) in pairs)
            for (int i = 0; i < a.Tops.Count; i++)
                if (i >= ta - 0.01f && a.CoveredBy(i, b)) a.Left.Add(i);
        foreach (var (a, b, _, tb) in pairs)
            for (int i = 0; i + 1 <= tb + 0.01f; i++)
                if (b.CoveredBy(i, a)) b.Left.Add(i);
    }

    /// <summary>A carried cell's top (<see cref="Bends"/>): the underside of the walked piece over the middle of cell
    /// <paramref name="k"/> of <paramref name="line"/> within a rise of the run's own <paramref name="end"/>, the highest such;
    /// the run's end where none is.</summary>
    private static float CarriedTop(WallLine line, int k, float end, IReadOnlyList<Walk> walks)
    {
        Vector2 cell = line.At(k + 0.5f);
        float top = float.NaN;
        foreach (Walk o in walks)
            if (FloatBits.Abs(o.Underside - end) <= StairLayout.PieceRise + 0.01f && Over(o, cell) && !(o.Underside <= top))
                top = o.Underside;
        return float.IsNaN(top) ? end : top;
    }

    /// <summary>A run's blocks in one course, in running bond: a 2x1 over a cell and the next where both are in it and the
    /// course's stagger starts one there, a 1x1 elsewhere; the cells an end wall took at a corner left out. Cells carried on
    /// before a run's start at a bend (<see cref="Bends"/>) keep the stagger of the cells after them.</summary>
    private static List<(int i, int cells)> Bond(WallLine run, float courseTop, HashSet<int> taken)
    {
        int level = Mathf.RoundToInt((float.IsNegativeInfinity(run.OwnHighest) ? run.Highest : run.OwnHighest) - courseTop);
        bool Free(int i) => i < run.Tops.Count && run.InCourse(i, courseTop) && !taken.Contains(i);
        var bond = new List<(int i, int cells)>();
        for (int i = 0; i < run.Tops.Count;)
        {
            if (!Free(i)) { i++; continue; }
            bool pair = Free(i + 1) && ((i - run.Shift + level) % 2 + 2) % 2 == 0;
            bond.Add((i, pair ? 2 : 1));
            i += pair ? 2 : 1;
        }
        return bond;
    }

    /// <summary>The walls across walled floors' open ends: each from the corner under its downhill edge across both its
    /// halves, the ends of floors side by side (a switchback's landing) joined into one.</summary>
    private static List<WallLine> EndWalls(List<(Walk w, int downhill)> walls, IReadOnlyList<Walk> walks)
    {
        var ends = new List<WallLine>();
        foreach (var (w, downhill) in walls)
        {
            if (!IsFloor(w)) continue;
            for (int end = -1; end <= 1; end += 2)
                if (!EndAdjoined(w, walks, end))
                    ends.Add(WallLine.Across(w, downhill, end));
        }
        for (bool joined = true; joined;)
        {
            joined = false;
            for (int a = 0; a < ends.Count && !joined; a++)
                for (int b = 0; b < ends.Count && !joined; b++)
                {
                    if (a == b || FloatBits.Abs(Vector2.Dot(ends[a].Dir, ends[b].Dir)) < 0.999f) continue;
                    WallLine next = Vector2.Dot(ends[a].Dir, ends[b].Dir) > 0f ? ends[b] : ends[b].Reversed();
                    if (Vector2.Distance(ends[a].At(ends[a].Tops.Count), next.Start) > 0.05f) continue;
                    ends[a].Tops.AddRange(next.Tops);
                    ends.RemoveAt(b);
                    joined = true;
                }
        }
        return ends;
    }

    /// <summary>A wall's line of 1 m cells: cell i's middle <see cref="Start"/> plus i + 0.5 m along
    /// <see cref="Heading"/>, its top the underside of the piece over it, its courses down to <see cref="Bottom"/>.</summary>
    private sealed class WallLine
    {
        public Vector2 Start;
        public float Heading;
        public readonly List<float> Tops = new();
        public int[] Bottom = Array.Empty<int>();
        public float Highest = float.NegativeInfinity, Lowest = float.PositiveInfinity;
        /// <summary>A run's open face: the side (+1 its right, -1 its left) its face is flush with (the pieces' downhill edge);
        /// 0 for an end wall's line.</summary>
        public int Face;
        /// <summary>The walked piece over each of a run's own cells (<see cref="IsFace"/>).</summary>
        public readonly List<Walk> Over = new();
        /// <summary>Cells carried on before a run's own first cell at a bend (<see cref="Bends"/>), and the run's own cells.</summary>
        public int Shift, Own;
        /// <summary>Cells left out at a bend, wholly past where the two face lines meet (<see cref="Bends"/>).</summary>
        public readonly HashSet<int> Left = new();
        /// <summary>The highest top of a run's own cells laid (<see cref="Course"/>): its running bond's stagger, which the cells
        /// carried on at a bend keep (<see cref="Bond"/>).</summary>
        public float OwnHighest = float.NegativeInfinity;

        public Vector2 Dir => StairLayout.Forward(Heading);
        public Vector2 At(float along) => Start + Dir * along;
        public Vector2 Cell(int i) => At(i + 0.5f);
        /// <summary>The side a run's face looks out to.</summary>
        public Vector2 Outward => StairLayout.Right(Heading) * Face;
        /// <summary>Where a run's face starts: its first cell's outer edge, half a cell out from the line's middle.</summary>
        public Vector2 FaceStart => Start + Outward * 0.5f;

        /// <summary>Whether a run's face is open beside one of its own cells at least: nothing walked within a rise of the piece
        /// over it there, a quarter metre out from the face (<see cref="Adjoined"/>, as <see cref="CornerEnd"/> reads a side).</summary>
        public bool IsFace(IReadOnlyList<Walk> walks)
        {
            if (Face == 0) return false;
            for (int i = 0; i < Own; i++)
            {
                Vector2 beside = Cell(Shift + i) + Outward * 0.75f;
                if (!Adjoined(Over[i], walks, beside, beside)) return true;
            }
            return false;
        }

        /// <summary>Whether cell <paramref name="i"/>'s square lies wholly in <paramref name="other"/>'s cells not left out (in plan;
        /// a cell is a metre square on the line).</summary>
        public bool CoveredBy(int i, WallLine other)
        {
            Vector2 right = StairLayout.Right(Heading), oRight = StairLayout.Right(other.Heading);
            for (int c = 0; c < 4; c++)
            {
                Vector2 corner = Cell(i) + Dir * ((c & 1) == 0 ? -0.49f : 0.49f) + right * ((c & 2) == 0 ? -0.49f : 0.49f);
                bool inAny = false;
                for (int j = 0; j < other.Tops.Count && !inAny; j++)
                {
                    if (other.Left.Contains(j)) continue;
                    Vector2 d = corner - other.Cell(j);
                    inAny = FloatBits.Abs(Vector2.Dot(d, other.Dir)) <= 0.5f && FloatBits.Abs(Vector2.Dot(d, oRight)) <= 0.5f;
                }
                if (!inAny) return false;
            }
            return true;
        }

        /// <summary>A straight run's wall, flush with its downhill edge.</summary>
        public static WallLine Along(List<(Walk w, int downhill)> run)
        {
            Walk first = run[0].w;
            var line = new WallLine { Start = first.At(0f, -run[0].downhill * FillerShift(first, 1f)), Heading = first.Heading, Face = run[0].downhill };
            foreach (var (w, _) in run)
                for (int m = 0; m < Mathf.RoundToInt(w.Depth); m++) { line.Tops.Add(w.Underside); line.Over.Add(w); }
            line.Own = line.Tops.Count;
            return line;
        }

        /// <summary>The wall across a floor's far (<paramref name="end"/> +1) or near (-1) metre, from its corner with the
        /// run's wall under the <paramref name="downhill"/> edge across to the other.</summary>
        public static WallLine Across(Walk w, int downhill, int end)
        {
            var line = new WallLine
            {
                Start = w.At(end > 0 ? w.Depth - 0.5f : 0.5f, downhill * w.Across / 2f),
                Heading = StairLayout.Wrap(w.Heading - downhill * 90f),
            };
            for (int m = 0; m < Mathf.RoundToInt(w.Across); m++) line.Tops.Add(w.Underside);
            return line;
        }

        public WallLine Reversed()
        {
            var line = new WallLine { Start = At(Tops.Count), Heading = StairLayout.Wrap(Heading + 180f) };
            for (int i = Tops.Count - 1; i >= 0; i--) line.Tops.Add(Tops[i]);
            return line;
        }

        /// <summary>Each cell's courses, from its top down: the deepest it needs. None where the finished ground under it is
        /// not known (inside a location's footprint whose levelling is not known: <see cref="RoadTerrainModifier.FinishedGround"/>),
        /// as columns were carried down: walled to a guess, a wall stood 8 m down through the location's own ground. A cell
        /// that would need more than <paramref name="most"/> courses (<see cref="MostCourses"/>; a black marble piece standing
        /// free, <see cref="MostStraightCourses"/>) stops there, counted in <see cref="ShortWalls"/>.</summary>
        public void Course(Func<int, int, float> finished, Shortfall? shortfall, Func<Vector2, float, float>? rests, int most, bool count = true)
        {
            Bottom = new int[Tops.Count];
            for (int i = 0; i < Tops.Count; i++)
            {
                var (bottom, _, stopped) = CellCourses(i, finished, rests, most);
                Bottom[i] = bottom;
                if (stopped && !Left.Contains(i) && count)
                {
                    DevBuild.Count(ref s_shortWalls);
                    Vector2 cell = Cell(i);
                    shortfall?.ShortWalls.Add(new Vector3(cell.x, Tops[i] - bottom - 1f, cell.y));
                }
                if (Bottom[i] < 0) continue;
                Highest = Mathf.Max(Highest, Tops[i]);
                Lowest = Mathf.Min(Lowest, Tops[i] - Bottom[i] - 1f);
                if (i >= Shift && i < Shift + Own) OwnHighest = Mathf.Max(OwnHighest, Tops[i]);
            }
            // Cells left out at a bend lay nothing (read for the courses as before, so the run's bond is as it was).
            foreach (int i in Left) Bottom[i] = -1;
        }

        /// <summary>Cell <paramref name="i"/>'s courses (<see cref="Course"/>, read only): its lowest course from its top
        /// (-1 for none), whether the finished ground under it is known, and whether it stopped at <paramref name="most"/>
        /// short of that ground.</summary>
        public (int bottom, bool known, bool stopped) CellCourses(int i, Func<int, int, float> finished,
            Func<Vector2, float, float>? rests, int most)
        {
            float low = LowestUnder(i, finished);
            // A wall resting on a column stepped in under it (an inside lane's, StairLanes) stops on its top.
            if (rests != null && !float.IsNaN(low) && rests(Cell(i), Tops[i]) is float rest && rest > low) low = rest;
            if (float.IsNaN(low)) return (-1, false, false);
            int bottom = -1;
            for (int c = 0; ; c++)
            {
                float top = Tops[i] - c;
                if (top <= low) break; // wholly under the ground: the course above is sunk already
                bottom = c;
                if (top - 1f <= low - Bury) break;
                if (c + 1 == most) return (bottom, true, true);
            }
            return (bottom, true, false);
        }

        /// <summary>Whether the course with its top at <paramref name="courseTop"/> is one of this wall's (its courses are
        /// a whole number of metres under its highest).</summary>
        public bool OnCourse(float courseTop)
        {
            float under = Highest - courseTop;
            return under > -0.01f && FloatBits.Abs(under - Mathf.Round(under)) < 0.01f;
        }

        public bool InCourse(int i, float courseTop) =>
            Bottom[i] >= 0 && courseTop <= Tops[i] + 0.01f && courseTop >= Tops[i] - Bottom[i] - 0.01f;

        /// <summary>A 2x1 stretcher over cell i and the next, or a 1x1 over cell i, in the course: the kit's blocks
        /// (<see cref="StairKit.WallStretcher"/>, <see cref="StairKit.WallHeader"/>).</summary>
        public StructurePiece Block(int i, int cells, float courseTop, StairKit kit) => cells == 2
            ? Support(kit.WallStretcher!, At(i + 1f), courseTop - 0.5f, StairLayout.Wrap(Heading - 90f))
            : Support(kit.WallHeader!, Cell(i), courseTop - 0.5f, Heading);

        /// <summary>The lowest finished ground under cell <paramref name="i"/> (<see cref="BuriedPieces.RangeOver"/>): NaN
        /// where any of it is not known.</summary>
        private float LowestUnder(int i, Func<int, int, float> finished)
        {
            Vector2 right = StairLayout.Right(Heading), near = At(i + 0.05f), far = At(i + 0.95f);
            return BuriedPieces.RangeOver(new[] { near - right * 0.45f, far - right * 0.45f, far + right * 0.45f, near + right * 0.45f }, finished).lowest;
        }
    }

    /// <summary>
    /// Whether a support piece stands in any walking piece of its staircase, seen from above and in height. One wholly under
    /// a walking piece (a block, arch or cornice under its own stair) never does: whatever it shares there is stone in stone
    /// under the walk. A turn's 2 x 1 filler, level with the stair before it, reaches under the back corner of the stair past
    /// the turn, and the block under that stair's lower half shares that corner; left out, stone's arch and black marble's
    /// cornice hung on nothing (in game: stone at -4787.5,1727.7; black marble on the
    /// staircase from 1768,6960 to 1712,6920).
    /// </summary>
    private static bool InWalking(StructurePiece support, IReadOnlyList<StructurePiece> walking, StairKit kit)
    {
        if (!BuriedPieces.BoundsOf(support.Prefab, out Vector3 smin, out Vector3 smax)) return false;
        Vector2 right = StairLayout.Right(support.YawDegrees), forward = StairLayout.Forward(support.YawDegrees);
        Vector2 sc = new Vector2(support.Position.x, support.Position.z) + right * ((smin.x + smax.x) / 2f) + forward * ((smin.z + smax.z) / 2f);
        Vector2 hx = right * ((smax.x - smin.x) / 2f), hz = forward * ((smax.z - smin.z) / 2f);
        Vector2 c0 = sc - hx - hz, c1 = sc + hx - hz, c2 = sc + hx + hz, c3 = sc - hx + hz;
        for (int i = 0; i < walking.Count; i++)
            if (WalkOf(walking[i], kit) is Walk w && support.Position.y + smax.y <= w.Underside + 0.01f && Over(w, c0) && Over(w, c1) && Over(w, c2) && Over(w, c3))
                return false;
        for (int i = 0; i < walking.Count; i++)
        {
            if (WalkOf(walking[i], kit) is not Walk w) continue;
            float wTop = w.Underside + (w.Stair ? StairLayout.PieceRise : kit.FloorThickness);
            if (support.Position.y + smax.y <= w.Underside + 0.01f || support.Position.y + smin.y >= wTop - 0.01f) continue;
            if (StairLayout.Footprints(sc, support.YawDegrees, smax.x - smin.x, smax.z - smin.z,
                    w.At(w.Depth / 2f, 0f), w.Heading, w.Across, w.Depth))
                return true;
        }
        return false;
    }

    /// <summary>Whether a point lies within a walking piece's footprint, seen from above.</summary>
    private static bool Over(Walk w, Vector2 point) =>
        StairLayout.OnFootprint(w.Back, w.Dir, w.Right, w.Depth, w.Across, point, 0.01f);

    /// <summary>
    /// What the game's support rule (<see cref="SupportGraph"/>) holds of a dressed staircase: the support every stone or
    /// black marble piece of <paramref name="pieces"/> (its walking pieces and their supports, as <see cref="StairKit.Dress"/>
    /// lays them) settles at, grounded where its box grown <see cref="SupportGraph.Reach"/> meets the game's terrain: the
    /// <paramref name="finished"/> ground's mesh (<see cref="SupportGraph.OnTerrain"/>, the one terrain contact; ground not
    /// known is left out of it). Its railing (wood) is not read.
    /// </summary>
    public static List<ViaductSupport.Held> Holding(IReadOnlyList<StructurePiece> pieces, Func<int, int, float> finished) =>
        Holding(pieces, (_, box) => SupportGraph.OnTerrain(box, finished) == SupportGraph.Terrain.Meets);

    /// <summary>
    /// The one way a laid structure is put to the support rule, a staircase's and the Dvergr viaduct's alike
    /// (<see cref="ViaductSupport.Of(ViaductSupport.Grounding, IReadOnlyList{StructurePiece})"/>): every piece of
    /// <paramref name="pieces"/> whose measured data (<see cref="BuriedPieces.DataOf"/>) has a material, laid level and turned
    /// only about the vertical, is the support rule's piece at its origin and turn, its collider's measured bounds (or its
    /// box colliders pitched inside its prefab, <see cref="BuriedPieces.Measured.Pitched"/>) and its centre of mass about
    /// that origin, its collider's kind (<see cref="BuriedPieces.Measured.MeshCollider"/>), grounded as
    /// <paramref name="grounded"/> reads that piece's box (the support rule's piece, ungrounded); then the support each
    /// settles at, and whether it touches a level piece with measured bounds but no material, which the rule does not read
    /// (<see cref="ViaductSupport.Held.ThroughUnread"/>).
    /// </summary>
    internal static List<ViaductSupport.Held> Holding(IReadOnlyList<StructurePiece> pieces,
        Func<StructurePiece, SupportGraph.Piece, bool> grounded, bool ornamentsCarryNothing = false)
    {
        // The thread's list, taken while this works and given back after: a rule piece is large, and every layout tried is asked.
        List<SupportGraph.Piece> graph = t_graph ?? new List<SupportGraph.Piece>();
        t_graph = null;
        graph.Clear();
        var laid = new List<StructurePiece>(pieces.Count);
        var unread = new List<SupportGraph.Piece>();
        foreach (StructurePiece p in pieces)
        {
            if (!BuriedPieces.DataOf(p.Prefab, out BuriedPieces.Measured data) || p.PitchDegrees != 0f || p.RollDegrees != 0f)
                continue;
            if (data.Material is not SupportGraph.Material material)
            {
                // Its box round its colliders, for what it touches only (the material is no part of that). Read as the game
                // reads it where asked (ornamentsCarryNothing): a piece that supports nothing (WearNTear.m_supports false: a torch,
                // a lantern) carries no neighbour, so it never excuses one falling.
                if (data.Supports || !ornamentsCarryNothing)
                    unread.Add(new SupportGraph.Piece(p.Position, data.ComOffset, p.YawDegrees, data.Min, data.Max, SupportGraph.Wood, false, data.MeshCollider));
                continue;
            }
            if (data.Pitched != null)
            {
                // Its box colliders pitched inside its prefab, each read as the game overlaps it.
                var parts = new SupportGraph.Piece(p.Position, data.ComOffset, p.YawDegrees, data.Pitched, material, false);
                graph.Add(grounded(p, parts) ? new SupportGraph.Piece(p.Position, data.ComOffset, p.YawDegrees, data.Pitched, material, true) : parts);
                laid.Add(p);
                continue;
            }
            var box = new SupportGraph.Piece(p.Position, data.ComOffset, p.YawDegrees, data.Min, data.Max, material, false, data.MeshCollider);
            graph.Add(grounded(p, box)
                ? new SupportGraph.Piece(p.Position, data.ComOffset, p.YawDegrees, data.Min, data.Max, material, true, data.MeshCollider)
                : box);
            laid.Add(p);
        }
        float[] support = SupportGraph.Settle(graph);
        var held = new List<ViaductSupport.Held>(laid.Count);
        for (int i = 0; i < laid.Count; i++)
        {
            bool through = false;
            foreach (SupportGraph.Piece u in unread)
                if (SupportGraph.Touches(graph[i], u)) { through = true; break; }
            held.Add(new ViaductSupport.Held(laid[i], support[i], graph[i].Material.Min, through));
        }
        t_graph = graph;
        return held;
    }
    [ThreadStatic] private static List<SupportGraph.Piece>? t_graph;

    private static StructurePiece Support(string prefab, Vector2 at, float y, float yaw)
    {
        StructurePiece piece = t_preview is { Trying: true } preview ? preview.Next() : new StructurePiece();
        piece.Kind = StructurePieceKind.StairSupport;
        piece.Prefab = prefab;
        piece.Position = new Vector3(at.x, y, at.y);
        piece.YawDegrees = StairLayout.Wrap(yaw);
        return piece;
    }

    /// <summary>The pieces the search lays only to read their bodies (<see cref="SupportBoxesOf"/>, <see cref="HangingBodies"/>): a
    /// thread's own, laid again by the next ask, as none outlives the one it is laid for.</summary>
    private sealed class Preview : IDisposable
    {
        private readonly List<StructurePiece> m_pieces = new();
        private int m_used;
        internal bool Trying { get; private set; }
        internal static Preview Begin()
        {
            Preview preview = t_preview ??= new Preview();
            if (preview.Trying) throw new InvalidOperationException("supports are previewed one ask at a time");
            preview.m_used = 0;
            preview.Trying = true;
            return preview;
        }
        internal StructurePiece Next()
        {
            if (m_used == m_pieces.Count) m_pieces.Add(new StructurePiece());
            return m_pieces[m_used++];
        }
        public void Dispose() => Trying = false;
    }
    [ThreadStatic] private static Preview? t_preview;
}
