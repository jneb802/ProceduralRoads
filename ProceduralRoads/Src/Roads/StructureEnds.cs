using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The one owner of a crossing's ends: where the road meets every crossing, of every kind and kit alike (a viaduct over a
/// valley or a river, a bridge or a ford's span in any kit, a waded or raised ford). An end, as the network and the road
/// see it, is a point and a height on the road: the foot of the stairs laid down from the deck to it, the deck's edge
/// where it has none, the bank where the crossing is road. It is decided while the road is searched
/// (<see cref="MeetEnds"/>), among the ways the road can meet it:
/// <list type="number">
/// <item>the whole run's foot, the stairs marched down from the deck until they land (<see cref="Natural"/>; a viaduct's
/// sit nearest the ground the road arrives on, <see cref="Decide"/>);</item>
/// <item>the foot of each row up the flight, the stairs laid only down to it, its ground filled level with it (the landing
/// step a staircase's flight takes too, RoadStairRuns.Land), down to the deck's edge itself, met level with no stairs;</item>
/// <item>each of those again as earthwork, the landing filled over ground under the road's floor.</item>
/// </list>
/// A way is a candidate only where the road reaches it: its foot over the road's floor, the road brought in along its
/// line or from its landing pad on that line, a landing a road's width deep between the foot and a road met from the side
/// (<see cref="Approach"/>: an end never leads away from the road), and the ground from there out within the
/// earthwork cap and the grade cap of a road level with the foot (RoadStairRuns.Land, which raises any other road on the
/// landing to it). Every candidate is priced (<see cref="Price"/>: stairs cost, meeting level costs nothing, earthwork
/// costs less than the stairs it saves, so a higher deck is approached flat; a low deck is met by a step or two,
/// <see cref="Low"/>) and the cheapest is taken, a low structure's two ends as a pair (<see cref="Pair"/>), and saved with the crossing
/// (<see cref="RoadCrossing.FromEnd"/>); the road runs to its foot on its line, levelled over its last
/// <see cref="ApronLength"/> to its height; a deck flight (<see cref="ShortFlight"/>) or a staircase lays its stairs down to it. Two
/// structures' facing ends with too little ground between them for each end's own are met together, on one landing
/// between them (<see cref="Share"/>). A crossing with an end no way reaches is searched round.
/// </summary>
public static partial class StructureEnds
{
    /// <summary>The road's last stretch before a structure's end that is levelled to the end's height and centred on its
    /// line (extending the earthwork slightly, the last ~6-8 m).</summary>
    public const float ApronLength = 7f;

    /// <summary>
    /// How far the road runs on past its meeting point, under the structure's joining piece: the deck's end module where
    /// the end is flush, the bottom step where it has stairs. The stairs' rule, generalised: a staircase's joining pieces sit ON the road, so the road is
    /// levelled right up under them, and a deck end does the same. The terrain is cut or filled to the meeting height there
    /// and the joining piece stands on it, so no gap is left where the road's earthwork stops.
    /// </summary>
    public const float JoinOverlap = 2f;

    /// <summary>The middle of the end's step <paramref name="k"/> (0 at the edge): its origin, a half run out from the joint above it. The one owner of end steps of bridges, viaducts and stairs meeting a road (docs/OWNERS.md).</summary>
    public static Vector2 StepCentre(Vector2 edge, Vector2 up, int k) => edge - up * (BridgeLayout.StairHalfRun + k * StairLayout.PieceRun);

    /// <summary>The joint <paramref name="steps"/> steps out from the edge: the foot of that many steps (0 is the edge). The one owner of end steps of bridges, viaducts and stairs meeting a road (docs/OWNERS.md).</summary>
    public static Vector2 StepJoint(Vector2 edge, Vector2 up, int steps) => edge - up * (StairLayout.PieceRun * steps);

    /// <summary>The base of the end's step <paramref name="k"/>, <paramref name="height"/> being the walking surface at the edge:
    /// k + 1 rises under it; of steps that <paramref name="climb"/> from the edge (End.Climbs, the mirror), k rises over it. The one
    /// owner of end steps of bridges, viaducts and stairs meeting a road (docs/OWNERS.md).</summary>
    public static float StepBase(float height, int k, bool climb = false) =>
        climb ? height + StairLayout.PieceRise * k : height - StairLayout.PieceRise * (k + 1);

    /// <summary>The walking surface at the end's joint <paramref name="j"/> (0 at the edge, at <paramref name="height"/>): a rise
    /// lower each joint out, or higher where the steps <paramref name="climb"/>.</summary>
    public static float JointHeight(float height, int j, bool climb = false) =>
        climb ? height + j * StairLayout.PieceRise : height - j * StairLayout.PieceRise;

    /// <summary>One end of a structure as it meets the road.</summary>
    public readonly struct End
    {
        /// <summary>The middle of the structure's end edge: where its walking surface stops, or its stairs leave it.</summary>
        public readonly Vector2 Edge;
        /// <summary>The way onto the structure, along its line.</summary>
        public readonly Vector2 Up;
        /// <summary>The structure's walking surface at the edge.</summary>
        public readonly float Height;
        /// <summary>Stairs down from the edge, each <see cref="StairLayout.PieceRise"/> down and
        /// <see cref="StairLayout.PieceRun"/> out; 0 where the road runs onto the structure flush. Under 0: that many stairs up from the edge to a bank over the deck, each a rise up and a run out (the
        /// mirror, <see cref="Climbs"/>).</summary>
        public readonly int Steps;
        /// <summary>The crossing is road here (a waded or raised ford, a span too short for a deck): the road runs on over
        /// it at its own height, nothing is laid and nothing held.</summary>
        public readonly bool Road;
        /// <summary>Set where the end is met by a flight off the deck (<see cref="DeckFlight"/>):
        /// this end is then the flight's foot as the road meets it (flush, no steps), and the flight holds the deck's own end.
        /// Not saved with the crossing.</summary>
        public readonly DeckFlight? Flight;
        /// <summary>Set where this end is met flush at the deck's edge for the road's own staircase off the deck's end row
        /// (<see cref="RoadCrossing.FromRowStairs"/>, <see cref="RoadCrossing.ToRowStairs"/>): no end stairs and no bank arch
        /// across the flight's exit (<see cref="DvergrViaduct.BankParapet"/>).</summary>
        public readonly bool RowStairs;
        public End(Vector2 edge, Vector2 up, float height, int steps, bool road = false, DeckFlight? flight = null, bool rowStairs = false)
        {
            Edge = edge; Up = up; Height = height; Steps = steps; Road = road; Flight = flight; RowStairs = rowStairs;
        }
        /// <summary>Whether the stairs climb from the edge to the road (<see cref="Steps"/> under 0): the road meets the end
        /// over the deck.</summary>
        public bool Climbs => Steps < 0;
        /// <summary>How many stairs are laid, up or down.</summary>
        public int StepCount => Steps < 0 ? -Steps : Steps;
        /// <summary>The steps of the way this end is met by, as it is priced, paired and planned: <see cref="Steps"/>, or of a short end met
        /// by a flight off its deck (<see cref="DeckFlight.Short"/>) the steps it
        /// stands for, under 0 up (<see cref="DeckFlight.Climbs"/>).</summary>
        public int WaySteps => Flight is { Short: > 0 } f ? (f.Climbs ? -f.Short : f.Short) : Steps;
        /// <summary>The stairs' rise, up or down.</summary>
        public float Rise => StepCount * StairLayout.PieceRise;
        /// <summary>How far the road runs on past its meeting point under the joining piece: <see cref="JoinOverlap"/>, where the
        /// joining piece (the deck's end module, or the bottom step) stands on the road; none where the stairs climb to the road,
        /// whose top step meets it edge to edge in its cut, not on the road.</summary>
        public float Overlap => Climbs ? 0f : JoinOverlap;
        /// <summary>The way onto the structure where the road meets it: along its line, or onto a flight off its deck at the
        /// flight's foot (<see cref="Flight"/>).</summary>
        public Vector2 RoadUp => Flight?.FootUp ?? Up;
        /// <summary>Where the road ends: the foot of the stairs, a flight's foot, or the edge.</summary>
        public Vector2 Meet => Flight?.Foot ?? StepJoint(Edge, Up, StepCount);
        /// <summary>The road's height there.</summary>
        public float MeetHeight => Flight?.FootHeight ?? JointHeight(Height, StepCount, Climbs);
        /// <summary>The far end of the road's levelled apron, on the structure's line (a flight's: on its foot's line).</summary>
        public Vector2 Apron => Meet - RoadUp * ApronRun;
        /// <summary>How far the road is levelled at <see cref="MeetHeight"/> out from the meeting point: <see cref="ApronLength"/>, and where
        /// the road runs on under no joining piece (<see cref="Overlap"/>, steps that climb) the stretch it would have run there too, so
        /// every end's levelled stretch is <see cref="ApronLength"/> + <see cref="JoinOverlap"/> from its joint, as the planner levels it
        /// (RoadSpatialGrid.LevelledEnds).</summary>
        public float ApronRun => ApronLength + JoinOverlap - Overlap;
        /// <summary>Where the road ends: <see cref="JoinOverlap"/> past the meeting point, under the joining piece.</summary>
        public Vector2 Joint => Meet + RoadUp * Overlap;
        /// <summary>Whether <paramref name="p"/> lies on the stretch the road runs on under the joining piece (from the
        /// meeting point to <see cref="Joint"/>, <paramref name="halfWidth"/> either side of the line).</summary>
        public bool UnderTheJoint(Vector2 p, float halfWidth)
        {
            Vector2 up = RoadUp;
            float along = Vector2.Dot(p - Meet, up);
            Vector2 across = new(-up.y, up.x);
            return along >= -0.25f && along <= Overlap + 0.25f && FloatBits.Abs(Vector2.Dot(p - Meet, across)) <= halfWidth;
        }
        /// <summary>Whether <paramref name="p"/> lies on the road levelled at <see cref="MeetHeight"/> where it meets the end: its apron out
        /// from the meeting point (<see cref="ApronRun"/>, to <see cref="Apron"/>) and the stretch on under the joining piece
        /// (<see cref="UnderTheJoint"/>), along the end's line, <paramref name="halfWidth"/> either side of it.</summary>
        public bool OnItsLevelledRoad(Vector2 p, float halfWidth)
        {
            Vector2 up = RoadUp;
            float along = Vector2.Dot(p - Meet, up);
            Vector2 across = new(-up.y, up.x);
            return along >= -ApronRun - 0.25f && along <= Overlap + 0.25f && FloatBits.Abs(Vector2.Dot(p - Meet, across)) <= halfWidth;
        }
        /// <summary>Whether <paramref name="p"/> lies on the road the joining piece covers: under the joint (<see cref="UnderTheJoint"/>)
        /// and past the meeting point by more than the joint's own slack, as the stairs' unpainted stretch starts
        /// (<see cref="UnderTheStairs"/>). A walker stands on the piece there, not on the ground: what a judge of the walked ground
        /// leaves out (RoadNetworkGenerator.FinishedRefusal; the offline gate's "covered" points read the same).</summary>
        public bool Covers(Vector2 p, float halfWidth) => UnderTheJoint(p, halfWidth) && Vector2.Dot(p - Meet, RoadUp) > 0.25f;
        /// <summary>Whether <paramref name="p"/> lies on the road past where the paint stops, under the end's stairs (inward
        /// of <see cref="Meet"/>, their foot, up to <see cref="Joint"/>, <paramref name="halfWidth"/> either side of the
        /// line). That road is levelled for the bottom step to stand on but not painted: the paint stops at the stairs' foot.
        /// An end met level has none: its road is painted on under the deck's end like any road, so no grass grows at the
        /// deck's edge or up through its planks (the ground under the deck itself is cut below it, BridgeStructures.GroundUnderDeck).
        /// A flight's foot is a staircase's foot: its road stops there too.</summary>
        public bool UnderTheStairs(Vector2 p, float halfWidth)
        {
            if (Steps <= 0 && Flight == null) return false;
            Vector2 up = RoadUp;
            float along = Vector2.Dot(p - Meet, up);
            Vector2 across = new(-up.y, up.x);
            return along > 0.25f && along <= JoinOverlap + 0.25f && FloatBits.Abs(Vector2.Dot(p - Meet, across)) <= halfWidth;
        }
        public bool IsSet => Up != default;
        /// <summary>A structure's end the road is held to: set, and not road.</summary>
        public bool IsStructure => IsSet && !Road;
        /// <summary>Whether the road meets the end at a stair's low edge, whose slope meets the ground (steps down from the deck, or a
        /// flight's foot); else at a walking edge (the deck's edge met flush, the top step's edge of steps up).</summary>
        public bool MeetsAtALowEdge => Flight?.LowEdge ?? Steps > 0;
    }

    /// <summary>
    /// Whether a walker steps between <paramref name="end"/> and its road on <paramref name="ground"/> (the finished ground with the
    /// roads on it, StairEnds.GroundOf): off the edge the road meets (<see cref="End.Meet"/>, at <see cref="End.MeetHeight"/>: the deck's
    /// edge met flush, the top step's edge of steps up, the bottom step's low edge of steps down, a flight's foot) onto the road just
    /// past it, by the staircase ends' one reader (StairEnds.StepsOntoItsRoad: within StairLayout.FinishedStepUp, the finished ground's step; at a stair's low edge up to a
    /// rise over). <paramref name="off"/>: the ground less the walking height there. The one finished-ground check of a road meeting a
    /// structure's end (RoadNetworkGenerator.FinishedRefusal; the end survey counts it).
    /// </summary>
    public static bool WalksOntoItsRoad(End end, Func<float, float, float> ground, out float off)
    {
        using IDisposable finishedStep = StairLayout.OnTheFinishedGround();
        return StairEnds.StepsOntoItsRoad(end.Meet, -end.RoadUp, end.MeetHeight, RoadConstants.RoadWidth, end.MeetsAtALowEdge, ground, out off);
    }

    /// <summary>How <paramref name="end"/> meets its road, for a log line: a flight, flush, or steps up or down by count (1-3, 4 or
    /// more).</summary>
    internal static string MeetKind(End end) =>
        end.Flight is { Short: > 0 } s ? (s.Climbs ? "up " : "down ") + (s.Short <= 3 ? "1-3" : "4+") + " flight" : end.Flight != null ? "flight" : end.Steps == 0 ? "flush" : (end.Climbs ? "up " : "down ") + (end.StepCount <= 3 ? "1-3" : "4+");

    /// <summary>
    /// Which of a road's <paramref name="points"/> are stored unpainted (RoadSpatialGrid.RoadPoint.unpainted): those under
    /// the stairs at any of <paramref name="ends"/> (<see cref="End.UnderTheStairs"/>). The road there is levelled like any
    /// other, so the stairs stand on level ground, but its paint stops at the stairs' foot. An end met level paints its road
    /// on under the deck's end. Null where every point is painted.
    /// </summary>
    public static List<bool>? Unpainted(IReadOnlyList<Vector2> points, IReadOnlyList<End> ends, float halfWidth)
    {
        int endCount = ends.Count;
        if (endCount == 0) return null;
        List<bool>? unpainted = null;
        for (int i = 0; i < points.Count; i++)
        {
            Vector2 pt = points[i];
            for (int e = 0; e < endCount; e++)
            {
                End end = ends[e];
                if (end.IsSet && end.UnderTheStairs(pt, halfWidth))
                {
                    unpainted ??= new List<bool>(new bool[points.Count]);
                    unpainted[i] = true;
                    break;
                }
            }
        }
        return unpainted;
    }

    /// <summary>
    /// The height the road arrives at, outward of <paramref name="from"/> along <paramref name="outward"/> over
    /// <see cref="ApronLength"/>: the mean of the ground there, every metre. Where the bank is a steep rim the road comes
    /// to on its top (for example 45.0 m at the bank point, 51.4 m eight metres out), this is the road's height, not
    /// the rim's foot.
    /// </summary>
    public static float Arrival(Vector2 from, Vector2 outward, Func<Vector2, float> ground)
    {
        float sum = 0f;
        int n = 0;
        for (float d = 0f; d <= ApronLength + 1e-3f; d += 1f, n++)
            sum += ground(from + outward * d);
        return sum / n;
    }

    /// <summary>
    /// An end at <paramref name="edge"/> whose walking surface is <paramref name="height"/>: the stairs, 0 to
    /// <paramref name="mostSteps"/> of them, whose foot sits nearest the ground the road arrives on beyond it (the mean
    /// over the apron from the foot on); none where that is under half a rise. A half-rise tie (one count's foot half a rise
    /// over the ground, the next's half a rise into it) goes to the foot into the ground, the stair more, never hanging half a
    /// rise over it; any other tie to fewer steps. Past a flush end, from that count outward,
    /// the first whose foot stands on its ground where the road meets it (<see cref="StandsOnItsGround"/>), as the end march laid
    /// steps until their exit edge landed: a foot over a shelf before the next channel, or a far deck edge short of its bank over
    /// the water, takes the stairs that reach the ground there; where none does, the nearest (an end no way meets is refused). Read by default to one step
    /// past the one cap (<see cref="MostEndSteps"/> + 1), so a bank taken past the cap reads past it (a viaduct's refusal,
    /// DvergrViaduct.EndStairsPastMost; a flight); no way past the cap is offered (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>).
    /// </summary>
    public static End Decide(Vector2 edge, Vector2 up, float height, Func<Vector2, float> ground, int mostSteps = -1)
    {
        if (mostSteps < 0) mostSteps = MostEndSteps + 1;
        int best = 0;
        float bestOff = float.MaxValue, bestOver = 0f;
        for (int s = 0; s <= mostSteps; s++)
        {
            Vector2 foot = edge - up * (StairLayout.PieceRun * s);
            // The foot over the ground the road arrives on (under it where negative).
            float over = height - s * StairLayout.PieceRise - Arrival(foot, -up, ground), off = FloatBits.Abs(over);
            bool intoTheGround = off <= bestOff + 1e-3f && over <= 0f && bestOver > 0f;
            if (off < bestOff - 1e-3f || intoTheGround) { best = s; bestOff = off; bestOver = over; }
            // Past a flush end that already meets the arriving road (under half a rise off it; half a rise is a tie), no stairs.
            if (s == 0 && !TakesSteps(off)) return new End(edge, up, height, 0);
        }
        // From the nearest outward, the first count whose foot stands on its ground (the march's landed test).
        for (int s = best; s <= mostSteps; s++)
            if (StandsOnItsGround(new End(edge, up, height, s), ground)) return new End(edge, up, height, s);
        return new End(edge, up, height, best);
    }

    /// <summary>Whether <paramref name="end"/>'s foot stands on <paramref name="ground"/> (the ground the end is decided on, before
    /// roads) where the road meets it, read as the walk-onto owner reads an end's edge (both corners, StairLayout.EndReach out):
    /// over the ground by no more than half a rise (a foot on its ground, StairLayout.StairFitsFrom, as <see cref="RowsOffered"/>
    /// reads a row's foot; a half-rise tie by the apron <see cref="Decide"/> has already sent into the ground), and into it by no more than a rise at
    /// a stair's low edge (the walk-onto owner's band, the stair's slope meeting it), half a rise at a deck's edge. The road
    /// meets the foot within that band by its own earthwork.</summary>
    internal static bool StandsOnItsGround(End end, Func<Vector2, float> ground)
    {
        var (l, r) = StairEnds.Corners(end.Meet, -end.RoadUp, RoadConstants.RoadWidth, StairLayout.EndReach);
        float into = end.MeetsAtALowEdge ? StairLayout.PieceRise : StairLayout.StairFitsFrom;
        float overL = end.MeetHeight - ground(l);
        if (float.IsNaN(overL) || overL > StairLayout.StairFitsFrom + 1e-3f || -overL > into + 1e-3f) return false;
        float overR = end.MeetHeight - ground(r);
        if (float.IsNaN(overR) || overR > StairLayout.StairFitsFrom + 1e-3f || -overR > into + 1e-3f) return false;
        return true;
    }

    /// <summary>Whether a bank <paramref name="off"/> the deck takes the end by steps: half a rise or more
    /// (<see cref="StairLayout.StairFitsFrom"/>; at half a rise the tie goes to the stair, <see cref="Decide"/>). Decide's first
    /// test, and its mirror up (<see cref="BankSteps"/>).</summary>
    private static bool TakesSteps(float off) => off > StairLayout.StairFitsFrom - 1e-3f;

    /// <summary>Whether a road can be laid at <paramref name="end"/>'s meeting height: under the floor every road on land is
    /// built up to (RoadWater.DryFloor) by less than half a rise (<see cref="StairLayout.StairFitsFrom"/>). The road
    /// stands on its floor there, so the end's bottom stair clips into it by up to that, its slope coming up out of the road
    /// (the flex a staircase's foot has onto a road), rather than the end being met a row up on a landing of fill. A foot
    /// further under it, down a bank into shallow water, is never met by the road.</summary>
    public static bool OverTheFloor(End end) => end.MeetHeight >= RoadWater.DryFloor - StairLayout.StairFitsFrom;

    /// <summary>
    /// A crossing's two ends as the road meets them, near (from-bank) end first: those decided and saved with it
    /// (<see cref="RoadCrossing.FromEnd"/>, <see cref="MeetEnds"/>), else as the bank takes them (<see cref="Natural"/>).
    /// Unset (default) where the crossing is road (a waded or raised ford). Every kit lays its stairs from these, and the
    /// generator, the paint rule and the checks read them.
    /// </summary>
    public static (End near, End far) Of(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (crossing == null) return default;
        if (crossing.FromEnd is End near && crossing.ToEnd is End far) return near.IsStructure && far.IsStructure ? (near, far) : default;
        return Natural(crossing, world, rules);
    }

    /// <summary>
    /// A crossing's two ends as the bank takes them, before the road meets them: the stairs from each deck end, near end
    /// first, in the deck the crossing is built with (a viaduct's, <see cref="DvergrViaduct.NaturalEnds"/>, else every other
    /// kit's alike, <see cref="BridgeLayout.NaturalEnds"/>). Unset (default) where the crossing is road: a waded or raised
    /// ford, or a span too short for a deck.
    /// </summary>
    public static (End near, End far) Natural(RoadCrossing crossing, WorldGenerator world, RoadRules rules)
    {
        if (crossing == null || world == null) return default;
        return BridgeStructures.IsViaduct(crossing, world, rules)
            ? DvergrViaduct.NaturalEnds(crossing, world, rules) : BridgeLayout.NaturalEnds(crossing, world);
    }

    /// <summary>
    /// Decides how the road as searched (<paramref name="path"/>) meets each end of every one of
    /// <paramref name="crossings"/>, records it on the crossing (<see cref="RoadCrossing.FromEnd"/>, saved with it) and brings
    /// the road to it: the path then runs to each end's foot on its line, the crossing's <see cref="RoadCrossing.FromIndex"/>
    /// and <see cref="RoadCrossing.ToIndex"/> at the two feet. A crossing that is road has its banks for ends, the path left
    /// as it is. A crossing shared with a road laid before keeps the ends that road met. Of a structure's end the cheapest
    /// way the road reaches is taken (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>, each way dry or else as earthwork within <paramref name="cap"/>),
    /// a low structure's two ends chosen as a pair (<see cref="Pair"/>: both stepped or both flush over one of each);
    /// a structure's end facing the previous structure's with too little ground between them shares one landing with it
    /// (<see cref="Share"/>), both decided together. A stair step the search bought (<paramref name="isStep"/>) is never
    /// cut. Returns the first crossing with an end none of
    /// whose ways the road reaches, the path then as it was at that crossing; null where every end is met. A raised viaduct
    /// (DvergrViaduct.RaisedSteps) with an end no way reaches is lowered a step and every end met again from the road as it
    /// came, down to the deck at grade, so a raise never changes whether a viaduct is built. A valley viaduct still with such an
    /// end has its banks moved along its line (DvergrViaduct.MovedBanks) where <paramref name="mayMove"/> leaves the moved line
    /// allowed (the search's own test of a viaduct's line, RoadPathfinder.MovedViaductAllowed; null: no move), a bank that is a
    /// bought stair step's top never moved (<paramref name="isStep"/>), every end met again
    /// from the road as it came, the first met kept. An end's look (flush or stepped, as
    /// the bank takes it, <see cref="Natural"/>) is a preference, not a rule: where none of its ways fits, more steps are
    /// tried, within its structure's most (<see cref="MostSteps"/>), before the crossing is given up (<see cref="Flex"/>); and
    /// a stepped end is always met flush too where that fits (<see cref="Ways"/>). A way fits only where its road is within
    /// <paramref name="cap"/> as every road's earthwork is measured, across the road's <paramref name="width"/>
    /// (<see cref="WithinCapAcross"/>).
    /// The one owner of end steps of bridges, viaducts and stairs meeting a road (docs/OWNERS.md).
    /// </summary>
    private static RoadCrossing? MeetEndsMoved(List<Vector2> path, List<RoadCrossing> crossings, WorldGenerator world, float cap, RoadRules rules,
        Func<Vector2, Vector2, bool>? isStep, float width = RoadConstants.RoadWidth, Func<RoadCrossing, RoadCrossing, bool>? mayMove = null)
    {
        var road = new List<Vector2>(path);
        var given = crossings.ConvertAll(CrossingFields.Of);
        RoadCrossing? unmet = MeetEndsLowered(path, crossings, world, cap, rules, isStep, width, out bool nearUnmet);
        if (mayMove == null || unmet == null || !unmet.ValleyJump || Adopted(unmet) || !BridgeStructures.IsViaduct(unmet, world, rules)) return unmet;
        // A valley viaduct with an end no way reaches: its banks moved along its line (DvergrViaduct.MovedBanks, the one owner of
        // where they may stand), each where the network and the locations leave its line clear (mayMove, the search's own
        // test of a viaduct's line), and every end met again from the road as it came; the first met is kept, its banks the
        // road's. None met: the road and its crossings as the banks the search bought left them.
        int index = crossings.IndexOf(unmet);
        var left = (path: path.ToArray(), crossings: crossings.ConvertAll(CrossingFields.Of));
        var bought = new RoadCrossing();
        given[index].Put(bought);
        // A bank that is the top of a stair step the search bought (isStep, the road's own test of its steps: the road climbs a
        // staircase onto the rim and jumps from it, or lands and climbs on) stays where it was bought: a move takes the other end
        // only, so the staircase is still on the road for its steps to be laid (RoadStairRuns.Lay) and is never cut.
        Vector2? heldFrom = bought.FromIndex > 0 && isStep != null && isStep(road[bought.FromIndex - 1], road[bought.FromIndex]) ? road[bought.FromIndex - 1] : null;
        Vector2? heldTo = bought.ToIndex + 1 < road.Count && isStep != null && isStep(road[bought.ToIndex], road[bought.ToIndex + 1]) ? road[bought.ToIndex + 1] : null;
        t_movingBanks = true;
        try
        {
            foreach (RoadCrossing moved in DvergrViaduct.MovedBanks(bought, world, nearUnmet, rules))
            {
                if (heldFrom is Vector2 below && !isStep!(below, moved.FromBank)) continue;
                if (heldTo is Vector2 above && !isStep!(moved.ToBank, above)) continue;
                if (!mayMove(bought, moved)) continue;
                path.Clear();
                path.AddRange(road);
                for (int i = 0; i < crossings.Count; i++) given[i].Put(crossings[i]);
                // The same crossing on the moved banks (RoadCrossing.SnapTo): its place in the road, its kit, island and the
                // search's moves it lies on (its bans) are the bought one's.
                unmet.SnapTo(moved);
                unmet.Kit = bought.Kit;
                path[unmet.FromIndex] = unmet.FromBank;
                path[unmet.ToIndex] = unmet.ToBank;
                RoadCrossing? again = MeetEndsLowered(path, crossings, world, cap, rules, isStep, width, out _);
                if (!ReferenceEquals(again, unmet)) return again;
            }
        }
        finally { t_movingBanks = false; }
        path.Clear();
        path.AddRange(left.path);
        for (int i = 0; i < crossings.Count; i++) left.crossings[i].Put(crossings[i]);
        return unmet;
    }

    /// <summary>Set while <see cref="MeetEnds"/> tries a viaduct's moved banks: their unmet ends are not logged (the banks the
    /// search bought were).</summary>
    [ThreadStatic] private static bool t_movingBanks;

    /// <summary><see cref="MeetEnds"/> on the crossings' banks as they stand: a raised viaduct with an end no way reaches lowered
    /// a step and every end met again, down to the deck at grade. <paramref name="nearUnmet"/>: whether the end not met is the
    /// unmet crossing's near end.</summary>
    private static RoadCrossing? MeetEndsLowered(List<Vector2> path, List<RoadCrossing> crossings, WorldGenerator world, float cap, RoadRules rules,
        Func<Vector2, Vector2, bool>? isStep, float width, out bool nearUnmet)
    {
        var road = new List<Vector2>(path);
        var stood = crossings.ConvertAll(c => (c, c.FromIndex, c.ToIndex, c.FromEnd, c.ToEnd));
        while (true)
        {
            // A flight off one of its decks keeps its walk out of its road's other structures too
            // (StairKeepOut.ForWalk, OwnDeck).
            IReadOnlyList<RoadCrossing>? roadCrossings = StairKeepOut.RoadCrossings;
            StairKeepOut.RoadCrossings = crossings;
            RoadCrossing? unmet;
            try { unmet = MeetEndsOnce(path, crossings, world, cap, rules, isStep, width, out nearUnmet); }
            finally { StairKeepOut.RoadCrossings = roadCrossings; }
            if (unmet == null || Adopted(unmet) || !BridgeStructures.IsViaduct(unmet, world, rules)) return unmet;
            int raised = DvergrViaduct.RaisedSteps(unmet, world, rules);
            if (raised == 0) return unmet;
            unmet.RaiseAtMost = raised - 1;
            path.Clear();
            path.AddRange(road);
            foreach (var (c, from, to, fromEnd, toEnd) in stood) (c.FromIndex, c.ToIndex, c.FromEnd, c.ToEnd) = (from, to, fromEnd, toEnd);
        }
    }

    /// <summary>Smallest <c>order</c> index whose near end was entered during the active <see cref="MeetEndsMoved"/> call
    /// (tracks whether a far-end viaduct failure stayed strictly isolated to its suffix).</summary>
    [ThreadStatic] private static int t_meetMinNearIndex;

    /// <summary><see cref="MeetEnds"/> with every crossing as it stands.</summary>
    private static RoadCrossing? MeetEndsOnce(List<Vector2> path, List<RoadCrossing> crossings, WorldGenerator world, float cap, RoadRules rules,
        Func<Vector2, Vector2, bool>? isStep, float width, out bool nearUnmet, bool allowRowStairs = false, HashSet<RoadCrossing>? metInPass = null)
    {
        nearUnmet = false;
        PairCombinations = null;
        // One ground for the ends' heights and steps and for their earthwork: the levelled ground before roads, which a road's
        // earthwork is measured from (RoadNetworkGenerator.GroundBeforeRoads, EarthworkAcross, as the finished road is).
        Func<Vector2, float> earth = RoadNetworkGenerator.GroundBeforeRoads(world);
        float G(Vector2 p) => earth(p);
        var order = crossings.OrderBy(c => c.FromIndex).ToList();
        // A crossing's far end met on a landing shared with the next crossing's near end, decided with it (Share).
        var sharedFar = new Dictionary<RoadCrossing, (Met met, bool low)>();
        // How many points before a crossing's near foot its near end's way joins the road (the way's own points, the pad
        // turn or the apron): the previous crossing's far end is met only up to that join, never over the way.
        var nearWay = new Dictionary<RoadCrossing, int>();
        // The ways the search bought each crossing's ends on at its gates (PlannedAt), read off the path as searched, before any
        // end changes it: a planned end is met by that way alone (Road.Only), respecting PairRanks when retrying a pair's next
        // combination in price order.
        var plans = new Dictionary<RoadCrossing, (EndChoice near, EndChoice far, int combinations)>();
        foreach (RoadCrossing pc in order)
        {
            if (Adopted(pc)) continue;
            int planRank = PairRanks != null && PairRanks.TryGetValue(PairKey(pc), out int rankedPlan) ? rankedPlan : 0;
            if (PlannedAt(path, pc, world, cap, rules, planRank, out int planCombinations) is var (pn, pf))
                plans[pc] = (pn, pf, planCombinations);
        }
        (t_planned ??= new HashSet<RoadCrossing>()).Clear();
        foreach (RoadCrossing pc in plans.Keys) t_planned.Add(pc);
        System.Threading.Interlocked.Add(ref PlannedEnds, 2 * plans.Count);
        // The near end's ways of order[k] as its own turn below meets them (NearEndAfter at its site, its ends decided afresh),
        // asked where its far end shares a landing with the next crossing's near end, so that landing's choice pays its pair
        // price too (Share). Nothing it reads is changed before its turn: the path from its far foot on only.
        Options NearWaysOf(int k)
        {
            RoadCrossing pc = order[k];
            RoadCrossing? pp = k > 0 ? order[k - 1] : null;
            var saved = (pc.FromEnd, pc.ToEnd);
            try
            {
                bool adopt = Adopted(pc);
                if (!adopt) pc.FromEnd = pc.ToEnd = null;
                End pnear = Natural(pc, world, rules).near;
                if (!pnear.IsSet) return default;
                using IDisposable site = EndSite(pc, world, commit: true);
                return NearEndAfter(path, pp, pc, pnear, world, G, cap, rules, isStep, width, earth, adopt ? pc.FromEnd : null,
                    pp != null && Adopted(pp), pp == null ? PinnedAt(path, 0, world, crossings, width) : null,
                    plans.TryGetValue(pc, out var plan) ? plan.near : null, k > 0 ? () => NearWaysOf(k - 1) : null, allowRowStairs).ways;
            }
            finally
            {
                (pc.FromEnd, pc.ToEnd) = saved;
            }
        }
        // Last first, far end before near, so the path is changed only where no crossing still to do stands.
        for (int n = order.Count - 1; n >= 0; n--)
        {
            RoadCrossing c = order[n];
            using IDisposable site = EndSite(c, world, commit: true);
            c.FromRaised = c.ToRaised = null;
            c.FromEarthwork = c.ToEarthwork = c.FromPad = c.ToPad = c.FromStands = c.ToStands = c.FromShared = c.ToShared = c.FromRowStairs = c.ToRowStairs = false;
            c.FromLanding = c.ToLanding = null;
            bool adopt = Adopted(c);
            // Its ends decided afresh, as the bank takes them: a deck is built to ends once recorded (DvergrViaduct.DeckHeight).
            if (!adopt) c.FromEnd = c.ToEnd = null;
            var (near, far) = Natural(c, world, rules);
            if (!near.IsSet)
            {
                c.FromEnd = new End(c.FromBank, c.Direction, G(c.FromBank), 0, road: true);
                c.ToEnd = new End(c.ToBank, -c.Direction, G(c.ToBank), 0, road: true);
                continue;
            }
            // The far end's ways, unless it shares a landing with the next crossing's near end (decided with it).
            bool farShared = sharedFar.TryGetValue(c, out var farFixed);
            Options farWays;
            (int steps, bool up)? farRepriced = null, nearRepriced = null;
            if (farShared) farWays = Options.Of(farFixed.met, farFixed.low);
            else
            {
                RoadCrossing? next = n + 1 < order.Count ? order[n + 1] : null;
                (farWays, Road farRoad) = FarEndBefore(path, c, next, next != null && nearWay.TryGetValue(next, out int way) ? way : 0, far, world, G, cap, rules,
                    isStep, width, earth, adopt ? c.ToEnd : null, next == null ? PinnedAt(path, path.Count - 1, world, crossings, width) : null,
                    plans.TryGetValue(c, out var farPlan) ? farPlan.far : null, allowRowStairs);
                farRepriced = t_lowRepriced;
                if (farWays.Best is null)
                {
                    if (plans.ContainsKey(c)) PlanMissed("far");
                    LogUnmet(c, "far", far, cap, farRoad, MostSteps(c, world), n + 1 < order.Count ? $"the next crossing ({order[n + 1]})" : "the path's end");
                    return c;
                }
            }
            // The near end's: on a landing shared with the previous crossing's far end, or its own. Neither reads the path
            // past this crossing's far foot, which bringing the road to the far end changes. A crossing's far end stops where
            // the next crossing's near way joins the road (nearWay), so it never cuts that end's pad or apron; where no ground
            // is left between, it comes back unmet and the road is searched again without it.
            if (n < t_meetMinNearIndex) t_meetMinNearIndex = n;
            RoadCrossing? prev = n > 0 ? order[n - 1] : null;
            var (shared, nearWays, nearRoad) = NearEndAfter(path, prev, c, near, world, G, cap, rules, isStep, width, earth, adopt ? c.FromEnd : null,
                prev != null && Adopted(prev), prev == null ? PinnedAt(path, 0, world, crossings, width) : null,
                plans.TryGetValue(c, out var nearPlan) ? nearPlan.near : null, n > 0 ? () => NearWaysOf(n - 1) : null, allowRowStairs);
            if (shared == null)
            {
                nearRepriced = t_lowRepriced;
            }
            // The two ends chosen as a pair (Pair); the far end alone where the near end is not met.
            int rank = PairRanks != null && PairRanks.TryGetValue(PairKey(c), out int ranked) ? ranked : 0, combinations = 0;
            var (nearMet, farMet) = nearWays.Best is null ? (default(Met), farWays.Best!.Value) : Pair(nearWays, farWays, rank, out combinations);
            if (nearWays.Best is not null)
                (PairCombinations ??= new())[PairKey(c)] = shared == null && !farShared && plans.TryGetValue(c, out var planned) ? planned.combinations : combinations;
            if (!adopt && nearWays.Best is not null) SayPrice(c, nearRepriced, farRepriced, nearWays, farWays, nearMet, farMet);
            if (!farShared) Shift(order, n + 1, Bring(path, farMet.Way, c.ToIndex, farMet.K, +1, out _));
            if (nearWays.Best is null && shared == null && plans.ContainsKey(c)) PlanMissed("near");
            if (nearWays.Best is null) { nearUnmet = true; LogUnmet(c, "near", near, cap, nearRoad, MostSteps(c, world), prev != null ? $"the previous crossing ({prev})" : "the path's start"); return c; }
            if (shared is SharedLanding landing)
            {
                // The near end's way the pair took, and the far end of the previous crossing landed with it.
                Met landedNear = nearMet, landedFar = landing.FarWith(landedNear);
                // Both ends on one landing: the road between the two crossings is the landing, from one foot to the other.
                int a = prev!.ToIndex, b = c.FromIndex;
                path.RemoveRange(a, b - a + 1);
                path.InsertRange(a, new[] { landedFar.End.Meet, landedNear.End.Meet });
                int delta = 2 - (b - a + 1);
                c.FromIndex = a + 1;
                c.ToIndex += delta;
                Shift(order, n + 1, delta);
                sharedFar[prev] = (landedFar, landing.FarLow);
                SetEnds(c, landedNear, farMet);
                metInPass?.Add(c);
                continue;
            }
            int nearDelta = Bring(path, nearMet.Way, c.FromIndex, nearMet.K, -1, out int foot);
            c.ToIndex += nearDelta;
            c.FromIndex = foot;
            nearWay[c] = nearMet.Way.Count - 1;
            Shift(order, n + 1, nearDelta);
            SetEnds(c, nearMet, farMet);
            metInPass?.Add(c);
        }
        return null;
    }

    /// <summary>The far end of crossing <paramref name="c"/> on <paramref name="path"/> as MeetEnds meets it: its road out to the
    /// next crossing <paramref name="next"/>'s near bank, short of that end's way (<paramref name="nextWay"/> points), a ford that is
    /// road there with the road running on over it; to the path's end where none follows. One owner with <see cref="NearEndAfter"/>
    /// of a pair of structures met across the road between them (MeetEnds, and the search's gates, <see cref="PairMeets"/>).</summary>
    private static (Options ways, Road road) FarEndBefore(List<Vector2> path, RoadCrossing c, RoadCrossing? next, int nextWay, End far,
        WorldGenerator world, Func<Vector2, float> ground, float cap, RoadRules rules, Func<Vector2, Vector2, bool>? isStep, float width, Func<Vector2, float> earth,
        End? adopted = null, FixedPoint? pinned = null, EndChoice? only = null, bool allowRowStairs = false)
    {
        int after = next != null ? next.FromIndex - nextWay : path.Count - 1;
        bool roadAfter = next != null && !Natural(next, world, rules).near.IsSet;
        float? heldEnd = next == null ? HeldEndHeight(path[path.Count - 1], pinned, width, rules) : null;
        var road = new Road(path, c.ToIndex, +1, Mathf.Max(after, c.ToIndex), roadAfter, isStep, width, earth) { Fixed = pinned, HeldEnd = heldEnd, Only = only };
        return (AtSite(adopted ?? far, adopted != null, road, ground, cap, MostSteps(c, world), rules, allowRowStairs: allowRowStairs), road);
    }

    /// <summary>The near end of crossing <paramref name="c"/> on <paramref name="path"/> as MeetEnds meets it: on one landing shared
    /// with the previous crossing <paramref name="prev"/>'s far end (<see cref="Share"/>), else alone, its road back to that
    /// crossing's far bank (a ford that is road: the road running on over it), to the path's start where none is before it.</summary>
    private static (SharedLanding? shared, Options ways, Road road) NearEndAfter(List<Vector2> path, RoadCrossing? prev, RoadCrossing c, End near,
        WorldGenerator world, Func<Vector2, float> ground, float cap, RoadRules rules, Func<Vector2, Vector2, bool>? isStep, float width, Func<Vector2, float> earth,
        End? adopted = null, bool prevAdopted = false, FixedPoint? pinned = null, EndChoice? only = null, Func<Options>? prevNear = null, bool allowRowStairs = false)
    {
        End prevFar = prev != null ? Natural(prev, world, rules).far : default;
        SharedLanding? shared = prev != null && adopted == null && prevFar.IsSet && !prevAdopted
            ? Share(path, prev.ToIndex, c.FromIndex, prevFar, near, ground, cap, isStep, width, earth, rules, (prev, c, world), prevNear) : null;
        if (shared is SharedLanding landing) return (shared, landing.Near, default);
        int before = prev?.ToIndex ?? 0;
        bool roadBefore = prev != null && !Natural(prev, world, rules).near.IsSet;
        float? heldEnd = prev == null ? HeldEndHeight(path[0], pinned, width, rules) : null;
        var road = new Road(path, c.FromIndex, -1, Mathf.Min(before, c.FromIndex), roadBefore, isStep, width, earth) { Fixed = pinned, HeldEnd = heldEnd, Only = only };
        return (null, AtSite(adopted ?? near, adopted != null, road, ground, cap, MostSteps(c, world), rules, allowRowStairs: allowRowStairs), road);
    }

    /// <summary>
    /// Whether the facing ends of two structures the road runs between on <paramref name="path"/>, <paramref name="first"/> then
    /// <paramref name="second"/>, are met as MeetEnds meets them (<see cref="NearEndAfter"/>, <see cref="FarEndBefore"/>, each at its
    /// own crossing's site): one landing shared, or the second's near end alone back to the first's bank and the first's far end
    /// alone out to where that way joins the road. Asked by the search where a gate road runs into another structure's bank
    /// (<see cref="EndGates"/>): the gate is met only where the build meets the pair.
    /// </summary>
    internal static bool PairMeets(List<Vector2> path, RoadCrossing first, RoadCrossing second, WorldGenerator world, float cap, RoadRules rules, float width)
    {
        Func<Vector2, float> earth = RoadNetworkGenerator.GroundBeforeRoads(world);
        SharedLanding? shared;
        Options nearWays;
        using (EndSite(second, world)) (shared, nearWays, _) = NearEndAfter(path, first, second, Natural(second, world, rules).near, world, earth, cap, rules, null, width, earth);
        if (shared != null) return true;
        if (nearWays.Best is not Met nearMet) return false;
        Options farWays;
        using (EndSite(first, world)) (farWays, _) = FarEndBefore(path, first, second, nearMet.Way.Count - 1, Natural(first, world, rules).far, world, earth, cap, rules, null, width, earth);
        return farWays.Best is not null;
    }

    /// <summary>An end as its site alone meets it (<see cref="AtSite(RoadCrossing, WorldGenerator, float)"/>): the
    /// way taken, its price (<see cref="Price"/>), and whether it was met from its landing pad or by earthwork over
    /// water.</summary>
    public readonly record struct SiteEnd(End End, float Price, bool Pad, bool Earthwork);


    private static SiteEnd Site(Met m) => new(m.End, m.Price, m.Pad, m.Earthwork);

    /// <summary>The ways the last <see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/> on this thread offered,
    /// reached by an approach from the road, and tried to land within the cap: what an unmet end's line reports (log only).</summary>
    [ThreadStatic] private static int t_waysOffered, t_waysReached, t_waysLanded;
    /// <summary>Log only (the [ENDS] line): what the last <see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>
    /// on this thread read: the height the road arrives at, and per way why it failed (under the floor, its approach's clause,
    /// its landing refused or past the cap, the deepest of those).</summary>
    [ThreadStatic] private static float t_arrival;
    [ThreadStatic] private static int t_waysUnderFloor, t_landsRefused, t_landsPastCap, t_landsStepCut;
    [ThreadStatic] private static float t_landsDeepest;
    [ThreadStatic] private static Dictionary<string, int>? t_approachFails;
    /// <summary>Log only: why the last <see cref="Approach"/> on this thread returned null; <see cref="Lands"/> the same.</summary>
    [ThreadStatic] private static string? t_approachWhy;
    [ThreadStatic] private static bool t_landPastCap;
    [ThreadStatic] private static float t_landDepth;

    /// <summary>Log only: the label of the road being generated on this thread (RoadNetworkGenerator.GenerateRoadCore sets it),
    /// for the [ENDS] line.</summary>
    [ThreadStatic] internal static string? RoadLabel;

    /// <summary>Why an end was not met (roads log, debug only): the road, which end, where, the deck's height and the steps the
    /// bank takes against the most, the height the road arrives at on the path, the ground at the foot and 8, 16 and 24 m out
    /// along the road, what bounds the road's approach (the next crossing, the path's end, a stair step the search bought)
    /// and how far, and how far its ways got and why each failed.</summary>
    private static void LogUnmet(RoadCrossing c, string which, End end, float cap, Road road = default, int most = -1, string bounded = "")
    {
        (t_unmetWhich ??= new Dictionary<RoadCrossing, string>())[c] = which;
        if (!RoadNetworkGenerator.RoadsLog || t_movingBanks) return;
        var why = new System.Text.StringBuilder();
        if (road.Path != null)
        {
            var (path, at, step, bound, _, isStep, _, earth) = road;
            // The ground walking out along the road from the end's foot.
            string Out(float d)
            {
                float walked = Vector2.Distance(end.Meet, path[at]);
                Vector2 last = path[at];
                if (walked >= d) return FormattableString.Invariant($"{earth(Vector2.Lerp(end.Meet, path[at], d / Mathf.Max(walked, 1e-3f))):F1}");
                for (int i = at + step; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
                {
                    float seg = Vector2.Distance(last, path[i]);
                    if (walked + seg >= d) return FormattableString.Invariant($"{earth(Vector2.Lerp(last, path[i], (d - walked) / Mathf.Max(seg, 1e-3f))):F1}");
                    walked += seg;
                    last = path[i];
                }
                return "-";
            }
            int stairAt = -1;
            float boundMetres = 0f, stairMetres = 0f;
            for (int i = at + step; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
            {
                boundMetres += Vector2.Distance(path[i - step], path[i]);
                if (stairAt < 0 && (isStep?.Invoke(path[i - step], path[i]) ?? false)) { stairAt = i; stairMetres = boundMetres; }
            }
            int needs = Mathf.Max(0, StairLayout.WholeStairs(end.Height - t_arrival, StairLayout.RiseRounding.Up));
            why.Append(FormattableString.Invariant(
                $"; deck {end.Height:F2}, steps {end.Steps} needs {needs} most {most}, arrival {t_arrival:F2}, ground at the foot {earth(end.Meet):F1}, 8 m {Out(8f)}, 16 m {Out(16f)}, 24 m {Out(24f)}"));
            why.Append(FormattableString.Invariant($"; bound {bounded} {Math.Abs(bound - at)} points {boundMetres:F0} m out"));
            if (stairAt >= 0) why.Append(FormattableString.Invariant($", a bought stair step {Math.Abs(stairAt - at)} points {stairMetres:F0} m out"));
        }
        why.Append($"; ways failed: under the floor {t_waysUnderFloor}");
        if (t_approachFails != null) foreach (var kv in t_approachFails) why.Append($", approach {kv.Key} {kv.Value}");
        why.Append(FormattableString.Invariant($", land refused {t_landsRefused}, past the cap across {t_landsPastCap}{(t_landsRefused + t_landsPastCap > 0 ? $" (deepest {t_landsDeepest:F1} m)" : "")}{(t_landsStepCut > 0 ? $", the cut under its steps refused {t_landsStepCut}" : "")}"));
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
            $"[ENDS] road {RoadLabel ?? "(unlabelled)"}: {which} end of {c} not met at ({end.Edge.x:F1}, {end.Edge.y:F1}) height {end.MeetHeight:F2}: {t_waysOffered} way(s) offered, {t_waysReached} reached from the road, {t_waysLanded} tried to land, none within the {cap:F1} m cap{why}"));
    }

    /// <summary>
    /// A crossing's two ends as its site alone meets them on their line gates (<see cref="GateRoad"/> along the search heading
    /// nearest each end's line: the road come straight in along the line, as <see cref="Gates"/> asks it), chosen as a pair
    /// (<see cref="Pair"/>), near end first, and whether both can be met: a crossing that is road (a waded or raised ford, a span
    /// too short for a deck) is met at its banks for nothing. Offline tools and tests; the search asks every gate.
    /// </summary>
    public static (bool met, SiteEnd? near, SiteEnd? far) AtSite(RoadCrossing crossing, WorldGenerator world, float cap, RoadRules rules)
    {
        var (near, far) = Natural(crossing, world, rules);
        if (!near.IsSet) return (true, null, null);
        Func<Vector2, float> G = RoadNetworkGenerator.GroundBeforeRoads(world);
        int most = MostSteps(crossing, world);
        using IDisposable site = EndSite(crossing, world);
        Options n = OnItsLine(near, crossing.FromBank, G, cap, most, rules), f = OnItsLine(far, crossing.ToBank, G, cap, most, rules);
        if (n.Best is null || f.Best is null) return (false, n.Best is Met a ? Site(a) : null, f.Best is Met b ? Site(b) : null);
        var (pn, pf) = Pair(n, f);
        return (true, Site(pn), Site(pf));
    }

    /// <summary>One end as its site alone meets it on its line gate (<see cref="AtSite(RoadCrossing, WorldGenerator, float)"/>'s
    /// read of each end): the end rule on the gate road (<see cref="GateRoad"/>) along the search heading nearest the end's line.</summary>
    private static Options OnItsLine(End natural, Vector2 bank, Func<Vector2, float> ground, float cap, int most, RoadRules rules)
    {
        int best = 0;
        for (int h = 1; h < RoadPathfinder.Directions.Length; h++)
        {
            Vector2Int d = RoadPathfinder.Directions[h], b = RoadPathfinder.Directions[best];
            if (Vector2.Dot(new Vector2(d.x, d.y).normalized, -natural.Up) > Vector2.Dot(new Vector2(b.x, b.y).normalized, -natural.Up)) best = h;
        }
        List<Vector2> road = GateRoad(natural, bank, best, cap);
        return AtSite(natural, false, new Road(road, 0, +1, road.Count - 1, false, null, RoadConstants.RoadWidth, ground), ground, cap, most, rules);
    }

    /// <summary>One end of <paramref name="crossing"/>, as the bank or a test takes it (<paramref name="natural"/>), as its site alone
    /// meets it on its line gate (<see cref="OnItsLine"/>), its ways of steps by the one deck flight route as every end's (the
    /// crossing's site scope): the cheapest way, or null where none. Tests.</summary>
    internal static SiteEnd? OnItsLineAlone(RoadCrossing crossing, WorldGenerator world, End natural, Vector2 bank, Func<Vector2, float> ground,
        float cap, int most, RoadRules rules)
    {
        using IDisposable site = EndSite(crossing, world);
        return OnItsLine(natural, bank, ground, cap, most, rules).Best is Met m ? Site(m) : null;
    }

    /// <summary>Whether <paramref name="c"/> is shared with a road laid before that met its ends: it keeps them.</summary>
    private static bool Adopted(RoadCrossing c) => c.Shared && c.FromEnd is End { IsStructure: true } && c.ToEnd is End { IsStructure: true };

    /// <summary>Records <paramref name="near"/> and <paramref name="far"/>, as the road meets them, on
    /// <paramref name="c"/>.</summary>
    private static void SetEnds(RoadCrossing c, Met near, Met far)
    {
        (c.FromEnd, c.FromRaised, c.FromEarthwork, c.FromPad, c.FromStands, c.FromShared, c.FromLanding) = (near.End, near.Raised, near.Earthwork, near.Pad, near.Stands, near.Shared, near.Landing);
        (c.ToEnd, c.ToRaised, c.ToEarthwork, c.ToPad, c.ToStands, c.ToShared, c.ToLanding) = (far.End, far.Raised, far.Earthwork, far.Pad, far.Stands, far.Shared, far.Landing);
        (c.FromRowStairs, c.ToRowStairs) = (near.RowStairs, far.RowStairs);
    }

    /// <summary>Moves the path indices of <paramref name="order"/>'s crossings from <paramref name="from"/> on by
    /// <paramref name="delta"/>.</summary>
    private static void Shift(List<RoadCrossing> order, int from, int delta)
    {
        if (delta == 0) return;
        for (int k = from; k < order.Count; k++) { order[k].FromIndex += delta; order[k].ToIndex += delta; }
    }

    /// <summary>
    /// The one owner of the end rule: how an end is met from <paramref name="road"/>, a searched road
    /// (<see cref="MeetEnds"/>) or the site's own straight approach (<see cref="AtSite(End, Vector2, Func{Vector2, float}, float, int)"/>).
    /// The cheapest of an end's ways (<see cref="Ways"/>, or only <paramref name="natural"/> where it is
    /// <paramref name="adopt"/>ed from the road that laid the crossing) the road reaches from its point <c>At</c> outward
    /// (<c>Step</c>) no further than <c>Bound</c> (a ford's bank where <c>RoadAtBound</c>): its foot over the road's floor (<see cref="OverTheFloor"/>), the road
    /// brought in along its line (<see cref="Approach"/>) and its landing within the caps (<see cref="Lands"/>), on dry
    /// ground or else as earthwork over water; priced by <see cref="Price"/>, ties to the earlier way: the cheapest met flush
    /// and the cheapest met by steps (<see cref="Options"/>, for <see cref="Pair"/>), each null where none is. The look is
    /// a preference, not a rule: where none of those ways fits, the rows past them up to <paramref name="most"/> steps are
    /// tried the same way (<see cref="Flex"/>) before the end is left unmet.
    /// </summary>
    /// <param name="any">Only whether the end is met, not how (<see cref="SiteMeets"/>): the first way landed is taken and the
    /// rest are not landed. Whether one is found is the same: until a way lands, every way is landed in turn, and
    /// the first landed is a Best (<see cref="Options.Best"/>), though not always the cheapest.</param>
#if ROADS_TESTS
    /// <summary>Tests only: the over-water landing tried after every failed dry landing, not only after the failures water
    /// can change; the oracle the rule's verdicts are compared with (EndSolveTests).</summary>
    internal static bool LandsOverWaterAlways { get; set; }

    /// <summary>Tests only: every way landed is asked every check of its landing, including the checks of a way its price
    /// already rules out (<see cref="Lands"/>' outpriced); the oracle the rule's choices are compared with
    /// (EndPriceFirstTests).</summary>
    internal static bool LandsEveryWay { get; set; }

    /// <summary>Tests only: a landing's cap measurement takes its points in order, rather than the point furthest off
    /// its ground first (<see cref="WithinCapAcross"/>); the oracle its verdicts are compared with (EndPriceFirstTests).</summary>
    internal static bool WholeCapInOrder { get; set; }
#else
    // The game runs the end rule as it stands: the tests' oracles (the slower full checks) are never on.
    private static bool LandsOverWaterAlways => false;
    private static bool LandsEveryWay => false;
    private static bool WholeCapInOrder => false;
#endif

    /// <summary>Ways whose landing checks were not asked because their price ruled them out (<see cref="Lands"/>' outpriced) on this
    /// thread: tests only, to show the oracle comparison reaches the case.</summary>
    [ThreadStatic] internal static long WaysOutpriced;

    /// <summary>Whether a way landed at <paramref name="price"/>, <paramref name="order"/>th of its end's ways, takes the place of
    /// the one of its kind landed so far (at <paramref name="heldPrice"/>, <paramref name="heldOrder"/>th): cheaper, ties (within
    /// 1e-4) to the earlier way. The one choice of <see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>.</summary>
    private static bool Takes(float price, int order, float heldPrice, int heldOrder) =>
        price < heldPrice - 1e-4f || (price < heldPrice + 1e-4f && order < heldOrder);

    private static Options AtSite(End natural, bool adopt, Road road, Func<Vector2, float> ground, float cap, int most, RoadRules rules, bool any = false, bool allowRowStairs = false)
    {
        RoadLifecycleManager.ThrowIfCancellationRequested();
        var (path, at, step, bound, roadAtBound, isStep, width, earthGround) = road;
        t_waysOffered = t_waysReached = t_waysLanded = 0;
        t_waysUnderFloor = t_landsRefused = t_landsPastCap = t_landsStepCut = 0;
        t_landsDeepest = 0f;
        t_approachFails?.Clear();
        // The point the road is pinned to at its bound, and whether a stair step the search bought
        // lies between a way's last point and it.
        FixedPoint? fixedPoint = road.Fixed;
        float? heldEndHeight = road.HeldEnd;
        bool StepBetween(int k)
        {
            if (isStep == null) return false;
            for (int i = k + step; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
                if (isStep(path[i - step], path[i])) return true;
            return false;
        }
        float RunToBound(in ApproachWay way, int k)
        {
            float d = way.Length();
            for (int i = k + step; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
                d += Vector2.Distance(path[i - step], path[i]);
            return d;
        }
        float arrival = ArrivalOnPath(path, natural, at, step, bound, ground);
        t_arrival = arrival;
        // The bank under the end (Bank), clamped to the dry floor (RoadWater.AtLeastDryFloor): with the road arriving, the lower of
        // the two down and the higher up, the same inputs both ways (Looks). Steps up (the mirror): a deck sunk under the road arriving is low the other way (its first LowSteps steps up cost nothing, met flush
        // LowFlushPrice), down first; an end the bank takes at grade in reach of the road over it may be met by one step up off it
        // for looks. Either is a way only where its rows are offered (RowsOffered, Ways' and Flex's own test), and low only where
        // a step its way lands (LowLands, Cheapest).
        float bank = RoadWater.AtLeastDryFloor(Bank(natural, ground));
        var (low, look, lowUp, lookUp) = adopt ? default : Looks(natural, arrival, bank, ground);
        // A way's stairs are priced low (StairPrice) where the end is low their way; a flush way where it is low either way.
        bool LowFor(End e) => e.WaySteps == 0 ? low || lowUp : e.WaySteps < 0 ? lowUp : low;
        float before = Walked(path, at, step, bound, natural.Edge, out float[] walked);
        try
        {
        Options Cheapest(List<(End end, bool pad)> ways)
        {
            // Each way the road is brought to, with the least it can cost (its stairs, climb, turn and detour, no earthwork):
            // landed cheapest first, so a way whose least already costs more than one landed is never landed.
            // This thread's list (ReachedScratch), given back as the choice is made.
            List<Reached> reached = ReachedScratch.Rent();
            try
            {
            t_waysOffered += ways.Count;
            for (int w = 0; w < ways.Count; w++)
            {
                var (end, pad) = ways[w];
                if (!OverTheFloor(end)) { t_waysUnderFloor++; continue; }
                if (!TryApproach(path, end, at, step, bound, roadAtBound, pad, isStep, out ApproachWay way, out int k, out bool stair, out bool clear))
                {
                    if (RoadNetworkGenerator.RoadsLog)
                    {
                        var fails = t_approachFails ??= new Dictionary<string, int>();
                        string key = (pad ? "pad " : "line ") + (t_approachWhy ?? "?");
                        fails[key] = fails.TryGetValue(key, out int had) ? had + 1 : 1;
                    }
                    continue;
                }
                float climb = FloatBits.Abs(end.MeetHeight - arrival);
                float detour = Vector2.Distance(end.Edge, end.Meet) + way.Length() - walked[k] - before;
                reached.Add(new Reached(w, end, pad, way, k, stair, clear, climb, detour, Price(Math.Abs(end.WaySteps), 0f, climb, pad || !clear, detour, LowFor(end))));
                t_waysReached++;
            }
            // The cheapest of each kind (Options.KindOf), flush, steps down and steps up: a way whose least already costs more than
            // the one landed of its kind is never landed, and none is once every kind with ways left has one landed cheaper.
            Met? best0 = null, best1 = null, best2 = null;
            int bestOrder0 = int.MaxValue, bestOrder1 = int.MaxValue, bestOrder2 = int.MaxValue;
            // Least first, then as offered: each way's order is its own, so the order is the one a stable sort gives.
            reached.Sort(ReachedScratch.LeastFirst);
            List<Reached> sorted = reached;
            int left0 = 0, left1 = 0, left2 = 0;
            for (int i = 0; i < sorted.Count; i++)
            {
                int knd = Options.KindOf(sorted[i].end);
                if (knd == 0) left0++; else if (knd == 1) left1++; else left2++;
            }
            SiteScope? activeSite = natural.IsStructure ? t_endSite : null;
            int groundGen = RoadStairRuns.GroundGeneration;
            for (int i = 0; i < sorted.Count; i++)
            {
                Reached r = sorted[i];
                int kind = Options.KindOf(r.end);
                if (kind == 0) left0--; else if (kind == 1) left1--; else left2--;
                Met? curBest = kind == 0 ? best0 : kind == 1 ? best1 : best2;
                if (curBest is Met b && r.least > b.Price)
                {
                    bool done = (kind == 0 || left0 == 0 || (best0 is Met b0 && r.least > b0.Price))
                        && (kind == 1 || left1 == 0 || (best1 is Met b1 && r.least > b1.Price))
                        && (kind == 2 || left2 == 0 || (best2 is Met b2 && r.least > b2.Price));
                    if (done) break;
                    continue;
                }
                End candidateEnd = r.end;
                bool unverified = activeSite != null && !activeSite.Commit && IsUnverifiedFlight(candidateEnd);
                if (unverified && activeSite!.TryGetFastPriced(natural, candidateEnd.WaySteps, most, groundGen, out DeckFlight? knownFlight))
                {
                    if (knownFlight == null) continue;
                    candidateEnd = new End(natural.Edge, natural.Up, natural.Height, 0, flight: knownFlight);
                    unverified = false;
                }
                bool overWater = false;
                t_waysLanded++;
                // A way whose price, once its landing's earthwork is known, cannot take the place of the one landed of its kind
                // (Takes, the choice below) is chosen by nothing whether the rest of its landing's checks pass or not: they are
                // not asked (Lands' outpriced). Not where the first landed is taken
                // (any).
                Met? held = any || LandsEveryWay ? null : curBest;
                int heldOrder = kind == 0 ? bestOrder0 : kind == 1 ? bestOrder1 : bestOrder2;
                OutpricedCheck outpriced = held is Met h
                    ? new OutpricedCheck(Math.Abs(candidateEnd.WaySteps), r.climb, r.pad || !r.clear, r.detour, LowFor(candidateEnd), r.order, h.Price, heldOrder)
                    : default;
                ApproachWay rWay = r.way;
                float? sharedHeld = heldEndHeight is float heldAtBound && !r.stair && !StepBetween(r.k)
                    ? SharedHeldLanding(candidateEnd.MeetHeight, heldAtBound, RunToBound(in rWay, r.k), rules)
                    : null;
                float landingHeight = sharedHeld ?? candidateEnd.MeetHeight;
                var raised = Lands(path, in rWay, r.stair ? -1 : r.k, step, candidateEnd, natural, ground, cap, false, width, earthGround, out float earth, outpriced, out bool priced, rules, landingHeight, allowWaterRetry: !LandsOverWaterAlways, out overWater);
                if (raised == null)
                {
                    if (priced) continue;
                    if (LandsOverWaterAlways)
                    {
                        overWater = true;
                        raised = Lands(path, in rWay, r.stair ? -1 : r.k, step, candidateEnd, natural, ground, cap, true, width, earthGround, out earth, outpriced, out priced, rules, landingHeight, allowWaterRetry: false, out _);
                        if (priced) continue;
                    }
                    if (raised == null)
                    {
                        if (t_landPastCap) t_landsPastCap++; else t_landsRefused++;
                        t_landsDeepest = Mathf.Max(t_landsDeepest, t_landDepth);
                        continue;
                    }
                }
                // A way within its landing reach of the point the road is pinned to is judged to it
                // (ToFixed), unless a stair step the search bought lies between (the planner plans the road either side of it apart).
                if (fixedPoint != null && !r.stair && FixedInReach(candidateEnd, natural, fixedPoint, cap) && !StepBetween(r.k)
                    && !ToFixed(path, r.k, step, bound, in rWay, candidateEnd, fixedPoint, cap, width, rules, landingHeight, sharedHeld.HasValue))
                {
                    System.Threading.Interlocked.Increment(ref t_inSiteFixed ? ref FixedRefusedSite : ref FixedRefusedBuild);
                    t_fixedRefused++;
                    t_landsRefused++;
                    continue;
                }
                float price = Price(Math.Abs(candidateEnd.WaySteps), earth, r.climb, r.pad || !r.clear, r.detour, LowFor(candidateEnd));
                // Ties go to the earlier way.
                if (curBest is not Met better || Takes(price, r.order, better.Price, heldOrder))
                {
                    if (unverified)
                    {
                        if (!TryAsFlight(activeSite!, natural, candidateEnd, ground, most, rules, out End verifiedEnd))
                            continue;
                        candidateEnd = verifiedEnd;
                    }
                    var won = new Met(candidateEnd, r.way.ToList(), r.k, raised, overWater, r.pad, !r.clear && !r.stair, price) { Landing = landingHeight };
                    if (kind == 0) { best0 = won; bestOrder0 = r.order; }
                    else if (kind == 1) { best1 = won; bestOrder1 = r.order; }
                    else { best2 = won; bestOrder2 = r.order; }
                    // Only whether a way meets the end (any): the first landed is a Best.
                    if (any) break;
                }
                else if (any) break;
            }
            // An end is low its way, up or down, only where a step its way lands. Where none does (every way of its low kind was
            // landed, none fitting: a way of a kind with none landed is never passed over), flush is priced as if it were not low,
            // and the end is no low end of a pair (Pair). Every flush way's price carries LowFlushPrice over that, so the cheapest
            // stays the cheapest. One rule, the end's low way its kind.
            bool lowLands = LowLands(low, lowUp, best1.HasValue, best2.HasValue);
            t_lowRepriced = null;
            if ((low || lowUp) && !lowLands && !any && best0 is Met flush)
            {
                // Log only (the [ENDPRICE] line): the way the end was met by with the low price, and which way it was low.
                t_lowRepriced = (new Options(best0, bestOrder0, best1, bestOrder1, best2, bestOrder2, true).Best!.Value.End.WaySteps, lowUp);
                best0 = flush with { Price = flush.Price - StairPrice(0, true) + StairPrice(0, false) };
            }
            return new Options(best0, bestOrder0, best1, bestOrder1, best2, bestOrder2, lowLands);
            }
            finally { ReachedScratch.Return(reached); }
        }
        // An adopted end (a shared crossing's, kept as given) is met by its ways as they are, its steps by the one deck flight
        // route as every end's (AsFlights: one owner for an end's steps, ends never met alone included).
        if (adopt) return Cheapest(AsFlights(new List<(End, bool)> { (natural, false), (natural, true) }, natural, ground, most, rules));
        // An end's ways are held to the one cap (MostSteps): an end past it is met by a flight off its deck or not at all.
        // Every way of steps, up or down, met by the one deck flight route (AsFlights), then held to the planned way: a way of steps is laid only where the plan is a way of steps the same way.
        List<(End end, bool pad)> FillOffered(List<(End end, bool pad)> raw, bool capStepCount)
        {
            List<(End end, bool pad)> list = OfferedScratch.Rent();
            SiteScope? site = natural.IsStructure ? t_endSite : null;
            EndChoice? only = road.Only;
            for (int i = 0; i < raw.Count; i++)
            {
                var w = raw[i];
                if (capStepCount && w.end.StepCount > most) continue;
                if (only is EndChoice o && !(w.end.Steps != 0 ? Math.Sign(o.Steps) == Math.Sign(w.end.Steps) : Planned(w, o))) continue;
                var cur = w;
                if (site != null)
                {
                    if (!TryAsFlightLazy(site, natural, cur.end, ground, most, rules, out End resolved)) continue;
                    cur = (resolved, cur.pad);
                }
                if (only != null && !Planned(cur, only)) continue;
                list.Add(cur);
            }
            return list;
        }
        List<(End end, bool pad)> rawWays = OfferedScratch.Rent();
        List<(End end, bool pad)> offered;
        try
        {
            FillWays(rawWays, natural, ground, low, look, lowUp, lookUp);
            offered = FillOffered(rawWays, capStepCount: true);
        }
        finally { OfferedScratch.Return(rawWays); }
        Options met;
        try { met = Cheapest(offered); }
        finally { OfferedScratch.Return(offered); }
        if (met.Best is not null) return met;
        // None of the look's ways fits: more steps, the road cut down to their foot, within the structure's most (Flex).
        List<(End end, bool pad)> rawFlex = OfferedScratch.Rent();
        List<(End end, bool pad)> flex;
        try
        {
            FillFlex(rawFlex, natural, ground, low, look, most, lowUp, lookUp);
            flex = FillOffered(rawFlex, capStepCount: false);
        }
        finally { OfferedScratch.Return(rawFlex); }
        Options flexed;
        try { flexed = flex.Count > 0 ? Cheapest(flex) : met; }
        finally { OfferedScratch.Return(flex); }
        // In MeetEnds' stair-gate pass, a gateless viaduct end left or reached by bought stair steps is met flush at the deck edge
        // so RoadStairRuns.LayOnce lays that stretch as the road's own staircase off the deck's end row (TryRowStairs).
        // A planned end (Road.Only) is met by its plan alone.
        if (flexed.Best is not null || !allowRowStairs || road.Only != null
            || !natural.IsStructure || natural.Flight != null || t_endSite is not SiteScope rowSite
            || !BridgeStructures.IsViaduct(rowSite.Crossing, rowSite.World, rules))
            return flexed;
        // NoGateAt may lazily evaluate EndGates (which calls AtSite): keep what this end's ways read if TryRowStairs leaves it unmet.
        var said = (t_waysOffered, t_waysReached, t_waysLanded, t_waysUnderFloor, t_landsRefused, t_landsPastCap, t_landsDeepest, t_arrival,
            fails: t_approachFails == null ? null : new Dictionary<string, int>(t_approachFails));
        Options flown = TryRowStairs(rowSite.Crossing, natural, road, ground, cap, flexed, rowSite.World, rules);
        if (flown.Best is null)
        {
            (t_waysOffered, t_waysReached, t_waysLanded, t_waysUnderFloor, t_landsRefused, t_landsPastCap, t_landsDeepest, t_arrival) =
                (said.t_waysOffered, said.t_waysReached, said.t_waysLanded, said.t_waysUnderFloor, said.t_landsRefused, said.t_landsPastCap, said.t_landsDeepest, said.t_arrival);
            t_approachFails = said.fails;
        }
        return flown;
        }
        finally { WalkedScratch.Return(walked); }
    }

    /// <summary>Log only (the [ENDPRICE] line): where the last <see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>
    /// on this thread found an end low one way but no step that way landing, so flush was priced without the low price, the steps
    /// of the way it was met by with that price and whether it was low the up way; else null.</summary>
    [ThreadStatic] private static (int steps, bool up)? t_lowRepriced;

    /// <summary>Log only (the network's summary): at the build (<see cref="MeetEnds"/>, each time it decides a crossing), ends low
    /// the up way that no step up landed at (flush priced without the low price), and of those, the ends met another way for it;
    /// pairs whose two ends' own cheapest ways go down at one and up at the other (<see cref="Pair"/>'s one-sided price), and of
    /// those, the pairs met another way for it.</summary>
    internal static int LowUpRepriced, LowUpRepricedMoved, PairOpposite, PairOppositeMoved;

    /// <summary>Log only (the network's summary): the same as <see cref="LowUpRepriced"/> of ends low the down way that no step
    /// down landed at, and of those, the ends met another way for it.</summary>
    internal static int LowDownRepriced, LowDownRepricedMoved;

    /// <summary>Log only: the [ENDPRICE] lines of a crossing's two ends as <see cref="MeetEnds"/> met them (roads log), and the
    /// counts (<see cref="LowUpRepriced"/>).</summary>
    private static void SayPrice(RoadCrossing c, (int steps, bool up)? nearRepriced, (int steps, bool up)? farRepriced, Options nearWays, Options farWays, Met nearMet, Met farMet)
    {
        foreach (var (which, before, ways) in new[] { ("near", nearRepriced, nearWays), ("far", farRepriced, farWays) })
        {
            if (before is not var (was, up)) continue;
            int now = ways.Best!.Value.End.WaySteps;
            System.Threading.Interlocked.Increment(ref up ? ref LowUpRepriced : ref LowDownRepriced);
            if (now != was) System.Threading.Interlocked.Increment(ref up ? ref LowUpRepricedMoved : ref LowDownRepricedMoved);
            if (RoadNetworkGenerator.RoadsLog)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                    $"[ENDPRICE] road {RoadLabel ?? "(unlabelled)"}: {which} end of {c} at ({ways.Best.Value.End.Edge.x:F1}, {ways.Best.Value.End.Edge.y:F1}): no step {(up ? "up" : "down")} lands, flush without the low price: met by {was} step(s) with it, {now} without"));
        }
        int n = nearWays.Best!.Value.End.WaySteps, f = farWays.Best!.Value.End.WaySteps;
        if ((nearWays.Low || farWays.Low) && n * f < 0)
        {
            bool moved = nearMet.End.WaySteps != n || farMet.End.WaySteps != f;
            System.Threading.Interlocked.Increment(ref PairOpposite);
            if (moved) System.Threading.Interlocked.Increment(ref PairOppositeMoved);
            if (RoadNetworkGenerator.RoadsLog)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                    $"[ENDPRICE] road {RoadLabel ?? "(unlabelled)"}: {c}: its ends' own cheapest ways go down and up ({n}, {f}), met by ({nearMet.End.WaySteps}, {farMet.End.WaySteps}) as a pair"));
        }
    }

    /// <summary>An end's ways as the road meets them (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>):
    /// the cheapest met flush, the cheapest met by steps down and the cheapest met by steps up, each with its way's order (ties go
    /// to the earlier way), and whether the end is low (<see cref="Low"/>).</summary>
    internal readonly record struct Options(Met? Flush, int FlushOrder, Met? Down, int DownOrder, Met? Up, int UpOrder, bool Low)
    {
        /// <summary>How many kinds of way an end's ways are kept by: flush, steps down, steps up (<see cref="KindOf"/>).</summary>
        public const int Kinds = 3;

        /// <summary>The kind of steps that climb off the deck (<see cref="End.Climbs"/>).</summary>
        public const int UpKind = 2;

        /// <summary>The kind of way <paramref name="end"/> is: flush 0, steps down 1, steps up <see cref="UpKind"/>.</summary>
        public static int KindOf(End end) => end.WaySteps == 0 ? 0 : end.WaySteps < 0 ? UpKind : 1;

        /// <summary>The cheaper of steps down and steps up, ties to the earlier way; null where neither is.</summary>
        public Met? Stepped => Cheaper(Down, DownOrder, Up, UpOrder).met;

        private int SteppedOrder => Cheaper(Down, DownOrder, Up, UpOrder).order;

        private static (Met? met, int order) Cheaper(Met? a, int aOrder, Met? b, int bOrder) =>
            a is not Met x ? (b, bOrder) : b is not Met y ? (x, aOrder)
                : y.Price < x.Price - 1e-4f || (y.Price < x.Price + 1e-4f && bOrder < aOrder) ? (y, bOrder) : (x, aOrder);

        /// <summary>The cheaper of flush and stepped, ties to the earlier way; null where neither is.</summary>
        public Met? Best => Flush is not Met f ? Stepped : Stepped is not Met s ? f
            : s.Price < f.Price - 1e-4f || (s.Price < f.Price + 1e-4f && SteppedOrder < FlushOrder) ? s : f;

        /// <summary>One way, already decided (a landing shared with the next structure's end, <see cref="Share"/>).</summary>
        public static Options Of(Met met, bool low = false) => KindOf(met.End) switch
        {
            0 => new(met, 0, null, int.MaxValue, null, int.MaxValue, low),
            UpKind => new(null, int.MaxValue, null, int.MaxValue, met, 0, low),
            _ => new(null, int.MaxValue, met, 0, null, int.MaxValue, low),
        };
    }

    /// <summary>The fields of a kept <see cref="Met"/> that <see cref="EndGate"/> and <see cref="Choose"/> actually read:
    /// no road list, raised-road list or deck flight retained on cached gates.</summary>
    internal readonly struct GateWay
    {
        internal readonly Vector2 Meet;
        internal readonly float Price;
        internal readonly short Steps;
        internal readonly bool Pad;

        internal GateWay(Vector2 meet, float price, int steps, bool pad)
        {
            Meet = meet;
            Price = price;
            Steps = (short)steps;
            Pad = pad;
        }
    }

    /// <summary>Compact value-type summary of <see cref="Options"/> kept on each <see cref="EndGate"/> (48 bytes, 0 GC refs):
    /// holds only what <see cref="Pair(in GateOptions, in GateOptions, int, out int)"/> and <see cref="Choose"/> read, with
    /// absent slots deterministically zeroed.</summary>
    internal readonly struct GateOptions
    {
        private const byte HasFlush = 1, HasDown = 2, HasUp = 4, PadFlush = 8, PadDown = 16, PadUp = 32, FlagLow = 64;
        private readonly Vector2 m_flushMeet, m_downMeet, m_upMeet;
        private readonly float m_flushPrice, m_downPrice, m_upPrice;
        private readonly ushort m_flushOrder, m_downOrder, m_upOrder;
        private readonly short m_downSteps, m_upSteps;
        private readonly byte m_flags;

        internal static GateOptions From(in Options o) => new(in o);

        private GateOptions(in Options o)
        {
            byte flags = o.Low ? FlagLow : (byte)0;
            if (o.Flush is Met f)
            {
                flags |= HasFlush;
                if (f.Pad) flags |= PadFlush;
                m_flushMeet = f.End.Meet;
                m_flushPrice = f.Price;
                m_flushOrder = (ushort)Math.Min((uint)o.FlushOrder, ushort.MaxValue);
            }
            else { m_flushMeet = default; m_flushPrice = 0f; m_flushOrder = 0; }
            if (o.Down is Met d)
            {
                flags |= HasDown;
                if (d.Pad) flags |= PadDown;
                m_downMeet = d.End.Meet;
                m_downPrice = d.Price;
                m_downOrder = (ushort)Math.Min((uint)o.DownOrder, ushort.MaxValue);
                m_downSteps = (short)d.End.WaySteps;
            }
            else { m_downMeet = default; m_downPrice = 0f; m_downOrder = 0; m_downSteps = 0; }
            if (o.Up is Met u)
            {
                flags |= HasUp;
                if (u.Pad) flags |= PadUp;
                m_upMeet = u.End.Meet;
                m_upPrice = u.Price;
                m_upOrder = (ushort)Math.Min((uint)o.UpOrder, ushort.MaxValue);
                m_upSteps = (short)u.End.WaySteps;
            }
            else { m_upMeet = default; m_upPrice = 0f; m_upOrder = 0; m_upSteps = 0; }
            m_flags = flags;
        }

        internal bool Low => (m_flags & FlagLow) != 0;
        internal GateWay? Flush => (m_flags & HasFlush) != 0 ? new GateWay(m_flushMeet, m_flushPrice, 0, (m_flags & PadFlush) != 0) : null;
        internal GateWay? Down => (m_flags & HasDown) != 0 ? new GateWay(m_downMeet, m_downPrice, m_downSteps, (m_flags & PadDown) != 0) : null;
        internal GateWay? Up => (m_flags & HasUp) != 0 ? new GateWay(m_upMeet, m_upPrice, m_upSteps, (m_flags & PadUp) != 0) : null;

        private (GateWay? way, int order) SteppedWithOrder => Cheaper(Down, m_downOrder, Up, m_upOrder);
        internal GateWay? Stepped => SteppedWithOrder.way;

        private static (GateWay? way, int order) Cheaper(GateWay? a, int aOrder, GateWay? b, int bOrder) =>
            a is not GateWay x ? (b, bOrder) : b is not GateWay y ? (x, aOrder)
                : y.Price < x.Price - 1e-4f || (y.Price < x.Price + 1e-4f && bOrder < aOrder) ? (y, bOrder) : (x, aOrder);

        internal GateWay? Best
        {
            get
            {
                var (s, sOrder) = SteppedWithOrder;
                return Flush is not GateWay f ? s : s is not GateWay st ? f
                    : st.Price < f.Price - 1e-4f || (st.Price < f.Price + 1e-4f && sOrder < m_flushOrder) ? st : f;
            }
        }
    }

    /// <summary>What a low structure met by steps at one end and flush at the other, or by steps down at one and steps up at the
    /// other, costs on top of its two ends' prices (<see cref="Pair"/>): a structure looks best a bit symmetrical, both ends
    /// stepped the same way (their counts may differ) or both flush. Twice <see cref="LowFlushPrice"/>, so that where the other end cannot take steps the low end is met flush too,
    /// its own <see cref="LowFlushPrice"/> and the fill to its deck paid, rather than one end stepped and one flush.</summary>
    public const float OneSidedPrice = 2f * LowFlushPrice;

    /// <summary>
    /// A structure's two ends chosen as a pair (<see cref="MeetEnds"/>, the site alone's <see cref="AtSite(RoadCrossing, WorldGenerator, float)"/>):
    /// each end's cheapest way (<see cref="Options.Best"/>), but at a low structure (either end <see cref="Low"/>) two ends not
    /// met alike, one stepped and the other flush or one by steps down and the other by
    /// steps up, cost <see cref="OneSidedPrice"/> more, so both ends stepped the same way (an end the bank takes at grade by one
    /// step for looks, <see cref="Ways"/>) or both flush are taken where they cost less. Both flush, the low flush price is paid once for the
    /// pair, not at each low end (ends met alike are a strong preference; paid at each end, it would equal the one-sided
    /// price itself). Each end's cheapest flush, down and up way are tried. A preference, not a rule: where none fits, the cheapest stands.
    /// </summary>
    private static (Met near, Met far) Pair(Options near, Options far) => Pair(near, far, 0, out _);

    /// <summary>
    /// <see cref="Pair(Options, Options)"/>'s combinations in price order (<paramref name="rank"/> 0: its choice): where the road planner refuses the road with a pair's choice, the build tries the pair's next
    /// cheapest combinations of each end's cheapest flush, down and up way, in price order (the same price, with
    /// <see cref="PairCost"/>), until one plans or none does, where the pair's price moved its choice off each end's own
    /// cheapest (elsewhere there is one combination, each end's own cheapest) (RoadNetworkGenerator.PlanCandidate,
    /// <see cref="PairRanks"/>). <paramref name="combinations"/>: how many there are; a rank past the last is the last.
    /// </summary>
    private static (Met near, Met far) Pair(Options near, Options far, int rank, out int combinations)
    {
        if (!near.Low && !far.Low)
        {
            combinations = 1;
            return (near.Best!.Value, far.Best!.Value);
        }
        var (ia, ib) = PairKinds(GateOptions.From(in near), GateOptions.From(in far), rank, out combinations);
        if (ia < 0) return (near.Best!.Value, far.Best!.Value);
        static Met KindAt(in Options o, int idx) => (idx == 0 ? o.Flush : idx == 1 ? o.Down : o.Up)!.Value;
        return (KindAt(in near, ia), KindAt(in far, ib));
    }

    /// <summary>What a structure's two ends <paramref name="a"/> and <paramref name="b"/> (each low or not) cost as a pair on top of
    /// their own prices (<see cref="Pair(Options, Options, int, out int)"/>'s price): at a low structure <see cref="PairCost"/>, and a pair met
    /// alike flush pays the low flush price once, not at each end (a low structure's ends alike is a strong preference; charged
    /// at both its low ends it would equal the one-sided price itself, so both ends flush would tie with one end down and the
    /// other up and lose on earthwork). The price still keeps a lone low end's steps beside an end that is not low.
    /// Also what a shared landing's far end costs its own structure with that structure's near end (<see cref="WithNear"/>).</summary>
    private static (GateWay near, GateWay far) Pair(in GateOptions near, in GateOptions far, int rank, out int combinations)
    {
        if (!near.Low && !far.Low)
        {
            combinations = 1;
            return (near.Best!.Value, far.Best!.Value);
        }
        var (ia, ib) = PairKinds(in near, in far, rank, out combinations);
        if (ia < 0) return (near.Best!.Value, far.Best!.Value);
        return (GateKindAt(in near, ia)!.Value, GateKindAt(in far, ib)!.Value);
    }

    private static GateWay? GateKindAt(in GateOptions o, int idx) => idx == 0 ? o.Flush : idx == 1 ? o.Down : o.Up;

    /// <summary>The one pairing and ranking owner for both <see cref="Options"/> and <see cref="GateOptions"/>: returns the chosen
    /// (nearKind, farKind) slot indices in 0..2, or (-1, -1) when each end keeps its own <c>Best</c>.</summary>
    private static (int nearKind, int farKind) PairKinds(in GateOptions near, in GateOptions far, int rank, out int combinations)
    {
        GateWay n = near.Best!.Value, f = far.Best!.Value;
        bool nearLow = near.Low, farLow = far.Low;
        float Cost(GateWay a, GateWay b) => a.Price + b.Price + PairOver(a.Steps, nearLow, b.Steps, farLow);
        int bestA = -1, bestB = -1;
        float bestCost = Cost(n, f);
        int chosen = -1, total = 0;
        for (int ia = 0; ia < 3; ia++)
        {
            if (GateKindAt(in near, ia) is not GateWay x) continue;
            for (int ib = 0; ib < 3; ib++)
            {
                if (GateKindAt(in far, ib) is not GateWay y) continue;
                float cost = Cost(x, y);
                if (cost < bestCost - 1e-4f) { bestA = ia; bestB = ib; bestCost = cost; chosen = total; }
                total++;
            }
        }
        // Only where the pair's price moved its choice off each end's own cheapest is it the pair's choice (PairCost, at a low
        // structure); elsewhere each end's own cheapest stands, and nothing else is offered.
        bool paired = chosen >= 0;
        combinations = paired ? total : 1;
        if (rank <= 0 || !paired || total <= 1) return (bestA, bestB);
        var rest = new List<(int a, int b, float cost, int order)>(total - 1);
        int order = 0;
        for (int ia = 0; ia < 3; ia++)
        {
            if (GateKindAt(in near, ia) is not GateWay x) continue;
            for (int ib = 0; ib < 3; ib++)
            {
                if (GateKindAt(in far, ib) is not GateWay y) continue;
                if (order != chosen) rest.Add((ia, ib, Cost(x, y), order));
                order++;
            }
        }
        rest.Sort((p, q) =>
        {
            int c = p.cost.CompareTo(q.cost);
            return c != 0 ? c : p.order.CompareTo(q.order);
        });
        var (ra, rb, _, _) = rest[Math.Min(rank, rest.Count) - 1];
        return (ra, rb);
    }

    private static float PairOver(End a, bool aLow, End b, bool bLow) => PairOver(a.WaySteps, aLow, b.WaySteps, bLow);

    private static float PairOver(int aSteps, bool aLow, int bSteps, bool bLow)
    {
        if (!aLow && !bLow) return 0f;
        static float FlushOver(bool low) => low ? StairPrice(0, true) - StairPrice(0, false) : 0f;
        return PairCost(aSteps, bSteps) - (aSteps == 0 && bSteps == 0 ? Mathf.Min(FlushOver(aLow), FlushOver(bLow)) : 0f);
    }

    /// <summary>The least a structure whose near end may be met by <paramref name="near"/>'s ways costs with its far end fixed at
    /// <paramref name="far"/> (low or not, <paramref name="farLow"/>): that near end's price and the pair's (<see cref="PairOver"/>),
    /// what <see cref="Pair(Options, Options, int, out int)"/> takes with that far end. 0 where its near end has no way. Read by a
    /// landing shared with the next structure's near end (<see cref="Share"/>), so its choice pays this structure's pair price too.</summary>
    private static float WithNear(Options near, End far, bool farLow)
    {
        float best = float.MaxValue;
        if (near.Flush is Met f) best = Mathf.Min(best, f.Price + PairOver(f.End, near.Low, far, farLow));
        if (near.Down is Met d) best = Mathf.Min(best, d.Price + PairOver(d.End, near.Low, far, farLow));
        if (near.Up is Met u) best = Mathf.Min(best, u.Price + PairOver(u.End, near.Low, far, farLow));
        return best == float.MaxValue ? 0f : best;
    }

    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> are the same way of meeting one end (the same steps and
    /// the same road to them).</summary>
    private static bool SameWay(Met a, Met b) => a.End.WaySteps == b.End.WaySteps && a.Pad == b.Pad && a.K == b.K && a.Way.Count == b.Way.Count;

    /// <summary>What a low structure's two ends <paramref name="a"/> and <paramref name="b"/> cost as a pair on top of their own
    /// prices: <see cref="OneSidedPrice"/> where they are not met alike (one stepped and one flush, or one down and one up),
    /// and <see cref="StepDifferencePrice"/> for each step one end lays more than the other (the same count at both ends is
    /// preferred). The one pair price, of a structure's two ends met alone (<see cref="Pair(Options, Options)"/>)
    /// and of one whose end shares a landing with the next structure's (<see cref="Share"/>, through the same pair).</summary>
    internal static float PairCost(End a, End b) => PairCost(a.WaySteps, b.WaySteps);

    private static float PairCost(int aSteps, int bSteps) =>
        (Math.Sign(aSteps) != Math.Sign(bSteps) ? OneSidedPrice : 0f)
        + StepDifferencePrice * Math.Abs(Math.Abs(aSteps) - Math.Abs(bSteps));

    /// <summary>A crossing's key across a road's plans (its crossings are found afresh for each plan): its two banks as met.</summary>
    internal static (Vector2 from, Vector2 to) PairKey(RoadCrossing c) => (c.FromBank, c.ToBank);

    /// <summary>
    /// Set while a road is planned again after the planner refused a pair's choice: for each
    /// crossing by <see cref="PairKey"/>, which of its pair's combinations in price order its ends are met by
    /// (<see cref="Pair(Options, Options, int, out int)"/>; 0 or absent: the pair's choice). Null: every pair's choice.
    /// </summary>
    [ThreadStatic] internal static Dictionary<(Vector2 from, Vector2 to), int>? PairRanks;

    /// <summary>What the last <see cref="MeetEnds"/> on this thread decided as pairs: for each crossing whose two ends it met
    /// (<see cref="PairKey"/>), how many combinations its pair had.</summary>
    [ThreadStatic] internal static Dictionary<(Vector2 from, Vector2 to), int>? PairCombinations;

    /// <summary>Log only (the network's summary): roads the planner refused with a pair's choice, planned again with the pair's
    /// next combinations; the plans tried so; and the roads that then planned.</summary>
    internal static int PairRetried, PairRetryPlans, PairRetryPlanned;

    /// <summary>Log only (the network's summary): roads refused at their commit for an end of their own crossing not walked onto on the
    /// finished ground and laid again with that pair's next combinations (RoadNetworkGenerator.GenerateRoadCore), and of those, the roads built so.</summary>
    internal static int PairRetriedFinished, PairRetryFinishedBuilt;

    /// <summary>The road an end is met from (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>): its
    /// points, the crossing's point on it (<c>At</c>), the way outward (<c>Step</c>), how far out it may be taken
    /// (<c>Bound</c>, a ford's bank where <c>RoadAtBound</c>), and the stair steps the search bought (<c>IsStep</c>),
    /// never cut. A searched road (<see cref="MeetEnds"/>), or a site's own straight approach along the end's line. Its
    /// <c>Width</c> and the ground its earthwork is measured from (<c>Earth</c>) are what a way's road is judged across
    /// (<see cref="WithinCapAcross"/>).</summary>
    private readonly record struct Road(List<Vector2> Path, int At, int Step, int Bound, bool RoadAtBound, Func<Vector2, Vector2, bool>? IsStep,
        float Width, Func<Vector2, float> Earth)
    {
        /// <summary>The point the road is pinned to at <c>Bound</c>, which a way within its landing
        /// reach is judged to (<see cref="ToFixed"/>); null where the bound is not one.</summary>
        public FixedPoint? Fixed { get; init; } = null;
        /// <summary>The known held height at <c>Bound</c> when <c>Bound</c> is the road's own start or end (a joined road's
        /// surface when <see cref="RoadRules.JunctionMatch"/> is on, else a pinned Location's ground): used by
        /// <see cref="SharedHeldLanding"/> so the end rule decides any shared landing height itself. Null when free.</summary>
        public float? HeldEnd { get; init; } = null;
        /// <summary>The way the search bought the end on at its gate (<see cref="PlannedAt"/>): the only way offered; null: every
        /// way (an end no search planned).</summary>
        public EndChoice? Only { get; init; } = null;
    }

    /// <summary>Whether way <paramref name="w"/> is the planned one (<paramref name="only"/>; any where none is planned).</summary>
    private static bool Planned((End end, bool pad) w, EndChoice? only) =>
        only is not EndChoice o || (w.end.WaySteps == o.Steps && w.pad == o.Pad && Vector2.Distance(w.end.Meet, o.Meet) <= TopReach);

    /// <summary>An end as the road meets it (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>, <see cref="Share"/>): the end, the road brought to it
    /// (foot first) to the path's point <c>K</c>, the other roads its landing raises, whether it was met by earthwork over
    /// water, from its landing pad, where the road's last point stands (no point clear of it, <see cref="Approach"/>), or
    /// on a landing shared with the next structure's end, and its price.</summary>
    internal readonly record struct Met(End End, List<Vector2> Way, int K, List<(RoadSpatialGrid.RoadPoint at, float to)> Raised,
        bool Earthwork, bool Pad, bool Stands, float Price, bool Shared = false,
        bool RowStairs = false)
    {
        /// <summary>The height its landing was landed at (RoadStairRuns.Land): its own (<see cref="End.MeetHeight"/>), or on a landing
        /// shared with the next structure's end (<see cref="Share"/>) or a held road end (<see cref="SharedHeldLanding"/>),
        /// their common height (<see cref="LandingHeight"/>).</summary>
        public float Landing { get; init; } = End.MeetHeight;
    }

    // ------------------------------------------------------- the price of a way

    /// <summary>What one stair step laid at an end costs: the unit every other cost is said in.</summary>
    public const float StepPrice = 1f;

    /// <summary>What earthwork costs, per step's worth: a metre of fill or cut under the road over an apron's length
    /// (<see cref="ApronLength"/>), the ground a step's 1 m rise would otherwise take. A quarter of a step: the road
    /// approaching a higher deck flat, on its fill or cut within the caps, is cheaper than the stairs down to it.</summary>
    public const float EarthworkPrice = 0.25f;

    /// <summary>What the road climbing or falling costs, per metre, from the end's foot to the height it arrives at
    /// (<see cref="ArrivalOnPath"/>): stairs laid down a bank the road then climbs back up are paid for twice.</summary>
    public const float ClimbPrice = 0.25f;

    /// <summary>What a road leaving an end off its line costs (from its landing pad, or where its last point stands): a
    /// little, so an end met on its line is taken where both are otherwise the same.</summary>
    public const float OffLinePrice = 0.25f;

    /// <summary>What each metre of road the way adds to the path costs: twenty metres for a step.</summary>
    public const float DetourPrice = 0.05f;

    /// <summary>How far at most a low structure's deck stands over the height the road arrives at (<see cref="Low"/>):
    /// about two and a half steps, a ford's span or a low bridge, met by one step or two.</summary>
    public const float LowDeckRise = 2.5f;

    /// <summary>How many steps up onto a low structure cost nothing (<see cref="StairPrice"/>): one or two, whichever
    /// brings the foot nearer the road arriving.</summary>
    public const int LowSteps = 2;

    /// <summary>What meeting a low structure with no step costs (<see cref="Low"/>): more than a step or two and their
    /// earthwork, so a low structure keeps its steps.</summary>
    public const float LowFlushPrice = 2f;

    /// <summary>What each step of difference between a low structure's two ends costs on top of the pair's price
    /// (<see cref="PairCost"/>): the same count of steps at both ends is preferred.</summary>
    public const float StepDifferencePrice = 0.5f;

    /// <summary>Whether the end at <paramref name="natural"/> is low its way (<paramref name="climb"/>: up), the one test of
    /// low both ways: the bank takes the end by steps that way (<see cref="BankSteps"/>) and its deck stands
    /// within reach of the road arriving at <paramref name="arrival"/> (<see cref="InReach"/>: within <see cref="LowDeckRise"/>
    /// over it, under it up, and not past it the other way by more than half a rise, <see cref="StairLayout.StairFitsFrom"/>: a
    /// pricing band, not a walk). Whether a step of that way lands is the one gate both ways after it (<see cref="LowLands"/>:
    /// where none does, flush is priced as at an end that is not low), so a way with no rows offered (<see cref="RowsOffered"/>,
    /// read by <see cref="Ways"/> and <see cref="Flex"/>) is never priced low. The callers pass the same inputs both ways:
    /// at an end met alone, the road arriving (<see cref="ArrivalOnPath"/>) and the bank under the end (the ground along its line
    /// over an apron, <see cref="Arrival"/>) clamped to the dry floor (<see cref="RoadWater.AtLeastDryFloor"/>), the lower of the
    /// two down and the higher up; on a shared landing, the ground between its two ends (<see cref="Share"/>). Down is asked
    /// first: an end low down is not asked up. A road coming to a deck lying low on its bank comes to a low structure, met by a
    /// step or two up onto it (a low bridge or a ford's span); a deck sunk in its bank is low the other way, met by a step or
    /// two up off it to the road.</summary>
    public static bool Low(End natural, float arrival, Func<Vector2, float> ground, bool climb = false) =>
        BankSteps(natural, ground, climb) && InReach(natural, arrival, climb);

    /// <summary>The bank under an end: the ground along its line over an apron from its edge (<see cref="Arrival"/>), as
    /// <see cref="Decide"/> reads the ground the road arrives on. The one reader of how high the bank stands at an end, for its low
    /// test up (<see cref="BankSteps"/>) and the bank an end met alone is judged against (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>).
    /// Not where a row's foot stands (<see cref="RowsOffered"/>: the ground at the joint the rows start from), a different question:
    /// a bank may rise past a bed or a dip at the edge (a ford span's far end), the end low up by its bank while no step up starts
    /// on the ground there; it is then priced as not low (<see cref="LowLands"/>: no step up lands).</summary>
    private static float Bank(End natural, Func<Vector2, float> ground) => Arrival(natural.Edge, -natural.Up, ground);

    /// <summary>How an end's look reads the road arriving, both ways from the same inputs: the lower of the road
    /// <paramref name="arrival"/> and the <paramref name="bank"/> under the end down, the higher up (an end met alone,
    /// <see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>: the bank clamped to the dry floor; a shared
    /// landing, <see cref="Share"/>: the ground between its two ends for both). Low down (<see cref="Low"/>), else low up; at an end
    /// the bank takes at grade, a step for looks down where the deck stands in reach over the road (<see cref="InReach"/>), up where
    /// it stands in reach under it. Whether the rows of any of them are offered is <see cref="RowsPast"/>' own test
    /// (<see cref="RowsOffered"/>), read there alike for all four.</summary>
    internal static (bool low, bool look, bool lowUp, bool lookUp) Looks(End natural, float arrival, float bank, Func<Vector2, float> ground)
    {
        float under = Mathf.Min(arrival, bank), over = Mathf.Max(arrival, bank);
        bool low = Low(natural, under, ground);
        bool look = natural.Steps == 0 && InReach(natural, under);
        bool lowUp = !low && Low(natural, over, ground, climb: true);
        bool lookUp = natural.Steps == 0 && InReach(natural, over, climb: true);
        return (low, look, lowUp, lookUp);
    }

    /// <summary>Whether the bank takes the end at <paramref name="natural"/> by steps its way (<paramref name="climb"/>: up), the
    /// trigger of <see cref="Low"/>, read from the bank as <see cref="Decide"/> reads it: down, the stairs Decide gives the end
    /// (the bank under the deck by half a rise or more, <see cref="TakesSteps"/>, its run's foot nearest the
    /// ground); up, the mirror of Decide's first test, the bank at the edge (<see cref="Bank"/>, the ground along its line
    /// over an apron) over the deck by half a rise or more (<see cref="TakesSteps"/>, the same tie).</summary>
    private static bool BankSteps(End natural, Func<Vector2, float> ground, bool climb) => climb
        ? TakesSteps(Bank(natural, ground) - natural.Height)
        : natural.Steps >= 1;

    /// <summary>Whether the deck at <paramref name="natural"/> stands within reach of the road arriving at
    /// <paramref name="arrival"/>: within <see cref="LowDeckRise"/> over it and not under it by more than half a rise
    /// (<see cref="StairLayout.StairFitsFrom"/>). With stairs, a low end (<see cref="Low"/>); at grade, an end a step up for
    /// looks may meet (<see cref="Ways"/>). The mirror (<paramref name="climb"/>): within <see cref="LowDeckRise"/> under it and
    /// not over it by more than half a rise.</summary>
    private static bool InReach(End natural, float arrival, bool climb = false) => climb
        ? arrival - natural.Height <= LowDeckRise && arrival - natural.Height >= -StairLayout.StairFitsFrom
        : natural.Height - arrival <= LowDeckRise && natural.Height - arrival >= -StairLayout.StairFitsFrom;

    /// <summary>
    /// The one rule of when an end low a way (<paramref name="low"/> down, <paramref name="lowUp"/> up; <see cref="Low"/>) is
    /// priced and paired as low (down, and up as its mirror): only where a step
    /// of its low way lands (<paramref name="lands"/>, asked with whether that way is up). Where none does, flush is priced as at
    /// an end that is not low and the end is no low end of its pair (<see cref="Pair(Options, Options)"/>). Asked by an end met
    /// alone (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>: a way of that kind met) and by each
    /// of two ends on a shared landing (<see cref="Share"/>: a pair with that end stepped that way fits), down as up.
    /// </summary>
    internal static bool LowLands(bool low, bool lowUp, Func<bool, bool> lands) => (low || lowUp) && lands(lowUp);

    /// <summary>Zero-allocation overload of <see cref="LowLands(bool, bool, Func{bool, bool})"/> when both directions' landed
    /// verdicts are already known.</summary>
    internal static bool LowLands(bool low, bool lowUp, bool downLands, bool upLands) => (low || lowUp) && (lowUp ? upLands : downLands);

    /// <summary>
    /// The price of meeting an end one way, the one rule every way is chosen by (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>,
    /// <see cref="Share"/>). Stairs: each step laid costs <see cref="StepPrice"/>, meeting level with the deck nothing;
    /// but at a <paramref name="low"/> end (<see cref="Low"/>) the first <see cref="LowSteps"/> steps cost nothing and
    /// meeting it with none <see cref="LowFlushPrice"/>, so a low bridge or a ford's span is met by a step or two up onto
    /// it (the road's earthwork and climb choosing between them), while a higher deck is met by the road approaching it
    /// flat. Earthwork costs <see cref="EarthworkPrice"/> for each metre of fill or cut
    /// under the road over an apron's length (<paramref name="earthwork"/>, in square metres of the road's profile); the
    /// road climbing or falling <paramref name="climb"/> metres from the foot to where it arrives costs
    /// <see cref="ClimbPrice"/> a metre; leaving off the line costs <see cref="OffLinePrice"/>; and each metre the way adds
    /// to the road (<paramref name="detour"/>) <see cref="DetourPrice"/>.
    /// </summary>
    public static float Price(int steps, float earthwork, float climb, bool offLine, float detour, bool low = false) =>
        StairPrice(steps, low) + earthwork / ApronLength * EarthworkPrice + climb * ClimbPrice + (offLine ? OffLinePrice : 0f) + detour * DetourPrice;

    /// <summary>What <paramref name="steps"/> stairs laid at an end cost (<see cref="Price"/>), at a
    /// <paramref name="low"/> end or not. One or two steps are the sweet spot: each step past
    /// <see cref="LowSteps"/> costs twice <see cref="StepPrice"/>, so an end not low pays 1, 2, 4 and 6 for one to four steps, and a
    /// low end, whose first <see cref="LowSteps"/> are free, 0, 0, 2 and 4.</summary>
    public static float StairPrice(int steps, bool low)
    {
        int past = Mathf.Max(0, steps - LowSteps);
        if (low) return steps == 0 ? LowFlushPrice : past * 2f * StepPrice;
        return (steps - past) * StepPrice + past * 2f * StepPrice;
    }

    /// <summary>The height the road arrives at an end from: the ground (or the road's floor over water) at the first point
    /// of <paramref name="path"/> from <paramref name="at"/> outward (<paramref name="step"/>, no further than
    /// <paramref name="bound"/>) clear of every way of meeting <paramref name="natural"/>: past its whole run and the
    /// road's approach along its line.</summary>
    private static float ArrivalOnPath(List<Vector2> path, End natural, int at, int step, int bound, Func<Vector2, float> ground)
    {
        float clear = natural.StepCount * StairLayout.PieceRun + ApronLength * 1.5f + 1f;
        Vector2 p = natural.Meet;
        for (int i = at; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
        {
            p = path[i];
            if (Vector2.Distance(p, natural.Edge) >= clear) break;
        }
        float g = ground(p);
        return RoadWater.BuiltDry(g) ? g : RoadWater.AtLeastDryFloor(g);
    }

    /// <summary>The length of <paramref name="path"/> walked from <paramref name="at"/> outward (<paramref name="step"/>,
    /// no further than <paramref name="bound"/>), up to each index (<paramref name="walked"/>), and returned, the way from
    /// <paramref name="from"/> to its point <paramref name="at"/>.</summary>
    private static float Walked(List<Vector2> path, int at, int step, int bound, Vector2 from, out float[] walked)
    {
        walked = WalkedScratch.Rent(path.Count);
        walked[at] = 0f;
        float d = 0f;
        for (int i = at + step; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
            walked[i] = d += Vector2.Distance(path[i - step], path[i]);
        return Vector2.Distance(from, path[at]);
    }

    private static float Length(List<Vector2> points)
    {
        float d = 0f;
        for (int i = 1; i < points.Count; i++) d += Vector2.Distance(points[i - 1], points[i]);
        return d;
    }

    // ------------------------------------------------------- one landing between two structures

    /// <summary>The shortest landing two structures' ends share (<see cref="Share"/>): from one foot to the other, about a
    /// stride either side of a player standing between them.</summary>
    public const float SharedLandingLength = 2f;

    /// <summary>The ground an end needs to itself for the road to come to it alone: its whole run, and a landing pad and
    /// the room to leave it (<see cref="PadLength"/> each).</summary>
    private static float OwnGround(End natural) => natural.StepCount * StairLayout.PieceRun + 2f * PadLength;

    /// <summary>
    /// One landing two structures' facing ends share, where the ground between them is too short for each end's own run-up
    /// or pad (their edges nearer than both ends' <see cref="OwnGround"/>): <paramref name="far"/>, the end of the crossing
    /// the road leaves at <paramref name="path"/>'s point <paramref name="from"/>, and <paramref name="near"/>, the end of the
    /// next it comes to at <paramref name="to"/>, each as the bank takes it. Each end is offered the rows a lone end is
    /// (<see cref="Ways"/>: steps down and up alike, each end low or taking a step for looks either way over the ground between
    /// them, <see cref="Low"/>, <see cref="InReach"/>, where its rows are offered, <see cref="RowsOffered"/>): the rows up its
    /// flight first, then those past it. Every pair of them whose
    /// feet share the landing (<see cref="SharesLanding"/>: each within a walker's step of their common height), at least
    /// <see cref="SharedLandingLength"/> apart, each foot opening onto the other along its line (within a turn of 60
    /// degrees), is a candidate: the road between the two feet levelled at their common height, within the earthwork cap,
    /// dry or else as earthwork over water, every other road on it raised to it (RoadStairRuns.Land), and the cut under both
    /// ends' steps fitting (<see cref="StepsCutFits"/>: each end's against the cap as if met alone, and any trench through them
    /// as one, over one end's steps, the landing and the other's steps). The cheapest
    /// (<see cref="Price"/>: the steps both ends lay, priced as a lone end's are, <see cref="StairPrice"/>, the landing's
    /// earthwork, the step between the two feet as a climb) is taken, the far end first; an end low a way (down or up) is priced so
    /// only where a pair with it stepped that way fits, as a lone end only where a way of that kind lands (<see cref="LowLands"/>,
    /// the one rule, down as up). Of each kind of way the near end is met by
    /// (flush, down, up), the cheapest landed pair is kept, so the near end's structure pays the one pair price as a lone pair
    /// does (<see cref="PairCost"/>, chosen with its other end by <see cref="Pair(Options, Options)"/>);
    /// the near end's ways are low as a lone end's (low either way only where a pair with it stepped that way fits, <see cref="LowLands"/>), and so is the
    /// far end kept with it for its own structure's pair. The far end's own structure pays its pair price in that choice too
    /// (<see cref="WithNear"/>: its near end's ways, <paramref name="farNear"/>, as its own turn meets them, the cheapest with each
    /// far row as <see cref="Pair(Options, Options)"/> takes it), so the landing is met as both structures' pairs price it. Null
    /// where none fits, or a stair step the search bought (<paramref name="isStep"/>) lies between them.
    /// </summary>
    internal static SharedLanding? Share(List<Vector2> path, int from, int to, End far, End near, Func<Vector2, float> ground, float cap,
        Func<Vector2, Vector2, bool>? isStep, float width, Func<Vector2, float> earth, RoadRules rules, (RoadCrossing far, RoadCrossing near, WorldGenerator world)? sites = null,
        Func<Options>? farNear = null)
    {
        // The far end's structure's near end's ways, read once where a far row is priced.
        Options? farNearWays = null;
        float FarPair(End f, bool low)
        {
            if (farNear == null) return 0f;
            farNearWays ??= farNear();
            return WithNear(farNearWays.Value, f, low);
        }
        if (!far.IsStructure || !near.IsStructure || to < from) return null;
        if (Vector2.Distance(far.Edge, near.Edge) >= OwnGround(far) + OwnGround(near)) return null;
        for (int i = from + 1; i <= to; i++)
            if (isStep?.Invoke(path[i - 1], path[i]) ?? false) return null;
        // Each end low or not, either way, over the ground between them, where the road arrives (Low), and its rows (Ways).
        float between = 0.5f * (ground(far.Edge - far.Up * PadLength) + ground(near.Edge - near.Up * PadLength));
        (List<int> rows, bool low, bool lowUp) Offered(End natural)
        {
            var (low, look, lowUp, lookUp) = Looks(natural, between, between, ground);
            // Held to the one cap, as an end met alone is (AtSite).
            var rows = Enumerable.Range(0, Mathf.Min(natural.Steps, rules.MostEndSteps) + 1).ToList();
            foreach (var (end, _) in Ways(natural, ground, low, look, lowUp, lookUp))
                if (end.StepCount <= rules.MostEndSteps && !rows.Contains(end.Steps)) rows.Add(end.Steps);
            return (rows, low, lowUp);
        }
        var (farRows, lowFar, lowUpFar) = Offered(far);
        var (nearRows, lowNear, lowUpNear) = Offered(near);
        // Each end's row: a row of steps, up or down, met by the one deck flight route as an end met alone is (WayOf: priced in
        // the search, laid at commit), where the crossings are known (sites); null where it is refused.
        var rowEnds = new Dictionary<(bool, int), End?>();
        End? Row(bool isFar, int r)
        {
            End natural = isFar ? far : near;
            if (r == 0 || sites is not var (farCrossing, nearCrossing, world)) return new End(natural.Edge, natural.Up, natural.Height, r);
            if (rowEnds.TryGetValue((isFar, r), out End? had)) return had;
            RoadCrossing c = isFar ? farCrossing : nearCrossing;
            using IDisposable? own = t_endSite == null ? EndSite(c, world) : null;
            DeckFlight? flight = WayOf(t_endSite!, natural, r, c, ground, MostSteps(c, world), rules);
            End? end = flight == null ? null : new End(natural.Edge, natural.Up, natural.Height, 0, flight: flight);
            rowEnds[(isFar, r)] = end;
            return end;
        }
        // Whether the two ends' rows can share a landing at all, before it is landed.
        bool Faces(End f, End m)
        {
            float height = LandingHeight(f.MeetHeight, m.MeetHeight);
            if (!SharesLanding(f.MeetHeight, m.MeetHeight) || height < RoadWater.DryFloor - StairLayout.StairFitsFrom) return false;
            Vector2 across = m.Meet - f.Meet;
            float length = across.magnitude;
            if (length < SharedLandingLength) return false;
            Vector2 dir = across * (1f / length);
            return Vector2.Dot(dir, -f.Up) >= 0.5f && Vector2.Dot(-dir, -m.Up) >= 0.5f;
        }
        // Each pair landed once (null: it does not fit), whatever it is priced at: the price past its stairs, and what it raises.
        var landed = new Dictionary<(int, int), (float rest, bool overWater, List<(RoadSpatialGrid.RoadPoint at, float to)> others)?>();
        (float rest, bool overWater, List<(RoadSpatialGrid.RoadPoint at, float to)> others)? Fits(End f, End m)
        {
            if (landed.TryGetValue((f.WaySteps, m.WaySteps), out var known)) return known;
            // Either end's steps on a stored road (StepsOnARoad), as for an end met alone.
            if (StepsOnARoad(f) || StepsOnARoad(m)) { landed[(f.WaySteps, m.WaySteps)] = null; return null; }
            float height = LandingHeight(f.MeetHeight, m.MeetHeight);
            Vector2 across = m.Meet - f.Meet;
            float length = across.magnitude;
            var points = new List<Vector2> { f.Meet };
            for (float d = 1f; d < length; d += 1f) points.Add(Vector2.Lerp(f.Meet, m.Meet, d / length));
            points.Add(m.Meet);
            var removed = new List<Vector2> { f.Joint, f.Meet, m.Meet, m.Joint };
            // The steps of the run the bank takes that the end does not lay (none where they climb, as Lands).
            foreach (var (e, whole) in new[] { (f, far), (m, near) })
                for (int k = e.Climbs ? whole.Steps : Math.Max(e.WaySteps, 0); k < whole.Steps; k++)
                    removed.Add(StepCentre(whole.Edge, whole.Up, k));
            var heights = points.Select(ground).ToList();
            bool overWater = false;
            float[]? raised = RoadStairRuns.Land(points, heights, removed, f.Meet, height, (x, z) => ground(new Vector2(x, z)), earth, cap, out var others, rules, landedAcross: true, bothEnds: true);
            if (raised == null)
            {
                overWater = true;
                raised = RoadStairRuns.Land(points, heights, removed, f.Meet, height, (x, z) => ground(new Vector2(x, z)), earth, cap, out others, rules, overWater: true, landedAcross: true, bothEnds: true);
            }
            (float rest, bool overWater, List<(RoadSpatialGrid.RoadPoint at, float to)> others)? fit = null;
            // Both ends' steps' cut: each step's against the cap, as of an end met alone (Lands), and a trench over the one
            // line a walker takes from deck to deck (a part of it alone may be too short to be one).
            if (raised != null && WithinCapAcross(points, heights, raised, points.Count, f, m, width, earth, cap, height, height)
                && StepsCutFits(f, points, raised, earth, rules, m) == null && FlushEarthFits(f, points, raised, width, rules, m, heights, ground) == null)
                fit = (Price(0, Earthwork(points, heights, raised), FloatBits.Abs(f.MeetHeight - m.MeetHeight), false, 0f), overWater, others!);
            landed[(f.WaySteps, m.WaySteps)] = fit;
            return fit;
        }
        // What an end's steps cost, low either way as a lone end's are (AtSite's LowFor).
        static float Stairs(End e, bool low, bool lowUp) => StairPrice(Math.Abs(e.WaySteps), e.WaySteps == 0 ? low || lowUp : e.WaySteps < 0 ? lowUp : low);
        // Of each kind of way the near end is met by, the cheapest pair landed (ties to the earlier), its far end with it.
        SharedLanding? Cheapest(bool downFar, bool upFar, bool downNear, bool upNear)
        {
            var nearWith = new Met?[Options.Kinds];
            var farWith = new Met?[Options.Kinds];
            var order = new[] { int.MaxValue, int.MaxValue, int.MaxValue };
            var bestPrice = new[] { float.MaxValue, float.MaxValue, float.MaxValue };
            int n = 0;
            foreach (int rf in farRows)
                foreach (int rn in nearRows)
                {
                    n++;
                    if (Row(true, rf) is not End f) continue;
                    if (Row(false, rn) is not End m) continue;
                    int kind = Options.KindOf(m);
                    if (!Faces(f, m)) continue;
                    float stairs = Stairs(f, downFar, upFar) + Stairs(m, downNear, upNear) + FarPair(f, downFar || upFar);
                    if (stairs + Price(0, 0f, FloatBits.Abs(f.MeetHeight - m.MeetHeight), false, 0f) >= bestPrice[kind]) continue;
                    if (Fits(f, m) is not var (rest, overWater, others)) continue;
                    float price = stairs + rest;
                    if (price >= bestPrice[kind]) continue;
                    bestPrice[kind] = price;
                    order[kind] = n;
                    var none = new List<(RoadSpatialGrid.RoadPoint at, float to)>();
                    farWith[kind] = new Met(f, new List<Vector2> { f.Meet, m.Meet }, from, none, overWater, false, false, price, Shared: true) { Landing = LandingHeight(f.MeetHeight, m.MeetHeight) };
                    nearWith[kind] = new Met(m, new List<Vector2> { m.Meet, f.Meet }, to, others, overWater, false, false, price, Shared: true) { Landing = LandingHeight(f.MeetHeight, m.MeetHeight) };
                }
            if (nearWith.All(w => w is null)) return null;
            return new SharedLanding(new Options(nearWith[0], order[0], nearWith[1], order[1], nearWith[Options.UpKind], order[Options.UpKind], downNear || upNear),
                farWith, downFar || upFar);
        }
        // Whether a pair with that end stepped its low way (up, or down) fits.
        bool StepLands(bool isFar, bool up)
        {
            foreach (int rf in farRows)
                foreach (int rn in nearRows)
                {
                    int r = isFar ? rf : rn;
                    if (up ? r >= 0 : r <= 0) continue;
                    if (Row(true, rf) is not End f) continue;
                    if (Row(false, rn) is not End m) continue;
                    if (Faces(f, m) && Fits(f, m) != null) return true;
                }
            return false;
        }
        // Each end low its way only where a step that way lands (LowLands, the one rule a lone end reads too).
        var shared = Cheapest(lowFar, lowUpFar, lowNear, lowUpNear);
        bool farLands = LowLands(lowFar, lowUpFar, up => StepLands(isFar: true, up)), nearLands = LowLands(lowNear, lowUpNear, up => StepLands(isFar: false, up));
        bool downFar = lowFar && farLands, upFar = lowUpFar && farLands, downNear = lowNear && nearLands, upNear = lowUpNear && nearLands;
        return downFar == lowFar && upFar == lowUpFar && downNear == lowNear && upNear == lowUpNear ? shared : Cheapest(downFar, upFar, downNear, upNear);
    }

    /// <summary>A landing two facing ends share (<see cref="Share"/>): the near end's ways on it (<see cref="Near"/>, each kind's
    /// cheapest pair landed, priced as the whole pair), and the previous structure's far end landed with each; whether that far
    /// end is low (<see cref="FarLow"/>), for its own structure's pair.</summary>
    internal sealed class SharedLanding
    {
        public readonly Options Near;
        private readonly Met?[] m_farWith;
        public readonly bool FarLow;
        public SharedLanding(Options near, Met?[] farWith, bool farLow) { Near = near; m_farWith = farWith; FarLow = farLow; }
        /// <summary>The far end landed with the near end's way <paramref name="near"/>.</summary>
        public Met FarWith(Met near) => m_farWith[Options.KindOf(near.End)]!.Value;
    }

    /// <summary>
    /// The ways an end whose stairs the bank takes as <paramref name="natural"/> can be met, each with whether the road
    /// leaves it from its landing pad at any heading (<see cref="PadLength"/>) rather than along its line, in order: the
    /// whole run's foot along the line, then from its pad; the foot of each row up the flight, along the line, then from
    /// its pad; at a <paramref name="low"/> end (<see cref="Low"/>), each row past the whole run up to
    /// <see cref="LowSteps"/>, the road cut down to its foot, along the line, then from its pad; and the deck's edge, no
    /// stairs, along its line, then from its pad. An end the bank takes at grade (no stairs) in reach of the road
    /// (<paramref name="look"/>, <see cref="InReach"/>) may also be met by one step up for looks where the deck stands on
    /// its ground (sunk in it by less than half a rise): the road cut down a rise to the step's foot, along the line, then
    /// from its pad; the deck then stands a rise over the road, within a rise and a half (1.5 m, the band one step meets,
    /// <see cref="Decide"/>) of the road arriving. A road come from the side meets every one of them from its pad, so a
    /// landing lies between the end and the road (<see cref="PadTurn"/>), never the road's middle at the deck's edge or the
    /// bottom step. Each is priced (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>); the order only breaks ties.
    /// </summary>
    internal static IEnumerable<(End end, bool pad)> Ways(End natural, Func<Vector2, float> ground, bool low = false, bool look = false,
        bool lowUp = false, bool lookUp = false)
    {
        var list = new List<(End end, bool pad)>();
        FillWays(list, natural, ground, low, look, lowUp, lookUp);
        return list;
    }

    private static void FillWays(List<(End end, bool pad)> dst, End natural, Func<Vector2, float> ground, bool low, bool look,
        bool lowUp, bool lookUp)
    {
        dst.Add((natural, false));
        dst.Add((natural, true));
        for (int row = natural.Steps - 1; row >= 1; row--)
        {
            var landed = new End(natural.Edge, natural.Up, natural.Height, row);
            dst.Add((landed, false));
            dst.Add((landed, true));
        }
        RowsPast(dst, natural, ground, climb: false, low, look);
        if (natural.Steps != 0)
        {
            var edge = new End(natural.Edge, natural.Up, natural.Height, 0);
            dst.Add((edge, false));
            dst.Add((edge, true));
        }
        // Steps up (the mirror): at a deck sunk under the road (lowUp, Low with
        // climb) the rows up off its edge to LowSteps, and at an end the bank takes at grade in reach of the road over it (lookUp)
        // one step up off it for looks.
        RowsPast(dst, natural, ground, climb: true, lowUp, lookUp);
    }

    /// <summary>
    /// The rows past an end's look one way, down past its whole run's foot or (<paramref name="climb"/>) up off its edge, each
    /// along the line, then from its pad; none where they are not offered (<see cref="RowsOffered"/>). The look's own
    /// (<see cref="Ways"/>; <paramref name="most"/> null): at an end <paramref name="low"/> that way those up to
    /// <see cref="LowSteps"/>, and at an end the bank takes at grade one for looks (<paramref name="look"/>). With a
    /// <paramref name="most"/> (<see cref="Flex"/>), those past the look's own up to it. The one loop of both, down and up.
    /// </summary>
    private static void RowsPast(List<(End end, bool pad)> dst, End natural, Func<Vector2, float> ground, bool climb, bool low, bool look, int? most = null)
    {
        int run = climb ? 0 : natural.Steps;
        int looks = Mathf.Max(run, low ? LowSteps : look && natural.Steps == 0 ? 1 : 0);
        int first = most == null ? run + 1 : looks + 1, last = most ?? looks;
        if (first > last || !RowsOffered(natural, ground, climb)) return;
        for (int row = first; row <= last; row++)
        {
            var end = new End(natural.Edge, natural.Up, natural.Height, climb ? -row : row);
            dst.Add((end, false));
            dst.Add((end, true));
        }
    }

    /// <summary>Whether rows past an end's look are offered one way (<see cref="Ways"/>, <see cref="Flex"/>), and so whether it
    /// may be low that way or take a step for looks (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>,
    /// <see cref="Pair"/>): down, only where its whole run's foot stands on the ground or is sunk in it by less than half a rise
    /// (StairLayout.StairFitsFrom, as the run's own foot lands; the next row's ground is cut down under the road,
    /// End.UnderTheJoint, the run's own steps stand as the bank takes them); up (<paramref name="climb"/>, the mirror), only
    /// where its edge (the foot of steps up off it) stands under the ground, or over it by less than half a rise. One reader both ways,
    /// the direction a parameter: the ground at the one point the rows start from, their joint (<see cref="RowsFoot"/>), never the
    /// bank over the apron (<see cref="Bank"/>, how high the bank stands, the low test's): a step up never starts over a bed or a
    /// dip at the edge the bank rises past, as a row down never starts from a foot buried in the bank.</summary>
    private static bool RowsOffered(End natural, Func<Vector2, float> ground, bool climb)
    {
        if (climb && natural.Climbs) return false;
        var (joint, height) = RowsFoot(natural, climb);
        float off = ground(joint) - height;
        return (climb ? -off : off) <= StairLayout.StairFitsFrom;
    }

    /// <summary>The joint the rows past an end's look start from, and its walking height: down, its whole run's foot
    /// (<see cref="End.Meet"/>, <see cref="End.MeetHeight"/>); up (<paramref name="climb"/>), its edge at the deck's height, the foot
    /// of steps up off it.</summary>
    private static (Vector2 joint, float height) RowsFoot(End natural, bool climb) =>
        climb ? (natural.Edge, natural.Height) : (natural.Meet, natural.MeetHeight);

    /// <summary>
    /// The ways an end is met by when none of its look's (<see cref="Ways"/>) fits: steps are a look, not a rule, so the
    /// rows past those up to <paramref name="most"/> (<see cref="MostSteps"/>), each with the road cut down to its foot
    /// where the run's foot stands on the ground (<see cref="RowsOffered"/>), along the line, then from its pad: the same rows a
    /// low end or its one step up onto the deck for looks takes (<see cref="Ways"/>), further down (<see cref="RowsPast"/>). The other way round
    /// needs no flex: a stepped end is always met flush too where that fits (its deck's edge, <see cref="Ways"/>), and a raised
    /// viaduct is lowered where no way of an end fits (<see cref="MeetEnds"/>).
    /// Steps up (the mirror): the end is then also tried by the rows up from its
    /// edge past those <see cref="Ways"/> took, to the same <paramref name="most"/>, where rows up are offered
    /// (<see cref="RowsOffered"/>), the road at each row's top, along the line, then from its pad.
    /// </summary>
    internal static IEnumerable<(End end, bool pad)> Flex(End natural, Func<Vector2, float> ground, bool low, bool look, int most,
        bool lowUp = false, bool lookUp = false)
    {
        var list = new List<(End end, bool pad)>();
        FillFlex(list, natural, ground, low, look, most, lowUp, lookUp);
        return list;
    }

    private static void FillFlex(List<(End end, bool pad)> dst, End natural, Func<Vector2, float> ground, bool low, bool look, int most,
        bool lowUp, bool lookUp)
    {
        RowsPast(dst, natural, ground, climb: false, low, look, most);
        RowsPast(dst, natural, ground, climb: true, lowUp, lookUp, most);
    }

    /// <summary>The most steps an end of <paramref name="crossing"/> may be met by: the one cap of every kit (<see cref="MostEndSteps"/>).</summary>
    internal static int MostSteps(RoadCrossing crossing, WorldGenerator world) => MostEndSteps;

    /// <summary>The most steps an end of any structure is met by, up or down (RoadConstants.EndStepsMost, the one cap for every kit), as set: settable for tests only.</summary>
    internal static int MostEndSteps => RoadRules.Ambient.MostEndSteps;

    /// <summary>The most end stairs' rise (<see cref="MostEndSteps"/> rises).</summary>
    internal static float MostEndRise => MostEndSteps * StairLayout.PieceRise;

    /// <summary>How far the landing an end opens onto runs out from its foot, on its line: about a road's width, the
    /// road's own clearance. Past it, the road brought to the end from its pad (<see cref="Approach"/>) may leave at any
    /// heading, square to the line or at an angle.</summary>
    public const float PadLength = 4f;

    /// <summary>How far out from an end's foot (the bottom step, or the deck's edge where it has none), on its line, the
    /// road brought to it from its landing pad turns (<see cref="Approach"/>): a road's width, so the road's centreline
    /// across the pad passes this far beyond the foot and its edge a half-width beyond it, a landing showing between the
    /// end and a road met from the side.</summary>
    public const float PadTurn = 4f;

    /// <summary>The nearest the road's centreline comes to an end's foot as it leaves the landing pad from its turn
    /// (<see cref="Approach"/>): its edge a metre beyond the foot, at any heading, even back along the bank past the end.</summary>
    public const float PadLeave = 3f;

    /// <summary>
    /// The road from <paramref name="end"/>'s foot outward as it is brought to it, or null where it cannot be: from
    /// <paramref name="path"/>'s point <paramref name="at"/> outward (<paramref name="step"/>, no further than
    /// <paramref name="bound"/>: where the next crossing's near way joins the road, its bank, or the road's end) every point
    /// up to the first one clear of the end is dropped, and the road runs from there to the foot. Along the line (<paramref name="pad"/>
    /// false), clear is half an apron past the apron: the road turns onto the line there, then runs down it over the apron;
    /// the points, foot first, are the foot, the apron's middle and far end, the turn where the clear point is off the
    /// line, and that point (<c>k</c>, its index). From the end's landing pad (<paramref name="pad"/>), clear is a pad's
    /// length from the turn, in front of the foot or well to its side (a road along a bank slanting past the end): the road turns on the pad <see cref="PadTurn"/> out from the foot and
    /// leaves it at any heading, its centreline never nearer the foot than <see cref="PadLeave"/>, so a landing lies
    /// between the foot and the road's edge; the points are the foot, the turn and that point. Where no point is clear, the last one is taken where it stands as far out
    /// (an apron, or the pad), the way laid up to it; or, where it is the bank of a crossing that is road
    /// (<paramref name="roadAtBound"/>: a waded or raised ford the road runs on over), wherever it stands out past the
    /// foot. A stair step the search bought (<paramref name="isStep"/>) is never cut: where one starts first, the road runs
    /// from the foot to its start (<c>stair</c>), which must stand out past the foot (along the line, within a turn of it),
    /// and the staircase is laid from there (a short stretch between the two is one level landing, or the road is refused,
    /// RoadNetworkGenerator.PlanPieces). Null where the road cannot be brought to the foot so: it ends, or the next
    /// structure stands, too near, a ford or a staircase starts under the flight, or a staircase off the line.
    /// </summary>
    /// <summary>An inline 2..5 point approach polyline returned by <see cref="TryApproach"/> without heap allocation.</summary>
    internal readonly struct ApproachWay
    {
        public readonly Vector2 P0, P1, P2, P3, P4;
        public readonly int Count;

        public ApproachWay(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, int count)
        {
            P0 = p0; P1 = p1; P2 = p2; P3 = p3; P4 = p4; Count = count;
        }

        public Vector2 this[int i] => i switch
        {
            0 => P0,
            1 => P1,
            2 => P2,
            3 => P3,
            4 => P4,
            _ => throw new ArgumentOutOfRangeException(nameof(i)),
        };

        public float Length()
        {
            float d = 0f;
            for (int i = 1; i < Count; i++) d += Vector2.Distance(this[i - 1], this[i]);
            return d;
        }

        public List<Vector2> ToList()
        {
            var list = new List<Vector2>(Count);
            for (int i = 0; i < Count; i++) list.Add(this[i]);
            return list;
        }
    }

    internal static (List<Vector2> way, int k, bool stair, bool clear)? Approach(List<Vector2> path, End end, int at, int step, int bound, bool roadAtBound,
        bool pad, Func<Vector2, Vector2, bool>? isStep) =>
        TryApproach(path, end, at, step, bound, roadAtBound, pad, isStep, out ApproachWay way, out int k, out bool stair, out bool clear)
            ? (way.ToList(), k, stair, clear)
            : null;

    private static bool TryApproach(List<Vector2> path, End end, int at, int step, int bound, bool roadAtBound,
        bool pad, Func<Vector2, Vector2, bool>? isStep, out ApproachWay way, out int k, out bool stair, out bool clear)
    {
        Vector2 outward = -end.RoadUp, across = new(-outward.y, outward.x);
        float Out(Vector2 p) => Vector2.Dot(p - end.Meet, outward);
        float Across(Vector2 p) => FloatBits.Abs(Vector2.Dot(p - end.Meet, across));
        Vector2 padTurn = end.Meet + outward * PadTurn;
        float further = ApronLength * 1.5f;
        // Off the pad: a road's length from its turn, in front of the foot or else well to its side (a road along a bank
        // slanting past the end), the road from the turn to it nowhere nearer the foot than PadLeave.
        bool OffThePad(Vector2 p)
        {
            Vector2 d = p - padTurn;
            float t = Mathf.Clamp01(Vector2.Dot(end.Meet - padTurn, d) / Mathf.Max(d.sqrMagnitude, 1e-6f));
            return (Out(p) >= -1f || Across(p) >= 1.5f * PadLength) && d.magnitude >= PadLength && Vector2.Distance(padTurn + d * t, end.Meet) >= PadLeave - 1e-3f;
        }
        bool Clear(Vector2 p) => pad ? OffThePad(p) : Out(p) >= further + 1f;
        k = at;
        clear = false;
        stair = false;
        for (int i = at; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
        {
            if (i != at && (isStep?.Invoke(path[i - step], path[i]) ?? false)) { stair = true; break; }
            k = i;
            if (Clear(path[i])) { clear = true; break; }
        }
        float reach = Out(path[k]), room = pad ? PadLength : ApronLength - 0.5f;
        if ((reach <= 0.25f && !(pad && clear)) || (pad && !clear && reach < PadTurn - 1e-3f) || (stair ? !pad && Across(path[k]) > reach : !clear && !(roadAtBound && k == bound) && reach < room))
        {
            // Log only (the [ENDS] line): which clause, and what stopped the walk out (a bought stair step, the bound).
            if (RoadNetworkGenerator.RoadsLog)
                t_approachWhy = (reach <= 0.25f && !(pad && clear) ? "behind the foot" : pad && !clear && reach < PadTurn - 1e-3f ? "short of the pad turn" : stair ? "stair off the line" : "short of the apron")
                    + (stair ? " at a stair step" : clear ? "" : " at the bound");
            way = default;
            return false;
        }
        Vector2 p0 = end.Meet, p1 = default, p2 = default, p3 = default, p4 = default;
        int count = 1;
        void Push(Vector2 pt)
        {
            switch (count++)
            {
                case 1: p1 = pt; break;
                case 2: p2 = pt; break;
                case 3: p3 = pt; break;
                default: p4 = pt; break;
            }
        }
        if (pad)
        {
            if (Vector2.Distance(path[k], padTurn) > 0.5f) Push(padTurn);
        }
        else
        {
            for (float d = ApronLength * 0.5f; d <= ApronLength + 1e-3f; d += ApronLength * 0.5f)
                if (d < reach - 0.25f) Push(end.Meet + outward * d);
            if (clear && Across(path[k]) > 1f) Push(end.Meet + outward * further);
        }
        Push(path[k]);
        way = new ApproachWay(p0, p1, p2, p3, p4, count);
        return true;
    }

    /// <summary>
    /// Whether the road brought to <paramref name="end"/> (<paramref name="way"/>, then <paramref name="path"/> on from
    /// <paramref name="k"/>, -1 where a staircase starts there) lands on it: the road, every metre as far as its ease can
    /// reach, levelled at the foot over its last <see cref="ApronLength"/> as it comes and the ground the stairs not laid
    /// would stand on (those of <paramref name="natural"/> below the end's), and
    /// eased to the ground at the road grade, every height it changes dry
    /// (over water, <paramref name="overWater"/>: filled over ground under the road's floor), outside every location, and
    /// every other road on that ground raised to it (RoadStairRuns.Land). The other roads raised, and the earthwork the road
    /// takes (<paramref name="earthwork"/>: its height off the ground, every metre, in square metres of its profile); null
    /// where it does not, or where the road it lands, run on under the joining piece, is past <paramref name="cap"/> as every
    /// road's earthwork is measured, at its centre and both edges, <paramref name="width"/> wide over
    /// <paramref name="earth"/> (<see cref="WithinCapAcross"/>).
    /// </summary>
    private readonly struct OutpricedCheck
    {
        public readonly bool Active;
        private readonly int m_steps, m_order, m_heldOrder;
        private readonly float m_climb, m_detour, m_heldPrice;
        private readonly bool m_offLine, m_low;

        public OutpricedCheck(int steps, float climb, bool offLine, float detour, bool low, int order, float heldPrice, int heldOrder)
        {
            Active = true;
            m_steps = steps;
            m_climb = climb;
            m_offLine = offLine;
            m_detour = detour;
            m_low = low;
            m_order = order;
            m_heldPrice = heldPrice;
            m_heldOrder = heldOrder;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public bool IsOutpriced(float earthwork) =>
            !Takes(Price(m_steps, earthwork, m_climb, m_offLine, m_detour, m_low), m_order, m_heldPrice, m_heldOrder);
    }

    private static List<(RoadSpatialGrid.RoadPoint at, float to)>? Lands(List<Vector2> path, in ApproachWay way, int k, int step, End end, End natural,
        Func<Vector2, float> ground, float cap, bool overWater, float width, Func<Vector2, float> earth, out float earthwork,
        in OutpricedCheck outpriced, out bool priced, RoadRules rules, float? landingHeight, bool allowWaterRetry, out bool usedOverWater)
    {
        float height = landingHeight ?? end.MeetHeight;
        earthwork = 0f;
        priced = false;
        usedOverWater = overWater;
        t_landPastCap = false;
        t_landDepth = 0f;
        t_landByWater = false;
        // A way whose steps, down or up, lie on a stored road is refused (StepsOnARoad).
        if (StepsOnARoad(end)) return null;
        // The ease inline, not RoadGrade.EaseLength: one rounding of the whole sum, as on the game's Mono.
        float reach = LandReach(natural, cap);
        // The working lists are this thread's (LandScratch), cleared each call: nothing Lands returns or keeps holds them.
        LandScratch scratch = LandScratch.Mine();
        var points = scratch.Points; points.Clear(); points.Add(way[0]);
        void To(Vector2 b)
        {
            Vector2 a = points[points.Count - 1];
            float length = Vector2.Distance(a, b);
            for (float d = 1f; d < length; d += 1f) points.Add(Vector2.Lerp(a, b, d / length));
            points.Add(b);
        }
        for (int i = 1; i < way.Count; i++) To(way[i]);
        for (int i = k + step; k >= 0 && i >= 0 && i < path.Count && Vector2.Distance(points[points.Count - 1], end.Meet) <= reach; i += step) To(path[i]);
        var removed = scratch.Removed; removed.Clear();
        for (int s = end.Climbs ? natural.Steps : end.Up == natural.Up ? Math.Max(end.WaySteps, 0) : 0; s < natural.Steps; s++)
            removed.Add(StepCentre(natural.Edge, natural.Up, s));
        // The joining stretch under the deck or bottom step and its meeting point (RoadPitches.LandEnvelope lands the road from Meet).
        removed.Add(end.Joint);
        removed.Add(end.Meet);
        float along = 0f;
        int apron = 1;
        float landingLen = RoadPitches.StructureLanding(rules);
        for (int i = 1; i < points.Count && along <= landingLen + 1e-3f; i++)
        {
            along += Vector2.Distance(points[i - 1], points[i]);
            if (along <= landingLen + 1e-3f) apron = i + 1;
        }
        var heights = scratch.Heights; heights.Clear();
        for (int i = 0; i < points.Count; i++) heights.Add(ground(points[i]));
        t_landPastCap = false;
        t_landDepth = 0f;
        t_landByWater = false;
        Func<float, float, float> ground2D = scratch.GetGround2D(ground);
        float[] raisedBuf = scratch.EnsureRaised(points.Count);
        float[]? raised = RoadStairRuns.Land(points, heights, removed, end.Meet, height, ground2D, earth, cap, out var others, rules, overWater, landedAcross: true,
            raisedBuffer: raisedBuf, heightsIsGround: true);
        if (raised == null && !overWater && allowWaterRetry && RoadStairRuns.LastLandingByWater)
        {
            // Retry over water directly on the already-sampled points, heights, removed set, and LandEnvelope raised heights.
            usedOverWater = true;
            raised = RoadStairRuns.Land(points, heights, removed, end.Meet, height, ground2D, earth, cap, out others, rules, overWater: true, landedAcross: true,
                raisedBuffer: raisedBuf, heightsIsGround: true, reuseRaised: RoadStairRuns.LastEnvelopeReady);
        }
        if (raised == null)
        {
            t_landByWater = RoadStairRuns.LastLandingByWater;
            // Log only (the [ENDS] line): how far the ground under the levelled apron stands off the foot's height.
            for (int i = 0; i < apron && i < heights.Count; i++) t_landDepth = Mathf.Max(t_landDepth, FloatBits.Abs(heights[i] - height));
            return null;
        }
        // Its earthwork is known once it lands (a function of these heights alone): a way its price rules out
        // (<paramref name="outpriced"/>, the caller's choice) is not asked the rest, which could only refuse it.
        float work = outpriced.Active ? Earthwork(points, heights, raised) : 0f;
        if (outpriced.Active && outpriced.IsOutpriced(work))
        {
            WaysOutpriced++;
            priced = true;
            return null;
        }
        if (!WithinCapAcross(points, heights, raised, apron, end, null, width, earth, cap, height))
        {
            t_landPastCap = true;
            for (int i = 0; i < raised.Length && i < heights.Count; i++) t_landDepth = Mathf.Max(t_landDepth, FloatBits.Abs(raised[i] - heights[i]));
            return null;
        }
        // A way whose steps (a kit's or a flight's) walk into a trench is refused (StepsCutFits).
        if (StepsCutFits(end, points, raised, earth, rules) is not null)
        {
            t_landsStepCut++;
            return null;
        }
        // A flush way whose landing rides a ridge or trench is not offered (FlushEarthFits).
        if (FlushEarthFits(end, points, raised, width, rules, groundHeights: heights, ground: ground) is not null)
            return null;
        earthwork = outpriced.Active ? work : Earthwork(points, heights, raised);
        return others!;
    }

    /// <summary>Each thread's working lists for <see cref="Lands"/> (the road it lands, the ground it takes, the ground's heights) and
    /// <see cref="WithinCapAcross"/> (the road it measures and the points it judges), cleared at each call: the end rule asks them
    /// thousands of times an end, and a fresh set each time would be garbage the generation's threads wait on. Neither call holds them
    /// past its return (the heights a landing raises and the roads it raises are fresh), and neither is entered again from inside.</summary>
    /// <summary>A way the end rule's road is brought to (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>'s
    /// Cheapest), with the least it can cost.</summary>
    private readonly record struct Reached(int order, End end, bool pad, ApproachWay way, int k, bool stair, bool clear, float climb, float detour, float least);

    /// <summary>Each thread's lists of <see cref="Reached"/> ways, one per end rule running on it (the rule may be asked again
    /// from inside its own landing): the rule priced every way of every end a road's search met with a fresh list and a sorted
    /// copy, garbage the game's collector grows its heap for. A list is cleared as it is given back.</summary>
    private sealed class ReachedScratch : RoadNetworkGenerator.GenerationScratch
    {
        private readonly Stack<List<Reached>> m_free = new();
        internal override void Clear() => m_free.Clear();
        [ThreadStatic] private static ReachedScratch? t_mine;
        private static ReachedScratch Mine() => t_mine is { Released: false } mine ? mine : t_mine = new ReachedScratch();
        internal static List<Reached> Rent() { ReachedScratch mine = Mine(); return mine.m_free.Count > 0 ? mine.m_free.Pop() : new List<Reached>(); }
        internal static void Return(List<Reached> list) { list.Clear(); Mine().m_free.Push(list); }

        /// <summary>Least first, then the earlier offered (each way's order is its own: no two compare equal).</summary>
        internal static readonly Comparison<Reached> LeastFirst = (a, b) =>
        {
            int c = a.least.CompareTo(b.least);
            return c != 0 ? c : a.order.CompareTo(b.order);
        };
    }

    private sealed class OfferedScratch : RoadNetworkGenerator.GenerationScratch
    {
        private readonly Stack<List<(End end, bool pad)>> m_free = new();
        internal override void Clear() => m_free.Clear();
        [ThreadStatic] private static OfferedScratch? t_mine;
        private static OfferedScratch Mine() => t_mine is { Released: false } mine ? mine : t_mine = new OfferedScratch();
        internal static List<(End end, bool pad)> Rent() { OfferedScratch mine = Mine(); return mine.m_free.Count > 0 ? mine.m_free.Pop() : new List<(End, bool)>(); }
        internal static void Return(List<(End end, bool pad)> list) { list.Clear(); Mine().m_free.Push(list); }
    }

    private sealed class WalkedScratch : RoadNetworkGenerator.GenerationScratch
    {
        private readonly Stack<float[]> m_free = new();
        internal override void Clear() => m_free.Clear();
        [ThreadStatic] private static WalkedScratch? t_mine;
        private static WalkedScratch Mine() => t_mine is { Released: false } mine ? mine : t_mine = new WalkedScratch();
        internal static float[] Rent(int count)
        {
            WalkedScratch mine = Mine();
            if (mine.m_free.Count > 0)
            {
                float[] arr = mine.m_free.Pop();
                if (arr.Length >= count) return arr;
            }
            return new float[Math.Max(count, 32)];
        }
        internal static void Return(float[] arr) => Mine().m_free.Push(arr);
    }

    private sealed class LandScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly List<Vector2> Points = new(), Removed = new(), Road = new(), JointStretch = new(4), CutRoad = new();
        public readonly List<float> Heights = new(), At = new(), CutHeights = new();
        public readonly HashSet<Vector2> CutSet = new();
        public bool[] MeasuredMask = new bool[64];
        public float[] ValleyHeights = new float[64];
        public float[] Raised = new float[64];
        private Func<Vector2, float>? m_lastGround;
        private Func<float, float, float>? m_lastGround2D;
        public readonly List<RoadSpatialGrid.PlannedPath> FlushPlans = new(1);
        public readonly List<RoadCrossing> FlushCrossings = new(1);
        internal static readonly List<RoadPointDebugInfo> EmptyDebug = new(0);
        internal Func<float, float, float> GetGround2D(Func<Vector2, float> ground)
        {
            if (!ReferenceEquals(m_lastGround, ground))
            {
                m_lastGround = ground;
                m_lastGround2D = (x, z) => ground(new Vector2(x, z));
            }
            return m_lastGround2D!;
        }
        internal float[] EnsureRaised(int count)
        {
            if (Raised.Length < count)
                Array.Resize(ref Raised, Math.Max(count, 2 * Raised.Length));
            return Raised;
        }
        internal bool[] EnsureMeasured(int count)
        {
            if (MeasuredMask.Length < count)
                Array.Resize(ref MeasuredMask, Math.Max(count, 2 * MeasuredMask.Length));
            return MeasuredMask;
        }
        internal float[] EnsureValleyHeights(int count)
        {
            if (ValleyHeights.Length < count)
                Array.Resize(ref ValleyHeights, Math.Max(count, 2 * ValleyHeights.Length));
            return ValleyHeights;
        }
        internal override void Clear() { Points.Clear(); Removed.Clear(); Road.Clear(); JointStretch.Clear(); CutRoad.Clear(); Heights.Clear(); At.Clear(); CutHeights.Clear(); CutSet.Clear(); FlushPlans.Clear(); FlushCrossings.Clear(); m_lastGround = null; m_lastGround2D = null; }
        [ThreadStatic] private static LandScratch? t_mine;
        internal static LandScratch Mine() => t_mine is { Released: false } mine ? mine : t_mine = new LandScratch();
    }

    /// <summary>Whether the last <see cref="Lands"/> on this thread that failed failed where landing over water could pass it
    /// (RoadStairRuns.LastLandingByWater); a way past the cap across, or refused for anything else, lands the same heights over
    /// water and fails the same way.</summary>
    [ThreadStatic] private static bool t_landByWater;

    /// <summary>
    /// Whether the road a way lands (<paramref name="points"/>, from the ground at <paramref name="heights"/> to
    /// <paramref name="raised"/>, foot first) is within <paramref name="cap"/> as every road's earthwork is measured
    /// (RoadNetworkGenerator.EarthworkAcross, the one measurement: at its centre and both edges, half its
    /// <paramref name="width"/> to each side, over <paramref name="earth"/>, the ground before roads): the stretch run on
    /// under the joining piece at the meeting height (<see cref="End.Joint"/>, of <paramref name="first"/>, and of
    /// <paramref name="last"/> at the far end of a shared landing), the first <paramref name="levelled"/> points (the apron
    /// levelled at the meeting height, every one stored so), and every other point the landing changes. The landing leaves
    /// its own road's earthwork to this (RoadStairRuns.Land, landedAcross) and measures the roads it raises the same way; the
    /// road is stored so and refused as finished past the cap (RoadNetworkGenerator.EarthworkRefusal), so a way past it does
    /// not fit and another is tried.
    /// </summary>
    private static bool WithinCapAcross(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, IReadOnlyList<float> raised, int levelled,
        End first, End? last, float width, Func<Vector2, float> earth, float cap, float? firstLanding = null, float? lastLanding = null)
    {
        // No cap (RoadRules.EarthworkLimit: infinity without one): no height is past it (PastTerrainLimit), so none is measured.
        if (float.IsPositiveInfinity(cap)) return true;
        LandScratch scratch = LandScratch.Mine();
        var road = scratch.Road; road.Clear();
        var at = scratch.At; at.Clear();
        bool[] mask = scratch.EnsureMeasured(points.Count + 16);
        int roadIdx = 0;
        void Joint(End e, bool into, float? landing)
        {
            if (e.Overlap <= 0.5f) return;
            // The joint to the meeting point (into: the other way), every metre, the meeting point itself apart.
            var stretch = scratch.JointStretch; stretch.Clear();
            for (float d = e.Overlap; d > 0.5f; d -= 1f) stretch.Add(e.Meet + e.RoadUp * d);
            if (into) stretch.Reverse();
            float jointHeight = landing ?? e.MeetHeight;
            for (int j = 0; j < stretch.Count; j++)
            {
                if (roadIdx >= mask.Length) mask = scratch.EnsureMeasured(roadIdx + 16);
                road.Add(stretch[j]);
                at.Add(jointHeight);
                mask[roadIdx++] = true;
            }
        }
        Joint(first, false, firstLanding);
        // Most landings asked are past the cap, most often where the road stands furthest off its ground: that point is
        // measured first (EarthworkAcross' askFirst), so a landing past the cap there is refused without measuring the rest.
        int deepest = -1;
        float deepestOff = -1f;
        for (int i = 0; i < points.Count; i++)
        {
            if (roadIdx >= mask.Length) mask = scratch.EnsureMeasured(roadIdx + 16);
            Vector2 pt = points[i];
            road.Add(pt);
            at.Add(raised[i]);
            float off = FloatBits.Abs(raised[i] - heights[i]);
            bool ownMeasured = i < levelled || off >= 0.001f;
            bool isMeasured = ownMeasured || (i > 0 && pt == points[i - 1] && mask[roadIdx - 1]);
            mask[roadIdx] = isMeasured;
            if (ownMeasured && off > deepestOff) { deepestOff = off; deepest = roadIdx; }
            roadIdx++;
        }
        if (last is End l) Joint(l, true, lastLanding);
        // Only the measured points are judged (the rest are not measured at all), and the first past the cap decides it.
        return RoadNetworkGenerator.WithinEarthworkCap(road, at, width, earth, cap, mask, WholeCapInOrder ? -1 : deepest);
    }


    /// <summary>Why <see cref="StepsCutFits"/> refuses a way: its steps cut into a trench.</summary>
    internal const string StepsCutTrench = "its steps cut into a trench";

    /// <summary>Ways <see cref="StepsCutFits"/> refused, at the search and the build (the network's summary; what is asked again
    /// from what the ends remember is not counted again).</summary>
    internal static int StepsCutTrenchRefused;

    /// <summary>Ways refused because a step of theirs lies on a stored road (<see cref="StepsOnARoad"/>), at the search and the
    /// build (the network's summary).</summary>
    internal static int StepsOnARoadRefused;

    /// <summary>
    /// Whether a stored road crosses the steps of <paramref name="end"/>, down or up (an end
    /// way whose step run crosses a stored road is refused, reject, never protect): within the run (from the deck's edge out to
    /// the steps' foot or top, <see cref="End.Meet"/>), a stored road's points stand beyond the stairs' width
    /// (BridgeLayout.EndStairsWidth) on both sides of their line, so the road runs across them. A road along the end's line (the
    /// one that meets it, levelled under its stairs, or one that ends at its landing) or beside the stairs does not cross them; a
    /// road on the landing is the landing's (RoadStairRuns.RaiseOnTheGround). Read through RoadSpatialGrid.RoadsRead (as RoadsOnGround, the
    /// reader the end's landing reads the stored roads by), recording an answer only where a road crosses the steps, so a crossing's gates kept for the generation are judged again where a
    /// road there changes (StructureEnds.CrossingGates.Unchanged). No steps, or a flight (a staircase's own rules): false.
    /// </summary>
    internal static bool StepsOnARoad(End end)
    {
        if (end.Flight is { Short: 0 } || end.WaySteps == 0) return false;
        float run = end.Flight != null ? Vector2.Dot(end.Meet - end.Edge, -end.Up) : end.StepCount * StairLayout.PieceRun, half = BridgeLayout.EndStairsWidth * 0.5f;
        Vector2 outward = -end.Up;
        Vector2 centre = end.Edge + outward * (run * 0.5f);
        // Only the band a road across them must have points in: the run, and a walked piece's reach of a road's centreline
        // (RoadStairRuns.OnRoad) past the stairs' width either side (a road's points are never further apart than that).
        float reach = Mathf.Sqrt(run * run * 0.25f + (half + RoadStairRuns.OnRoad) * (half + RoadStairRuns.OnRoad));
        // The stored roads are read only as far as they cross the steps (RoadSpatialGrid.RoadsCrossSteps): a road near them that does
        // not is no change to a verdict kept on them.
        if (!RoadSpatialGrid.RoadsCrossSteps(centre, reach, end.Edge, outward, run, half)) return false;
        System.Threading.Interlocked.Increment(ref StepsOnARoadRefused);
        return true;
    }

    /// <summary>
    /// Whether a way of steps, a kit's end stairs or a short end's flight (ShortFlight), down or up, walks no trench (the cut
    /// under end steps is judged in both directions like any earthwork, by one owner for an end's steps: one trench check for
    /// every end kind, with <see cref="FlushEarthFits"/> the flush way's, so a trenched end is refused up front and the search
    /// takes another crossing): RoadRidges
    /// (RoadRidges.Find, the biome's own values where it has them) judges a trench running through its steps where the ground
    /// stands over their walk: the walk from the deck's edge out the way's steps (<see cref="End.WaySteps"/>, straight off the
    /// edge as the flight walks them), or the ground under it where that is lower, then the road the end lands
    /// (<paramref name="points"/> at <paramref name="raised"/>, foot first); on a landing two ends share (<see cref="Share"/>:
    /// <paramref name="last"/>, the end its points end at) on up the other's, one line for the pair, as a stretch of it too short
    /// to be a trench alone may be part of one. The flight's cut against the cap is its own, a staircase's (Laid). Null where
    /// it fits, or with no flight, else why not.
    /// </summary>
    internal static string? StepsCutFits(End end, IReadOnlyList<Vector2> points, IReadOnlyList<float> raised, Func<Vector2, float> earth,
        RoadRules rules, End? last = null)
    {
        static int Walked(End e) => e.WaySteps;
        if (Walked(end) == 0 && !(last is End l0 && Walked(l0) != 0)) return null;
        // The trench: the steps' walk, every metre, where the ground stands over it. Not the cutter's rows: it cuts every row near
        // either end 0.15 m under its walk whatever covers it (its guard), so a step no ground covers would be a cut one.
        LandScratch scratch = LandScratch.Mine();
        var road = scratch.CutRoad; road.Clear();
        var heights = scratch.CutHeights; heights.Clear();
        var cut = scratch.CutSet; cut.Clear();
        void Steps(End e, bool into)
        {
            int walked = Walked(e);
            if (walked == 0) return;
            bool climbs = walked < 0;
            Vector2 across = new(-e.Up.y, e.Up.x);
            float run = Math.Abs(walked) * StairLayout.PieceRun, half = BridgeLayout.EndStairsWidth * 0.5f;
            int at = road.Count;
            for (float d = 0f; d < run - 1e-3f; d += RoadRidges.WalkReading)
            {
                Vector2 p = e.Edge - e.Up * d;
                int j = Mathf.FloorToInt(d / StairLayout.PieceRun);
                float walk = Mathf.Lerp(JointHeight(e.Height, j, climbs), JointHeight(e.Height, j + 1, climbs), d / StairLayout.PieceRun - j);
                float g = earth(p);
                // Out from the deck, or (into: the pair's other end) back onto it.
                road.Insert(into ? at : road.Count, p);
                heights.Insert(into ? at : heights.Count, Mathf.Min(walk, g));
                if (g > walk || earth(p + across * half) > walk || earth(p - across * half) > walk) cut.Add(p);
            }
        }
        Steps(end, into: false);
        for (int i = 0; i < points.Count && i < raised.Count; i++) { road.Add(points[i]); heights.Add(raised[i]); }
        if (last is End l2) Steps(l2, into: true);
        if (cut.Count == 0) return null;
        // The one stair walk judge (RoadRidges.OnAWalk, a staircase's in its search alike): trenches only, the steps being a
        // deck's flight, through the steps.
        if (RoadRidges.OnAWalk(road, heights, earth, rules, RoadNetworkGenerator.BiomeAt, ridges: false, cut.Contains) == null) return null;
        System.Threading.Interlocked.Increment(ref StepsCutTrenchRefused);
        return StepsCutTrench;
    }

    /// <summary>
    /// Whether a flush way (<see cref="End.WaySteps"/> 0: the road at the deck's height, no steps) lands no ridge or trench (the end's choice asks the existing ridge owner before offering a flush way that needs big
    /// fill, so a stepped end can win; the mirror, a flush way cut down to a deck sunk in its bank, alike). One judge: the road
    /// the way lands (<paramref name="points"/> at <paramref name="raised"/>, foot first, <paramref name="width"/> wide; on a
    /// landing two ends share, from one end's foot to <paramref name="last"/>'s) is read by the finished road's own reader
    /// (RoadNetworkGenerator.Ridges: the ground before roads, the biome's values where its viaduct reach lets them, from the
    /// crossing whose end this is, <see cref="SiteScope.Crossing"/>, and the viaducts laid, joined with the laid roads it meets),
    /// and any trench or ridge it finds refuses the way: the road would be refused for it as finished. A way of steps is not
    /// asked here (its steps are <see cref="StepsCutFits"/>'). Null where it fits, else why not.
    /// </summary>
    internal static string? FlushEarthFits(End end, IReadOnlyList<Vector2> points, IReadOnlyList<float> raised, float width, RoadRules rules, End? last = null,
        IReadOnlyList<float>? groundHeights = null, Func<Vector2, float>? ground = null)
    {
        if (end.WaySteps != 0 && !(last is End l0 && l0.WaySteps == 0)) return null;
        int n = Math.Min(points.Count, raised.Count);
        if (n < 2) return null;
        // Exact pre-screen: when the flush piece is not near any laid road and groundHeights came from GroundBeforeRoads,
        // RoadRidges.Find can only open a stretch on points with |raised - ground| > RoadRidges.Depth. If no point exceeds
        // Depth or the widest span between the first and last such points (including half-steps to neighbours) is shorter
        // than MinLength, no ridge or trench stretch can exist.
        if (groundHeights != null && groundHeights.Count >= n && RoadNetworkGenerator.GenerationWorld is WorldGenerator world
            && ReferenceEquals(ground, RoadNetworkGenerator.GroundBeforeRoads(world))
            && !RoadSpatialGrid.NearALaidRoadEndpoints(points[0], points[n - 1], RoadRide.Reach + RoadRidges.Link))
        {
            int firstOver = -1, lastOver = -1;
            for (int i = 0; i < n; i++)
            {
                if (FloatBits.Abs(raised[i] - groundHeights[i]) > RoadRidges.Depth)
                {
                    if (firstOver < 0) firstOver = i;
                    lastOver = i;
                }
            }
            if (firstOver < 0) return null;
            float along = 0f, from = 0f, to = 0f;
            for (int i = 0; i < n; i++)
            {
                float prev = along;
                if (i > 0) along += Vector2.Distance(points[i - 1], points[i]);
                if (i == firstOver) from = i == 0 ? 0f : (prev + along) * 0.5f;
                if (i == lastOver) to = along;
                else if (i == lastOver + 1) { to = (prev + along) * 0.5f; break; }
            }
            if (to - from < RoadRidges.MinLength) return null;
        }
        LandScratch scratch = LandScratch.Mine();
        var road = scratch.Road; road.Clear();
        var at = scratch.At; at.Clear();
        for (int i = 0; i < n; i++) { road.Add(points[i]); at.Add(raised[i]); }
        var plan = new RoadSpatialGrid.PlannedPath(road, at, LandScratch.EmptyDebug, width, Length(road), false);
        var plans = scratch.FlushPlans; plans.Clear(); plans.Add(plan);
        var crossings = scratch.FlushCrossings; crossings.Clear();
        if (t_endSite is SiteScope site) crossings.Add(site.Crossing);
        try
        {
            foreach (RoadRidges.Stretch stretch in RoadNetworkGenerator.Ridges(plans, crossings, Array.Empty<RoadRidges.AtEnd>(), rules))
            {
                System.Threading.Interlocked.Increment(ref stretch.Kind == RoadRidges.Kind.Ridge ? ref FlushRidgeRefused : ref FlushTrenchRefused);
                return stretch.Kind == RoadRidges.Kind.Ridge ? FlushOnARidge : FlushInATrench;
            }
            return null;
        }
        finally
        {
            plans.Clear();
            crossings.Clear();
        }
    }

    /// <summary>Why <see cref="FlushEarthFits"/> refuses a flush way: its landing rides a ridge, or lies in a trench.</summary>
    internal const string FlushOnARidge = "its flush landing rides a ridge", FlushInATrench = "its flush landing lies in a trench";

    /// <summary>Flush ways <see cref="FlushEarthFits"/> refused, on a ridge and in a trench, at the search and the build (the
    /// network's summary).</summary>
    internal static int FlushRidgeRefused, FlushTrenchRefused;

    /// <summary>The earthwork a road at <paramref name="raised"/> over ground at <paramref name="heights"/> takes along
    /// <paramref name="points"/>: its height off the ground, cut or fill, over the length it runs, in square metres of
    /// its profile.</summary>
    private static float Earthwork(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, IReadOnlyList<float> raised)
    {
        float area = 0f;
        for (int i = 1; i < points.Count; i++)
            area += 0.5f * (FloatBits.Abs(raised[i - 1] - heights[i - 1]) + FloatBits.Abs(raised[i] - heights[i])) * Vector2.Distance(points[i - 1], points[i]);
        return area;
    }

    /// <summary>
    /// Puts the road brought to an end (<paramref name="way"/>, foot first, from <see cref="Approach"/>) into
    /// <paramref name="path"/> in place of its points from <paramref name="at"/> outward (<paramref name="step"/>) up to
    /// <paramref name="k"/>: the foot is then the crossing's point on the path (<paramref name="foot"/>). Returns how many
    /// points the path gained.
    /// </summary>
    private static int Bring(List<Vector2> path, List<Vector2> way, int at, int k, int step, out int foot)
    {
        var inner = way.GetRange(0, way.Count - 1);
        if (step > 0)
        {
            path.RemoveRange(at, k - at);
            path.InsertRange(at, inner);
            foot = at;
            return inner.Count - (k - at);
        }
        inner.Reverse();
        path.RemoveRange(k + 1, at - k);
        path.InsertRange(k + 1, inner);
        foot = k + inner.Count;
        return inner.Count - (at - k);
    }

    /// <summary>The shortest road between two structures, measured as the road is (the stretch under a joining piece,
    /// <see cref="JoinOverlap"/>, included): shorter, it is a stub, one level landing at the joining height, or not laid. The one
    /// shortest-road number: two structures' ends (<see cref="IsStub"/>), two that
    /// share a bank (RoadCrossingDetector.SharesABank), a staircase's foot over a structure's end (RoadStairRuns.EndUnderFoot) and two
    /// staircase tops joined over a crest (RoadStairRuns.CrestStubJoinReach) all read it.</summary>
    public const float StubLength = 10f;

    /// <summary>Whether two structures whose banks (a deck's ends, as RoadCrossing.FromBank/ToBank and a crossing's bank index on its
    /// road) stand <paramref name="bankToBank"/> apart have less than a stub of road between them: the one number
    /// (<see cref="StubLength"/>) read on the banks' own measure. <see cref="StubLength"/> counts the stretch the road runs on under a
    /// joining piece (<see cref="JoinOverlap"/>), as <see cref="IsStub"/> measures it from joint to joint; a bank to bank measure has no
    /// joining piece in it, so the overlap is not part of the road there. Read by the shared-bank rule
    /// (RoadCrossingDetector.SharesABank, KeepStructuresApart) and a staircase foot over a structure's end (RoadStairRuns.EndUnderFoot).</summary>
    internal static bool StubBetweenBanks(float bankToBank) => bankToBank < StubLength - JoinOverlap;

    /// <summary>
    /// Why the road <paramref name="points"/> between two structures, held at <paramref name="from"/> and
    /// <paramref name="to"/> at its ends, is a stub: shorter than <see cref="StubLength"/> (measured with the stretch under a viaduct's
    /// joining piece) and its ends too far apart in height to share one level landing (<see cref="SharesLanding"/>: each
    /// within a walker's step of their common height). Null where it is a landing, or long enough to be road.
    /// </summary>
    public static string? IsStub(IReadOnlyList<Vector2> points, float from, float to)
    {
        float length = 0f;
        for (int i = 1; i < points.Count; i++) length += Vector2.Distance(points[i - 1], points[i]);
        if (length >= StubLength - 1e-3f) return null;
        if (SharesLanding(from, to)) return null;
        return FormattableString.Invariant($"a stub of road {length:F1} m long between two structures {FloatBits.Abs(from - to):F1} m apart in height");
    }

    /// <summary>The height one level landing between two ends held at <paramref name="a"/> and <paramref name="b"/> is levelled at:
    /// their common height (<see cref="SharesLanding"/>).</summary>
    public static float LandingHeight(float a, float b) => 0.5f * (a + b);

    /// <summary>Whether two ends held at <paramref name="a"/> and <paramref name="b"/> (two structures' ends, a structure's end
    /// and a staircase's foot or another held end) may share one level landing: levelled at their common height
    /// (<see cref="LandingHeight"/>), each within a walker's step of it (StairLayout.Walkable), so up to two steps apart. The one
    /// rule for <see cref="Share"/>, <see cref="SharedHeldLanding"/> and <see cref="IsStub"/>. The one owner of
    /// a walker's step (docs/OWNERS.md).</summary>
    public static bool SharesLanding(float a, float b)
    {
        float landing = LandingHeight(a, b);
        return StairLayout.Walkable(a, landing) && StairLayout.Walkable(b, landing);
    }

    /// <summary>
    /// The height at which a structure end at <paramref name="endHeight"/> shares one landing with a held road end
    /// (a location's ground, a joined road, or a staircase's end) <paramref name="beyond"/> metres past the structure end's
    /// meeting point at <paramref name="heldHeight"/>: <see cref="LandingHeight"/> where the held end lies within the
    /// structure end's landing stretch (<see cref="RoadPitches.StructureLanding"/>), the two heights cannot meet within
    /// <see cref="RoadPitches.JunctionLandingGrade"/> over <paramref name="beyond"/> nor within a walker's step
    /// (<see cref="StairLayout.Walkable"/>), and they may share one landing (<see cref="SharesLanding"/>); otherwise null.
    /// The one owner of a structure end's shared landing with a held end (docs/OWNERS.md).
    /// </summary>
    internal static float? SharedHeldLanding(float endHeight, float heldHeight, float beyond, RoadRules rules)
    {
        float stretch = RoadPitches.StructureLanding(rules);
        if (stretch <= 0f || beyond > stretch + 1e-3f) return null;
        if (FloatBits.Abs(endHeight - heldHeight) <= beyond * RoadPitches.JunctionLandingGrade + 1e-3f) return null;
        if (StairLayout.Walkable(endHeight, heldHeight) || !SharesLanding(endHeight, heldHeight)) return null;
        return LandingHeight(endHeight, heldHeight);
    }

    /// <summary>The held height at the road's own end <paramref name="at"/> as the planner reads it (a joined road's surface
    /// when <see cref="RoadRules.JunctionMatch"/> is on, <see cref="RoadSpatialGrid.TryGetRoadHeightWithin"/>; else the pinned
    /// end's held height, e.g. a Location's ground); null where the end is free ground.</summary>
    private static float? HeldEndHeight(Vector2 at, FixedPoint? pinned, float width, RoadRules rules)
    {
        if (rules.JunctionMatch && RoadSpatialGrid.TryGetRoadHeightWithin(at, RoadSpatialGrid.JoinReach(width), out float joinHeight))
            return joinHeight;
        return pinned?.Height;
    }

    // ------------------------------------------------------- the built road

    /// <summary>
    /// The road as built near <paramref name="at"/>, within <paramref name="reach"/>: every road point laid before
    /// (RoadSpatialGrid, the network so far; within RoadTerrainModifier.AsStored, with the road not stored yet as it would
    /// store it, <see cref="RoadTerrainModifier.PointsNear"/>) and this road's own planned pieces, walked every metre: road
    /// only (RoadSpatialGrid.RoadPoint.IsRoad), never a mound under a structure's pier, which is ground and not road. The built-result
    /// checks judge a structure on this, not on the road as one search planned it (a check that looked only at
    /// the ends of this road's own pieces never saw another road under a deck, or a fill under a pier).
    /// </summary>
    internal static IEnumerable<(Vector2 p, float h, float w)> BuiltRoadNear(Vector2 at, float reach, IReadOnlyList<RoadSpatialGrid.PlannedPath>? plans)
    {
        foreach (RoadSpatialGrid.RoadPoint rp in RoadTerrainModifier.PointsNear(new Vector3(at.x, 0f, at.y), reach))
            if (rp.IsRoad) yield return (rp.p, rp.h, rp.w);
        if (plans == null) yield break;
        foreach (var q in PlansNear(at, reach, plans)) yield return q;
    }

    /// <summary>The road's own planned pieces near <paramref name="at"/>, within <paramref name="reach"/>, walked every metre: the
    /// plans <see cref="BuiltRoadNear"/> reads beside the network.</summary>
    internal static IEnumerable<(Vector2 p, float h, float w)> PlansNear(Vector2 at, float reach, IReadOnlyList<RoadSpatialGrid.PlannedPath> plans)
    {
        float reach2 = reach * reach;
        foreach (RoadSpatialGrid.PlannedPath plan in plans)
        {
            int n = plan.Points.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = plan.Points[i];
                float ha = plan.Heights[i];
                if ((a - at).sqrMagnitude <= reach2) yield return (a, ha, plan.Width);
                if (i + 1 >= n) continue;
                Vector2 b = plan.Points[i + 1];
                float len = Vector2.Distance(a, b);
                for (float d = 1f; d < len; d += 1f)
                {
                    Vector2 q = Vector2.Lerp(a, b, d / len);
                    if ((q - at).sqrMagnitude <= reach2) yield return (q, Mathf.Lerp(ha, plan.Heights[i + 1], d / len), plan.Width);
                }
            }
        }
    }
    /// <summary>
    /// Whether road at <paramref name="p"/>, its surface at <paramref name="h"/> and <paramref name="w"/> wide, lies under
    /// a deck at <paramref name="deck"/> between the ends <paramref name="near"/> and <paramref name="far"/>, out to
    /// <paramref name="halfWidth"/> either side of its line: lower than the deck, and not the road run on under a joining
    /// piece at its meeting height (a walker's step of it, <see cref="StairLayout.Walkable"/>: the road a shared landing levels
    /// at its ends' common height is that).
    /// </summary>
    public static bool UnderTheDeck(Vector2 p, float h, float w, End near, End far, float deck, float halfWidth)
    {
        if (!near.IsSet || !far.IsSet) return false;
        Vector2 line = far.Edge - near.Edge;
        float length = line.magnitude;
        if (length < 1e-3f) return false;
        Vector2 dir = line * (1f / length), side = new(-dir.y, dir.x);
        float along = Vector2.Dot(p - near.Edge, dir);
        if (along <= 0.25f || along >= length - 0.25f) return false;
        if (FloatBits.Abs(Vector2.Dot(p - near.Edge, side)) > halfWidth + w * 0.5f) return false;
        if (h >= deck - 0.1f) return false;
        foreach (End end in new[] { near, far })
            if (end.UnderTheJoint(p, halfWidth + w * 0.5f) && StairLayout.Walkable(h, end.MeetHeight)) return false;
        return true;
    }
}
