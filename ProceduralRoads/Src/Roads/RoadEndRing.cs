using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Where a staircase may meet its road at the road's end (one owner): a circle a little inside the road's edge, centred on
/// the road's end, with the arc facing back the way the road came cut out and a clear lane kept along the road (both ways
/// where the road goes on past the end). A staircase starts anywhere on the remaining arc: its foot, or for a flight going
/// down from the road its top's exit edge, stands on the circle, and none of its walked pieces stands inside the circle or
/// in the lane (draw a circle about 0.5 m in from the road's edge, slice out the arc facing back the way
/// the road came with at least ~2 m of clear corridor, start the stair anywhere on the remaining arc; straight on is best,
/// turning off costs more). It replaces the foot's straight-on/turned split and the relays that set a turned foot beside
/// the road. It also decides the small level pad laid where a staircase starts at the road's end (<see cref="PadUnder"/>).
/// Pure geometry.
/// </summary>
public readonly struct RoadEndRing
{
    /// <summary>How far in from the road's edge the circle runs.</summary>
    public const float Inset = 0.5f;

    /// <summary>The circle's slack: walked pieces may come this far inside it (<see cref="KeptOut"/>), and a start this far
    /// behind or ahead of the road's end is still abreast of it (<see cref="WalksOffAcross"/>) (tuned in game). Not how far off
    /// the circle a staircase meets it: a start and an arrival alike stand on it (<see cref="Allows"/>).</summary>
    public const float Delta = 0.5f;

    /// <summary>Half the clear lane kept along the road (a ~2 m corridor where nothing is built).</summary>
    public const float CorridorHalfWidth = 1f;

    /// <summary>How far along the road from its end the clear lane is kept: the end's joining zone, which OverRoad leaves to
    /// the ring (RoadStairRuns.JoiningStep). Past it the rest of the road is OverRoad's.</summary>
    public const float CorridorLength = RoadStairRuns.JoiningStep;

    /// <summary>A walked piece's sample this far over the lane's or the inner circle's edge is on it (a piece placed on the
    /// line, not over it).</summary>
    public const float Margin = 0.05f;

    /// <summary>How far a walked piece may stand over the lane's or the inner circle's edge when a road staircase is judged on
    /// its road as planned (RoadStairRuns.SpanAcrossItsRoad): its layout kept out by <see cref="Margin"/> of a ring read from
    /// the search's waypoints, and the road as planned arrives a few degrees off them.</summary>
    public const float PlannedMargin = 0.25f;

    /// <summary>Price per heading step (22.5 degrees) a staircase leaves its road's end off the road's travel: straight on
    /// is free, a quarter turn costs 8, back along the road 16 (a piece's length is 2). The foot's old price per step
    /// (StairLayout.FootOffRoadWeight), now linear over the whole turn rather than split at 45 degrees.</summary>
    public const float TurnWeight = StairLayout.FootOffRoadWeight;

    /// <summary>Price per heading step a staircase's first piece leaves the circle off square (off the arc point's
    /// radial): straight on starts from the front of the ring, a quarter turn from its side. The turn's price: from a
    /// point round the ring, leaving square to the circle costs the same as leaving on the road's own heading.</summary>
    public const float SkewWeight = TurnWeight;

    /// <summary>The most a start leaves the circle off square (off its arc point's radial): two heading steps (45 degrees), a
    /// flight leaving it near square (its foot, or a top arriving on it). Further off, a flight set off across the front of the
    /// ring. (Chosen in game: at three steps staircases leave the circle up to 67.5 degrees off square; at one step a staircase
    /// over a ridge, its feet about 27 and 45 degrees off square, is lost.)</summary>
    public const float MostSkew = 2f * StairLayout.HeadingStep;

    /// <summary>How far round the circle candidate starts are taken: the hammer's heading step.</summary>
    public const float ArcStep = StairLayout.HeadingStep;

    /// <summary>The road's end: the circle's centre.</summary>
    public readonly Vector2 Centre;
    /// <summary>The road's travel into its end (the walker's heading arriving there), degrees.</summary>
    public readonly float Travel;
    /// <summary>The road's height at its end.</summary>
    public readonly float Height;
    /// <summary>The circle's radius: half the road's width less <see cref="Inset"/>.</summary>
    public readonly float Radius;
    /// <summary>The road goes on past its end (a spur foot set on a road that carries on): the lane is kept both ways and the
    /// arc straight on is cut too.</summary>
    public readonly bool Through;

    public RoadEndRing(Vector2 centre, float travel, float height, bool through = false, float? roadWidth = null)
    {
        float width = roadWidth ?? RoadConstants.RoadWidth;
        Centre = centre;
        Travel = StairLayout.Wrap(travel);
        Height = height;
        Through = through;
        Radius = Mathf.Max(0.5f, width / 2f - Inset);
    }

    /// <summary>Degrees either side of straight back (and, through, of straight on) cut out of the arc: where the lane meets
    /// the circle.</summary>
    public float CutArc => (float)Math.Asin(Mathf.Clamp01(CorridorHalfWidth / Radius)) * Mathf.Rad2Deg;

    /// <summary>Signed degrees from <paramref name="travel"/> to <paramref name="heading"/>, -180..180, + to the right.</summary>
    internal static float Turn(float heading, float travel) => StairLayout.Wrap(heading - travel + 180f) - 180f;

    /// <summary>The point of the circle <paramref name="arc"/> degrees round from straight on (+ to the right).</summary>
    public Vector2 ArcPoint(float arc) => Centre + StairLayout.Forward(Travel + arc) * Radius;

    /// <summary>Whether the arc point <paramref name="arc"/> degrees round is cut out (back, and through also straight on).</summary>
    public bool ArcCut(float arc)
    {
        float a = FloatBits.Abs(Turn(Travel + arc, Travel));
        return a > 180f - CutArc + 0.01f || Through && StraightOn(Travel + arc);
    }

    /// <summary>Whether <paramref name="heading"/> is within the arc straight on, where the lane meets the circle on the far
    /// side (<see cref="CutArc"/>): the arc a through road cuts, and the way a road going on past the end goes.</summary>
    public bool StraightOn(float heading) => FloatBits.Abs(Turn(heading, Travel)) < CutArc - 0.01f;

    /// <summary>A first piece setting off from the circle: its back edge centred on <see cref="At"/>, heading
    /// <see cref="Heading"/>, at <see cref="Arc"/> degrees round, and what it costs.</summary>
    public readonly struct Start
    {
        public readonly Vector2 At;
        public readonly float Heading, Arc, Price;
        public Start(Vector2 at, float heading, float arc, float price) { At = at; Heading = heading; Arc = arc; Price = price; }
    }

    /// <summary>What a staircase leaving the ring on <paramref name="heading"/> from <paramref name="arc"/> costs: by its turn
    /// off the road's travel (<see cref="TurnWeight"/>), and by how far off square it leaves the circle
    /// (<see cref="SkewWeight"/>).</summary>
    public float Price(float heading, float arc) =>
        TurnWeight * FloatBits.Abs(Turn(heading, Travel)) / StairLayout.HeadingStep
        + SkewWeight * FloatBits.Abs(Turn(heading, Travel + arc)) / StairLayout.HeadingStep;

    /// <summary>Every start on the remaining arc (every <see cref="ArcStep"/> round it, the cut arcs left out) on each of the
    /// hammer's sixteen headings that leaves the circle outward (within <see cref="MostSkew"/> of the arc point's radial: a
    /// flight does not set off across the front of the ring), whose first piece of <paramref name="width"/> keeps out of
    /// the circle and the lane and whose foot is not walked off across the road (<see cref="WalksOffAcross"/>), cheapest
    /// first. A row wider than a lane meets the circle by its middle where that fits, else by an outer lane
    /// (<see cref="LaneAside"/>: a 4 m row heading back up beside the road stands its inner lane where a 2 m start stood, not its
    /// middle over the road's lane); <see cref="Start.At"/> is then the row's middle, off the circle by that lane's offset.
    /// The one owner of staircase starts (docs/OWNERS.md).</summary>
    public List<Start> Starts(float width)
    {
        var starts = new List<Start>();
        float aside = LaneAside(width);
        for (float arc = -180f + ArcStep; arc <= 180f + 0.01f; arc += ArcStep)
        {
            if (ArcCut(arc)) continue;
            Vector2 on = ArcPoint(arc);
            for (int k = 0; k < 16; k++)
            {
                float heading = k * StairLayout.HeadingStep;
                if (FloatBits.Abs(Turn(heading, Travel + arc)) > MostSkew + 0.01f) continue;
                foreach (float o in Asides(aside))
                {
                    Vector2 at = on + StairLayout.Right(heading) * o;
                    if (Intrudes(Footprint(at, heading, width, StairLayout.PieceRun))) continue;
                    if (WalksOffAcross(at, heading + 180f)) continue;
                    starts.Add(new Start(at, heading, arc, Price(heading, arc)));
                    break;
                }
            }
        }
        starts.Sort((x, y) => x.Price != y.Price ? x.Price.CompareTo(y.Price) : FloatBits.Abs(x.Arc).CompareTo(FloatBits.Abs(y.Arc)));
        return starts;
    }

    /// <summary>Whether a first piece of <paramref name="width"/> may set off from <paramref name="at"/> on the circle on
    /// <paramref name="heading"/>, as <see cref="Starts"/> takes a start: not from a cut arc, within <see cref="MostSkew"/> of
    /// its arc point's radial, its footprint out of the circle and the lane, not walked off across the road. For a start the
    /// ring did not lay out itself (RoadStairRuns.CarryRoadOntoStairs: a ring put a radius behind a staircase's first stair),
    /// and for a top arriving on the ring from below (StairLayout.Build's search, read as a start leaving it the way the flight
    /// goes down): one precise target for both ends, no band round the circle for an arrival. <paramref name="at"/> is the
    /// row's middle; a row wider than a lane may meet the circle by an outer lane instead (<see cref="LaneAside"/>), as a
    /// start does. The one owner of staircase starts and arrivals on a road's end (docs/OWNERS.md).</summary>
    public bool Allows(Vector2 at, float heading, float width)
    {
        // The row's middle on the circle, or (a row wider than a lane) one of its outer lanes' back-edge centres (Starts).
        float aside = LaneAside(width);
        for (int k = 0; k < (aside <= 0f ? 1 : 3); k++)
        {
            // As Asides gives them, asked too often for an iterator each.
            float o = k == 0 ? 0f : k == 1 ? aside : -aside;
            Vector2 on = at - StairLayout.Right(heading) * o;
            if (FloatBits.Abs(Vector2.Distance(on, Centre) - Radius) > 0.05f) continue;
            float arc = Turn(StairLayout.Bearing(Centre, on), Travel);
            return !ArcCut(arc) && FloatBits.Abs(Turn(heading, Travel + arc)) <= MostSkew + 0.01f
                && !Intrudes(Footprint(at, heading, width, StairLayout.PieceRun)) && !WalksOffAcross(at, heading + 180f);
        }
        return false;
    }

    /// <summary>How far a row <paramref name="width"/> wide's outer lanes' middles stand aside of its own middle, along its back
    /// edge: (lanes - 1) half pieces, 0 for a row of one lane (StairLayout.Lanes). Where a start may meet the circle besides its
    /// middle (<see cref="Starts"/>, <see cref="Allows"/>, RoadStairRuns.RoadEndPast).</summary>
    internal static float LaneAside(float width) => (StairLayout.Lanes(width) - 1) * StairLayout.PieceRun / 2f;

    /// <summary>The middle first, then each outer lane (right, left) of a row whose lanes stand <paramref name="aside"/> off it.</summary>
    internal static IEnumerable<float> Asides(float aside)
    {
        yield return 0f;
        if (aside <= 0f) yield break;
        yield return aside;
        yield return -aside;
    }

    /// <summary>
    /// Whether a walker stepping straight off a staircase's end at <paramref name="at"/>, on <paramref name="walkOff"/>,
    /// crosses the road (the ring's rule for where a staircase starts: from the road's end, never across its road). From
    /// beside the road's body (behind its end by more than the circle's slack, <see cref="Delta"/>, where the clear lane runs;
    /// on a <see cref="Through"/> road ahead of it too), the step off heads for the road's other side without heading toward
    /// its end: square across the road, or back along it. A start in front of the end, or abreast of it (a foot lowered
    /// toward its road reads its ring a few degrees round), steps off onto the road's end; one behind it stepping off toward
    /// the end (square to the circle, or leaning so) comes onto the road where it ends. Near the cut arc a flight set off
    /// square across the road (up to <see cref="MostSkew"/> off its arc point's radial) kept every walked piece out of the
    /// lane, and its foot was walked off straight across the road behind its end, onto the bank on the road's other side.
    /// </summary>
    public bool WalksOffAcross(Vector2 at, float walkOff, float margin = Margin)
    {
        Vector2 d = at - Centre, forward = StairLayout.Forward(Travel), right = StairLayout.Right(Travel), dir = StairLayout.Forward(walkOff);
        float along = Vector2.Dot(d, forward), across = Vector2.Dot(d, right), goesAlong = Vector2.Dot(dir, forward), goesAcross = Vector2.Dot(dir, right);
        bool besideTheBody = along < -Delta || Through && along > Delta;
        return besideTheBody && FloatBits.Abs(across) > margin && across * goesAcross < 0f && along * goesAlong >= 0f;
    }

    /// <summary>Samples over a piece's footprint from its back edge's centre <paramref name="back"/> on
    /// <paramref name="heading"/>, every half metre, its edges included.</summary>
    internal static IEnumerable<Vector2> Footprint(Vector2 back, float heading, float width, float depth)
    {
        Vector2 dir = StairLayout.Forward(heading), right = StairLayout.Right(heading);
        for (float along = 0f; along <= depth + 0.001f; along += 0.5f)
            for (float side = -width / 2f; side <= width / 2f + 0.001f; side += 0.5f)
                yield return back + dir * along + right * side;
    }

    /// <summary>Whether <paramref name="p"/> lies inside the circle by more than <see cref="Delta"/>, or in the clear lane
    /// (back along the road, and on along it where it goes on past its end), by more than <paramref name="margin"/>.</summary>
    public bool KeptOut(Vector2 p, float margin = Margin)
    {
        Vector2 d = p - Centre;
        if (d.magnitude < Radius - Delta - margin) return true;
        float along = Vector2.Dot(d, StairLayout.Forward(Travel)), across = Vector2.Dot(d, StairLayout.Right(Travel));
        if (FloatBits.Abs(across) >= CorridorHalfWidth - margin) return false;
        return along <= 0f && along >= -CorridorLength || Through && along >= 0f && along <= CorridorLength;
    }

    private bool Intrudes(IEnumerable<Vector2> samples)
    {
        foreach (Vector2 p in samples) if (KeptOut(p)) return true;
        return false;
    }

    /// <summary>
    /// Whether a staircase meeting this road's end crosses it (the one test, for every staircase at a road's end, its foot or
    /// its top alike): any walked piece (stairs, floors, fillers; not what holds them up, nor the step sunk under its foot
    /// on purpose; at its <paramref name="top"/> not the floors level with the road, which the road comes onto) within
    /// RoadStairRuns.JunctionHeight of the road's height whose walking surface comes inside the circle (by more than
    /// <see cref="Delta"/>) or into the clear lane; and a foot set off from its ring walked off across the road
    /// (<see cref="WalksOffAcross"/>). <paramref name="piece"/>: the first such piece, for the log.
    /// </summary>
    public bool Intrudes(StairPlan plan, out string piece, bool top = false, float margin = Margin)
    {
        piece = "";
        // Its foot walked off across the road (WalksOffAcross), from where it sets off on this ring: the start it set off from on
        // its own ring, moved with the road's end (a foot lowered since, the road as planned).
        if (!top && plan.RingStart is Vector2 setOff && plan.Ring is RoadEndRing own
            && Centre + (setOff - own.Centre) is var start && WalksOffAcross(start, plan.StartHeading + 180f, margin))
        {
            piece = FormattableString.Invariant(
                $"its foot at ({start.x:F1}, {start.y:F1}) walked off on {StairLayout.Wrap(plan.StartHeading + 180f):F1} across the road arriving on {Travel:F1} at ({Centre.x:F1}, {Centre.y:F1})");
            return true;
        }
        for (int i = plan.SunkPieces; i < plan.Pieces.Count; i++)
        {
            StairPiece p = plan.Pieces[i];
            if (p.Kind == StairPieceKind.Support) continue;
            float surface = StairLayout.CentreSurface(p);
            if (FloatBits.Abs(surface - Height) > RoadStairRuns.JunctionHeight) continue;
            // At a top, a floor a walker's step off the road's height (StairLayout.Walkable) is where the road comes onto it,
            // level (a top landing the road meets from any side): not a crossing. Only its flight counts there.
            if (top && p.Kind != StairPieceKind.Stair && StairLayout.Walkable(surface, Height)) continue;
            foreach (Vector3 s in StairLayout.WalkingSurface(p))
            {
                var at = new Vector2(s.x, s.z);
                if (!KeptOut(at, margin)) continue;
                Vector2 d = at - Centre;
                piece = FormattableString.Invariant(
                    $"{p.Kind} at ({p.Position.x:F1}, {p.Position.y:F2}, {p.Position.z:F1}): its surface at ({at.x:F1}, {at.y:F1}) {d.magnitude:F2} m from the road's end ({Centre.x:F1}, {Centre.y:F1}), {Vector2.Dot(d, StairLayout.Forward(Travel)):F2} along and {Vector2.Dot(d, StairLayout.Right(Travel)):F2} across its travel {Travel:F1}{(Through ? ", a through road" : "")}");
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether <paramref name="plan"/> met its road's end at its top (arrived on its ring going down from the road),
    /// not set off from it at its foot: as the layout laid it, no guess from its pieces.</summary>
    public static bool MetAtTop(StairPlan plan) => plan.Ring.HasValue && !plan.RingStart.HasValue;

    /// <summary><see cref="Intrudes(StairPlan, out string, bool, float)"/> without the detail.</summary>
    public bool Intrudes(StairPlan plan, bool top = false) => Intrudes(plan, out _, top);

    /// <summary>How far from <see cref="Centre"/> the road's end reaches, the disc its own earthwork levels: the ring and its
    /// <see cref="Inset"/> (<see cref="RoadsGround"/>, <see cref="PadUnder(StairPlan, RoadEndRing, bool, Func{float, float, float}, float, out string)"/>,
    /// RoadStairRuns.ConnectionRefusal).</summary>
    public float RoadsEnd => Radius + Inset;

    /// <summary>How far from <see cref="Centre"/> a staircase still starts: the road's end and <see cref="PadReach"/> on.</summary>
    public float StartReach => RoadsEnd + PadReach;

    /// <summary><paramref name="ground"/> as the road leaves it at its end: level at the road's height across the road's end
    /// (within half its width of the centre), the ground the road's own earthwork cuts or fills there; elsewhere as it is.
    /// A flight set off from the circle stands on the road's end there, at its height.</summary>
    public Func<float, float, float> RoadsGround(Func<float, float, float> ground)
    {
        Vector2 centre = Centre;
        float height = Height, reach = RoadsEnd;
        // (new Vector2(x, z) - centre).sqrMagnitude, each part rounded where the vector and its square stored them: the
        // same to the bit, without the vector calls the game's Mono makes for every ground read of a staircase's search.
        return new RingGround(ground, centre, height, reach).At;
    }

    /// <summary>The road's ground at its end (<see cref="RoadsGround"/>) as a named reader, so the one bound on what a ground can
    /// read over a box (RoadStairRuns.HighestOver) can see it; read as the closure it replaces read.</summary>
    internal sealed class RingGround
    {
        internal readonly Func<float, float, float> Inner;
        internal readonly Vector2 Centre;
        internal readonly float Height, Reach;
        internal RingGround(Func<float, float, float> inner, Vector2 centre, float height, float reach) => (Inner, Centre, Height, Reach) = (inner, centre, height, reach);
        internal float At(float x, float z)
        {
            float dx = x - Centre.x, dz = z - Centre.y;
            float distSq = dx * dx + dz * dz;
            return distSq <= Reach * Reach ? Height : Inner(x, z);
        }
    }

    // ---- The level pad where a staircase starts ----

    /// <summary>How far apart the pad's points stand: a lattice on the world's half metres.</summary>
    public const float PadSpacing = 0.5f;

    /// <summary>Each pad point's width: its flat core covers its lattice cell; past the pad the terrain writer blends it into
    /// the road's grade and the ground over its usual margin, as it does a junction's fill.</summary>
    public const float PadPointWidth = 1f;

    /// <summary>How far under a floor's top the pad lies under it: level with its top all over, the floor stood wholly in the
    /// ground and was not placed (BuriedPieces: the ground over its whole footprint at or over its top).</summary>
    public const float PadUnderFloor = 0.1f;

    /// <summary>How far from the road's end a walked piece at the road's level is still where the staircase starts: the ring's
    /// edge and two pieces on (two floors at the foot, then its first stair).</summary>
    public const float PadReach = 2f * StairLayout.PieceRun + 3f;

    /// <summary>The level pad under where a staircase meets its road's end (<see cref="PadUnder"/>): points levelled at
    /// <see cref="Height"/> round the road's end <see cref="End"/> and under the walked pieces there.</summary>
    public sealed class Pad
    {
        public Vector2 End;
        /// <summary>The walked piece's height the pad is levelled to: a foot's low edge, a top's exit.</summary>
        public float Height;
        /// <summary>Met at its top (a flight going down from the road's end), not its foot.</summary>
        public bool Top;
        public readonly List<Vector2> Points = new();
        public readonly List<float> Heights = new();
        /// <summary>The deepest cut and the highest fill it asks of the ground (0 for none).</summary>
        public float MostCut, MostFill;
        /// <summary>Walked pieces it lies under.</summary>
        public int Pieces;
        /// <summary>Per point (<see cref="Points"/>), whether a walked piece stands over it: there the walker stands on the piece, and
        /// only the road's own end outside every walked piece is walked on the pad (<see cref="DugAway"/>).</summary>
        public readonly List<bool> UnderAPiece = new();

        /// <summary>The walked pieces it lies under, each its line along the walk (the middle of its back edge to the middle of
        /// its front edge), in walking order away from the road's end.</summary>
        public readonly List<(Vector2 from, Vector2 to)> Walk = new();

        /// <summary>As stored: levelled road points, never painted (the road's own paint is left as it was).</summary>
        public RoadSpatialGrid.PlannedPath ToPath() =>
            new(new List<Vector2>(Points), new List<float>(Heights), Points.ConvertAll(_ => default(RoadPointDebugInfo)), PadPointWidth, 0f, false)
            { Unpainted = Points.ConvertAll(_ => true), UnderAWalkedPiece = new List<bool>(UnderAPiece) };

        /// <summary>
        /// The pad along the road's line (RoadRidges.AtEnd: the ridge judge reads it as part of
        /// the road): from the road's own end <paramref name="from"/> (at <paramref name="height"/>) through <see cref="End"/> and
        /// on along the walked pieces it lies under (<see cref="Walk"/>), each of its own points (<see cref="Points"/>, as laid)
        /// nearest that way every <see cref="PadSpacing"/>, until no point of it lies within a <see cref="PadSpacing"/> of the
        /// way. Null where none of it lies on that way.
        /// </summary>
        public RoadSpatialGrid.PlannedPath? Line(Vector2 from, float height)
        {
            var way = new List<Vector2> { from, End };
            Vector2 at = End;
            foreach (var (a, b) in Walk)
            {
                bool turned = (b - at).sqrMagnitude < (a - at).sqrMagnitude;
                way.Add(turned ? b : a); way.Add(turned ? a : b);
                at = turned ? a : b;
            }
            var points = new List<Vector2> { from };
            var heights = new List<float> { height };
            var taken = new HashSet<int>();
            for (int s = 1; s < way.Count; s++)
            {
                float leg = Vector2.Distance(way[s - 1], way[s]);
                int steps = Mathf.Max(1, Mathf.CeilToInt(leg / PadSpacing));
                for (int k = 1; k <= steps; k++)
                {
                    Vector2 q = Vector2.Lerp(way[s - 1], way[s], k / (float)steps);
                    int best = -1;
                    float bestD = PadSpacing;
                    for (int i = 0; i < Points.Count; i++)
                    {
                        float d = Vector2.Distance(Points[i], q);
                        if (d <= bestD) { bestD = d; best = i; }
                    }
                    if (best < 0) return Made();
                    if (!taken.Add(best)) continue;
                    points.Add(Points[best]); heights.Add(Heights[best]);
                }
            }
            return Made();

            RoadSpatialGrid.PlannedPath? Made()
            {
                if (points.Count < 2) return null;
                float length = 0f;
                for (int i = 1; i < points.Count; i++) length += Vector2.Distance(points[i - 1], points[i]);
                return new RoadSpatialGrid.PlannedPath(points, heights, points.ConvertAll(_ => default(RoadPointDebugInfo)), PadPointWidth, length, false);
            }
        }
    }

    /// <summary>
    /// The level pad where a staircase laid against its ring (<see cref="StairPlan.Ring"/>) meets its road's end (one owner:
    /// the ring decides it): the road mostly level where the stairs start, as a junction is
    /// levelled, but much smaller: just the bit under the stairs. A road arriving on a grade ended level at its end, but the
    /// ground round it and under a flight turned off it followed the slope, a step's edge standing proud on one side.
    /// <para>The road's end (the ring's centre, moved with a foot lowered since: <see cref="StairPlan.Foot"/> less its offset
    /// on the ring) and the disc the road's end levels (half the road's width round it), and the walked pieces where the
    /// staircase starts: at a foot its first stair and any floors at the road's level before it, at a top (a flight going
    /// down from the road's end) the floors at the road's level it ends on, never the flight going down. All levelled to the
    /// walked piece's height there (a foot's low edge, a top's exit), under a floor <see cref="PadUnderFloor"/> lower; past
    /// it the terrain writer blends the pad into the road's grade and the ground.</para>
    /// <para>Within the road's earthwork rules, the one earth limit at every meet (a pad has no
    /// fill or cut limit of its own): none where the pad so laid is past <paramref name="cap"/> as every road's earthwork is
    /// measured (RoadNetworkGenerator.EarthworkAcross, its points as stored, over <paramref name="ground"/>), and a pad laid is
    /// read along its road's line by the one ridge judge (<see cref="Pad.Line"/>, RoadRidges). Null, with <paramref name="why"/>,
    /// where none is laid.</para>
    /// </summary>
    public static Pad? PadUnder(StairPlan plan, Func<float, float, float> ground, float cap, out string why)
    {
        why = "";
        if (plan.Ring is not RoadEndRing ring) { why = "no ring"; return null; }
        return PadUnder(plan, ring, MetAtTop(plan), ground, cap, out why);
    }

    /// <summary>
    /// <see cref="PadUnder(StairPlan, Func{float, float, float}, float, out string)"/> at the road's end on
    /// <paramref name="ring"/>, at the staircase's <paramref name="top"/> or its foot. A road staircase is laid against the ring
    /// at its foot only (<see cref="StairPlan.Ring"/>); its top decides where the road starts again, a ring's radius out from
    /// its exit (RoadStairRuns.RoadEndPast), and the ring there is read from its road as planned (RoadStairRuns.PlannedRing).
    /// </summary>
    public static Pad? PadUnder(StairPlan plan, RoadEndRing ring, bool top, Func<float, float, float> ground, float cap, out string why)
    {
        why = "";
        Vector2 end;
        float height;
        if (top)
        {
            end = ring.Centre;
            height = plan.End.y;
        }
        else
        {
            if (!plan.Ring.HasValue || plan.RingStart is not Vector2 start) { why = "no start on its ring"; return null; }
            StairPiece? first = null;
            for (int i = plan.SunkPieces; i < plan.Pieces.Count && first == null; i++)
                if (plan.Pieces[i].Kind != StairPieceKind.Support) first = plan.Pieces[i];
            if (first == null) { why = "no walked piece"; return null; }
            Vector2 foot = plan.Foot is Vector3 f ? new Vector2(f.x, f.z) : start;
            end = foot - (start - ring.Centre);
            height = plan.Foot?.y ?? StairLayout.Footprint(first).height;
        }
        // The walked pieces where it starts: in walking order away from the road, floors at the road's level and, at a
        // foot, every lane of the first stair row (not stopping after lane 0 on a 4 m wide stair). Also record
        // every lane of the outermost end row (foot or top, bare stair or floor) so the threshold apron levels across the
        // full 4 m width even when the road end sits off-centre toward one lane.
        float reach = ring.StartReach;
        var under = new List<(Vector2 back, float heading, float across, float depth, float height)>();
        var threshold = new List<(Vector2 edgeMid, Vector2 outDir, Vector2 rightDir, float across)>();
        StairPieceKind? firstKind = null;
        Vector2 firstEdge = default, firstDir = default;
        float firstHeading = 0f;
        bool sawStair = false;
        for (int k = 0; k < plan.Pieces.Count; k++)
        {
            int i = top ? plan.Pieces.Count - 1 - k : plan.SunkPieces + k;
            if (i < plan.SunkPieces || i >= plan.Pieces.Count) break;
            StairPiece p = plan.Pieces[i];
            if (p.Kind == StairPieceKind.Support) continue;
            var fp = StairLayout.Footprint(p);
            bool stair = p.Kind == StairPieceKind.Stair;
            if (Vector2.Distance(new Vector2(p.Position.x, p.Position.z), end) > reach) break;
            float edgeH = stair && top ? fp.height + StairLayout.PieceRise : fp.height;
            if (!StairLayout.Walkable(edgeH, height)) break;
            if (stair)
            {
                sawStair = true;
                if (!top) under.Add((fp.back, fp.heading, fp.across, fp.depth, height));
            }
            else
            {
                if (sawStair) break;
                under.Add((fp.back, fp.heading, fp.across, fp.depth, fp.height - PadUnderFloor));
            }
            Vector2 dir = StairLayout.Forward(fp.heading), right = StairLayout.Right(fp.heading);
            Vector2 edgeMid = top ? fp.back + dir * fp.depth : fp.back;
            if (firstKind == null)
            {
                firstKind = p.Kind; firstEdge = edgeMid; firstDir = dir; firstHeading = fp.heading;
                threshold.Add((edgeMid, top ? dir : -dir, right, fp.across));
            }
            else if (p.Kind == firstKind && FloatBits.Abs(Mathf.DeltaAngle(fp.heading, firstHeading)) < 1f
                && FloatBits.Abs(Vector2.Dot(edgeMid - firstEdge, firstDir)) < 0.1f)
            {
                threshold.Add((edgeMid, top ? dir : -dir, right, fp.across));
            }
        }
        // A top whose flight goes down straight off the circle: the road's end (and full-width threshold apron) alone.
        if (under.Count == 0 && !top) { why = "no walked piece at the road's level"; return null; }
        // A lattice over the road's end, full-width end threshold apron (for wide rows), and those pieces.
        float disc = ring.RoadsEnd;
        bool useApron = threshold.Count >= 2;
        float minX = end.x - disc, maxX = end.x + disc, minZ = end.y - disc, maxZ = end.y + disc;
        foreach (var u in under)
        {
            Vector2 dir = StairLayout.Forward(u.heading), right = StairLayout.Right(u.heading);
            foreach (Vector2 c in new[] { u.back - right * (u.across / 2f), u.back + right * (u.across / 2f),
                         u.back + dir * u.depth - right * (u.across / 2f), u.back + dir * u.depth + right * (u.across / 2f) })
            {
                minX = Mathf.Min(minX, c.x); maxX = Mathf.Max(maxX, c.x); minZ = Mathf.Min(minZ, c.y); maxZ = Mathf.Max(maxZ, c.y);
            }
        }
        if (useApron)
            foreach (var t in threshold)
                foreach (Vector2 c in new[] { t.edgeMid - t.rightDir * (t.across / 2f), t.edgeMid + t.rightDir * (t.across / 2f),
                             t.edgeMid + t.outDir * disc - t.rightDir * (t.across / 2f), t.edgeMid + t.outDir * disc + t.rightDir * (t.across / 2f) })
                {
                    minX = Mathf.Min(minX, c.x); maxX = Mathf.Max(maxX, c.x); minZ = Mathf.Min(minZ, c.y); maxZ = Mathf.Max(maxZ, c.y);
                }
        var pad = new Pad { End = end, Height = height, Top = top, Pieces = under.Count };
        var walkHeadings = new List<(Vector2 back, Vector2 dir)>();
        foreach (var u in under)
        {
            Vector2 dir = StairLayout.Forward(u.heading);
            if (walkHeadings.Exists(w => Vector2.Dot(w.dir, dir) > 0.99f && FloatBits.Abs(Vector2.Dot(u.back - w.back, dir)) < 0.1f))
                continue;
            walkHeadings.Add((u.back, dir));
            pad.Walk.Add((u.back, u.back + dir * u.depth));
        }
        float x0 = Mathf.Floor(minX / PadSpacing) * PadSpacing, z0 = Mathf.Floor(minZ / PadSpacing) * PadSpacing;
        int nx = Mathf.FloorToInt((maxX - x0) / PadSpacing + 1e-3f) + 1, nz = Mathf.FloorToInt((maxZ - z0) / PadSpacing + 1e-3f) + 1;
        // Each lattice point: its height (NaN off the pad) and its ground.
        var hs = new float[nx, nz];
        var gs = new float[nx, nz];
        var covered = new bool[nx, nz];
        // The road's own end where no walked piece stands over it: where the walker steps off the staircase onto its road.
        var roadsEnd = new List<(Vector2 at, float height)>();
        for (int ix = 0; ix < nx; ix++)
            for (int iz = 0; iz < nz; iz++)
            {
                float x = x0 + ix * PadSpacing, z = z0 + iz * PadSpacing;
                var q = new Vector2(x, z);
                bool onRoad = (q - end).sqrMagnitude <= disc * disc;
                if (!onRoad && useApron)
                    foreach (var t in threshold)
                    {
                        Vector2 d = q - t.edgeMid;
                        float along = Vector2.Dot(d, t.outDir), side = Vector2.Dot(d, t.rightDir);
                        if (along >= -1e-3f && along <= disc + 1e-3f && FloatBits.Abs(side) <= t.across * 0.5f + 1e-3f)
                        { onRoad = true; break; }
                    }
                float h = onRoad ? height : float.PositiveInfinity;
                bool underAPiece = false;
                foreach (var u in under)
                {
                    Vector2 d = q - u.back;
                    float along = Vector2.Dot(d, StairLayout.Forward(u.heading)), side = Vector2.Dot(d, StairLayout.Right(u.heading));
                    if (along >= -1e-3f && along <= u.depth + 1e-3f && FloatBits.Abs(side) <= u.across / 2f + 1e-3f) { h = Mathf.Min(h, u.height); underAPiece = true; }
                }
                if (onRoad && !underAPiece) roadsEnd.Add((q, h));
                covered[ix, iz] = underAPiece;
                hs[ix, iz] = float.IsPositiveInfinity(h) ? float.NaN : h;
                if (float.IsPositiveInfinity(h)) continue;
                gs[ix, iz] = ground(x, z);
            }
        for (int ix = 0; ix < nx; ix++)
            for (int iz = 0; iz < nz; iz++)
            {
                float h = hs[ix, iz];
                if (float.IsNaN(h)) continue;
                float g = gs[ix, iz];
                pad.MostCut = Mathf.Max(pad.MostCut, g - h);
                pad.MostFill = Mathf.Max(pad.MostFill, h - g);
                pad.Points.Add(new Vector2(x0 + ix * PadSpacing, z0 + iz * PadSpacing));
                pad.Heights.Add(h);
                pad.UnderAPiece.Add(covered[ix, iz]);
            }
        // Its own staircase's cuts (plan.Cuts: its covered rows', its guard's, its shaped rows' faces), as the writer takes them
        // (RoadTerrainModifier.CutAt, the writer's one composition: the lowest cut within reach, held at the walk floor,
        // StairStructures.CutFloor, the one hold of a cut under a walk): a lower cut beats the pad's fill. The pad's points off the
        // road's end may be left as the ground leaves them, and under a walked piece the walker
        // stands on the piece; but the road's own end, where the walker steps off onto the road, may not: a point of it left
        // more than a step under its height (StairLayout.Walkable) is dug away by its own staircase. The pad is refused, and
        // with it the staircase's road (RoadStairRuns.StartPads, RoadNetworkGenerator.RoadRefusal): its lay is rejected, never
        // kept over the hole. The same at a top and a foot.
        if (plan.Cuts.Count > 0 && roadsEnd.Count > 0)
        {
            StairStructures.WalkFloor walks = WalksOf(plan);
            foreach (var (q, h) in roadsEnd)
            {
                float cut = RoadTerrainModifier.CutAt(plan.Cuts, q, walks), built = cut < h ? cut : h;
                if (StairLayout.Walkable(built, h)) continue;
                why = FormattableString.Invariant($"{DugAway} at ({q.x:F1}, {q.y:F1}), {h - built:F2} m under it");
                return null;
            }
        }
        // The pad as it is stored, measured as every road's earthwork is: a point past the cap refuses the whole pad.
        Vector2? pastAt = null;
        RoadNetworkGenerator.Earthwork earth = RoadNetworkGenerator.EarthworkAcross(pad.ToPath(), q => ground(q.x, q.y), cap, q => pastAt ??= q);
        if (pastAt is Vector2 at)
        {
            why = FormattableString.Invariant($"{PastTheCap} at ({at.x:F1}, {at.y:F1}), {earth.Worst:F1} m");
            return null;
        }
        return pad;
    }

    /// <summary>The walks of <paramref name="plan"/>'s staircase as it will stand, for its cuts' floor (StairStructures.CutFloor).</summary>
    internal static StairStructures.WalkFloor WalksOf(StairPlan plan) =>
        new(new[] { StairRun.FromPlan(plan.Pieces.Count > 0 ? new Vector2(plan.Pieces[0].Position.x, plan.Pieces[0].Position.z) : default,
            new Vector2(plan.End.x, plan.End.z), RoadStairRuns.WidthOf(plan), plan) });

    /// <summary>Why a pad its own staircase's cuts take more than a step under its height is not laid, and its staircase's road
    /// refused (<see cref="PadUnder(StairPlan, RoadEndRing, bool, Func{float, float, float}, float, out string)"/>).</summary>
    public const string DugAway = "dug away by its own staircase's cuts";

    /// <summary>Why a pad past the earthwork cap is not laid (<see cref="PadUnder(StairPlan, RoadEndRing, bool, Func{float, float, float}, float, out string)"/>).</summary>
    public const string PastTheCap = "past the earthwork cap";
}
