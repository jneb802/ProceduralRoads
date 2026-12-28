using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A staircase's foot in the layout (one owner): it sets off facing its road's travel (priced per step off it), or back beside
/// the road for at most MostSetOffBack pieces; its bottom step pays for standing out past a ledge's sharp edge; it is lowered
/// toward a road that cannot climb to it, and an apron is cut where it stands against a bank.
/// </summary>
public static partial class StairLayout
{
    /// <summary>
    /// Per heading step a staircase's first piece sets off from the road's travel into its foot (<see cref="Route.Facing"/>):
    /// straight on with the road where that fits (at MountainCave02 1920,704 the foot set off 45 degrees off
    /// its road, where straight on, moved a bit to the left, lines up better with the road). A piece's length per step: at a stair turn's price (0.5) a start a step off the road still won up a slope
    /// rising a step off it, where straight on fits too.
    /// </summary>
    public const float FootOffRoadWeight = 2f;

    /// <summary>The one price of a staircase's road end heading off the road's travel there (<paramref name="facing"/>), its
    /// foot's first piece (<see cref="Route.Facing"/>) and its top's last (<see cref="Route.TopFacing"/>, TopOffRoadPrice) alike:
    /// <see cref="FootOffRoadWeight"/> per heading step off it; none where the road's travel is not given.</summary>
    internal static float OffRoadPrice(float heading, float? facing) =>
        facing.HasValue ? FootOffRoadWeight * Mathf.Round(FloatBits.Abs(Wrap(heading - facing.Value + 180f) - 180f) / HeadingStep) : 0f;

    /// <summary>
    /// A staircase set off freely from a road's end (an approach onto a location's landing) sets off within this many heading
    /// steps (90 degrees) of the way the road arrives: free, one set off back across the road the walker came along, its
    /// foot across the road and the walk doubling back past the flight (at the mountain cave entry's foot at
    /// 1948.1,691.7 a stair set off 180 degrees opposite the direction of road travel blocked the actual road to the
    /// stair start). Where nothing that way reaches, the caller lays it freely.
    /// </summary>
    public const int FacingSteps = 4;

    /// <summary>
    /// Pieces a staircase held to a facing may set off back from its foot, more than <see cref="FacingSteps"/> off the
    /// road's travel, before one faces it: beside the road (no piece but the joining step may lie on it,
    /// RoadStairRuns.JoinsOnly), then turned up the slope. At the foot at Hildir_cave 1664,768, where every heading
    /// within 90 degrees of the road was buried at the foot and the free layout ran back along the road, the difference is split:
    /// staircases back along the road at most about 3 stair lengths.
    /// </summary>
    public const int MostSetOffBack = 3;

    /// <summary>A child's foot state (<see cref="Node.BackRun"/>, <see cref="Node.FacedStairs"/>, <see cref="Node.FirstFlight"/>)
    /// setting off on <paramref name="heading"/> from <paramref name="node"/>, a <paramref name="kind"/>, turning back there
    /// where <paramref name="turnsBack"/>: the foot's rule (<see cref="FootStep"/>) asked of a staircase searched up from its foot
    /// as each piece is tried; null where it may not be laid. Searched down, the root is the top and the foot the search's goal:
    /// the rule is asked where a finish is found (<see cref="FootHolds"/>), and nothing here holds a piece.</summary>
    /// <summary>Whether a row laid off a square's side (<see cref="Node.OffSide"/>) is a turn back the foot holds
    /// (<see cref="FootStep"/>): the 180's rows, its second square (floors off the side) and its flight round off that
    /// (<see cref="Node.Back180"/>). The 90's flight off a square's side is not: the foot holds switchbacks only, as the 2 m
    /// search held its pad and left its 90 free (a 4 m flight from a foot in the middle of a 16 m gully at 0.75 turns at a
    /// wall within its first flight, StairLayoutTests).</summary>
    internal static bool OffSideTurnsBack(StairPieceKind kind, bool back180) => kind != StairPieceKind.Stair || back180;

    private static FootState? BackRunAfter(Node node, float heading, StairPieceKind kind, Route route, bool turnsBack = false)
    {
        if (route.Down) return new FootState(-1, -1, FirstFlightStairs);
        var at = new FootState(node.BackRun, node.FacedStairs, node.FirstFlight);
        return FootStep(ref at, node.Parent == null, kind, turnsBack, heading, route.Facing) ? at : null;
    }

    /// <summary>Where a staircase's foot rule (<see cref="FootStep"/>) stands after a piece climbed from the foot:
    /// <see cref="Node.BackRun"/>, <see cref="Node.FacedStairs"/> and <see cref="Node.FirstFlight"/>.</summary>
    private struct FootState
    {
        public int BackRun, Faced, Flight;
        public FootState(int backRun, int faced, int flight) => (BackRun, Faced, Flight) = (backRun, faced, flight);
    }

    /// <summary>
    /// How far a flight may swing off its first heading within its first pieces (its first stair against the
    /// RoadStairRuns.SettledPieces-th from its foot) before it is laid again (RoadStairRuns.SwingsAtItsFoot, a climb laid;
    /// <see cref="FootHolds"/>, a flight searched down held to it).
    /// </summary>
    public const float SwingTolerance = 45f;

    /// <summary>Whether a flight settled on <paramref name="to"/> has swung off <paramref name="from"/>, its first stair's
    /// heading, by <see cref="SwingTolerance"/> or more: the one reading of a swing at a foot (RoadStairRuns.SwingsAtItsFoot,
    /// <see cref="FootHolds"/>).</summary>
    internal static bool Swings(float from, float to) => Geometry2D.YawApart(to, from) >= SwingTolerance;

    /// <summary>
    /// The foot's one rule (one owner, whichever way a staircase is searched): <paramref name="at"/>, the rule's state after the
    /// piece below, moved on over the piece climbed next, a <paramref name="kind"/> set off on <paramref name="heading"/> (the
    /// way it is climbed), the foot's own first piece where <paramref name="first"/>, and a switchback's turn back where
    /// <paramref name="turnsBack"/> (its pad, or the 180's rows off a square's side, <see cref="OffSideTurnsBack"/>; the 90's flight
    /// off a square's side is no turn back). False where it may not be
    /// laid there:
    /// <list type="bullet">
    /// <item>held to the road's heading at the foot (<paramref name="facing"/>, <see cref="Route.Facing"/>): the first piece
    /// sets off within <see cref="FacingSteps"/> of it or back beside the road for at most <see cref="MostSetOffBack"/> pieces,
    /// and, having set off back, the first flight from the first piece that faces it climbs <see cref="FirstFlightStairs"/>
    /// stairs with none set off back again (back three, then one across, it could turn back along the road again);</item>
    /// <item>whatever the staircase's width and whichever way it is searched: no turn back within
    /// <see cref="FirstFlightStairs"/> stairs of the foot, as no turn back is set off there (<see cref="FootStep"/>),
    /// the composed 180 off a square's side included, its second square held as its flight is (at the Dvergr boss entrance -6016,-2432 an approach set off its
    /// foot on a square of floors and turned 135 degrees off a second square one stair up).</item>
    /// </list>
    /// Searched up from the foot (<see cref="Build"/>) it is asked of each piece as it is tried (<see cref="BackRunAfter"/>, the
    /// state kept on the node); searched down to it (<see cref="BuildDown"/>), of the pieces a finish arrives at the foot on,
    /// read from the foot up (<see cref="FootHolds"/>). A piece carried on from a row already laid is past the foot: a node's
    /// <see cref="Node.FirstFlight"/> is the whole first flight until a foot's first piece sets it. A swing at the foot is not
    /// this rule's: it is a preference read on the layout (<see cref="Swings"/>, RoadStairRuns.SwingsAtItsFoot).
    /// </summary>
    private static bool FootStep(ref FootState at, bool first, StairPieceKind kind, bool turnsBack, float heading, float? facing)
    {
        int stair = kind == StairPieceKind.Stair ? 1 : 0;
        if (turnsBack && !first && at.Flight < FirstFlightStairs) return false;
        at.Flight = first ? stair : turnsBack ? FirstFlightStairs : Math.Min(FirstFlightStairs, at.Flight + stair);
        if (!facing.HasValue) { (at.BackRun, at.Faced) = (-1, -1); return true; }
        bool back = FloatBits.Abs(Wrap(heading - facing.Value + 180f) - 180f) > FacingSteps * HeadingStep + 0.01f;
        if (first || at.Faced < 0)
        {
            // Facing from the foot, it is held no further; turned to face after setting off back, its first flight is.
            if (!back) { (at.BackRun, at.Faced) = (-1, first ? FirstFlightStairs : stair); return true; }
            int run = first ? 1 : at.BackRun + 1;
            if (run > MostSetOffBack) return false;
            (at.BackRun, at.Faced) = (run, -1);
            return true;
        }
        if (at.Faced >= FirstFlightStairs) { (at.BackRun, at.Faced) = (-1, FirstFlightStairs); return true; }
        if (back) return false;
        (at.BackRun, at.Faced) = (-1, Math.Min(FirstFlightStairs, at.Faced + stair));
        return true;
    }

    /// <summary>
    /// Whether a staircase searched down (<see cref="BuildDown"/>) finishing at
    /// <paramref name="finish"/> keeps the foot's rule (<see cref="FootStep"/>, the one a climb from its foot keeps as it is
    /// searched) over the pieces it arrives at the foot on: read from the foot up, each piece as the climb lays it (turned
    /// round as <see cref="Reverse"/> turns it: its heading back, and the join the search made below it at its start), against
    /// the road's heading at the foot (<see cref="Route.Facing"/>, where the caller knows it). Where it is laid again for a swing
    /// at its foot (<see cref="Route.HoldsSwing"/>, RoadStairRuns.RowLay), also none swinging there (<see cref="Swings"/>: its
    /// first stair against the RoadStairRuns.SettledPieces-th, or, with fewer, against its first piece, as
    /// RoadStairRuns.SettledHeading reads a laid one). Searched up, the foot's rule was kept piece by piece as it was tried
    /// (<see cref="BackRunAfter"/>); where it is laid again for a swing at its foot (<see cref="Route.HoldsSwing"/>,
    /// RoadStairRuns.Unswung), none swinging there either (<see cref="SwingsFromTheRoot"/>, the same reading).
    /// </summary>
    private static bool FootHolds(Node finish, Route route)
    {
        if (!route.Down) return !route.HoldsSwing || !SwingsFromTheRoot(finish);
        var at = new FootState(-1, -1, FirstFlightStairs);
        Node? below = null;
        int stairs = 0;
        float firstStair = 0f, firstPiece = 0f;
        bool swingRead = !route.HoldsSwing;
        for (Node? d = finish; d != null && !d.Placed; below = d, d = d.Parent)
        {
            float heading = Wrap(d.Heading + 180f);
            bool turnsBack = d.Switchback != 0 || below != null && below.OffSide != 0 && OffSideTurnsBack(below.Kind, below.Back180);
            if (!FootStep(ref at, below == null, d.Kind, turnsBack, heading, route.Facing)) return false;
            if (below == null) firstPiece = heading;
            if (!swingRead && d.Kind == StairPieceKind.Stair)
            {
                stairs++;
                if (stairs == 1) firstStair = heading;
                if (stairs == RoadStairRuns.SettledPieces) { if (Swings(firstStair, heading)) return false; swingRead = true; }
            }
            if (swingRead && at.Flight >= FirstFlightStairs && (!route.Facing.HasValue || at.Faced >= FirstFlightStairs)) return true;
        }
        return swingRead || stairs == 0 || !Swings(firstStair, firstPiece);
    }

    /// <summary>Whether a climb searched up from its foot (the search's root) to <paramref name="finish"/> swings at its foot
    /// (<see cref="Swings"/>), read as <see cref="FootHolds"/> reads a flight searched down, from the foot up, a row a node: its
    /// first stair against the RoadStairRuns.SettledPieces-th, or, with fewer, against its first piece.</summary>
    private static bool SwingsFromTheRoot(Node finish)
    {
        var up = new List<Node>();
        for (Node? d = finish; d != null && d.Parent != null && !d.Placed; d = d.Parent) up.Add(d);
        int stairs = 0;
        float firstStair = 0f, firstPiece = 0f;
        for (int i = up.Count - 1; i >= 0; i--)
        {
            Node d = up[i];
            if (i == up.Count - 1) firstPiece = d.Heading;
            if (d.Kind != StairPieceKind.Stair) continue;
            stairs++;
            if (stairs == 1) firstStair = d.Heading;
            if (stairs == RoadStairRuns.SettledPieces) return Swings(firstStair, d.Heading);
        }
        return stairs > 0 && Swings(firstStair, firstPiece);
    }

    /// <summary>
    /// The one rounding of a foot's drop to whole stairs (docs/OWNERS.md), for a foot over its road's ground
    /// (<see cref="LowerFoot"/>) and a foot over a road held at a height (<see cref="FootToRoad"/>) alike: a foot
    /// <paramref name="over"/> its road by whole stairs and a leftover. A leftover within a walker's step (<see cref="Walkable"/>)
    /// keeps the shorter flight: the foot steps off within a step. One up to half a rise (<see cref="StairFitsFrom"/>) keeps the
    /// shorter flight where the road's landing is raised to the foot by the leftover, so the foot steps off level
    /// (<paramref name="raised"/>, asked with the stairs of the shorter flight and the leftover: the road's earthwork owner's
    /// verdict, null where nothing may raise the road); else, and past half a rise, the stair is added (rounded up: a stair a
    /// bit sunk is fine). Rounded up alone, a foot 0.21 m over the road its stairs left would take a whole stair more and its
    /// landing be cut 0.8 m into the ground. None for a foot within a step of its road or under it.
    /// </summary>
    internal static int StairsDownTo(float over, Func<int, float, bool>? raised = null)
    {
        if (over <= 0f) return 0;
        int whole = WholeStairs(over, RiseRounding.Down);
        float left = over - whole * PieceRise;
        if (Walkable(left, 0f)) return whole;
        if (left <= StairFitsFrom && raised != null && raised(whole, left)) return whole;
        return whole + 1;
    }

    /// <summary>Which way a height rounds to whole stairs (<see cref="WholeStairs"/>): to the nearest count (a stair count read
    /// back from heights that are whole rises apart), up (the stairs a height needs) or down (the whole stairs a height holds).</summary>
    internal enum RiseRounding { Nearest, Up, Down }

    /// <summary>How near a whole number of rises a height rounded up or down still counts as that whole number (a fraction of a
    /// rise): the float error of heights summed from rises, never a stair.</summary>
    internal const float RiseSlack = 0.01f;

    /// <summary>
    /// The one rounding of a height to whole stairs (rises of <see cref="PieceRise"/>), for every caller (docs/OWNERS.md): the
    /// way each rounds is its <paramref name="rounding"/>; up and down both count a height within <see cref="RiseSlack"/> of
    /// a whole number of rises as that number. A foot's drop (<see cref="StairsDownTo"/>) rounds down, then decides its leftover.
    /// </summary>
    internal static int WholeStairs(float height, RiseRounding rounding) => rounding switch
    {
        RiseRounding.Up => Mathf.CeilToInt(height / PieceRise - RiseSlack),
        RiseRounding.Down => Mathf.FloorToInt(height / PieceRise + RiseSlack),
        _ => Mathf.RoundToInt(height / PieceRise),
    };

    /// <summary>
    /// How far off a height must be for one stair to be the nearer fit: half a rise (<see cref="PieceRise"/>). Off by less, no
    /// stair fits and it is the ground's own unevenness; off by this or more, a stair is laid where one may be. The one owner of
    /// a height rounding to whole stairs (docs/OWNERS.md): how far a foot's road may be raised to it (<see cref="StairsDownTo"/>), an end's
    /// stairs (StructureEnds.Decide), and how far over or under a location's landing the network may arrive and still be level with
    /// it (a road always ends level, even at the cost of a POI, and may end in stairs if needed): the reached test, a road's end
    /// at its location, an approach staircase's threshold, the landing's level ground (PlacedLocationShape.Aims) and a staircase that
    /// may finish anywhere near its goal finishing no lower than this under it.
    /// </summary>
    public const float StairFitsFrom = PieceRise / 2f;

    /// <summary>
    /// A staircase whose foot (the first step's low edge, at the ground's height there) stands over its road's ground
    /// further back more than the road may climb to it: more stairs on down from the foot toward the road, up to
    /// <see cref="MostExtended"/>, each a rise lower, cut into the ground, the sunk step under the foot becoming the first of
    /// them (at the foot at -9308.1,690.3 the bottom of the stairs was not walkable, the earthworks too steep for a player
    /// to use to get up to the bottom stair; the road climbed 2.3 m in 5 m to it).
    /// <paramref name="back"/>: the road's ground a few metres back from the foot, <paramref name="run"/> metres away;
    /// <paramref name="cap"/> the road's grade cap. What the road climbs to the foot over them is what it is built to climb
    /// there (RoadPitches.ClimbToFoot): its level landing, not the cap (a foot 1.1 m over its road's ground 5 m back was left
    /// as it was, read as climbed at the cap, and its road's landing stood on 1.2 m of fill). Returns the new foot (low edge, height) or null; null too at a foot the
    /// road was carried on to (<see cref="StairPlan.FootFloorsTrimmed"/>), which starts on its kept floor row with no sunk
    /// step: the road there was judged ending where it is.
    /// The stairs are rounded by <see cref="StairsDownTo"/>: <paramref name="raised"/> says whether the road's landing may be
    /// raised to the foot the shorter flight leaves (its low edge, and the leftover), null where it may not; a foot kept on a
    /// raised landing records the leftover (<see cref="StairPlan.FootRaised"/>).
    /// The one owner of staircase starts (docs/OWNERS.md).
    /// </summary>
    public static Vector3? LowerFoot(StairPlan plan, Func<float, float, float> ground, float width, float back, float run, float cap,
        RoadRules rules, Func<Vector3, float, bool>? raised = null)
    {
        if (plan.Foot is not Vector3 foot || plan.SunkPieces <= 0 || plan.FootLowered > 0) return null;
        float fill = 0f;
        int down = StairsDownTo(foot.y - back - RoadPitches.ClimbToFoot(rules, run, cap), raised == null ? null : (whole, left) =>
        {
            Vector2 at = new Vector2(foot.x, foot.z) - Forward(plan.StartHeading) * (whole * PieceRun);
            if (!raised(new Vector3(at.x, foot.y - whole * PieceRise, at.y), left)) return false;
            fill = left;
            return true;
        });
        int steps = Mathf.Min(MostExtended, down);
        Vector3? low = steps <= 0 ? null : AddFootStairs(plan, ground, width, steps);
        if (fill > 0f && steps == down && (steps == 0 || low != null)) plan.FootRaised = fill;
        return low;
    }

    /// <summary>
    /// The one owner of a staircase's foot meeting a road held at <paramref name="road"/> (the road levelled at a crossing's
    /// end, RoadStairRuns.Lay), and of the stair sunk into that road where the two stand apart: the foot carried on down
    /// toward the road by whole stairs, rounded by the one rounding (<see cref="StairsDownTo"/>) with nothing to raise the road: it is
    /// held at the end's height. Left within a walker's
    /// step of the road (<see cref="Walkable"/>), it meets it there. Left more than a step over it (or under it: then one stair
    /// less, so it stands over it), one stair more is sunk into the road under the foot, as a staircase's own sunk step is laid
    /// (<see cref="SinkStep"/>: an uncut stair a rise down, out along its first heading, buried in the road but for its top):
    /// its slope comes up out of the road, so the walk meets the road on it with no step, the foot under a rise over the road
    /// (<see cref="FootMeets"/>). Nothing is sunk where the foot keeps its own sunk step. Returns the foot (its first stair's low
    /// edge), the height the road meets it at (the foot's, or the road's on the sunk stair), whether it is met on a sunk
    /// stair and whether that stair was laid here; null where the foot is not over the road, or a stair added would not be held up (<see cref="RowHeld"/>).
    /// </summary>
    public static (Vector3 foot, float meets, bool sunk, bool laid)? FootToRoad(StairPlan plan, Func<float, float, float> ground, float width, float road)
    {
        if (plan.Foot is not Vector3 foot) return null;
        int steps = StairsDownTo(foot.y - road);
        bool sink = !Walkable(foot.y - steps * PieceRise, road);
        // Rounded up past the held road by more than a step: the stair added is the one sunk into the road under the foot
        // (SinkStep, its slope coming up out of it), not one cut into the road.
        if (sink && foot.y - steps * PieceRise < road) steps--;
        if (steps < 0) return null;
        if (steps > 0 && AddFootStairs(plan, ground, width, steps) is null) return null;
        Vector3 at = plan.Foot!.Value;
        if (!sink) return (at, at.y, false, false);
        bool laid = plan.SunkPieces <= 0;
        if (laid) SinkStep(plan, StairKit.Of(plan.Kit), new Vector2(at.x, at.z), plan.StartHeading, at.y, Lanes(width), ground);
        if (!SunkStairSpans(at.y, road)) return null;
        plan.SunkStairMeets = road;
        return (at, road, true, laid);
    }

    /// <summary>Whether a staircase's foot at <paramref name="foot"/> (its lowest walked stair's low edge) meets a road at
    /// <paramref name="road"/>: within a walker's step (<see cref="Walkable"/>), or over it by less than a rise on the stair
    /// <see cref="FootToRoad"/> sank for that road (<see cref="StairPlan.SunkStairMeets"/>), whose slope comes up out of it. A
    /// staircase's own sunk step alone is not that: nothing checked it lies over this road.</summary>
    public static bool FootMeets(StairPlan plan, float foot, float road) =>
        Walkable(foot, road)
        || plan.SunkPieces > 0 && plan.SunkStairMeets is float met && Walkable(met, road) && SunkStairSpans(foot, road);

    /// <summary>Whether one stair sunk into the lower of two walking surfaces (<see cref="SunkStair"/>) carries a walk up to the
    /// higher: <paramref name="high"/> over <paramref name="low"/>, by less than a rise, so the stair's slope comes up out of the
    /// lower to the higher. The one judgement of the flex, for a foot over a road (<see cref="FootToRoad"/>, <see cref="FootMeets"/>)
    /// and a clip over a top floor (<see cref="ClipTops"/>); within a step (<see cref="Walkable"/>) none is needed.</summary>
    internal static bool SunkStairSpans(float high, float low) => high > low && high - low < PieceRise;

    /// <summary>The stair sunk under a foot at <paramref name="foot"/> (<paramref name="height"/>, its low edge), the one way one
    /// is laid under a foot (<see cref="SunkStair"/>), first in the plan's lists, as a plan lays its pieces from its foot
    /// (<see cref="StairPlan.SunkPieces"/>).</summary>
    private static void SinkStep(StairPlan plan, StairKit kit, Vector2 foot, float heading, float height, int lanes, Func<float, float, float> ground)
    {
        int pieces = plan.Pieces.Count, clearances = plan.Clearances.Count;
        SunkStair(plan, kit, foot, heading, height, lanes, ground);
        int added = plan.Pieces.Count - pieces, addedClearances = plan.Clearances.Count - clearances;
        if (pieces > 0) FirstInWalkingOrder(plan.Pieces, new List<int> { pieces, plan.Pieces.Count });
        if (clearances > 0) FirstInWalkingOrder(plan.Clearances, new List<int> { clearances, plan.Clearances.Count });
        if (plan.LastRowPieces >= 0) { plan.LastRowPieces += added; plan.LastRowClearances += addedClearances; }
        plan.SunkPieces = added; plan.SunkClearances = addedClearances;
        plan.Foot = new Vector3(foot.x, height, foot.y);
    }

    /// <summary>The one place a stair is sunk into a lower walking surface: a whole stair a rise down from
    /// <paramref name="height"/> at <paramref name="edge"/> (its top edge's middle), out back along <paramref name="heading"/> (the
    /// way it climbs), so the walk comes up out of the lower surface rather than meeting a lip (one extra stair clipped down
    /// into the earth makes it connect better). Under a foot it is sunk into the road (<see cref="SinkStep"/>); under a clip
    /// into the lower top's floor (<see cref="ClipTops"/>). Buried on purpose: no earthwork uncovers it (uncut, not counted as
    /// a stair of the flight), marked <see cref="StairPiece.Sunk"/>.</summary>
    private static void SunkStair(StairPlan plan, StairKit kit, Vector2 edge, float heading, float height, int lanes, Func<float, float, float> ground)
    {
        int pieces = plan.Pieces.Count;
        AddRow(plan, kit, StairPieceKind.Stair, kit.Stair, edge - Forward(heading) * PieceRun, heading, height - PieceRise, lanes, ground, mark: false, cut: false);
        for (int i = pieces; i < plan.Pieces.Count; i++) plan.Pieces[i].Sunk = true;
    }

    /// <summary><paramref name="steps"/> stairs added on down from a plan's foot along its first heading, the sunk step
    /// under the foot taken away; the new foot. None, and null, where something within reach would not hold one of them up.</summary>
    private static Vector3? AddFootStairs(StairPlan plan, Func<float, float, float> ground, float width, int steps) =>
        AddFootRows(plan, ground, width, 0, steps);

    /// <summary><paramref name="floors"/> level floor rows at the foot's height, then <paramref name="steps"/> stairs on down
    /// from the last of them, out from a plan's foot along its first heading (back down the way it climbs), the sunk step
    /// under the foot taken away; the new foot (the last row's low edge). The one way rows are added below a foot
    /// (<see cref="LowerFoot"/>, <see cref="FinishFoot"/>). None, and null, where something within reach would not hold one of
    /// them up (<see cref="RowHeld"/>).</summary>
    private static Vector3? AddFootRows(StairPlan plan, Func<float, float, float> ground, float width, int floors, int steps)
    {
        Vector3 foot = WalkedFoot(plan)!.Value;
        StairKit kit = StairKit.Of(plan.Kit);
        int lanes = Lanes(width);
        Vector2 dir = Forward(plan.StartHeading), at = new Vector2(foot.x, foot.z);
        // None where something within reach would not hold one up (RowHeld).
        for (int i = 1; i <= floors + steps; i++)
        {
            bool floor = i <= floors;
            if (!RowHeld(kit, floor ? kit.Floor : kit.Stair, at - dir * (i * PieceRun), plan.StartHeading,
                    floor ? foot.y : foot.y - (i - floors) * PieceRise, lanes, ground)) return null;
        }
        // The sunk step goes: the first stair down takes its location, uncovered.
        DropSunkFoot(plan);
        float base_ = foot.y;
        int pieces = plan.Pieces.Count, clearances = plan.Clearances.Count;
        var pieceRows = new List<int>(floors + steps + 1) { pieces };
        var clearanceRows = new List<int>(floors + steps + 1) { clearances };
        for (int i = 0; i < floors + steps; i++)
        {
            at -= dir * PieceRun;
            if (i < floors)
            {
                AddRow(plan, kit, StairPieceKind.Landing, kit.Floor, at, plan.StartHeading, base_, lanes, ground, mark: true);
                plan.Landings += lanes;
            }
            else
            {
                base_ -= PieceRise;
                AddRow(plan, kit, StairPieceKind.Stair, kit.Stair, at, plan.StartHeading, base_, lanes, ground, mark: true);
                plan.Stairs += lanes;
            }
            pieceRows.Add(plan.Pieces.Count);
            clearanceRows.Add(plan.Clearances.Count);
        }
        // First in the lists, as a plan lays its pieces from its foot (the sunk step's place): what reads a foot's walked
        // pieces in order (RoadEndRing.PadUnder) found the stair above them first, a rise over the road's end, laid no start
        // pad, and the new bottom stair, standing in the bank, was dropped as buried (at -6464.2,-2888.5 the foot was left
        // 1 m over its road).
        FirstInWalkingOrder(plan.Pieces, pieceRows);
        FirstInWalkingOrder(plan.Clearances, clearanceRows);
        if (plan.LastRowPieces >= 0) { plan.LastRowPieces += plan.Pieces.Count - pieces; plan.LastRowClearances += plan.Clearances.Count - clearances; }
        plan.FootLowered += floors + steps;
        plan.Rise += steps * PieceRise;
        plan.WalkedLength += (floors + steps) * PieceRun;
        plan.Foot = new Vector3(at.x, base_, at.y);
        return plan.Foot;
    }

    /// <summary>The first walked row of <paramref name="plan"/> (every lane of it, as <see cref="Terminal"/> reads its last
    /// row); empty where it has no walked piece.</summary>
    internal static List<StairPiece> FootRow(StairPlan plan)
    {
        var row = new List<StairPiece>();
        int first = plan.Pieces.FindIndex(plan.SunkPieces, p => p.Walked);
        if (first < 0) return row;
        StairPiece start = plan.Pieces[first];
        Vector2 dir = Forward(plan.StartHeading);
        float Along(Vector3 p) => p.x * dir.x + p.z * dir.y;
        // AddRow emits a row's lanes together, supports between them: the lanes of the first row, as Terminal reads the last.
        for (int i = first; i < plan.Pieces.Count; i++)
        {
            StairPiece piece = plan.Pieces[i];
            if (piece.Kind == StairPieceKind.Support) continue;
            if (piece.Kind != start.Kind || piece.Prefab != start.Prefab || piece.Sunk || FloatBits.Abs(piece.Position.y - start.Position.y) > 0.01f
                || FloatBits.Abs(Wrap(piece.YawDegrees - start.YawDegrees + 180f) - 180f) > 0.01f
                || FloatBits.Abs(Along(piece.Position) - Along(start.Position)) > 0.01f) break;
            row.Add(piece);
        }
        return row;
    }

    /// <summary>
    /// Where a plan's foot is walked: its first stair's low edge where it has a sunk step under it (<see cref="StairPlan.Foot"/>),
    /// else its first walked row's back edge's middle (every lane of it, as <see cref="Terminal"/> reads its last row), at that
    /// edge's walking height (a floor's top, a stair's low edge): a staircase down onto a Location's ground starts on that
    /// ground with no sunk step. Null where it has no walked piece. The one foot the finish table (<see cref="FinishFoot"/>)
    /// reads and adds rows below, a road's foot and a Location's alike.
    /// </summary>
    internal static Vector3? WalkedFoot(StairPlan plan)
    {
        if (plan.Foot is Vector3 foot) return foot;
        List<StairPiece> row = FootRow(plan);
        if (row.Count == 0) return null;
        Vector2 dir = Forward(plan.StartHeading);
        float Along(Vector3 p) => p.x * dir.x + p.z * dir.y;
        var surface = row.SelectMany(WalkingSurface).ToList();
        float back = surface.Min(Along);
        var edge = surface.Where(p => Along(p) <= back + 0.01f).ToList();
        return new Vector3(edge.Average(p => p.x), edge.Average(p => p.y), edge.Average(p => p.z));
    }

    /// <summary>How <see cref="FinishFoot"/> finished a foot onto the ground past it.</summary>
    public enum FootFinish { None, Floor, FloorThenDown, DownInPlace, FloorsOn }

    /// <summary>The end rule's cases off a plan's foot (StairEnds, the one reader: the drops at the far corners of the floor its
    /// exit edge, the first stair's low edge, would take, out back along its first heading): the rule's own, and where the
    /// two corners read different cases, the other corner's after it, as a top's are read (<see cref="TopCases"/>).</summary>
    internal static StairEnds.Case[] FootCases(StairPlan plan, Func<float, float, float> ground, float width)
    {
        Vector3 foot = WalkedFoot(plan)!.Value;
        return Cases(StairEnds.FloorDrops(new Vector2(foot.x, foot.z), -Forward(plan.StartHeading), foot.y, width, ground), width);
    }

    /// <summary>
    /// The one owner of a staircase's own foot finished onto the ground past it, whatever meets it there: no road carried on
    /// past it (RoadStairRuns.FinishFootOntoNothing) or a Location's ground it comes down onto (RoadStairRuns.FinishLocationFoot),
    /// read where it is walked (<see cref="WalkedFoot"/>), by the one finish table a top is finished by (<see cref="FinishOrder"/>,
    /// for feet as for tops): the end rule read off the foot (<see cref="FootCases"/>), each
    /// case in turn. A short case (the ground over its low edge: sunk) is finished as it is, its bare stair stepped off. A foot
    /// that is a floor already (its search's) with a way off, in a floor's case, is kept as it is, as such a top is. Else the
    /// case's finishes in the table's order, back to back before a landing: a floor at the foot's
    /// height out from it (<see cref="FootFinish.Floor"/>; a floor's case, as a top's gets its floor); stairs on down in place
    /// (<see cref="FootFinish.DownInPlace"/>), each one stair, then up to <see cref="MostExtended"/>; the floor and stairs on
    /// down off its far edge (<see cref="FootFinish.FloorThenDown"/>), the same; then more level floors out, up to
    /// <see cref="MoreTopFloors"/> more (<see cref="FootFinish.FloorsOn"/>). A foot has no stairs past it to step back from
    /// (taking stairs off a foot only raises it): the table's step back is left out at a foot. Each kept only where
    /// <paramref name="finished"/> (the end reader on it: a way off, finished as its rule chose) and <paramref name="fits"/>
    /// say so; with none the plan is as it was (bare, and the audit reads it unfinished). The one owner of staircase ends
    /// (docs/OWNERS.md).
    /// </summary>
    public static FootFinish FinishFoot(StairPlan plan, Func<float, float, float> ground, float width, Func<StairPlan, bool> fits,
        Func<StairPlan, bool> finished)
    {
        if (WalkedFoot(plan) == null || !plan.Reached) return FootFinish.None;
        StairPlan start = plan.Copy(deepPieces: true);
        foreach (StairEnds.Case rule in FootCases(plan, ground, width))
        {
            // A short case: as it is. A floor already, with a way off, in a floor's case: as it is, as a top is (FinishCase).
            if (rule == StairEnds.Case.Short) return FootFinish.None;
            if (rule == StairEnds.Case.Floor && plan.StartsOnFloor && finished(plan)) return FootFinish.None;
            var order = new List<(FootFinish finish, int floors, int steps)>();
            foreach (Try t in FinishOrder(rule, foot: true))
                switch (t)
                {
                    case Try.Floor: order.Add((FootFinish.Floor, 1, 0)); break;
                    case Try.DownInPlace: for (int s = 1; s <= MostExtended; s++) order.Add((FootFinish.DownInPlace, 0, s)); break;
                    case Try.FloorThenDown: for (int s = 1; s <= MostExtended; s++) order.Add((FootFinish.FloorThenDown, 1, s)); break;
                    case Try.FloorsOn: for (int f = 2; f <= MoreTopFloors + 1; f++) order.Add((FootFinish.FloorsOn, f, 0)); break;
                }
            foreach (var (finish, floors, steps) in order)
            {
                plan.Restore(start);
                if (AddFootRows(plan, ground, width, floors, steps) != null && finished(plan) && fits(plan)) return finish;
            }
            plan.Restore(start);
        }
        return FootFinish.None;
    }

    /// <summary>The rows appended to <paramref name="list"/> (each from one of <paramref name="bounds"/> to the next), each laid
    /// a rise under the one before, moved to its front in walking order: the lowest row first.</summary>
    private static void FirstInWalkingOrder<T>(List<T> list, List<int> bounds)
    {
        int from = bounds[0], added = list.Count - from;
        if (added <= 0) return;
        var moved = new List<T>(added);
        for (int r = bounds.Count - 2; r >= 0; r--) moved.AddRange(list.GetRange(bounds[r], bounds[r + 1] - bounds[r]));
        list.RemoveRange(from, added);
        list.InsertRange(0, moved);
    }

    /// <summary>How many stairs from a flight's foot pay for standing out past a ledge's edge (<see cref="HangsOverEdge"/>): the bottom step
    /// (just the bottom step of stairs).</summary>
    public const int EdgeStairs = 1;

    /// <summary>What a foot stair standing out past a ledge's edge costs the search, a metre of the drop beside it: priced,
    /// not refused, so a foot on a road's bench along a slope (its edge as sharp) is still laid where nothing else is.</summary>
    public const float EdgeWeight = 4f;

    /// <summary>Ground more than this under a stair's base, past a ledge's edge, is a drop it stands out over.</summary>
    public const float EdgeDrop = 0.5f;

    /// <summary>A ledge: across a stair's half-width, the ground under it falls no more than this a metre.</summary>
    public const float LedgeFlat = 0.35f;

    /// <summary>An edge: across the other half-width the ground falls at least this a metre.</summary>
    public const float EdgeSharp = 1f;

    /// <summary>How far under a stair's base the ground at its middle may lie and the stair still rest on it, for
    /// <see cref="HangsOverEdge"/>'s ledge price: ground contact, not a player's step (0.3 m, the step's value when the
    /// step was 0.3 m; kept when the step went to 0.2 m, so the search's pricing of ledges does not move with it).</summary>
    internal const float LedgeContact = 0.3f;

    /// <summary>
    /// How far a stair from <paramref name="start"/> along <paramref name="dir"/>, its base at <paramref name="baseHeight"/>,
    /// stands out over the drop past a ledge's sharp edge (0 where it does not): read across its width at its low and high halves, the
    /// ground under its middle within <see cref="LedgeContact"/> of its base (or over it), flat toward one side (falling no more
    /// than <see cref="LedgeFlat"/> a metre) and falling at least <see cref="EdgeSharp"/> a metre toward the other, to more
    /// than <see cref="EdgeDrop"/> under its base. A steady slope crossed is no edge: a stair at -2551.95,1550.05
    /// stood over 0.5 a metre across, side to side.
    /// </summary>
    internal static float HangsOverEdge(Vector2 start, Vector2 dir, Vector2 right, float half, float baseHeight, Func<float, float, float> ground)
    {
        if (UnpricedLedge) return 0f;
        float drop = 0f;
        float side = ExitHalf(2f * half);
        foreach (float along in new[] { PieceRun / 4f, PieceRun * 3f / 4f })
        {
            Vector2 mid = start + dir * along;
            float g0 = ground(mid.x, mid.y);
            if (g0 < baseHeight - LedgeContact) continue;
            float gr = ground(mid.x + right.x * side, mid.y + right.y * side), gl = ground(mid.x - right.x * side, mid.y - right.y * side);
            float fallR = (g0 - gr) / side, fallL = (g0 - gl) / side;
            if (fallR >= EdgeSharp && gr < baseHeight - EdgeDrop && fallL <= LedgeFlat) drop = Mathf.Max(drop, baseHeight - gr);
            if (fallL >= EdgeSharp && gl < baseHeight - EdgeDrop && fallR <= LedgeFlat) drop = Mathf.Max(drop, baseHeight - gl);
        }
        return drop;
    }

    /// <summary>Takes away the step <see cref="Emit"/> sank under a foot (and its supports); the foot itself stays.</summary>
    public static void DropSunkFoot(StairPlan plan)
    {
        if (plan.SunkPieces <= 0) return;
        plan.Pieces.RemoveRange(0, plan.SunkPieces);
        plan.Clearances.RemoveRange(0, plan.SunkClearances);
        if (plan.LastRowPieces >= 0) { plan.LastRowPieces -= plan.SunkPieces; plan.LastRowClearances -= plan.SunkClearances; }
        plan.SunkPieces = plan.SunkClearances = 0;
    }

    /// <summary>The floor rows <paramref name="plan"/> lays at one end, before its first real stair (<paramref name="top"/>
    /// false) or after its last, each a row of floors as wide as the staircase: the rows <see cref="TrimEndFloors"/> counts
    /// its keep in. 0 where it has no real stair.</summary>
    public static int EndFloorRows(StairPlan plan, bool top, float width)
    {
        int lanes = Lanes(width);
        int first = -1, last = -1;
        for (int i = 0; i < plan.Pieces.Count; i++)
            if (plan.Pieces[i].Kind == StairPieceKind.Stair && !plan.Pieces[i].Sunk) { if (first < 0) first = i; last = i; }
        if (first < 0) return 0;
        int floors = 0;
        for (int i = top ? last + 1 : 0; i < (top ? plan.Pieces.Count : first); i++)
            if (plan.Pieces[i].Kind == StairPieceKind.Landing) floors++;
        return floors / lanes;
    }

    /// <summary>
    /// A copy of <paramref name="plan"/> with the level floors at one end taken away but the <paramref name="keep"/> floor rows
    /// next to its stair (RoadStairRuns.TopLandings: one landing row at each end), for the road to carry on over to that row
    /// (RoadStairRuns.CarryRoadOntoStairs judges whether the road can; at a top as part of the met row): at its foot (<paramref name="top"/> false) every floor
    /// and wedge filler before the first row kept, the foot then starting on that row, which stays as laid; at its top every
    /// floor and filler past the last row kept, level with its end, the top then ending on that row's far edge. Their
    /// clearances and cuts go with them, and the turns counted with them leave its stats; a foot's ring is the caller's to
    /// set. Never through the kept rows: null where <paramref name="keep"/> is under one, where that end has no floor past
    /// them (<see cref="EndFloorRows"/> no more than <paramref name="keep"/>), or is not as a plain layout leaves it (a sunk
    /// step already under floors, a foot lowered, a floor off the end's height).
    /// </summary>
    public static StairPlan? TrimEndFloors(StairPlan plan, bool top, int keep, float width)
    {
        if (keep < 1 || !plan.Reached || plan.Pieces.Count == 0) return null;
        int lanes = Lanes(width);
        // A piece with a footprint (a stair, a floor or a filler; a support has none): its level and its cuts go with it. Not
        // whether it is walked (StairPiece.Walked): a filler's cuts go with it too.
        static bool HasFootprint(StairPiece p) => p.Kind != StairPieceKind.Support;
        // The walked pieces' clearances follow them in order (AddClearance): a stair's two stretches, a floor's or filler's one.
        static int Stretches(StairPiece p) => p.Kind == StairPieceKind.Stair ? ClearanceStretches : p.Kind == StairPieceKind.Support ? 0 : 1;
        int first = -1, last = -1;
        for (int i = 0; i < plan.Pieces.Count; i++)
            if (plan.Pieces[i].Kind == StairPieceKind.Stair && !plan.Pieces[i].Sunk) { if (first < 0) first = i; last = i; }
        if (first < 0) return null;
        // A floor row that belongs to a turn square (adjacent to a kept filler, stair, or differently-headed landing)
        // must never be sliced in half (trimming its first row off would leave a 4 m x 2 m sideways finger sticking
        // out of its foot square).
        bool TouchesKeptTurn(int rFrom, int rTo)
        {
            for (int i = rFrom; i < rTo; i++)
            {
                StairPiece g = plan.Pieces[i];
                if (g.Kind != StairPieceKind.Landing) continue;
                var gf = Footprint(g);
                Vector2 gDir = Forward(gf.heading), gRight = Right(gf.heading);
                Vector2 gMid = gf.back + gDir * (gf.depth * 0.5f);
                for (int j = 0; j < plan.Pieces.Count; j++)
                {
                    if (j >= rFrom && j < rTo) continue;
                    StairPiece k = plan.Pieces[j];
                    if (k.Kind == StairPieceKind.Support) continue;
                    if (k.Kind == StairPieceKind.Landing && FloatBits.Abs(Mathf.DeltaAngle(k.YawDegrees, g.YawDegrees)) < 68f) continue;
                    var kf = Footprint(k);
                    if (FloatBits.Abs(kf.height - gf.height) > 0.35f
                        && !(k.Kind == StairPieceKind.Stair && FloatBits.Abs(kf.height + PieceRise - gf.height) <= 0.35f)) continue;
                    Vector2 kDir = Forward(kf.heading), kRight = Right(kf.heading);
                    for (int e = 0; e < 4; e++)
                    {
                        Vector2 outward = e switch { 0 => gRight, 1 => -gRight, 2 => gDir, _ => -gDir };
                        float reach = (e < 2 ? gf.across : gf.depth) * 0.5f + EndReach;
                        if (OnFootprint(kf.back, kDir, kRight, kf.depth, kf.across, gMid + outward * reach, 0.05f))
                            return true;
                    }
                }
            }
            return false;
        }
        // The pieces that go: [from, to).
        int from, to;
        float level;
        if (!top)
        {
            if (plan.SunkPieces > 0 || plan.FootLowered > 0) return null;
            // All but the last keep rows of floors: the foot starts on the first row kept (one of the floors, as laid).
            // Step back if removing a row would slice a turn square walked onto by a kept filler/stair.
            int remove = EndFloorRows(plan, top: false, width) - keep;
            from = 0; to = -1;
            while (remove > 0)
            {
                int rows = 0, inRow = 0, cand = -1;
                for (int i = 0; i < first && cand < 0; i++)
                    if (plan.Pieces[i].Kind == StairPieceKind.Landing && ++inRow == lanes) { inRow = 0; if (++rows == remove) cand = i + 1; }
                if (cand >= 0 && cand < first && plan.Pieces[cand].Kind == StairPieceKind.Landing && !TouchesKeptTurn(0, cand))
                { to = cand; break; }
                remove--;
            }
            if (to < 0) return null;
            level = Footprint(plan.Pieces[to]).height;
        }
        else
        {
            level = plan.End.y;
            int totalRows = EndFloorRows(plan, top: true, width);
            from = -1;
            for (int kKeep = keep; kKeep < totalRows && from < 0; kKeep++)
            {
                int rows = 0, inRow = 0, cand = -1;
                for (int i = last + 1; i < plan.Pieces.Count && cand < 0; i++)
                {
                    if (plan.Pieces[i].Kind != StairPieceKind.Landing) continue;
                    if (++inRow == lanes) { inRow = 0; if (++rows == kKeep) cand = i + 1; }
                }
                if (cand >= 0 && cand < plan.Pieces.Count && !TouchesKeptTurn(cand, plan.Pieces.Count))
                    from = cand;
            }
            if (from < 0) return null;
            to = plan.Pieces.Count;
        }
        int floors = 0;
        for (int i = from; i < to; i++)
        {
            StairPiece p = plan.Pieces[i];
            if (!HasFootprint(p)) continue;
            if (p.Kind == StairPieceKind.Stair || FloatBits.Abs(Footprint(p).height - level) > 0.05f) return null;
            if (p.Kind == StairPieceKind.Landing) floors++;
        }
        if (floors == 0) return null;
        StairPlan c = plan.Copy();
        int clearancesFrom = 0, clearancesTo = 0;
        for (int i = 0; i < to; i++) { if (i < from) clearancesFrom += Stretches(plan.Pieces[i]); clearancesTo += Stretches(plan.Pieces[i]); }
        if (top) clearancesTo = c.Clearances.Count;
        var gone = new List<StairPiece>();
        for (int i = from; i < to; i++) { if (HasFootprint(plan.Pieces[i])) gone.Add(plan.Pieces[i]); Untally(c, plan.Pieces[i]); }
        c.Pieces.RemoveRange(from, to - from);
        c.Clearances.RemoveRange(clearancesFrom, clearancesTo - clearancesFrom);
        // Their cuts: those under a piece that went (CutUnder, the cut owner's), no higher than its walking height; their floors
        // and walk leave its stats by the row (TallyAway, the one owner of what a trim takes, as TrimBelow and TrimAbove).
        c.Cuts.RemoveAll(cut => gone.Exists(p => CutUnder(p, cut) && cut.y <= Footprint(p).height + 0.01f));
        TallyAway(c, gone, width);
        if (!top)
        {
            if (c.LastRowPieces >= 0) { c.LastRowPieces -= to - from; c.LastRowClearances -= clearancesTo - clearancesFrom; }
            // The first row kept: its back edge is the foot, and it is the heading it is laid on.
            float heading = c.Pieces[0].YawDegrees;
            Vector2 back = RowCentre(c.Pieces, 0, lanes) - Forward(heading) * (PieceRun / 2f);
            c.Foot = new Vector3(back.x, level, back.y);
            c.StartHeading = heading;
            c.FootFloorsTrimmed = floors;
        }
        else
        {
            // The last floor row kept is its last row: its end its far edge.
            int row = from - lanes, rowClearances = 0;
            for (int i = 0; i < row; i++) rowClearances += Stretches(c.Pieces[i]);
            StairPiece floor = c.Pieces[row];
            Vector2 centre = RowCentre(c.Pieces, row, lanes);
            float heading = floor.YawDegrees;
            Vector2 edge = centre + Forward(heading) * (PieceRun / 2f);
            c.End = new Vector3(edge.x, level, edge.y);
            c.EndHeading = heading;
            c.LastRowPieces = row; c.LastRowPieceCount = lanes;
            c.LastRowClearances = rowClearances; c.LastRowClearanceCount = lanes;
            c.LastRowKind = StairPieceKind.Landing; c.LastRowStart = centre - Forward(heading) * (PieceRun / 2f);
            c.LastRowHeading = heading; c.LastRowHeight = level;
            c.TopFloorsTrimmed = floors;
        }
        return c;
    }

    /// <summary>The centre of the row of <paramref name="count"/> pieces from <paramref name="from"/>.</summary>
    private static Vector2 RowCentre(List<StairPiece> pieces, int from, int count)
    {
        float x = 0f, z = 0f;
        for (int i = from; i < from + count; i++) { x += pieces[i].Position.x; z += pieces[i].Position.z; }
        return new Vector2(x / count, z / count);
    }

    /// <summary>
    /// Where the ground a walker comes onto a staircase's foot from rises into a bank (straight back from its first stair and
    /// 45 degrees either side, more than a step over the foot plus what its road climbs to it there, RoadPitches.ClimbToFoot:
    /// its level landing), a small level apron cut
    /// there at the foot's height by the road's earthwork: <see cref="ApronDepth"/> back and the foot's width plus a metre
    /// either side, blended into the bank, and only where no cut is deeper than <see cref="RoadRules.ShapedLimit"/> (the record passed) (foot
    /// at -8018,-660 against a bank: minor earthworks give it space). Returns the
    /// cut points added; none for a foot that opens onto flat ground.
    /// </summary>
    public static int CutFootApron(StairPlan plan, Func<float, float, float> ground, float width, float cap, RoadRules rules)
    {
        if (plan.Foot is not Vector3 foot || !plan.Reached) return 0;
        Vector2 at = new Vector2(foot.x, foot.z), back = Forward(Wrap(plan.StartHeading + 180f)), across = Right(plan.StartHeading);
        float height = foot.y;
        bool bank = false;
        foreach (float side in new[] { -45f, 0f, 45f })
        {
            Vector2 dir = Forward(Wrap(plan.StartHeading + 180f + side));
            foreach (float d in new[] { 1f, 2f, 4f })
            {
                Vector2 p = at + dir * d;
                if (!WithinStepUnder(height + RoadPitches.ClimbToFoot(rules, d, cap), ground(p.x, p.y))) bank = true;
            }
        }
        if (!bank) return 0;
        var cuts = new List<Vector3>();
        float half = width / 2f + 1f, target = height - CutBelowSurface, deepest = 0f;
        for (float d = CutSpacing / 2f; d < ApronDepth; d += CutSpacing)
            for (float side = -half + CutSpacing / 2f; side < half; side += CutSpacing)
            {
                Vector2 p = at + back * d + across * side;
                float g = ground(p.x, p.y);
                if (g <= target) continue;
                deepest = Mathf.Max(deepest, g - target);
                cuts.Add(new Vector3(p.x, target, p.y));
            }
        if (cuts.Count == 0 || deepest > rules.ShapedLimit) return 0;
        plan.Cuts.AddRange(cuts);
        plan.MaxCut = Mathf.Max(plan.MaxCut, deepest);
        plan.FootApron = cuts.Count;
        return cuts.Count;
    }

    /// <summary>How far back from a foot its apron is cut (<see cref="CutFootApron"/>).</summary>
    public const float ApronDepth = 3f;
}
