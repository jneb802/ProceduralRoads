using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The one reader of a staircase's ends (assistant-written): for a laid staircase and a ground, each end's last stair, the
/// drop off it by the end rule, what is laid past it and whether a walker can step off what is laid there; and the one reader
/// of the ground off any exit edge the layout decides an end by (StairLayout.FinishTop, RoadStairRuns.StopAtTheLip, ...).
/// <para>The end rule: the last stair ends over the lip. The ground off an exit edge is read in one place: where a floor laid
/// off it would stand, at that floor's two far corners (<see cref="Corners"/>: a floor's own size,
/// <see cref="StairLayout.PieceRun"/>, out from the edge, at either side of the stair's width). A drop no more than a step
/// (<see cref="StairLayout.StepUp"/>) takes a floor off it; up to a ledge (<see cref="StairRailing.LedgeDrop"/>) a stair down
/// onto the ground; past that the stair overshot, the floor laid off the stair before it; ground over the edge by more than a
/// step is short, and the stairs carry on. A floor lands by one rule (<see cref="Exit"/>): one of
/// its free edges, straight on or either side, has both corners within a step of the ground; that edge is its exit. Where it
/// does not, the far corner not within a step gives the case (the gentler of two).</para>
/// <para>A walker steps off an end's last walked pieces where, across a free edge of one, the same rule finds the ground
/// within a step of its walking height: off a floor (laid past the last stair, or a walkway's), both its corners
/// (<see cref="StepsOff"/>); off the last stair, bare, where a floor laid off it would land (<see cref="StairStepsOff"/>); off a
/// stair down laid past it, its low edge's middle, as its finish was accepted (<see cref="MeetsLowEdge"/>). A stair's low edge
/// meets ground up to a rise over it (its slope meets it: a foot is sunk a rise on purpose). An edge met by another staircase's walked piece, or by its
/// road's surface level with it within a step, is joined. A top whose last walked piece is its
/// climbing stair, joined to nothing, has no finish laid: a miss. The ends are found along the walk (each walked piece's
/// neighbours, the pieces its edges step onto), not by distance: a switchback's upper flight passes back by its foot.</para>
/// </summary>
public static class StairEnds
{
    /// <summary>What the end rule chooses from the drop off the last stair.</summary>
    public enum Case { Floor, Reverse, StepBack, Short }

    /// <summary>Whether a walker steps off the end: <see cref="Miss"/>, a top with nothing laid past its last stair;
    /// <see cref="NotVerified"/>, a foot stepped off onto a road whose slope into it cannot be read, its road not known
    /// (<see cref="OntoItsRoad"/>): neither a way off nor a gap.</summary>
    public enum Verdict { Ok, Miss, Gap, NotVerified }

    public sealed class End
    {
        public bool Top;
        /// <summary>The last stair's exit edge's middle and its walking height there (null: no stair found).</summary>
        public Vector3? Edge;
        /// <summary>The drops at the far corners, left and right of the way out (walking height less the ground).</summary>
        public float Left = float.NaN, Right = float.NaN;
        public Case Rule;
        public bool SidesDisagree;
        /// <summary>Floors and stairs laid past the last stair; a turn's fillers between them are neither.</summary>
        public int FloorsPast, StairsPast;
        /// <summary>The best step off the end's last walked pieces: ground less walking height, positive where the ground is
        /// higher; NaN where none was read.</summary>
        public float WalkOff = float.NaN;
        public bool Joined, OntoRoad;
        /// <summary>A foot stepped off onto a road that is not its own: no road of its own recorded at that end
        /// (<see cref="OntoItsRoad"/>'s first case: none planned to it, or its road's end there not kept). Never a way off
        /// (RoadStairRuns.NoWayOff refuses its road: each end is met by its road).</summary>
        public bool OntoAnotherRoad;
        public Verdict Verdict;
        public string Why = "";
        /// <summary>The walking boxes of the room beyond each way off onto the ground the walker steps off by (<see cref="RoomBeyond"/>,
        /// one array per edge stepped off, one box per metre of its depth, from the ground there to a walker's headroom over it):
        /// the end keeps a way off while any one of them is clear of every body laid (StairKeepOut, RoadStairRuns.Blocked). Null
        /// where none is to be kept out: no way off, or one with nothing to keep out (onto a road, whose own planning owns what
        /// stands along it; joined to the next staircase; floors laid past reaching the zone's depth).</summary>
        public List<StairClearance[]>? Beyond;

        public string Laid => FloorsPast == 0 && StairsPast == 0 ? "bare stair"
            : (FloorsPast > 0 ? $"{FloorsPast} floor{(FloorsPast > 1 ? "s" : "")}" : "") + (FloorsPast > 0 && StairsPast > 0 ? " + " : "")
              + (StairsPast > 0 ? $"{StairsPast} stair{(StairsPast > 1 ? "s" : "")} down" : "");
    }

    /// <summary>The rule's case for one drop (walking height less the ground).</summary>
    public static Case CaseOf(float drop) =>
        StairLayout.Walkable(drop, 0f) ? Case.Floor
        : drop < 0f ? Case.Short
        : drop <= StairRailing.LedgeDrop ? Case.Reverse
        : Case.StepBack;

    /// <summary>The two far corners of the floor an exit edge at <paramref name="edge"/> (walked out on <paramref name="dir"/>,
    /// <paramref name="width"/> wide) would take: a floor's size out, at either side of its width (a piece's at least).
    /// The one place the ground off an exit edge is read. The one owner of staircase ends (docs/OWNERS.md).</summary>
    /// <param name="depth">How far out the far corners stand: a floor's size, or a wide staircase's square end landing's depth
    /// (two rows, <see cref="StraightOnOnly"/>).</param>
    public static (Vector2 left, Vector2 right) Corners(Vector2 edge, Vector2 dir, float width, float depth = StairLayout.PieceRun)
    {
        Vector2 right = new Vector2(dir.y, -dir.x), far = edge + dir * depth;
        float half = Mathf.Max(StairLayout.PieceRun, width) / 2f;
        return (far - right * half, far + right * half);
    }

    /// <summary>The drops at the two far corners (<see cref="Corners"/>) off an exit edge at <paramref name="height"/>: left, right. The one owner of staircase ends (docs/OWNERS.md).</summary>
    public static (float left, float right) Drops(Vector2 edge, Vector2 dir, float height, float width, Func<float, float, float> ground)
    {
        var (l, r) = Corners(edge, dir, width);
        return (height - ground(l.x, l.y), height - ground(r.x, r.y));
    }

    /// <summary>A floor's edges a walker may leave it by: straight on (its front, the far edge) or either side. Never its back,
    /// the edge it comes off the stair from.</summary>
    public enum FloorEdge { None, Front, Right, Left }

    /// <summary>The drops at a floor's four corners: the floor laid off an exit edge at <paramref name="edge"/> (walked out on
    /// <paramref name="dir"/>, <paramref name="width"/> wide, a floor's own size deep), or for a floor already laid, from its back
    /// edge: its back corners at <paramref name="edge"/> and its far corners (<see cref="Corners"/>), left and right of the way
    /// out. The one owner of staircase ends (docs/OWNERS.md).</summary>
    public static (float backLeft, float backRight, float farLeft, float farRight) FloorDrops(Vector2 edge, Vector2 dir, float height, float width,
        Func<float, float, float> ground, float depth = StairLayout.PieceRun)
    {
        Vector2 right = new Vector2(dir.y, -dir.x);
        float half = Mathf.Max(StairLayout.PieceRun, width) / 2f;
        Vector2 bl = edge - right * half, br = edge + right * half;
        var (fl, fr) = Corners(edge, dir, width, depth);
        return (height - ground(bl.x, bl.y), height - ground(br.x, br.y), height - ground(fl.x, fl.y), height - ground(fr.x, fr.y));
    }

    /// <summary>Whether a drop (walking height less the ground) is within the band a walker steps off at: within a step of the
    /// ground (StairLayout.Walkable), or the ground over it by up to <paramref name="over"/> (a rise at a stair's low edge, whose
    /// slope meets it; null: a step, the band <see cref="StairLayout.Walkable"/> alone).</summary>
    private static bool InBand(float d, float? over) => StairLayout.Walkable(d, 0f) || over is float o && d < 0f && -d <= o;

    /// <summary>The one rule of whether a floor lands: whether an edge with these two corners' drops lands within the band (<see cref="InBand"/>): BOTH corners in it,
    /// a corner not read left out, one at least read.</summary>
    public static bool EdgeIn(float a, float b, float? over) =>
        !(float.IsNaN(a) && float.IsNaN(b)) && (float.IsNaN(a) || InBand(a, over)) && (float.IsNaN(b) || InBand(b, over));

    /// <summary>
    /// A floor's exit (<see cref="EdgeIn"/>, the one rule): the first of its free edges, straight on, its right, its left,
    /// whose two corners stand within a step of the ground; never its back, nor an edge <paramref name="joined"/> to another
    /// walk. None where no free edge does: the floor does not land. In game: an approach's top at 5704.6,3590.9, the ground
    /// under its floor falling away on its left and past its far edge, level on its right: its exit is its right side. The
    /// railing leaves the exit open (StairRailing). The one owner of staircase ends (docs/OWNERS.md).
    /// </summary>
    /// <para>A floor whose edge <paramref name="onward"/> carries the walk on to a stair down laid off it (the flight, a 2x2
    /// landing, then the stair down) has that stair for its exit: the floor need not land
    /// by its own edges, and the stair lands by its low edge (StairLayout.TerminalExit.StepsDownOnto, <see cref="MeetsLowEdge"/>).</para>
    /// <param name="also">Asked of a landing edge's two corners' drops too, where given (the railing's: its ground built dry).</param>
    /// <param name="width">The floor's width across the walk: the staircase's (<see cref="StraightOnOnly"/>).</param>
    /// <param name="depth">Its depth along the walk: a floor's, or two rows' (a wide staircase's square end landing).</param>
    public static FloorEdge Exit((float backLeft, float backRight, float farLeft, float farRight) d, Func<FloorEdge, bool>? joined = null,
        FloorEdge onward = FloorEdge.None, Func<float, float, bool>? also = null, float width = StairWidth.TwoStairsMetres,
        float depth = StairLayout.PieceRun) =>
        onward != FloorEdge.None ? onward : Exit(d, null, joined, also, width, depth);

    /// <summary>
    /// Whether a staircase end <paramref name="width"/> wide is walked off straight on only: a staircase wider than a stair (its
    /// lanes one wider stair, StairLanes) ends in a straight opening its whole width wide: a 4 m staircase always ends in a
    /// 4 m straight railing opening, never one lane's far edge and the other's side (a 2 m, corner, 2 m opening). Its end row's sides are a floor deep, narrower
    /// than the staircase: no way off. An end row whose far edge does not land is no floor that lands, and its finish falls
    /// through to the next (StairLayout.FinishTop, FinishFoot), the layout refused where none lands.
    /// A square end landing <paramref name="depth"/> deep, two rows of it ("ALLOW the 4 m side of a two-row (4x4) end landing as an opening, as well as straight on"), is walked off straight
    /// on or across a whole side as long as it is wide, never a single row's side. The one owner of staircase ends (docs/OWNERS.md).
    /// </summary>
    public static bool StraightOnOnly(float width, float depth = StairLayout.PieceRun) =>
        depth < width - 1e-3f;

    /// <summary>The depth of a staircase <paramref name="width"/> wide's square end landing: as many rows of floors as it has
    /// lanes, as deep as it is wide (<see cref="StraightOnOnly"/>, StairWidth.SquareDepth).</summary>
    public static float SquareEndDepth(float width) => StairWidth.Of(width).SquareDepth;

    /// <summary><see cref="Exit(ValueTuple{float, float, float, float}, Func{FloorEdge, bool})"/> with the ground allowed over
    /// the walk by up to <paramref name="over"/> (a rise off a bare stair's low edge, its slope meeting the ground).</summary>
    /// <param name="also">Asked of a landing edge's two corners' drops too (a foot's: its ground built dry), where given.</param>
    internal static FloorEdge Exit((float backLeft, float backRight, float farLeft, float farRight) d, float? over, Func<FloorEdge, bool>? joined,
        Func<float, float, bool>? also = null, float width = StairWidth.TwoStairsMetres, float depth = StairLayout.PieceRun)
    {
        if ((joined == null || !joined(FloorEdge.Front)) && EdgeIn(d.farLeft, d.farRight, over) && (also == null || also(d.farLeft, d.farRight)))
            return FloorEdge.Front;
        if (!StraightOnOnly(width, depth))
        {
            if ((joined == null || !joined(FloorEdge.Right)) && EdgeIn(d.backRight, d.farRight, over) && (also == null || also(d.backRight, d.farRight)))
                return FloorEdge.Right;
            if ((joined == null || !joined(FloorEdge.Left)) && EdgeIn(d.backLeft, d.farLeft, over) && (also == null || also(d.backLeft, d.farLeft)))
                return FloorEdge.Left;
        }
        return FloorEdge.None;
    }

    /// <summary>The drops at edge <paramref name="e"/>'s two corners of a floor's four (<see cref="FloorDrops"/>).</summary>
    internal static (float a, float b) Corners((float backLeft, float backRight, float farLeft, float farRight) d, FloorEdge e) => e switch
    {
        FloorEdge.Front => (d.farLeft, d.farRight),
        FloorEdge.Right => (d.backRight, d.farRight),
        FloorEdge.Left => (d.backLeft, d.farLeft),
        _ => (float.NaN, float.NaN),
    };

    /// <summary>Whether a walker steps off a bare stair's exit edge at <paramref name="edge"/> (walked off on
    /// <paramref name="outward"/>, at <paramref name="height"/>) onto the ground: where a floor laid off it would land
    /// (<see cref="Exit"/>, the one rule, its corners within a step under the walk and up to <paramref name="over"/> over it: a
    /// rise at a stair's low edge, whose slope meets the ground; a step at its high edge). The ground the floor would stand on
    /// is the ground the walker steps onto. <paramref name="off"/>: the ground less the walking height at the far corner
    /// furthest from the band, for the line.</summary>
    /// <para>With <paramref name="dry"/> (a foot's: RoadWater.BuiltDry), the exit's ground must be built dry at both its
    /// corners; <paramref name="wet"/> where an edge lands but none of them dry. <paramref name="off"/> is then read at the exit's
    /// lower corner, the ground the walker steps onto there: read off another edge, a foot level and dry on its right side at
    /// 31 m was judged by its far left corner at 29 m, wet.</para>
    internal static bool StairStepsOff(Vector2 edge, Vector2 outward, float height, float width, float? over, Func<float, float, float> ground,
        out float off, Func<float, bool>? dry, out bool wet)
    {
        var d = FloorDrops(edge, outward, height, width, ground);
        StepsOff(edge, outward, height, width, over, ground, out off);
        bool Dry(float a, float b) => (float.IsNaN(a) || dry!(height - a)) && (float.IsNaN(b) || dry!(height - b));
        FloorEdge exit = Exit(d, over, null, dry == null ? null : Dry, width);
        wet = exit == FloorEdge.None && dry != null && Exit(d, over, null, null, width) != FloorEdge.None;
        if (exit == FloorEdge.None) return false;
        var (ea, eb) = Corners(d, exit);
        off = -(float.IsNaN(ea) ? eb : float.IsNaN(eb) ? ea : Mathf.Max(ea, eb));
        return true;
    }

    /// <summary><see cref="StairStepsOff(Vector2, Vector2, float, float, float, Func{float, float, float}, out float, Func{float, bool}, out bool)"/>
    /// with no water asked.</summary>
    internal static bool StairStepsOff(Vector2 edge, Vector2 outward, float height, float width, float? over, Func<float, float, float> ground, out float off) =>
        StairStepsOff(edge, outward, height, width, over, ground, out off, null, out _);

    /// <summary>The rule's case off an exit edge for a floor's four corners' drops (<see cref="FloorDrops"/>): a floor where it
    /// lands (<see cref="Exit"/>); else, of the far corners not within a step, their case (where two read different cases, the
    /// gentler's, <see cref="Gentler"/>), and with both far corners within a step (or not read), of the back corners not
    /// within one. <paramref name="disagree"/> where the far corners read different cases. NaN corners (no ground read) are
    /// left out. The one owner of staircase ends (docs/OWNERS.md).</summary>
    public static Case Choose((float backLeft, float backRight, float farLeft, float farRight) d, out bool disagree,
        float width = StairWidth.TwoStairsMetres)
    {
        disagree = !float.IsNaN(d.farLeft) && !float.IsNaN(d.farRight) && CaseOf(d.farLeft) != CaseOf(d.farRight);
        if (Exit(d, width: width) != FloorEdge.None) return Case.Floor;
        static bool Off(float v) => !float.IsNaN(v) && CaseOf(v) != Case.Floor;
        if (Off(d.farLeft) && Off(d.farRight)) return CaseOf(Gentler(d.farLeft, d.farRight));
        if (Off(d.farLeft)) return CaseOf(d.farLeft);
        if (Off(d.farRight)) return CaseOf(d.farRight);
        if (Off(d.backLeft) && Off(d.backRight)) return CaseOf(Gentler(d.backLeft, d.backRight));
        if (Off(d.backLeft)) return CaseOf(d.backLeft);
        if (Off(d.backRight)) return CaseOf(d.backRight);
        return Case.Floor;
    }

    /// <summary>Of two corners' drops (<see cref="Drops"/>) the gentler: the one nearer level (the first where they are as near),
    /// the other where one is NaN (no ground read), NaN where both are. The one combine of two corners: the rule's case where they
    /// differ (<see cref="Choose"/>), and the ground ahead of a top that gates its finish (<see cref="OverAhead"/>).</summary>
    public static float Gentler(float left, float right) =>
        float.IsNaN(left) ? right : float.IsNaN(right) ? left : FloatBits.Abs(left) <= FloatBits.Abs(right) ? left : right;

    /// <summary>How far the ground ahead of an exit edge at <paramref name="edge"/> stands over its walking height
    /// <paramref name="height"/>: read at the two far corners of the floor it would take (<see cref="Corners"/>, a floor out),
    /// the gentler of the two (<see cref="Gentler"/>). The one reading of the ground ahead of a top, for the search's arrival
    /// and a road top's finish; each keeps its own band. The one owner of staircase ends (docs/OWNERS.md).</summary>
    public static float OverAhead(Vector2 edge, Vector2 dir, float height, float width, Func<float, float, float> ground)
    {
        var (l, r) = Drops(edge, dir, height, width, ground);
        return -Gentler(l, r);
    }

    /// <summary>The rule's case off an exit edge at <paramref name="edge"/> (<see cref="Drops"/>, <see cref="Choose"/>).</summary>
    public static Case At(Vector2 edge, Vector2 dir, float height, float width, Func<float, float, float> ground) =>
        Choose(FloorDrops(edge, dir, height, width, ground), out _, width);

    /// <summary>Whether a floor laid off an exit edge lands (<see cref="Exit"/>, the one rule: one of its free edges with both
    /// corners within a step of the ground). For a floor already laid, from its back edge: its own corners.</summary>
    /// <param name="onward">The edge carrying the walk on to a stair down laid off the floor, its exit (<see cref="Exit"/>).</param>
    /// <param name="depth">Its depth along the walk: a floor's, or a wide staircase's square end landing's (<see cref="SquareEndDepth"/>).</param>
    public static bool Lands(Vector2 edge, Vector2 dir, float height, float width, Func<float, float, float> ground, FloorEdge onward = FloorEdge.None,
        float depth = StairLayout.PieceRun) =>
        Exit(FloorDrops(edge, dir, height, width, ground, depth), onward: onward, width: width, depth: depth) != FloorEdge.None;

    /// <summary>Whether a walker steps off an edge onto the ground by the one rule (<see cref="EdgeIn"/>): BOTH its corners
    /// within a step under it and no more than <paramref name="over"/> over it (a step; a rise at a stair's low edge, whose slope
    /// meets the ground). The corners are <see cref="Drops"/>' from <paramref name="edge"/>: off a stair's edge, where a floor
    /// off it would stand, a floor's size out; for a floor's own edge, the caller passes the edge a floor's size back, so they
    /// are its own two corners. A floor's edge is read at its corners, never at its middle: by the mean of the two, a floor
    /// with its far corners 0.41 m under and 0.61 m over the ground read level; by either corner, a cave's approach's top floor
    /// 0.16 m over the ground at one far corner and 0.6-0.8 m round the rest of it was stepped off at that corner's tip.
    /// <paramref name="off"/>: the ground less the walking height at the corner furthest from the band.</summary>
    public static bool StepsOff(Vector2 edge, Vector2 outward, float height, float length, float? over, Func<float, float, float> ground, out float off)
    {
        var (l, r) = Drops(edge, outward, height, length, ground);
        off = float.NaN;
        float worst = -1f;
        if (!float.IsNaN(l))
        {
            float miss = InBand(l, over) ? 0f
                : Mathf.Min(FloatBits.Abs(StairLayout.PastStep(l, 0f)), FloatBits.Abs(over is float o ? l + o : StairLayout.PastStep(-l, 0f)));
            if (miss > worst) { worst = miss; off = -l; }
        }
        if (!float.IsNaN(r))
        {
            float miss = InBand(r, over) ? 0f
                : Mathf.Min(FloatBits.Abs(StairLayout.PastStep(r, 0f)), FloatBits.Abs(over is float o ? r + o : StairLayout.PastStep(-r, 0f)));
            if (miss > worst) { worst = miss; off = -r; }
        }
        return EdgeIn(l, r, over);
    }

    /// <summary>Whether a stair's low edge at <paramref name="edge"/> (walked off on <paramref name="dir"/>) meets the ground:
    /// its middle, the mean of its two corners' drops (<see cref="Drops"/> from <paramref name="edge"/>, one corner where the
    /// other is not read), within a step under it and up to a rise over it (its slope meets it: a foot is sunk a rise on
    /// purpose). A stair down's low end, as its finish is accepted (StairLayout.TerminalExit.StepsDownOnto) and as the end
    /// reader reads one laid past a top's last stair, one reading for both. <paramref name="off"/>: the ground less the walking
    /// height at the middle.</summary>
    public static bool MeetsLowEdge(Vector2 edge, Vector2 dir, float height, float width, Func<float, float, float> ground) =>
        StairEdgeMeets(edge, dir, height, width, StairLayout.PieceRise, ground, out _);

    /// <summary>A stair's edge read by its middle (<see cref="MeetsLowEdge"/>'s reading), within a step under it and up to
    /// <paramref name="over"/> over it.</summary>
    private static bool StairEdgeMeets(Vector2 edge, Vector2 dir, float height, float width, float? over, Func<float, float, float> ground, out float off)
    {
        var (l, r) = Drops(edge, dir, height, width, ground);
        float d = float.IsNaN(l) ? r : float.IsNaN(r) ? l : (l + r) / 2f;
        off = -d;
        return !float.IsNaN(d) && InBand(d, over);
    }

    /// <summary>Whether a walk at <paramref name="height"/> carries on onto a walked piece at <paramref name="q"/>: the one
    /// test of it, for the walk graph (<see cref="Foot.Meets"/>), a staircase end joined onto another piece (the verdict that
    /// the end is walked off) and the railing's open edges. The piece is a footprint (<paramref name="back"/> edge's middle,
    /// <paramref name="dir"/>, <paramref name="right"/>, <paramref name="depth"/> along, <paramref name="across"/>),
    /// <paramref name="margin"/> off it at most, and its walking SURFACE at <paramref name="q"/> (a stair's rises over its run
    /// from <paramref name="surfaceAtBack"/>) is one a walker steps to from <paramref name="height"/>
    /// (<see cref="StairLayout.Walkable"/>, the one owner of a walker's step). The one owner of is this edge walked across
    /// (rails, stair ends) (docs/OWNERS.md).</summary>
    internal static bool Walks(Vector2 back, Vector2 dir, Vector2 right, float depth, float across, float surfaceAtBack, bool stair,
        Vector2 q, float height, float margin)
    {
        float along = Vector2.Dot(q - back, dir);
        float surface = surfaceAtBack + (stair ? StairLayout.PieceRise * along / depth : 0f);
        return StairLayout.OnFootprint(back, dir, right, depth, across, q, margin) && StairLayout.Walkable(surface, height);
    }

    /// <summary>A walked piece's footprint and its walking height along it.</summary>
    internal sealed class Foot
    {
        public readonly StairPiece Piece;
        public readonly Vector2 Back, Dir, Right;
        public readonly float Across, Depth, Height;
        public readonly bool Stair, Floor;
        public Foot(StairPiece piece)
        {
            Piece = piece;
            var (back, heading, across, depth, height) = StairLayout.Footprint(piece);
            Back = back; Dir = StairLayout.Forward(heading); Right = StairLayout.Right(heading);
            Across = across; Depth = depth; Height = height; Stair = piece.Kind == StairPieceKind.Stair; Floor = piece.Kind == StairPieceKind.Landing;
            Centre = new Vector2(piece.Position.x, piece.Position.z);
        }
        /// <summary>Its middle, on the map.</summary>
        public readonly Vector2 Centre;
        private Func<float, float, float>? m_groundOf;
        private float m_ground;
        /// <summary>The ground under its middle, read once per ground.</summary>
        public float GroundUnder(Func<float, float, float> ground)
        {
            if (!ReferenceEquals(ground, m_groundOf)) { m_ground = ground(Piece.Position.x, Piece.Position.z); m_groundOf = ground; }
            return m_ground;
        }
        public Vector2 At(float along, float side) => Back + Dir * along + Right * side;
        public float Walk(float along) => Height + (Stair ? StairLayout.PieceRise * along / Depth : 0f);
        public (float along, float side) Local(Vector2 q) { Vector2 d = q - Back; return (Vector2.Dot(d, Dir), Vector2.Dot(d, Right)); }
        /// <summary>Whether a walker at <paramref name="height"/> steps onto this piece at <paramref name="q"/> (<see cref="Walks"/>):
        /// within its own staircase's walk and off a staircase end onto another's piece alike.</summary>
        public bool Covers(Vector2 q, float height) => Walks(Back, Dir, Right, Depth, Across, Height, Stair, q, height, 0f);
        /// <summary>Whether this stair is sunk in <paramref name="ground"/> on purpose, a foot's (<see cref="Read"/>): its high edge no
        /// more than a step over the ground there (at or under it), and its low edge more than a step under it across its middle
        /// and both sides. Both one-sided bands of the step, not a walk between two heights.</summary>
        private static readonly float[] s_sunkSides = { 0f, -0.8f, 0.8f };

        public bool Sunk(Func<float, float, float> ground)
        {
            Vector2 hi = At(Depth, 0f);
            float g = ground(hi.x, hi.y);
            if (float.IsNaN(g) || !StairLayout.WithinStepOver(Walk(Depth), g)) return false;
            for (int i = 0; i < s_sunkSides.Length; i++)
            {
                Vector2 lo = At(0f, s_sunkSides[i] * Across / 2f);
                float gl = ground(lo.x, lo.y);
                if (!float.IsNaN(gl) && StairLayout.WithinStepUnder(Walk(0f), gl)) return false;
            }
            return true;
        }
        /// <summary>Three points along an edge (0 front, 1 back, 2 left, 3 right), its way out, the walking heights there and
        /// its length.</summary>
        public FootEdge Edge(int e)
        {
            if (e <= 1)
            {
                float along = e == 0 ? Depth : 0f;
                float h = Walk(along);
                return new FootEdge(
                    At(along, -0.8f * Across / 2f),
                    At(along, 0f * Across / 2f),
                    At(along, 0.8f * Across / 2f),
                    e == 0 ? Dir : -Dir,
                    h, h, h, Across);
            }
            float sd = e == 3 ? 1f : -1f;
            float a0 = 0.1f * Depth, a1 = 0.5f * Depth, a2 = 0.9f * Depth;
            return new FootEdge(
                At(a0, sd * Across / 2f),
                At(a1, sd * Across / 2f),
                At(a2, sd * Across / 2f),
                Right * sd,
                Walk(a0), Walk(a1), Walk(a2), Depth);
        }
        /// <summary>Whether a walker steps between this piece and <paramref name="other"/> either way (<see cref="Meets"/>).</summary>
        public bool Joins(Foot other) => Meets(other) || other.Meets(this);
        /// <summary>Whether a walker on this piece steps across one of its edges onto <paramref name="other"/>.</summary>
        public bool Meets(Foot other)
        {
            // Edge(e)'s three points each, read in place (no arrays: the layout search asks this on every level run it ends).
            for (int e = 0; e < 4; e++)
                for (int i = 0; i < 3; i++)
                {
                    float k = i == 0 ? -0.8f : i == 1 ? 0f : 0.8f;
                    Vector2 at, o;
                    float h;
                    if (e <= 1)
                    {
                        float along = e == 0 ? Depth : 0f;
                        at = At(along, k * Across / 2f);
                        o = e == 0 ? Dir : -Dir;
                        h = Walk(along);
                    }
                    else
                    {
                        float sd = e == 3 ? 1f : -1f;
                        float a = (i == 0 ? 0.1f : i == 1 ? 0.5f : 0.9f) * Depth;
                        at = At(a, sd * Across / 2f);
                        o = Right * sd;
                        h = Walk(a);
                    }
                    if (other.Covers(at + o * StairLayout.EndReach, h)) return true;
                }
            return false;
        }
    }

    internal readonly struct FootEdge
    {
        public readonly Vector2 P0, P1, P2, Outward;
        public readonly float H0, H1, H2, Length;
        public FootEdge(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 outward, float h0, float h1, float h2, float length) =>
            (P0, P1, P2, Outward, H0, H1, H2, Length) = (p0, p1, p2, outward, h0, h1, h2, length);
        public Vector2 At(int i) => i == 0 ? P0 : i == 1 ? P1 : P2;
        public float Height(int i) => i == 0 ? H0 : i == 1 ? H1 : H2;
    }

    private static bool CoveredByOther(List<Foot> walked, List<Foot> buried, Foot self, Vector2 probe, float height)
    {
        for (int i = 0; i < walked.Count; i++)
        {
            Foot w = walked[i];
            if (!ReferenceEquals(w, self) && !buried.Contains(w) && w.Covers(probe, height)) return true;
        }
        return false;
    }

    /// <summary>The edge <paramref name="e"/> (0 front, 1 back) of the row lane piece <paramref name="p"/> stands in, at a
    /// staircase <paramref name="width"/> wide (StairLanes: pieces of one kind and heading on one height, back edges on one
    /// line, within the staircase's width of it): its middle and its length across the row. Null where a lane's edge there is
    /// walked on across (onto another walked piece): no whole-width opening.</summary>
    private static (Vector2 middle, float length)? RowEdge(Foot p, int e, List<Foot> walked, List<Foot> buried, float width)
    {
        float lo = -p.Across / 2f, hi = p.Across / 2f;
        for (int i = 0; i < walked.Count; i++)
        {
            Foot f = walked[i];
            if (ReferenceEquals(f, p) || buried.Contains(f) || f.Stair != p.Stair || Vector2.Dot(f.Dir, p.Dir) < 0.999f
                || FloatBits.Abs(f.Height - p.Height) > 0.01f) continue;
            var (along, side) = p.Local(f.Back);
            if (FloatBits.Abs(along) > 0.01f || FloatBits.Abs(side) >= width) continue;
            FootEdge fe = f.Edge(e);
            Vector2 middle = fe.P1 + fe.Outward * StairLayout.EndReach;
            if (CoveredByOther(walked, buried, f, middle, fe.H1)) return null;
            lo = Mathf.Min(lo, side - f.Across / 2f);
            hi = Mathf.Max(hi, side + f.Across / 2f);
        }
        float alongEdge = e == 0 ? p.Depth : 0f;
        return (p.At(alongEdge, (lo + hi) / 2f), hi - lo);
    }

    /// <summary>The side <paramref name="e"/> (2 left, 3 right) of floor <paramref name="p"/> as a whole side of a wide staircase's
    /// square end landing (<see cref="StraightOnOnly"/>, <see cref="SquareEndDepth"/>): <paramref name="p"/> and the floors of the
    /// rows behind it in its lane (StairWidth.SquareRows in all; each level with it, one heading, a floor's depth behind the one
    /// before), their sides free too, together as deep as the staircase is wide: its middle and length. Null where there are
    /// not as many: a single row's side is no way off.</summary>
    private static (Vector2 middle, float length)? SquareSide(Foot p, int e, List<Foot> walked, List<Foot> buried, float width)
    {
        int rows = StairWidth.Of(width).SquareRows;
        if (p.Stair || rows < 2 || rows * p.Depth < width - 1e-3f) return null;
        float sd = e == 3 ? 1f : -1f;
        Foot last = p;
        for (int k = 1; k < rows; k++)
        {
            Foot? behind = null;
            for (int i = 0; i < walked.Count; i++)
            {
                Foot q = walked[i];
                if (ReferenceEquals(q, p) || buried.Contains(q) || q.Stair || Vector2.Dot(q.Dir, p.Dir) < 0.999f
                    || FloatBits.Abs(q.Height - p.Height) > 0.01f) continue;
                var (along, side) = last.Local(q.Back);
                if (FloatBits.Abs(along + last.Depth) > 0.01f || FloatBits.Abs(side) > 0.01f) continue;
                behind = q;
                break;
            }
            if (behind == null) return null;
            FootEdge fe = behind.Edge(e);
            Vector2 middle = fe.P1 + fe.Outward * StairLayout.EndReach;
            if (CoveredByOther(walked, buried, behind, middle, fe.H1)) return null;
            last = behind;
        }
        return (p.At((2 - rows) * p.Depth / 2f, sd * p.Across / 2f), rows * p.Depth);
    }

    /// <summary>How many steps along the walk each of its units (<see cref="Read"/>: a row's lanes, else a walked piece) lies
    /// from <paramref name="start"/> (its neighbours, the units its pieces' edges step onto, <see cref="Foot.Meets"/>); -1 where
    /// the walk does not reach it.</summary>
    private static int[] Hops(List<int>[] next, int start)
    {
        var hops = new int[next.Length];
        for (int i = 0; i < hops.Length; i++) hops[i] = -1;
        var queue = new Queue<int>(next.Length);
        hops[start] = 0; queue.Enqueue(start);
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            List<int> adj = next[i];
            for (int k = 0; k < adj.Count; k++)
            {
                int j = adj[k];
                if (hops[j] < 0) { hops[j] = hops[i] + 1; queue.Enqueue(j); }
            }
        }
        return hops;
    }

    /// <summary>How deep the room beyond a staircase end's exit reaches (<see cref="RoomBeyond"/>): one road width.</summary>
    public const float BeyondDepth = RoadConstants.RoadWidth;

    /// <summary>The gap's words for an end stepped off with no room beyond (<see cref="RoomBeyond"/>).</summary>
    internal const string NoRoomBeyond = "no room beyond its exit";

    /// <summary>Whether <paramref name="q"/> stands on one of a staircase's own walked pieces' footprints, its sunk ones
    /// (<paramref name="buried"/>, under the ground a walker crosses over them) aside.</summary>
    private static bool UnderOwn(Vector2 q, List<Foot> own, List<Foot> buried)
    {
        foreach (Foot f in own)
            if (!buried.Contains(f) && StairLayout.OnFootprint(f.Back, f.Dir, f.Right, f.Depth, f.Across, q, 0f)) return true;
        return false;
    }

    /// <summary>Whether one of a staircase's own walked pieces stands in the way of a walker at <paramref name="q"/> walking at
    /// <paramref name="walk"/> (<see cref="RoomBeyond"/>): on its footprint (<see cref="UnderOwn"/>), neither walked on level with
    /// the walk (within a step: the walk goes on onto it) nor overhead with a player's height under it (RoadRockPolicy.PlayerHeight,
    /// a rise for its own depth: a flight's upper run passing over).</summary>
    private static bool InTheWay(Vector2 q, float walk, List<Foot> own, List<Foot> buried)
    {
        foreach (Foot f in own)
        {
            if (buried.Contains(f) || !StairLayout.OnFootprint(f.Back, f.Dir, f.Right, f.Depth, f.Across, q, 0f)) continue;
            float there = f.Walk(Mathf.Clamp(Vector2.Dot(q - f.Back, f.Dir), 0f, f.Depth));
            if (StairLayout.Walkable(there, walk) || there - StairLayout.PieceRise >= walk + RoadRockPolicy.PlayerHeight) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a walker stepping off a staircase end at <paramref name="edge"/>
    /// (walked off along <paramref name="outward"/> at <paramref name="height"/>) has room beyond it, judged along the way off the
    /// end reader found (<see cref="Read"/>: this edge, front or side, or the road met there), not straight ahead of the exit: a
    /// zone <paramref name="depth"/> deep (<see cref="BeyondDepth"/>, one road width, less the floors laid past the last stair that
    /// carry the walk out to it) free of the staircase's own pieces (but its sunk ones); where no road is met
    /// (<paramref name="onRoad"/> false), its ground by its rise over the zone (not metre to metre: the finished mesh has single
    /// metres past the cap on walkable ground): at each metre out, and at its far side, within the road's grade cap
    /// (RoadRules.GradeCap) over the distance walked from the edge, a step's tolerance aside (StairLayout.Walkable), measured from
    /// the ground the walker steps onto (<paramref name="stoodOn"/>: the end reader's own step-off read, not asked again; the walk
    /// where not read), at a top and a foot alike. Measured from the walk, a foot sunk up to a rise in the ground (its low edge's
    /// slope meeting it) would pass ground falling 2.6 m in 4 m past it and refuse ground rising 0.7 m; read at the far side
    /// alone, a deck flight's foot over its sunk row in the rock at -4584,42,-4783 (the ground rising 1.45 m in a floor's size
    /// past its edge, then levelling) would be kept. Where a road is met the road is judged by its own planning (the road owns its grade), not
    /// here. Ground not known there (NaN) is left out. The bodies laid in that zone (other staircases', structures', railings) are
    /// the keep-out's (StairKeepOut, RoadStairRuns.Blocked). The one owner of staircase ends (docs/OWNERS.md).
    /// </summary>
    internal static bool RoomBeyond(Vector2 edge, Vector2 outward, float height, float stoodOn, float depth, bool onRoad,
        Func<float, float, float> ground, RoadRules rules, List<Foot> own, List<Foot> buried, out string? why)
    {
        why = null;
        if (depth <= 1e-3f) return true;
        int metres = Mathf.CeilToInt(depth - 1e-3f);
        for (int m = 1; m <= metres; m++)
        {
            Vector2 q = edge + outward * Mathf.Min(m, depth);
            if (InTheWay(q, height, own, buried)) { why = FormattableString.Invariant($"its own piece at ({q.x:F1}, {q.y:F1})"); return false; }
        }
        if (onRoad) return true;
        float from = float.IsNaN(stoodOn) ? height : stoodOn;
        for (int m = 1; m <= metres; m++)
        {
            float d = Mathf.Min(m, depth);
            Vector2 q = edge + outward * d;
            float off = ground(q.x, q.y) - from;
            if (float.IsNaN(off) || StairLayout.Walkable(Mathf.Max(0f, FloatBits.Abs(off) - rules.GradeCap * d), 0f)) continue;
            why = FormattableString.Invariant($"ground {off:+0.00;-0.00} m off the ground stepped onto {d:F1} m out at ({q.x:F1}, {q.y:F1}), over the road's cap");
            return false;
        }
        return true;
    }

    /// <summary>The walking boxes of the room beyond an exit (<see cref="RoomBeyond"/>'s zone, <paramref name="depth"/> deep, the
    /// exit's width): one per metre, the walking box a floor there would have (StairLayout.ClearanceOf: from just over the ground
    /// to a walker's headroom over it), standing on the ground along its middle (the walk at the edge where it is not known).
    /// Null where it has no depth.</summary>
    internal static StairClearance[]? BeyondBoxes(Vector2 edge, Vector2 outward, float height, float length, float depth, Func<float, float, float> ground)
    {
        int metres = Mathf.CeilToInt(depth - 1e-3f);
        if (metres <= 0) return null;
        var boxes = new StairClearance[metres];
        float heading = StairLayout.Bearing(edge, edge + outward), across = Mathf.Max(StairLayout.PieceRun, length);
        for (int m = 0; m < metres; m++)
        {
            float from = m, to = Mathf.Min(m + 1f, depth);
            Vector2 start = edge + outward * from, mid = edge + outward * ((from + to) / 2f);
            float g = ground(mid.x, mid.y);
            boxes[m] = StairLayout.ClearanceOf(false, start, outward, heading, float.IsNaN(g) ? height : g, across, to - from, 0);
        }
        return boxes;
    }

    /// <summary>How far apart two walked pieces' middles may be and still join along the walk: two runs, a piece's and the next's
    /// (<see cref="Read"/>'s walk and <see cref="LevelRuns"/>'s level runs both join by it).</summary>
    internal const float WalkJoinReach = 2f * StairLayout.PieceRun;

    /// <summary>
    /// Both ends of <paramref name="run"/> (From's, then To's) read on <paramref name="ground"/>; <paramref name="others"/>, the
    /// walked pieces of the staircases meeting it end to end (StairStructures.MetAtEnds).
    /// </summary>
    public static List<End> Read(StairRun run, Func<float, float, float> ground, RoadRules rules, IReadOnlyList<StructurePiece>? others = null)
    {
        var ends = new List<End>(2);
        var walked = new List<Foot>(run.Pieces.Count);
        var walkedPieces = new List<StairPiece>(run.Pieces.Count);
        for (int i = 0; i < run.Pieces.Count; i++)
        {
            StructurePiece sp = run.Pieces[i];
            if (!sp.Walked) continue;
            StairPiece piece = StairRun.PieceOf(sp);
            walkedPieces.Add(piece);
            walked.Add(new Foot(piece));
        }
        if (walked.Count == 0) return ends;
        var beside = others != null && others.Count > 0 ? new List<Foot>(others.Count) : new List<Foot>(0);
        if (others != null)
        {
            for (int i = 0; i < others.Count; i++)
                if (others[i].Walked) beside.Add(new Foot(StairRun.PieceOf(others[i])));
        }
        // The finished ground under the roads, where the ground is read with the roads on it (WithRoads): a road is met only
        // where a walker stands on it (OnARoad).
        Func<float, float, float>? under = (ground.Target as OnRoads)?.Under;
        StairEnd[] meets = run.Ends;
        // The walk: each piece's neighbours, and each end's first piece (the one nearest where the end was recorded).
        var next = new List<int>[walked.Count];
        for (int i = 0; i < walked.Count; i++) next[i] = new List<int>(4);
        for (int i = 0; i < walked.Count; i++)
        {
            Foot wi = walked[i];
            for (int j = i + 1; j < walked.Count; j++)
            {
                Foot wj = walked[j];
                if (Vector2.Distance(wi.Centre, wj.Centre) <= WalkJoinReach && (wi.Meets(wj) || wj.Meets(wi)))
                {
                    next[i].Add(j);
                    next[j].Add(i);
                }
            }
        }
        // The walk's units: a staircase wider than a stair is read row by row, a row's lanes one unit (StairLayout.LaneRows,
        // StairLanes: its lanes side by side, one walk), every other walked piece (a 2 m staircase's every piece, a turn's
        // filler, a lone floor) a unit of its own. The walk steps from unit to unit: read piece by piece, it would step across a
        // row's lanes as well as along them, so a row's far lane would stand a hop further than its near one, and the order of a
        // 4 m end's pieces would turn on float noise. A 2 m staircase's units are its pieces, by construction.
        var (laneWalks, laneRows) = StairLayout.LaneRows(walkedPieces, run.Width);
        var unitOf = new int[walked.Count];
        for (int i = 0; i < unitOf.Length; i++) unitOf[i] = -1;
        var units = new List<List<int>>(walked.Count);
        for (int r = 0; r < laneRows.Count; r++)
        {
            List<int> row = laneRows[r];
            if (row.Count <= 1) continue;
            bool free = true;
            for (int k = 0; k < row.Count; k++) if (unitOf[row[k]] >= 0) { free = false; break; }
            if (!free) continue;
            int id = units.Count;
            var sortedRow = new List<int>(row.Count);
            for (int k = 0; k < row.Count; k++) { unitOf[row[k]] = id; sortedRow.Add(row[k]); }
            sortedRow.Sort();
            units.Add(sortedRow);
        }
        for (int i = 0; i < walked.Count; i++) if (unitOf[i] < 0) { unitOf[i] = units.Count; units.Add(new List<int>(1) { i }); }
        var unitNext = new List<int>[units.Count];
        for (int u = 0; u < units.Count; u++)
        {
            var adj = new List<int>(4);
            List<int> members = units[u];
            for (int m = 0; m < members.Count; m++)
            {
                List<int> ni = next[members[m]];
                for (int k = 0; k < ni.Count; k++)
                {
                    int v = unitOf[ni[k]];
                    if (v != u && !adj.Contains(v)) adj.Add(v);
                }
            }
            adj.Sort();
            unitNext[u] = adj;
        }
        var unitCentres = new Vector2[units.Count];
        for (int u = 0; u < units.Count; u++)
        {
            List<int> members = units[u];
            Vector2 s = new(0f, 0f);
            for (int m = 0; m < members.Count; m++) s += walked[members[m]].Centre;
            unitCentres[u] = s * (1f / members.Count);
        }
        // An end recorded on the edge between two units (a deck flight's foot on its sunk stair's high edge, StructureEnds.ShortFlight:
        // the stair under the road and the one off it equally near) is the outer one's: of the pieces as near, the one furthest from
        // the other end. Read by the nearer alone, a two-row flight's foot fell on float noise onto its top row, and its top was
        // read off the sunk row, "2 stairs down" laid past it and a gap off the deck.
        int FirstOf(int n)
        {
            Vector2 meetN = meets[n].Meet, meetOther = meets[1 - n].Meet;
            float near = float.PositiveInfinity;
            for (int i = 0; i < walked.Count; i++)
            {
                float d = Vector2.Distance(walked[i].Centre, meetN);
                if (d < near) near = d;
            }
            float limit = near + 0.01f;
            int bestIdx = -1;
            float bestFar = float.NegativeInfinity;
            for (int i = 0; i < walked.Count; i++)
            {
                if (Vector2.Distance(walked[i].Centre, meetN) > limit) continue;
                float far = Vector2.Distance(walked[i].Centre, meetOther);
                if (bestIdx < 0 || far > bestFar) { bestIdx = i; bestFar = far; }
            }
            return unitOf[bestIdx];
        }
        int first0 = FirstOf(0), first1 = FirstOf(1);
        int[] hops0 = Hops(unitNext, first0), hops1 = Hops(unitNext, first1);
        // From each end inward, unit by unit: the units furthest along the walk from the other end first (a crest's two stairs
        // or a stair down laid past the point the end was recorded at come before the stair they are laid off), then nearest
        // where the end was recorded; where the walk does not join the two ends, by distance from where the end was recorded,
        // as laid.
        bool joined = hops0[first1] >= 0;
        List<int> Order(int n, int[] otherHops)
        {
            Vector2 meetN = meets[n].Meet;
            var list = new List<int>(units.Count);
            if (joined)
            {
                for (int u = 0; u < units.Count; u++) if (otherHops[u] >= 0) list.Add(u);
                list.Sort((a, b) =>
                {
                    int c = otherHops[b].CompareTo(otherHops[a]);
                    if (c != 0) return c;
                    c = Vector2.Distance(unitCentres[a], meetN).CompareTo(Vector2.Distance(unitCentres[b], meetN));
                    return c != 0 ? c : a.CompareTo(b);
                });
            }
            else
            {
                for (int u = 0; u < units.Count; u++) list.Add(u);
                list.Sort((a, b) =>
                {
                    int c = Vector2.Distance(unitCentres[a], meetN).CompareTo(Vector2.Distance(unitCentres[b], meetN));
                    return c != 0 ? c : a.CompareTo(b);
                });
            }
            return list;
        }
        List<int> order0 = Order(0, hops1), order1 = Order(1, hops0);
        float Mean(List<int> unitSeq)
        {
            double sum = 0;
            int cnt = 0;
            for (int k = 0; k < unitSeq.Count && cnt < 3; k++)
            {
                List<int> members = units[unitSeq[k]];
                for (int m = 0; m < members.Count && cnt < 3; m++)
                {
                    sum += walked[members[m]].Piece.Position.y;
                    cnt++;
                }
            }
            return (float)(sum / cnt);
        }
        float mean0 = Mean(order0), mean1 = Mean(order1);
        for (int n = 0; n < 2; n++)
        {
            List<int> unitSeq = n == 0 ? order0 : order1;
            // The higher end is the top; level (a run of a stair or two), To's.
            float mine = n == 0 ? mean0 : mean1, other = n == 0 ? mean1 : mean0;
            var end = new End { Top = mine > other || mine == other && n == 1 };
            var buried = new List<Foot>();
            bool AllStairs(int u)
            {
                List<int> members = units[u];
                for (int m = 0; m < members.Count; m++) if (!walked[members[m]].Stair) return false;
                return true;
            }
            int unitStart = 0;
            if (!end.Top)
                // A foot's stairs sunk under the ground on purpose: their high edge at or under it (a road's surface where its
                // road comes onto it, WithRoads), within a step, and their low edge under it by more than a step (their slope
                // in the ground). A walker steps off onto the ground over them. A stair on ground cut to just under its walk
                // (StairStructures.CutFloor) is walked, not sunk: read as sunk, the foot at -3088.6,920.6, level with its
                // road, would be read off the stair above it, a rise over the road. Sunk is under the ground across its low edge,
                // its middle and both sides (where its edges are read, Foot.Edge): a stair cut into a bank on one side, the
                // ground falling away on the other, is walked off that side, not sunk (read at its middle alone, a foot's
                // stair down cut into a side slope would read sunk and the foot off the stair above it, a gap). A row is
                // sunk with every lane of it sunk.
                while (unitSeq.Count - unitStart > 1 && AllStairs(unitSeq[unitStart]))
                {
                    List<int> firstMembers = units[unitSeq[unitStart]];
                    bool allSunk = true;
                    for (int m = 0; m < firstMembers.Count; m++)
                        if (!walked[firstMembers[m]].Sunk(ground)) { allSunk = false; break; }
                    if (!allSunk) break;
                    for (int m = 0; m < firstMembers.Count; m++) buried.Add(walked[firstMembers[m]]);
                    unitStart++;
                }
            // The last stair: from the end inward, the first stair row whose exit edge (its high edge at a top, its low edge at
            // a foot) faces out of the staircase, past the next unit; every floor and stair before it is laid past it, counted
            // piece by piece (a 4 m row of floors is two floors). The end is the row's exit edge's middle.
            int last = -1;
            for (int k = unitStart; k < unitSeq.Count && last < 0; k++)
            {
                List<int> members = units[unitSeq[k]];
                if (!AllStairs(unitSeq[k]))
                {
                    for (int m = 0; m < members.Count; m++) if (walked[members[m]].Floor) end.FloorsPast++;
                    continue;
                }
                Foot p = walked[members[0]];
                bool outFront = k + 1 >= unitSeq.Count || Vector2.Dot(unitCentres[unitSeq[k]] - unitCentres[unitSeq[k + 1]], p.Dir) > 0f;
                if (end.Top ? outFront : !outFront) last = k;
                else end.StairsPast += members.Count;
            }
            var lastRow = last >= 0 ? new List<Foot>(units[unitSeq[last]].Count) : new List<Foot>(0);
            if (last >= 0)
            {
                List<int> lastMembers = units[unitSeq[last]];
                for (int m = 0; m < lastMembers.Count; m++) lastRow.Add(walked[lastMembers[m]]);
                Foot s = lastRow[0];
                float along = end.Top ? s.Depth : 0f;
                float mid = lastRow.Count < 2 ? 0f : Vector2.Dot(StairLanes.Joined(laneWalks, lastMembers).Back - s.Back, s.Right);
                Vector2 edge = s.At(along, mid), outward = end.Top ? s.Dir : -s.Dir;
                end.Edge = new Vector3(edge.x, s.Walk(along), edge.y);
                float across = Mathf.Max(run.Width, s.Across);
                var drops = FloorDrops(edge, outward, s.Walk(along), across, ground);
                (end.Left, end.Right) = (drops.farLeft, drops.farRight);
                end.Rule = Choose(drops, out end.SidesDisagree, across);
            }
            // The walk off: the end's last walked unit (every lane of a row; a turn's fillers before it with the unit they
            // stand off, never alone), and the two units before it where floors or stairs are laid past the stair, across each
            // free edge (not stepped onto another of its walked pieces) by the one reader. A way off or a join off any lane of
            // it is the end's, as a walker steps off the row wherever its edge meets the ground, the road or the next staircase.
            float best = float.PositiveInfinity, walkOff = float.NaN;
            // Why the last way off found had no room beyond it (RoomBeyond), for the gap's words.
            string? cramped = null;
            // A wide staircase's exit read as its row (RowEdge, SquareSide), else the piece's own edge: where its zone beyond stands.
            (Vector2 middle, float length) ZoneEdge(Foot p, int e, Vector2 at, float length) =>
                StraightOnOnly(run.Width) && (e >= 2 ? SquareSide(p, e, walked, buried, run.Width) : RowEdge(p, e, walked, buried, run.Width))
                    is (Vector2 rm, float rl) ? (rm, rl) : (at, length);
            // How deep the zone beyond an exit at zm must reach: a road's width, less the floors laid past the last stair that
            // carry the walk out to it (a short floor run onto level ground is part of it).
            float Depth(Vector2 zm, Vector2 o, bool floorPast) =>
                floorPast && end.Edge is Vector3 le ? Mathf.Clamp(BeyondDepth - Vector2.Dot(zm - new Vector2(le.x, le.z), o), 0f, BeyondDepth) : BeyondDepth;
            bool steps = false, wet = false;
            // A way off onto the ground with no zone left to keep out of the bodies (the floors laid past reaching its depth).
            bool clearWay = false;
            var tried = new List<Foot>(6);
            int firstWalked = unitStart;
            while (firstWalked < unitSeq.Count - 1)
            {
                List<int> fm = units[unitSeq[firstWalked]];
                bool hasWalked = false;
                for (int m = 0; m < fm.Count; m++) if (walked[fm[m]].Stair || walked[fm[m]].Floor) { hasWalked = true; break; }
                if (hasWalked) break;
                firstWalked++;
            }
            for (int k = unitStart; k <= firstWalked; k++)
            {
                List<int> km = units[unitSeq[k]];
                for (int m = 0; m < km.Count; m++) tried.Add(walked[km[m]]);
            }
            if (end.FloorsPast + end.StairsPast > 1)
            {
                int stop = last < 0 ? unitSeq.Count : last;
                for (int k = firstWalked + 1; k <= firstWalked + 2 && k < stop; k++)
                {
                    List<int> km = units[unitSeq[k]];
                    for (int m = 0; m < km.Count; m++) tried.Add(walked[km[m]]);
                }
            }
            for (int ti = 0; ti < tried.Count; ti++)
            {
                Foot p = tried[ti];
                // Laid past the last stair (a floor, a stair down, a turn's filler), it is the finish the rule laid where a
                // floor off that stair would stand: read at its own corners there. The last stair itself off its edge.
                bool laidPast = last >= 0 && !lastRow.Contains(p);
                int edgeCount = p.Stair ? 2 : 4;
                for (int e = 0; e < edgeCount; e++)
                {
                    FootEdge fe = p.Edge(e);
                    Vector2 o = fe.Outward;
                    float length = fe.Length;
                    // Only a free edge is a way off: one stepped across onto another of its own walked pieces is the walk going
                    // on, not off it, onto the next staircase or its road. Read before the joins: a foot's stair sunk a rise
                    // under its road but not buried (its start pad left out over the falling ground beside it) had its high
                    // edge, stepped across onto the stair above, read "onto its road" (the road's surface level with that edge
                    // there, over the stair above), and the foot, its bottom row standing out of the ground beside the road,
                    // was kept.
                    if (CoveredByOther(walked, buried, p, fe.P1 + o * StairLayout.EndReach, fe.H1)) continue;
                    bool joinsBeside = false;
                    if (beside.Count > 0)
                    {
                        for (int ci = 0; ci < 3 && !joinsBeside; ci++)
                        {
                            Vector2 probe = fe.At(ci) + o * StairLayout.EndReach;
                            float h = fe.Height(ci);
                            for (int bi = 0; bi < beside.Count; bi++)
                                if (beside[bi].Covers(probe, h)) { joinsBeside = true; break; }
                        }
                    }
                    if (joinsBeside)
                    { end.Joined = true; steps = true; walkOff = 0f; break; }
                    // Met by its road's surface level with it, within a step, just past the edge: the walker steps onto the
                    // road, as onto the next staircase (a staircase whose road climbs steeply off its end, its start pad not
                    // laid in water, read a floor's size out on the climbing road). Only a road a walker stands on there
                    // (OnARoad, the test WithRoads asks): a road's surface left standing over its finished ground, cut away
                    // under it, is no way off.
                    // A road under the staircase's own pieces is never its walk-off (e.g. a deck flight's foot is not "onto" its
                    // road where the road starts under its third row and leaves sideways): a corner just past the
                    // edge standing on one of its own walked pieces' footprints (buried ones, a foot's sunk stairs the road runs
                    // over, aside) meets no road.
                    int onto = OntoRoadAt(in fe, under, walked, buried);
                    // And a road met is a way off only with room beyond (RoomBeyond): its own
                    // pieces out of it; the road itself, its grade and the bodies along it, is its own planning's (no walking boxes kept
                    // out for it: a deck flight's top onto its viaduct's deck walks on between the deck's own parapets).
                    if (onto >= 0)
                    {
                        var (zm, _) = ZoneEdge(p, e, fe.P1, length);
                        if (!RoomBeyond(zm, o, fe.H1, float.NaN, Depth(zm, o, laidPast && !p.Stair), onRoad: true, ground, rules, walked, buried, out string? noRoomOff))
                        { cramped ??= noRoomOff; onto = -1; }
                    }
                    // A foot's landing stands above the water, even if that refuses the route: a foot onto a road under the
                    // built-dry floor there, or onto ground under it, has no way off (RoadWater.BuiltDry: the water surface alone
                    // would leave a landing at 30.35 m standing in the shallows).
                    if (onto >= 0 && !end.Top && RoadAt(fe.At(onto) + o * StairLayout.EndReach, out float roadThere) && !RoadWater.BuiltDry(roadThere))
                    { wet = true; continue; }
                    if (onto >= 0)
                    {
                        end.Joined = true; end.OntoRoad = true; steps = true; walkOff = 0f;
                        break;
                    }
                    Vector2 middle = fe.P1 + o * StairLayout.EndReach;
                    // A staircase wider than a stair ends straight on across its whole width (StraightOnOnly): a lane's piece is
                    // read as its row (StairLanes: its lanes side by side, one walk), off the row's edge straight along the walk,
                    // never off a floor's side; a row with a lane's edge there walked on across opens no whole width.
                    Vector2 edgeMiddle = fe.P1;
                    if (StraightOnOnly(run.Width))
                    {
                        if ((e >= 2 ? SquareSide(p, e, walked, buried, run.Width) : RowEdge(p, e, walked, buried, run.Width))
                            is not (Vector2 rowMiddle, float rowLength)) continue;
                        (edgeMiddle, length) = (rowMiddle, rowLength);
                    }
                    float? over = p.Stair && e == 1 ? StairLayout.PieceRise : null;
                    // Over a foot's stairs sunk in the ground, the walker steps off its low edge onto the ground over them
                    // there, at the edge (their high edge), as off what is laid past: read a floor's size out, the ground at
                    // the sunk stairs' own low end (a road falling away, the sunk slope) was read instead.
                    bool overSunk = buried.Count > 0 && p.Stair && e == 1 && last >= 0 && lastRow.Contains(p);
                    // A floor (laid past the last stair, or a walkway's) by the one rule at its own two corners (EdgeIn); a stair
                    // down laid past by its low edge's middle, as its finish was accepted (MeetsLowEdge); the last stair itself, bare,
                    // where a floor off it would land, the one rule (StairStepsOff; over sunk stairs, laid off their high edge).
                    Vector2 back = edgeMiddle - o * StairLayout.PieceRun;
                    float off;
                    bool bare = p.Stair && !laidPast, wetExit = false;
                    // Off a bare stair, its exit's own ground is the one asked to stand dry (a foot's).
                    bool stepped = !p.Stair ? StepsOff(back, o, fe.H1, length, null, ground, out off)
                        : laidPast ? StairEdgeMeets(back, o, fe.H1, length, over, ground, out off)
                        : StairStepsOff(overSunk ? back : edgeMiddle, o, fe.H1, length, over, ground, out off, end.Top ? null : RoadWater.BuiltDry, out wetExit);
                    if (wetExit) wet = true;
                    if (stepped && !bare && !end.Top && !RoadWater.BuiltDry(fe.H1 + off)) { wet = true; stepped = false; }
                    // A way off only with room beyond it (RoomBeyond).
                    float depth = Depth(edgeMiddle, o, laidPast && !p.Stair);
                    if (stepped && !RoomBeyond(edgeMiddle, o, fe.H1, fe.H1 + off, depth, onRoad: false, ground, rules, walked, buried, out string? noRoom))
                    { cramped ??= noRoom; stepped = false; }
                    if (stepped)
                    {
                        steps = true; best = 0f; walkOff = off;
                        // Every edge stepped off is a way off the walker may take: its zone is kept beside the others' (one clear
                        // of the bodies keeps the end, RoadStairRuns.BeyondMet).
                        if (BeyondBoxes(edgeMiddle, o, fe.H1, length, depth, ground) is StairClearance[] boxes) (end.Beyond ??= new List<StairClearance[]>()).Add(boxes);
                        else clearWay = true;
                    }
                    else if (!float.IsNaN(off) && !steps)
                    {
                        float score = Mathf.Min(FloatBits.Abs(StairLayout.PastStep(-off, 0f)), FloatBits.Abs(over is float ov ? off - ov : StairLayout.PastStep(off, 0f)));
                        if (score < best) { best = score; walkOff = off; }
                    }
                }
                if (end.Joined) break;
            }
            end.WalkOff = walkOff;
            // A foot onto its road is walked off onto a road its planning kept within the grade cap into it (a road ends on a
            // level landing where a staircase starts, RoadSpatialGrid.StairStarts): asked of the road that meets this end
            // (OntoItsRoad); unasked, a foot onto a road falling away from it at a pitch's grade, steeper live, would read "onto its road".
            if (end.Joined && end.OntoRoad && !end.Top)
            {
                StairRoad? itsRoad = n == 0 ? run.FromRoad : run.ToRoad;
                end.OntoAnotherRoad = itsRoad == null;
                (end.Verdict, end.Why) = OntoItsRoad(itsRoad, rules);
            }
            else if (end.Joined) { end.Verdict = Verdict.Ok; end.Why = end.OntoRoad ? "onto its road" : "joined to the next staircase"; }
            // The ground at its edge not known (a location placed after its roads, its ground not read yet): not verified, never
            // a way off nor a gap read off a stand-in.
            else if (last >= 0 && (float.IsNaN(end.Left) || float.IsNaN(end.Right)))
            { end.Verdict = Verdict.NotVerified; end.Why = "the finished ground at its edge is not known (a location placed after its roads, its ground not read yet)"; }
            else if (end.Top && end.FloorsPast == 0 && end.StairsPast == 0 && last >= 0) { end.Verdict = Verdict.Miss; end.Why = "no finish laid past its last stair"; }
            else if (steps) end.Verdict = Verdict.Ok;
            else if (wet) { end.Verdict = Verdict.Gap; end.Why = "its landing in the water"; }
            else if (cramped != null) { end.Verdict = Verdict.Gap; end.Why = NoRoomBeyond + ": " + cramped; }
            else { end.Verdict = Verdict.Gap; end.Why = float.IsNaN(end.WalkOff) ? "no free edge read" : FormattableString.Invariant($"no edge steps off ({end.WalkOff:+0.00;-0.00} m)"); }
            // The room beyond is kept out of the bodies only for an end stepped off (a miss, a gap or not verified has none), and only
            // while every way off has a zone to keep: a road met or the next staircase joined (by any edge, read after the ground's
            // ways off) or a zone the floors laid past fill is a way off the bodies are not asked of.
            if (end.Verdict != Verdict.Ok || end.Joined || clearWay) end.Beyond = null;
            ends.Add(end);
        }
        return ends;
    }

    /// <summary>
    /// A foot stepped off onto its road (<paramref name="road"/>: the road that meets that end, StairRun.FromRoad or ToRoad):
    /// a way off where the road ends on the foot's level landing, the rule its planning keeps it to (RoadPitches.AcceptLanding;
    /// RoadPitches.LeavesItsLanding on its own points in order, at RoadPitches.JunctionLandingGrade), read at its heights as the network stores
    /// them now (StairRoad.Stored: a landing's raise, an append's); a gap where it is pitched past it there. The road not known
    /// (none was planned to that end, or its end was not kept), or no longer stored as recorded: not verified, never a way
    /// off. The end audit's one reading of a road's slope into a foot; it decides no slope itself.
    /// </summary>
    internal static (Verdict verdict, string why) OntoItsRoad(StairRoad? road, RoadRules rules)
    {
        if (road == null) return (Verdict.NotVerified, "onto a road, slope not verified: no road recorded at this end (its road's end there not kept)");
        if (road.Stored() is not RoadSpatialGrid.RoadPoint[] stored) return (Verdict.NotVerified, "onto a road, slope not verified: its road is not stored as recorded");
        var heights = new float[stored.Length];
        for (int i = 0; i < stored.Length; i++) heights[i] = stored[i].h;
        if (RoadPitches.LeavesItsLanding(rules, road.Points, heights, atStart: true, atEnd: false, RoadPitches.JunctionLandingGrade))
            return (Verdict.Gap, FormattableString.Invariant($"onto its road, not on its level landing ({RoadPitches.JunctionLandingGrade:P0}) within {rules.JunctionLanding:F0} m of it"));
        return (Verdict.Ok, "onto its road");
    }

    /// <summary>A level run of a laid staircase (<see cref="LevelRuns"/>): its rows, where it is (its floors' middle), and the
    /// ground under it: lowest under any of its floors' middles, and at its two ends (the outer edges of the two floors furthest
    /// apart); and the rows of its longest stretch beside the dip between those ends (StairLayout.OverTheDip under each floor's middle, over its lanes as its rows are).</summary>
    public readonly struct LevelRun
    {
        public readonly int Rows, Beside;
        public readonly Vector2 At;
        public readonly float Low, EndA, EndB;
        /// <summary>Its floors' middles.</summary>
        public readonly Vector2[] Floors;
        public LevelRun(int rows, int beside, Vector2 at, float low, float endA, float endB, Vector2[] floors)
        { Rows = rows; Beside = beside; At = at; Low = low; EndA = endA; EndB = endB; Floors = floors; }
        /// <summary>Whether it walks further than a rest, over no dip or beside one (StairLayout.PastARest).</summary>
        public bool PastARest => IsPastARest((int?)null);
        internal bool IsPastARest(RoadRules? rules) => IsPastARest(rules != null ? StairLayout.RestFloorsOf(rules) : null);
        internal bool IsPastARest(int? restFloors) => StairLayout.PastARest(Rows, Beside, Low, EndA, EndB, restFloors);
    }

    /// <summary>
    /// The level runs of <paramref name="run"/>: its floors joined along the walk (<see cref="Foot.Meets"/>, the walk
    /// <see cref="Read"/> walks) with no stair between them, a turn's fillers joining them; each with its rows, its floors over
    /// the staircase's lanes (StairLayout.Lanes: floors laid abreast are one row, a switchback's two floors two rows, as the
    /// layout search counts a run of floors), and <paramref name="ground"/> under it; and the rows of its longest stretch not
    /// over the dip between its ends (StairLayout.OverTheDip): its floors beside the dip joined as the run's are, without the
    /// floors over it. A level run carried on across onto <paramref name="met"/>, the walked pieces of the staircases meeting
    /// it end to end (a crest pair, two tops joined: StairStructures.MetEndToEnd), is one level run with their floors: its
    /// rows, ground and dip read over all of them, as one staircase's. Only the level runs with a floor of
    /// <paramref name="run"/>'s own are given.
    /// </summary>
    public static List<LevelRun> LevelRuns(StairRun run, Func<float, float, float> ground, IEnumerable<StructurePiece>? met = null)
    {
        static bool Level(StructurePiece p) => p.Kind is StructurePieceKind.StairFloor or StructurePieceKind.StairFiller;
        var pieces = run.Pieces.Where(Level).Select(StairRun.PieceOf).ToList();
        int own = pieces.Count;
        if (met != null)
            pieces.AddRange(met.Where(p => Level(p) && !run.Pieces.Contains(p)).Distinct().Select(StairRun.PieceOf));
        return LevelRuns(pieces, own, run.Width, ground);
    }

    /// <summary>
    /// <see cref="LevelRuns(StairRun, Func{float, float, float}, IEnumerable{StructurePiece})"/> on a staircase's pieces as its
    /// layout lays them (<paramref name="pieces"/>, a staircase <paramref name="width"/> wide): the first <paramref name="own"/>
    /// its own, the rest those of staircases met end to end. The one judge of a staircase's level runs: the road's final check
    /// reads it on the laid run, the layout search on a level run a stair or the finish ends, its pieces as the layout lays them
    /// (StairLayout.PastARestIn). <paramref name="carried"/>: the rows of a laid level run the first of its own floors walks on
    /// from (StairContinuation.Rows), whose pieces the search does not hold: counted in that floor's level run, beside any dip
    /// (not read), as the rows walked on the level just before it.
    /// </summary>
    internal static List<LevelRun> LevelRuns(IReadOnlyList<StairPiece> pieces, int own, float width, Func<float, float, float> ground, int carried = 0)
    {
        var level = new List<Foot>();
        int ownLevel = 0;
        for (int k = 0; k < pieces.Count; k++)
        {
            if (!IsLevel(pieces[k])) continue;
            level.Add(new Foot(pieces[k]));
            if (k < own) ownLevel++;
        }
        return LevelRuns(level, ownLevel, width, ground, carried);
    }

    /// <summary>Whether a piece belongs to a level run (<see cref="LevelRuns(StairRun, Func{float, float, float}, IEnumerable{StructurePiece})"/>):
    /// a floor or a turn's filler.</summary>
    internal static bool IsLevel(StairPiece piece) => piece.Kind is StairPieceKind.Landing or StairPieceKind.Filler;

    private sealed class LevelRunScratch : RoadNetworkGenerator.GenerationScratch
    {
        public int[] Group = Array.Empty<int>();
        public int[] Roots = Array.Empty<int>();
        public int[] Side = Array.Empty<int>();
        public int[] Count = Array.Empty<int>();
        public bool[] Done = Array.Empty<bool>();
        public bool[] Over = Array.Empty<bool>();
        public float[] Under = Array.Empty<float>();
        public float[] Reach = Array.Empty<float>();
        public readonly List<int> Floors = new(16);
        public readonly List<(int i, int j)> Joins = new(32);

        public void Ensure(int n)
        {
            if (Group.Length >= n) return;
            int cap = Math.Max(16, Group.Length * 2);
            while (cap < n) cap *= 2;
            Group = new int[cap];
            Roots = new int[cap];
            Side = new int[cap];
            Count = new int[cap];
            Done = new bool[cap];
            Over = new bool[cap];
            Under = new float[cap];
        }

        public void EnsureReach(int m)
        {
            if (Reach.Length >= m) return;
            int cap = Math.Max(16, Reach.Length * 2);
            while (cap < m) cap *= 2;
            Reach = new float[cap];
        }

        internal override void Clear()
        {
            Group = Array.Empty<int>();
            Roots = Array.Empty<int>();
            Side = Array.Empty<int>();
            Count = Array.Empty<int>();
            Done = Array.Empty<bool>();
            Over = Array.Empty<bool>();
            Under = Array.Empty<float>();
            Reach = Array.Empty<float>();
            Floors.Clear();
            Joins.Clear();
        }
    }

    [ThreadStatic] private static LevelRunScratch? t_levelRuns;

    private static LevelRunScratch LevelRunScratchMine()
    {
        LevelRunScratch? s = t_levelRuns;
        if (s == null || s.Released) t_levelRuns = s = new LevelRunScratch();
        return s;
    }

    internal static void ForgetThreadScratch() => t_levelRuns?.Clear();

    /// <summary>Appends the joins of <paramref name="level"/>'s pieces <paramref name="from"/> up to <paramref name="to"/> onto
    /// earlier pieces into <paramref name="dest"/>.</summary>
    internal static void AppendJoins(IReadOnlyList<Foot> level, int from, int to, List<(int i, int j)> dest)
    {
        for (int j = from; j < to; j++)
        {
            Foot lj = level[j];
            for (int i = 0; i < j; i++)
                if (Vector2.Distance(level[i].Centre, lj.Centre) <= WalkJoinReach && lj.Joins(level[i]))
                    dest.Add((i, j));
        }
    }

    /// <summary>The joins of <paramref name="level"/>'s pieces <paramref name="from"/> up to <paramref name="to"/> onto the pieces
    /// before each (a walker steps from one onto the other, <see cref="Foot.Joins"/>), as index pairs, the earlier first: the joins
    /// <see cref="LevelRuns(IReadOnlyList{Foot}, int, float, Func{float, float, float}, int, IReadOnlyList{ValueTuple{int, int}})"/>
    /// groups a level run by. The layout search keeps each step's joins once (StairLayout.PastARestIn).</summary>
    internal static (int i, int j)[] Joins(IReadOnlyList<Foot> level, int from, int to)
    {
        LevelRunScratch scratch = LevelRunScratchMine();
        List<(int i, int j)> joins = scratch.Joins;
        joins.Clear();
        AppendJoins(level, from, to, joins);
        if (joins.Count == 0) return Array.Empty<(int, int)>();
        var arr = new (int, int)[joins.Count];
        joins.CopyTo(arr);
        joins.Clear();
        return arr;
    }

    private static int RootOf(int[] g, int i) { while (g[i] != i) i = g[i] = g[g[i]]; return i; }

    /// <summary>Zero-allocation search predicate: whether any level run on <paramref name="level"/> walks past a rest
    /// (<see cref="LevelRun.IsPastARest"/>), sharing <see cref="LevelRunsCore"/> with <see cref="LevelRuns(IReadOnlyList{Foot}, int, float, Func{float, float, float}, int, IReadOnlyList{ValueTuple{int, int}})"/>.</summary>
    internal static bool AnyPastARest(IReadOnlyList<Foot> level, int own, float width, Func<float, float, float> ground, int carried,
        IReadOnlyList<(int i, int j)>? joins, int restFloors) =>
        LevelRunsCore(level, own, width, ground, carried, joins, into: null, restFloors: restFloors);

    /// <summary>The level runs' judge on the level pieces' footprints (<paramref name="level"/>: floors and fillers, the first
    /// <paramref name="own"/> the staircase's own), as the overloads above give them; the layout search keeps each piece's
    /// footprint once (StairLayout.PastARestIn).</summary>
    internal static List<LevelRun> LevelRuns(IReadOnlyList<Foot> level, int own, float width, Func<float, float, float> ground, int carried = 0,
        IReadOnlyList<(int i, int j)>? joins = null)
    {
        var runs = new List<LevelRun>();
        LevelRunsCore(level, own, width, ground, carried, joins, into: runs, restFloors: null);
        return runs;
    }

    private static bool LevelRunsCore(IReadOnlyList<Foot> level, int own, float width, Func<float, float, float> ground, int carried,
        IReadOnlyList<(int i, int j)>? joins, List<LevelRun>? into, int? restFloors)
    {
        int n = level.Count;
        if (n == 0) return false;
        int anchor = -1;
        if (carried > 0) for (int k = 0; k < n && anchor < 0; k++) if (level[k].Floor) anchor = k;
        LevelRunScratch scratch = LevelRunScratchMine();
        scratch.Ensure(n);
        int[] group = scratch.Group, roots = scratch.Roots, side = scratch.Side, count = scratch.Count;
        bool[] done = scratch.Done, over = scratch.Over;
        float[] under = scratch.Under;
        List<int> floors = scratch.Floors;
        for (int i = 0; i < n; i++) { group[i] = i; done[i] = false; }
        IReadOnlyList<(int i, int j)> joined;
        if (joins != null)
        {
            joined = joins;
        }
        else
        {
            scratch.Joins.Clear();
            AppendJoins(level, 0, n, scratch.Joins);
            joined = scratch.Joins;
        }
        for (int idx = 0; idx < joined.Count; idx++)
        {
            var (i, j) = joined[idx];
            group[RootOf(group, i)] = RootOf(group, j);
        }
        int lanes = StairLayout.Lanes(width);
        for (int i = 0; i < n; i++) roots[i] = RootOf(group, i);
        for (int first = 0; first < n; first++)
        {
            int key = roots[first];
            if (done[key]) continue;
            done[key] = true;
            floors.Clear();
            bool owned = false;
            for (int i = first; i < n; i++)
                if (roots[i] == key && level[i].Floor) { floors.Add(i); owned |= i < own; }
            if (!owned) continue;
            Vector2 at = new(0f, 0f);
            float low = float.PositiveInfinity;
            for (int fi = 0; fi < floors.Count; fi++)
            {
                int f = floors[fi];
                if (into != null) at += level[f].Centre;
                under[f] = level[f].GroundUnder(ground);
                low = Math.Min(low, under[f]);
            }
            if (into != null) at *= 1f / floors.Count;
            // Its two floors farthest apart (the first such pair in walk order). A floor whose floors' box's farthest corner is
            // nearer than the pair found so far is in no farther pair (the bound rounds as the distance does, so it is exact):
            // only the run's ends are read pairwise.
            int endA = floors[0], endB = floors[0];
            float apart = 0f;
            if (floors.Count > 1)
            {
                Vector2 min = level[floors[0]].Centre, max = min;
                for (int fi = 0; fi < floors.Count; fi++)
                {
                    Vector2 c = level[floors[fi]].Centre;
                    min = new Vector2(Math.Min(min.x, c.x), Math.Min(min.y, c.y));
                    max = new Vector2(Math.Max(max.x, c.x), Math.Max(max.y, c.y));
                }
                scratch.EnsureReach(floors.Count);
                float[] reach = scratch.Reach;
                for (int x = 0; x < floors.Count; x++)
                {
                    Vector2 c = level[floors[x]].Centre;
                    float dx = Math.Max(c.x - min.x, max.x - c.x), dz = Math.Max(c.y - min.y, max.y - c.y);
                    reach[x] = dx * dx + dz * dz;
                }
                for (int x = 0; x < floors.Count; x++)
                {
                    if (reach[x] < apart) continue;
                    Vector2 cx = level[floors[x]].Centre;
                    for (int y = x + 1; y < floors.Count; y++)
                        if (reach[y] >= apart && (cx - level[floors[y]].Centre).sqrMagnitude is float d && d > apart)
                            (endA, endB, apart) = (floors[x], floors[y], d);
                }
            }
            // Its ends: the outer edges of its two end floors, as the search reads a run's first and last edge.
            Vector2 a = level[endA].Centre, b = level[endB].Centre;
            Vector2 outward = endA == endB ? new Vector2(0f, 0f) : (a - b).normalized * (StairLayout.PieceRun / 2f);
            Vector2 edgeA = a + outward, edgeB = b - outward;
            float groundA = ground(edgeA.x, edgeA.y), groundB = ground(edgeB.x, edgeB.y);
            // Its floors beside the dip, joined again without the floors over it: each side of the dip its own stretch.
            bool anchorIn = false, anchorOver = false;
            for (int fi = 0; fi < floors.Count; fi++)
            {
                int f = floors[fi];
                over[f] = StairLayout.OverTheDip(under[f], level[f].Height, groundA, groundB);
                if (f == anchor) { anchorIn = true; anchorOver = over[f]; }
            }
            for (int i = 0; i < n; i++) side[i] = i;
            for (int idx = 0; idx < joined.Count; idx++)
            {
                var (i, j) = joined[idx];
                if (!(level[i].Floor && over[i] && roots[i] == key) && !(level[j].Floor && over[j] && roots[j] == key) && roots[i] == key)
                    side[RootOf(side, i)] = RootOf(side, j);
            }
            // A laid run carried on from (carried): its floors walked just before the anchor's, beside the dip, on its stretch.
            int laid = anchorIn ? carried * lanes : 0;
            for (int fi = 0; fi < floors.Count; fi++) count[RootOf(side, floors[fi])] = 0;
            int beside = 0;
            for (int fi = 0; fi < floors.Count; fi++)
                if (!over[floors[fi]]) count[RootOf(side, floors[fi])]++;
            for (int fi = 0; fi < floors.Count; fi++)
            {
                int f = floors[fi];
                if (!over[f]) beside = Math.Max(beside, count[RootOf(side, f)] + (anchorIn && !anchorOver && RootOf(side, anchor) == RootOf(side, f) ? laid : 0));
            }
            if (anchorIn && anchorOver) beside = Math.Max(beside, laid);
            int rows = (floors.Count + laid + lanes - 1) / lanes;
            int besideRows = (beside + lanes - 1) / lanes;
            if (into != null)
            {
                var centres = new Vector2[floors.Count];
                for (int k = 0; k < floors.Count; k++) centres[k] = level[floors[k]].Centre;
                into.Add(new LevelRun(rows, besideRows, at, low, groundA, groundB, centres));
            }
            else if (restFloors is int cap && new LevelRun(rows, besideRows, default, low, groundA, groundB, Array.Empty<Vector2>()).IsPastARest(cap))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>One line for an end: what the rule chose, the drops, what is laid and the walk off.</summary>
    public static string Line(End e)
    {
        string at = e.Edge is Vector3 p ? FormattableString.Invariant($"({p.x:F1}, {p.y:F2}, {p.z:F1})") : "(no stair)";
        string rule = e.Rule switch { Case.Floor => "floor", Case.Reverse => "reverse", Case.StepBack => "step back", _ => "short" };
        return FormattableString.Invariant(
            $"[STAIRS] end {(e.Top ? "top" : "foot")} at {at}: drop {e.Left:+0.00;-0.00}/{e.Right:+0.00;-0.00}{(e.SidesDisagree ? " (sides disagree)" : "")} -> {rule}, laid {e.Laid}, walk-off {(float.IsNaN(e.WalkOff) ? "-" : e.WalkOff.ToString("+0.00;-0.00", System.Globalization.CultureInfo.InvariantCulture))} {(e.Verdict == Verdict.NotVerified ? "NOT VERIFIED" : e.Verdict.ToString().ToUpperInvariant())}{(e.Why != "" ? ": " + e.Why : "")}");
    }

    /// <summary>The ground an audit reads a laid staircase's ends on: the finished ground its pieces stand on (the game's
    /// mesh over <see cref="StructureGround.Vertices"/>), NaN where it is not known (an end read on it is not verified,
    /// <see cref="Read"/>; never the ground its layout was laid out on in its stead), and a road's surface where one is
    /// (<see cref="WithRoads"/>). The same for every staircase.</summary>
    public static Func<float, float, float> GroundOf(WorldGenerator world, RoadRules rules) => FinishedGround(world, rules);

    /// <summary><see cref="GroundOf"/> for any end read on it (a staircase's, a structure's end met by its road): the finished ground with the roads on it. Its own name, not an overload: the offline tools find GroundOf by name.</summary>
    public static Func<float, float, float> FinishedGround(WorldGenerator world, RoadRules rules)
    {
        Func<int, int, float> finished = StructureGround.Vertices(world, rules);
        return WithRoads((x, z) => BuriedPieces.MeshHeight(x, z, finished));
    }

    /// <summary>
    /// Whether a walker steps off a structure's end edge at <paramref name="edge"/> (<paramref name="width"/> wide, walked off on
    /// <paramref name="outward"/> at <paramref name="height"/>) onto its road, read across the edge as <see cref="Read"/> reads a
    /// staircase's free edge: onto a road's surface at either corner just past it (<see cref="OntoRoadAt"/>: a road there, within a
    /// step of the edge, and standing on the ground under it), else the ground a floor's size out at both corners within the band a
    /// walker steps off at (<see cref="StepsOff"/>: a step; at a stair's low edge, <paramref name="lowEdge"/>, whose slope meets the
    /// ground, up to a rise over it). <paramref name="ground"/> is the finished ground with the roads on it
    /// (<see cref="FinishedGround"/>). Ground not known at a corner (NaN) is no way off: the end is refused, never passed unread.
    /// <paramref name="off"/>: the ground less the walking height at the corner furthest from the band (NaN where unread). The one
    /// owner of staircase ends (docs/OWNERS.md), read for a structure's end met by its road (StructureEnds.WalksOntoItsRoad).
    /// </summary>
    internal static bool StepsOntoItsRoad(Vector2 edge, Vector2 outward, float height, float width, bool lowEdge, Func<float, float, float> ground, out float off)
    {
        Func<float, float, float>? under = (ground.Target as OnRoads)?.Under;
        // The edge as a staircase's free edge is read (Foot.Edge): its middle and a point 0.8 of the way to each side.
        var (l, r) = Corners(edge, outward, width, 0f);
        var fe = new FootEdge(Vector2.Lerp(edge, l, 0.8f), edge, Vector2.Lerp(edge, r, 0.8f), outward, height, height, height, width);
        int onto = OntoRoadAt(in fe, under);
        if (onto >= 0)
        {
            Vector2 p = fe.At(onto) + outward * StairLayout.EndReach;
            off = ground(p.x, p.y) - height;
            return true;
        }
        // Else the ground just past the edge at both corners (the walker steps straight off it: a floor's size out is a laid
        // finish's reading, not this one), the road's own surface included (the finished ground with the roads on it).
        var (nl, nr) = Corners(edge, outward, width, StairLayout.EndReach);
        float gl = ground(nl.x, nl.y), gr = ground(nr.x, nr.y);
        if (float.IsNaN(gl) || float.IsNaN(gr)) { off = float.NaN; return false; }
        off = FloatBits.Abs(height - gl) >= FloatBits.Abs(height - gr) ? gl - height : gr - height;
        return EdgeIn(height - gl, height - gr, lowEdge ? StairLayout.PieceRise : (float?)null);
    }

    /// <summary>The first of an edge's corners (<paramref name="edge"/>) a walker steps off onto a road's surface at, just past
    /// the edge (<see cref="StairLayout.EndReach"/>, <see cref="OnRoadLevel"/>), or -1. The one test of an edge met by a road:
    /// <see cref="Read"/> asks it of every free edge of a staircase, <see cref="StepsOntoItsRoad"/> of a structure's end.</summary>
    private static int OntoRoadAt(in FootEdge edge, Func<float, float, float>? under, List<Foot>? walked = null, List<Foot>? buried = null)
    {
        for (int c = 0; c < 3; c++)
        {
            Vector2 probe = edge.At(c) + edge.Outward * StairLayout.EndReach;
            if ((walked == null || !UnderOwn(probe, walked, buried!)) && OnRoadLevel(probe, edge.Height(c), under)) return c;
        }
        return -1;
    }

    /// <summary>Whether a road's surface a walker stands on is at <paramref name="at"/> (<see cref="OnARoad"/> on
    /// <paramref name="under"/>, the finished ground under the roads; null where the ground read has no roads on it, a
    /// layout's ground before them: the road as stored) within a step of <paramref name="height"/>.</summary>
    private static bool OnRoadLevel(Vector2 at, float height, Func<float, float, float>? under) =>
        (under != null ? OnARoad(at, under(at.x, at.y), out float road) : RoadAt(at, out road)) && StairLayout.Walkable(road, height);

    /// <summary>Whether a painted road's surface as stored stands at <paramref name="at"/> within a step of <paramref name="height"/>
    /// (the end reader's one test of a road met, painted road only: an unpainted start pad levelled under a staircase's first
    /// pieces is no road, RoadStairRuns.RoadGoesOnPast): for the railing, a wide staircase's end row's side the road comes on
    /// across (StairRailing.TakenOver).</summary>
    internal static bool RoadLevelPast(Vector2 at, float height) =>
        RoadAt(at, out float road, painted: true) && StairLayout.Walkable(road, height);

    /// <summary>
    /// Whether a walker at <paramref name="at"/> stands on a road's surface (<paramref name="road"/>): a road's surface within
    /// its half width (<see cref="RoadAt"/>) with the finished ground under it (<paramref name="ground"/>) within a step of it
    /// (StairLayout.Walkable). A surface stored over ground the road's own writer leaves lower (a staircase's cuts beside its
    /// top taking its start pad's fill away, a lower cut beating a fill), or over ground not known, is not stood on: the walker
    /// stands on the ground there. The one test of standing on a road for the end reader: the ground it reads
    /// (<see cref="WithRoads"/>) and its join onto a road (<see cref="Read"/>).
    /// </summary>
    private static bool OnARoad(Vector2 at, float ground, out float road) =>
        RoadAt(at, out road) && StairLayout.Walkable(road, ground);

    /// <summary>The road's surface at <paramref name="at"/>, within its half width: the network's as it stands, and before a
    /// road is stored, inside RoadTerrainModifier.AsStored, as it will stand with it (RoadTerrainModifier.RoadHeightNear).</summary>
    private static bool RoadAt(Vector2 at, out float height, bool painted = false) =>
        RoadTerrainModifier.RoadHeightNear(at, RoadConstants.RoadWidth, out height, out float distance, out float width, painted)
        && distance <= width / 2f;

    /// <summary><paramref name="ground"/>, the finished ground, with the network's roads on it: where a walker stands on a
    /// road's surface (<see cref="OnARoad"/>: within its half width, the road being stored among them inside
    /// RoadTerrainModifier.AsStored, and the finished ground within a step of it), the higher of the two; elsewhere the
    /// ground. A road raised over water is filled to its surface by its writer, so its finished ground meets it; a road's
    /// surface over a hole its own earthwork leaves (a staircase's top whose lower flight's cuts took its start pad's fill
    /// away, 2-7 m under the pad as stored) is not stood on. The ground made here keeps the finished ground under it for the
    /// end reader's join onto a road (<see cref="Read"/>).</summary>
    public static Func<float, float, float> WithRoads(Func<float, float, float> ground) => new OnRoads(ground).At;

    /// <summary>A ground with the network's roads on it (<see cref="WithRoads"/>), and the finished ground under them
    /// (<see cref="Under"/>).</summary>
    private sealed class OnRoads
    {
        public readonly Func<float, float, float> Under;
        public OnRoads(Func<float, float, float> under) { Under = under; }
        public float At(float x, float z)
        {
            float g = Under(x, z);
            return OnARoad(new Vector2(x, z), g, out float road) && road > g ? road : g;
        }
    }

    /// <summary>The cases an end may be finished by for its far corners' drops (<see cref="FloorDrops"/>): the rule's own
    /// (<paramref name="rule"/>, <see cref="Choose"/>), and where the far corners read different cases (<paramref name="disagree"/>),
    /// the other far corner's after it. The one list the finisher tries in that order (StairLayout.Cases, a top's and a foot's)
    /// and the audit accepts (<see cref="Unfinished"/>).</summary>
    internal static Case[] Cases(Case rule, bool disagree, float farLeft, float farRight)
    {
        if (!disagree) return new[] { rule };
        Case a = CaseOf(farLeft), b = CaseOf(farRight);
        Case other = a == rule ? b : a;
        return other == rule ? new[] { rule } : new[] { rule, other };
    }

    /// <summary>Why an end a walker steps off is not finished as the rule chose for it (its cases, <see cref="Cases"/>: the
    /// rule's own, <see cref="Choose"/>, and where its far corners disagree, the other corner's finish laid, as the finisher may
    /// lay it; read on the ground it is judged on), or null: a floor's case with no floor laid past its last stair or a stair down laid instead
    /// (a crest where the ground is level with it), a reverse's with no stair down, a step back's with no floor. A short end
    /// (ground over it; at a top the stairs climb on, at a foot it is sunk) and an end joined to its road or the next
    /// staircase are finished as they are; a foot's floor case is its bare stair stepped off. Only an end with a way off is
    /// asked (a miss or a gap is its own verdict). The audit counts them beside the verdicts (<see cref="AuditAll"/>): a lost
    /// finish fails the gate, not only a missing way off.</summary>
    public static string? Unfinished(End e)
    {
        if (e.Verdict != Verdict.Ok || e.Joined || e.Edge == null) return null;
        bool floors = e.FloorsPast > 0, down = e.StairsPast > 0;
        string? Left(Case rule) => rule switch
        {
            Case.Floor when e.Top && (!floors || down) => "a floor's case",
            Case.Floor when !e.Top && down => "a floor's case",
            Case.Reverse when !down => "a reverse's case (a stair down)",
            Case.StepBack when !floors => "a step back's case (a floor off the stair before)",
            _ => null,
        };
        // A finish laid of the other far corner's case, where the corners disagree, is the finisher's own second case: finished.
        // Read by the rule's alone (at a 4 m top's row middle, a turned floor row laid off a top whose corners read a reverse
        // and a step back), the floors the step back laid would read unfinished and the staircase be refused. Only a case that lays
        // a finish (a top's floor, a stair down, a step back's floor) finishes so: a short or a foot's floor lays none, and an
        // end left as it is stays judged by the rule's own (a bare foot whose corners read a reverse and a short is unfinished).
        if (Left(e.Rule) == null) return null;
        bool Lays(Case c) => c is Case.Reverse or Case.StepBack || c == Case.Floor && e.Top;
        if (Array.Exists(Cases(e.Rule, e.SidesDisagree, e.Left, e.Right), c => Lays(c) && Left(c) == null)) return null;
        return $"{Left(e.Rule)}, laid {e.Laid}";
    }

    /// <summary>Whether an end is finished, the verdict the end audit gives it: a way off it (not a miss nor a gap) and
    /// finished as its rule chose (<see cref="Unfinished"/>). A staircase's top and foot as they are laid both ask it
    /// (RoadStairRuns.TopFinished, RoadStairRuns.FootFinished).</summary>
    public static bool Finished(End e) => e.Verdict == Verdict.Ok && Unfinished(e) == null;

    /// <summary>Every end of every staircase in the network (StairStructures.Runs), each on <paramref name="groundOf"/>'s ground
    /// for its run (offline and in game: <see cref="GroundOf"/>): one line per end, and the counts (an end not verified is
    /// none of ok, miss or gap); beside them the ends with a way off not finished as the rule chose (<see cref="Unfinished"/>,
    /// their lines marked UNFINISHED), counted in <c>unfinished</c> and among <c>ok</c> too.</summary>
    public static (List<(Verdict verdict, string line)> lines, int ok, int miss, int gap, int unverified, int unfinished) AuditAll(Func<StairRun, Func<float, float, float>> groundOf, RoadRules rules)
    {
        // Read on the finished ground: a walker's step there is StairLayout.FinishedStepUp.
        using IDisposable finishedStep = StairLayout.OnTheFinishedGround();
        var lines = new List<(Verdict, string)>();
        int ok = 0, miss = 0, gap = 0, unverified = 0, unfinished = 0;
        foreach (StairRun run in StairStructures.Runs)
            foreach (End e in Read(run, groundOf(run), rules, StairStructures.MetAtEnds(run)))
            {
                string? left = Unfinished(e);
                lines.Add((e.Verdict, Line(e) + (left != null ? " UNFINISHED: " + left : "")));
                if (left != null) unfinished++;
                if (e.Verdict == Verdict.Ok) ok++; else if (e.Verdict == Verdict.Miss) miss++; else if (e.Verdict == Verdict.Gap) gap++; else unverified++;
            }
        return (lines, ok, miss, gap, unverified, unfinished);
    }
}
