using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Approach staircases laid with the roads (one owner): from a road's end at a location up (or down) to the flat apron the location
/// levels round its centre, climbing and coming down again over a crest or a valley between, crossing a dip within the walkway cap level, and
/// stopping where the ground to the apron is walkable.
/// </summary>
public static partial class RoadStairRuns
{
    /// <summary>It is aimed this far inside the edge of the location's flat ground.</summary>
    public const float ApronInset = 1f;

    /// <summary>How far onto a location's flat an approach staircase may come (<see cref="PastTheLip"/>): a piece.</summary>
    public const float LipReach = StairLayout.PieceRun;

    /// <summary>The road's end must stand this close to the ground the staircase starts from.</summary>
    public const float LocationFootTolerance = 0.5f;

    /// <summary>The ground an approach onto a Location the game placed after its roads was laid out on and its kit chooses its supports on
    /// (<see cref="PlanningGround"/>): the ground the location is expected to leave, over the ground as the locations placed first
    /// leave it (<see cref="GroundAt"/>): the owner's second source, for a location with no preload
    /// (<see cref="PlacedLocations.ExpectedGround"/>, the vertex-exact build).</summary>
    internal static Func<float, float, float> ApproachGround(Vector2 centre, float centreGround, IReadOnlyList<LevelOp>? ops, WorldGenerator world) =>
        PlacedLocations.ExpectedGround(centre, centreGround, ops, world);

    /// <summary>The flat a location levels: the widest one round its centre, or failing that the widest anywhere.</summary>
    internal static LevelOp? FlatOf(IReadOnlyList<LevelOp> ops) => Flat(ops);

    private static LevelOp? Flat(IReadOnlyList<LevelOp> ops)
    {
        LevelOp? flat = null;
        foreach (LevelOp op in ops)
        {
            if (op.Radius <= ApronInset) continue;
            if (flat == null || (op.Concentric && !flat.Value.Concentric)
                || (op.Concentric == flat.Value.Concentric && op.Radius > flat.Value.Radius)) flat = op;
        }
        return flat;
    }

    /// <param name="roadRefused">The road was tried first and refused: then stairs are
    /// laid even where the ends are level, of floors or up and over a ridge (at three caves a road could not reach,
    /// fall back to stairs, even if it uses level blocks).</param>
    private static string AimRefused(Vector2 roadEnd, float roadHeight, Vector2 target, float apron, bool roadRefused = false,
        float reach = RoadNetworkGenerator.PlacedLocationReach) =>
        Vector2.Distance(roadEnd, target) > reach ? "too far"
        : !roadRefused && FloatBits.Abs(apron - roadHeight) <= StairLayout.StairFitsFrom ? "level enough"
        : !RoadWater.BuiltDry(apron) ? "flat under water"
        : "";

    /// <summary>The chain's (<see cref="StairChain.CrestRise"/>).</summary>
    public const float CrestRise = StairChain.CrestRise;

    /// <summary>Nor nearer either end than this: a hump or dip at an end is the end's own step.</summary>
    public const float CrestFromEnd = 4f;

    /// <summary>The highest ground on the straight line from <paramref name="a"/> to
    /// <paramref name="b"/>, sampled every metre, when it stands <see cref="CrestRise"/> or
    /// more over both ends (a ridge: <c>crest</c> true), else the lowest when it lies that
    /// much under both (a valley), and <see cref="CrestFromEnd"/> or more from each end: a
    /// line a staircase, which only climbs, cannot take in one.</summary>
    internal static (Vector2 at, bool crest)? Turn(Vector2 a, Vector2 b, Func<float, float, float> ground) =>
        Turn(a, b, ground, out _);

    /// <param name="level">The lowest point of a valley the line crosses level, within the walkway cap: where the
    /// walkway is, once laid.</param>
    internal static (Vector2 at, bool crest)? Turn(Vector2 a, Vector2 b, Func<float, float, float> ground, out Vector2? level)
    {
        level = null;
        float length = Vector2.Distance(a, b);
        if (length < 2f * CrestFromEnd) return null;
        float ha = ground(a.x, a.y), hb = ground(b.x, b.y);
        var along = new List<(Vector2 p, float h)>();
        for (float d = CrestFromEnd; d <= length - CrestFromEnd; d += 1f)
        {
            Vector2 p = Vector2.Lerp(a, b, d / length);
            along.Add((p, ground(p.x, p.y)));
        }
        float high = along.Max(s => s.h), low = along.Min(s => s.h);
        bool crest = high >= Mathf.Max(ha, hb) + CrestRise;
        // The middle of a flat top or floor, not its edge.
        float extreme = crest ? high : low;
        var at = along.FindAll(s => FloatBits.Abs(s.h - extreme) <= 0.1f);
        Vector2 middle = at[at.Count / 2].p;
        // A valley within the walkway cap is crossed level, not down stairs to its floor and up again: the chain's one
        // rule (StairChain).
        if (!crest && StairChain.CrossesLevel(low, ha, hb))
        {
            if (StairChain.OverADip(low, ha, hb)) level = middle;
            return null;
        }
        return (middle, crest);
    }

    /// <summary>Where the walk to <paramref name="target"/> from <paramref name="roadEnd"/> stops
    /// needing stairs: back along the straight line from the target, every metre that rises or falls
    /// no more than <see cref="RoadPathfinder.StairMinGrade"/> is ground a player walks; the first that
    /// does not ends it. The target itself when the ground just before it is already too steep.</summary>
    internal static Vector2 FlatsFrom(Vector2 roadEnd, Vector2 target, Func<float, float, float> ground)
    {
        float length = Vector2.Distance(roadEnd, target);
        Vector2 flats = target;
        float last = ground(target.x, target.y);
        for (float d = 1f; d <= length; d += 1f)
        {
            Vector2 p = Vector2.Lerp(target, roadEnd, d / length);
            float h = ground(p.x, p.y);
            if (FloatBits.Abs(h - last) > RoadPathfinder.StairMinGrade) break;
            flats = p; last = h;
        }
        return Vector2.Distance(flats, target) < CrestFromEnd ? target : flats;
    }

    /// <summary>Why a join of two legs is not reached (<see cref="Join"/>): the second laid over the first.</summary>
    internal const string OverItsFirstLeg = "the second staircase laid over the first";

    /// <summary>One plan of two staircases that meet on a crest or in a valley, the first
    /// from the road's end, the second on to the landing: walked as one, road end to landing. Not reached where either is
    /// not, or where the second overlaps the first seen from above (<see cref="StairLayout.OverlapsItself"/>).</summary>
    internal static StairPlan Join(StairPlan up, StairPlan down, Vector3 landing, (Vector2 at, float y, float reach)? sharedFloorTurn = null)
    {
        var plan = new StairPlan
        {
            Kit = up.Kit,
            StartHeading = up.StartHeading,
            // Where the walk ends: the second's foot when it was laid from the landing up (over a
            // crest), else its top (out of a valley).
            EndHeading = down.Reversed ? StairLayout.Wrap(down.StartHeading + 180f) : down.EndHeading,
            Reached = up.Reached && down.Reached,
            Reason = !up.Reached ? "up to the crest: " + up.Reason : !down.Reached ? "down from the crest: " + down.Reason : "",
            MaxCut = Mathf.Max(up.MaxCut, down.MaxCut),
            Waypoints = up.Waypoints + down.Waypoints,
            Backtracks = up.Backtracks + down.Backtracks,
            Stairs = up.Stairs + down.Stairs,
            Landings = up.Landings + down.Landings,
            Turns = up.Turns + down.Turns,
            TurnSteps = up.TurnSteps + down.TurnSteps,
            OverlapTurnSteps = up.OverlapTurnSteps + down.OverlapTurnSteps,
            Switchbacks = up.Switchbacks + down.Switchbacks,
            Rise = landing.y - (up.End.y - up.Rise),
            // Each leg's own climb (its Rise, or the larger of its own legs' where it was joined too): what a player climbs on either.
            LegClimb = Mathf.Max(Mathf.Max(FloatBits.Abs(up.Rise), up.LegClimb), Mathf.Max(FloatBits.Abs(down.Rise), down.LegClimb)),
            WalkedLength = up.WalkedLength + down.WalkedLength,
            MaxFloat = Mathf.Max(up.MaxFloat, down.MaxFloat),
            MaxBuried = Mathf.Max(up.MaxBuried, down.MaxBuried),
            End = down.Reversed ? landing : down.End,
            // Its foot is the first's: the step sunk under it, and the ring at the road's end it met (RoadEndRing).
            SunkPieces = up.SunkPieces, SunkClearances = up.SunkClearances, Foot = up.Foot,
            Ring = up.Ring, RingStart = up.RingStart, SetOffBack = up.SetOffBack,
        };
        if (down.LastRowPieces >= 0)
        {
            plan.LastRowPieces = up.Pieces.Count + down.LastRowPieces; plan.LastRowPieceCount = down.LastRowPieceCount;
            plan.LastRowClearances = up.Clearances.Count + down.LastRowClearances; plan.LastRowClearanceCount = down.LastRowClearanceCount;
            plan.LastRowKind = down.LastRowKind; plan.LastRowStart = down.LastRowStart;
            plan.LastRowHeading = down.LastRowHeading; plan.LastRowHeight = down.LastRowHeight;
        }
        plan.Pieces.AddRange(up.Pieces); plan.Pieces.AddRange(down.Pieces);
        plan.Clearances.AddRange(up.Clearances); plan.Clearances.AddRange(down.Clearances);
        plan.Cuts.AddRange(up.Cuts); plan.Cuts.AddRange(down.Cuts);
        // The two legs are searched apart, each clear of itself only (StairLayout's search): the second over the first, seen
        // from above, is no way over the crest or out of the valley (StairLayout.OverlapsItself), and the join is not reached.
        if (plan.Reached && StairLayout.OverlapsItself(plan, up.Pieces.Count, sharedFloorTurn))
        {
            plan.Reached = false;
            plan.Reason = OverItsFirstLeg;
        }
        return plan;
    }

    /// <summary>
    /// Two legs over a crest that do not meet head-on (<paramref name="up"/> from the road's end to the crest, <paramref name="down"/>
    /// laid as it falls from the landing up to the first's top), joined where their flights pass instead, by the crest's one owner
    /// for a chain's two staircases (<see cref="JoinLow"/>, with its flat run where they pass: <see cref="PassingJoins"/>): each cut
    /// back to there and the join laid into the second, so the walk never climbs past where its legs pass to two tops side by
    /// side, up one and back down the other (in game: two flights in line over a spur, each turned at its top toward the crest
    /// point on the straight line, 2.6 m apart, the spur's ground standing over both exits). Copies of the two are joined, never
    /// the legs themselves (the generation's layouts are shared). Null where no join is laid and kept by <paramref name="usable"/>,
    /// which judges the whole walk as joined (<see cref="Join"/>, onto <paramref name="landing"/>).
    /// </summary>
    internal static StairPlan? JoinedWhereTheyPass(StairPlan up, StairPlan down, Vector3 landing, StairKit kit, Func<float, float, float> ground,
        Func<StairPlan, bool> usable)
    {
        if (!up.Reached || !down.Reached || up.Reversed || !down.Reversed) return null;
        StairPlan first = up.Copy(deepPieces: true), second = down.Copy(deepPieces: true);
        var pair = new RoadStairSpan { Plan = first, Kit = kit };
        if (!JoinLow(pair, second, kit, ground, Width, (p, _) => usable(Join(first, p, landing)), out _, turnsBack: true)) return null;
        return Join(first, second, landing);
    }

    /// <summary>Why a way over a crest laid as it falls is refused where its legs carry on the same way off the ridge
    /// (<see cref="LegsCarryOnTheSameWay"/>).</summary>
    internal const string BesideItselfTheSameWay = "up the crest and back down beside itself, its legs going on the same way";

    /// <summary>
    /// Whether a way over a crest whose second leg was laid as it falls (not head-on) goes on the same way on both sides of the ridge:
    /// walked up its first leg (<paramref name="roadEnd"/> to its top <paramref name="firstTop"/>) and down its second (its top
    /// <paramref name="secondTop"/> to <paramref name="landing"/>) on headings less than <see cref="StairChain.BackTrackYaw"/> apart, the
    /// chain's own bound for two flights facing the same way. Its tops met side by side, the walk up one and back down the other is a
    /// switchback the ridge does not need: refused, never laid (in game two flights in line over a spur, 2.7 degrees apart, and a
    /// one-stair climb off a road's end, 0.7 apart, go the same direction outside the ridge). Legs going off the ridge opposite
    /// ways (a turn of more than 180 less that bound, <see cref="StairChain.TurnsBack"/>), or anywhere between, are a ridge crossed
    /// and kept: there the stairs really do go opposite directions.
    /// </summary>
    internal static bool LegsCarryOnTheSameWay(Vector2 roadEnd, Vector2 firstTop, Vector2 secondTop, Vector2 landing) =>
        StairChain.FaceTheSameWay(StairLayout.Bearing(roadEnd, firstTop), StairLayout.Bearing(secondTop, landing));

    /// <summary>The ring at an approach's road end at path[<paramref name="endIndex"/>], <paramref name="end"/> (RoadEndRing):
    /// the road arriving on <paramref name="arriving"/> (read from the road as planned, ArrivingTravel), at
    /// <paramref name="height"/>, through where another road goes on past it.</summary>
    internal static RoadEndRing EndRing(List<Vector2> path, int endIndex, Vector2 end, float arriving, float height)
    {
        var back = new List<Vector2> { end };
        for (int i = endIndex + (endIndex == 0 ? 1 : -1); i >= 0 && i < path.Count; i += endIndex == 0 ? 1 : -1) back.Add(path[i]);
        return new RoadEndRing(end, arriving, height, RoadGoesOnPast(end, back));
    }

    /// <summary>What an approach staircase runs into, if anything: water, another
    /// location, its road away from its end, a road or staircase of the network, or its road's end's ring (RoadEndRing).</summary>
    /// <param name="meet">The road's end where the road ends on a staircase (its top or foot):
    /// the approach carries on from it, and the two touch there, as staircases meeting head-on
    /// may. Without it the frost cave above a 38 m staircase was refused "on another staircase"
    /// and nothing climbed its last 13 m (3712,3264).</param>
    internal static string LocationConflict(StairPlan plan, Vector2 centre, List<Vector2> path, int endIndex,
        Func<float, float, float> ground, WorldGenerator world, IReadOnlyList<RoadStairSpan> stairs, RoadRules rules, Vector2? meet = null, float? arriving = null,
        float? roadHeight = null, bool tally = true)
    {
        string conflict = Blocked(plan, world, out _, rules, centre, ground, keptGroundFirst: true) is string hit && hit != "" ? hit
            : OverRoad(plan, path, endIndex, endIndex, ground, world: world, rules: rules) ? OnItsRoad
            : OverStairs(plan, new List<RoadStairSpan>(stairs), meet) ? "on another staircase"
            : DuplicatesAWayIn(plan, centre, rules) ? BesideAnApproach
            : "";
        // Into its road's end's ring (RoadEndRing), where it meets the road, not a staircase: the road's travel and height there
        // as the caller read them from the road as planned (ArrivingTravel), else from the path and the ground.
        Vector2 end = path[endIndex];
        if (conflict == "" && meet == null && path.Count >= 2
            && EndRing(path, endIndex, end, arriving ?? ArrivingTravel(path, end, endIndex == 0), roadHeight ?? ground(end.x, end.y)).Intrudes(plan, out string piece, RoadEndRing.MetAtTop(plan)))
        {
            conflict = AcrossItsRoad;
            if (tally)
            {
                System.Threading.Interlocked.Increment(ref LocationChecksAcross);
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(FormattableString.Invariant($"[STAIRS] across its road: location check at ({end.x:F1}, {end.y:F1}) to {centre}: {piece}"));
            }
        }
        return conflict;
    }

    /// <summary>An approach refused for arriving as another way into its location does (<see cref="DuplicatesAWayIn"/>).</summary>
    internal const string BesideAnApproach = "another way into the location arrives this way";

    /// <summary>Why a staircase onto a Location is not built (<see cref="ClimbsUnderAPlayer"/>).</summary>
    internal const string UnderAPlayerRefusal = "climbs less than a player's height";

    /// <summary>Whether a staircase onto a Location climbs less than a player's height (<see cref="RoadRockPolicy.PlayerHeight"/>)
    /// from its foot to its top (<see cref="StairPlan.Rise"/>): then it is not built, and the road ends where it would have met it,
    /// on both ways a staircase is laid onto a Location: onto a placed Location's landing (RoadNetworkGenerator.PlanEntryFrom: the
    /// Location reached there where its target says network there arrives on it), a Location made ready from its predicted
    /// ground included (PlacedLocations.Predicted); wherever it
    /// starts, from the road's own end or carried on from the top of the road's own staircase (judged by its own climb from
    /// there). Its climb as built: the stairs its ends are finished with (a foot lowered, a
    /// climb on, a stair down its top steps down by, StairLayout.FinishTop, StairLayout.FinishFoot) and a join's flight counted as laid. A road's staircases between two of its
    /// stretches are not judged so: the road has no end there. Over a crest or through a valley (<see cref="Join"/>) its climb is
    /// the larger of its two legs' (<see cref="StairPlan.LegClimb"/>), not road end to landing: up 4 m and down 3 climbs 4.</summary>
    internal static bool ClimbsUnderAPlayer(StairPlan plan) => ClimbsUnderAPlayer(Climb(plan));

    /// <summary>A laid staircase's climb, up or down: its climb as built (<see cref="StairPlan.Rise"/>), over a crest or through a
    /// valley the larger of its two legs' (<see cref="StairPlan.LegClimb"/>). The one reading, for
    /// <see cref="ClimbsUnderAPlayer(StairPlan)"/> and <see cref="LoneShortFlight"/>.</summary>
    internal static float Climb(StairPlan plan) => Mathf.Max(FloatBits.Abs(plan.Rise), plan.LegClimb);

    /// <summary>Whether a climb of <paramref name="climb"/> m, up or down, is less than a player's height
    /// (<see cref="RoadRockPolicy.PlayerHeight"/>): the one rule, asked of a laid staircase's climb (<see cref="ClimbsUnderAPlayer(StairPlan)"/>)
    /// and, where none was laid out onto a placed Location, of the heights alone, the road's end against the target's ground
    /// (PlacedLocationShape.ArrivesNearby, on the arrival ladder's last resort, RoadNetworkGenerator.PlanEntryFrom). Over a
    /// crest its legs may climb more, known only once laid out: there a laid staircase is judged by its legs.</summary>
    internal static bool ClimbsUnderAPlayer(float climb) => FloatBits.Abs(climb) < RoadRockPolicy.PlayerHeight;

    /// <summary>Whether an approach staircase onto <paramref name="location"/> is a way in it has already: another way into that
    /// location arriving the same way (LocationWaysIn, the one owner). Refused, the next aim or start is tried, and where none is
    /// laid its road is a duplicate of that way, dropped (RoadNetworkGenerator.ReEndOnAWayIn).</summary>
    internal static bool DuplicatesAWayIn(StairPlan plan, Vector2 location, RoadRules rules) => LocationWaysIn.Joining(location, LocationWaysIn.Of(plan, location), out _, rules) != null;

    /// <summary>Where an approach's own road meets it (<see cref="StairRun.Ends"/>): of its two ends, the one away from the location
    /// at <paramref name="centre"/>. A later road to that location the same way is a duplicate of it (RoadNetworkGenerator.ReEndOnAWayIn).</summary>
    internal static Vector2 RoadEndOf(StairRun approach, Vector2 centre)
    {
        Vector2 from = approach.FromMeet ?? approach.From, to = approach.ToMeet ?? approach.To;
        return Vector2.Distance(from, centre) >= Vector2.Distance(to, centre) ? from : to;
    }

    /// <summary>Whether a road's end stands on a staircase: one of <paramref name="stairs"/>
    /// ends there, or a laid one has a walked piece within <see cref="OnStairReach"/>.</summary>
    internal static bool EndsOnStairs(Vector2 roadEnd, IReadOnlyList<RoadStairSpan> stairs)
    {
        foreach (RoadStairSpan s in stairs)
            if (Vector2.Distance(s.FromPoint, roadEnd) <= OnStairReach || Vector2.Distance(s.ToPoint, roadEnd) <= OnStairReach) return true;
        return StairStructures.PiecesNear(new Vector3(roadEnd.x, 0f, roadEnd.y), OnStairReach).Exists(p => p.Kind != StructurePieceKind.StairSupport);
    }

    private static RoadStairSpan Span(StairPlan plan, Vector2 roadEnd, float roadHeight, Vector2 target, float apron, StairKit kit, int endIndex)
    {
        Vector2 end = new Vector2(plan.End.x, plan.End.z);
        return plan.Reversed
            ? new RoadStairSpan { FromIndex = endIndex, ToIndex = endIndex, FromPoint = end, FromHeight = plan.End.y, ToPoint = target, ToHeight = apron, Kit = kit, Plan = plan }
            : new RoadStairSpan { FromIndex = endIndex, ToIndex = endIndex, FromPoint = roadEnd, FromHeight = roadHeight, ToPoint = end, ToHeight = plan.End.y, Kit = kit, Plan = plan };
    }

    /// <summary>
    /// Whether an approach staircase comes further onto a location's flat than its lip, where the level ground meets the slope
    /// (the one owner, for an apron, a raised landing and a cave's ledge alike): its top's exit edge, or any walked piece,
    /// deeper than <see cref="LipReach"/> inside it, by <paramref name="depth"/> (0 off the flat). It reaches the flat, not
    /// the location on it. Allowed 6 m onto an apron and, by its arrival reach (<see cref="LedgeReach"/>), anywhere on a
    /// raised landing, the staircase to the Mountain tower at -4801,1727 climbed on over its landing and ended 5.5 m from
    /// its centre, its top stair between the tower's own walls; the landing was level out to 10 m. The entrance pit in
    /// front of a cave is kept out of by the location's shape (<see cref="PlacedLocationShape.Allowed"/>).
    /// </summary>
    internal static bool PastTheLip(StairPlan plan, Func<Vector2, float> depth)
    {
        // The floor it finishes on, its landing-side row (its top climbing onto the flat, or its foot coming down onto it), may
        // stand on past the lip by its own depth: the way off the stairs onto the flat (in game: an approach to a cave at
        // 5708.8,3579.1 ended on a stair against the lip, with no floor to walk off it on; the last floor of an approach may stand
        // past the lip, onto the location's landing). So may the end rule's stair down off a top (StairLayout.AddDescent,
        // StepDownTop) or rows added below a descending foot (StairLayout.FinishFoot), which stand where that floor would: given
        // nothing, a short top onto Hildir's shelf at -2880,-5440 climbed one stair and its crest's stair down was refused "too far
        // onto the flat", the top laid a bare stair over the shelf.
        StairLayout.TerminalExit? exit = plan.Reversed ? null : StairLayout.Terminal(plan);
        List<StairPiece>? footRow = plan.Reversed ? StairLayout.FootRow(plan) : null;
        Vector3? endEdge = exit != null ? exit.Edge : StairLayout.WalkedFoot(plan);
        List<StairPiece>? endPieces = exit != null ? exit.Pieces : footRow;
        bool floorOut = exit != null
            ? exit.Pieces[0].Kind == StairPieceKind.Landing || exit.Descending
            : footRow is { Count: > 0 } && (footRow[0].Kind == StairPieceKind.Landing || plan.FootLowered > 0);
        bool Within(Vector2 p, bool last) => depth(p) <= LipReach + (last && floorOut ? StairLayout.PieceRun : 0f) + 0.01f;
        if (endEdge is Vector3 edge && !Within(new Vector2(edge.x, edge.z), true)) return true;
        foreach (StairPiece piece in plan.Pieces)
            if (piece.Walked && !Within(new Vector2(piece.Position.x, piece.Position.z), endPieces?.Contains(piece) == true))
                return true;
        return false;
    }

    /// <summary>Whether a point this deep onto a flat is within its lip: the layout's search keeps every piece's centre and its
    /// top's exit edge there, as the plan is refused past it (<see cref="PastTheLip"/>); kept to centres alone, a top centred
    /// 1-2 m onto the flat was found, then refused.</summary>
    internal static bool WithinLip(float depth) => depth <= LipReach + 0.01f;

    /// <summary>How deep inside an apron's edge a point stands (none off it).</summary>
    internal static Func<Vector2, float> ApronDepth(Vector2 centre, float radius) => p => radius - Vector2.Distance(p, centre);
}
