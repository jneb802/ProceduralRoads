using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public enum StairPieceKind
{
    Stair,    // one stone_stair: 2 m along, 1 m up
    Landing,  // one stone_floor_2x2, level with the top of the stair before it
    Filler,   // covers the wedge a turn leaves on its outside
    Support,  // stone_pillar stacked from under a piece down into the ground
}

/// <summary>One piece of a planned staircase. Position is the prefab's origin.</summary>
public sealed class StairPiece
{
    internal StairPiece Copy() => (StairPiece)MemberwiseClone();
    public StairPieceKind Kind;
    public string Prefab = "";
    public Vector3 Position;
    public float YawDegrees;
    /// <summary>A walked piece held out from a face, or part of what holds it, as a saved staircase's layout records it
    /// (the kits lay their own supports, StairSupport): a support so marked is clipped into the face beside its piece, not a
    /// column down to the ground.</summary>
    public bool Cantilevered;
    /// <summary>The turn its plan's stats (Turns, TurnSteps, OverlapTurnSteps) count with this piece: a wedge's first filler,
    /// a floor turned over a floor, a switchback's first floor. Its heading steps, and whether floor over floor; none if null.
    /// A piece cut away takes its turn out of the stats.</summary>
    internal (int Steps, bool Overlap)? Turn;
    /// <summary>The step sunk a whole rise under a staircase's foot (Emit's sunk foot): buried in the ground it comes up out
    /// of on purpose, never uncovered. Marked on the piece so a plan joined of two staircases (RoadStairRuns.Join) keeps the
    /// second's too, which its SunkPieces count does not reach.</summary>
    internal bool Sunk;
    /// <summary>Whether a player walks on this planned piece: a stair, a floor or a turn's filler (a block level with the floors),
    /// not a support, nor a sunk stair (<see cref="Sunk"/>, buried under the walk on purpose). The one answer (docs/OWNERS.md,
    /// Jobs), as <see cref="StructurePiece.Walked"/> for a laid piece.</summary>
    internal bool Walked => !Sunk && Kind is StairPieceKind.Stair or StairPieceKind.Landing or StairPieceKind.Filler;
}

/// <summary>
/// Space a walker on the stair needs clear of rock (its walking box): one stretch of a piece, its walking surface's width,
/// from just over its walking surface to <see cref="RoadRockPolicy.ClearanceHeight"/> above it (StairLayout.AddClearance). <see cref="Centre"/> and <see cref="Half"/> are in the
/// box's own frame, turned by <see cref="YawDegrees"/> (local +z along the walk).
/// </summary>
public readonly struct StairClearance
{
    public readonly Vector3 Centre;
    public readonly Vector3 Half;
    public readonly float YawDegrees;
    public readonly float Surface;

    public StairClearance(Vector3 centre, Vector3 half, float yawDegrees, float surface)
    {
        Centre = centre; Half = half; YawDegrees = yawDegrees; Surface = surface;
    }
}

/// <summary>
/// The top row of a staircase already laid, for another to carry on from: its
/// far edge (the snap edge the next piece's back edge meets), the heading it
/// walks and its walking surface there.
/// </summary>
public readonly struct StairContinuation
{
    public readonly Vector2 Edge;
    public readonly float Heading;
    public readonly float Height;
    public readonly StairPieceKind Kind;
    /// <summary>The rows of the laid level run a floor row ends, itself included (StairEnds.LevelRuns of the staircase laid):
    /// a staircase carried on from it walks that run on (StairLayout.PastARest); 1 where only the row is known, 0 off a stair.</summary>
    public readonly int Rows;

    public StairContinuation(Vector2 edge, float heading, float height, StairPieceKind kind, int rows = 1)
    {
        Edge = edge; Heading = heading; Height = height; Kind = kind; Rows = kind == StairPieceKind.Landing ? Math.Max(rows, 1) : 0;
    }

    /// <summary>The row's back edge: where it starts, a piece's run before its far edge.</summary>
    public Vector2 Start => Edge - StairLayout.Forward(Heading) * StairLayout.PieceRun;
}

public sealed class StairPlan
{
    /// <summary>Every field and new lists. Cache copies share immutable pieces; a tentative finish requests
    /// independent pieces too, so its callback cannot change the snapshot it may restore.</summary>
    internal StairPlan Copy(bool deepPieces = false)
    {
        var c = (StairPlan)MemberwiseClone();
        c.Pieces = deepPieces ? Pieces.ConvertAll(p => p.Copy()) : new List<StairPiece>(Pieces);
        c.Clearances = new List<StairClearance>(Clearances);
        c.Cuts = new List<Vector3>(Cuts);
        if (LipCuts != null) c.LipCuts = new List<Vector3>(LipCuts);
        if (LipFills != null) c.LipFills = new List<Vector3>(LipFills);
        return c;
    }

    /// <summary>Restore a tentative layout together with all its accounting and last-row metadata: every field of a deep
    /// copy of <paramref name="saved"/>, so every field is restored, including any added later (a copy by hand would miss
    /// one).</summary>
    internal void Restore(StairPlan saved)
    {
        StairPlan copy = saved.Copy(deepPieces: true);
        foreach (System.Reflection.FieldInfo field in s_fields) field.SetValue(this, field.GetValue(copy));
    }

    /// <summary>Every field of a plan, its lists' too (<see cref="Restore"/>).</summary>
    private static readonly System.Reflection.FieldInfo[] s_fields = typeof(StairPlan).GetFields(
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

    /// <summary>The <see cref="StairKit.Name"/> it is built of.</summary>
    public string Kit = "";
    /// <summary>Its pieces judged: all of them where last judged whole (RoadStairRuns.Usable), with what a finish adds and checks
    /// beside them (TopFits, FinishFootOntoNothing, RoadStairRuns.JudgedToo), never edited in place (a new array each time):
    /// what was added after, or before a finish and not by it, is judged as the lay leaves
    /// it (RoadStairRuns.AddedSinceJudgedFits). Null where it was never judged.</summary>
    internal StairPiece[]? Judged;
    /// <summary>The cuts its top was stopped at its landing's lip on (RoadStairRuns.LipCuts, also among
    /// <see cref="Cuts"/>), whose ground its top was finished and judged on; null where none.</summary>
    internal List<Vector3>? LipCuts;
    /// <summary>The small fills its top's end floor lands on with its lip cuts (RoadStairRuns.LipCuts: under a walk-off corner where the
    /// ground falls away, stored as mounds, StructureGround.Mound), whose ground its top was finished and judged on; null where none.</summary>
    internal List<Vector3>? LipFills;
    /// <summary>How wide it was laid (StairLayout's emission; 0 where not recorded, read as the staircases' width:
    /// RoadStairRuns.WidthOf).</summary>
    public float Width;
    /// <summary>The heading the climb sets off on from its foot, and the one it leaves its top on.</summary>
    public float StartHeading, EndHeading;
    public List<StairPiece> Pieces { get; private set; } = new();
    /// <summary>What must be clear of rock before the pieces go down.</summary>
    public List<StairClearance> Clearances { get; private set; } = new();
    /// <summary>Points where the ground covers a walking surface, each with the
    /// height (y) to lower the ground to: a small earthwork that exposes a
    /// buried stretch, applied as a level of radius <see cref="StairLayout.CutRadius"/>.</summary>
    public List<Vector3> Cuts { get; internal set; } = new();
    /// <summary>The deepest cut, metres.</summary>
    public float MaxCut;
    /// <summary>Rows laid in a terrace with a battered face beside them (StairLayout.Shape.cs).</summary>
    public int ShapedRows;
    /// <summary>Turn wedges cut out with a battered face round their fillers.</summary>
    public int ShapedWedges;
    public bool Reached;
    /// <summary>Refused after a search that reached (RoadStairRuns.LayOut, a cut past the terrain's cap): searched again relaxed it is refused the same.</summary>
    internal bool RefusedReached;
    /// <summary>Not what its first search gave: the full support check refused that one (<see cref="StairLayout.Searched"/>).</summary>
    internal bool FromUntrusted;
    /// <summary>Search steps the layout spent, every leg and backtrack together.</summary>
    public int Expansions;
    /// <summary>The total allowance a road staircase's layout was searched on (RoadStairRuns.LayOut: its key's, the record's
    /// share as RoadStairRuns.Plan gives it); 0 for a layout not searched so.</summary>
    public int Allowance;
    /// <summary>Times the search turned away a piece, a switchback or a finish only for how it arrives at a location's landing
    /// (StairLayout.ArrivalHeld; a root held to climb away from the location counts once): 0 where the hold never bore on it,
    /// so the same layout searched without it is searched the same way (RoadStairRuns.PlanPlacedLocationApproach lays
    /// it again not facing in only where it did).</summary>
    public int HeldToFace;
    /// <summary>Of the first pieces the search tried off its root, how many fitted (<see cref="FitOffRoot"/>) and how many
    /// were turned away for standing deeper in the ground than it allows (<see cref="BuriedOffRoot"/>): none fitted and some
    /// buried, a layout laid up from a location's landing was refused for burial at the point it was aimed at on the landing's
    /// lip (RoadStairRuns.BuriedAtItsAim).</summary>
    public int FitOffRoot, BuriedOffRoot;
    public string Reason = "";
    /// <summary>Not reached because its search ran out of budget (its leg's steps, the whole layout's, or the stall's
    /// steps with no nearer the goal), not because no piece fits: the same ground with more budget might reach.</summary>
    public bool OutOfBudget;
    /// <summary>True when the request ran downhill and was laid out from the other end.</summary>
    public bool Reversed;
    /// <summary>An approach searched to hug the slope, shaped outside the footprints (its refusals read the
    /// footprints alone).</summary>
    public bool HugApproach;
    /// <summary>Waypoints of the coarse route the search followed (1 when it went straight for the goal).</summary>
    public int Waypoints = 1;
    /// <summary>Times a leg was undone because the next one found nothing that fits.</summary>
    public int Backtracks;
    public int Stairs;
    /// <summary>The most stairs it climbs without a floor between (StairLayout.RestEveryMax is the aim).</summary>
    public int LongestFlight;
    public int Landings;
    public int Turns;
    /// <summary>Sum of every turn's size in 22.5 degree steps, switchbacks' half-turns left out.</summary>
    public int TurnSteps;
    /// <summary>The part of <see cref="TurnSteps"/> taken floor to floor, overlapping, with no filler.</summary>
    public int OverlapTurnSteps;
    /// <summary>Switchbacks laid: each 180 off two squares (its flight off the second square, Node.Back180).</summary>
    public int Switchbacks;
    /// <summary>Its climb as built: its top's height over its foot's, every piece of its
    /// ends counted (a foot lowered, a climb on, a stair down a top steps down by, a join's flight), as each adder and trim keeps
    /// it (Emit, AddFootStairs, the climb on, StepDownTop, a crest's stair down, LayJoin, JoinDown, TallyAway). Read by
    /// RoadStairRuns.ClimbsUnderAPlayer.</summary>
    public float Rise;
    /// <summary>Of a plan joined from two staircases over a crest or through a valley (RoadStairRuns.Join), the most either leg
    /// climbs, its own <see cref="Rise"/> (the joined plan's own Rise is its ends' difference, not either leg's climb); 0 for a
    /// plan laid as one.</summary>
    public float LegClimb;
    public float WalkedLength;
    /// <summary>Largest gap between a piece's underside and the ground below its centre, before supports.</summary>
    public float MaxFloat;
    /// <summary>Largest depth the ground stands above a walking surface anywhere it was sampled.</summary>
    public float MaxBuried;
    /// <summary>Its first walked piece is a floor (a pad at its foot).</summary>
    public bool StartsOnFloor;
    /// <summary>Searched down from the top of another staircase (StairLayout.BuildDown): its top is that one's top edge exactly,
    /// its foot (<see cref="Foot"/>) where the search reached the ground near the road.</summary>
    public bool BuiltDown;
    /// <summary>Its top carried on as a floor at a ridge's crest for another staircase to come down from (RoadStairRuns).</summary>
    public bool CrestFloored;
    /// <summary>Cut points of the level apron cut behind its foot where it stood against a bank (StairLayout.CutFootApron).</summary>
    public int FootApron;
    /// <summary>Pieces it set off back from its foot, more than StairLayout.FacingSteps off the road's travel, before
    /// one faced it (StairLayout.MostSetOffBack); 0 where it set off facing the road or was held to none.</summary>
    public int SetOffBack;
    /// <summary>Set once its top has been carried out over a lip and crested for a road (RoadStairRuns.TopOntoSurface):
    /// where the road starts past it, on the surface.</summary>
    public Vector3? TopCrested;
    /// <summary>Where a Location's ground meets the foot finished onto it (a staircase down onto the Location, its foot finished
    /// by RoadStairRuns.FinishLocationFoot): the finished foot's exit edge's middle, recorded as where the Location meets the staircase
    /// (StairRun.ToMeet); null where no finish was laid.</summary>
    public Vector2? LocationMeet;
    /// <summary>The sunk step under its foot: its pieces and clearances, first in the lists (0 when there is none).</summary>
    public int SunkPieces, SunkClearances;
    /// <summary>The height of the road its foot is met at on a stair sunk under it (StairLayout.FootToRoad, a foot carried to
    /// a crossing's end); null where its foot meets its road within a step.</summary>
    public float? SunkStairMeets;
    /// <summary>Where its first step's low edge is (its foot), when it has a sunk step under it.</summary>
    public Vector3? Foot;
    /// <summary>Stairs added down from its foot to its road (<see cref="StairLayout.LowerFoot"/>).</summary>
    public int FootLowered;
    /// <summary>How far its road's landing is raised to its foot where its foot kept the shorter flight (StairLayout.StairsDownTo:
    /// a leftover over a walker's step, up to half a rise); 0 where none is.</summary>
    public float FootRaised;
    /// <summary>Where along its road the foot kept on a raised landing stands (the path point its foot was laid from,
    /// RoadStairRuns.Lay): the key a road laid again with that foot's stair added names it by
    /// (RoadNetworkGenerator.WithStairsAdded); null where none is raised.</summary>
    public Vector2? FootRaisedAt;
    /// <summary>Level floors taken away at its foot and its top for the road to carry on over to the landing row kept next
    /// to its stair (<see cref="StairLayout.TrimEndFloors"/>, RoadStairRuns.CarryRoadOntoStairs); 0 where it kept them.</summary>
    public int FootFloorsTrimmed, TopFloorsTrimmed;
    public Vector3 End;
    /// <summary>The ring at the road's end the staircase was laid against (<see cref="RoadEndRing"/>): set off from it at its
    /// foot, or arrived on it at its top; null where its ends meet no road's end.</summary>
    public RoadEndRing? Ring;
    /// <summary>Where on its ring a staircase laid from a road's end set off: its first piece's back edge on the circle. The road's
    /// end is that point less its offset from the ring's centre wherever the foot is moved later (StairLayout.LowerFoot).</summary>
    public Vector2? RingStart;
    /// <summary>Where the last walked row begins in <see cref="Pieces"/> and <see cref="Clearances"/>,
    /// and what it is: what <see cref="StairLayout.StepDownTop"/> may replace.</summary>
    public int LastRowPieces = -1, LastRowClearances = -1, LastRowPieceCount, LastRowClearanceCount;
    public StairPieceKind LastRowKind;
    public Vector2 LastRowStart;
    public float LastRowHeading, LastRowHeight;
}

/// <summary>
/// Deterministic layout of a stone staircase between two points on the ground.
/// Pure logic: the game samples the ground and places the returned pieces.
///
/// Rules from a hand-built example:
///
/// * Every vanilla stair piece is 2 m long and rises 1 m, so a flight is
///   always a grade of 0.5. Ground gentler than that gets a level landing.
/// * Follow the contours: each step picks the heading, in the hammer's 22.5
///   degree steps, along which the ground best matches the piece, so on
///   ground steeper than 0.5 the stair crosses the slope instead of
///   climbing straight up it.
/// * Every turn pivots on the inside corner of the previous piece's top
///   edge, which opens a wedge on the outside that a filler covers. A pivot
///   on the outside corner always pushes the new piece's inside corner back
///   into the previous piece: the first two versions split turns into
///   convex (inside) and concave (outside) by the slope, and the outside-pivot
///   turns overlapped both ways round. The hand-built
///   examples pivot on the inside corner every time.
/// * The wedge of a 22.5 degree turn is filled with a 1 m stone block laid
///   flat at the old heading, level with the stair top (a hand-built switchback
///   example: less sticking out than a stair at the half angle, and it
///   stays on the hammer's grid). A 45 degree turn on a landing is filled
///   with a floor at the halfway heading.
/// * A turn may be any size on the hammer's grid (as long as the stair
///   corners snap as expected and the stairs don't overlap each other):
///   a stair up to two steps (45 degrees) off the stair
///   below it, four (90) off a flat run (a flat run is a stair run that does
///   not climb), three off a switchback. A landing
///   lines up with the stair below it, save as a staircase's last row, where it
///   meets a road or another flight: there it may turn off the stair as a stair
///   turns off it, up to four. Its wedge is filled with
///   flat pieces on the hammer's grid that <see cref="StairFiller"/> chooses
///   turn by turn: the fewest that cover it and show least. A single floor
///   at the half angle (33.75 degrees for a 67.5 degree turn) left the
///   wedge open and the junction did not connect up; a fan of 2x1 blocks
///   hinged on the inside corner covered it but stuck out.
/// * A switchback is a landing two lanes wide: the flight arrives on one
///   floor, a second floor lies beside it, and the next flight leaves that
///   one heading back the way it came. It is how a stair climbs ground too
///   steep to cross in one traverse: a through climb, one leg up from the pad
///   and the other down, never both flat. Nor does a chain of two staircases
///   double back alongside itself over a crest or through a pit
///   (<see cref="StairChain.BackTracks"/>).
/// * Every piece is held up as its kit lays it at first build (<see cref="StairSupport"/>): a wall under its downhill
///   half, an arch or corbel off the slope, or black marble's cornices; the search prices each piece by the same choice
///   and avoids a piece nothing within reach holds. A switchback's pad is priced by the steepness round it, so the search
///   turns on benches.
///
/// The search is best-first over whole pieces. A partial staircase is scored by
/// the length walked so far, how badly its pieces fit the ground, and how
/// often it turned, plus the least walking still needed: at least the
/// distance left, and at least two metres for every metre still to climb.
/// </summary>
public static partial class StairLayout
{
    [ThreadStatic] private static long s_ids;

    /// <summary>
    /// The version of this layout: how a staircase is searched and laid. Raised whenever a change would lay a run
    /// differently, so a later build can tell the runs an older layout laid (<see cref="StairRun.Layout"/>).
    /// <para>1: the first release's layout. 2: raised-landings checked over the complete walked surface. 3: a staircase meets
    /// its road's end on the ring round it (RoadEndRing), and an approach's arriving flight faces into its location
    /// (RoadStairRuns.IntoTheLocation). 4: a black marble piece whose cornice column would hang more than
    /// StairSupport.MostHungCourses courses over the first that touches the ground is refused (the game's support rule
    /// breaks it); an approach's arriving flight held within ArrivalSteps (90 degrees) of facing into its location, and
    /// one buried where it aims on the location's lip tried at the lip points beside it (RoadStairRuns.BuriedAtItsAim). 5: a
    /// road staircase starts at its first real stair: the level floors at its foot, and at its top past TopLandings, are
    /// road where the road can be carried over them (RoadStairRuns.CarryRoadOntoStairs). 6: an approach's foot on a location's
    /// landing gets a floor laid out onto the location's ground on its side facing the location where the step off it is not level
    /// but such a floor lands level (finished by the one foot owner, RoadStairRuns.FinishLocationFoot).</para>
    /// The one owner of the saved network (docs/OWNERS.md).
    /// </summary>
    public const int LayoutVersion = 6;

    /// <summary>The one owner of step and stair geometry (docs/OWNERS.md).</summary>
    public const float PieceRun = 2f;
    /// <summary>The one owner of step and stair geometry (docs/OWNERS.md).</summary>
    public const float PieceRise = 1f;

    /// <summary>The step between a staircase's headings: the hammer's, the one placeable heading step
    /// (<see cref="BridgeLayout.PlaceableHeadingStep"/>).</summary>
    public const float HeadingStep = BridgeLayout.PlaceableHeadingStep;
    /// <summary>
    /// A generated staircase keeps this close to the stretch of road it
    /// replaces, so it does not wander over its road or into the road's other
    /// staircases (much wider reaches the next switchback leg; much narrower
    /// fills a steep face with mini switchbacks).
    /// </summary>
    public const float CorridorHalfWidth = 10f;
    /// <summary>Waypoints taken from a followed line stand at least this far apart.</summary>
    public const float FollowSpacing = 6f;
    /// <summary>A staircase's ends line up with the road within this many heading steps (45 degrees).</summary>
    public const int AlignSteps = 2;
    /// <summary>How far a stair turns off the stair before it: up to 67.5 degrees, its wedge filled (the small
    /// turns 22.5, 45 and 67.5 stair to stair; 90 and more turn on a floor).</summary>
    public const int MaxStairTurnSteps = 3;
    /// <summary>How far a floor row turns off the stair row below it (0 to 90 degrees), only as a staircase's last row (where
    /// it meets a road or another flight), and how far a join between two staircases turns off a stair. Elsewhere a floor
    /// lines up with the stair below it (a landing turned 45 degrees off the stair below left a gap to the stair above) and
    /// turns floor over floor (<see cref="MaxFloorTurnSteps"/>). A stair leaving a 4 m floor row turns at most
    /// <see cref="MaxStairTurnSteps"/> (67.5 degrees, the most off a 4 m row); 90 off a floor is a flight set off a square's
    /// side (Node.OffSide).</summary>
    public const int MaxJoinTurnSteps = 4;
    /// <summary>How far one floor may turn off the floor before it. Floors overlap
    /// at a turn instead of leaving a wedge (unlike stairs, two flat stones
    /// can overlap, which looks better): they pivot on the outside corner. Without it
    /// a run of floors could only go straight, and a long gentle valley floor
    /// could only bend by climbing a stair.</summary>
    public const int MaxFloorTurnSteps = 2;
    /// <summary>A flight leaving a switchback bends at most one step off straight
    /// back (157.5 degrees): more leaves a wedge no filler covers.</summary>
    public const int MaxSwitchbackBendSteps = 1;
    public const int MaxPieces = 800;
    /// <summary>A run longer than this follows a coarse route (<see cref="StairRoute"/>), leg by leg
    /// through waypoints. Shorter runs are one search, which lays a better staircase where it can
    /// finish.</summary>
    public const float RouteBeyond = 120f;
    /// <summary>A waypoint is passed when an edge comes this close to it, at any height: the route's flex.</summary>
    public const float WaypointReach = 3.5f;
    /// <summary>A leg to an intermediate waypoint ends with its walking surface this close to the ground.</summary>
    public const float LegEndHeight = 1f;
    /// <summary>How many kept legs the search may undo when the next one finds nothing that fits.</summary>
    public const int MaxLegBacktrack = 4;
    public const int MaxExpansions = 100000;
    /// <summary>Done when the last edge is this close to the goal and within half a step of its height.
    /// Just under two pieces: at 2.5 m a stair a step from the top could overshoot it on every heading.</summary>
    public const float ReachRadius = 3.5f;
    public const float ReachHeight = 0.5f;
    /// <summary>A stair's clearance is cut into this many stretches along it, so it follows the steps up: one a cut point's
    /// spacing long (<see cref="CutSpacing"/>), 4 to a stair, each rising a quarter of its rise. With 2 a stretch's box reached
    /// 0.4 m under the walk at its high end, into the stair's body and the rock it lies on, and the carve took every chunk
    /// there whole.</summary>
    public const int ClearanceStretches = (int)(PieceRun / CutSpacing);

    /// <summary>Cost per metre the ground stands over a walking surface (worst sample):
    /// the earthwork that exposes it. Hugging is preferred to digging, so it costs
    /// more than floating.</summary>
    private const float BuriedWeight = 6f;
    private const float TurnWeight = 0.5f;
    /// <summary>A stair turned 67.5 degrees off the stair before costs this more: the sharpest small turn, laid where one
    /// fits, not chained into a curl where a switchback doubles back (three in a row turned a flight right round).</summary>
    private const float SharpTurnPrice = 3f;
    /// <summary>Cost added to a row that only clears its own lower walk via an arch overpass
    /// (<see cref="CanArchBridgeOwnWalk"/> / <see cref="CanBridgeRefusedCandidate"/>), so A* prefers clean side-by-side
    /// switchbacks on open slopes and reserves self-overpassing arch bridges for constrained geometry.</summary>
    private const float ArchOverpassPrice = 40f;
    /// <summary>Nor within this many pieces of the foot: how a staircase sets off from its road is the foot's to decide.</summary>
    private const int SharpTurnFromDepth = 3;

    private const float LandingWeight = 0.25f;
    /// <summary>Above 1 the search prefers pieces that get closer over a
    /// cheaper staircase it has not proved yet: weighted A*, which finds a
    /// good staircase in a few hundred steps instead of the best in thousands.</summary>
    private const float HeuristicWeight = 3f;
    /// <summary>A staircase that found no layout is searched once more, relaxed (<see cref="StairLayout.Relaxing"/>, Searched): its pieces may
    /// stand this many metres further from its corridor (<see cref="CorridorHalfFor"/>), it may go this many times as many steps no
    /// nearer the goal (Search), and its rows are scored at this heuristic weight (<see cref="RowHeuristic"/>).</summary>
    private const float RetryCorridorExtra = 10f;
    private const int RetryStallFactor = 3;
    private const float RetryHeuristic = 5f;
    /// <summary>A search on gentle going (rise over run at most <see cref="StopFlatRatio"/>) that after <see cref="StopFlatAt"/> pieces
    /// is still more than <see cref="StopFlatLeft"/> of its start's remaining walk from the goal is stopped as a stall
    /// (precision 0.975 on a held-out world).</summary>
    internal const float StopFlatRatio = 0.3f, StopFlatLeft = 0.5f;
    internal const int StopFlatAt = 3000;
    /// <summary>Whether a search climbing <paramref name="rise"/> over <paramref name="run"/> is on gentle going (<see cref="StopFlatRatio"/>).</summary>
    internal static bool FlatGoing(float rise, float run) => run > 0f && FloatBits.Abs(rise) <= StopFlatRatio * run;
    /// <summary>Whether a search on gentle going, <paramref name="expansions"/> pieces in, its closest <paramref name="left"/> from the
    /// goal against its start's <paramref name="startLeft"/>, is stopped as a stall.</summary>
    internal static bool StopsFlat(int expansions, float left, float startLeft) => expansions == StopFlatAt && left > StopFlatLeft * startLeft;
    /// <summary>
    /// A new piece may not overlap, seen from above, any piece laid before the
    /// previous one by more than this (pieces that merely touch are fine): an
    /// upper flight overlapping a lower one has nowhere for its supports to stand.
    /// </summary>
    internal const float OverlapTolerance = 0.1f;

    private sealed class Node
    {
        public Node? Parent;
        public StairPieceKind Kind;
        /// <summary>Centre of the edge this piece starts from (its foot), and the heading it walks.</summary>
        public Vector2 Start;
        public Vector2 Edge; // centre of the edge it ends on: the next piece starts here
        public float Heading;
        public float Height; // walking surface at Edge
        public int TurnSteps; // signed, relative to the parent; positive turns right
        /// <summary>0, or the side (+1 right, -1 left) a switchback's return lane lies on.</summary>
        public int Switchback;
        /// <summary>Where this step stands, for the check that the stair never runs into itself.</summary>
        public Vector2 Centre;
        public Vector2 Pivot;
        public int Depth;
        public long Id;
        /// <summary>Index of the waypoint this staircase is heading for.</summary>
        public int Goal;
        /// <summary>Turned on the outside corner (floor after floor): overlaps on the inside, no wedge to fill.</summary>
        public bool Overlaps;
        /// <summary>A row already laid that this staircase carries on from: the search's root, never emitted.</summary>
        public bool Placed;
        public float Cost;
        public float Score;
        public float Float;
        public float Buried;
        /// <summary>Its row is laid in a terrace cut into the ground with a battered face beside it
        /// (StairLayout.Shape.cs), not refused for lying buried.</summary>
        public bool Shaped;
        /// <summary>The wedge its turn opens is cut out with a battered face round its fillers.</summary>
        public bool WedgeShaped;
        /// <summary>StairLayout.Predict.cs: its shaped row's face (1) and its turn's wedge cut (2) not yet read:
        /// priced at their least until it comes off the queue (<see cref="Resolve"/>); the wedge's heading and floor kept for it.</summary>
        public byte Pending;
        public float CostBase;
        /// <summary>The wedge this row's turn opens at its start (<see cref="TurnSteps"/> steps, round <see cref="Pivot"/>): the
        /// heading it turns from and whether it turns off a floor, as whoever made the row found it (the search, a join, the
        /// gallery). Emitted from these (<see cref="Emit"/>), so a staircase turned round (<see cref="Reverse"/>) lays each
        /// wedge where its search tried it.</summary>
        public float WedgeFrom;
        public bool WedgeOffFloor;
        /// <summary>The wedge (<see cref="ClimbWedge"/>) kept as the climb fills it, from the lower piece toward
        /// the upper one, though the row was searched down: <see cref="WedgeFrom"/> the lower piece's climbing heading,
        /// <see cref="WedgeOffFloor"/> whether the lower piece is a floor, and the wedge turned <see cref="WedgeSteps"/>.</summary>
        public bool WedgeUp;
        /// <summary>The steps the wedge turns from <see cref="WedgeFrom"/>: <see cref="TurnSteps"/>, the other way round for a
        /// wedge kept as the climb fills it (<see cref="WedgeUp"/>) on a row searched down.</summary>
        public int WedgeSteps => WedgeUp ? -TurnSteps : TurnSteps;
        /// <summary>A switchback's pad (<see cref="Switchback"/>): the heading its rows lie along, square to the flight it was
        /// laid for (the search's <see cref="Expand"/>), whichever way the staircase is walked when it is emitted.</summary>
        public float PadHeading;
        /// <summary>Stairs climbed since the last floor (a rest, a turn's or a switchback's landing alike), and how many this
        /// run of stairs is due to climb before its next rest (<see cref="RestDueAt"/>).</summary>
        public int SinceRest, RestDue;
        /// <summary>Floors walked since the last stair, this one's included: the rows of the level run it ends (<see cref="PastARest"/>).</summary>
        public int Floors;
        /// <summary>The ground at that level run's first edge, the lowest under its rows so far and at its last edge: whether it carries the road
        /// over a dip (<see cref="PastARest"/>; the far side of the dip is judged when the run is finished).</summary>
        public float RunGround, RunLow, RunEnd;
        /// <summary>That level run's rows not over the dip (<see cref="OverTheDip"/>, judged from its first edge) one after another up to
        /// this one, and the most so far: the rows that walk a rest at most whatever the run crosses (<see cref="PastARest"/>).</summary>
        public int Beside, BesideMost;
        /// <summary>A stair laid in this layout up to this piece, this one included, or a laid row it carries on: until then a
        /// level run is not judged as a rest (<see cref="PastARestIn"/>), a layout with no stair being no staircase.</summary>
        public bool Stepped;
        /// <summary>Held to a facing (<see cref="Route.Facing"/>): pieces from the foot that set off back, more than
        /// <see cref="FacingSteps"/> off it, none facing it yet; -1 once one has (and with no facing).</summary>
        public int BackRun;
        /// <summary>Held to a facing: stairs climbed since the first piece that faced it (capped at
        /// <see cref="FirstFlightStairs"/>); -1 before one has.</summary>
        public int FacedStairs = -1;
        /// <summary>The foot's rule (<see cref="FootStep"/>): stairs climbed from the foot before the first turn back, up to
        /// <see cref="FirstFlightStairs"/>; that many (the whole first flight) on a
        /// piece past it, or on a row carried on from.</summary>
        public int FirstFlight = FirstFlightStairs;
        /// <summary>Stairs between the root and this piece, this one included, up to <see cref="ArrivalStairs"/>: a location's
        /// arrival held from the root (<see cref="Route.IntoLocationFromRoot"/>) is held until that many.</summary>
        public int Climbed;
        /// <summary>Composed turns: 0, or the hand (+1 right) this row leaves the square before it by
        /// from its side (the 90's move, <see cref="OffSide"/>); its <see cref="TurnSteps"/> are then the small turn off that side.</summary>
        public int OffSide;
        /// <summary>Composed turns: a stair leaving a 90's second square (90 + 90): the 180, spaced as a switchback is.</summary>
        public bool Back180;
        /// <summary>A parapet kit's 180 laid with its legs a half row apart (<see cref="SpacedSwitchbacks"/>): the join
        /// at this row's start is that half row between the 180's two squares, the kit's small piece (<see cref="StairKit.HalfFloor"/>)
        /// a lane each, laid along <see cref="SpacerHeading"/> behind the row's start (its <see cref="Pivot"/>, <see cref="SpacerAround"/>),
        /// whichever way the staircase was searched (<see cref="Reverse"/> carries it with the join).</summary>
        public bool Spaced;
        public float SpacerHeading;
        /// <summary>Whether an odd number of spaced 180s (<see cref="Spaced"/>) were laid on the way here: their half rows put the
        /// staircase a metre off the lattice the 4 m legs side by side lay on, within one <see cref="StateCell"/>, so <see cref="Key"/>
        /// tells the two apart (otherwise the spaced form's flight, the cheaper, takes the 4 m form's states and its dead end
        /// hides the 4 m form that fits). Always false for every other kit.</summary>
        public bool OffLattice;
        /// <summary>Its own level pieces' footprints as Emit lays them, made once for the rest judge (<see cref="StepFeet"/>); null
        /// until asked.</summary>
        public StairEnds.Foot[]? LevelFeet;
        /// <summary>Its own level pieces' joins onto the level run before them and each other (StairEnds.Joins), as index pairs
        /// from the run's first piece, made once for the rest judge (<see cref="PastARestIn"/>); null until asked.</summary>
        public (int i, int j)[]? LevelJoins;
        /// <summary>The rest judge's verdict on the level run it ends where a stair adding nothing level ends it
        /// (<see cref="PastARestIn"/>): 0 not judged yet, 1 within a rest, 2 past one.</summary>
        public sbyte RestEnded;
        /// <summary>Running AABB of <see cref="Centre"/> over this node and its non-root ancestors, for <see cref="CrossesItself"/>.</summary>
        public bool HasBounds;
        public float MinX, MaxX, MinZ, MaxZ;
        /// <summary><see cref="EarlierWedge"/>'s answer for this node (<see cref="WedgeOfIt"/>), kept with the width and the kit's
        /// fillers it was read for: the node's join fields are set before it is laid, so the same width and fillers give the same
        /// answer.</summary>
        public bool WedgeRead;
        public FillerPiece[]? WedgeOfIt;
        public float WedgeReadWidth;
        public FillerKind[]? WedgeReadKinds;
        /// <summary><see cref="WedgeOfIt"/> (<see cref="WedgePlacedFrom"/>) moved to <see cref="Pivot"/> by <see cref="StairFiller.At"/>,
        /// and each placed filler's centre, made where <see cref="CrossesItself"/> first reads them for this node.</summary>
        public FillerPiece[]? WedgePlaced;
        public Vector2[]? WedgeCentres;
        public FillerPiece[]? WedgePlacedFrom;
        /// <summary>Starting slot in <see cref="NodePool"/>'s flat <see cref="RoadRidges.Reading"/> slab for this row's
        /// readings (<see cref="RidgeOnItsWalk"/>); -1 until asked.</summary>
        public int ReadingSlot = -1;

        /// <summary>Every field as a new node has it (<see cref="NodePool"/> hands a node back so): a field added above is
        /// added here too (StairNodePoolTests reads every field).</summary>
        public void Reset()
        {
            Parent = null;
            Kind = default;
            Start = default;
            Edge = default;
            Heading = 0f;
            Height = 0f;
            TurnSteps = 0;
            Switchback = 0;
            Centre = default;
            Pivot = default;
            Depth = 0;
            Id = 0;
            Goal = 0;
            Overlaps = false;
            Placed = false;
            Cost = 0f;
            Score = 0f;
            Float = 0f;
            Buried = 0f;
            Shaped = false;
            WedgeShaped = false;
            Pending = 0;
            CostBase = 0f;
            WedgeFrom = 0f;
            WedgeOffFloor = false;
            WedgeUp = false;
            PadHeading = 0f;
            SinceRest = 0;
            RestDue = 0;
            Floors = 0;
            RunGround = 0f;
            RunLow = 0f;
            RunEnd = 0f;
            Beside = 0;
            BesideMost = 0;
            Stepped = false;
            BackRun = 0;
            FacedStairs = -1;
            FirstFlight = FirstFlightStairs;
            Climbed = 0;
            OffSide = 0;
            Back180 = false;
            Spaced = false;
            SpacerHeading = 0f;
            OffLattice = false;
            LevelFeet = null;
            LevelJoins = null;
            RestEnded = 0;
            HasBounds = false;
            MinX = 0f;
            MaxX = 0f;
            MinZ = 0f;
            MaxZ = 0f;
            WedgeRead = false;
            WedgeOfIt = null;
            WedgeReadWidth = 0f;
            WedgeReadKinds = null;
            WedgePlaced = null;
            WedgeCentres = null;
            WedgePlacedFrom = null;
            ReadingSlot = -1;
        }
    }

    /// <summary>The most search pieces a thread's pool keeps (<see cref="NodePool"/>): about 9.4 MB a worker. A layout that
    /// makes more makes the rest afresh. Measured over a whole generation in game: 1,446 of its 1,660 layouts made fewer pieces,
    /// the largest 593,587 (a pool with no cap would have kept about 85 MB on that worker).</summary>
    internal const int PooledNodes = 65536;

    /// <summary>
    /// A thread's staircase search pieces, kept between layouts: a layout takes its pieces from the pool (<see cref="Take"/>, each as new)
    /// and gives them all back as it ends (<see cref="Mark"/>, <see cref="Release"/>), up to <see cref="PooledNodes"/> kept.
    /// A layout's plan holds pieces, never nodes, so nothing a layout made is read after it ends.
    /// </summary>
    private sealed class NodePool : RoadNetworkGenerator.GenerationScratch
    {
        [ThreadStatic] private static NodePool? t_pool;
        private Node[] m_nodes = new Node[1024];
        private int m_made, m_used;
        private RoadRidges.Reading[] m_readings = Array.Empty<RoadRidges.Reading>();
        private int m_readingUsed;
        private int m_groundGen;
        private Func<float, float, float>? m_lastGround;

        /// <summary>A node as new: this thread's next pooled one, else a new one. A pool the generation's end released
        /// (GenerationScratch.ReleaseAll: its nodes dropped) is none until the next layout's <see cref="Mark"/> makes a new one.</summary>
        public static Node Take()
        {
            NodePool? pool = t_pool;
            if (pool == null || pool.Released) return new Node();
            if (pool.m_used < pool.m_made)
            {
                Node reused = pool.m_nodes[pool.m_used++];
                reused.Reset();
                return reused;
            }
            if (pool.m_made >= PooledNodes) return new Node();
            if (pool.m_made == pool.m_nodes.Length)
                Array.Resize(ref pool.m_nodes, pool.m_nodes.Length == 0 ? 1024 : Math.Min(PooledNodes, pool.m_nodes.Length * 2));
            Node made = new Node();
            pool.m_nodes[pool.m_made++] = made;
            pool.m_used++;
            return made;
        }

        private static NodePool EnsurePool()
        {
            if (t_pool == null || t_pool.Released) t_pool = new NodePool();
            NodePool pool = t_pool;
            if (pool.m_readingUsed < s_ridgeRowSlots)
            {
                if (pool.m_readings.Length < s_ridgeRowSlots)
                    Array.Resize(ref pool.m_readings, Math.Max(1024, s_ridgeRowSlots));
                pool.m_readingUsed = s_ridgeRowSlots;
            }
            return pool;
        }

        /// <summary>This thread's flat reading slab and current ground generation id; slots <c>0..s_ridgeRowSlots-1</c>
        /// are reserved for the candidate row's scratch readings.</summary>
        public static RoadRidges.Reading[] GetReadingSlab(Func<float, float, float> ground, out int groundId)
        {
            NodePool pool = EnsurePool();
            if (!ReferenceEquals(ground, pool.m_lastGround))
            {
                pool.m_lastGround = ground;
                pool.m_groundGen++;
            }
            groundId = pool.m_groundGen;
            return pool.m_readings;
        }

        /// <summary>Reserve <paramref name="count"/> cleared slots in this thread's flat reading slab for a search node.</summary>
        public static RoadRidges.Reading[] AllocReadings(int count, out int slot)
        {
            NodePool pool = EnsurePool();
            slot = pool.m_readingUsed;
            int need = slot + count;
            if (need > pool.m_readings.Length)
            {
                int next = pool.m_readings.Length == 0 ? 1024 : pool.m_readings.Length * 2;
                while (next < need) next *= 2;
                Array.Resize(ref pool.m_readings, next);
            }
            pool.m_readingUsed = need;
            for (int i = 0; i < count; i++) pool.m_readings[slot + i].Clear();
            return pool.m_readings;
        }

        /// <summary>A layout begins on this thread: where its nodes and readings start in the pool, to give back by <see cref="Release"/>.
        /// The pool is made here.</summary>
        public static (int Nodes, int Readings) Mark()
        {
            NodePool pool = EnsurePool();
            pool.m_lastGround = null;
            pool.m_groundGen++;
            return (pool.m_used, pool.m_readingUsed);
        }

        /// <summary>The layout begun at <paramref name="mark"/> ended: its nodes and reading slab slots (and any layout's within it)
        /// are free, and node reference fields are cleared so pooled slots never pin unpooled ancestor chains.</summary>
        public static void Release((int Nodes, int Readings) mark)
        {
            if (mark.Nodes >= 0 && t_pool is NodePool pool && mark.Nodes <= pool.m_used)
            {
                for (int i = mark.Nodes; i < pool.m_used; i++)
                {
                    Node n = pool.m_nodes[i];
                    n.Parent = null;
                    n.LevelFeet = null;
                    n.LevelJoins = null;
                    n.WedgeOfIt = null;
                    n.WedgeReadKinds = null;
                    n.WedgePlaced = null;
                    n.WedgeCentres = null;
                    n.WedgePlacedFrom = null;
                }
                pool.m_used = mark.Nodes;
                if (mark.Readings >= s_ridgeRowSlots && mark.Readings <= pool.m_readingUsed)
                {
                    pool.m_readingUsed = mark.Readings;
                    int cap = PooledNodes * s_ridgeRowSlots;
                    if (mark.Readings == s_ridgeRowSlots && pool.m_readings.Length > cap)
                        Array.Resize(ref pool.m_readings, cap);
                }
            }
        }

        internal static void DropThread() => t_pool?.Clear();

        /// <summary>Nodes this thread's pool keeps (GenerationMemoryTests reads it by reflection, so no member search sees it).</summary>
        public static int Kept => t_pool?.m_made ?? 0;

        internal override void Clear()
        {
            m_nodes = Array.Empty<Node>();
            m_made = m_used = 0;
            m_readings = Array.Empty<RoadRidges.Reading>();
            m_readingUsed = 0;
            m_lastGround = null;
        }
    }

    /// <summary>A staircase from <paramref name="from"/> to <paramref name="to"/>, built
    /// of <paramref name="kit"/> (stone when none is given), searching at most
    /// <paramref name="maxExpansions"/> pieces per leg before giving up.
    /// <paramref name="arriving"/> and <paramref name="leaving"/>: the heading a
    /// road arrives at <paramref name="from"/> on and leaves <paramref name="to"/>
    /// on, if any. The staircase then sets off and finishes within
    /// <see cref="AlignSteps"/> of them, turning or switching back on the way
    /// as it must (a mini switchback at the end so the direction of the road mostly lines up with the direction of
    /// the stairs; a staircase free to start any way went back over the road
    /// it started from).</summary>
    /// <paramref name="corridor"/>: a line from <paramref name="from"/> to
    /// <paramref name="to"/> the staircase follows, through its points as
    /// waypoints, every piece within <see cref="CorridorHalfWidth"/> of it, if
    /// given: the stretch of road a generated staircase replaces, where the
    /// road's own search found the climb.
    /// <paramref name="maxBuried"/>: deepest the ground may stand over a walking
    /// surface on any piece (<see cref="StairCover.RoadStaircase"/> unless asked otherwise).
    /// <paramref name="arriveWithin"/>: the staircase may finish anywhere this close to
    /// <paramref name="to"/>, meeting the ground where it does, not at <paramref name="to"/>'s height:
    /// for an area to reach, such as the ledge in front of a cave, which whole-metre steps
    /// from the road's height could not meet at one point.
    /// <paramref name="allowed"/>: where a piece's centre may stand at all (round a cave's rock, say).
    /// <paramref name="exitAllowed"/>: where the top's exit edge, half a piece past its centre, may finish.
    /// <paramref name="after"/>: the top row of a staircase already laid at <paramref name="from"/>. Climbing on
    /// from it, the staircase carries on as that one would have: its first piece's back edge on the row's far
    /// edge at its walking height, turning off it as any piece off the one below (inside-corner pivot, filler,
    /// no switchback straight off it), and no sunk foot (MountainCave02 -2560,1536: the final staircase builds off the snap
    /// points of what is already there). Laid
    /// down to it (its goal below the row), it finishes head-on at the row, facing back along it.
    /// <paramref name="intoLocation"/>: <paramref name="to"/> is a location's landing, and this the point a walker coming onto it
    /// faces (RoadStairRuns.IntoTheLocation): the flight that arrives there faces it, climbing or coming down
    /// (<see cref="ArrivalHeld"/>), in place of <paramref name="leaving"/>.
    /// <paramref name="onLanding"/>: the location's landing a top climbing to it arrives on (RoadStairRuns.PlanPlacedLocationApproach):
    /// it is aimed at <paramref name="to"/>, but finishes as soon as it steps onto the landing, however far from its aim
    /// (<see cref="Arrived"/>).
    /// <paramref name="answers"/>: what holds up each piece, as already chosen on this ground by its caller's other layouts
    /// (<see cref="StairSupport.Answers"/>: RoadStairRuns.Plan, a road's stretch's), asked of it rather than chosen again;
    /// none, each piece's chosen afresh. The plan is the same either way.
    /// <paramref name="plain"/>: this same call's layout as it was laid with its relaxed retry skipped (<see cref="SkipRelaxedRetry"/>):
    /// taken as its first search, not searched again.
    public static StairPlan Build(Vector2 from, Vector2 to, Func<float, float, float> ground, float width = StairWidth.TwoStairsMetres, StairKit? kit = null,
        int maxExpansions = MaxExpansions, float? arriving = null, float? leaving = null, IReadOnlyList<Vector2>? corridor = null,
        int totalExpansions = int.MaxValue, int stallExpansions = int.MaxValue, int topLandings = 0, bool sunkFoot = false,
        float maxBuried = StairCover.RoadStaircase, float? arriveWithin = null, Func<Vector2, bool>? allowed = null, float? footHeight = null,
        StairContinuation? after = null, bool relayPads = true, float? facing = null, float? topFacing = null,
        SurfaceRule? surfaceAllowed = null, Func<Vector2, bool>? exitAllowed = null, RoadEndRing? ring = null, Vector2? intoLocation = null,
        Func<Vector2, bool>? onLanding = null, StairSupport.Answers? answers = null, float? intoHeading = null, int? restFloors = null, StairPlan? plain = null)
    {
        // The one way a layout is searched (Searched): trusting the kit and read with the full check, retried relaxed.
        return Searched(_ => (from, to), width, kit ?? StairKit.Stone, ground, answers, maxExpansions, totalExpansions,
            (given, most, total) => BuildPads(from, to, ground, width, kit, most, arriving, leaving, corridor, total, stallExpansions,
                topLandings, sunkFoot, maxBuried, arriveWithin, allowed, footHeight, after, relayPads, facing, topFacing, surfaceAllowed, exitAllowed,
                ring, intoLocation, onLanding, given, intoHeading, restFloors), plain);
    }

    /// <summary>
    /// The one way every staircase layout is searched, a climb searched up from its foot (<see cref="Build"/>) and a flight
    /// searched down from a top (<see cref="BuildDown"/>) alike. <paramref name="search"/>
    /// lays it once with the answers, the expansions per leg and the expansions in all it is given.
    /// Searched trusting the kit within StairSupport.TrustedInside, then every walking piece of the layout
    /// read with the full support check once (<see cref="PlanHeld"/>, between the ends <paramref name="ends"/> reads off it;
    /// not stone's, whose trusted search is the full check);
    /// one it refuses rejects the layout, searched again untrusted, with no answers kept from the trusted search.
    /// Each search that found no layout, at any width, is laid
    /// again with the round's relaxed search (corridorN, stallN, heurN); laid, that one is kept.
    /// </summary>
    private static StairPlan Searched(Func<StairPlan, (Vector2 from, Vector2 to)> ends, float width, StairKit kit, Func<float, float, float> ground,
        StairSupport.Answers? answers, int maxExpansions, int totalExpansions, Func<StairSupport.Answers?, int, int, StairPlan> search, StairPlan? plain = null)
    {
        StairPlan Retried(StairSupport.Answers? given, StairPlan? first = null)
        {
            StairPlan plan = first ?? search(given, maxExpansions, totalExpansions);
            if (plan.Reached || StairLayout.Relaxing || StairLayout.SkipRelaxedRetry) return plan;
            System.Threading.Interlocked.Increment(ref s_relaxedRetries);
            StairLayout.Relaxing = true;
            string? modWas = t_searchMod;
            t_searchMod = modWas + "L1";
            try
            {
                int div = Math.Max(1, StairLayout.RelaxedBudgetDivisor);
                int relaxedTotal = Math.Max(1, totalExpansions / div);
                int relaxedLeg = Math.Min(Math.Max(1, maxExpansions / div), relaxedTotal);
                StairPlan relaxed = search(given, relaxedLeg, relaxedTotal);
                relaxed.Expansions += plan.Expansions;
                return relaxed.Reached ? relaxed : plan;
            }
            finally { StairLayout.Relaxing = false; t_searchMod = modWas; }
        }
        StairPlan trusted = Retried(answers, plain);
        if (!trusted.Reached) return trusted;
        // Every reached trusted layout (Stone and BlackMarble alike) is verified once untrusted by PlanHeldWhy because trusted
        // search screens supports with coarse ±0.9*half edge reads (StairSupport.ChooseWalk).
        System.Threading.Interlocked.Increment(ref s_planHeldReads);
        var (from, to) = ends(trusted);
        if (PlanHeldWhy(from, to, width, trusted, kit, ground) is not string caught) return trusted;
        System.Threading.Interlocked.Increment(ref s_trustRejects);
        if (RoadNetworkGenerator.RoadsLog) s_trustCatches.AddOrUpdate(kit.Name + " " + caught, 1, (_, n) => n + 1);
        StairLayout.Untrusted = true;
        string? untrustedWas = t_searchMod;
        t_searchMod = untrustedWas + "L2";
        try
        {
            StairPlan full = Retried(null);
            full.Expansions += trusted.Expansions;
            full.FromUntrusted = true;
            return full;
        }
        finally { StairLayout.Untrusted = false; t_searchMod = untrustedWas; }
    }

    /// <summary>Trusted layouts the full support check rejected (each searched again untrusted; Build and
    /// BuildDown alike, Searched).</summary>
    private static int s_trustRejects;
    internal static int TrustRejects => s_trustRejects;
    /// <summary>Trusted layouts read with the full support check (<see cref="PlanHeld"/>, Searched): every kit's but stone's.</summary>
    private static int s_planHeldReads;
    internal static int PlanHeldReads => s_planHeldReads;
    /// <summary>Measuring: staircases searched again relaxed after finding no layout (Searched: Build and BuildDown).</summary>
    private static int s_relaxedRetries;
    internal static int RelaxedRetries => s_relaxedRetries;

    /// <summary>Whether the full support check (StairSupport.Choose, untrusted) holds every walking piece of a layout as the
    /// search judged it, on the ground it was searched on: a wide staircase's row as one walk across its lanes (StairLanes, as
    /// the search's SupportWalk at its width), every other piece (a wedge's filler) by itself.</summary>
    internal static bool PlanHeld(Vector2 from, Vector2 to, float width, StairPlan plan, StairKit kit, Func<float, float, float> ground) =>
        PlanHeldWhy(from, to, width, plan, kit, ground) == null;

    /// <summary><see cref="PlanHeld"/>, saying what it refused (null where it holds): a row or a single piece, the support style
    /// it was refused in, and its underside's height over the ground at its middle in whole metres. The class is log only
    /// (the search counters, the safety-net catch log); the verdict is PlanHeld's.</summary>
    private static string? PlanHeldWhy(Vector2 from, Vector2 to, float width, StairPlan plan, StairKit kit, Func<float, float, float> ground)
    {
        StairRun run = StairRun.FromPlan(from, to, width, plan, kit);
        var walks = new List<StairSupport.Walk>();
        foreach (StructurePiece p in run.Pieces)
            if (StairSupport.WalkOf(p, kit) is StairSupport.Walk w) walks.Add(w);
        static string Said(string what, StairSupport.Walk w, StairSupport.Choice c, Func<float, float, float> ground)
        {
            Vector2 mid = w.At(w.Depth / 2f, 0f);
            return FormattableString.Invariant($"{what} {c.Style} {Mathf.FloorToInt(w.Underside - ground(mid.x, mid.y))}m");
        }
        var inRow = new bool[walks.Count];
        foreach (List<int> row in StairLanes.Rows(walks, width))
        {
            foreach (int i in row) inRow[i] = true;
            StairSupport.Walk joined = StairLanes.Joined(walks, row);
            StairSupport.Choice c = StairSupport.Choose(kit, joined, ground);
            if (c.Refused) return Said("row", joined, c, ground);
        }
        for (int i = 0; i < walks.Count; i++)
        {
            if (inRow[i]) continue;
            StairSupport.Choice c = StairSupport.Choose(kit, walks[i], ground);
            if (c.Refused) return Said("piece", walks[i], c, ground);
        }
        return null;
    }

    private static StairPlan BuildPads(Vector2 from, Vector2 to, Func<float, float, float> ground, float width, StairKit? kit,
        int maxExpansions, float? arriving, float? leaving, IReadOnlyList<Vector2>? corridor,
        int totalExpansions, int stallExpansions, int topLandings, bool sunkFoot,
        float maxBuried, float? arriveWithin, Func<Vector2, bool>? allowed, float? footHeight,
        StairContinuation? after, bool relayPads, float? facing, float? topFacing,
        SurfaceRule? surfaceAllowed, Func<Vector2, bool>? exitAllowed, RoadEndRing? ring, Vector2? intoLocation,
        Func<Vector2, bool>? onLanding, StairSupport.Answers? answers, float? intoHeading, int? restFloors)
    {
        StairPlan plan = BuildOnce(from, to, ground, width, kit, maxExpansions, arriving, leaving, corridor, totalExpansions, stallExpansions,
            topLandings, sunkFoot, maxBuried, arriveWithin, allowed, footHeight, after, stairFirst: false, facing, topFacing, surfaceAllowed, exitAllowed, ring, intoLocation, onLanding, answers, intoHeading, restFloors);
        // Started on a pad of floors from the ground: laid again coming up out of the ground on a stair, and that kept
        // where it reaches. A pad stays only where nothing else does. Two floors laid off a road's end and turned off
        // square stood a step proud of the road (at the foot of Hildir's cave's approach at 1641,790 and at 6497,-1497: stairs out
        // of the road on the flight's heading, turning on the stairs, join better than two starter blocks or a turn at the bottom).
        // The stair first may set off a step further off the
        // road's heading than a floor (Route.StairFirst). Not where its foot meets another staircase head-on (relayPads
        // false): the two would run into each other.
        // Not laid down from its top (Reversed): its foot is where it comes down, often onto another staircase's (a gully's floor).
        if (relayPads && plan.Reached && !plan.Reversed && plan.StartsOnFloor && sunkFoot && !after.HasValue)
        {
            StairPlan stair = BuildOnce(from, to, ground, width, kit, maxExpansions, arriving, leaving, corridor, totalExpansions, stallExpansions,
                topLandings, sunkFoot, maxBuried, arriveWithin, allowed, footHeight, after, stairFirst: true, facing, topFacing, surfaceAllowed, exitAllowed, ring, intoLocation, onLanding, answers, intoHeading, restFloors);
            stair.Expansions += plan.Expansions;
            stair.HeldToFace += plan.HeldToFace;
            if (stair.Reached) return stair;
            plan.Expansions = stair.Expansions;
            plan.HeldToFace = stair.HeldToFace;
        }
        return plan;
    }

    private static StairPlan BuildOnce(Vector2 from, Vector2 to, Func<float, float, float> ground, float width, StairKit? kit,
        int maxExpansions, float? arriving, float? leaving, IReadOnlyList<Vector2>? corridor,
        int totalExpansions, int stallExpansions, int topLandings, bool sunkFoot,
        float maxBuried, float? arriveWithin, Func<Vector2, bool>? allowed, float? footHeight,
        StairContinuation? after, bool stairFirst, float? facing, float? topFacing, SurfaceRule? surfaceAllowed,
        Func<Vector2, bool>? exitAllowed, RoadEndRing? ring, Vector2? intoLocation, Func<Vector2, bool>? onLanding, StairSupport.Answers? answers,
        float? intoHeading, int? restFloors)
    {
        // The search's pieces go back to this thread's pool as the layout ends: none outlives it (its plan holds pieces, not nodes).
        // An approach (kept off earthwork) where staircases hug the slope is shaped outside the footprints.
        Func<Vector2, float, bool>? hugWas = t_hugApproach;
        t_hugApproach = HugApproachFootprint(from, to, maxBuried);
        var pooled = NodePool.Mark();
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        int againBefore = t_searchedAgain;
        try
        {
            StairPlan plan = BuildOnceBody(from, to, ground, width, kit, maxExpansions, arriving, leaving, corridor, totalExpansions, stallExpansions,
                topLandings, sunkFoot, maxBuried, arriveWithin, allowed, footHeight, after, stairFirst, facing, topFacing, surfaceAllowed,
                exitAllowed, ring, intoLocation, onLanding, answers, intoHeading, restFloors);
            if (RoadNetworkGenerator.RoadsLog) RecordSearch(plan, began, t_searchedAgain - againBefore, stairFirst, kit ?? StairKit.Stone);
            return plan;
        }
        finally { NodePool.Release(pooled); t_hugApproach = hugWas; }
    }

    private static StairPlan BuildOnceBody(Vector2 from, Vector2 to, Func<float, float, float> ground, float width, StairKit? kit,
        int maxExpansions, float? arriving, float? leaving, IReadOnlyList<Vector2>? corridor,
        int totalExpansions, int stallExpansions, int topLandings, bool sunkFoot,
        float maxBuried, float? arriveWithin, Func<Vector2, bool>? allowed, float? footHeight,
        StairContinuation? after, bool stairFirst, float? facing, float? topFacing, SurfaceRule? surfaceAllowed,
        Func<Vector2, bool>? exitAllowed, RoadEndRing? ring, Vector2? intoLocation, Func<Vector2, bool>? onLanding, StairSupport.Answers? answers,
        float? intoHeading, int? restFloors)
    {
        // Laid up from the location (its landing below the road), its root faces away from it as a road's leaving is held
        // (ArrivalSteps), and further, through its arriving stairs (ArrivalHeld); climbing to it, its top faces it from where it ends.
        if (intoLocation.HasValue && ground(to.x, to.y) < ground(from.x, from.y)) leaving = intoHeading ?? Bearing(to, intoLocation.Value);
        if (after.HasValue)
        {
            from = after.Value.Edge;
            arriving = after.Value.Heading;
        }
        kit ??= StairKit.Stone;
        if (width < PieceRun - 0.01f) throw new ArgumentOutOfRangeException(nameof(width), "A stair is at least one piece (2 m) wide.");
        var plan = new StairPlan { Kit = kit.Name };
        List<Vector2>? line = corridor == null ? null : new List<Vector2>(corridor);
        if (ground(to.x, to.y) < ground(from.x, from.y))
        {
            (from, to) = (to, from);
            line?.Reverse();
            plan.Reversed = true;
            // Climbed the other way: it sets off back along the road that left the
            // top, and finishes facing back down the road that arrived at the foot.
            (arriving, leaving) = (leaving.HasValue ? Wrap(leaving.Value + 180f) : null, arriving.HasValue ? Wrap(arriving.Value + 180f) : null);
            // Its top meets the row head-on: floors carried on past it would lie on the row.
            if (after.HasValue) topLandings = 0;
        }

        var goals = new List<Vector2> { to };
        List<(Vector2 from, Vector2 to)>? chords = null;
        // Through the road's own cells where the climb needs them, straight on where it does not (FollowedRoute).
        if (line != null) (goals, chords) = FollowedRoute(from, to, line, ground);
        else if (Vector2.Distance(from, to) > RouteBeyond)
        {
            List<Vector2>? waypoints = StairRoute.Waypoints(from, to, ground);
            if (waypoints != null) goals = waypoints;
        }
        // Carried on from a row already laid at its root (a laid row at its top is arrived at instead).
        bool carriesOnRow = after.HasValue && !plan.Reversed;
        // The ring at a road's end (RoadEndRing): at the foot the search sets off from it, at the top it arrives on it. Not where
        // the staircase carries on from a row already laid.
        RoadEndRing? footRing = null, topRing = null;
        if (ring is RoadEndRing r)
        {
            if (!(after.HasValue && !plan.Reversed) && Vector2.Distance(r.Centre, from) < 0.01f) footRing = r;
            else if (!(after.HasValue && plan.Reversed) && Vector2.Distance(r.Centre, to) < 0.01f) topRing = r;
            // Across the road's end the ground is the road's, at its height (RoadEndRing.RoadsGround): a flight set off from the
            // circle stands on the road there, not on the slope the road cuts.
            if (footRing.HasValue || topRing.HasValue) ground = r.RoadsGround(ground);
        }
        // The answers already given on the ground the search reads: levelled past the ring's road end where it is so.
        StairSupport.Answered? answered = answers?.On(footRing ?? topRing, kit);
        // Down to a laid row, its top meets the row at the row's own height, over the ground or not.
        var route = new Route(goals, after.HasValue && plan.Reversed ? after.Value.Height : ground(to.x, to.y)) { StartAligned = arriving.HasValue, EndHeading = leaving, Corridor = corridor, Chords = chords, MaxBuried = maxBuried, ArriveWithin = arriveWithin, Allowed = allowed, ExitAllowed = exitAllowed, SurfaceAllowed = surfaceAllowed, Kit = kit,
            StairFirst = stairFirst, Facing = facing, HoldsSwing = HoldSwing, TopFacing = topFacing, TopRing = topRing, TopLandings = topLandings,
            RingStarts = footRing?.Starts(width), OnLanding = plan.Reversed ? null : onLanding, Answered = answered,
            StraightOffRoot = carriesOnRow && StraightOffTheRow, RestFloors = restFloors ?? RestFloors }.Wide();
        // An approach that hugs the slope (HugApproach), shaped outside the footprints.
        if (t_hugApproach != null && maxBuried < StairCover.RoadStaircase) { route.MaxBuried = StairCover.RoadStaircase; route.Footprint = t_hugApproach; plan.HugApproach = true; }
        // Climbed the other way, the location is at the root: the walker comes down onto it, so the run from it climbs away.
        if (intoLocation.HasValue)
        {
            // Laid up from the location, its root is held from the start (StartAligned), which a search not held to face does
            // not do: the hold bears on it whatever it turns away (StairPlan.HeldToFace).
            if (plan.Reversed)
            {
                route.IntoLocationFromRoot = arriving;
                if (intoHeading.HasValue)
                {
                    route.DoorArrivalFromRoot = true;
                    if (Vector2.Distance(from, intoLocation.Value) > 1f)
                        route.IntoTowardFromRoot = Wrap(Bearing(from, intoLocation.Value) + 180f);
                }
                plan.HeldToFace++;
            }
            else (route.IntoLocationAtTop, route.IntoHeadingAtTop) = (intoLocation.Value, intoHeading);
        }
        plan.Waypoints = goals.Count;
        var root = new Node
        {
            Edge = from,
            Start = from,
            Heading = SnapHeading(arriving ?? Bearing(from, goals[0])),
            // A foot set beside its road (RoadStairRuns.Lay) stands at the road's height, not the
            // ground's there: across a slope the two differ.
            Height = footHeight ?? ground(from.x, from.y),
        };
        bool carriesOn = carriesOnRow;
        if (carriesOn)
        {
            // The laid row itself, as though this search had laid it: its children turn off it by
            // the rules for any piece. Its own parent only marks it as not the first.
            StairContinuation row = after!.Value;
            Vector2 rowCentre = row.Edge - Forward(row.Heading) * (PieceRun / 2f);
            root = new Node
            {
                Kind = row.Kind,
                Start = row.Start,
                Edge = row.Edge,
                Heading = row.Heading,
                Height = row.Height,
                Centre = rowCentre,
                HasBounds = true,
                MinX = rowCentre.x,
                MaxX = rowCentre.x,
                MinZ = rowCentre.y,
                MaxZ = rowCentre.y,
                Placed = true,
                Parent = new Node { Edge = row.Start, Start = row.Start, Heading = row.Heading,
                    Height = row.Height - (row.Kind == StairPieceKind.Stair ? PieceRise : 0f) },
            };
            CarryLaidRun(root, row, ground);
        }
        root.Score = Remaining(root, route);

        // One leg per waypoint, each searched from where the last one ended and
        // kept: a single search over a whole valley-to-summit route kept
        // reopening pieces laid far back and ran out of steps. An intermediate
        // waypoint is reached near the ground; only the last leg must meet the
        // goal's height. A leg can end where nothing fits next: then the search
        // steps back to where the previous leg started and aims one waypoint
        // further, up to MaxLegBacktrack legs back.
        Node current = root;
        Node? best = null;
        var legStarts = new List<Node>();
        int g = 0, back = 0;
        while (g < route.Goals.Count)
        {
            Route leg = route.Leg(g);
            current.Goal = 0;
            bool last = g == route.Goals.Count - 1;
            if (totalExpansions <= 0) { plan.Reason = "search budget spent"; plan.OutOfBudget = true; break; }
            Node? reached = Search(current, leg, last, ground, width, Math.Min(maxExpansions, totalExpansions), stallExpansions, out Node closest, out string reason, out int used, out bool spent);
            totalExpansions -= used;
            plan.Expansions += used;
            plan.HeldToFace += leg.HeldToFace;
            plan.FitOffRoot += leg.FitOffRoot;
            plan.BuriedOffRoot += leg.BuriedOffRoot;
            if (reached != null)
            {
                legStarts.Add(current);
                current = reached;
                g++;
                back = 0;
                if (last) { best = reached; plan.Reached = true; }
                continue;
            }
            if (legStarts.Count == 0 || back >= MaxLegBacktrack)
            {
                plan.Reason = route.Goals.Count > 1 ? $"{reason} (waypoint {g + 1} of {route.Goals.Count})" : reason;
                plan.OutOfBudget = spent;
                best = closest;
                break;
            }
            current = legStarts[legStarts.Count - 1];
            legStarts.RemoveAt(legStarts.Count - 1);
            back++;
            plan.Backtracks++;
        }
        best ??= current;
        // Floors carried on straight from the top step, level with it, for the road
        // to meet: run up to the last step, the road's earthwork stopped short and a
        // strip of natural ground and rock showed between (a flat 2x2 landing or two that clips into the road helps).
        // A walk that ends on a floor already met there is finished: the floor's edge onto the road or the ground lands by
        // the one reader at its own far corners (StairEnds.Lands, the road's end on its ground), and no row is laid on past
        // it (a road's top onto its ring at -1871.4,6730.1 turned square onto a floor whose side toward the road was level
        // with it; the second 2x2 laid on was redundant).
        if (plan.Reached)
            for (int i = 0; i < topLandings && !FloorMet(best.Kind, best.Edge, best.Heading, best.Height, width, ground); i++)
            {
                Vector2 dir = Forward(best.Heading);
                best = new Node
                {
                    Parent = best,
                    Kind = StairPieceKind.Landing,
                    Start = best.Edge,
                    Edge = best.Edge + dir * PieceRun,
                    Heading = best.Heading,
                    Height = best.Height,
                    Centre = best.Edge + dir * (PieceRun / 2f),
                    Depth = best.Depth + 1,
                };
            }

        Emit(plan, best, ground, width, kit, sunkFoot && plan.Reached && !carriesOn);
        // The ring it was laid against, and where on it it set off (its first piece's back edge): the road's end is that point
        // less its offset from the ring's centre, wherever the foot is moved later.
        plan.Ring = footRing ?? topRing;
        if (footRing.HasValue)
        {
            Node? step = best;
            while (step?.Parent != null && step.Parent.Parent != null) step = step.Parent;
            if (step != null && step.Parent != null) plan.RingStart = step.Start;
        }
        return plan;
    }

    /// <summary>
    /// Best-first over whole pieces from <paramref name="root"/> toward the route's first
    /// goal: with <paramref name="final"/>, at the goal's height; otherwise anywhere within
    /// reach of it. A state seen before (within a piece, same height, heading and goal) is not
    /// expanded twice, so the search cannot circle; a budget bounds the work on ground
    /// nothing can climb.
    /// </summary>
    private static Node? Search(Node root, Route route, bool final, Func<float, float, float> ground, float width, int maxExpansions,
        int stallExpansions, out Node closest, out string reason, out int used, out bool spent)
    {
        // A relaxed search, at any width, gives up only after N times the steps no nearer the goal, a climb
        // and a flight searched down alike (Build and BuildDown both search here: one relaxed search).
        if (stallExpansions < int.MaxValue / 16) stallExpansions *= StairLayout.Relaxing ? (StairLayout.RelaxedBudgetDivisor >= 2 ? 2 : RetryStallFactor) : 1;
        // A leg ends near the ground, or the next one starts from a stair hanging in the air
        // or buried in the slope (measured: a leg kept at 18 m up left nothing to reach).
        // Nor does a staircase end on a switchback, or on floors laid off one: the pad turns back to
        // climb on, and finished there the top faced back down the flight. The steps down off the top
        // then ran back down beside it, two rows wide (MountainCave02 -2560,1536: double stairs that looked like a bug).
        // Nor on a level run longer than a rest over no dip (PastARest), judged from both its ends, once a stair is laid: a layout
        // with none is no staircase, and the road runs on over it (RoadStairRuns.Lay). A leg's end is not judged: the next leg
        // carries its run on (Floors and the rest), and judges it at its next piece.
        bool Done(Node n)
        {
            if (!final) return n.Goal > 0 && FloatBits.Abs(ground(n.Edge.x, n.Edge.y) - n.Height) <= LegEndHeight;
            if (EndsTurnedBack(n) || n.Stepped && PastARestIn(n, null, ended: true, width, route, ground) || !Arrived(n, route, width) || (route.ExitAllowed != null && !route.ExitAllowed(n.Edge))
                || FloatBits.Abs(ground(n.Edge.x, n.Edge.y) - n.Height) > ReachHeight
                || route.ArriveWithin.HasValue && !TopReachesGround(n.Edge, n.Heading, n.Height, width, ground)
                || route.StepsOffUnderTheLanding(n) || route.SunkStepOut(n, width)) return false;
            // Searched down, the foot it arrives at keeps the foot's rule, as a climb from it does (FootHolds).
            if (!FootHolds(n, route)) return false;
            // A finish turned away only for how it arrives at the location (StairPlan.HeldToFace).
            if (ArrivesIntoTheLocation(n, route)) return true;
            route.HeldToFace++;
            return false;
        }
        root.Score = Remaining(root, route);
        if (root.RestDue == 0) root.RestDue = RestDueAt(root.Edge);
        // This thread's open queue and seen states, kept between searches (a search allocated its own, the largest share of a
        // generation's garbage after the pieces themselves); a search inside another's (none today) makes its own.
        bool nested = t_searching;
        long searchStarted = System.Diagnostics.Stopwatch.GetTimestamp(), rowsBefore = t_rows, rows180Before = t_rows180, skippedBefore = t_skipped, trenchBefore = t_trenchRefused;
        int ridgeBefore = t_ridgeRows, ridgeTrenchBefore = t_trenchRows, unheldBefore = t_unheld;
        if (t_search == null || t_search.Released) t_search = new SearchScratch();
        NodeHeap open = nested ? new NodeHeap() : t_search.Open ??= new NodeHeap();
        StateSet seen = nested ? new StateSet() : t_search.Seen ??= new StateSet();
        List<Node> children = nested ? new List<Node>(32) : t_search.Children ??= new List<Node>(32);
        t_searching = true;
        try
        {
        // The finish test handed to every expansion: made once a search, not once a piece expanded.
        Func<Node, bool>? finishes = final ? Done : null;
        int expansions, improved;
        Node? best;
        float startLeft = Remaining(root, route);
        float flatRun = Vector2.Distance(root.Edge, route.Final);
        bool flatStop = FlatGoing(route.GoalHeight - root.Height, flatRun);
        // Rows into a state this search has already expanded are not fitted (Expand, AlreadyExpanded): popped, they would be
        // dropped. One case only those rows decide: the queue empties as the search stops for its budget, a stall or
        // gentle going stopped (StopFlatAt). Had they been made, some might still be queued (out of budget) or none (no piece fits); the search is run
        // again from its root fitting every row, the route's counts reset to those at its root.
        StateSet? skipping = SkipsExpandedRows ? seen : null;
        int heldBefore = route.HeldToFace, fitBefore = route.FitOffRoot, buriedBefore = route.BuriedOffRoot, searchedAgain = 0;
        for (;;)
        {
        open.Clear();
        seen.Clear();
        open.Push(root);
        closest = root;
        reason = "";
        spent = false;
        expansions = 0;
        improved = 0;
        best = null;
        int steps = 0;
        while (open.Count > 0 && expansions < maxExpansions)
        {
            // Every 256 steps, as the road's search checks (RoadPathfinder.FindPathCore): a cancelled generation stops here
            // rather than after the layout's whole budget, and each layout after it (a road's stretches, a landing's starts).
            if ((steps++ & 255) == 0)
            {
#if ROADS_TESTS
                BeforeSearchStopForTests?.Invoke();
#endif
                RoadLifecycleManager.ThrowIfCancellationRequested();
                RoadStairRuns.LayoutsAhead.ThrowIfAbandoned();
            }
            // No nearer the goal in this many pieces: it is wandering, and will not
            // get there. Failing searches took 70% of a whole world's generation,
            // about 2 s each, most of it after they had stopped closing in.
            if (expansions - improved > stallExpansions) { reason = $"no nearer the goal in {stallExpansions} steps of search"; spent = true; break; }
            // Gentle going still far from the goal after StopFlatAt pieces is stopped as a stall.
            if (flatStop && StopsFlat(expansions, Remaining(closest, route), startLeft))
            { reason = $"no nearer the goal on gentle going in {StopFlatAt} steps of search (stopflat)"; spent = true; break; }
            Node node = open.Pop();
            // A node priced at its least digging is read exactly before anything else is asked of it.
            // If its state was already expanded while it waited in the queue (and it neither finishes nor carries a 180 off a
            // taken square), resolving its face/wedge only to drop it immediately at seen.Add below wastes the entire check.
            if (node.Pending != 0)
            {
                if (seen.Contains(Key(node)) && (final ? !Arrived(node, route, width) : node.Goal == 0)
                    && (node.Depth >= MaxPieces || !InA180(node, width, out _, out _)))
                    continue;
                if (Resolve(node, route, ground, width)) open.Push(node);
                continue;
            }
            if (node != root && Done(node)) { best = node; break; }
            int from180 = -1, hand180 = 0;
            if (!seen.Add(Key(node)))
            {
                // The block model's 180 off a piece of its squares whose state another run took first (the state does not say
                // a floor ends a square: a run with a rest in it at the same edge, height and heading): only the 180's remaining
                // rows are offered off it (InA180), so the staircase still turns back on two squares where the climb up does.
                if (node.Depth >= MaxPieces || !InA180(node, width, out from180, out hand180)) continue;
            }
            else if (node.Depth >= MaxPieces) continue;
            if (Remaining(node, route) < Remaining(closest, route) - 0.01f) { closest = node; improved = expansions; }
            expansions++;
            children.Clear();
            Expand(node, route, ground, width, children, finishes, from180, hand180, skipping);
            foreach (Node child in children)
            {
                child.Id = ++s_ids;
                // One that may finish the staircase is read exactly now (Done takes it as made).
                if (child.Pending != 0 && (final ? Arrived(child, route, width) : child.Goal > 0) && !Resolve(child, route, ground, width)) continue;
                // Taken as soon as it is made: waiting for it to come off the
                // queue spent the budget on cheaper, unfinished staircases while
                // one a step from the top sat behind them. A move of several rows (the block model's 180: its parent is its own
                // row, not this piece) is judged when it comes off the queue, as any piece is: taken as made, a 180 laid whole
                // reached the goal a move sooner than a straight flight and was kept, dearer, on a plain slope.
                if (child.Parent == node && Done(child) && (best == null || child.Cost < best.Cost)) best = child;
                open.Push(child);
            }
            if (best != null) break;
        }
        if (skipping == null || best != null || reason.Length > 0 || open.Count > 0 || seen.Skipped == 0
            || !(expansions >= maxExpansions || expansions - improved > stallExpansions
                 || flatStop && StopsFlat(expansions, Remaining(closest, route), startLeft))) break;
        skipping = null;
        route.HeldToFace = heldBefore;
        route.FitOffRoot = fitBefore;
        route.BuriedOffRoot = buriedBefore;
        searchedAgain = 1;
        }
        if (best == null && reason.Length == 0)
        {
            spent = open.Count > 0;
            reason = spent
                ? $"not reached within {maxExpansions} steps of search"
                : "no piece fits: every heading is buried, crosses itself or turns too far";
        }
        used = expansions;
        int dir = route.Down ? 1 : 0;
        System.Threading.Interlocked.Increment(ref SearchCount[dir]);
        System.Threading.Interlocked.Add(ref SearchExpansions[dir], expansions);
        System.Threading.Interlocked.Add(ref SearchRows[dir], t_rows - rowsBefore);
        System.Threading.Interlocked.Add(ref Search180Rows[dir], t_rows180 - rows180Before);
        System.Threading.Interlocked.Add(ref SearchSkipped[dir], t_skipped - skippedBefore);
        if (t_trenchRefused != trenchBefore) System.Threading.Interlocked.Add(ref RoadStairRuns.TrenchRefused, (int)(t_trenchRefused - trenchBefore));
        if (t_ridgeRows != ridgeBefore) System.Threading.Interlocked.Add(ref s_ridgeRows, t_ridgeRows - ridgeBefore);
        if (t_trenchRows != ridgeTrenchBefore) System.Threading.Interlocked.Add(ref s_trenchRows, t_trenchRows - ridgeTrenchBefore);
        if (searchedAgain != 0) { System.Threading.Interlocked.Increment(ref SearchAgain[dir]); t_searchedAgain++; }
#if ROADS_TESTS
        SearchedAgainForTests += searchedAgain;
#endif
        System.Threading.Interlocked.Add(ref SearchTicks[dir], System.Diagnostics.Stopwatch.GetTimestamp() - searchStarted);
        return best;
        }
        finally
        {
            int unheldDelta = t_unheld - unheldBefore;
            if (unheldDelta != 0)
            {
                t_unheld = unheldBefore;
                System.Threading.Interlocked.Add(ref s_supportRefusals, unheldDelta);
            }
            if (!nested) { t_searching = false; open.Clear(); children.Clear(); }
        }
    }

#if ROADS_TESTS
    internal static Action? BeforeSearchStopForTests;
    /// <summary>Tests: this thread's searches fit every row, rows into an expanded state included (<see cref="AlreadyExpanded"/>).</summary>
    [ThreadStatic] internal static bool FitsEveryRowForTests;
    /// <summary>Tests: this thread's searches run again fitting every row (the queue emptied as the search stopped).</summary>
    [ThreadStatic] internal static int SearchedAgainForTests;
    /// <summary>Tests: the rows this thread's searches did not fit (<see cref="AlreadyExpanded"/>).</summary>
    internal static long SkippedRowsForTests => t_skipped;
    private static bool SkipsExpandedRows => !FitsEveryRowForTests;
#else
    private const bool SkipsExpandedRows = true;
#endif

    private sealed class SearchScratch : RoadNetworkGenerator.GenerationScratch
    {
        public NodeHeap? Open;
        public StateSet? Seen;
        public List<Node>? Children;
        internal override void Clear()
        {
            Open = null;
            Seen = null;
            Children = null;
        }
    }

    [ThreadStatic] private static SearchScratch? t_search;
    [ThreadStatic] private static bool t_searching;

    /// <summary>An island finished on this worker thread (RoadNetworkGenerator.LetGoOfIsland): release this thread's node
    /// pool and search buffers so idle workers hold nothing while remaining islands build.</summary>
    internal static void ForgetThreadScratch()
    {
        NodePool.DropThread();
        t_search?.Clear();
        t_rest?.Clear();
        t_cutOverWalk?.Clear();
        t_walk = null;
        RoadRidges.ForgetThreadScratch();
        StairSupport.ForgetThreadScratch();
        StairEnds.ForgetThreadScratch();
    }

    /// <summary>The search's open queue: a binary heap ordered by <see cref="NodeHeap.Less"/> (Score, then Id), whose least comes
    /// off first, as from the sorted set it replaces (the order is total: no two pieces share an <see cref="Node.Id"/>), so the
    /// pieces come off in the same order.</summary>
    private sealed class NodeHeap
    {
        private Node[] m_items = new Node[256];
        public int Count { get; private set; }

        public void Clear()
        {
            Array.Clear(m_items, 0, Count);
            Count = 0;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static bool Less(Node a, Node b) => a.Score < b.Score || (a.Score == b.Score && a.Id < b.Id);

        public void Push(Node node)
        {
            if (Count == m_items.Length) Array.Resize(ref m_items, m_items.Length * 2);
            int i = Count++;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (!Less(node, m_items[parent])) break;
                m_items[i] = m_items[parent];
                i = parent;
            }
            m_items[i] = node;
        }

        public Node Pop()
        {
            Node top = m_items[0];
            Node last = m_items[--Count];
            m_items[Count] = null!;
            if (Count > 0)
            {
                int i = 0;
                while (true)
                {
                    int child = 2 * i + 1;
                    if (child >= Count) break;
                    if (child + 1 < Count && Less(m_items[child + 1], m_items[child])) child++;
                    if (!Less(m_items[child], last)) break;
                    m_items[i] = m_items[child];
                    i = child;
                }
                m_items[i] = last;
            }
            return top;
        }
    }

    /// <summary>The states a search has seen (<see cref="Key"/>), as a set: <see cref="Add"/> says whether a state is new.
    /// Emptied in one step (a stamp), so one kept a thread costs a search nothing to clear however large an earlier one grew.</summary>
    private sealed class StateSet
    {
        private (int, int, int, int, int)[] m_keys = new (int, int, int, int, int)[1024];
        private int[] m_stamps = new int[1024];
        private int m_stamp = 1, m_count;
        /// <summary>Rows not fitted since <see cref="Clear"/> for ending in a state in the set (<see cref="AlreadyExpanded"/>).</summary>
        public int Skipped;

        public void Clear()
        {
            m_count = 0;
            Skipped = 0;
            if (++m_stamp == int.MaxValue) { Array.Clear(m_stamps, 0, m_stamps.Length); m_stamp = 1; }
        }

        public bool Add((int, int, int, int, int) key)
        {
            if (2 * (m_count + 1) > m_keys.Length) Grow();
            if (!Insert(m_keys, m_stamps, m_stamp, key)) return false;
            m_count++;
            return true;
        }

        /// <summary>Whether <paramref name="key"/> is in the set (adds nothing).</summary>
        public bool Contains((int, int, int, int, int) key)
        {
            int mask = m_keys.Length - 1;
            for (int i = Slot(key, mask); ; i = (i + 1) & mask)
            {
                if (m_stamps[i] != m_stamp) return false;
                if (m_keys[i].Equals(key)) return true;
            }
        }

        private static bool Insert((int, int, int, int, int)[] keys, int[] stamps, int stamp, (int, int, int, int, int) key)
        {
            int mask = keys.Length - 1;
            for (int i = Slot(key, mask); ; i = (i + 1) & mask)
            {
                if (stamps[i] != stamp) { stamps[i] = stamp; keys[i] = key; return true; }
                if (keys[i].Equals(key)) return false;
            }
        }

        private void Grow()
        {
            var keys = new (int, int, int, int, int)[m_keys.Length * 2];
            var stamps = new int[keys.Length];
            for (int i = 0; i < m_keys.Length; i++) if (m_stamps[i] == m_stamp) Insert(keys, stamps, 1, m_keys[i]);
            (m_keys, m_stamps, m_stamp) = (keys, stamps, 1);
        }

        /// <summary>A key's first slot: its fields mixed and spread by Fibonacci hashing (the runtime's own tuple hash is weak
        /// on Mono for small neighbouring integers, and these are cells, heights and headings).</summary>
        private static int Slot((int a, int b, int c, int d, int e) k, int mask)
        {
            unchecked
            {
                uint h = (uint)k.a;
                h = h * 31u + (uint)k.b;
                h = h * 31u + (uint)k.c;
                h = h * 31u + (uint)k.d;
                h = h * 31u + (uint)k.e;
                h *= 2654435769u;
                return (int)(h ^ (h >> 16)) & mask;
            }
        }
    }

    /// <summary>Whether a walk ending on a piece of <paramref name="kind"/> whose exit edge is <paramref name="edge"/> (walked
    /// out on <paramref name="heading"/>, at <paramref name="height"/>) ends on a floor already met past it: the ground off its
    /// edge, the road's end on it included, within a step at its own far corners (StairEnds.Lands, the one reader). Its finish
    /// is complete there: no further floor row is laid on past it (the top landings of <see cref="Build"/>).</summary>
    internal static bool FloorMet(StairPieceKind kind, Vector2 edge, float heading, float height, float width, Func<float, float, float> ground) =>
        kind == StairPieceKind.Landing && StairEnds.Lands(edge, Forward(heading), height, width, ground);

    /// <summary>Near the goal, at its height, facing the way the road leaves. The
    /// search also asks that the staircase end level with the ground at its own
    /// end: otherwise, within reach of the goal on a steep slope, one can stop 2.4 m under
    /// the ground there, and the road leaving it be dug 5 m into the hill.
    /// A top that is a road's end (<see cref="Route.TopRing"/>) arrives on its ring only: the landing a top may step onto
    /// first (<see cref="Route.OnLanding"/>) is a location's, and is not read there. Else near the goal, or stepping onto that
    /// landing.</summary>
    private static bool Arrived(Node node, Route route, float width) =>
        node.Goal == route.Last
        && (route.TopRing is RoadEndRing ring
            ? OnTheRing(node, ring, route.TopLandings, width)
            : (Vector2.Distance(node.Edge, route.Final) <= (route.ArriveWithin ?? ReachRadius)
               || route.OnLanding != null && route.OnLanding(node.Edge + Forward(node.Heading) * ProudReach))) &&
        (route.ArriveWithin.HasValue && !route.TopRing.HasValue ? node.Height >= route.GoalHeight - StairFitsFrom : FloatBits.Abs(route.GoalHeight - node.Height) <= ReachHeight) &&
        (!route.TopFacing.HasValue || FloatBits.Abs(Wrap(node.Heading - route.TopFacing.Value + 180f) - 180f) <= FacingSteps * HeadingStep + 0.01f) &&
        (!route.EndHeading.HasValue || FloatBits.Abs(Wrap(node.Heading - route.EndHeading.Value + 180f) - 180f) <= AlignSteps * HeadingStep + 0.01f || EndTurnedAway());

    /// <summary>Ends this thread's searches turned away for the heading a layout's end is held to and for nothing else
    /// (<see cref="Route.EndHeading"/>, read nowhere but here): a climb that turned none away is searched the same with its end
    /// not held (RoadStairRuns.PlanCache).</summary>
    [ThreadStatic] internal static int EndsTurnedAway;

    private static bool EndTurnedAway()
    {
        EndsTurnedAway++;
        return false;
    }

    /// <summary>
    /// Whether a top ending at <paramref name="node"/>, with its <paramref name="landings"/> floors carried on straight past it,
    /// meets a road's end on its ring (<see cref="RoadEndRing"/>): at the exit edge those floors end on, the same precise
    /// target a start sets off from (RoadEndRing.Allows, the one verdict for both: on the circle, off the cut arcs, within
    /// RoadEndRing.MostSkew of square to it, its piece there of the staircase's <paramref name="width"/> out of the circle and the
    /// clear lane, not walked off across the road), read as a start leaving the ring the way the flight goes down: one precise
    /// target, so an arrival never ends off the circle. A flight going down from a road's end meets it as a foot does.
    /// </summary>
    private static bool OnTheRing(Node node, RoadEndRing ring, int landings, float width) =>
        ring.Allows(node.Edge + Forward(node.Heading) * (PieceRun * landings), Wrap(node.Heading + 180f), width);

    /// <summary>States closer than a piece apart, at the same height and heading,
    /// are one state: at half a metre an 82 m climb up a real 1:1 to 2:1 face
    /// drowns in near-copies and is not solved
    /// in 100000 steps; at 2 m it is, in 1.7 s offline.</summary>
    private const float StateCell = 2f;

    private static (int, int, int, int, int) Key(Node node) =>
        (Mathf.RoundToInt(node.Edge.x / StateCell), Mathf.RoundToInt(node.Edge.y / StateCell), Mathf.RoundToInt(node.Height),
         Mathf.RoundToInt(node.Heading / HeadingStep) % 16 + (node.OffLattice ? 16 : 0), node.Goal);

    /// <summary>
    /// Whether a row tried off <paramref name="node"/> (Expand's Candidate, not a first row)
    /// ends in a state <paramref name="expanded"/> already holds, and so, made, would only be dropped as it came off the queue
    /// (Search): its <see cref="Key"/> read from the row's own facts before its fit (edge, height, heading, the goal it has
    /// reached, its kind and turn off its parent). Not one that could finish: Done reads it as it is made and as it comes off
    /// the queue (it may count a finish turned away, HeldToFace), so a row that has <see cref="Arrived"/> (or, on a leg, reached
    /// its waypoint) is fitted; nor one the block model's 180 takes on from a state already taken (<see cref="InA180"/>). The
    /// other pieces come off in the same order: no row in the queue is ever compared with one that is not made.
    /// </summary>
    private static bool AlreadyExpanded(StateSet expanded, Node node, StairPieceKind kind, int turn, int offSide, Vector2 edge, float heading, float rise,
        Route route, float width, bool final)
    {
        float height = node.Height + rise;
        int goal = route.Advance(node.Goal, edge);
        var key = (Mathf.RoundToInt(edge.x / StateCell), Mathf.RoundToInt(edge.y / StateCell), Mathf.RoundToInt(height),
            Mathf.RoundToInt(heading / HeadingStep) % 16 + (node.OffLattice ? 16 : 0), goal);
        if (!expanded.Contains(key)) return false;
        // The row as Candidate makes it, as far as Arrived and InA180 read it.
        Node row = t_row ??= new Node();
        row.Parent = node;
        row.Kind = kind;
        row.Edge = edge;
        row.Heading = heading;
        row.Height = height;
        row.TurnSteps = turn;
        row.OffSide = offSide;
        row.Switchback = 0;
        row.OffLattice = node.OffLattice;
        row.Placed = false;
        row.Depth = node.Depth + 1;
        row.Goal = goal;
        bool dropped = (final ? !Arrived(row, route, width) : goal == 0)
            && !(row.Depth < MaxPieces && InA180(row, width, out _, out _));
        row.Parent = null;
        return dropped;
    }

    [ThreadStatic] private static Node? t_row;

    /// <summary>A rest every <see cref="RestEveryMin"/> to <see cref="RestEveryMax"/> stairs (6 to 12 m of climb,
    /// mirroring the road's rests): a floor, or a turn's or switchback's landing. Each stair past the run's due count
    /// costs <see cref="RestPrice"/>, up to <see cref="RestOverdueMost"/> of them, so a floor soon costs less than climbing on; never a
    /// hard rule, so a face with no room for one keeps its staircase, paying the bounded price once (unbounded, a long face
    /// where every floor is dear ran the search out of budget).</summary>
    public const int RestEveryMin = 6, RestEveryMax = 12;
    private const float RestPrice = 1.5f;
    internal const int RestOverdueMost = 11;

    /// <summary>The stairs a run setting off from <paramref name="at"/> is due to climb before its next rest: varied by the
    /// road rests' world-position noise (RoadPitches.SpacingNoise).</summary>
    internal static int RestDueAt(Vector2 at) => Mathf.RoundToInt(Mathf.Lerp(RestEveryMin, RestEveryMax, RoadPitches.SpacingNoise(at)));

    /// <summary>The floors a rest may run to: a road's longest ease (<see cref="RoadRules.EaseMax"/>, 8 m), as the stairs
    /// between rests mirror the road's.</summary>
    internal static int RestFloors => RestFloorsOf(RoadRules.Ambient);
    internal static int RestFloorsOf(RoadRules rules) => Mathf.FloorToInt(rules.EaseMax / PieceRun);

    /// <summary>Whether a level run of <paramref name="rows"/> rows (floors one after another along the walk with no stair
    /// between, a switchback's two floors two rows) walks further than a rest (<see cref="RestFloors"/>). No staircase walks
    /// level further anywhere on it, its ends' finishes included: the layout search lays no such run (<see cref="Expand"/>),
    /// and the road's final check refuses a staircase with one (RoadStairRuns.NoWayOff, on StairEnds.LevelRuns). A floor costs
    /// about what a stair does: priced past a rest instead, up to a bound, a staircase walked its road's line across a gentle
    /// shelf as a long level walkway (walks of 6, 8 and 11 floors between single stairs on a 30 m climb), and one climbed 2 m to
    /// walk 10 rows of floors over flat ground to its landing.
    /// <para>A level walkway carrying the road over a dip is no staircase's rest, and walks as far as the dip is wide: a run
    /// whose ground lies lowest at <paramref name="low"/> between ends on ground at <paramref name="endA"/> and
    /// <paramref name="endB"/> where that ground is a dip (StairChain.OverADip, the chain's one rule for a valley crossed
    /// level; its floors stand within StairKit.WalkwayCap as every floor does) walks past a rest only over the dip: its rows
    /// not over it (<see cref="OverTheDip"/>: at grade, or over ground no dip under its ends) on either side of the dip still
    /// walk a rest at most, each side its own walk, as every run over no dip does (<paramref name="beside"/>: the most such
    /// rows one after another). Walkways are exempt; a long flat run on flat ground after or before a climb is still refused;
    /// only the dip is exempt (a boardwalk on flat ground over one hollow under a single
    /// floor walks the rest of its length beside it, and is refused).</para></summary>
    internal static bool PastARest(int rows, int beside, float low, float endA, float endB, int? restFloors = null)
    {
        int rest = restFloors ?? RestFloors;
        return rows > rest && (beside > rest || !StairChain.OverADip(low, endA, endB));
    }

    /// <summary>Whether a floor of a level run walked at <paramref name="height"/> over ground at <paramref name="under"/> stands
    /// over the dip between the run's ends on ground at <paramref name="endA"/> and <paramref name="endB"/>: the ground under it
    /// a dip under them (StairChain.OverADip) and the floor not at grade (<see cref="Walkable"/>). Only such rows walk past a
    /// rest (<see cref="PastARest"/>); the search and the road's final check (StairEnds.LevelRuns) read it alike.</summary>
    internal static bool OverTheDip(float under, float height, float endA, float endB) =>
        !Walkable(under, height) && StairChain.OverADip(under, endA, endB);

    /// <summary><see cref="PastARest"/> in the layout search, on the level run <paramref name="node"/> ends. While it is laid
    /// (<paramref name="ended"/> false): as laid so far, its dip judged from its first row (its far side not laid yet,
    /// <see cref="Node.BesideMost"/>), the search's bound on a run no end of it can bring back within a rest. Once a stair
    /// (<paramref name="ender"/>) or the finish ends it: the road's final check's own judge, StairEnds.LevelRuns, on the run's
    /// pieces as <see cref="Emit"/> lays them (<see cref="EmitStep"/>: lane floors joined along the walk, a turn's fillers
    /// joining them, the ender's wedge included), so the search never lays a level run the final check refuses, nor refuses one
    /// it lays. The rows of a laid run it carries on (<see cref="CarryLaidRun"/>) are counted beside any dip, not read. The search
    /// asks it only once a stair is laid (<see cref="Node.Stepped"/>): a stair-free start is no staircase yet, and left so, the
    /// road runs on over it; a stair laid after it judges it ended.</summary>
    private sealed class RestScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly StairPlan Plan = new();
        public readonly List<Node> Nodes = new(16);
        public readonly List<StairEnds.Foot> Pieces = new(32);
        public readonly List<(int i, int j)> Joins = new(64);
        public readonly List<StairEnds.Foot> Feet = new(8);

        internal override void Clear()
        {
            Plan.Pieces.Clear();
            Plan.Clearances.Clear();
            Plan.Cuts.Clear();
            Nodes.Clear();
            Pieces.Clear();
            Joins.Clear();
            Feet.Clear();
        }
    }

    [ThreadStatic] private static RestScratch? t_rest;

    private static RestScratch RestScratchMine()
    {
        RestScratch? s = t_rest;
        if (s == null || s.Released) t_rest = s = new RestScratch();
        return s;
    }

    private static bool PastARestIn(Node node, Node? ender, bool ended, float width, Route route, Func<float, float, float> ground)
    {
        if (!ended) return PastARest(node.Floors, node.BesideMost, node.RunLow, node.RunGround, node.RunGround, route.RestFloors);
        if (node.Floors <= route.RestFloors) return false;
        // The ender's own pieces: a stair's row, and a turn's wedge level with the run (its fillers join the run's floors).
        StairEnds.Foot[]? enderLevel = null;
        if (ender != null && StepFeet(ender, width, route.Kit, ground) is { Length: > 0 } own) enderLevel = own;
        // Judged once per node where the ender adds nothing level (the run as laid up to the node is the whole run).
        if (enderLevel == null && node.RestEnded != 0) return node.RestEnded == 2;
        RestScratch scratch = RestScratchMine();
        try
        {
            int carried = RunTo(node, width, route.Kit, ground, scratch);
            List<StairEnds.Foot> pieces = scratch.Pieces;
            List<(int i, int j)> joins = scratch.Joins;
            if (enderLevel == null) return RestEndedAt(node, pieces, joins, carried, width, ground, route.RestFloors);
            // A turn's wedge joins the run it turns off: judged with it, for this ender alone.
            int from = pieces.Count;
            pieces.AddRange(enderLevel);
            StairEnds.AppendJoins(pieces, from, pieces.Count, joins);
            return Judged(pieces, joins, carried, width, ground, route.RestFloors);
        }
        finally
        {
            scratch.Nodes.Clear();
            scratch.Pieces.Clear();
            scratch.Joins.Clear();
        }
    }

    /// <summary>The level run as laid up to <paramref name="node"/> (back to the staircase's start or the laid run it carries on,
    /// <see cref="CarryLaidRun"/>): its steps' level pieces in walk order, their joins (each step's kept once,
    /// <see cref="Node.LevelJoins"/>) and the rows carried.</summary>
    private static int RunTo(Node node, float width, StairKit kit, Func<float, float, float> ground, RestScratch scratch)
    {
        List<Node> nodes = scratch.Nodes;
        nodes.Clear();
        int carried = 0;
        for (Node? p = node; p != null && p.Floors > 0; p = p.Parent)
        {
            if (p.Placed || p.Parent == null) { carried = p.Floors; break; }
            nodes.Add(p);
        }
        // Each step's joins onto the run before it, kept once per node (its run before it is the same whoever asks).
        List<StairEnds.Foot> pieces = scratch.Pieces;
        List<(int i, int j)> joins = scratch.Joins;
        pieces.Clear();
        joins.Clear();
        for (int k = nodes.Count - 1; k >= 0; k--)
        {
            int from = pieces.Count;
            pieces.AddRange(StepFeet(nodes[k], width, kit, ground));
            joins.AddRange(nodes[k].LevelJoins ??= StairEnds.Joins(pieces, from, pieces.Count));
        }
        nodes.Clear();
        return carried;
    }

    /// <summary>The rest judge's verdict on the level run <paramref name="node"/> ends as laid (<see cref="RunTo"/>), kept once
    /// (<see cref="Node.RestEnded"/>).</summary>
    private static bool RestEndedAt(Node node, List<StairEnds.Foot> pieces, List<(int i, int j)> joins, int carried, float width, Func<float, float, float> ground, int restFloors)
    {
        if (node.RestEnded == 0) node.RestEnded = (sbyte)(Judged(pieces, joins, carried, width, ground, restFloors) ? 2 : 1);
        return node.RestEnded == 2;
    }

    /// <summary>Whether any level run on <paramref name="pieces"/> walks past a rest: StairEnds.AnyPastARest, all of them the
    /// staircase's own.</summary>
    private static bool Judged(IReadOnlyList<StairEnds.Foot> pieces, IReadOnlyList<(int i, int j)> joins, int carried, float width, Func<float, float, float> ground, int restFloors) =>
        StairEnds.AnyPastARest(pieces, pieces.Count, width, ground, carried, joins, restFloors);

    /// <summary>The footprints of a search node's own level pieces (floors, a turn's fillers) as <see cref="Emit"/> lays them
    /// (<see cref="EmitStep"/>, pieces only: no cuts, no shapes), made once per node: the rest judge reads a level run on them
    /// (<see cref="PastARestIn"/>).</summary>
    private static StairEnds.Foot[] StepFeet(Node step, float width, StairKit kit, Func<float, float, float> ground)
    {
        if (step.LevelFeet != null) return step.LevelFeet;
        if (step.Kind == StairPieceKind.Stair && step.Switchback == 0 && step.TurnSteps == 0 && !step.Spaced)
            return step.LevelFeet = Array.Empty<StairEnds.Foot>();
        RestScratch scratch = RestScratchMine();
        StairPlan plan = scratch.Plan;
        List<StairEnds.Foot> feet = scratch.Feet;
        plan.Pieces.Clear();
        feet.Clear();
        try
        {
            EmitStep(plan, step, Lanes(width), width, kit, ground, piecesOnly: true);
            List<StairPiece> emitted = plan.Pieces;
            for (int i = 0; i < emitted.Count; i++)
                if (StairEnds.IsLevel(emitted[i])) feet.Add(new StairEnds.Foot(emitted[i]));
            return step.LevelFeet = feet.Count == 0 ? Array.Empty<StairEnds.Foot>() : feet.ToArray();
        }
        finally
        {
            plan.Pieces.Clear();
            feet.Clear();
        }
    }

    /// <summary>What <paramref name="added"/> floors laid on a run of <paramref name="before"/> floors with no stair between cost
    /// over their run: each past a rest's length (<see cref="RestFloors"/>) costs <see cref="RestPrice"/>, as a stair overdue for
    /// its rest does, up to <see cref="RestOverdueMost"/> of them. Only a walkway over a dip walks past a rest (<see cref="PastARest"/>),
    /// so this prices a walkway's floors: unpriced, a floor costs about what a stair does, so a run of floors as long as
    /// the stretch allows would cost no more than climbing.</summary>
    private static float LongFloorsPrice(int before, int added, int restFloors)
    {
        int priced = 0;
        for (int run = before + 1; run <= before + added; run++)
            if (run > restFloors && run <= restFloors + RestOverdueMost) priced++;
        return priced * RestPrice;
    }

    /// <summary>The level run the floor row laid as <paramref name="child"/> carries on from <paramref name="parent"/>
    /// (<see cref="Node.Floors"/>, <see cref="Node.RunGround"/>, <see cref="Node.RunLow"/>, <see cref="Node.RunEnd"/>,
    /// <see cref="Node.Beside"/>, <see cref="Node.BesideMost"/>): begun at its own start edge off a stair, else the parent's run;
    /// the lowest ground under its middle taken, its far edge's ground the run's end; its floor over <paramref name="floor"/>
    /// one row (and a switchback's second floor over <paramref name="second"/> another), each over the dip or beside it as
    /// judged from the run's first edge (<see cref="OverTheDip"/>).</summary>
    private static void CarryLevelRun(Node child, Node parent, Vector2 floor, Vector2? second, Func<float, float, float> ground)
    {
        float under = ground(child.Centre.x, child.Centre.y);
        bool begins = parent.Floors == 0;
        child.Floors = parent.Floors + (second.HasValue ? 2 : 1);
        child.RunGround = begins ? ground(child.Start.x, child.Start.y) : parent.RunGround;
        child.RunLow = begins ? under : Mathf.Min(parent.RunLow, under);
        child.RunEnd = ground(child.Edge.x, child.Edge.y);
        float g = child.RunGround;
        child.Beside = begins ? 0 : parent.Beside;
        child.BesideMost = begins ? 0 : parent.BesideMost;
        Row(floor);
        if (second is Vector2 b) Row(b);
        void Row(Vector2 at)
        {
            child.Beside = OverTheDip(ground(at.x, at.y), child.Height, g, g) ? 0 : child.Beside + 1;
            child.BesideMost = Math.Max(child.BesideMost, child.Beside);
        }
    }

    /// <summary>The level run a search's root carries on from <paramref name="row"/>, a row of a staircase already laid (a climb
    /// carried on from a top, StairLayout.Build's after; a staircase searched down from another's top, <see cref="BuildDown"/>):
    /// a floor row ends the laid level run of <see cref="StairContinuation.Rows"/> rows, so the rows its children lay walk on
    /// from those (<see cref="PastARest"/>: two staircases met end to end on a crest are one level run, as the road's final check
    /// reads them, StairEnds.LevelRuns), the laid rows beside any dip (not this search's to read; the final check reads them on
    /// the ground); a laid staircase is judged from here on (<see cref="Node.Stepped"/>).</summary>
    private static void CarryLaidRun(Node root, StairContinuation row, Func<float, float, float> ground)
    {
        root.Floors = row.Rows;
        root.Stepped = true;
        root.Beside = root.BesideMost = row.Rows;
        root.RunLow = ground(root.Centre.x, root.Centre.y);
        root.RunGround = ground(root.Start.x, root.Start.y);
        root.RunEnd = ground(root.Edge.x, root.Edge.y);
    }

    /// <summary>
    /// The waypoints a staircase following <paramref name="line"/> (the stretch of road it replaces) from <paramref name="from"/>
    /// to <paramref name="to"/> is searched through, ending on <paramref name="to"/>, and the straight stretches where its route
    /// leaves the line (<see cref="Route.Chords"/>). The line's points stand at least <see cref="FollowSpacing"/> apart (the
    /// road's own cells: left to search its own way between the ends, a generated staircase missed the climb the road had found
    /// more often than it met it, 699 layouts not reached on RoadSeedA). From each waypoint the route goes straight on to the
    /// farthest point of the line it can climb to as a flight with floors does (<see cref="ClimbsStraight"/>: no steeper than a
    /// stair's rise over its run, over no point of the line outside the two ends' heights, within <see cref="RouteBeyond"/>, a
    /// run longer than that searched leg by leg); the points between are left out. Only where the line climbs steeper than a
    /// flight (a switchback the road drew up a face) or over a crest or a hollow does the route keep its turns.
    /// Walked through every point, a staircase walked the road's own wander: where the road crossed a gentle shelf or doubled
    /// back on it, the stairs did too, the length the climb did not need laid as floors (a staircase laid floors away across a
    /// shelf, switched back and laid floors back, where one flight could climb straight up).
    /// </summary>
    internal static (List<Vector2> goals, List<(Vector2 from, Vector2 to)> chords) FollowedRoute(Vector2 from, Vector2 to,
        IReadOnlyList<Vector2> line, Func<float, float, float> ground)
    {
        var points = new List<Vector2>();
        Vector2 last = from;
        foreach (Vector2 p in line)
        {
            if (Vector2.Distance(p, last) < FollowSpacing || Vector2.Distance(p, to) < FollowSpacing) continue;
            points.Add(p);
            last = p;
        }
        points.Add(to);
        var goals = new List<Vector2>();
        var chords = new List<(Vector2 from, Vector2 to)>();
        Vector2 at = from;
        for (int i = -1; i < points.Count - 1;)
        {
            int j = points.Count - 1;
            while (j > i + 1 && !ClimbsStraight(at, points, i + 1, j, ground)) j--;
            if (j > i + 1) chords.Add((at, points[j]));
            goals.Add(points[j]);
            at = points[j];
            i = j;
        }
        return (goals, chords);
    }

    /// <summary>Whether a flight with floors climbs straight from <paramref name="a"/> to <paramref name="points"/>[<paramref name="to"/>]
    /// in one search, past <paramref name="points"/>[<paramref name="from"/>..<paramref name="to"/>-1]: the ground between the
    /// two rises (or falls) no more than a stair's rise for each run, within <see cref="RouteBeyond"/>, and the line's ground at
    /// every point passed stands between the two ends' (a staircase climbs one way: over a crest or through a hollow between
    /// ends at a like height, the line's points are the climb).</summary>
    private static bool ClimbsStraight(Vector2 a, List<Vector2> points, int from, int to, Func<float, float, float> ground)
    {
        Vector2 b = points[to];
        float run = Vector2.Distance(a, b), low = ground(a.x, a.y), high = ground(b.x, b.y);
        if (low > high) (low, high) = (high, low);
        if (run > RouteBeyond || (high - low) * PieceRun / PieceRise > run) return false;
        for (int k = from; k < to; k++)
        {
            float h = ground(points[k].x, points[k].y);
            if (h < low || h > high) return false;
        }
        return true;
    }

    /// <summary>Where the search is going: waypoints, the last being the goal, and the route length left after each.</summary>
    /// <summary>A rule for where a walked surface may stand, point by point (<see cref="Allowed"/>), and, where known, the box outside
    /// which it allows every point (<see cref="RefusesOnlyIn"/>): a piece wholly outside that box is not read point by point (an
    /// approach's search asks it of every row it tries, about 300 points a row).</summary>
    public sealed class SurfaceRule
    {
        public readonly Func<Vector3, bool> Allowed;
        public readonly (float minX, float maxX, float minZ, float maxZ)? RefusesOnlyIn;
        public SurfaceRule(Func<Vector3, bool> allowed, (float minX, float maxX, float minZ, float maxZ)? refusesOnlyIn = null) => (Allowed, RefusesOnlyIn) = (allowed, refusesOnlyIn);
        public static implicit operator SurfaceRule(Func<Vector3, bool> allowed) => new(allowed);

        /// <summary>Whether the surface set off from <paramref name="back"/> on <paramref name="heading"/>, <paramref name="across"/> wide
        /// and <paramref name="depth"/> deep (its points, <see cref="WalkingSurface(bool, Vector2, float, float, float, float)"/>), may
        /// have a point in <paramref name="box"/> (edges included): by its corners' box, a hundredth of a metre wider for rounding.</summary>
        public static bool Meets((float minX, float maxX, float minZ, float maxZ) box, Vector2 back, float heading, float across, float depth)
        {
            Vector2 dir = Forward(heading), right = Right(heading) * (across / 2f + 0.01f), far = dir * (depth + 0.01f), near = -dir * 0.01f;
            Vector2 a = back + near - right, b = back + near + right, c = back + far - right, d = back + far + right;
            float minX = Mathf.Min(Mathf.Min(a.x, b.x), Mathf.Min(c.x, d.x)), maxX = Mathf.Max(Mathf.Max(a.x, b.x), Mathf.Max(c.x, d.x));
            float minZ = Mathf.Min(Mathf.Min(a.y, b.y), Mathf.Min(c.y, d.y)), maxZ = Mathf.Max(Mathf.Max(a.y, b.y), Mathf.Max(c.y, d.y));
            return maxX >= box.minX && minX <= box.maxX && maxZ >= box.minZ && minZ <= box.maxZ;
        }
    }

    private sealed class Route
    {
        public readonly List<Vector2> Goals;
        public readonly float[] Tail;
        public readonly float GoalHeight;
        /// <summary>The first piece sets off within <see cref="AlignSteps"/> of the root's heading, not any way.</summary>
        public bool StartAligned;
        /// <summary>The last piece faces within <see cref="AlignSteps"/> of this, if set.</summary>
        public float? EndHeading;
        /// <summary>A line every piece keeps within <see cref="CorridorHalfWidth"/> of, if set.</summary>
        public IReadOnlyList<Vector2>? Corridor;
        /// <summary>Where the route goes straight on off <see cref="Corridor"/> (<see cref="FollowedRoute"/>): a piece within
        /// <see cref="CorridorHalfWidth"/> of one of these is in the corridor too.</summary>
        public List<(Vector2 from, Vector2 to)>? Chords;
        /// <summary>Deepest the ground may stand over a walking surface on any piece.</summary>
        public float MaxBuried = StairCover.RoadStaircase;
        /// <summary>The floors a rest may run to (<see cref="StairLayout.RestFloorsOf"/>), from the caller's rules.</summary>
        public int RestFloors = StairLayout.RestFloors;
        /// <summary>The earthwork cut limit (<see cref="RoadRules.ShapedLimit"/>) for shaped rows and wedges.</summary>
        public float ShapedLimit = RoadRules.OfNetwork.ShapedLimit;
        /// <summary>An approach where staircases hug the slope, searched as a road's staircase (shaped, to the
        /// road's cover) except where a row stands in a location's footprint (this), held there to the approach's cover, unshaped.</summary>
        public Func<Vector2, float, bool>? Footprint;
        /// <summary>Set: the staircase may finish anywhere this close to the goal, at the
        /// ground's height where it finishes and no more than <see cref="StairFitsFrom"/> below
        /// the goal's, rather than within <see cref="ReachRadius"/> at the goal's own height.</summary>
        public float? ArriveWithin;

        /// <summary>Set: where a piece may stand at all (its centre), beyond the corridor.</summary>
        public Func<Vector2, bool>? Allowed;
        /// <summary>Set: where the last piece's exit edge may be, half a piece past its centre: a staircase onto a location's
        /// flat finishes within its lip (RoadStairRuns.PastTheLip), its top's exit edge as well as every centre.</summary>
        public Func<Vector2, bool>? ExitAllowed;
        /// <summary>Set: the location's landing a top arrives on (<see cref="Build"/>'s onLanding): a top whose step off it
        /// (<see cref="ProudReach"/> past its edge) is onto the landing has arrived wherever it is, nearer than its aim or not.
        /// Aimed where the landing meets the slope, an approach that met the landing's lip sooner went on along it past its
        /// level ground, turned onto a floor out over the drop beyond and stepped back down off it (in game: a cave's approach
        /// at 1600.2,6920.2, its top stair level with the landing; one floor laid by hand on from it, open onto it, in place of
        /// the turn, the floor and the stair down).</summary>
        public Func<Vector2, bool>? OnLanding;
        /// <summary>The caller's walked-surface validity, shared with its finished-plan check.</summary>
        public SurfaceRule? SurfaceAllowed;
        /// <summary>Searched down to a foot laid sunk (<see cref="BuildDown"/>'s sunkFoot, Emit's SinkStep): where the stair sunk
        /// below the finish may stand, by its centre (the caller's walked-line rule); null otherwise.</summary>
        public Func<Vector2, bool>? SunkAllowed;
        /// <summary>Whether a finish's sunk stair stands where <see cref="SunkAllowed"/> forbids it, by each lane's centre: searched
        /// up, the sunk stair lies on the road at the root; searched down it lies one step past wherever the last stair arrives, and
        /// a crest's flight that came in turned off its road laid it in the sea past the foot, refused after the search
        /// (RoadStairRuns.Blocked) with a dry way down there to be found.</summary>
        public bool SunkStepOut(Node n, float width)
        {
            if (SunkAllowed == null || n.Kind != StairPieceKind.Stair) return false;
            Vector2 middle = n.Edge + Forward(n.Heading) * (PieceRun / 2f), right = Right(n.Heading);
            int count = Lanes(width);
            for (int k = 0; k < count; k++)
                if (!SunkAllowed(middle + right * ((k + 0.5f) * PieceRun - width / 2f))) return true;
            return false;
        }

        /// <summary>
        /// Whether a top at <paramref name="n"/> steps off onto the landing it arrives on (<see cref="OnLanding"/>, read where
        /// that reads it, <see cref="ProudReach"/> past its edge) at a walking height the landing's surface rule refuses there
        /// (<see cref="SurfaceAllowed"/>: over a raised landing, RoadStairRuns.RaisedLandingSurfaceAllowed, no more than a step
        /// under its ground). Such a top is not an arrival: the walk off it is sunk in the landing, and every finish from it
        /// climbs a stair on from under the landing's surface, which clips it or misses its lip. Its search goes on to the
        /// stair over the landing. Its rises are whole metres from its road, and the one within half a rise of the ground at
        /// its edge (<see cref="ReachHeight"/>) is the one under the landing or the one over it by centimetres of ground: the
        /// Dvergr boss entrance at -3328,-5760 is left unconnected where its approach ends 0.45 m under its door landing (every
        /// finish refused: off the lip, in the location's rock), and reached where the same approach ends 0.49 m over it.
        /// </summary>
        public bool StepsOffUnderTheLanding(Node n)
        {
            if (OnLanding == null || SurfaceAllowed == null) return false;
            Vector2 off = n.Edge + Forward(n.Heading) * ProudReach;
            return OnLanding(off) && !SurfaceAllowed.Allowed(new Vector3(off.x, n.Height, off.y));
        }

        public bool SurfaceFits(bool stair, Vector2 start, float heading, float height, float width, float depth = PieceRun)
        {
            if (SurfaceAllowed == null) return true;
            if (Down && stair) { start += Forward(heading) * PieceRun; heading = Wrap(heading + 180f); height -= PieceRise; }
            // Wholly outside where the rule can refuse (SurfaceRule.RefusesOnlyIn), every point of the surface is allowed: read as
            // Surface lays it out (searched down, a stair is the stair up from its far end).
            if (SurfaceAllowed.RefusesOnlyIn is { } box && !SurfaceRule.Meets(box, start, heading, width, depth)) return true;
            return AllOnSurface(stair, start, heading, height, width, depth, SurfaceAllowed.Allowed);
        }

        /// <summary>Kept off earthwork (an approach: no cuts in a location's footprint, laid with less than
        /// StairCover.RoadStaircase): a piece's burial is read over its whole walking surface, its edges included
        /// (<see cref="Cover"/>), as the approach's refusal and the tests read it. A road's staircase cuts its rows out and
        /// keeps its inside reading (<see cref="Fit"/>).</summary>
        public bool KeptOffEarthwork => MaxBuried < StairCover.RoadStaircase;

        /// <summary>Its buried rows are shaped in (a terrace and a battered face, StairLayout.Shape.cs) rather than refused:
        /// a flight off a viaduct's deck or a road's staircase (<see cref="CutFlight"/>, set
        /// where each is laid). Never a staircase kept off earthwork (an approach: StairCover.ApproachSearch).</summary>
        public bool Shapes => (CutFlight || Footprint != null) && !KeptOffEarthwork;

        /// <summary>How deep the ground stands over a candidate piece's whole walking surface (<see cref="Surface"/>, read
        /// with <see cref="DeepestOver"/>: nothing allocated per candidate).</summary>
        public float Buried(bool stair, Vector2 start, float heading, float height, float width, Func<float, float, float> ground, float? most = null, float spacing = SurfaceSpacing)
        {
            if (Down && stair) { start += Forward(heading) * PieceRun; heading = Wrap(heading + 180f); height -= PieceRise; }
            return DeepestOver(stair, start, heading, height, width, PieceRun, ground, most ?? MaxBuried, spacing: spacing);
        }

        /// <summary>How deep the ground stands over the fillers of the wedge a turn opens, as the kit lays them (<see cref="StairLayout.WedgeBuried"/>).</summary>
        public float WedgeBuried(Vector2 pivot, float from, float height, int turn, float width, bool offFloor, Func<float, float, float> ground) =>
            StairLayout.WedgeBuried(pivot, from, height, turn, width, offFloor, Kit.Fillers, ground, MaxBuried);

        public float WedgeBuried(Vector2 pivot, float height, FillerPiece[] around, Func<float, float, float> ground, float spacing = SurfaceSpacing) =>
            StairLayout.WedgeBuried(pivot, height, around, ground, MaxBuried, spacing: spacing);

        public bool WedgeFits(Vector2 pivot, float from, float height, int turn, float width, bool offFloor) =>
            SurfaceAllowed == null || WedgeFits(pivot, height, StairFiller.Around(from, turn, width, offFloor, Kit.Fillers));

        public bool WedgeFits(Vector2 pivot, float height, FillerPiece[] around)
        {
            if (SurfaceAllowed == null) return true;
            for (int i = 0; i < around.Length; i++)
            {
                FillerPiece filler = StairFiller.At(around[i], pivot);
                if (!SurfaceFits(false, filler.Back, filler.Heading, height, filler.Across, filler.Depth)) return false;
            }
            return true;
        }

        public bool HasWedgeAllowedChecks => LaneAllowed != null || RoadAllowed != null || KeepOut != null;

        /// <summary>Whether every filler of the wedge, by its centre, stands where <see cref="LaneAllowed"/>
        /// lets a lane's walked piece stand (true without it): the fillers are walked pieces, judged after the search as a lane's are.
        /// And no filler's walking box, level at <paramref name="height"/> as AddWedge lays it, meets a
        /// structure's body (<see cref="KeepOut"/>).</summary>
        public bool WedgeAllowed(Vector2 pivot, float from, float height, int turn, float width, bool offFloor, bool wholeCorner = false) =>
            !HasWedgeAllowedChecks || WedgeAllowed(pivot, height, StairFiller.Around(from, turn, width, offFloor, Kit.Fillers, wholeCorner));

        public bool WedgeAllowed(Vector2 pivot, float height, FillerPiece[] around)
        {
            bool lanes = LaneAllowed != null, roads = RoadAllowed != null;
            if (!lanes && !roads && KeepOut == null) return true;
            float floorLow = roads ? height - PieceBodyUnder(Kit, stair: false) : 0f;
            for (int i = 0; i < around.Length; i++)
            {
                FillerPiece filler = StairFiller.At(around[i], pivot);
                Vector2 centre = filler.Back + Forward(filler.Heading) * (filler.Depth / 2f);
                if (lanes && !LaneAllowed!(centre)) return false;
                if (roads && !RoadAllowed!(centre, floorLow, height, filler.Heading)) return false;
                if (KeepOut != null && PieceMeets(KeepOut, false, filler.Back, filler.Heading, height, filler.Across, filler.Depth)) return false;
            }
            return true;
        }

        /// <summary>Whether something within reach holds up every filler of the wedge, as the kit will lay them (the fillers
        /// <see cref="AddWedge"/> lays: StairFiller.Choose's, read round the origin and moved to the pivot, allocating nothing,
        /// as the search asks it of every turn it tries): unchecked, a turn's fillers stood out over a drop beside the slope
        /// its stairs were held from, and the kit laid them hanging.</summary>
        public bool WedgeHeld(Vector2 pivot, float from, float height, int turn, float width, bool offFloor, Func<float, float, float> ground) =>
            WedgeHeld(pivot, height, StairFiller.Around(from, turn, width, offFloor, Kit.Fillers), ground);

        public bool WedgeHeld(Vector2 pivot, float height, FillerPiece[] around, Func<float, float, float> ground)
        {
            if (!StairLayout.Untrusted && Kit.Cornices && !Kit.IsWooden && float.IsPositiveInfinity(StairSupport.TrustedInside()))
                return true;
            for (int i = 0; i < around.Length; i++)
            {
                FillerPiece filler = StairFiller.At(around[i], pivot);
                if (!Holds(PieceWalk(Kit, filler.Prefab, filler.Back, filler.Heading, height, filler.Across, filler.Depth), ground)) return false;
            }
            return true;
        }
        /// <summary>What it is built of: whether a piece on a steep face can be held out from it.</summary>
        public StairKit Kit = StairKit.Stone;
        /// <summary>What holds up each piece, as already chosen on this ground for <see cref="Kit"/> (<see cref="Build"/>'s
        /// answers), or null: each chosen afresh.</summary>
        public StairSupport.Answered? Answered;
        /// <summary>What holds up a piece the search tries (<see cref="StairSupport.Choose"/>, the one owner), asked of
        /// <see cref="Answered"/> where there are answers.</summary>
        public StairSupport.Choice Choose(StairSupport.Walk w, Func<float, float, float> ground, bool needSide = true, float[]? knownMeanGround = null) =>
            Answered != null ? Answered.Choose(w, ground, !StairLayout.Untrusted, needSide, knownMeanGround) : StairSupport.Choose(Kit, w, ground, !StairLayout.Untrusted, needSide, knownMeanGround);
        /// <summary>Whether something within reach holds up a piece the search asks nothing else of (a wedge's filler, a
        /// switchback's floor): <see cref="Choose"/>'s verdict, trusted in the search as <see cref="StairSupport.Holds"/> trusts it.</summary>
        public bool Holds(StairSupport.Walk w, Func<float, float, float> ground) =>
            !StairLayout.Untrusted ? (Answered != null ? Answered.Holds(w, ground) : StairSupport.Holds(Kit, w, ground, true)) : !Choose(w, ground).Refused;
        /// <summary>The first piece is a stair, not a floor: the staircase comes up out of the ground it starts on.</summary>
        public bool StairFirst;
        /// <summary>Set: the heading a road arrives on at the staircase's lower end, where the climb starts (the caller
        /// reckons which end that is: Build does not turn it round when it climbs the other way); the first piece sets
        /// off within <see cref="FacingSteps"/> of it, never back across the road. Held to the road's heading as well
        /// (AlignSteps, a step more stair first), it holds both. Searched down (<see cref="Down"/>: BuildDown's
        /// footFacing), the foot is the goal: the rule is read where a finish is found (<see cref="FootHolds"/>), never at the root.</summary>
        public float? Facing;
        /// <summary>Searched down and laid again for a swing at its foot (RoadStairRuns.RowLay, the swing
        /// RoadStairRuns.SwingsAtItsFoot reads on a laid climb): a finish whose foot swings (<see cref="Swings"/>) is no finish
        /// (<see cref="FootHolds"/>).</summary>
        public bool HoldsSwing;
        /// <summary>Set: the heading a road leaves the staircase's top on (the caller reckons which end is the top); the last
        /// piece arrives within <see cref="FacingSteps"/> of it, and pieces near the top are priced by how far off it they
        /// head (<see cref="FootOffRoadWeight"/>).</summary>
        public float? TopFacing;
        /// <summary>Set: the staircase's root is a location's landing (laid up from it to a road above), and this the heading it
        /// climbs away on; every piece from the root through its first <see cref="ArrivalStairs"/> stairs heads within <see cref="ArrivalSteps"/> of it
        /// (<see cref="ArrivalHeld"/>).</summary>
        public float? IntoLocationFromRoot;
        /// <summary>Set with <see cref="IntoLocationFromRoot"/> when arriving at a doorway: holds the descending foot within
        /// <see cref="DoorArrivalSteps"/> of both the entrance heading and the doorway bearing (<see cref="IntoTowardFromRoot"/>).</summary>
        public bool DoorArrivalFromRoot;
        public float? IntoTowardFromRoot;
        /// <summary>Set: the staircase's top is a location's landing, and this the point a walker coming onto it faces; the top
        /// and every piece back through its arriving stairs head within <see cref="AlignSteps"/> of it as seen from the top
        /// (<see cref="ArrivalHeld"/>).</summary>
        public Vector2? IntoLocationAtTop;
        /// <summary>Set with <see cref="IntoLocationAtTop"/> where the landing is an entrance's: the entrance's own heading in
        /// (RoadStairRuns.IntoTheEntrance), held in place of the bearing to the point.</summary>
        public float? IntoHeadingAtTop;
        /// <summary>What the hold on how it arrives at a location's landing turned away in this leg's search
        /// (<see cref="StairPlan.HeldToFace"/>).</summary>
        public int HeldToFace;
        /// <summary>First pieces off the root this leg's search kept, and turned away buried (<see cref="StairPlan.FitOffRoot"/>).</summary>
        public int FitOffRoot, BuriedOffRoot;
        /// <summary>The direction, the search's one parameter for it: searched down from its top (<see cref="BuildDown"/>), every
        /// stair a rise lower (<see cref="Rise"/>) and a stair tried from its high edge (<see cref="Surface"/>,
        /// <see cref="Buried"/>); the moves, prices and rules are the same both ways (<see cref="Expand"/>), and which end is
        /// the root is the caller's (<see cref="StraightOffRoot"/>).</summary>
        public bool Down;
        /// <summary>What a stair climbs, searched this way: a rise up, or searched down a rise down.</summary>
        public float Rise => Down ? -PieceRise : PieceRise;
        /// <summary>The root is a row already laid that the staircase carries straight on (no turn off it): a crest's top stair
        /// it goes down back to back from (<see cref="BuildDown"/>), or a deck's row (StairLayout.StraightOffTheRow, a flight
        /// off a viaduct's deck either way).</summary>
        public bool StraightOffRoot;
        /// <summary>Set: the staircase sets off from a road's end on its ring (<see cref="RoadEndRing.Starts"/>): its first piece
        /// is one of these, priced by them, not turned off the root.</summary>
        public List<RoadEndRing.Start>? RingStarts;
        /// <summary>Set: the staircase's top meets a road's end on its ring (<see cref="OnTheRing"/>), with
        /// <see cref="TopLandings"/> floors carried on past its last row.</summary>
        public RoadEndRing? TopRing;
        public int TopLandings;

        /// <summary>How far from the corridor a piece may stand: <see cref="CorridorHalfWidth"/>, or wider for a wide staircase with
        /// a relaxed search (<see cref="RetryCorridorExtra"/>).</summary>
        public float CorridorHalf = CorridorHalfWidth;
        /// <summary>A staircase wider than a stair: where each lane of a row may stand, by its walked piece's
        /// centre (StairLayout.LaneKeep, RoadStairRuns.WalkedPieceBlocked: the check the road makes of the layout after its search).</summary>
        public Func<Vector2, bool>? LaneAllowed;
        /// <summary>Height-aware road-headroom keep-out per walked piece (centre, body underside, top surface, laid heading), read
        /// from StairLayout.RoadKeep: blocks pieces that violate player headroom over a road while allowing high pass-overs.</summary>
        public Func<Vector2, float, float, float, bool>? RoadAllowed;
        /// <summary>The structure bodies every piece's walking box keeps out of (StairKeepOut), in every
        /// search, up or down, laid while one is set on this thread (<see cref="KeptOut"/>, set where a flight off a deck is laid);
        /// null otherwise.</summary>
        public StairKeepOut? KeepOut = KeptOut;
        /// <summary>The search's one keep-out question for a row <paramref name="width"/> wide set off from <paramref name="start"/>
        /// on <paramref name="heading"/> at <paramref name="height"/>, a stair rising <paramref name="rise"/> (down: negative) or a
        /// floor: every lane centre stands where <see cref="LaneAllowed"/> and <see cref="RoadAllowed"/> let it (asked only with
        /// <paramref name="lanes"/>), and no walking box of the row as it is laid (ClearanceOf: a stair down is laid from its low
        /// edge, turned round) meets <see cref="KeepOut"/>'s bodies. True with none set.</summary>
        public bool LanesAllowed(Vector2 start, float heading, float height, float rise, float width, StairPieceKind kind, bool lanes = true)
        {
            Vector2 dir = Forward(heading);
            bool stair = kind == StairPieceKind.Stair;
            if (lanes && (LaneAllowed != null || RoadAllowed != null))
            {
                Vector2 middle = start + dir * (PieceRun / 2f), right = Right(heading);
                int count = Lanes(width);
                float laidBase = stair && rise < 0f ? height + rise : height;
                float bodyLow = RoadAllowed != null ? laidBase - PieceBodyUnder(Kit, stair) : 0f;
                float top = stair ? laidBase + PieceRise : height;
                float laidHeading = stair && rise < 0f ? Wrap(heading + 180f) : heading;
                for (int k = 0; k < count; k++)
                {
                    Vector2 p = middle + right * ((k + 0.5f) * PieceRun - width / 2f);
                    if (LaneAllowed != null && !LaneAllowed(p)) return false;
                    if (RoadAllowed != null && !RoadAllowed(p, bodyLow, top, laidHeading)) return false;
                }
            }
            if (KeepOut == null) return true;
            return stair && rise < 0f
                ? !PieceMeets(KeepOut, true, start + dir * PieceRun, Wrap(heading + 180f), height + rise, width, PieceRun)
                : !PieceMeets(KeepOut, stair, start, heading, height, width, PieceRun);
        }
        public bool InCorridor(Vector2 p)
        {
            if (Allowed != null && !Allowed(p)) return false;
            if (Corridor == null || Corridor.Count == 0) return true;
            float halfSq = CorridorHalf * CorridorHalf;
            if (Chords != null)
                foreach (var (from, to) in Chords)
                    if (Geometry2D.WithinSegment(p, from, to, CorridorHalf, halfSq)) return true;
            if (Corridor.Count == 1)
            {
                float dx = p.x - Corridor[0].x, dy = p.y - Corridor[0].y;
                float dSq = dx * dx + dy * dy;
                return dSq <= halfSq - 1e-3f || (dSq <= halfSq + 1e-3f && Vector2.Distance(p, Corridor[0]) <= CorridorHalf);
            }
            float[] boxes = SegmentBoxes(Corridor);
            // Only the segments whose boxes reach the grid cell p stands in (BoxGrid): every other box leaves p outside it.
            int[]? near = BoxGrid(boxes).Near(p);
            if (near == null) return false;
            for (int k = 0; k < near.Length; k++)
            {
                int i = near[k];
                // Beyond the segment's box grown by the half width: farther than that from the segment.
                int b = 4 * (i - 1);
                if (p.x < boxes[b] || p.x > boxes[b + 1] || p.y < boxes[b + 2] || p.y > boxes[b + 3]) continue;
                if (Geometry2D.WithinSegment(p, Corridor[i - 1], Corridor[i], CorridorHalf, halfSq)) return true;
            }
            return false;
        }
        // The segments' boxes (SegmentBoxes) filed by the grid cells each reaches, made once per boxes: a candidate piece reads
        // the few segments filed in its own cell, not the box of every segment of up to 250 m of road (the search asks it of
        // nearly every row it tries).
        private float[]? m_gridOf;
        private CorridorGrid? m_grid;
        private CorridorGrid BoxGrid(float[] boxes)
        {
            if (m_grid != null && ReferenceEquals(m_gridOf, boxes)) return m_grid;
            m_gridOf = boxes;
            return m_grid = new CorridorGrid(boxes);
        }
        // Each corridor segment's box grown by the half width (and a little for rounding), worked out once per corridor:
        // a candidate piece is tested against the few segments near it, not every segment of up to 250 m of road.
        private IReadOnlyList<Vector2>? m_boxedCorridor;
        private float[]? m_boxes;
        private float[] SegmentBoxes(IReadOnlyList<Vector2> corridor)
        {
            if (m_boxes != null && ReferenceEquals(m_boxedCorridor, corridor) && m_boxes.Length == 4 * (corridor.Count - 1)) return m_boxes;
            var boxes = new float[4 * (corridor.Count - 1)];
            float grow = CorridorHalf + 0.01f;
            for (int i = 1; i < corridor.Count; i++)
            {
                Vector2 a = corridor[i - 1], c = corridor[i];
                int b = 4 * (i - 1);
                boxes[b] = Mathf.Min(a.x, c.x) - grow; boxes[b + 1] = Mathf.Max(a.x, c.x) + grow;
                boxes[b + 2] = Mathf.Min(a.y, c.y) - grow; boxes[b + 3] = Mathf.Max(a.y, c.y) + grow;
            }
            m_boxedCorridor = corridor;
            return m_boxes = boxes;
        }

        /// <summary>The leg from waypoint <paramref name="g"/> on: this route's every rule, its tallies afresh (the one copy,
        /// searched up or down).</summary>
        public Route Leg(int g) => new(Goals.GetRange(g, Goals.Count - g), GoalHeight)
        {
            StartAligned = StartAligned, EndHeading = EndHeading, Corridor = Corridor, Chords = Chords, MaxBuried = MaxBuried, Footprint = Footprint,
            ArriveWithin = ArriveWithin, Allowed = Allowed, LaneAllowed = LaneAllowed, RoadAllowed = RoadAllowed, ExitAllowed = ExitAllowed, OnLanding = OnLanding,
            SurfaceAllowed = SurfaceAllowed, Kit = Kit, StairFirst = StairFirst, Facing = Facing, HoldsSwing = HoldsSwing, TopFacing = TopFacing, TopRing = TopRing,
            TopLandings = TopLandings, RingStarts = RingStarts, IntoLocationFromRoot = IntoLocationFromRoot, IntoLocationAtTop = IntoLocationAtTop,
            IntoHeadingAtTop = IntoHeadingAtTop, Answered = Answered, CorridorHalf = CorridorHalf, Down = Down, StraightOffRoot = StraightOffRoot, KeepOut = KeepOut,
            SunkAllowed = SunkAllowed, RestFloors = RestFloors, ShapedLimit = ShapedLimit,
        };

        /// <summary>The rules a staircase of any width is searched by, either way: its corridor's half width (wider
        /// in a relaxed search) and where its lanes may stand (StairLayout.LaneKeep, RoadKeep, at every width).</summary>
        public Route Wide()
        {
            CorridorHalf = CorridorHalfFor();
            LaneAllowed = StairLayout.LaneKeep;
            RoadAllowed = StairLayout.RoadKeep;
            return this;
        }

        public Route(List<Vector2> goals, float goalHeight)
        {
            Goals = goals;
            GoalHeight = goalHeight;
            Tail = new float[goals.Count];
            for (int g = goals.Count - 2; g >= 0; g--) Tail[g] = Tail[g + 1] + Vector2.Distance(goals[g], goals[g + 1]);
        }
        public Vector2 Final => Goals[Goals.Count - 1];
        public int Last => Goals.Count - 1;

        /// <summary>The waypoint an edge here heads for next. A waypoint is passed
        /// once the edge comes close to it, or is already nearer the waypoint after
        /// it than the waypoint itself is: a stair cannot always step onto a point.</summary>
        public int Advance(int goal, Vector2 edge)
        {
            while (goal < Last && (Vector2.Distance(edge, Goals[goal]) <= WaypointReach ||
                   Vector2.Distance(edge, Goals[goal + 1]) < Vector2.Distance(Goals[goal], Goals[goal + 1]))) goal++;
            return goal;
        }
    }

    /// <summary>The least walking still needed: never less than the route left
    /// (to the next waypoint, then waypoint to waypoint), and never less than one
    /// stair run per stair rise still to climb. Climbing past the goal must be
    /// walked back down.</summary>
    private static float Remaining(Node node, Route route) => Remaining(node.Edge, node.Goal, node.Height, route) + RestsLeft(node, route);

    /// <summary>The least the rests still owed cost: a floor walked for each <see cref="RestEveryMax"/> stairs left to climb,
    /// or each stair past the due count where none is laid, whichever is less. Left out, every path paid for its rests
    /// as it went and none in prospect, and the search widened until its budget ran out on a long face.</summary>
    private static float RestsLeft(Node node, Route route)
    {
        float rise = FloatBits.Abs(route.GoalHeight - node.Height);
        int stairs = WholeStairs(rise, RiseRounding.Nearest), climbed = node.SinceRest + stairs;
        float floors = climbed / RestEveryMax * (PieceRun + LandingWeight);
        float overdue = Math.Max(0, Math.Min(climbed, node.RestDue + RestOverdueMost) - Math.Max(node.RestDue, node.SinceRest)) * RestPrice;
        return Mathf.Min(floors, overdue);
    }

    private static float Remaining(Vector2 edge, int goal, float height, Route route)
    {
        float distance = Vector2.Distance(edge, route.Goals[goal]) + route.Tail[goal];
        float rise = (route.GoalHeight - height) * Math.Sign(route.Rise);
        float climb = rise > 0f ? rise * PieceRun / PieceRise : -rise * PieceRun / PieceRise * 2f;
        return Mathf.Max(distance, climb);
    }

    private static readonly StairPieceKind[] Kinds = { StairPieceKind.Stair, StairPieceKind.Landing };

    /// <summary>A staircase's search, at every width, keeps each lane's walked piece out of
    /// water and locations as the road's check after the search judges it (RoadStairRuns.WalkedPieceBlocked, the one rule Blocked
    /// reads), set by RoadStairRuns.LayOut on this thread for its search; null otherwise.</summary>
    [ThreadStatic] internal static Func<Vector2, bool>? LaneKeep;

    /// <summary>Height-aware road-headroom keep-out during layout search (centre, piece body underside, top surface, laid heading):
    /// blocks walked pieces that would violate player headroom over a road (RoadStairRuns.RoadClearance, sharing OverRoad /
    /// RoadHeadroomRange / RockClearances.Top), while letting high flights pass over roads with full headroom. Set on this thread
    /// while laying a deck-row staircase (RoadStairRuns.RowLay); null otherwise.</summary>
    [ThreadStatic] internal static Func<Vector2, float, float, float, bool>? RoadKeep;

    /// <summary>Set on this thread while a staircase that found no layout is searched again relaxed (<see cref="Searched"/>: the
    /// retry; <see cref="RetryCorridorExtra"/>, <see cref="RetryStallFactor"/>, <see cref="RetryHeuristic"/>).</summary>
    [ThreadStatic] internal static bool Relaxing;

    /// <summary>Set on this thread while a staircase search skips the relaxed retry (<see cref="Searched"/>) on low-yield
    /// fallback passes (e.g. unswung relays).</summary>
    [ThreadStatic] internal static bool SkipRelaxedRetry;

    /// <summary>Divisor (&gt;= 1) applied to the relaxed retry's leg and total expansion budgets on road staircase searches
    /// (0 or 1 = full budget, leaving location approaches untouched).</summary>
    [ThreadStatic] internal static int RelaxedBudgetDivisor;

    /// <summary>Set on this thread while a trusted layout the full check rejected is searched again untrusted (<see cref="Build"/>).</summary>
    [ThreadStatic] internal static bool Untrusted;

    /// <summary>Set on this thread while a flight is laid on from a structure's deck row (<see cref="RoadStairRuns.DeckFlight"/>,
    /// up or down): its first piece leaves the row straight on, no turn and no side exit off it (read by a climb, Build; a
    /// flight searched down, BuildDown, always leaves its row so).</summary>
    [ThreadStatic] internal static bool StraightOffTheRow;

    /// <summary>Set on this thread while a flight off a structure's deck is laid (<see cref="RoadStairRuns.DeckFlight"/>, up or
    /// down; <see cref="RoadStairRuns.RowLay.Deck"/>). Such a flight is never priced to hug the slope (hug pricing is for
    /// staircases on land; <see cref="HugsAt"/>).</summary>
    [ThreadStatic] internal static bool OffADeck;
    /// <summary>Set on this thread while a climb whose foot swung is laid again (RoadStairRuns.Unswung, a road staircase's
    /// remedy as a deck flight's): its search refuses a finish whose foot swings (<see cref="Route.HoldsSwing"/>,
    /// <see cref="FootHolds"/>), as a flight searched down with holdSwing does.</summary>
    [ThreadStatic] internal static bool HoldSwing;
    /// <summary>Set on this thread while a flight off a viaduct's deck is laid (RoadStairRuns.RowLay.KeepOut):
    /// the bodies every route of its search keeps its walk out of (<see cref="Route.KeepOut"/>).</summary>
    [ThreadStatic] internal static StairKeepOut? KeptOut;

    /// <summary>How far from its corridor a piece of a staircase of any width may stand (Route.CorridorHalf, the one
    /// formula): <see cref="CorridorHalfWidth"/>, wider in a relaxed search (RetryCorridorExtra), at any width.</summary>
    internal static float CorridorHalfFor() =>
        CorridorHalfWidth + (StairLayout.Relaxing ? RetryCorridorExtra : 0f);

    /// <summary>Measuring only (the roads log's search line): what the staircase searches spent, searched up [0] and down [1]:
    /// searches, pieces expanded, rows tried (every move's, <see cref="Expand"/>'s Candidate), of them the block model's 180's
    /// rows laid as one move off a piece whose state was taken, the rows not fitted for ending in a state already expanded
    /// (<see cref="AlreadyExpanded"/>), the searches run again fitting every row, and the time, summed over threads. Decides nothing.</summary>
    internal static readonly long[] SearchCount = new long[2], SearchExpansions = new long[2], SearchRows = new long[2], Search180Rows = new long[2],
        SearchSkipped = new long[2], SearchAgain = new long[2], SearchTicks = new long[2];
    [ThreadStatic] private static long t_rows, t_rows180, t_skipped, t_trenchRefused;
    internal static void ClearSearchCost()
    {
        foreach (long[] a in new[] { SearchCount, SearchExpansions, SearchRows, Search180Rows, SearchSkipped, SearchAgain, SearchTicks }) Array.Clear(a, 0, a.Length);
        while (s_searches.TryDequeue(out _)) { }
        s_trustCatches.Clear();
        ShapedTerraceCapped = ShapedNeverMet = ShapedFaceCapped = WedgeNeverMet = WedgeFaceCapped = 0;
    }

    // Search counters (log only, with the roads log; decides nothing). Every layout search (BuildOnce: one
    // search ladder over its legs) is recorded with who asked for it: the road's lay tier (SearchTier: W0 the first lay, W1-W5 the
    // whole-road re-lays), the caller's cause (SearchCause: the stretch's ladder, merge, ridge, valley, approach tries, flights),
    // and Searched's own retries (L1 relaxed, L2 untrusted) and BuildPads' (L3 stair first). Whether its layout is in the network
    // is read at the generation's end against the built staircases' walked pieces (SearchTally).
    /// <summary>Who asked for the layouts searched on this thread now (search counters, log only): a stretch's cause.</summary>
    [ThreadStatic] internal static string? SearchCause;
    /// <summary>The whole-road lay the searches on this thread belong to (search counters, log only).</summary>
    [ThreadStatic] internal static string? SearchTier;
    /// <summary>The retry marks of the searches on this thread now (L1 relaxed, L2 untrusted, L3 stair first; search counters, log only).</summary>
    [ThreadStatic] private static string? t_searchMod;
    [ThreadStatic] private static int t_searchedAgain;
    private sealed class SearchRecord
    {
        public string Key = "";
        public long Ticks;
        public int Expansions, Outcome, Again, ShapedRows;
        public float MaxCut;
        public long[]? Walk;
    }
    private static readonly System.Collections.Concurrent.ConcurrentQueue<SearchRecord> s_searches = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> s_trustCatches = new();
    /// <summary>Search counters: the shaped face's refusals by cause (<see cref="ShapedFace"/>, <see cref="WedgeFace"/>).</summary>
    internal static long ShapedTerraceCapped, ShapedNeverMet, ShapedFaceCapped, WedgeNeverMet, WedgeFaceCapped;

    private static long PointKey(Vector3 p) => ((long)FloatBits.ToInt(p.x) << 32) ^ (uint)FloatBits.ToInt(p.z)
        ^ ((long)FloatBits.ToInt(p.y) * 0x9E3779B1L);

    private static void RecordSearch(StairPlan plan, long began, int again, bool stairFirst, StairKit kit)
    {
        string r = plan.Reason ?? "";
        int outcome = plan.Reached ? 0 : r.Contains("no nearer") ? 1 : r.Contains("not reached within") || r.Contains("budget spent") ? 2
            : r.Contains("no piece fits") ? 3 : 4;
        long[]? walk = null;
        if (plan.Reached)
        {
            var keys = new List<long>();
            foreach (StairPiece p in plan.Pieces)
                if (p.Kind is StairPieceKind.Stair or StairPieceKind.Landing) keys.Add(PointKey(p.Position));
            walk = keys.ToArray();
        }
        string mod = t_searchMod + (stairFirst ? "L3" : "");
        s_searches.Enqueue(new SearchRecord
        {
            Key = $"{SearchTier ?? "-"} {SearchCause ?? "untagged"} {(mod.Length == 0 ? "-" : mod)} {kit.Name}",
            Ticks = System.Diagnostics.Stopwatch.GetTimestamp() - began, Expansions = plan.Expansions, Outcome = outcome, Again = again,
            ShapedRows = plan.ShapedRows, MaxCut = plan.MaxCut, Walk = walk,
        });
    }

    /// <summary>Search counters (the roads log's search tally, log only): every layout search by tier, cause, retry and kit: searches,
    /// reached, stalled ("no nearer the goal"), out of budget, no piece fits, other; kept (at least half its walked pieces stand in
    /// <paramref name="built"/>, the network's staircases as built), expansions, time summed over threads and its kept share, searches
    /// run again (S5); then the totals, the time on layouts never kept, the kept layouts' cuts, the trust catches by kit and class,
    /// and the shaped face's refusals by cause.</summary>
    internal static IEnumerable<string> SearchTally(IReadOnlyList<StairRun> built)
    {
        var walked = new HashSet<long>();
        foreach (StairRun run in built)
            foreach (StructurePiece p in run.Pieces)
                if (p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor) walked.Add(PointKey(p.Position));
        var rows = new SortedDictionary<string, long[]>(StringComparer.Ordinal);
        long all = 0, keptTicks = 0, n = 0, kept = 0, keptShaped = 0, over4 = 0, over6 = 0, over8 = 0;
        float deepest = 0f;
        double f = System.Diagnostics.Stopwatch.Frequency;
        foreach (SearchRecord s in s_searches)
        {
            bool isKept = false;
            if (s.Walk is { Length: > 0 } w)
            {
                int on = 0;
                foreach (long k in w) if (walked.Contains(k)) on++;
                isKept = 2 * on >= w.Length;
            }
            if (!rows.TryGetValue(s.Key, out long[]? row)) rows[s.Key] = row = new long[11];
            row[0]++; row[1 + s.Outcome]++;
            if (isKept) { row[6]++; row[9] += s.Ticks; }
            row[7] += s.Expansions; row[8] += s.Ticks; row[10] += s.Again;
            n++; all += s.Ticks;
            if (!isKept) continue;
            kept++; keptTicks += s.Ticks;
            if (s.ShapedRows > 0) keptShaped++;
            deepest = Mathf.Max(deepest, s.MaxCut);
            if (s.MaxCut > 4f) over4++;
            if (s.MaxCut > 6f) over6++;
            if (s.MaxCut > RoadRules.OfNetwork.ShapedLimit) over8++;
        }
        foreach (var kv in rows)
        {
            long[] r = kv.Value;
            yield return FormattableString.Invariant(
                $"[STAIRS] search tally {kv.Key}: {r[0]} searches, reached {r[1]}, stalled {r[2]}, budget {r[3]}, nofit {r[4]}, other {r[5]}, kept {r[6]}, expanded {r[7]}, {r[8] / f:F2} s, kept {r[9] / f:F2} s, again {r[10]}");
        }
        yield return FormattableString.Invariant(
            $"[STAIRS] search tally totals: {n} searches, {kept} kept, {all / f:F1} s summed over threads, {(all - keptTicks) / f:F1} s on searches never kept ({(all == 0 ? 0 : 100.0 * (all - keptTicks) / all):F1} %); kept layouts shaped {keptShaped}, deepest cut {deepest:F2} m, cuts over 4 m {over4}, over 6 m {over6}, over the cap {over8}; built walked pieces {walked.Count}");
        yield return "[STAIRS] search tally trust catches (kittrust, by kit and class): "
            + (s_trustCatches.IsEmpty ? "none" : string.Join("; ", System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderByDescending(s_trustCatches, kv => kv.Value), kv => $"{kv.Value} {kv.Key}")));
        yield return FormattableString.Invariant(
            $"[STAIRS] search tally shaped face refusals: row terrace past the cap {ShapedTerraceCapped}, row batter never meets the slope {ShapedNeverMet}, row face past the cap {ShapedFaceCapped}; wedge batter never meets {WedgeNeverMet}, wedge face past the cap {WedgeFaceCapped}; TrustRejects {TrustRejects}, RelaxedRetries {RelaxedRetries}, SearchAgain {SearchAgain[0] + SearchAgain[1]}");
    }
    internal static string SearchCost()
    {
        string One(int d) => FormattableString.Invariant(
            $"{(d == 0 ? "up" : "down")} {SearchCount[d]} searches, {SearchExpansions[d]} expanded, {SearchRows[d]} rows tried ({Search180Rows[d]} in a 180's rows off a taken state, {SearchSkipped[d]} not fitted into an expanded state, {SearchAgain[d]} searches run again), {SearchTicks[d] * 1.0 / System.Diagnostics.Stopwatch.Frequency:F1} s");
        return One(0) + "; " + One(1);
    }

#if ROADS_TESTS
    /// <summary>Tests: set on a thread, every move <see cref="Expand"/> offers off a piece (before the ground is read) is added.</summary>
    [ThreadStatic] internal static List<string>? OfferedForTests;

    /// <summary>Tests: whether a 180 off the last of <paramref name="rows"/> (as <see cref="MovesOffForTests"/> reads them) comes too
    /// soon after the last switchback (<see cref="TooSoonAfterASwitchback"/>).</summary>
    internal static bool TooSoonAfterASwitchbackForTests(string rows, float width, bool down) => TooSoonAfterASwitchback(ChainForTests(rows, width, down));

    private static Node ChainForTests(string rows, float width, bool down)
    {
        var root = new Node { Kind = StairPieceKind.Landing, Start = new Vector2(0f, -PieceRun), Edge = new Vector2(0f, 0f), Placed = true,
            Parent = new Node { Start = new Vector2(0f, -PieceRun), Edge = new Vector2(0f, -PieceRun), Placed = true } };
        Node node = root;
        foreach (char row in rows)
        {
            if (row == 'q')
            {
                // A floor off the square's side to the right: a second square's first row (the 180's first half).
                (Vector2 qs, Vector2 qp, float qside, float qh) = OffSide(node.Edge, node.Heading, 1, 0, width);
                node = new Node
                {
                    Parent = node, Kind = StairPieceKind.Landing, Start = qs, Edge = qs + Forward(qh) * PieceRun, Heading = qh, Height = node.Height,
                    OffSide = 1, Pivot = qp, WedgeFrom = qside, WedgeOffFloor = true, Centre = qs + Forward(qh) * (PieceRun / 2f),
                    Depth = node.Depth + 1, SinceRest = 0, RestDue = 99, Stepped = true,
                };
                continue;
            }
            if (row == 'p')
            {
                node = new Node
                {
                    Parent = node, Kind = StairPieceKind.Landing, Start = node.Edge, Edge = node.Edge + Right(node.Heading) * width, Heading = Wrap(node.Heading + 180f),
                    Height = node.Height, Switchback = 1, PadHeading = node.Heading, Depth = node.Depth + 1, Stepped = true, RestDue = 99,
                    Centre = node.Edge + Forward(node.Heading) * (PieceRun / 2f) + Right(node.Heading) * (width / 2f),
                };
                continue;
            }
            StairPieceKind kind = row == 's' ? StairPieceKind.Stair : StairPieceKind.Landing;
            node = new Node
            {
                Parent = node, Kind = kind, Start = node.Edge, Edge = node.Edge + Forward(node.Heading) * PieceRun, Heading = node.Heading,
                Height = node.Height + (kind == StairPieceKind.Stair ? (down ? -PieceRise : PieceRise) : 0f),
                Centre = node.Edge + Forward(node.Heading) * (PieceRun / 2f), Depth = node.Depth + 1, SinceRest = 1, RestDue = 99, Stepped = true,
            };
        }
        return node;
    }

    /// <summary>Tests: the moves the search offers off the last of <paramref name="rows"/> ('s' a stair, 'f' a floor, straight on
    /// north from a laid row at the origin; 'p' a switchback's pad to the right, the rows after it heading back; 'q' a floor off a
    /// square's side to the right, a second square's first row), <paramref name="width"/>
    /// wide, searched up (every stair a rise higher) or down (every stair a rise lower): the grammar alone, before any ground is read.</summary>
    internal static List<string> MovesOffForTests(string rows, float width, bool down, StairKit? kit = null, List<string>? made = null)
    {
        Node node = ChainForTests(rows, width, down);
        var route = new Route(new List<Vector2> { new(0f, 200f) }, down ? -100f : 100f) { Down = down, Kit = kit ?? StairKit.Stone }.Wide();
        var offered = new List<string>();
        List<string>? was = OfferedForTests;
        OfferedForTests = offered;
        var next = new List<Node>();
        try { Expand(node, route, (x, z) => 0f, width, next); }
        finally { OfferedForTests = was; }
        // The moves made (fitted on level ground at 0): each a row's kind, its small turn, the side it left a square from, whether
        // it is a 180's flight and whether that 180 was spaced (its second square laid a half row on, SpacedSquare).
        if (made != null)
            foreach (Node n in next)
                made.Add(FormattableString.Invariant($"{n.Kind} turn {n.TurnSteps} off {n.OffSide} 180 {n.Back180} spaced {n.Back180 && SpacedSquare(n.Parent!)}"));
        return offered;
    }

    /// <summary>Tests: a staircase coiled round a square pillar to its right, <paramref name="width"/> wide, in <paramref name="kit"/>,
    /// searched up from a laid row at the origin heading north: each side its <paramref name="side"/> rows ('s' a stair, 'f' a floor),
    /// then a corner of floors as deep as it is wide and a square turn right, <paramref name="loops"/> times round, then the
    /// <paramref name="last"/> rows on north over the first side. Whether the search lets the last row on
    /// (<see cref="CrossesItself"/>) and whether the build lays the staircase as the search would emit it (<see cref="OverItsOwnWalk"/>),
    /// on <paramref name="ground"/>.</summary>
    internal static (bool searchPasses, bool buildPasses) CoilForTests(string side, int loops, string last, float width, StairKit kit, Func<float, float, float> ground)
    {
        Node node = new()
        {
            Kind = StairPieceKind.Landing, Start = new Vector2(-width / 2f, -PieceRun), Edge = new Vector2(-width / 2f, 0f), Placed = true,
            Centre = new Vector2(-width / 2f, -PieceRun / 2f),
            Parent = new Node { Start = new Vector2(-width / 2f, -PieceRun), Edge = new Vector2(-width / 2f, -PieceRun), Placed = true },
        };
        Node Add(Node parent, StairPieceKind kind, Vector2 start, float heading) => new()
        {
            Parent = parent, Kind = kind, Start = start, Edge = start + Forward(heading) * PieceRun, Heading = heading,
            Height = parent.Height + (kind == StairPieceKind.Stair ? PieceRise : 0f), Centre = start + Forward(heading) * (PieceRun / 2f),
            Depth = parent.Depth + 1,
        };
        void Rows(string rows) { foreach (char r in rows) node = Add(node, r == 's' ? StairPieceKind.Stair : StairPieceKind.Landing, node.Edge, node.Heading); }
        for (int loop = 0; loop < loops; loop++)
            for (int face = 0; face < 4; face++)
            {
                Rows(side);
                Vector2 cornerStart = node.Edge;
                Rows(new string('f', Mathf.RoundToInt(width / PieceRun)));
                float h = node.Heading;
                Vector2 middle = cornerStart + Forward(h) * (width / 2f);
                node = Add(node, StairPieceKind.Landing, middle + Right(h) * (width / 2f), Wrap(h + 90f));
            }
        Rows(last);
        var route = new Route(new List<Vector2> { new(0f, 500f) }, 500f) { Kit = kit }.Wide();
        bool crosses = CrossesItself(node.Parent!, node.Centre, node.Heading, width,
            new Row(node.Start, node.Heading, node.Kind, node.Parent!.Height, node.Height - node.Parent.Height), route, ground, out _);
        var plan = new StairPlan { Kit = kit.Name };
        Emit(plan, node, ground, width, kit);
        return (!crosses, OverItsOwnWalk(plan) == null);
    }

    /// <summary>Tests: <see cref="Reverse"/> and emission of a staircase walked down from a laid row at <paramref name="top"/>,
    /// made of <paramref name="moves"/> as the search makes them: "s" a stair straight on, "s+N" a stair turned N heading
    /// steps, "f" a floor straight on, "p+1"/"p-1" a switchback's pad toward that side, "o+1,N"/"o-1,N" a stair off the
    /// square just laid from its side turned N more, "q+1"/"q-1" a floor off the square's side.</summary>
    internal static StairPlan LayDownForTests(StairContinuation top, IReadOnlyList<string> moves, float width, StairKit kit, Func<float, float, float> ground)
    {
        Node node = new()
        {
            Kind = top.Kind, Start = top.Edge - Forward(top.Heading) * PieceRun, Edge = top.Edge, Heading = top.Heading, Height = top.Height, Placed = true,
            Centre = top.Edge - Forward(top.Heading) * (PieceRun / 2f),
            Parent = new Node { Edge = top.Edge, Start = top.Edge, Heading = top.Heading, Height = top.Height, Placed = true },
        };
        var down = new List<Node>();
        foreach (string move in moves)
        {
            char m = move[0];
            string[] args = move.Length > 1 ? move.Substring(1).Split(',') : Array.Empty<string>();
            int a = args.Length > 0 ? int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 0;
            int b = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 0;
            Node child;
            if (m == 'p')
            {
                Vector2 returnStart = node.Edge + Right(node.Heading) * (a * width);
                child = new Node { Kind = StairPieceKind.Landing, Start = node.Edge, Edge = returnStart, Heading = Wrap(node.Heading + 180f), Height = node.Height,
                    Switchback = a, PadHeading = node.Heading, Centre = node.Edge + Forward(node.Heading) * (PieceRun / 2f) + Right(node.Heading) * (a * width / 2f) };
            }
            else if (m == 'o' || m == 'q' || m == 'Q')
            {
                StairPieceKind kind = m == 'o' ? StairPieceKind.Stair : StairPieceKind.Landing;
                (Vector2 start, Vector2 pivot, float side, float heading) = OffSide(node.Edge, node.Heading, a, b, width);
                // "Q": a spaced 180's second square, a half row (the kit's small piece) on past the first's side.
                if (m == 'Q') { start += Forward(heading) * kit.HalfFloor!.Value.Depth; pivot = start; }
                child = new Node { Kind = kind, Start = start, Edge = start + Forward(heading) * PieceRun, Heading = heading,
                    Height = node.Height - (kind == StairPieceKind.Stair ? PieceRise : 0f), TurnSteps = b, Pivot = pivot, OffSide = a,
                    WedgeFrom = side, WedgeOffFloor = true, Centre = start + Forward(heading) * (PieceRun / 2f),
                    Spaced = m == 'Q', SpacerHeading = heading };
            }
            else
            {
                StairPieceKind kind = m == 's' ? StairPieceKind.Stair : StairPieceKind.Landing;
                bool floorOnFloor = kind == StairPieceKind.Landing && node.Kind == StairPieceKind.Landing && node.Switchback == 0 && !node.Placed;
                float heading = Wrap(node.Heading + a * HeadingStep);
                (Vector2 start, Vector2 pivot) = TurnOff(node.Edge, node.Heading, heading, a, width / 2f, floorOnFloor);
                child = new Node { Kind = kind, Start = start, Edge = start + Forward(heading) * PieceRun, Heading = heading,
                    Height = node.Height - (kind == StairPieceKind.Stair ? PieceRise : 0f), TurnSteps = a, Pivot = pivot, Overlaps = floorOnFloor && a != 0,
                    WedgeFrom = node.Heading, WedgeOffFloor = node.Kind == StairPieceKind.Landing, Centre = start + Forward(heading) * (PieceRun / 2f) };
            }
            child.Parent = node;
            child.Depth = node.Depth + 1;
            down.Add(child);
            node = child;
        }
        var plan = new StairPlan { Kit = kit.Name, Reached = true, Reversed = true, BuiltDown = true };
        Emit(plan, Reverse(down), ground, width, kit);
        return plan;
    }
#endif

    /// <param name="finishes">Whether a piece finishes the staircase (its last leg's goal reached), if this leg is its last:
    /// only there may a flat run turn off the stair below it.</param>
    private static void Expand(Node node, Route route, Func<float, float, float> ground, float width, List<Node> next, Func<Node, bool>? finishes = null,
        int from180 = -1, int hand180 = 0, StateSet? expanded = null)
    {
        float half = width / 2f;
        Vector2 right = Right(node.Heading);
        RoadStairRuns.LatticeGround? fitLattice = ground.Target as RoadStairRuns.LatticeGround;
        RoadStairRuns.GroundScratch? fitScratch = fitLattice != null ? RoadStairRuns.FreshVertexReader(fitLattice.World) : null;
#if ROADS_TESTS
        // Tests (OfferedForTests): the 180's rows are one move, offered once.
        bool compoundRow = false;
#endif
        // Composed turns, searched from either end: every turn is the small turn stair to stair or the 90's move
        // off a square floor's side (OffSide), 180 the 90 twice (a second square off the first's side, the flight off its side),
        // and the 90 may carry a small turn (exactly 90 + 90 for the 180). No stair pivots 90 off a floor and no switchback node
        // is laid. A staircase searched down is turned round by Reverse, each move where it was tried.
        // The block model: no state between moves; the 180 is 90 + 90 laid as one move, priced as a switchback.
        int lanes = Lanes(width);
        bool square = EndsASquare(node, lanes);
        // A floor off a square's side (a second square, the 180's first half): never in a location's held arrival. The 180 is
        // also laid as one move (below).
        bool canQuarter = square && !(route.IntoLocationFromRoot.HasValue && node.Climbed < ArrivalStairs);
        int squareHand = 0;
        bool secondSquare = square && QuarterRows(node, out squareHand) == lanes;
        // A parapet kit's 180 (SpacedSwitchbacks) is also laid with its legs a half row apart, as one move off
        // every square it may leave from its side (below); its legs side by side (the two moves, every kit's) are priced dearer
        // (Candidate: SideBySidePrice), so the spaced form is the one laid where both fit.
        FillerKind? spacer = SpacedSwitchbacks(route.Kit);

        foreach (StairPieceKind kind in from180 >= 0 ? Array.Empty<StairPieceKind>() : Kinds)
        {
            // The first piece may face any of the hammer's sixteen headings: on
            // ground steeper than a flight it has to start across the slope.
            bool first = node.Parent == null;
            if (first && kind == StairPieceKind.Landing && route.StairFirst) continue;
            // A switchback's two legs are never both flat (StairChain.BackTracks): a pad come onto off a floor is left on a
            // stair.
            if (kind == StairPieceKind.Landing && node.Switchback != 0 && node.Parent!.Kind == StairPieceKind.Landing) continue;
            // Leaving a switchback the flight may bend one step off the
            // reverse heading, like any stair turn (a hand-built second switchback
            // turns 157.5 degrees). Three steps left a 67.5 degree wedge that
            // no filler covered, so the junction did not connect up well.
            bool floorOnFloor = kind == StairPieceKind.Landing && node.Kind == StairPieceKind.Landing && node.Switchback == 0 && !first;
            // A flat run turned off the stair below it (a join, as a stair off a flat run): only as the staircase's last row,
            // where it meets a road or another flight, or off a flight already laid that this one carries on from. Elsewhere it
            // lines up with the stair below it and turns floor over floor: turned anywhere, the search's floors multiplied
            // and its budgets ran out.
            bool joinOff = kind == StairPieceKind.Landing && node.Kind == StairPieceKind.Stair && node.Switchback == 0 && !first;
            // Coming up out of the road on a stair (StairFirst), it may set off a step further off the road's heading than
            // a floor would: a foot at Hildir's cave left the road 55 degrees off its heading and turned on the stairs.
            // Searched from either end: turned round (Reverse), the pad is laid along its own heading and the bend's wedge where
            // it was tried.
            // Off a location's landing (IntoLocationFromRoot), as far as its arrival is held (ArrivalSteps).
            int maxTurn = first ? (route.IntoLocationFromRoot.HasValue ? ArrivalSteps
                    : route.StartAligned ? AlignSteps + (route.StairFirst && kind == StairPieceKind.Stair ? 1 : 0) : 8)
                : node.Switchback != 0 ? MaxSwitchbackBendSteps
                : kind == StairPieceKind.Landing ? (floorOnFloor ? MaxFloorTurnSteps : joinOff && (finishes != null || node.Placed) ? MaxJoinTurnSteps : 0)
                : node.Kind == StairPieceKind.Landing ? MaxStairTurnSteps
                : MaxStairTurnSteps;
            // A root that is a row already laid and must be carried straight on (Route.StraightOffRoot): back to back with a crest's
            // top stair, or a deck's row, the flight's whole width on the deck's edge.
            if (route.StraightOffRoot && node.Placed) maxTurn = 0;
            // From a road's end, the first piece sets off from its ring (RoadEndRing): any start on the remaining arc, held to the
            // road's heading as a first piece off the root is (StartAligned), priced by the ring instead of OffRoadPrice.
            List<RoadEndRing.Start>? ring = first ? route.RingStarts : null;
            int lowest = first && !route.StartAligned ? -7 : -maxTurn;
            int regular = ring?.Count ?? maxTurn - lowest + 1;
            // The 90's moves off a square's side: a flight (either hand, any small turn), or a second square (either hand, the
            // 180's first half); off a second square, its flight round the same hand is the 180 (exactly 90 + 90).
            int offMoves = kind == StairPieceKind.Stair ? (square ? 2 * (2 * MaxStairTurnSteps + 1) : 0)
                : canQuarter ? 2 : 0;
            int choices = regular + offMoves;
            for (int c = 0; c < choices; c++)
            {
                int turn;
                float heading, startPrice;
                Vector2 start, pivot;
                bool off = c >= regular, back180 = false;
                int offSide = 0;
                float wedgeFrom = node.Heading;
                if (off)
                {
                    int k = c - regular, spread = 2 * MaxStairTurnSteps + 1;
                    int t = kind == StairPieceKind.Stair ? k % spread - MaxStairTurnSteps : 0;
                    offSide = kind == StairPieceKind.Stair ? (k < spread ? 1 : -1) : (k == 0 ? 1 : -1);
                    back180 = kind == StairPieceKind.Stair && secondSquare && offSide == squareHand;
                    // A flight between two switchbacks (MinFlightBetweenSwitchbacks).
                    if (back180 && TooSoonAfterASwitchback(node)) continue;
                    (start, pivot, wedgeFrom, heading) = OffSide(node.Edge, node.Heading, offSide, t, width);
                    turn = t;
                    startPrice = 0f;
                }
                else if (ring != null)
                {
                    RoadEndRing.Start from = ring[c];
                    heading = from.Heading;
                    turn = Mathf.RoundToInt((Wrap(heading - node.Heading + 180f) - 180f) / HeadingStep);
                    if (turn < lowest || turn > maxTurn) continue;
                    (start, pivot, startPrice) = (from.At, from.At, from.Price);
                }
                else
                {
                    turn = lowest + c;
                    heading = Wrap(node.Heading + turn * HeadingStep);
                    (start, pivot) = first ? (node.Edge, node.Edge) : TurnOff(node.Edge, node.Heading, heading, turn, half, floorOnFloor);
                    startPrice = first ? OffRoadPrice(heading, route.Facing) : 0f;
                }
                Node? made = Candidate(node, kind, first, floorOnFloor, joinOff, turn, heading, start, pivot, startPrice, off, offSide, back180, wedgeFrom);
                if (made != null) next.Add(made);
            }
        }


        // The block model's 180 (composed turns) is the two moves (a second square off a square's side, the flight off its
        // side on round the same hand). Off a piece of its squares whose state another run took first (Search, InA180) its
        // remaining rows are laid here as one move, from the row that piece reached: a second square off its side toward either
        // hand, and the flight off that one's side round the same hand (exactly 90 + 90), every row by the rules any row is laid
        // by (Candidate). Without it a flight searched down a shaft two lanes wide finds no way to turn back. Offered as one move
        // off every piece, it would be a quarter of every row the searches try, and generation a fifth slower.
#if ROADS_TESTS
        compoundRow = true;
#endif
        // Its rows are one move, each laid off the one before: every one is fitted (Candidate reads this).
        expanded = null;
        // A parapet kit's 180 with its legs a half row apart (SpacedSwitchbacks): one move off every first square a
        // floor may leave from its side (canQuarter: a fresh square, or one whose state another run took), the half row off its
        // side, the second square a half row on past it, and the flight off that one's side round the same hand with every small
        // turn the two moves' flight may take. Offered beside the legs side by side (the two moves, and the rows below off a
        // state taken), never instead of them: the search lays the cheaper, and side by side is the dearer (SideBySidePrice), so
        // where both lay the spaced form is laid, and where its half row, squares or flight do not fit, side by side.
        bool spaced180 = spacer != null && canQuarter && (from180 < 0 || from180 == lanes);
        if ((from180 >= 0 || spaced180) && node.Parent != null && !(route.IntoLocationFromRoot.HasValue && node.Climbed < ArrivalStairs))
            for (int hand = -1; hand <= 1; hand += 2)
            {
                if (hand180 != 0 && hand != hand180) continue;
                if (spaced180)
                {
#if ROADS_TESTS
                    OfferedForTests?.Add(FormattableString.Invariant($"180 toward {hand} spaced"));
#endif
                    // A flight between two switchbacks (MinFlightBetweenSwitchbacks), as the two moves hold it.
                    if (Lay180Squares(lanes, hand, spacer) is Node square2 && !TooSoonAfterASwitchback(square2))
                        for (int t = -MaxStairTurnSteps; t <= MaxStairTurnSteps; t++)
                        {
                            (Vector2 start, Vector2 pivot, float wedgeFrom, float heading) = OffSide(square2.Edge, square2.Heading, hand, t, width);
                            t_rows180++;
                            if (Candidate(square2, StairPieceKind.Stair, false, false, false, t, heading, start, pivot, 0f, true, hand, true, wedgeFrom) is Node flight)
                                next.Add(flight);
                        }
                }
                if (from180 < 0) continue;
#if ROADS_TESTS
                OfferedForTests?.Add(FormattableString.Invariant($"180 toward {hand}"));
#endif
                if (Lay180Squares(from180, hand, null) is not Node at) continue;
                (Vector2 rowStart, Vector2 rowPivot, float rowFrom, float rowHeading) = OffSide(at.Edge, at.Heading, hand, 0, width);
                t_rows180++;
                if (Candidate(at, StairPieceKind.Stair, false, false, false, 0, rowHeading, rowStart, rowPivot, 0f, true, hand, true, rowFrom) is Node row)
                    next.Add(row);
            }

        // A 180's rows before its flight, from row <from> (lanes: the second square's first row, off the first square's side
        // toward <hand>) to the second square's last, each by the rules any row is laid by (Candidate), read whole now
        // (the digging deferred to Resolve included: none is queued). With <small>, the second square a half row on past the
        // first's side, that half row its first row's join (Candidate reads it as a turn's wedge). Null where a row does not fit.
        Node? Lay180Squares(int from, int hand, FillerKind? small)
        {
            Node? at = node;
            for (int k = from; k < 2 * lanes && at != null; k++)
            {
                bool offRow = k == lanes;
                Vector2 rowStart = at.Edge, rowPivot = at.Edge;
                float rowHeading = at.Heading, rowFrom = at.Heading;
                if (offRow) (rowStart, rowPivot, rowFrom, rowHeading) = OffSide(at.Edge, at.Heading, hand, 0, width);
                FillerKind? rowSpacer = offRow ? small : null;
                if (rowSpacer is FillerKind half) { rowStart += Forward(rowHeading) * half.Depth; rowPivot = rowStart; }
                bool onFloor = at.Kind == StairPieceKind.Landing && at.Switchback == 0;
                bool offStair = at.Kind == StairPieceKind.Stair && at.Switchback == 0;
                t_rows180++;
                Node? row = Candidate(at, StairPieceKind.Landing, false, onFloor, offStair, 0, rowHeading, rowStart, rowPivot, 0f, offRow,
                    offRow ? hand : 0, false, rowFrom, rowSpacer);
                if (row != null && row.Pending != 0 && !Resolve(row, route, ground, width)) row = null;
                at = row;
            }
            return at;
        }


        // A row tried off <node> (the one owner of a row's checks and price, every move's): null where it does not fit.
        Node? Candidate(Node node, StairPieceKind kind, bool first, bool floorOnFloor, bool joinOff, int turn, float heading, Vector2 start,
            Vector2 pivot, float startPrice, bool off, int offSide, bool back180, float wedgeFrom, FillerKind? halfRow = null)
        {
            // A location's arrival held from the root (IntoLocationFromRoot): its first stairs climb away from the location.
            t_rows++;
#if ROADS_TESTS
            if (!compoundRow) OfferedForTests?.Add(FormattableString.Invariant($"{kind} turn {turn} off {offSide} 180 {back180}"));
#endif
            if (route.IntoLocationFromRoot.HasValue && node.Climbed < ArrivalStairs)
            {
                int rootSteps = route.DoorArrivalFromRoot ? DoorArrivalSteps : ArrivalSteps;
                if (!ArrivalHeld(heading, route.IntoLocationFromRoot.Value, rootSteps)
                    || (route.IntoTowardFromRoot.HasValue && !ArrivalHeld(heading, route.IntoTowardFromRoot.Value, rootSteps)))
                { route.HeldToFace++; return null; }
            }
            // The sharpest small turn, 67.5 degrees stair to stair, only off a stair that came straight on, never one after
            // another round a curl, and not at the foot, whose setting off from its road the foot's own rules decide.
            if (!first && kind == StairPieceKind.Stair && node.Kind == StairPieceKind.Stair && Math.Abs(turn) > 2
                && (node.TurnSteps != 0 || node.Parent?.Kind != StairPieceKind.Stair || node.Depth < SharpTurnFromDepth)) return null;
            var setOff = BackRunAfter(node, heading, kind, route, turnsBack: off && OffSideTurnsBack(kind, back180));
            if (setOff == null) return null;
            Vector2 dir = Forward(heading);

            Vector2 edge = start + dir * PieceRun;
            // Turned off the stair below, it must be the last row: within reach of the goal (Done says the rest below).
            bool lastRowOnly = joinOff && turn != 0 && !node.Placed;
            if (lastRowOnly && Vector2.Distance(edge, route.Final) > (route.ArriveWithin ?? ReachRadius)) return null;
            float rise = kind == StairPieceKind.Stair ? route.Rise : 0f;
            // A row ending in a state this search has already expanded would be dropped as it came off the queue: it is not
            // fitted (AlreadyExpanded says which rows that is exactly; the pieces come off in the same order).
            if (expanded != null && !first && AlreadyExpanded(expanded, node, kind, turn, offSide, edge, heading, rise, route, width, finishes != null))
            {
                expanded.Skipped++;
                t_skipped++;
                return null;
            }
            Vector2 middle = start + dir * (PieceRun / 2f);
            if (!route.InCorridor(middle)) return null;
            // A spaced 180's half row (Lay180Squares), this row's join: its pieces behind the row's start (its
            // pivot), read as a turn's wedge fillers are, by the same owners (cover, surface, lanes and keep-out, its own walk
            // crossed, supports clear of the walks under it, held), and kept in the corridor as a row's middle is. Laid as floors
            // cut to their cover (AddSpacer), never shaped: deeper, the 180 is laid side by side.
            FillerPiece[]? halfRowAround = halfRow is FillerKind halfPiece ? SpacerAround(halfPiece, heading, lanes) : null;
            float halfRowBuried = 0f;
            if (halfRowAround != null)
            {
                if (!route.InCorridor(pivot - dir * (halfRow!.Value.Depth / 2f))) return null;
                halfRowBuried = route.WedgeBuried(pivot, node.Height, halfRowAround, ground);
                if (halfRowBuried > route.MaxBuried) return null;
            }
            bool checkTrench = CutFlight && !OffADeck && route.Shapes && !route.KeptOffEarthwork && route.Footprint == null;
            // On approaches/footprints/deck flights (where Trench does not run), LanesAllowed runs cheap 2D footprint/keep-out
            // checks first to avoid Fit's 9 ground reads on blocked rows. On shaped road staircases, FitCandidate's early
            // trench rejection skips lane water/location/keep-out probes on tens of millions of trench-rejected rows.
            if (!checkTrench && !route.LanesAllowed(start, heading, node.Height, rise, width, kind)) return null;
            Vector2 right = Right(heading);
            float[] fitGround = t_fitGround ??= new float[9];
            float maxHighest = kind == StairPieceKind.Landing ? StairKit.WalkwayCap : float.PositiveInfinity;
            byte fitExit = FitCandidate(start, dir, right, half, node.Height, rise, ground, fitLattice, fitScratch,
                maxHighest, checkTrench, route.MaxBuried,
                out float floatGap, out float buried, out float highest, out float leftBuried, out float rightBuried, fitGround);
            if (fitExit == 1) return null;
            if (fitExit == 2)
            {
                t_trenchRefused++;
                return null;
            }
            if (route.KeptOffEarthwork) buried = route.Buried(kind == StairPieceKind.Stair, start, heading, node.Height, width, ground);
            // A row of an approach that hugs standing in a footprint is held there to the approach's cover over
            // its whole surface, never shaped (the writer leaves a footprint's ground to its location).
            bool inPrint = route.Footprint != null && InFootprint(route.Footprint, start, dir, right, half, node.Height, rise);
            if (inPrint)
            {
                if (!route.KeptOffEarthwork || (buried <= StairCover.ApproachSearch && route.MaxBuried < StairCover.ApproachSearch))
                    buried = route.Buried(kind == StairPieceKind.Stair, start, heading, node.Height, width, ground, StairCover.ApproachSearch);
                if (buried > StairCover.ApproachSearch) return null;
            }
            // A flat run on columns stands no higher over the ground than the walkway cap: above it the staircase climbs or goes round.
            if (kind == StairPieceKind.Landing && highest > StairKit.WalkwayCap) return null;
            // A road staircase row to be shaped that would be cut deeper than its cover on both
            // edges is a trench (Trench): fast-rejected here from Fit's edge burials before wedge checks or ShapedFace.
            // Applies only to road staircases shaped in (CutFlight && !OffADeck), not Location approaches (Footprint) or deck flights.
            if (CutFlight && !OffADeck && route.Shapes && buried > route.MaxBuried && Trench(leftBuried, rightBuried, route.MaxBuried))
            {
                t_trenchRefused++;
                return null;
            }
            if (checkTrench && !route.LanesAllowed(start, heading, node.Height, rise, width, kind)) return null;
            // The wedge a turn opens is filled level with the piece before (StairFiller): it is walked
            // too, and buried it needs earthwork as a piece does. Where a staircase is kept off earthwork
            // (an approach, laid with less than StairCover.RoadStaircase: no cuts in a location's footprint), its fillers are
            // read as a piece is, over their whole surface (StairLayout.WedgeBuried): unread, a turn on Hildir's cave's face leaves a
            // filler 0.6 m under the slope inside the cave's footprint, and the approach is refused. A road's staircase
            // cuts its fillers out instead: read there, the 82 m climb up the real face finds no way up.
            bool wedged = off ? turn != 0 : turn != 0 && !first && !floorOnFloor;
            bool wedgeOffFloor = off || node.Kind == StairPieceKind.Landing;
            // Searched down, the wedge read and kept as the climb fills it, from this row (the lower piece)
            // toward the one it was walked down from (ClimbWedge): its fillers hide under the upper stair, never stand up through
            // this one's treads.
            int wedgeTurn = turn;
            bool wedgeUp = route.Down;
            if (wedgeUp) (wedgeFrom, wedgeTurn, wedgeOffFloor) = ClimbWedge(wedgeFrom, turn, kind);
            FillerPiece[]? wedgeAround = null;
            FillerPiece[] WedgeAround() => wedgeAround ??= StairFiller.Around(wedgeFrom, wedgeTurn, width, wedgeOffFloor, route.Kit.Fillers);
            if (wedged && route.KeptOffEarthwork && buried <= route.MaxBuried)
                buried = Mathf.Max(buried, route.WedgeBuried(pivot, node.Height, WedgeAround(), ground));
            if (inPrint && wedged && WedgeBuried(pivot, node.Height, WedgeAround(), ground, StairCover.ApproachSearch, StairCover.ApproachSearch) > StairCover.ApproachSearch) return null;
            // CutFlight (a road staircase or a flight off a viaduct's deck): a buried row is laid in a terrace cut down to its walk, its face
            // battered back beside it (ShapedFace), within the earthwork cap, priced by the digging; else the stair would disappear
            // into the slope.
            // Past the first piece, the face (and the wedge's cut below) is read when the piece comes off the
            // queue (Resolve), priced at its least until then; a row too deep for the cap is still refused here.
            bool lazy = route.Shapes && !first;
            float shapedFace = buried > route.MaxBuried && route.Shapes
                ? lazy ? (buried + CutBelowSurface > route.ShapedLimit ? -1f : 0f) : ShapedFace(start, dir, right, width, node.Height, rise, ground, buried, route.ShapedLimit)
                : -1f;
            // Its own top's start pad is kept off its own cuts, as a Location's ground is (KeptPad): a row
            // whose cut would dig it is not laid there.
            if (KeptPad is KeptPadArea keptPad && buried > 0f && keptPad.RowDigs(start, dir, right, half, node.Height - (route.Down ? rise : 0f), ground))
            {
                return null;
            }
            if (buried > route.MaxBuried && shapedFace < 0f)
            {
                if (first) route.BuriedOffRoot++;
                return null;
            }
            // A cut flight's turn wedges are cut out too (AddCuts on its fillers): never past the terrain's cap, priced as its
            // rows' burial is.
            float wedgeCut = 0f;
            if (route.Shapes && wedged && !lazy)
            {
                float ignore = route.MaxBuried + CutBelowSurface <= route.ShapedLimit ? route.MaxBuried : 0f;
                wedgeCut = WedgeBuried(pivot, node.Height, WedgeAround(), ground, route.ShapedLimit, ignore);
                if (wedgeCut + CutBelowSurface > route.ShapedLimit) return null;
                if (wedgeCut <= route.MaxBuried) wedgeCut = 0f;
            }
            // Its battered face round the fillers (WedgeFace), within the cap and the reach; priced as a row's.
            float wedgeFace = 0f;
            if (wedgeCut > 0f)
            {
                wedgeFace = WedgeFace(pivot, node.Height, WedgeAround(), ground, route.ShapedLimit);
                if (wedgeFace < 0f) return null;
            }
            if (!route.SurfaceFits(kind == StairPieceKind.Stair, start, heading, node.Height, width)) return null;
            if (wedged && route.SurfaceAllowed != null && !route.WedgeFits(pivot, node.Height, WedgeAround())) return null;
            if (halfRowAround != null && !(route.WedgeFits(pivot, node.Height, halfRowAround) && route.WedgeAllowed(pivot, node.Height, halfRowAround))) return null;
            // A turn's wedge fillers keep the lanes' keep-out too (LaneAllowed), at every
            // width, read on the fillers AddWedge lays (a side turn's whole corner, wholeCorner).
            // And out of a structure's bodies (KeepOut).
            if (wedged && route.HasWedgeAllowedChecks)
            {
                FillerPiece[] allowedAround = off ? StairFiller.Around(wedgeFrom, wedgeTurn, width, wedgeOffFloor, route.Kit.Fillers, wholeCorner: true) : WedgeAround();
                if (!route.WedgeAllowed(pivot, node.Height, allowedAround)) return null;
            }
            // What holds it up, as the kit will lay it at first build (StairSupport, one owner): a wall, an arch or
            // corbel off the slope, or cornices; refused where nothing within reach holds it, and that way avoided.
            // So is a turn whose wedge's fillers nothing holds: the kit lays them as it lays the piece.
            StairSupport.Walk candHeld = SupportWalk(start, heading, node.Height, rise, width, kind, route.Kit);
            bool needSide = (route.KeepOut is { HasWalks: true }) || (route.Kit.Cornices && kind == StairPieceKind.Stair && node.Depth < EdgeStairs);
            float[]? knownMeanGround = kind != StairPieceKind.Stair || rise >= 0f ? fitGround : null;
            StairSupport.Choice support = route.Choose(candHeld, ground, needSide, knownMeanGround);
            var candRow = new Row(start, heading, kind, node.Height, rise);
            bool bridgedOverpass = false;
            if (support.Refused)
            {
                if (route.Kit.ArchSpanPrefab != null && CanBridgeRefusedCandidate(node, route, candRow, candHeld, width, ground))
                {
                    support = new StairSupport.Choice(StairSupport.Style.Wall, support.Side, 0, StairSupport.WallPrice * floatGap);
                    bridgedOverpass = true;
                }
                else
                {
                    Unheld(); return null;
                }
            }
            // The cheap test before the wedge's (a choice for each of its fillers).
            FillerPiece[]? emittedWedge = !wedged ? null : off
                ? StairFiller.Around(wedgeFrom, wedgeTurn, width, !wedgeUp || wedgeOffFloor, route.Kit.Fillers, wholeCorner: true)
                : WedgeAround();
            // Its join's pieces: the turn's wedge, or a spaced 180's half row (never both: that row does not turn).
            FillerPiece[]? joinPieces = emittedWedge ?? halfRowAround;
            if (CrossesItself(node, middle, heading, width, candRow, route, ground, out bool bridgedOwnWalk, joinPieces, pivot, node.Height)) return null;
            bridgedOverpass |= bridgedOwnWalk;
            if (route.KeepOut is { HasWalks: true } keepOut
                && !SupportsClearOfWalks(keepOut, candRow, width, route.Kit, support, joinPieces, pivot, node.Height, ground)) return null;
            bool wedgeHeld = (!wedged || route.WedgeHeld(pivot, node.Height, WedgeAround(), ground))
                && (halfRowAround == null || route.WedgeHeld(pivot, node.Height, halfRowAround, ground));
            if (!wedgeHeld)
            {
                Unheld();
                return null;
            }
            // The road's trench and ridge judge over the walk this row ends (RidgeOnItsWalk, RoadRidges.OnAWalk): asked after
            // support and self-crossing checks so rows they refuse skip the side-slope ground reads.
            if (RidgeOnItsWalk(node, start, edge, rise, ground) != null) return null;
            // At its foot (the first EdgeStairs stairs), no stair stands on a ledge with its side out past the ledge's
            // sharp edge: the flight turns to set off from the landing instead. A steady slope crossed, and everywhere
            // up the flight and at its top, stairs hug the ground (at the mountain cave at -2556.7,1554.2 the flight's foot
            // turns to start on the landing rather than stick out over the cliff's edge; its top steps are left as they are).
            float offEdge = kind == StairPieceKind.Stair && support.Style is not (StairSupport.Style.Arch or StairSupport.Style.Cornice)
                && node.Depth < EdgeStairs
                && !(node.Depth == 0 ? node : node.Parent!).Placed ? EdgeWeight * HangsOverEdge(start, dir, right, half, node.Height, ground) : 0f;

            // From this thread's pool (NodePool), as new.
            Node child = NodePool.Take();
            child.Parent = node;
            child.Kind = kind;
            child.Start = start;
            child.Edge = edge;
            child.Heading = heading;
            child.Height = node.Height + rise;
            child.TurnSteps = first ? 0 : turn;
            child.Overlaps = !off && floorOnFloor && turn != 0;
            child.OffSide = offSide;
            child.Back180 = back180;
            // A spaced 180's second square: the half row at its start, read by the rest judge with its row.
            if (halfRow != null) { child.Spaced = true; child.SpacerHeading = heading; }
            child.OffLattice = node.OffLattice ^ (halfRow != null);
            child.Pivot = pivot;
            child.Centre = middle;
            if (node.Parent == null)
            {
                child.HasBounds = true;
                child.MinX = child.MaxX = middle.x;
                child.MinZ = child.MaxZ = middle.y;
            }
            else if (node.HasBounds)
            {
                child.HasBounds = true;
                child.MinX = Mathf.Min(node.MinX, middle.x);
                child.MaxX = Mathf.Max(node.MaxX, middle.x);
                child.MinZ = Mathf.Min(node.MinZ, middle.y);
                child.MaxZ = Mathf.Max(node.MaxZ, middle.y);
            }
            child.Depth = node.Depth + 1;
            child.Float = floatGap;
            child.Buried = buried;
            child.Shaped = shapedFace >= 0f;
            child.WedgeShaped = wedgeCut > 0f;
            child.Pending = (byte)((lazy && shapedFace >= 0f ? 1 : 0) | (lazy && wedged ? 2 : 0));
            child.WedgeFrom = wedgeFrom;
            child.WedgeOffFloor = wedgeOffFloor;
            child.WedgeUp = wedgeUp;
            child.BackRun = setOff.Value.BackRun;
            child.FirstFlight = setOff.Value.Flight;
            child.FacedStairs = setOff.Value.Faced;
            child.Climbed = Math.Min(ArrivalStairs, node.Climbed + (kind == StairPieceKind.Stair ? 1 : 0));
            float sharp = !first && kind == StairPieceKind.Stair && node.Kind == StairPieceKind.Stair && Math.Abs(turn) > 2 ? SharpTurnPrice : 0f;
            child.SinceRest = kind == StairPieceKind.Stair ? node.SinceRest + 1 : 0;
            child.RestDue = kind == StairPieceKind.Stair ? node.RestDue : RestDueAt(edge);
            child.Stepped = node.Stepped || kind == StairPieceKind.Stair;
            if (kind == StairPieceKind.Landing) CarryLevelRun(child, node, child.Centre, null, ground);
            // A level run is a rest at most, unless it carries the road over a dip (PastARest): no layout walks further on
            // the level, judged again from both its ends where a stair ends it. A stair-free start is judged only by the
            // stair that ends it (Node.Stepped): left with none, it is no staircase and the road runs on over it.
            bool pastARest = kind == StairPieceKind.Landing ? child.Stepped && PastARestIn(child, null, ended: false, width, route, ground) : PastARestIn(node, child, ended: true, width, route, ground);
            if (pastARest) return null;
            float overdue = child.SinceRest > child.RestDue && child.SinceRest <= child.RestDue + RestOverdueMost ? RestPrice : 0f;
            if (kind == StairPieceKind.Landing) overdue += LongFloorsPrice(node.Floors, 1, route.RestFloors);
            // The digging's price added last (CostBase kept), so a row whose face is read later (Resolve) is priced
            // to the same bits as one read here.
            float shapedRaw = (shapedFace >= 0f ? ShapePrice(buried, shapedFace) : 0f) + (wedgeCut > 0f ? ShapePrice(wedgeCut, wedgeFace) : 0f);
            bool hugs = (support.Price != 0f || shapedRaw != 0f || (off && back180)) && HugsAt(start);
            float supportShare = hugs ? RoadRules.HugSupportFactor : 1f;
            float shapeShare = hugs ? RoadRules.HugShapeFactor : 1f;
            float steepShare = hugs ? RoadRules.HugSwitchbackSteepFactor : 1f;
            child.CostBase = node.Cost + PieceRun + offEdge + support.Price * supportShare + sharp + overdue + BuriedWeight * buried
                + (bridgedOverpass ? ArchOverpassPrice : 0f)
                + TurnWeight * FloatBits.Abs(first ? 0 : turn) + startPrice + TopOffRoadPrice(edge, heading, node.Goal, route)
                + (!off ? 0f : back180 ? SwitchbackWeight + SwitchbackSteepPrice(Steepness(node.Edge - Forward(node.Heading) * half, ground)) * steepShare : TurnWeight * 4f)
                + (kind == StairPieceKind.Landing ? LandingWeight : 0f)
                + (halfRow is FillerKind halfPriced ? halfPriced.Depth + BuriedWeight * halfRowBuried : 0f)
                + (back180 && spacer is FillerKind dropped && !SpacedSquare(node) ? SideBySidePrice(dropped) : 0f);
            child.Cost = child.CostBase + shapedRaw * shapeShare;
            if (offEdge > 0f) t_ledgePrices++;
            child.Goal = route.Advance(node.Goal, child.Edge);
            if (lastRowOnly && !finishes!(child)) return null;
            child.Score = child.Cost + RowHeuristic() * Remaining(child, route);
            if (first) route.FitOffRoot++;
            return child;
        }
    }

    /// <summary>A candidate piece's footprint for <see cref="StairSupport.Choose"/>: set off from <paramref name="start"/> at the
    /// walking height <paramref name="height"/>, climbing <paramref name="rise"/> (a stair down is the stair up from its far end),
    /// as <see cref="AddPiece"/> lays it (<see cref="PieceWalk"/>, the one builder the search and the finishes share).</summary>
    private static StairSupport.Walk SupportWalk(Vector2 start, float heading, float height, float rise, float width, StairPieceKind kind, StairKit kit)
    {
        if (kind != StairPieceKind.Stair) return PieceWalk(kit, kit.Floor, start, heading, height, width, PieceRun);
        return rise >= 0f
            ? PieceWalk(kit, kit.Stair, start, heading, height, width, PieceRun)
            : PieceWalk(kit, kit.Stair, start + Forward(heading) * PieceRun, Wrap(heading + 180f), height + rise, width, PieceRun);
    }

    /// <summary>Pieces the search left because nothing within reach holds them up (StairSupport), theirs or a turn's fillers
    /// or a switchback's floors: the routes avoided for it.</summary>
    private static int s_supportRefusals;
    internal static int SupportRefusals => s_supportRefusals;
    internal static void ResetSupportRefusals() => s_supportRefusals = 0;

    /// <summary>A piece the search left unheld, tallied in <see cref="SupportRefusals"/>; on a thread laying ahead
    /// (<see cref="Holding{T}"/>), held back for the layout's owner to add if it takes the layout.</summary>
    private static void Unheld()
    {
        if (t_holding) t_held++;
        else if (t_searching) t_unheld++;
        else System.Threading.Interlocked.Increment(ref s_supportRefusals);
    }

    [ThreadStatic] private static bool t_holding;
    [ThreadStatic] private static int t_held;
    [ThreadStatic] private static int t_unheld;

    /// <summary><paramref name="make"/> run with this thread's unheld pieces held back and returned in <paramref name="held"/>
    /// (RoadStairRuns.LayoutsAhead: a layout laid ahead and never asked for adds nothing to the tally).</summary>
    internal static T Holding<T>(Func<T> make, out int held)
    {
        bool was = t_holding;
        int before = t_held;
        t_holding = true;
        t_held = 0;
        try { return make(); }
        finally { held = t_held; t_holding = was; t_held = before; }
    }

    /// <summary>Adds unheld pieces a layout laid ahead held back (<see cref="Holding{T}"/>), once it is taken.</summary>
    internal static void AddUnheld(int held)
    {
        if (held != 0) System.Threading.Interlocked.Add(ref s_supportRefusals, held);
    }

    /// <summary>Where a piece turned <paramref name="turn"/> heading steps off one ending on <paramref name="edge"/>
    /// starts (its back edge's centre), and the corner it pivots on: the inside corner (the right one on a right
    /// turn), or for a floor after a floor the outside one, so the two overlap. The one owner of where a turned piece starts
    /// (a layout's search, a join's run).</summary>
    internal static (Vector2 start, Vector2 pivot) TurnOff(Vector2 edge, float fromHeading, float heading, int turn, float half, bool floorOnFloor)
    {
        if (turn == 0) return (edge, edge);
        float side = (turn > 0) != floorOnFloor ? 1f : -1f;
        Vector2 pivot = edge + Right(fromHeading) * (side * half);
        return (pivot - Right(heading) * (side * half), pivot);
    }

    /// <summary>The 90's move (composed turns; the gallery's <see cref="Composed.Square"/>): a row
    /// leaving the square floor that ends on <paramref name="edge"/> (walking <paramref name="from"/>, the staircase's
    /// <paramref name="width"/> deep) from its side toward <paramref name="hand"/> (+1 right), its back edge on that side, turned a
    /// further <paramref name="turn"/> heading steps (the small turn, 22.5 to 67.5) on the side's inside corner, its wedge
    /// level with the square directly at the side (no row between). The one owner of where a row leaving a square starts:
    /// the search and the gallery.</summary>
    internal static (Vector2 start, Vector2 pivot, float side, float heading) OffSide(Vector2 edge, float from, int hand, int turn, float width)
    {
        float side = Wrap(from + Math.Sign(hand) * 90f);
        Vector2 at = edge - Forward(from) * (width / 2f) + Forward(side) * (width / 2f);
        float heading = Wrap(side + turn * HeadingStep);
        (Vector2 start, Vector2 pivot) = TurnOff(at, side, heading, turn, width / 2f, false);
        return (start, pivot, side, heading);
    }

    /// <summary>Composed turns: the rows of a 90's second square laid so far, where <paramref name="node"/> is in one (its
    /// first row left the square before from its side as floors, <see cref="Node.OffSide"/>), its hand in
    /// <paramref name="hand"/>; 0 elsewhere.</summary>
    private static int QuarterRows(Node node, out int hand)
    {
        hand = 0;
        int rows = 0;
        for (Node? n = node; n != null && n.Parent != null && !n.Placed && n.Kind == StairPieceKind.Landing && n.Switchback == 0; n = n.Parent)
        {
            rows++;
            if (n.OffSide != 0) { hand = n.OffSide; return rows; }
            if (n.TurnSteps != 0) return 0;
        }
        return 0;
    }

    /// <summary>Whether <paramref name="node"/> is a piece of a 180's squares (the block model's 90 + 90), and the
    /// row of the 180 it has reached: the end of a first square (row <c>lanes</c> next, either hand), or a row of the second
    /// square off its side (that hand).</summary>
    private static bool InA180(Node node, float width, out int from, out int hand)
    {
        from = -1;
        int lanes = Lanes(width);
        int second = QuarterRows(node, out hand);
        if (second > 0 && second <= lanes) { from = lanes + second; return true; }
        hand = 0;
        if (!EndsASquare(node, lanes)) return false;
        from = lanes;
        return true;
    }

    /// <summary>Composed turns: whether <paramref name="node"/> ends a square floor a row can leave from its side: its last
    /// <paramref name="rows"/> rows are floors in line (the first of them may have turned onto the line), none laid before
    /// this search, none a switchback's or another square's side.</summary>
    private static bool EndsASquare(Node node, int rows)
    {
        Node? n = node;
        for (int i = 0; i < rows; i++, n = n.Parent)
        {
            if (n == null || n.Parent == null || n.Placed || n.Kind != StairPieceKind.Landing || n.Switchback != 0) return false;
            // Its first row may have turned onto the line, or left the square before from its side; the rest are straight on.
            if (i < rows - 1 && (n.TurnSteps != 0 || n.OffSide != 0)) return false;
        }
        return true;
    }

    /// <summary>A flight of stairs laid out on the given headings from a foot, emitted as a search would emit it (tests; a short structure
    /// end's flight, StructureEnds.ShortFlight);
    /// <paramref name="kinds"/>, if given, the kind of each piece (a floor is a run that does not climb); <paramref name="width"/>
    /// its width (two stairs, 4 m, when not given). <paramref name="down"/>: a flight walked down to its foot, laid as a staircase searched
    /// down is (<see cref="BuildDown"/>): the climb from its foot, its foot sunk (Emit's sunk stair) and the plan read as built down
    /// (<see cref="StairPlan.Reversed"/>, <see cref="StairPlan.BuiltDown"/>, <see cref="StairPlan.Foot"/>).</summary>
    internal static StairPlan LayFlight(Vector2 foot, float footHeight, IReadOnlyList<float> headings, StairKit kit, Func<float, float, float> ground,
        IReadOnlyList<StairPieceKind>? kinds = null, float width = StairWidth.TwoStairsMetres, bool down = false,
        bool skipMark = false, bool skipCuts = false)
    {
        var plan = new StairPlan { Kit = kit.Name, Reached = true, Reversed = down, BuiltDown = down };
        Node node = new() { Edge = foot, Start = foot, Heading = headings[0], Height = footHeight };
        for (int i = 0; i < headings.Count; i++)
        {
            float h = headings[i];
            StairPieceKind kind = kinds?[i] ?? StairPieceKind.Stair;
            bool first = node.Parent == null;
            bool floorOnFloor = !first && kind == StairPieceKind.Landing && node.Kind == StairPieceKind.Landing;
            int turn = first ? 0 : Mathf.RoundToInt((Wrap(h - node.Heading + 180f) - 180f) / HeadingStep);
            (Vector2 start, Vector2 pivot) = first ? (node.Edge, node.Edge) : TurnOff(node.Edge, node.Heading, h, turn, width / 2f, floorOnFloor);
            bool stair = kind == StairPieceKind.Stair;
            node = new Node
            {
                Parent = node, Kind = kind, Start = start, Edge = start + Forward(h) * PieceRun, Heading = h,
                Height = node.Height + (stair ? PieceRise : 0f), TurnSteps = turn, Overlaps = floorOnFloor && turn != 0, Pivot = pivot,
                WedgeFrom = node.Heading, WedgeOffFloor = node.Kind == StairPieceKind.Landing,
                Centre = start + Forward(h) * (PieceRun / 2f), Depth = node.Depth + 1,
            };
        }
        Emit(plan, node, ground, width, kit, sunkFoot: down, skipMark: skipMark, skipCuts: skipCuts);
        if (down && plan.Foot == null) plan.Foot = new Vector3(foot.x, footHeight, foot.y);
        return plan;
    }

    /// <summary>How far the walking surface of a piece stands above the ground
    /// (mean over its samples, and <paramref name="highest"/> the most) and how deep the ground buries it (worst sample).</summary>
    private static void Fit(Vector2 start, Vector2 dir, Vector2 right, float half, float baseHeight, float rise,
        Func<float, float, float> ground, out float floatGap, out float buried, out float highest) =>
        Fit(start, dir, right, half, baseHeight, rise, ground, out floatGap, out buried, out highest, out _, out _);

    [ThreadStatic] private static float[]? t_fitGround;

    private static void Fit(Vector2 start, Vector2 dir, Vector2 right, float half, float baseHeight, float rise,
        Func<float, float, float> ground, out float floatGap, out float buried, out float highest, out float leftBuried, out float rightBuried,
        float[]? groundOut = null)
    {
        var lattice = ground.Target as RoadStairRuns.LatticeGround;
        RoadStairRuns.GroundScratch? scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
        FitCandidate(start, dir, right, half, baseHeight, rise, ground, lattice, scratch, float.PositiveInfinity, false, 0f,
            out floatGap, out buried, out highest, out leftBuried, out rightBuried, groundOut);
    }

    private static byte FitCandidate(Vector2 start, Vector2 dir, Vector2 right, float half, float baseHeight, float rise,
        Func<float, float, float> ground, RoadStairRuns.LatticeGround? lattice, RoadStairRuns.GroundScratch? scratch,
        float maxHighest, bool checkTrench, float trenchCover,
        out float floatGap, out float buried, out float highest, out float leftBuried, out float rightBuried,
        float[]? groundOut = null)
    {
        floatGap = 0f;
        buried = 0f;
        highest = 0f;
        leftBuried = 0f;
        rightBuried = 0f;
        bool checkCap = !float.IsPositiveInfinity(maxHighest);
        int n = 0;
        for (int i = 1; i <= 3; i++)
        {
            float along = PieceRun * i / 4f;
            float surface = baseHeight + rise * along / PieceRun;
            for (int s = -1; s <= 1; s++)
            {
                Vector2 p = start + dir * along + right * (s * half * 0.9f);
                float g = lattice != null ? RoadStairRuns.GroundAt(scratch!, p.x, p.y, lattice.World) : ground(p.x, p.y);
                if (groundOut != null) groundOut[n] = g;
                float over = surface - g;
                if (checkCap && over > maxHighest) { highest = over; return 1; }
                floatGap += Mathf.Max(0f, over);
                highest = Mathf.Max(highest, over);
                float b = g - surface;
                buried = Mathf.Max(buried, b);
                if (s < 0) leftBuried = Mathf.Max(leftBuried, b);
                else if (s > 0) rightBuried = Mathf.Max(rightBuried, b);
                n++;
            }
            if (checkTrench && leftBuried > trenchCover && rightBuried > trenchCover) return 2;
        }
        floatGap /= n;
        return 0;
    }

    /// <summary>
    /// Whether a row of <paramref name="width"/> across and a piece's run along, centred at <paramref name="centre"/> facing
    /// <paramref name="heading"/>, overlaps a row laid before <paramref name="node"/>, seen from above, where it may not pass over or
    /// under it: the one pass-under rule (BridgeStructures.PassUnder's), asked of the two rows as the build
    /// asks it of their pieces (<see cref="OverItsOwnWalk"/>): no body of one in the other's walking boxes (<see cref="ClearanceOf"/>,
    /// a player's headroom over its walk), read by the rows' extremes (<see cref="Row"/>, their pieces and their turn's wedge at
    /// their heights: <see cref="RowsPass"/>), so a pair the search lets pass the build lets pass too; and what holds the upper row up
    /// hanging from the slope clear of the lower's walking boxes (StairSupport.HangingBodies, the pieces its kit lays: a wall or a
    /// post standing on the ground under it never passes). A switchback pad's floors (the legacy pad node) pass over nothing.
    /// </summary>
    private static bool CrossesItself(Node node, Vector2 centre, float heading, float width, Row row, Route route, Func<float, float, float> ground,
        out bool bridged, FillerPiece[]? wedge = null, Vector2 wedgePivot = default, float wedgeHeight = 0f)
    {
        bridged = false;
        float r = 2f * (width + PieceRun) + PieceRun;
        float rPad = r + 1e-3f;
        float rSqPad = rPad * rPad;
        float rowOverlapSq = width * width + PieceRun * PieceRun + 0.01f;
        float wedgePivotRange = width + 2f * PieceRun + 1e-3f;
        float wedgePivotRangeSq = wedgePivotRange * wedgePivotRange;
        StairKit kit = route.Kit;
        // The candidate's wedge fillers moved to its pivot, and their centres, once a call for every earlier row below. Each is a
        // FillerPiece or Vector2 value as StairFiller.At and the Vector2 operators return it, copied whole into this thread's
        // buffers: on every runtime the mod runs on, the same bits the reads below would compute again. Nothing CrossesItself calls
        // calls it back, so a thread's buffers serve one call at a time.
        FillerPiece[]? placed = null;
        Vector2[]? placedCentres = null;
        float wMinX = 0f, wMaxX = 0f, wMinZ = 0f, wMaxZ = 0f;
        if (wedge != null)
        {
            placed = t_placedFillers != null && t_placedFillers.Length >= wedge.Length ? t_placedFillers : t_placedFillers = new FillerPiece[Math.Max(8, wedge.Length)];
            placedCentres = t_placedCentres != null && t_placedCentres.Length >= wedge.Length ? t_placedCentres : t_placedCentres = new Vector2[Math.Max(8, wedge.Length)];
            float rowPad = 0.5f * Mathf.Sqrt(width * width + PieceRun * PieceRun) + 0.02f;
            wMinX = wMinZ = float.PositiveInfinity;
            wMaxX = wMaxZ = float.NegativeInfinity;
            for (int i = 0; i < wedge.Length; i++)
            {
                FillerPiece f = StairFiller.At(wedge[i], wedgePivot);
                placed[i] = f;
                Vector2 fc = f.Back + Forward(f.Heading) * (f.Depth * 0.5f);
                placedCentres[i] = fc;
                float fPad = 0.5f * (f.Across + f.Depth) + rowPad;
                if (fc.x - fPad < wMinX) wMinX = fc.x - fPad;
                if (fc.x + fPad > wMaxX) wMaxX = fc.x + fPad;
                if (fc.y - fPad < wMinZ) wMinZ = fc.y - fPad;
                if (fc.y + fPad > wMaxZ) wMaxZ = fc.y + fPad;
            }
        }
        for (Node? earlier = node.Parent; earlier != null && earlier.Parent != null; earlier = earlier.Parent)
        {
            if (earlier.HasBounds && (centre.x < earlier.MinX - rPad || centre.x > earlier.MaxX + rPad
                || centre.y < earlier.MinZ - rPad || centre.y > earlier.MaxZ + rPad))
                return false;
            float dx = earlier.Centre.x - centre.x, dz = earlier.Centre.y - centre.y;
            float dSq = dx * dx + dz * dz;
            if (dSq > rSqPad) continue;
            if (earlier.Switchback != 0)
            {
                // Its two floors, at the heading of the flight that arrived on them.
                float h = earlier.Parent.Heading;
                Vector2 a = earlier.Start + Forward(h) * (PieceRun / 2f);
                Vector2 b = a + Right(h) * (earlier.Switchback * width);
                if (Overlap(centre, heading, width, a, h, width) || Overlap(centre, heading, width, b, h, width)) return true;
                if (wedge != null && WedgeOverlapsRect(wedge, wedgePivot, a, h, width, PieceRun, b, h, width, PieceRun)) return true;
                continue;
            }
            if (dSq <= rowOverlapSq && Overlap(centre, heading, width, earlier.Centre, earlier.Heading, width))
            {
                var earlierRow = new Row(earlier.Start, earlier.Heading, earlier.Kind, earlier.Parent.Height, earlier.Height - earlier.Parent.Height);
                if (!RowsPass(row, earlierRow, width, kit, ground, node, out bool bRow)) return true;
                bridged |= bRow;
            }
            // Candidate's turn wedge fillers against the earlier row (supports clear of the lower walk, or arch-bridged).
            if (wedge != null && earlier.Centre.x >= wMinX && earlier.Centre.x <= wMaxX
                && earlier.Centre.y >= wMinZ && earlier.Centre.y <= wMaxZ)
            {
                for (int i = 0; i < wedge.Length; i++)
                {
                    FillerPiece f = placed![i];
                    Vector2 fc = placedCentres![i];
                    if (Footprints(fc, f.Heading, f.Across, f.Depth, earlier.Centre, earlier.Heading, width, PieceRun))
                    {
                        var earlierRow = new Row(earlier.Start, earlier.Heading, earlier.Kind, earlier.Parent.Height, earlier.Height - earlier.Parent.Height);
                        if (!FillerAndRowPass(f, wedgeHeight, earlierRow, width, kit, ground, node, out bool bFR, fillerIsCandidate: true)) return true;
                        bridged |= bFR;
                    }
                }
            }
            // Earlier node's turn wedge fillers against candidate row and candidate wedge.
            if (earlier.TurnSteps != 0 || earlier.Spaced)
            {
                float pdx = earlier.Pivot.x - centre.x, pdz = earlier.Pivot.y - centre.y;
                if (pdx * pdx + pdz * pdz <= wedgePivotRangeSq && EarlierWedge(earlier, width, kit) is FillerPiece[] earlierWedge)
                {
                    float earlierWedgeH = earlier.Parent.Height;
                    // The earlier node's fillers moved to its pivot once a node, as its wedge is read once (EarlierWedge).
                    if (earlier.WedgePlaced == null || !ReferenceEquals(earlier.WedgePlacedFrom, earlierWedge))
                    {
                        var ep = new FillerPiece[earlierWedge.Length];
                        var ec = new Vector2[earlierWedge.Length];
                        for (int j = 0; j < earlierWedge.Length; j++)
                        {
                            FillerPiece f = StairFiller.At(earlierWedge[j], earlier.Pivot);
                            ep[j] = f;
                            ec[j] = f.Back + Forward(f.Heading) * (f.Depth * 0.5f);
                        }
                        (earlier.WedgePlaced, earlier.WedgeCentres, earlier.WedgePlacedFrom) = (ep, ec, earlierWedge);
                    }
                    FillerPiece[] earlierPlaced = earlier.WedgePlaced;
                    Vector2[] earlierCentres = earlier.WedgeCentres!;
                    for (int j = 0; j < earlierWedge.Length; j++)
                    {
                        FillerPiece ef = earlierPlaced[j];
                        Vector2 efc = earlierCentres[j];
                        if (Footprints(centre, heading, width, PieceRun, efc, ef.Heading, ef.Across, ef.Depth))
                        {
                            if (!FillerAndRowPass(ef, earlierWedgeH, row, width, kit, ground, node, out bool bRF, fillerIsCandidate: false)) return true;
                            bridged |= bRF;
                        }
                        if (wedge != null)
                        {
                            for (int i = 0; i < wedge.Length; i++)
                            {
                                FillerPiece f = placed![i];
                                Vector2 fc = placedCentres![i];
                                if (Footprints(fc, f.Heading, f.Across, f.Depth, efc, ef.Heading, ef.Across, ef.Depth))
                                {
                                    if (!FillersPass(f, wedgeHeight, ef, earlierWedgeH, width, kit, ground, node, out bool bFF)) return true;
                                    bridged |= bFF;
                                }
                            }
                        }
                    }
                }
            }
        }
        return false;
    }

    /// <summary><see cref="CrossesItself"/>'s candidate wedge fillers, placed, and their centres, for this thread.</summary>
    [ThreadStatic] private static FillerPiece[]? t_placedFillers;
    [ThreadStatic] private static Vector2[]? t_placedCentres;

    private static bool WedgeOverlapsRect(FillerPiece[] wedge, Vector2 pivot, Vector2 ca, float ha, float xa, float za, Vector2 cb, float hb, float xb, float zb)
    {
        for (int i = 0; i < wedge.Length; i++)
        {
            FillerPiece f = StairFiller.At(wedge[i], pivot);
            Vector2 fc = f.Back + Forward(f.Heading) * (f.Depth * 0.5f);
            if (Footprints(fc, f.Heading, f.Across, f.Depth, ca, ha, xa, za) || Footprints(fc, f.Heading, f.Across, f.Depth, cb, hb, xb, zb))
                return true;
        }
        return false;
    }

    /// <summary>The join fillers <see cref="EmitStep"/> emits for <paramref name="earlier"/> round its <see cref="Node.Pivot"/> (its turn's wedge, or
    /// a spaced 180's half row, <see cref="Node.Spaced"/>), or null where it emits none.</summary>
    private static FillerPiece[]? EarlierWedge(Node earlier, float width, StairKit kit)
    {
        if (earlier.WedgeRead && earlier.WedgeReadWidth == width && ReferenceEquals(earlier.WedgeReadKinds, kit.Fillers)) return earlier.WedgeOfIt;
        FillerPiece[]? wedge = EarlierWedgeRead(earlier, width, kit);
        (earlier.WedgeRead, earlier.WedgeOfIt, earlier.WedgeReadWidth, earlier.WedgeReadKinds) = (true, wedge, width, kit.Fillers);
        return wedge;
    }

    private static FillerPiece[]? EarlierWedgeRead(Node earlier, float width, StairKit kit)
    {
        if (earlier.Spaced && kit.HalfFloor is FillerKind small) return SpacerAround(small, earlier.SpacerHeading, Lanes(width));
        if (earlier.TurnSteps == 0) return null;
        if (earlier.Switchback != 0)
            return StairFiller.Around(earlier.WedgeFrom, earlier.WedgeSteps, width, earlier.WedgeOffFloor, kit.Fillers);
        if (earlier.OffSide != 0)
            return StairFiller.Around(earlier.WedgeFrom, earlier.WedgeSteps, width, !earlier.WedgeUp || earlier.WedgeOffFloor, kit.Fillers, wholeCorner: true);
        if (earlier.Overlaps) return null;
        return StairFiller.Around(earlier.WedgeFrom, earlier.WedgeSteps, width, earlier.WedgeOffFloor, kit.Fillers);
    }

    /// <summary>Whether a turn filler <paramref name="filler"/> at surface <paramref name="fillerHeight"/> and an overlapping
    /// <paramref name="row"/> may both be laid: when one passes over the other with a walker's headroom (where <see cref="OverItsOwnWalk"/>
    /// would allow the walked pieces), the upper piece's <see cref="StairSupport.SupportBoxesOf"/> must stay clear of the lower walk
    /// (<see cref="FillersPass"/> asks the same of fillers). Same-level and tight-headroom overlaps remain governed by <see cref="OverItsOwnWalk"/>'s exact
    /// per-stretch walking boxes.</summary>
    private static bool FillerAndRowPass(in FillerPiece filler, float fillerHeight, Row row, float width, StairKit kit, Func<float, float, float> ground,
        Node? node, out bool bridged, bool fillerIsCandidate)
    {
        bridged = false;
        var (stairUnder, floorUnder, over) = KitBodyBounds(kit);
        float rowUnder = row.Stair ? stairUnder : floorUnder;
        float fLow = fillerHeight - floorUnder, fHigh = fillerHeight + over;
        float rLow = row.Low - rowUnder, rHigh = row.High + over;
        float fBottom = RockClearances.Bottom(fillerHeight), fTop = BridgeStructures.PassUnderTop(fillerHeight);
        float rBottom = RockClearances.Bottom(row.Low), rTop = BridgeStructures.PassUnderTop(row.High);
        if (fLow >= rTop && rHigh <= fBottom)
        {
            StairSupport.Walk held = PieceWalk(kit, filler.Prefab, filler.Back, filler.Heading, fillerHeight, filler.Across, filler.Depth);
            CutOverWalkScratch cutScratch = BindCutOverWalk(ground, row.Back, Forward(row.LaidHeading), width, PieceRun, row.Low, row.High);
            try
            {
                Func<float, float, float> cutGround = cutScratch.Eval;
                if (StairSupport.SupportBoxesOf(kit, held, ground, cutGround,
                        StairSupport.SupportWalkTest.OfPiece(row.Stair, row.Back, row.LaidHeading, row.Low, width, PieceRun)) is { } supports
                    && (supports.Count == 0 || !SupportMeetsPiece(supports, row.Stair, row.Back, row.LaidHeading, row.Low, width, PieceRun)))
                    return true;
                (Vector2, float, float, float)? extraLower = !fillerIsCandidate
                    ? (row.Start + Forward(row.Heading) * (PieceRun * 0.5f), row.Heading, width, PieceRun) : null;
                return bridged = CanArchBridgeOwnWalk(node, held, rTop, width, kit, ground, cutGround, checkCrossAxis: true, extraLower: extraLower);
            }
            finally { cutScratch.Unbind(); }
        }
        if (rLow >= fTop && fHigh <= rBottom)
        {
            StairSupport.Walk held = SupportWalk(row.Start, row.Heading, row.From, row.Rise, width, row.Kind, kit);
            CutOverWalkScratch cutScratch = BindCutOverWalk(ground, filler.Back, Forward(filler.Heading), filler.Across, filler.Depth, fillerHeight, fillerHeight);
            try
            {
                Func<float, float, float> cutGround = cutScratch.Eval;
                if (StairSupport.SupportBoxesOf(kit, held, ground, cutGround,
                        StairSupport.SupportWalkTest.OfPiece(false, filler.Back, filler.Heading, fillerHeight, filler.Across, filler.Depth)) is { } supports
                    && (supports.Count == 0 || !SupportMeetsPiece(supports, false, filler.Back, filler.Heading, fillerHeight, filler.Across, filler.Depth)))
                    return true;
                (Vector2, float, float, float)? extraLower = fillerIsCandidate
                    ? (filler.Back + Forward(filler.Heading) * (filler.Depth * 0.5f), filler.Heading, filler.Across, filler.Depth) : null;
                return bridged = CanArchBridgeOwnWalk(node, held, fTop, width, kit, ground, cutGround, checkCrossAxis: false, extraLower: extraLower);
            }
            finally { cutScratch.Unbind(); }
        }
        return true;
    }

    /// <summary>Whether two overlapping turn fillers at <paramref name="heightA"/> and <paramref name="heightB"/> may both be laid:
    /// when one passes over the other with a walker's headroom, the upper's <see cref="StairSupport.SupportBoxesOf"/> must stay
    /// clear of the lower walk or be arch-bridgeable (as <see cref="CanBridgeRefusedCandidate"/> judges a row).</summary>
    private static bool FillersPass(in FillerPiece a, float heightA, in FillerPiece b, float heightB, float width, StairKit kit, Func<float, float, float> ground,
        Node? node, out bool bridged)
    {
        bridged = false;
        var (_, floorUnder, over) = KitBodyBounds(kit);
        float aLow = heightA - floorUnder, aHigh = heightA + over;
        float bLow = heightB - floorUnder, bHigh = heightB + over;
        float aBottom = RockClearances.Bottom(heightA), aTop = BridgeStructures.PassUnderTop(heightA);
        float bBottom = RockClearances.Bottom(heightB), bTop = BridgeStructures.PassUnderTop(heightB);
        FillerPiece upper, lower;
        float upperH, lowerH, lowerTop;
        bool lowerIsCandidate;
        if (aLow >= bTop && bHigh <= aBottom) { upper = a; upperH = heightA; lower = b; lowerH = heightB; lowerTop = bTop; lowerIsCandidate = false; }
        else if (bLow >= aTop && aHigh <= bBottom) { upper = b; upperH = heightB; lower = a; lowerH = heightA; lowerTop = aTop; lowerIsCandidate = true; }
        else return true;
        StairSupport.Walk held = PieceWalk(kit, upper.Prefab, upper.Back, upper.Heading, upperH, upper.Across, upper.Depth);
        CutOverWalkScratch cutScratch = BindCutOverWalk(ground, lower.Back, Forward(lower.Heading), lower.Across, lower.Depth, lowerH, lowerH);
        try
        {
            Func<float, float, float> cutGround = cutScratch.Eval;
            if (StairSupport.SupportBoxesOf(kit, held, ground, cutGround,
                    StairSupport.SupportWalkTest.OfPiece(false, lower.Back, lower.Heading, lowerH, lower.Across, lower.Depth)) is { } supports
                && (supports.Count == 0 || !SupportMeetsPiece(supports, false, lower.Back, lower.Heading, lowerH, lower.Across, lower.Depth)))
                return true;
            (Vector2, float, float, float)? extraLower = lowerIsCandidate
                ? (lower.Back + Forward(lower.Heading) * (lower.Depth * 0.5f), lower.Heading, lower.Across, lower.Depth) : null;
            return bridged = CanArchBridgeOwnWalk(node, held, lowerTop, width, kit, ground, cutGround, checkCrossAxis: true, extraLower: extraLower);
        }
        finally { cutScratch.Unbind(); }
    }

    private sealed class CutOverWalkScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly Func<float, float, float> Eval;
        private Func<float, float, float>? m_ground;
        private Vector2 m_lowerBack, m_lowerDir, m_right;
        private float m_halfAcross, m_lowerDepth, m_lowerLow, m_rise;

        public CutOverWalkScratch() => Eval = Evaluate;

        public void Bind(Func<float, float, float> ground, Vector2 lowerBack, Vector2 lowerDir,
            float lowerAcross, float lowerDepth, float lowerLow, float lowerHigh)
        {
            m_ground = ground;
            m_lowerBack = lowerBack;
            m_lowerDir = lowerDir;
            m_right = new Vector2(lowerDir.y, -lowerDir.x);
            m_halfAcross = lowerAcross * 0.5f;
            m_lowerDepth = lowerDepth;
            m_lowerLow = lowerLow;
            m_rise = lowerHigh - lowerLow;
        }

        public void Unbind() => m_ground = null;

        internal override void Clear() => m_ground = null;

        private float Evaluate(float x, float z)
        {
            Func<float, float, float> ground = m_ground!;
            float g = ground(x, z);
            Vector2 d = new Vector2(x, z) - m_lowerBack;
            float along = Vector2.Dot(d, m_lowerDir), across = Vector2.Dot(d, m_right);
            float clampedAlong = Mathf.Clamp(along, 0f, m_lowerDepth);
            float clampedAcross = Mathf.Clamp(across, -m_halfAcross, m_halfAcross);
            float da = along - clampedAlong;
            float dr = across - clampedAcross;
            float dist = Mathf.Sqrt(da * da + dr * dr);
            if (dist > RoadTerrainModifier.CutBatterReach) return g;
            float target = m_lowerLow + (m_lowerDepth > 1e-4f ? m_rise * (clampedAlong / m_lowerDepth) : 0f) - CutBelowSurface;
            // Only cuts where lower itself is buried (AddCuts), clamped to Valheim's terrain edit limit (RoadConstants.TerrainDeltaMin).
            Vector2 q = m_lowerBack + m_lowerDir * clampedAlong + m_right * clampedAcross;
            if (ground(q.x, q.y) <= target) return g;
            float cut = Mathf.Max(target + dist * RoadTerrainModifier.CutBatterSlope, g + RoadConstants.TerrainDeltaMin);
            return g < cut ? g : cut;
        }
    }

    [ThreadStatic] private static CutOverWalkScratch? t_cutOverWalk;

    /// <summary>On a 2D heightfield, finished terrain over a lower walked piece cannot stand above that piece's cut height
    /// (AddCuts + CutBatterSlope): when a shaped row (CutFlight) excavates the lower walk into a hillside, an upper row or filler
    /// passing over it is not on natural ground and its support choice must see the lowered terrain (the search judges it as
    /// the build does).</summary>
    private static CutOverWalkScratch BindCutOverWalk(Func<float, float, float> ground, Vector2 lowerBack, Vector2 lowerDir,
        float lowerAcross, float lowerDepth, float lowerLow, float lowerHigh)
    {
        CutOverWalkScratch? s = t_cutOverWalk;
        if (s == null || s.Released) t_cutOverWalk = s = new CutOverWalkScratch();
        s.Bind(ground, lowerBack, lowerDir, lowerAcross, lowerDepth, lowerLow, lowerHigh);
        return s;
    }

    /// <summary>Zero-allocation single-body counterpart of <see cref="SupportMeetsPiece(IReadOnlyList{StairKeepOut.Box}, bool, Vector2, float, float, float, float)"/>.</summary>
    internal static bool SupportMeetsPiece(in StairKeepOut.Box box, bool stair, Vector2 back, float heading, float baseHeight, float across, float depth)
    {
        Vector2 dir = Forward(heading);
        int stretches = stair ? ClearanceStretches : 1;
        for (int i = 0; i < stretches; i++)
            if (StairKeepOut.BodyMeetsWalk(in box, ClearanceOf(stair, back, dir, heading, baseHeight, across, depth, i))) return true;
        return false;
    }

    /// <summary>Whether any support body in <paramref name="boxes"/> blocks any walking box of a piece, with flush-face
    /// <see cref="OverlapTolerance"/> (<see cref="StairKeepOut.AnyBodyMeetsWalk"/>).</summary>
    private static bool SupportMeetsPiece(IReadOnlyList<StairKeepOut.Box> boxes, bool stair, Vector2 back, float heading, float baseHeight, float across, float depth)
    {
        Vector2 dir = Forward(heading);
        int stretches = stair ? ClearanceStretches : 1;
        for (int i = 0; i < stretches; i++)
            if (StairKeepOut.AnyBodyMeetsWalk(boxes, ClearanceOf(stair, back, dir, heading, baseHeight, across, depth, i))) return true;
        return false;
    }

    /// <summary>Whether the supports of candidate <paramref name="row"/> (and its turn wedge
    /// <paramref name="wedge"/>) stay clear of every other laid staircase's walking box in <paramref name="keepOut"/>
    /// (<see cref="StairKeepOut.Source.Walk"/>), or can span it with a valid arch overpass (<see cref="CanArchBridgeKeepOut"/>).
    /// Only asks <see cref="StairSupport.SupportBoxesOf"/> where a lower staircase's walk actually stands under or within hanging
    /// reach of the candidate; structure bodies (viaduct piers/decks) are untouched.</summary>
    private static bool SupportsClearOfWalks(StairKeepOut keepOut, Row row, float width, StairKit kit, StairSupport.Choice support,
        FillerPiece[]? wedge, Vector2 wedgePivot, float wedgeHeight, Func<float, float, float> ground)
    {
        Vector2 rowMid = row.Start + Forward(row.Heading) * (PieceRun * 0.5f);
        StairSupport.SupportWalkTest walkTest = StairSupport.SupportWalkTest.OfKeepOut(keepOut);
        if (keepOut.HasWalkUnder(rowMid, row.Heading, width, PieceRun, row.Low))
        {
            StairSupport.Walk held = SupportWalk(row.Start, row.Heading, row.From, row.Rise, width, row.Kind, kit);
            List<StairKeepOut.Box>? supports = StairSupport.SupportBoxesOf(kit, held, ground, null, in walkTest);
            float hitTop;
            if (supports != null)
            {
                hitTop = keepOut.HighestWalkMetBy(supports);
                if (float.IsNaN(hitTop)) goto CheckWedge;
            }
            else
            {
                var col = new StairKeepOut.Box(rowMid, Right(row.Heading), width * 0.5f, PieceRun * 0.5f,
                    held.Underside - StairSupport.MostCourses, held.Underside, StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
                hitTop = keepOut.HighestWalkMetBy(in col);
                if (float.IsNaN(hitTop)) return false;
            }
            if (!CanArchBridgeKeepOut(keepOut, held, hitTop, kit, ground))
                return false;
        }
        else if (support.Style is StairSupport.Style.Arch or StairSupport.Style.Cornice
            && StairSupport.CanHangOverWalk(kit, width)
            && keepOut.HasWalksNear(rowMid, width + (kit.Cornices ? StairSupport.CorniceCourses : 2f * StairSupport.ArchCourses)))
        {
            StairSupport.Walk held = SupportWalk(row.Start, row.Heading, row.From, row.Rise, width, row.Kind, kit);
            if (StairSupport.SupportBoxesOf(kit, held, ground, null, in walkTest) is { Count: > 0 } supports && keepOut.SupportMeetsWalk(supports))
                return false;
        }
    CheckWedge:
        if (wedge != null)
        {
            for (int i = 0; i < wedge.Length; i++)
            {
                FillerPiece f = StairFiller.At(wedge[i], wedgePivot);
                Vector2 fc = f.Back + Forward(f.Heading) * (f.Depth * 0.5f);
                if (!keepOut.HasWalkUnder(fc, f.Heading, f.Across, f.Depth, wedgeHeight)) continue;
                StairSupport.Walk held = PieceWalk(kit, f.Prefab, f.Back, f.Heading, wedgeHeight, f.Across, f.Depth);
                List<StairKeepOut.Box>? supports = StairSupport.SupportBoxesOf(kit, held, ground, null, in walkTest);
                float hitTop;
                if (supports != null)
                {
                    hitTop = keepOut.HighestWalkMetBy(supports);
                    if (float.IsNaN(hitTop)) continue;
                }
                else
                {
                    var col = new StairKeepOut.Box(fc, Right(f.Heading), f.Across * 0.5f, f.Depth * 0.5f,
                        held.Underside - StairSupport.MostCourses, held.Underside, StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
                    hitTop = keepOut.HighestWalkMetBy(in col);
                    if (float.IsNaN(hitTop)) return false;
                }
                if (!CanArchBridgeKeepOut(keepOut, held, hitTop, kit, ground))
                    return false;
            }
        }
        return true;
    }

    /// <summary>Whether a candidate row whose ground-support choice was <see cref="StairSupport.Choice.Refused"/>
    /// (because the ground down under a lower walk is deeper than <see cref="StairSupport.WallHeight"/>) actually stands over a
    /// bridgeable lower walk (own staircase or <see cref="Route.KeepOut"/>) with reachable flanking piers.</summary>
    private static bool CanBridgeRefusedCandidate(Node node, Route route, Row row, StairSupport.Walk held, float width, Func<float, float, float> ground)
    {
        Vector2 mid = held.At(held.Depth * 0.5f, 0f);
        if (route.KeepOut is { HasWalks: true } keepOut && keepOut.HasWalkUnder(mid, row.Heading, width, PieceRun, row.Low))
        {
            var col = new StairKeepOut.Box(mid, held.Right, width * 0.5f, PieceRun * 0.5f,
                held.Underside - StairSupport.MostCourses, held.Underside, StructurePieceKind.StairSupport, StairKeepOut.Source.Support);
            float hitTop = keepOut.HighestWalkMetBy(in col);
            if (!float.IsNaN(hitTop) && CanArchBridgeKeepOut(keepOut, held, hitTop, route.Kit, ground)) return true;
        }
        float highestLower = float.NegativeInfinity;
        Node? hitLower = null;
        for (Node? e = node.Parent; e != null && e.Parent != null; e = e.Parent)
        {
            float eHigh = Mathf.Max(e.Parent.Height, e.Height);
            if (eHigh >= held.Underside - 1e-3f) continue;
            if (Footprints(mid, row.Heading, width, PieceRun, e.Centre, e.Heading, width, PieceRun))
            {
                float top = BridgeStructures.PassUnderTop(eHigh);
                if (top > highestLower) { highestLower = top; hitLower = e; }
            }
        }
        if (hitLower == null) return false;
        var lowerRow = new Row(hitLower.Start, hitLower.Heading, hitLower.Kind, hitLower.Parent!.Height, hitLower.Height - hitLower.Parent.Height);
        CutOverWalkScratch cutScratch = BindCutOverWalk(ground, lowerRow.Back, Forward(lowerRow.LaidHeading), width, PieceRun, lowerRow.Low, lowerRow.High);
        try
        {
            return CanArchBridgeOwnWalk(node, held, highestLower, width, route.Kit, ground, cutScratch.Eval, checkCrossAxis: false);
        }
        finally { cutScratch.Unbind(); }
    }

    /// <summary>Whether (the search judging as the build does) <paramref name="held"/> can bridge over another laid
    /// staircase's walk in <paramref name="keepOut"/> whose highest pass-under headroom top is <paramref name="hitTop"/> —
    /// requiring <see cref="StairSupport.CanBridgeWalk"/> headroom and flanking pier sites within
    /// <see cref="StairSupport.ArchSpanMaxGap"/> metres along <paramref name="held"/>'s heading.</summary>
    private static bool CanArchBridgeKeepOut(StairKeepOut keepOut, StairSupport.Walk held, float hitTop, StairKit kit, Func<float, float, float> ground)
    {
        if (!StairSupport.CanBridgeWalk(kit, held, ground, hitTop)) return false;
        float maxPierH = kit.Cornices ? StairSupport.MostStraightCourses : StairSupport.WallHeight;
        Vector2 mid = held.At(held.Depth * 0.5f, 0f);
        int FindClear(int sign)
        {
            for (int s = 0; s <= StairSupport.ArchSpanMaxGap; s++)
            {
                Vector2 p = mid + held.Dir * (sign * (s + 0.5f));
                if (keepOut.HasWalkUnder(p, held.Heading, held.Across, 1f, held.Underside)) continue;
                return held.Underside - ground(p.x, p.y) <= maxPierH ? s : -1;
            }
            return -1;
        }
        int back = FindClear(-1), fwd = FindClear(1);
        return back >= 0 && fwd >= 0 && back + fwd <= StairSupport.ArchSpanMaxGap;
    }

    /// <summary>Whether (the search judging as the build does) <paramref name="held"/> can bridge over its own
    /// staircase's lower flight in <paramref name="node"/> whose pass-under headroom top is <paramref name="lowerTop"/> —
    /// requiring <see cref="StairSupport.CanBridgeWalk"/> headroom and clear pier sites within
    /// <see cref="StairSupport.ArchSpanMaxGap"/> metres across all earlier lower rows/wedges.</summary>
    private static bool CanArchBridgeOwnWalk(Node? node, StairSupport.Walk held, float lowerTop, float width, StairKit kit,
        Func<float, float, float> natural, Func<float, float, float>? finished, bool checkCrossAxis,
        (Vector2 centre, float heading, float across, float depth)? extraLower = null)
    {
        Func<float, float, float> ground = finished ?? natural;
        if (node == null || (kit.Cornices && IsRow(width)) || !StairSupport.CanBridgeWalk(kit, held, natural, lowerTop)) return false;
        float maxPierH = kit.Cornices ? StairSupport.MostStraightCourses : StairSupport.WallHeight;
        Vector2 mid = held.At(held.Depth * 0.5f, 0f);

        bool HitsEarlierLower(Vector2 p, float heading, float across)
        {
            if (extraLower is (Vector2 lc, float lh, float la, float ld)
                && Footprints(p, heading, across, 1f, lc, lh, la, ld))
                return true;
            for (Node? e = node; e != null && e.Parent != null; e = e.Parent)
            {
                float eHigh = Mathf.Max(e.Parent.Height, e.Height);
                if (eHigh >= held.Underside - 1e-3f) continue;
                if (e.Switchback != 0)
                {
                    float h = e.Parent.Heading;
                    Vector2 a = e.Start + Forward(h) * (PieceRun * 0.5f);
                    Vector2 b = a + Right(h) * (e.Switchback * width);
                    if (Footprints(p, heading, across, 1f, a, h, width, PieceRun) || Footprints(p, heading, across, 1f, b, h, width, PieceRun))
                        return true;
                    continue;
                }
                if (Footprints(p, heading, across, 1f, e.Centre, e.Heading, width, PieceRun)) return true;
                if (EarlierWedge(e, width, kit) is FillerPiece[] ew
                    && Vector2.Distance(e.Pivot, p) <= width + 2f * PieceRun)
                {
                    for (int j = 0; j < ew.Length; j++)
                    {
                        FillerPiece ef = StairFiller.At(ew[j], e.Pivot);
                        Vector2 efc = ef.Back + Forward(ef.Heading) * (ef.Depth * 0.5f);
                        if (Footprints(p, heading, across, 1f, efc, ef.Heading, ef.Across, ef.Depth)) return true;
                    }
                }
            }
            return false;
        }

        bool BridgeAlong(Vector2 axis, float axisHeading, float across)
        {
            int FindClear(int sign)
            {
                for (int s = 0; s <= StairSupport.ArchSpanMaxGap; s++)
                {
                    Vector2 p = mid + axis * (sign * (s + 0.5f));
                    if (HitsEarlierLower(p, axisHeading, across)) continue;
                    return held.Underside - ground(p.x, p.y) <= maxPierH ? s : -1;
                }
                return -1;
            }
            int back = FindClear(-1), fwd = FindClear(1);
            return back >= 0 && fwd >= 0 && back + fwd <= StairSupport.ArchSpanMaxGap;
        }

        if (BridgeAlong(held.Dir, held.Heading, held.Across)) return true;
        return checkCrossAxis && BridgeAlong(held.Right, Wrap(held.Heading + 90f), held.Depth);
    }

    /// <summary>A row the search lays (Expand's candidate, or a node it laid): its start edge's middle, heading and kind, the walking
    /// surface it sets off from (its parent's) and what it climbs (a stair's rise, negative searched down; a floor's none). Its
    /// pieces lie from its lower walk (<see cref="Low"/>) up: a stair laid from its foot, a floor at its walk, a turn's wedge level with
    /// the walk it sets off from (EmitStep).</summary>
    private readonly struct Row
    {
        public readonly Vector2 Start;
        public readonly float Heading, From, Rise;
        public readonly StairPieceKind Kind;
        public Row(Vector2 start, float heading, StairPieceKind kind, float from, float rise)
        { Start = start; Heading = heading; Kind = kind; From = from; Rise = rise; }
        public float Low => Mathf.Min(From, From + Rise);
        public float High => Mathf.Max(From, From + Rise);
        public bool Stair => Kind == StairPieceKind.Stair;
        /// <summary>Its pieces' back edge and heading as laid (a stair searched down is laid turned round from its foot, as
        /// LanesAllowed reads it).</summary>
        public Vector2 Back => Stair && Rise < 0f ? Start + Forward(Heading) * PieceRun : Start;
        public float LaidHeading => Stair && Rise < 0f ? Wrap(Heading + 180f) : Heading;
    }

    /// <summary>
    /// Whether two rows that overlap seen from above may both be laid: one wholly over the other's walk (the one pass-under rule:
    /// the upper's bodies, its pieces and its wedge, from <see cref="BodyUnder"/> under its lowest walk, wholly over the lower's
    /// walking boxes, RockClearances.Top over its highest walk; the lower's bodies wholly under the upper's boxes), and the upper
    /// held up from the slope clear of the lower's walking boxes (StairSupport.HangingBodies, its kit's own pieces, met as a
    /// walk meets any body: <see cref="PieceMeets"/>). The rows' extremes stand for every piece in them, so a pair passing here
    /// passes the build's reading of their pieces (<see cref="OverItsOwnWalk"/>).
    /// </summary>
    private static bool RowsPass(Row a, Row b, float width, StairKit kit, Func<float, float, float> ground, Node? node, out bool bridged)
    {
        bridged = false;
        var (under, over) = BodyReach(kit);
        // Bodies: from under the lower walk to over the higher (a stair's top, a floor's or wedge's top at its walk).
        float aLow = a.Low - under, aHigh = a.High + over, bLow = b.Low - under, bHigh = b.High + over;
        // Walking boxes: from the lift over its lowest walk to pass-under headroom over its highest (BridgeStructures.PassUnderTop).
        float aBottom = RockClearances.Bottom(a.Low), aTop = BridgeStructures.PassUnderTop(a.High),
            bBottom = RockClearances.Bottom(b.Low), bTop = BridgeStructures.PassUnderTop(b.High);
        Row upper, lower;
        float lowerTop;
        bool lowerIsCandidate;
        if (aLow >= bTop && bHigh <= aBottom) { upper = a; lower = b; lowerTop = bTop; lowerIsCandidate = false; }
        else if (bLow >= aTop && aHigh <= bBottom) { upper = b; lower = a; lowerTop = aTop; lowerIsCandidate = true; }
        else return false;
        StairSupport.Walk held = SupportWalk(upper.Start, upper.Heading, upper.From, upper.Rise, width, upper.Kind, kit);
        CutOverWalkScratch cutScratch = BindCutOverWalk(ground, lower.Back, Forward(lower.LaidHeading), width, PieceRun, lower.Low, lower.High);
        try
        {
            Func<float, float, float> cutGround = cutScratch.Eval;
            if (StairSupport.HangingBodies(kit, held, ground, cutGround) is { } hanging
                && (hanging.Count == 0 || !PieceMeets(hanging, lower.Stair, lower.Back, lower.LaidHeading, lower.Low, width, PieceRun)))
                return true;
            (Vector2, float, float, float)? extraLower = lowerIsCandidate
                ? (lower.Start + Forward(lower.Heading) * (PieceRun * 0.5f), lower.Heading, width, PieceRun) : null;
            return bridged = CanArchBridgeOwnWalk(node, held, lowerTop, width, kit, ground, cutGround, checkCrossAxis: false, extraLower: extraLower);
        }
        finally { cutScratch.Unbind(); }
    }

    /// <summary>How far a kit's walked pieces' bodies (StairKeepOut.BodyOf: the prefab's measured box) reach under their walk
    /// height, separately for a stair (from its foot) and for a floor or filler (from its top): worked out once per kit from
    /// <see cref="BuriedPieces.BoundsOf"/>, shared with <see cref="BodyReach"/> and <see cref="Route.RoadAllowed"/>.</summary>
    private static (float stairUnder, float floorUnder, float over) KitBodyBounds(StairKit kit) => s_kitBodyBounds.GetOrAdd(kit, k =>
    {
        float stairUnder = 0f, floorUnder = 0f, over = 0f;
        void ReadFloor(string prefab, float origin)
        {
            if (!BuriedPieces.BoundsOf(prefab, out Vector3 min, out Vector3 max)) return;
            floorUnder = Mathf.Max(floorUnder, -(origin + min.y));
            over = Mathf.Max(over, origin + max.y);
        }
        // A stair's origin is its foot's walk; its body over the walk it climbs to is its top less its rise.
        if (BuriedPieces.BoundsOf(k.Stair, out Vector3 smin, out Vector3 smax))
        {
            stairUnder = Mathf.Max(stairUnder, -smin.y);
            over = Mathf.Max(over, smax.y - PieceRise);
        }
        ReadFloor(k.Floor, -k.FloorTop);
        foreach (FillerKind f in k.Fillers) ReadFloor(f.Prefab, -k.FloorTop);
        return (stairUnder, floorUnder, over);
    });
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<StairKit, (float, float, float)> s_kitBodyBounds = new();

    /// <summary>How far a kit's walked piece (<paramref name="stair"/> or floor/filler) reaches under its walk height
    /// (StairKeepOut.BodyOf's Low relative to its base height).</summary>
    internal static float PieceBodyUnder(StairKit kit, bool stair)
    {
        var (stairUnder, floorUnder, _) = KitBodyBounds(kit);
        return stair ? stairUnder : floorUnder;
    }

    private static (float under, float over) BodyReach(StairKit kit)
    {
        var (stairUnder, floorUnder, over) = KitBodyBounds(kit);
        return (Mathf.Max(stairUnder, floorUnder), over);
    }

    /// <summary>The refusal's words for a staircase over its own walk within a walker's headroom (<see cref="OverItsOwnWalk"/>).</summary>
    internal const string OverItsOwnWalkSaid = "over its own walk within a walker's headroom";

    /// <summary>
    /// Where a walked piece of <paramref name="plan"/> stands in the headroom over another walked piece of it (a staircase coiled
    /// over its own lower rows), or null. The two overlap seen from above by more than <see cref="OverlapTolerance"/> (<see cref="Footprints"/>,
    /// the search's own rule, <see cref="OverlapsItself"/>: pieces that merely touch are fine), the upper's footprint over a walking box
    /// of the lower (<see cref="ClearanceOf"/>, the one formula: from RockClearances.Bottom over the walk up to RockClearances.Top, a
    /// player's headroom, RoadRockPolicy.ClearanceHeight, over the lift), and the upper's underside (StairKeepOut.BodyOf, its measured
    /// body) between that box's bottom and its top. A piece whose underside is at or under the box's bottom and whose top stands up
    /// into the box cuts into the walk, refused both ways, but for a turn's filler beside its own stair (the walk's own); one
    /// wholly under the box is not over it. A staircase may pass over its own lower rows, with a player's headroom over them
    /// (what holds it up there, its kit's dressing, is not read).
    /// Read by the layout's check
    /// (RoadStairRuns.Blocked) and the road's (StairKeepOut.WalkRefusal). No number of its own.
    /// </summary>
    internal static Vector2? OverItsOwnWalk(StairPlan plan) => OverItsOwnWalk(plan, out _);

    /// <summary>The words for each way <see cref="OverItsOwnWalk"/> refuses: a piece in a walker's headroom over its walk, two walked
    /// pieces cutting into each other.</summary>
    internal const string InItsHeadroom = "a piece in its walk's headroom", CutsIntoItsWalk = "a walked piece cutting into its walk";

    /// <param name="what">Which way it is refused (<see cref="InItsHeadroom"/>, <see cref="CutsIntoItsWalk"/>); empty where it is not.</param>
    internal static Vector2? OverItsOwnWalk(StairPlan plan, out string what)
    {
        what = "";
        var walked = new List<(float low, float high, Vector2 centre, float heading, float across, float depth, int index, bool filler)>();
        for (int i = 0; i < plan.Pieces.Count; i++)
        {
            StairPiece p = plan.Pieces[i];
            if (!p.Walked) continue;
            var (back, heading, across, depth, _) = Footprint(p);
            StairKeepOut.Box body = StairKeepOut.BodyOf(StairRun.LaidPiece(p));
            walked.Add((body.Low, body.High, back + Forward(heading) * (depth / 2f), heading, across, depth, i, p.Kind == StairPieceKind.Filler));
        }
        if (walked.Count < 2) return null;
        // By their undersides: a walking box reads only the pieces whose underside lies between its bottom and its top.
        walked.Sort((a, b) => a.low.CompareTo(b.low));
        for (int i = 0; i < plan.Pieces.Count; i++)
        {
            StairPiece p = plan.Pieces[i];
            if (!p.Walked) continue;
            var (back, heading, across, depth, height) = Footprint(p);
            bool stair = p.Kind == StairPieceKind.Stair, filler = p.Kind == StairPieceKind.Filler;
            Vector2 dir = Forward(heading);
            for (int s = 0; s < (stair ? ClearanceStretches : 1); s++)
            {
                StairClearance walk = ClearanceOf(stair, back, dir, heading, height, across, depth, s);
                float bottom = walk.Centre.y - walk.Half.y, top = BridgeStructures.PassUnderTop(walk);
                var box = new Vector2(walk.Centre.x, walk.Centre.z);
                bool Over((float low, float high, Vector2 centre, float heading, float across, float depth, int index, bool filler) u) =>
                    Footprints(u.centre, u.heading, u.across, u.depth, box, walk.YawDegrees, walk.Half.x * 2f, walk.Half.z * 2f);
                int lo = 0, hi = walked.Count;
                while (lo < hi) { int mid = (lo + hi) / 2; if (walked[mid].low > bottom) hi = mid; else lo = mid + 1; }
                for (int k = lo; k < walked.Count && walked[k].low < top - 1e-3f; k++)
                    if (Over(walked[k])) { what = InItsHeadroom; return walked[k].centre; }
                // Two walked pieces cut into each other: one under this walk standing up into
                // its box, refused both ways, but for a turn's filler beside its own stair (one rise apart, the walk's own).
                for (int j = 0; j < lo; j++)
                {
                    var u = walked[j];
                    if (u.index == i || u.filler || filler || u.high <= bottom + 1e-3f) continue;
                    if (Over(u)) { what = CutsIntoItsWalk; return u.centre; }
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Whether a walked piece (a stair or a floor, not sunk) of <paramref name="plan"/> from index <paramref name="from"/> on
    /// overlaps, seen from above, a walked piece before it by more than <see cref="OverlapTolerance"/>: the search's own rule
    /// (<see cref="CrossesItself"/>, pieces that merely touch are fine) asked of pieces the search did not lay one after another,
    /// a second leg joined to the first (RoadStairRuns.Join) and what a finish adds past a top. Two legs of a way over a crest
    /// searched apart left the second's flight down running beside and over the first's flight up (a stone tower's approach at
    /// 5123,-5630: nine stairs down laid over the climb).
    /// </summary>
    internal static bool OverlapsItself(StairPlan plan, int from, (Vector2 at, float y, float reach)? sharedFloorTurn = null)
    {
        for (int i = Mathf.Max(from, 0); i < plan.Pieces.Count; i++)
        {
            StairPiece a = plan.Pieces[i];
            if (!a.Walked) continue;
            var (ba, ha, xa, za, _) = Footprint(a);
            Vector2 ca = ba + Forward(ha) * (za / 2f);
            for (int j = 0; j < Mathf.Min(from, plan.Pieces.Count); j++)
            {
                StairPiece b = plan.Pieces[j];
                if (!b.Walked) continue;
                // A valley meet's shared floor turned off the first leg's foot floor (FloorOff) overlaps that foot floor on
                // its outside corner by design, just as consecutive turned floor rows do within a single staircase.
                if (sharedFloorTurn is (Vector2 at, float y, float reach)
                    && a.Kind == StairPieceKind.Landing && b.Kind == StairPieceKind.Landing
                    && FloatBits.Abs(a.Position.y - y) < 0.05f && FloatBits.Abs(b.Position.y - y) < 0.05f
                    && Vector2.Distance(new Vector2(a.Position.x, a.Position.z), at) <= reach
                    && Vector2.Distance(new Vector2(b.Position.x, b.Position.z), at) <= reach)
                    continue;
                var (bb, hb, xb, zb, _) = Footprint(b);
                if (Footprints(ca, ha, xa, za, bb + Forward(hb) * (zb / 2f), hb, xb, zb)) return true;
            }
        }
        return false;
    }

    /// <summary>Foot stairs this thread's searches priced for standing out past a ledge's edge (the ledge price paid):
    /// RoadStairRuns.Lay lays a failed stretch again without the price only where its layouts paid it.</summary>
    [ThreadStatic] private static int t_ledgePrices;
    internal static int LedgePrices => t_ledgePrices;
    /// <summary>A layout taken up from its first search, which paid the ledge price (RoadStairRuns.LayOut), pays it as if searched now.</summary>
    internal static void PaidBefore() => t_ledgePrices++;

    /// <summary>Per thread (the search runs on the thread that asks): the foot stairs are not priced for standing out past a ledge's
    /// edge. Set only for a stretch laid again after its priced layouts failed (RoadStairRuns.Lay), where the price had closed the way.</summary>
    [ThreadStatic] private static bool t_unpricedLedge;
    internal static bool UnpricedLedge { get => t_unpricedLedge; set => t_unpricedLedge = value; }

    /// <summary>Two pieces, <paramref name="acrossA"/> by a run, overlap by more than
    /// <see cref="OverlapTolerance"/> seen from above (separating axes).</summary>
    private static bool Overlap(Vector2 ca, float ha, float acrossA, Vector2 cb, float hb, float acrossB)
    {
        float dx = cb.x - ca.x, dz = cb.y - ca.y;
        if (dx * dx + dz * dz > 0.5f * (acrossA * acrossA + acrossB * acrossB) + PieceRun * PieceRun + 0.01f) return false;
        Vector2 fa = Forward(ha), ra = Right(ha), fb = Forward(hb), rb = Right(hb);
        return !Separated(fa, ca, fa, ra, acrossA, cb, fb, rb, acrossB) && !Separated(ra, ca, fa, ra, acrossA, cb, fb, rb, acrossB)
            && !Separated(fb, ca, fa, ra, acrossA, cb, fb, rb, acrossB) && !Separated(rb, ca, fa, ra, acrossA, cb, fb, rb, acrossB);
    }

    /// <summary>Two rectangles overlap seen from above: each its centre, yaw (local x is <see cref="Right"/>, local z
    /// <see cref="Forward"/>) and size along its local x and z.</summary>
    internal static bool Footprints(Vector2 ca, float yawA, float xA, float zA, Vector2 cb, float yawB, float xB, float zB)
    {
        float dx = cb.x - ca.x, dz = cb.y - ca.y;
        if (dx * dx + dz * dz > 0.5f * (xA * xA + zA * zA + xB * xB + zB * zB) + 0.01f) return false;
        Vector2 ra = Right(yawA), fa = Forward(yawA), rb = Right(yawB), fb = Forward(yawB);
        return !ApartAlong(ra, ca, ra, fa, xA, zA, cb, rb, fb, xB, zB) && !ApartAlong(fa, ca, ra, fa, xA, zA, cb, rb, fb, xB, zB)
            && !ApartAlong(rb, ca, ra, fa, xA, zA, cb, rb, fb, xB, zB) && !ApartAlong(fb, ca, ra, fa, xA, zA, cb, rb, fb, xB, zB);
    }

    /// <summary>The two rectangles of <see cref="Footprints"/> lie apart along <paramref name="axis"/>: their centres' distance along
    /// it at least the sum of their half extents on it, less <see cref="OverlapTolerance"/>.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool ApartAlong(Vector2 axis, Vector2 ca, Vector2 ra, Vector2 fa, float xA, float zA, Vector2 cb, Vector2 rb, Vector2 fb, float xB, float zB)
    {
        float apart = FloatBits.Abs(Vector2.Dot(cb - ca, axis));
        float reach = FloatBits.Abs(Vector2.Dot(ra, axis)) * xA / 2f + FloatBits.Abs(Vector2.Dot(fa, axis)) * zA / 2f
            + FloatBits.Abs(Vector2.Dot(rb, axis)) * xB / 2f + FloatBits.Abs(Vector2.Dot(fb, axis)) * zB / 2f;
        return apart >= reach - OverlapTolerance;
    }

    /// <summary>The two pieces are apart along <paramref name="axis"/>.</summary>
    private static bool Separated(Vector2 axis, Vector2 ca, Vector2 fa, Vector2 ra, float acrossA, Vector2 cb, Vector2 fb, Vector2 rb, float acrossB)
    {
        float apart = FloatBits.Abs(Vector2.Dot(cb - ca, axis));
        return apart >= Reach(fa, ra, acrossA, axis) + Reach(fb, rb, acrossB, axis) - OverlapTolerance;
    }

    private static float Reach(Vector2 f, Vector2 r, float across, Vector2 axis) =>
        FloatBits.Abs(Vector2.Dot(f, axis)) * PieceRun / 2f + FloatBits.Abs(Vector2.Dot(r, axis)) * across / 2f;

    private static void Emit(StairPlan plan, Node last, Func<float, float, float> ground, float width, StairKit kit, bool sunkFoot = false,
        bool skipMark = false, bool skipCuts = false)
    {
        var steps = new List<Node>(last.Depth > 0 ? last.Depth : 16);
        for (Node? n = last; n != null && n.Parent != null && !n.Placed; n = n.Parent) steps.Add(n);
        steps.Reverse();

        int lanes = Lanes(width);
        plan.Width = width;
        int estPieces = sunkFoot && steps.Count > 0 && steps[0].Kind == StairPieceKind.Stair ? lanes : 0;
        int estClearances = estPieces * ClearanceStretches;
        for (int i = 0; i < steps.Count; i++)
        {
            Node s = steps[i];
            if (s.Switchback != 0)
            {
                estPieces += 2 * lanes;
                estClearances += 2 * lanes;
            }
            else
            {
                estPieces += lanes;
                estClearances += lanes * (s.Kind == StairPieceKind.Stair ? ClearanceStretches : 1);
                if (s.Spaced) { estPieces += lanes; estClearances += lanes; }
            }
        }
        if (plan.Pieces.Capacity < plan.Pieces.Count + estPieces) plan.Pieces.Capacity = plan.Pieces.Count + estPieces;
        if (plan.Clearances.Capacity < plan.Clearances.Count + estClearances) plan.Clearances.Capacity = plan.Clearances.Count + estClearances;

        int sunkPieces = 0;
        List<Vector3> origCuts = plan.Cuts;
        List<Vector3>? scratchCuts = null;
        if (!skipCuts)
        {
            scratchCuts = CutRowScratch.MineCuts();
            scratchCuts.Clear();
            plan.Cuts = scratchCuts;
        }
        try
        {
            // One more stair below the first, a whole step down into the ground, so the
            // flight comes up out of the road rather than starting on top of it with a
            // lip (one extra stair clipped down into the earth makes it connect better). Buried on purpose: no earthwork uncovers it.
            if (sunkFoot && steps.Count > 0 && steps[0].Kind == StairPieceKind.Stair)
            {
                Node lowest = steps[0];
                SinkStep(plan, kit, lowest.Start, lowest.Heading, lowest.Parent!.Height, lanes, ground);
                sunkPieces = plan.SunkPieces;
            }
            int flight = 0;
            // Where each step's pieces start and how far the walk has come there (the end guard's reach is measured along it).
            List<(int piece, float walked)>? walk = skipCuts ? null : new List<(int piece, float walked)>(steps.Count + 1);
            for (int i = 0; i < steps.Count; i++)
            {
                Node step = steps[i];
                walk?.Add((plan.Pieces.Count, plan.WalkedLength));
                plan.MaxBuried = Mathf.Max(plan.MaxBuried, step.Buried);
                flight = step.Kind == StairPieceKind.Stair && step.Switchback == 0 ? flight + 1 : 0;
                plan.LongestFlight = Math.Max(plan.LongestFlight, flight);
                EmitStep(plan, step, lanes, width, kit, ground, piecesOnly: false, skipMark: skipMark, skipCuts: skipCuts);
            }

            Node first = steps.Count > 0 ? steps[0].Parent! : last;
            plan.StartsOnFloor = steps.Count > 0 && steps[0].Kind == StairPieceKind.Landing && steps[0].Switchback == 0;
            plan.SetOffBack = 0;
            for (int i = 0; i < steps.Count; i++) plan.SetOffBack = Math.Max(plan.SetOffBack, steps[i].BackRun);
            plan.StartHeading = steps.Count > 0 ? steps[0].Heading : last.Heading;
            plan.EndHeading = last.Heading;
            plan.Rise = last.Height - first.Height;
            plan.End = new Vector3(last.Edge.x, last.Height, last.Edge.y);
            if (!skipCuts)
            {
                walk!.Add((plan.Pieces.Count, plan.WalkedLength));
                GuardEnds(plan, kit, walk, ground, sunkPieces);
                if (scratchCuts!.Count > 0)
                {
                    if (origCuts.Capacity < origCuts.Count + scratchCuts.Count) origCuts.Capacity = origCuts.Count + scratchCuts.Count;
                    origCuts.AddRange(scratchCuts);
                }
            }
        }
        finally
        {
            if (scratchCuts != null)
            {
                plan.Cuts = origCuts;
                scratchCuts.Clear();
            }
        }
    }

    /// <summary>One step of a layout as <see cref="Emit"/> lays it: its row of pieces (a switchback's pad rows, a turn's wedge
    /// before it), on <paramref name="plan"/>. The one place a search node becomes pieces: Emit, and the rest judge reading a
    /// level run on its pieces (<see cref="PastARestIn"/>).</summary>
    private static void EmitStep(StairPlan plan, Node step, int lanes, float width, StairKit kit, Func<float, float, float> ground,
        bool piecesOnly = false, bool skipMark = false, bool skipCuts = false)
    {
        bool mark = !piecesOnly && !skipMark;
        bool cut = !piecesOnly && !skipCuts;
        bool clear = !piecesOnly;
        Node parent = step.Parent!;
        if (step.Switchback != 0)
        {
            // The flight's bend onto the pad, where a staircase searched from its other end bent off it (Reverse): its
            // wedge as the search found it.
            if (step.TurnSteps != 0)
            {
                AddWedge(plan, kit, step.Pivot, step.WedgeFrom, parent.Height, step.WedgeSteps, width, step.WedgeOffFloor, ground, cut: cut, clear: clear);
                if (step.WedgeShaped && cut) AddWedgeShape(plan, step.Pivot, step.WedgeFrom, parent.Height, step.WedgeSteps, width, step.WedgeOffFloor, kit, ground);
            }
            // Its rows along the pad's own heading (PadHeading), square to the flight it was searched for.
            float padHeading = step.PadHeading;
            int pad = plan.Pieces.Count;
            AddRow(plan, kit, StairPieceKind.Landing, kit.Floor, step.Start, padHeading, parent.Height, lanes, ground, mark: mark, cut: cut, clear: clear);
            plan.Pieces[pad].Turn = (0, false);
            AddRow(plan, kit, StairPieceKind.Landing, kit.Floor, step.Edge, padHeading, parent.Height, lanes, ground, mark: mark, cut: cut, clear: clear);
            if (step.Shaped && cut)
            {
                AddShape(plan, step.Start, padHeading, parent.Height, 0f, width, ground);
                AddShape(plan, step.Edge, padHeading, parent.Height, 0f, width, ground);
            }
            plan.Landings += 2 * lanes;
            plan.Switchbacks++;
            plan.Turns++;
            plan.WalkedLength += PieceRun + width;
            return;
        }
        if (step.OffSide != 0)
        {
            // A parapet kit's spaced 180: the half row between its squares, at the join this row starts on.
            if (step.Spaced) AddSpacer(plan, kit, step, parent.Height, lanes, ground, mark, cut, clear);
            // Composed turns: the 90 off the square's side, and the small turn's wedge level with the square directly at
            // the side.
            plan.Turns++;
            plan.TurnSteps += 4;
            // The 180's flight off its second square (Back180): the 4 m switchback, counted a switchback.
            if (step.Back180) plan.Switchbacks++;
            if (step.TurnSteps != 0)
            {
                // Its whole corner filled (StairFiller): turned off
                // the square's side (WedgeFrom), level with the square.
                AddWedge(plan, kit, step.Pivot, step.WedgeFrom, parent.Height, step.WedgeSteps, width, !step.WedgeUp || step.WedgeOffFloor, ground, wholeCorner: true, cut: cut, clear: clear);
            }
        }
        else if (step.TurnSteps != 0 && step.Overlaps)
        {
            plan.Turns++;
            plan.TurnSteps += System.Math.Abs(step.TurnSteps);
            plan.OverlapTurnSteps += System.Math.Abs(step.TurnSteps);
        }
        else if (step.TurnSteps != 0)
        {
            // The wedge, filled with flat pieces level with the top of the piece before, as its row's maker found it.
            AddWedge(plan, kit, step.Pivot, step.WedgeFrom, parent.Height, step.WedgeSteps, width, step.WedgeOffFloor, ground, cut: cut, clear: clear);
            if (step.WedgeShaped && cut) AddWedgeShape(plan, step.Pivot, step.WedgeFrom, parent.Height, step.WedgeSteps, width, step.WedgeOffFloor, kit, ground);
        }
        plan.LastRowPieces = plan.Pieces.Count; plan.LastRowClearances = plan.Clearances.Count;
        plan.LastRowKind = step.Kind; plan.LastRowStart = step.Start; plan.LastRowHeading = step.Heading; plan.LastRowHeight = parent.Height;
        int row = plan.Pieces.Count;
        AddRow(plan, kit, step.Kind, step.Kind == StairPieceKind.Stair ? kit.Stair : kit.Floor, step.Start, step.Heading, parent.Height, lanes, ground, mark: mark, cut: cut, clear: clear);
        if (step.Shaped && cut) AddShape(plan, step.Start, step.Heading, parent.Height, step.Kind == StairPieceKind.Stair ? step.Height - parent.Height : 0f, width, ground);
        if (step.TurnSteps != 0 && step.Overlaps) plan.Pieces[row].Turn = (System.Math.Abs(step.TurnSteps), true);
        plan.LastRowPieceCount = plan.Pieces.Count - plan.LastRowPieces; plan.LastRowClearanceCount = plan.Clearances.Count - plan.LastRowClearances;
        if (step.Kind == StairPieceKind.Stair) plan.Stairs += lanes; else plan.Landings += lanes;
        plan.WalkedLength += PieceRun;
    }

    /// <summary>The wedge a piece turned <paramref name="turn"/> heading steps off one walking <paramref name="from"/> opens on
    /// its outside, pivoting on <paramref name="pivot"/>: filled with flat pieces level with the piece before
    /// (<see cref="StairFiller"/>).</summary>
    private static void AddWedge(StairPlan plan, StairKit kit, Vector2 pivot, float from, float height, int turn, float width, bool offFloor,
        Func<float, float, float> ground, bool wholeCorner = false, bool cut = true, bool clear = true)
    {
        int wedge = plan.Pieces.Count;
        foreach (FillerPiece filler in StairFiller.Choose(pivot, from, turn, width, offFloor, kit.Fillers, wholeCorner))
            AddPiece(plan, kit, StairPieceKind.Filler, filler.Prefab, filler.Back, filler.Heading, height, filler.Across, filler.Depth, ground, mark: false, cut: cut, clear: clear);
        if (plan.Pieces.Count > wedge) plan.Pieces[wedge].Turn = (System.Math.Abs(turn), false);
        plan.Turns++;
        plan.TurnSteps += System.Math.Abs(turn);
    }

    /// <summary>Highest a walking surface may stand over the ground a player walks onto it from:
    /// the player has no step-up, so a stair's top over a clearing is climbed only by a jump. 0.2 m (a top floor 0.26 m over
    /// a stone tower's landing reads as a step a player has to jump). The one owner of step and stair geometry (docs/OWNERS.md).</summary>
    public const float StepUp = 0.2f;

    /// <summary>Whether a player walks between walking surfaces at <paramref name="a"/> and <paramref name="b"/>: no more than a
    /// step (<see cref="StepUp"/>) apart, either way (a thousandth over it for float rounding). The one rule for every height a
    /// player walks between a road (or a shared landing) and a staircase, floor, structure end or walkable block, and between a
    /// staircase's walked pieces and the ground they step off onto. NaN is never walkable. Judged on the finished ground
    /// (inside <see cref="OnTheFinishedGround"/>), no more than <see cref="FinishedStepUp"/> apart. The one owner of a walker's step
    /// (docs/OWNERS.md).</summary>
    public static bool Walkable(float a, float b) => FloatBits.Abs(a - b) <= Step + 1e-3f;

    /// <summary>The step a walker is allowed on the finished ground the terrain writer builds (0.2 m is the goal; the finished
    /// ground may flex to 0.22 m): everything is planned to <see cref="StepUp"/>; the judges of the finished ground
    /// (RoadNetworkGenerator.FinishedRefusal: the staircase ends and structure ends a road meets, its walk; the staircase-end audit,
    /// RoadStairRuns.NoWayOff, StructureEnds.WalksOntoItsRoad) read <see cref="Walkable"/> inside <see cref="OnTheFinishedGround"/>
    /// and accept up to this. The one owner of a walker's step (docs/OWNERS.md).</summary>
    public const float FinishedStepUp = 0.22f;

    [ThreadStatic] private static bool t_onTheFinishedGround;

    /// <summary>The step a walker is allowed in the current scope: <see cref="FinishedStepUp"/> inside
    /// <see cref="OnTheFinishedGround"/>, else <see cref="StepUp"/>. Read by every step judge (<see cref="Walkable"/>, the one-sided
    /// bands <see cref="WithinStepOver"/> and <see cref="WithinStepUnder"/>, the miss score <see cref="PastStep"/>), so the finished
    /// ground's flex reaches each of them alike.</summary>
    private static float Step => t_onTheFinishedGround ? FinishedStepUp : StepUp;

    /// <summary>A scope in which <see cref="Walkable"/> judges the finished ground (<see cref="FinishedStepUp"/>) on this thread; the
    /// step everything is planned to (<see cref="StepUp"/>) again once disposed. Nested scopes restore the outer one.</summary>
    public static IDisposable OnTheFinishedGround()
    {
        bool was = t_onTheFinishedGround;
        t_onTheFinishedGround = true;
        return new FinishedGroundScope(was);
    }

    private sealed class FinishedGroundScope : IDisposable
    {
        private readonly bool m_was;
        public FinishedGroundScope(bool was) { m_was = was; }
        public void Dispose() => t_onTheFinishedGround = m_was;
    }

    /// <summary>Whether <paramref name="a"/> stands no more than a step (the step <see cref="Walkable"/> reads in this scope:
    /// <see cref="StepUp"/>, or <see cref="FinishedStepUp"/> inside <see cref="OnTheFinishedGround"/>; exactly: none of
    /// <see cref="Walkable"/>'s float thousandth, which a one-sided band never had and which moved a staircase's foot a stair up) over
    /// <paramref name="b"/>, however far under it: one side of the step band. The one form of a one-sided step band (a stair's high edge over the ground it is sunk in, an edge standing on
    /// the ground under it). NaN is never within.</summary>
    public static bool WithinStepOver(float a, float b) => a - b <= Step;

    /// <summary>Whether <paramref name="a"/> stands no more than a step under <paramref name="b"/>, however far over it: the
    /// other side of <see cref="Walkable"/> (<see cref="WithinStepOver"/> with the two swapped).</summary>
    public static bool WithinStepUnder(float a, float b) => WithinStepOver(b, a);

    /// <summary>How far <paramref name="a"/> stands over <paramref name="b"/> past a step (the scope's step, as
    /// <see cref="WithinStepOver"/> reads it; negative within one): a miss's distance from the step band, read to pick the nearest
    /// miss for a line, never a verdict (<see cref="Walkable"/>, <see cref="WithinStepOver"/>).</summary>
    public static float PastStep(float a, float b) => a - b - Step;

    /// <summary>
    /// Whether something within reach holds up every piece of a row <see cref="AddRow"/> would lay (StairSupport.Choose, as
    /// the kit lays it at first build). The search refuses a piece nothing holds; what is added after it (a top's floor,
    /// crest or descent, stairs on up or down from an end, floors carried on along a crest) is not added where this
    /// fails, so the kit never meets a piece it cannot hold.
    /// </summary>
    internal static bool RowHeld(StairKit kit, string prefab, Vector2 start, float heading, float baseHeight, int lanes, Func<float, float, float> ground)
    {
        Vector2 right = Right(heading);
        for (int lane = 0; lane < lanes; lane++)
            if (!Held(kit, prefab, start + right * ((lane - (lanes - 1) / 2f) * PieceRun), heading, baseHeight, PieceRun, PieceRun, ground)) return false;
        return true;
    }

    /// <summary>Whether something within reach holds up one piece <see cref="AddPiece"/> would lay.</summary>
    private static bool Held(StairKit kit, string prefab, Vector2 back, float heading, float baseHeight, float across, float depth,
        Func<float, float, float> ground) =>
        StairSupport.Holds(kit, PieceWalk(kit, prefab, back, heading, baseHeight, across, depth), ground, !StairLayout.Untrusted);

    /// <summary>A piece's footprint as <see cref="AddPiece"/> lays it, its back edge centred on <paramref name="back"/>: a
    /// stair's underside at its base, a floor's or filler's its thickness under its walking surface.</summary>
    private static StairSupport.Walk PieceWalk(StairKit kit, string prefab, Vector2 back, float heading, float baseHeight, float across, float depth)
    {
        bool stair = prefab == kit.Stair;
        return new StairSupport.Walk(back, heading, depth, across, stair ? baseHeight : baseHeight - kit.FloorThickness, stair, stair ? 0f : kit.FloorThickness);
    }

    /// <summary>One row of pieces across the stair.</summary>
    private static void AddRow(StairPlan plan, StairKit kit, StairPieceKind kind, string prefab, Vector2 start, float heading,
        float baseHeight, int lanes, Func<float, float, float> ground, bool mark, bool cut = true, bool clear = true)
    {
        Vector2 right = Right(heading);
        for (int lane = 0; lane < lanes; lane++)
            AddPiece(plan, kit, kind, prefab, start + right * ((lane - (lanes - 1) / 2f) * PieceRun), heading, baseHeight, PieceRun, PieceRun, ground, mark, cut, clear);
    }

    /// <summary>One piece whose back edge is centred on <paramref name="back"/>, its clearance and cuts.</summary>
    private static void AddPiece(StairPlan plan, StairKit kit, StairPieceKind kind, string prefab, Vector2 back, float heading,
        float baseHeight, float across, float depth, Func<float, float, float> ground, bool mark, bool cut = true, bool clear = true)
    {
        Vector2 dir = Forward(heading);
        Vector2 right = Right(heading);
        Vector2 centre = back + dir * (depth / 2f);
        var piece = new StairPiece { Kind = kind, Prefab = prefab };
        float underside;
        bool stair = prefab == kit.Stair;
        if (stair)
        {
            piece.Position = new Vector3(centre.x, baseHeight, centre.y);
            piece.YawDegrees = Wrap(heading + 180f); // the piece climbs toward its local -z
            underside = baseHeight;
        }
        else
        {
            // A floor or a filler: its top is the walking surface.
            piece.Position = new Vector3(centre.x, baseHeight - kit.FloorTop, centre.y);
            piece.YawDegrees = prefab == kit.Floor ? heading : Wrap(heading + 180f);
            underside = baseHeight - kit.FloorThickness;
        }
        plan.Pieces.Add(piece);
        if (clear) AddClearance(plan, stair, back, dir, heading, baseHeight, across, depth);
        if (cut) AddCuts(plan.Cuts, ref plan.MaxCut, stair, back, dir, right, baseHeight, across, depth, ground);

        // How far it stands over the ground, held out from a slope aside: what holds it up is the kit's, laid at first build
        // (StairSupport).
        if (mark && StairSupport.Choose(kit, PieceWalk(kit, prefab, back, heading, baseHeight, across, depth), ground).Style
                is not (StairSupport.Style.Arch or StairSupport.Style.Cornice))
            plan.MaxFloat = Mathf.Max(plan.MaxFloat, underside - ground(centre.x, centre.y));
    }

    /// <summary>The walking box over the piece, in stretches along the walk (the one owner of what a staircase clears of rock): its
    /// walking surface's width across, from <see cref="RockClearances.Bottom"/> of the stretch's lowest walk, as a road's
    /// clearance starts over its surface, up to <see cref="RoadRockPolicy.ClearanceHeight"/> over its highest walk, so the whole headroom over
    /// every tread is in it (over the stretch's middle it fell a quarter of a stretch's rise short at its high end). A stair
    /// rises <see cref="PieceRise"/> / <see cref="ClearanceStretches"/> per stretch, a floor or block is level. Nothing under the walk: the piece's own body, the supports under it
    /// and its handrails may stand in rock (rocks are cleared from the underside up, so a rock a support stands in is fractured
    /// for it).</summary>
    private static void AddClearance(StairPlan plan, bool stair, Vector2 laneStart, Vector2 dir, float heading, float baseHeight, float across, float depth)
    {
        int stretches = stair ? ClearanceStretches : 1;
        for (int i = 0; i < stretches; i++) plan.Clearances.Add(ClearanceOf(stair, laneStart, dir, heading, baseHeight, across, depth, i));
    }

    /// <summary>The walking box of stretch <paramref name="i"/> of a piece (<see cref="AddClearance"/>'s, the one formula): what a
    /// piece the search tries is judged by against a structure's bodies (StairKeepOut), as its laid piece is after.</summary>
    internal static StairClearance ClearanceOf(bool stair, Vector2 laneStart, Vector2 dir, float heading, float baseHeight, float across, float depth, int i)
    {
        int stretches = stair ? ClearanceStretches : 1;
        float length = depth / stretches;
        // A stair's walking surface at the middle of this stretch, at its low end and at its high end; a floor's or block's
        // is its top.
        float surface = stair ? baseHeight + PieceRise * (i + 0.5f) / stretches : baseHeight;
        float lowest = stair ? baseHeight + PieceRise * i / stretches : baseHeight;
        float highest = stair ? baseHeight + PieceRise * (i + 1) / stretches : baseHeight;
        float bottom = RockClearances.Bottom(lowest);
        float top = BoxTop(highest);
        Vector2 mid = laneStart + dir * (length * (i + 0.5f));
        return new StairClearance(
            new Vector3(mid.x, (bottom + top) / 2f, mid.y),
            new Vector3(across / 2f, (top - bottom) / 2f, length / 2f),
            heading, surface);
    }

    /// <summary>Whether any walking box of a piece (<see cref="ClearanceOf"/>) meets <paramref name="keepOut"/>'s bodies.</summary>
    internal static bool PieceMeets(StairKeepOut keepOut, bool stair, Vector2 back, float heading, float baseHeight, float across, float depth)
    {
        Vector2 dir = Forward(heading);
        int stretches = stair ? ClearanceStretches : 1;
        for (int i = 0; i < stretches; i++)
            if (keepOut.Meets(ClearanceOf(stair, back, dir, heading, baseHeight, across, depth, i))) return true;
        return false;
    }

    /// <summary>Zero-allocation overload of <see cref="PieceMeets(StairKeepOut, bool, Vector2, float, float, float, float)"/>
    /// over a small box list directly (<see cref="RowsPass"/>).</summary>
    private static bool PieceMeets(IReadOnlyList<StairKeepOut.Box> boxes, bool stair, Vector2 back, float heading, float baseHeight, float across, float depth)
    {
        Vector2 dir = Forward(heading);
        int stretches = stair ? ClearanceStretches : 1;
        for (int i = 0; i < stretches; i++)
            if (StairKeepOut.MeetsAny(boxes, ClearanceOf(stair, back, dir, heading, baseHeight, across, depth, i))) return true;
        return false;
    }

    /// <summary>The top of a stair's walking box over its stretch's highest walk <paramref name="highest"/>: a road's
    /// (<see cref="RockClearances.Top"/>), a player's headroom (<see cref="RoadRockPolicy.ClearanceHeight"/>) over the lift
    /// (<see cref="RoadRockPolicy.ClearanceLift"/>) over the walk. The one owner of headroom (docs/OWNERS.md).</summary>
    internal static float BoxTop(float highest) => RockClearances.Top(highest);

    /// <summary>A stored walking box's highest walk (centre <paramref name="centre"/>, half extents <paramref name="half"/>, middle
    /// walk <paramref name="surface"/>): its middle walk stands under its highest as far as its lowest (the box's bottom less
    /// the lift) stands under it. Read from the bottom and surface, stored the same way by every build, so every saved box is
    /// read as it was laid. The one owner of headroom (docs/OWNERS.md).</summary>
    internal static float HighestWalk(Vector3 centre, Vector3 half, float surface) =>
        2f * surface - (centre.y - half.y - RoadRockPolicy.ClearanceLift);

    /// <summary>A stored walking box's lowest walk (centre <paramref name="centre"/>, half extents <paramref name="half"/>): its
    /// bottom less the lift (<see cref="RockClearances.Bottom"/> the other way), as <see cref="HighestWalk"/> reads it.</summary>
    internal static float LowestWalk(Vector3 centre, Vector3 half) => centre.y - half.y - RoadRockPolicy.ClearanceLift;

    /// <summary>Unity's yaw: 0 faces +z, 90 faces +x.</summary>
    public static Vector2 Forward(float headingDegrees) =>
        HeadingTable.Step(headingDegrees) is int k ? HeadingTable.Forward[k] : ForwardRead(headingDegrees);

    public static Vector2 Right(float headingDegrees) =>
        HeadingTable.Step(headingDegrees) is int k ? HeadingTable.Right[k] : RightRead(headingDegrees);

    private static Vector2 ForwardRead(float headingDegrees)
    {
        float r = headingDegrees * Mathf.Deg2Rad;
        return new Vector2(Mathf.Sin(r), Mathf.Cos(r));
    }

    private static Vector2 RightRead(float headingDegrees)
    {
        float r = headingDegrees * Mathf.Deg2Rad;
        return new Vector2(Mathf.Cos(r), -Mathf.Sin(r));
    }

    /// <summary>
    /// A route's corridor segment boxes (Route.SegmentBoxes: four floats a segment, min x, max x, min z, max z) filed by the
    /// cells of a grid over them all: <see cref="Near"/> gives the segments (numbered from 1, as Route.InCorridor reads them)
    /// whose boxes reach the cell a point stands in, in order, and null where the point is outside every box. A point inside a
    /// box is in a cell that box reaches (the cells are read the one way, monotonic in x and z), so the corridor's verdict over
    /// these segments is its verdict over all of them.
    /// </summary>
    internal sealed class CorridorGrid
    {
        private const int MostCells = 1024;
        private const float LeastCell = 8f;
        private readonly float m_minX, m_maxX, m_minZ, m_maxZ, m_cell;
        private readonly int m_nx, m_nz;
        private readonly int[]?[] m_cells;

        public CorridorGrid(float[] boxes)
        {
            int segments = boxes.Length / 4;
            m_minX = m_minZ = float.MaxValue;
            m_maxX = m_maxZ = float.MinValue;
            for (int s = 0; s < segments; s++)
            {
                m_minX = Mathf.Min(m_minX, boxes[4 * s]); m_maxX = Mathf.Max(m_maxX, boxes[4 * s + 1]);
                m_minZ = Mathf.Min(m_minZ, boxes[4 * s + 2]); m_maxZ = Mathf.Max(m_maxZ, boxes[4 * s + 3]);
            }
            float spanX = Mathf.Max(0f, m_maxX - m_minX), spanZ = Mathf.Max(0f, m_maxZ - m_minZ);
            m_cell = Mathf.Max(LeastCell, Mathf.Sqrt(spanX * spanZ / MostCells));
            while ((int)(spanX / m_cell + 1f) * (int)(spanZ / m_cell + 1f) > MostCells) m_cell *= 2f;
            m_nx = Math.Max(1, (int)(spanX / m_cell) + 1);
            m_nz = Math.Max(1, (int)(spanZ / m_cell) + 1);
            var lists = new List<int>?[m_nx * m_nz];
            for (int s = 0; s < segments; s++)
            {
                int x0 = CellX(boxes[4 * s]), x1 = CellX(boxes[4 * s + 1]), z0 = CellZ(boxes[4 * s + 2]), z1 = CellZ(boxes[4 * s + 3]);
                for (int x = x0; x <= x1; x++)
                    for (int z = z0; z <= z1; z++)
                        (lists[z * m_nx + x] ??= new List<int>()).Add(s + 1);
            }
            m_cells = new int[]?[lists.Length];
            for (int c = 0; c < lists.Length; c++) m_cells[c] = lists[c]?.ToArray();
        }

        private int CellX(float x) => Math.Min(m_nx - 1, (int)((x - m_minX) / m_cell));
        private int CellZ(float z) => Math.Min(m_nz - 1, (int)((z - m_minZ) / m_cell));

        /// <summary>The segments whose boxes reach the cell <paramref name="p"/> stands in, or null where p is outside the grid
        /// (outside every box) or in a cell no box reaches.</summary>
        public int[]? Near(Vector2 p)
        {
            if (!(p.x >= m_minX && p.x <= m_maxX && p.y >= m_minZ && p.y <= m_maxZ)) return null;
            return m_cells[CellZ(p.y) * m_nx + CellX(p.x)];
        }
    }

    /// <summary>The headings on the hammer's step (0, 22.5 ... 337.5, as <see cref="Wrap"/> leaves them), each read once by
    /// <see cref="ForwardRead"/> and <see cref="RightRead"/> themselves: <see cref="Forward"/> and <see cref="Right"/> hand out
    /// the same bits without the sine and cosine (the layout search asks them several times for every row it tries). Its own
    /// class, so it is made on first use, whatever static of StairLayout asks first.</summary>
    private static class HeadingTable
    {
        private const int Steps = 16;
        internal static readonly Vector2[] Forward = Table(ForwardRead), Right = Table(RightRead);
        private static readonly int[] s_bits = Bits();

        private static Vector2[] Table(Func<float, Vector2> read)
        {
            var table = new Vector2[Steps];
            for (int k = 0; k < Steps; k++) table[k] = read(k * HeadingStep);
            return table;
        }

        private static int[] Bits()
        {
            var bits = new int[Steps];
            for (int k = 0; k < Steps; k++) bits[k] = FloatBits.ToInt(k * HeadingStep);
            return bits;
        }

        /// <summary>The step <paramref name="headingDegrees"/> is, bit for bit (-0 and every heading off the step not), or null.</summary>
        internal static int? Step(float headingDegrees)
        {
            if (!(headingDegrees >= 0f && headingDegrees < Steps * HeadingStep)) return null;
            int k = (int)(headingDegrees / HeadingStep);
            return k < Steps && FloatBits.ToInt(headingDegrees) == s_bits[k] ? k : null;
        }
    }

    public static float Bearing(Vector2 from, Vector2 to) => Wrap(Mathf.Atan2(to.x - from.x, to.y - from.y) * Mathf.Rad2Deg);

    public static float SnapHeading(float degrees) => Wrap(Mathf.Round(degrees / HeadingStep) * HeadingStep);

    public static float Wrap(float degrees)
    {
        float d = degrees % 360f;
        return d < 0f ? d + 360f : d;
    }
}
