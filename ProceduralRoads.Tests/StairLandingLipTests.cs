using System.Collections.Generic;
using System.Linq;
using System;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// An approach climbing to a location's landing is aimed where the landing meets the slope, but stops as soon as its top steps
/// onto the landing (StairLayout.Build's onLanding): in game, a cave's approach at 1600.2,6920.2 reached the landing's lip
/// level with its top stair, went on along it to come nearer its aim, turned onto a floor out over the drop and stepped
/// back down off it; one floor laid by hand on from the top stair, open onto the landing, ended it.
/// </summary>
public class StairLandingLipTests
{
    /// <summary>A slope climbing north at a half a metre a metre from 0 at z = -20 to a level shelf at 10 from z = 0 on.</summary>
    private static float Ground(float x, float z) => Mathf.Clamp((z + 20f) * 0.5f, 0f, 10f);

    private static StairPlan Approach(Func<Vector2, bool>? onLanding) =>
        StairLayout.Build(new Vector2(0f, -20f), new Vector2(0f, 12f), Ground, StairWidth.TwoStairsMetres, StairKit.Stone, arriveWithin: RoadStairRuns.LedgeReach,
            onLanding: onLanding);

    [Fact]
    public void AnApproachStopsWhereItStepsOntoTheLandingBeforeItsAim()
    {
        StairPlan aimed = Approach(null), stopped = Approach(p => Ground(p.x, p.y) >= 10f - 0.01f && p.y >= 0f);
        Assert.True(aimed.Reached);
        Assert.True(stopped.Reached);
        // Held to its aim, the top goes on over the shelf to within the arrival reach of it; let stop at the lip, it ends on
        // the slope's top, level with the landing, its step off onto it.
        Assert.True(aimed.End.z >= 12f - RoadStairRuns.LedgeReach - 0.01f, $"aimed top at {aimed.End}");
        Assert.True(stopped.End.z < 1f, $"stopped top at {stopped.End}");
        Assert.Equal(10f, stopped.End.y, 1);
        Assert.True(stopped.Pieces.Count < aimed.Pieces.Count);
    }

    /// <summary>A climb whose top is a road's end (its ring there, RoadEndRing) arrives on that ring only: a landing to step
    /// onto first is a location's, and does not stop it short of the road.</summary>
    [Fact]
    public void AClimbToARoadsEndArrivesOnItsRingNotOnALanding()
    {
        // From a foot whole pieces short of the circle (the ring's arrival is the start's precise target, RoadEndRing.Allows).
        var ring = new RoadEndRing(new Vector2(0f, 12f), 180f, Ground(0f, 12f));
        StairPlan free = StairLayout.Build(new Vector2(0f, -19.5f), new Vector2(0f, 12f), Ground, StairWidth.TwoStairsMetres, StairKit.Stone, ring: ring);
        StairPlan held = StairLayout.Build(new Vector2(0f, -19.5f), new Vector2(0f, 12f), Ground, StairWidth.TwoStairsMetres, StairKit.Stone, ring: ring,
            onLanding: p => true);
        Assert.True(free.Reached, free.Reason);
        Assert.False(free.Reversed);
        Assert.Equal(free.Pieces.Count, held.Pieces.Count);
        Assert.Equal(free.End, held.End);
    }

    [Fact]
    public void ALayoutLaidDownOntoTheLandingIsNotStoppedByIt()
    {
        // Laid down from a road above (the plan reversed, the landing at its root): its top is the road's end, which the landing
        // never stops, wherever it stands.
        Func<float, float, float> ground = (x, z) => 20f - Ground(x, z);
        StairPlan free = StairLayout.Build(new Vector2(0f, -20f), new Vector2(0f, 12f), ground, StairWidth.TwoStairsMetres, StairKit.Stone, arriveWithin: RoadStairRuns.LedgeReach);
        StairPlan held = StairLayout.Build(new Vector2(0f, -20f), new Vector2(0f, 12f), ground, StairWidth.TwoStairsMetres, StairKit.Stone, arriveWithin: RoadStairRuns.LedgeReach,
            onLanding: p => true);
        Assert.True(held.Reversed);
        Assert.Equal(free.Reached, held.Reached);
        Assert.Equal(free.Pieces.Count, held.Pieces.Count);
        Assert.Equal(free.End, held.End);
    }

    /// <summary>Four stairs north from (0, 0) at 10 m, their top at 14 m at z = 8; the landing past it within a step under the
    /// top for a metre (three quarters of <see cref="StairLayout.StepUp"/>, 0.15 m at 0.2) and three steps under it on from there
    /// (0.6 m), falling away from the top (in game: a cave's approach at 5704.6,3590.9, its top 0.3-0.65 m over the landing past
    /// it); far below before it. Read from the layout's step, so the rule holds whatever StepUp is set to.</summary>
    private static float Falling(float x, float z) => z < 8f ? -50f : z < 9.5f ? 14f - 0.75f * StairLayout.StepUp : 14f - 3f * StairLayout.StepUp;

    /// <summary>The staircase's width and lanes: a floor or stair row is that many pieces side by side.</summary>
    private static float Width => RoadStairRuns.Width;
    private static int Lanes => StairLayout.Lanes(Width);

    private static StairPlan FourStairs() =>
        StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Falling);

    /// <summary>The one acceptance of a stair down off a top (StairLayout.TerminalExit.StepsDownOnto), checked before the finish
    /// is kept, as a placed approach's onto its raised landing is: the four stairs' top over ground falling 0.6 m to the far
    /// corners of a floor off it (<see cref="Falling"/>), but on its left a bank standing 0.3 m over the top's edge for half a
    /// metre. The stair down in the floor's place (no floor fitting) stands on the ground at its low end (TerminalExit.Grounded,
    /// all that was asked), its high edge in the bank on that side: not laid (the finish reads both its high and low edges).
    /// With no bank it is laid. Nor is the floor then a stair down off its far edge: the floor's back corner 0.3 m under the
    /// bank, more than a step (RoadStairRuns.SurfaceUnderGroundAllowed).</summary>
    [Fact]
    public void AStairDownOffATopIsNotLaidWithItsHighEdgeInTheBank()
    {
        static float Bank(float x, float z) => x < 0f && z >= 8f && z < 8.5f ? 14.3f : Falling(x, z);
        static bool NoFloor(StairPlan p) => !p.Pieces.Exists(q => q.Kind == StairPieceKind.Landing);
        StairPlan banked = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Bank);
        int pieces = banked.Pieces.Count;
        Assert.Equal(StairLayout.TopFinish.None, RoadStairRuns.FinishOverLedge(banked, Bank, Width, NoFloor, TestRecord.Current));
        Assert.Equal(pieces, banked.Pieces.Count);
        Assert.Equal(StairLayout.TopFinish.LandingThenDown, RoadStairRuns.FinishOverLedge(FourStairs(), Falling, Width, NoFloor, TestRecord.Current));
        StairPlan floored = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Bank);
        Assert.Equal(StairLayout.TopFinish.None, RoadStairRuns.FinishOverLedge(floored, Bank, Width, _ => true, TestRecord.Current));
    }

    /// <summary>A floor that need not land by its own edges, carrying the walk to its stair down (the floor then a stair down),
    /// sinks at most a step under the ground at any corner (up to a step, the raised landing's
    /// allowance: RoadStairRuns.SurfaceUnderGroundAllowed): the four stairs' top over <see cref="Falling"/>, a bank standing over
    /// the floor's back left corner alone, at the top's edge. A step under it (0.15 m) the floor is laid (AddTopFloor), and the
    /// finish is the stair down straight off the top: its high edge in the bank there is within the same allowance
    /// (TerminalExit.StepsDownOnto), and back to back comes first in the case's order. At 0.3 m, the floor is refused and the finish goes on through its case's order: the stair down in the floor's place has its
    /// high edge in the bank there (StepsDownOnto), no step back (not over a ledge), no floor that lands; with none laid, the
    /// approach refuses its bare top (FinishApproachTop) and tries its next aim, as for every top no finish fits.</summary>
    [Theory]
    [InlineData(0.15f)]
    [InlineData(0.3f)]
    public void AFloorCarryingTheWalkToItsStairDownSinksAtMostAStepUnderTheGround(float over)
    {
        float Corner(float x, float z) => x <= -0.95f && z >= 7.9f && z <= 8.1f ? 14f + over : Falling(x, z);
        StairPlan Laid() => StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Corner);
        bool sinks = !RoadStairRuns.SurfaceUnderGroundAllowed(14f, 14f + over);
        Assert.Equal(over > StairLayout.StepUp, sinks);
        Assert.Equal(sinks ? 0 : 1, StairLayout.AddTopFloor(Laid(), Corner, Width, StairEnds.FloorEdge.Front).pieces > 0 ? 1 : 0);
        StairPlan plan = Laid();
        int pieces = plan.Pieces.Count;
        var (finish, bare) = RoadStairRuns.FinishApproachTop(plan, Corner, _ => true, refuseBare: true, TestRecord.Current);
        if (!sinks)
        {
            Assert.Equal(StairLayout.TopFinish.LandingThenDown, finish);
            StairEnds.End top = RoadStairRuns.TopEnd(plan, Corner, TestRecord.Current)!;
            // A row of stairs down straight off the top, a piece a lane, no floor.
            Assert.True(top.Verdict == StairEnds.Verdict.Ok && top.FloorsPast == 0 && top.StairsPast == Lanes && StairEnds.Unfinished(top) == null, StairEnds.Line(top));
        }
        else
        {
            Assert.True(finish == StairLayout.TopFinish.None && bare, $"finished {finish}");
            Assert.Equal(pieces, plan.Pieces.Count);
        }
    }

    /// <summary>The walk-under-the-ground allowance (RoadStairRuns.SurfaceUnderGroundAllowed) refuses ground not read: a
    /// floor carrying the walk to its stair down, with a corner over ground not read (NaN), is not laid.</summary>
    [Fact]
    public void AFloorCarryingTheWalkToItsStairDownIsNotLaidOverGroundNotRead()
    {
        Assert.False(RoadStairRuns.SurfaceUnderGroundAllowed(14f, float.NaN));
        Assert.True(RoadStairRuns.SurfaceUnderGroundAllowed(14f, 14f + StairLayout.StepUp));
        Assert.False(RoadStairRuns.SurfaceUnderGroundAllowed(14f, 14f + StairLayout.StepUp + 0.01f));
        float Unread(float x, float z) => x <= -0.95f && z >= 7.9f && z <= 8.1f ? float.NaN : Falling(x, z);
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Falling);
        Assert.Equal(0, StairLayout.AddTopFloor(plan, Unread, Width, StairEnds.FloorEdge.Front).pieces);
        Assert.True(StairLayout.AddTopFloor(FourStairs(), Falling, Width, StairEnds.FloorEdge.Front).pieces > 0);
    }

    /// <summary>Flight, 2x2 landing, then the stair down: the four stairs' top over the landing
    /// falling away 0.6 m to the far corners of a floor off it (<see cref="Falling"/>), so no edge of that floor has both corners
    /// within a step: it does not land by its own edges. Laid with a stair down off its far edge, that stair is its exit
    /// (StairEnds.Exit's onward edge), landing by its low edge (TerminalExit.StepsDownOnto): where the stair down straight off
    /// the top does not fit (here: only a plan with a floor fits; back to back is tried first), the
    /// approach's finisher lays the floor then the stair down. The end reader walks off the stair
    /// down's low edge, and the railing leaves the stair down's edge open and rails the floor's sides over the ground.</summary>
    [Fact]
    public void AFloorThenAStairDownHasTheStairDownForItsExit()
    {
        Assert.False(StairEnds.Lands(new Vector2(0f, 8f), new Vector2(0f, 1f), 14f, Width, Falling));
        StairPlan plan = FourStairs();
        Assert.Equal(StairLayout.TopFinish.FloorThenDown, RoadStairRuns.FinishOverLedge(plan, Falling, Width, p => p.Pieces.Exists(q => q.Kind == StairPieceKind.Landing), TestRecord.Current));
        List<StairPiece> floors = plan.Pieces.FindAll(p => p.Kind == StairPieceKind.Landing);
        Assert.Equal(Lanes, floors.Count);
        Assert.All(floors, floor => Assert.True(Mathf.Abs(floor.Position.y - (14f - StairKit.Stone.FloorTop)) < 0.01f && Mathf.Abs(floor.Position.z - 9f) < 0.01f, $"floor at {floor.Position}"));
        StairLayout.TerminalExit down = StairLayout.Terminal(plan)!;
        Assert.True(down.Descending && down.StepsDownOnto(Falling));
        StairEnds.End top = RoadStairRuns.TopEnd(plan, Falling, TestRecord.Current)!;
        Assert.True(top.Verdict == StairEnds.Verdict.Ok && top.FloorsPast == Lanes && top.StairsPast == Lanes && StairEnds.Unfinished(top) == null, StairEnds.Line(top));

        var run = StairRun.FromPlan(new Vector2(0f, -1f), new Vector2(0f, 12f), StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        run.KeepsLocationRocks = true;
        List<StructurePiece> rails = StairRailingTests.Railing(run, StairKit.Stone, (i, k) => Falling(i, k), natural: Falling)
            .Where(p => p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab).ToList();
        bool RailedAt(float x, float z) => rails.Any(r => Vector2.Distance(new Vector2(r.Position.x, r.Position.z), new Vector2(x, z)) < 0.05f);
        Assert.False(RailedAt(0f, 10f));   // onto the stair down, open
        Assert.True(RailedAt(2f, 9f));     // its sides over the ground falling away
        Assert.True(RailedAt(-2f, 9f));
    }

    [Fact]
    public void ATopFloorIsLaidWhereTheGroundAtItsFarCornersIsWithinAStep()
    {
        // One rule for every top floor, read in one place (StairEnds.Lands): laid where the ground at its far corners, a
        // floor's size out from the top, is within a step of it. Here the landing falls three steps away under them: the
        // rule's stair down, not a floor, a road's and an approach's alike (back to back first).
        Assert.Equal(0, StairLayout.AddTopFloor(FourStairs(), Falling, Width).pieces);
        StairPlan plan = FourStairs();
        Assert.Equal(StairLayout.TopFinish.LandingThenDown, RoadStairRuns.FinishOverLedge(plan, Falling, Width, _ => true, TestRecord.Current));
        // Within a step under them: laid, level with the top.
        float Near(float x, float z) => z < 8f ? -50f : 14f - 0.75f * StairLayout.StepUp;
        plan = FourStairs();
        Assert.Equal(StairLayout.TopFinish.TopFloor, RoadStairRuns.FinishOverLedge(plan, Near, Width, _ => true, TestRecord.Current));
        List<StairPiece> floors = plan.Pieces.FindAll(p => p.Kind == StairPieceKind.Landing);
        Assert.Equal(Lanes, floors.Count);
        Assert.All(floors, floor => Assert.Equal(14f, floor.Position.y + StairKit.Stone.FloorTop, 2));
    }

    /// <summary>The height <see cref="OneSided"/>'s staircase stands on: its ground built dry (RoadWater.BuiltDry, the shallow line),
    /// as a wide staircase's square end landing's side is read for a way off on (StairRailing.EndRows).</summary>
    private const float Dry = RoadWater.ShallowLine;

    /// <summary>Four stairs north from (0, 0) at <see cref="Dry"/> + 10 m to their top at + 14 m at z = 8 (as <see cref="FourStairs"/>), and past it
    /// the ground level with the top on its right (+x from the staircase's side, within a step under it: half
    /// <see cref="StairLayout.StepUp"/>), <paramref name="left"/> under it on its left and 0.2 m more than a ledge
    /// (<see cref="StairRailing.LedgeDrop"/>) under it straight on past the top's square end landing's far edge (z = 12: a 4 m
    /// staircase's row is walked off straight on only, its side a way off as a whole side of the square, StairEnds.StraightOnOnly);
    /// far below before the top.</summary>
    private static float OneSided(int x, int z, float left)
    {
        float top = Dry + 14f, level = top - StairLayout.StepUp / 2f, half = RoadStairRuns.Width / 2f;
        // Level on both sides, the drop straight on starts at the first vertex past the room beyond the single row (a floor's
        // size and StairEnds.BeyondDepth), so that row is walked off; else past the square end landing.
        float drop = 8f + (left <= StairLayout.StepUp ? StairLayout.PieceRun + StairEnds.BeyondDepth + 1f : StairEnds.SquareEndDepth(RoadStairRuns.Width));
        return z < 8 ? Dry - 50f : x >= half ? level : x <= -half ? top - left
            : z >= drop ? top - StairRailing.LedgeDrop - 0.2f : level;
    }

    [Theory]
    [InlineData(StairRailing.LedgeDrop + 0.5f, true)]
    [InlineData(StairLayout.StepUp / 2f, false)] // level on both sides: one row, walked off straight on
    public void ATopWithTheGroundFallingOnOneSideGetsItsFloorOpenWhereItIsLevel(float left, bool leftRailed)
    {
        // In game: an approach's top stair at 5704.6,3590.9, the ground under the top floor's place falling away on one side
        // (0.4-0.7 m) and past it, level enough on the other, got no floor at all and could not be walked onto from the low
        // side; a 2x2 landing laid by hand fixed it. Laid now, level with the top: open where it is level, railed only where
        // the ground beside it stands more than a metre under it (StairRailing.LedgeDrop).
        Func<float, float, float> ground = (x, z) => BuriedPieces.MeshHeight(x, z, (i, k) => OneSided(i, k, left));
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), Dry + 10f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, ground);
        Assert.Equal(StairLayout.TopFinish.TopFloor, RoadStairRuns.FinishOverLedge(plan, ground, Width, _ => true, TestRecord.Current));
        // Level on both sides, its end row lands straight on (StairEnds.StraightOnOnly): one row, a floor a lane. Low on one
        // side, the row does not, and its square end landing is laid: as many rows as lanes. Level with the top either way.
        float half = Width / 2f, depth = leftRailed ? StairEnds.SquareEndDepth(Width) : StairLayout.PieceRun;
        var floors = plan.Pieces.Where(p => p.Kind == StairPieceKind.Landing).Select(p => p.Position).ToList();
        var want = new List<Vector3>();
        for (float z = 8f + StairLayout.PieceRun / 2f; z < 8f + depth; z += StairLayout.PieceRun)
            for (int l = 0; l < Lanes; l++)
                want.Add(new Vector3((l - (Lanes - 1) / 2f) * StairLayout.PieceRun, Dry + 14f - StairKit.Stone.FloorTop, z));
        Assert.True(floors.Count == want.Count && want.All(w => floors.Any(f => Vector3.Distance(f, w) < 0.01f)), $"floors at {string.Join(" ", floors)}");
        var run = StairRun.FromPlan(new Vector2(0f, -1f), new Vector2(0f, 8f + depth), Width, plan, StairKit.Stone);
        run.KeepsLocationRocks = true;
        // The railing the kit lays round its supports (the flight hangs over a drop here: the railing's fixture).
        List<StructurePiece> rails = StairRailingTests.Railing(run, StairKit.Stone, (i, k) => OneSided(i, k, left), natural: ground)
            .Where(p => p.Prefab is StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab).ToList();
        bool RailedAt(float x, float z) => rails.Any(r => Vector2.Distance(new Vector2(r.Position.x, r.Position.z), new Vector2(x, z)) < 0.05f);
        // The square's sides: its level side open, its low side railed over more than a metre. The single row's sides are no
        // way off (StairEnds.StraightOnOnly), but it sits flush with the ground all round: left unrailed (StairRailing.Ways.Flush;
        // WideStairEndOpeningTests.AFlushEndRowIsLeftUnrailed).
        for (float z = 8f + StairLayout.PieceRun / 2f; z < 8f + depth; z += StairLayout.PieceRun)
        {
            Assert.False(RailedAt(half, z));
            Assert.Equal(leftRailed, RailedAt(-half, z));
        }
        // Its far edge: the square's more than a ledge over the ground past it, railed; the single row's its way off, open.
        for (int l = 0; l < Lanes; l++)
            Assert.Equal(leftRailed, RailedAt((l - (Lanes - 1) / 2f) * StairLayout.PieceRun, 8f + depth));
    }

    [Fact]
    public void ATopWhoseCornersDisagreeWithinALedgeIsFinishedWithAReverseStairFirst()
    {
        // As above with the ground on the left within a ledge under the top (StairRailing.LedgeDrop - 0.1 m) and level on
        // the right: at 4 m the top's corners disagree (0.9 / 0.1 m), so the finisher tries the reverse stair first
        // (approved reverse-first order: reverse, then floor) and it fits: two stairs down off the top, one a lane, laid
        // back from the top's row (StairLayout.TopFinish.LandingThenDown), not a floor.
        const float left = StairRailing.LedgeDrop - 0.1f;
        Func<float, float, float> ground = (x, z) => BuriedPieces.MeshHeight(x, z, (i, k) => OneSided(i, k, left));
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), Dry + 10f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, ground);
        Assert.Equal(StairLayout.TopFinish.LandingThenDown, RoadStairRuns.FinishOverLedge(plan, ground, Width, _ => true, TestRecord.Current));
        var down = plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair && p.Position.z > 8f).ToList();
        Assert.Equal(Lanes, down.Count);
        Assert.All(down, p => Assert.Equal(Dry + 13f, p.Position.y, 2));
        Assert.DoesNotContain(plan.Pieces, p => p.Kind == StairPieceKind.Landing);
    }

    /// <summary>A flight north from (0, 0) at 10 m onto a flat whose lip is at z = 2.5 (depth into it z - 2.5): two stairs
    /// and a last piece, a floor or a third stair, centred 2.5 m inside the lip.</summary>
    private static StairPlan OntoTheFlat(StairPieceKind last) => StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f },
        StairKit.Stone, (x, z) => -50f, new[] { StairPieceKind.Stair, StairPieceKind.Stair, last });

    private static float Depth(Vector2 p) => Mathf.Max(0f, p.y - 2.5f);

    [Fact]
    public void AnApproachsLastFloorMayStandPastTheLipOntoTheLanding()
    {
        // The floor it finishes on stands past the lip onto the landing by up to its own depth (in game: a cave's approach at
        // 5708.8,3579.1 ended on a stair against the lip, with no floor to walk off it on); any other piece does not.
        Assert.False(RoadStairRuns.PastTheLip(OntoTheFlat(StairPieceKind.Landing), Depth));
        Assert.True(RoadStairRuns.PastTheLip(OntoTheFlat(StairPieceKind.Stair), Depth));
        // Nor further: the floor a whole floor deeper is past it.
        Assert.True(RoadStairRuns.PastTheLip(OntoTheFlat(StairPieceKind.Landing), p => Mathf.Max(0f, p.y - 0.5f)));
    }

    [Fact]
    public void ADescendingApproachsSunkFootIsSkippedAndItsFinishingFloorMayStandPastTheLip()
    {
        // A descending approach (Reversed) climbs from the landing (low z) up to the road (high z), so depth into the flat grows
        // toward smaller z (lip at z = 3.5: depth = max(0, 3.5 - z)).
        static float FootDepth(Vector2 p) => Mathf.Max(0f, 3.5f - p.y);
        StairPlan sunk = StairLayout.LayFlight(new Vector2(0f, 2f), 10f, new[] { 0f, 0f }, StairKit.Stone, (_, _) => -50f, down: true);
        // Sunk foot row sits at z = 1 (depth 2.5 > LipReach 2.0) and is not walked; walked stairs start at z = 3 (depth 0.5).
        Assert.False(RoadStairRuns.PastTheLip(sunk, FootDepth));

        // Finishing foot floor row at z = 1 (depth 2.5, back edge at z = 0 depth 3.5 <= LipReach + PieceRun = 4.0) is allowed.
        StairPlan floor = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f }, StairKit.Stone, (_, _) => -50f,
            new[] { StairPieceKind.Landing, StairPieceKind.Stair, StairPieceKind.Stair });
        floor.Reversed = true;
        Assert.False(RoadStairRuns.PastTheLip(floor, FootDepth));
        // A non-finishing stair row at the same depth (z = 1, depth 2.5 > LipReach) is still refused.
        StairPlan stair = StairLayout.LayFlight(new Vector2(0f, 0f), 10f, new[] { 0f, 0f, 0f }, StairKit.Stone, (_, _) => -50f,
            new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair });
        stair.Reversed = true;
        Assert.True(RoadStairRuns.PastTheLip(stair, FootDepth));
        // A finishing floor deeper than LipReach + PieceRun (edge at z = 0, lip at z = 4.5 -> depth 4.5 > 4.0) is refused.
        Assert.True(RoadStairRuns.PastTheLip(floor, p => Mathf.Max(0f, 4.5f - p.y)));
    }

    /// <summary>A Mountain cave placed before its roads (Fixtures/cave-approach-lip.txt): its record and the planning ground
    /// read from the game round its approach's top, ground not read far below.</summary>
    private static (PlacedLocationRecord record, Func<float, float, float> ground) CaveAtTheLip()
    {
        string[] lines = System.IO.File.ReadAllLines(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "cave-approach-lip.txt"));
        PlacedLocationRecord record = PlacedLocations.Read(string.Join("\n", lines.Where(l => !l.StartsWith("#") && !l.StartsWith("ground\t")))).Single();
        var heights = new System.Collections.Generic.Dictionary<(int, int), float>();
        foreach (string l in lines.Where(l => l.StartsWith("ground\t")))
        {
            string[] f = l.Split('\t');
            heights[(int.Parse(f[1]), int.Parse(f[2]))] = float.Parse(f[3], System.Globalization.CultureInfo.InvariantCulture);
        }
        float Vertex(int x, int z) => heights.TryGetValue((x, z), out float h) ? h : -1000f;
        return (record, (x, z) => BuriedPieces.MeshHeight(x, z, Vertex));
    }

    private static StairPiece Piece(StairPieceKind kind, string prefab, float x, float y, float z, float yaw) =>
        new() { Kind = kind, Prefab = prefab, Position = new Vector3(x, y, z), YawDegrees = yaw };

    /// <summary>A cave's approach as laid in game, from the road's end at 1578.1,6933.4: three stairs up onto a walkway of
    /// floors at 156.2 m, a stair up south onto the landing's lip at 157.2 m (its top at 1600.15,6920.23), and on past it a
    /// turn, a floor and a stair back down toward the cave's mouth.</summary>
    private static readonly StairPiece[] CaveApproach =
    {
        Piece(StairPieceKind.Stair, "stone_stair", 1577.996f, 153.226f, 6934.286f, 247.5f), Piece(StairPieceKind.Stair, "stone_stair", 1579.844f, 154.226f, 6935.051f, 247.5f),
        Piece(StairPieceKind.Filler, "stone_wall_2x1", 1581.230f, 154.726f, 6935.625f, 247.5f), Piece(StairPieceKind.Filler, "stone_wall_1x1", 1581.263f, 154.726f, 6936.087f, 292.5f),
        Piece(StairPieceKind.Stair, "stone_stair", 1582.457f, 155.226f, 6935.051f, 292.5f),
        Piece(StairPieceKind.Landing, "stone_floor_2x2", 1584.305f, 155.726f, 6934.286f, 112.5f), Piece(StairPieceKind.Landing, "stone_floor_2x2", 1586.153f, 155.726f, 6933.521f, 112.5f),
        Piece(StairPieceKind.Landing, "stone_floor_2x2", 1588.001f, 155.726f, 6932.755f, 112.5f), Piece(StairPieceKind.Landing, "stone_floor_2x2", 1589.542f, 155.726f, 6932.449f, 90f),
        Piece(StairPieceKind.Landing, "stone_floor_2x2", 1591.083f, 155.726f, 6932.143f, 112.5f), Piece(StairPieceKind.Landing, "stone_floor_2x2", 1592.931f, 155.726f, 6931.377f, 112.5f),
        Piece(StairPieceKind.Landing, "stone_floor_2x2", 1593.696f, 155.726f, 6930.612f, 157.5f), Piece(StairPieceKind.Landing, "stone_floor_2x2", 1594.462f, 155.726f, 6928.765f, 157.5f),
        Piece(StairPieceKind.Landing, "stone_floor_2x2", 1595.227f, 155.726f, 6926.917f, 157.5f), Piece(StairPieceKind.Landing, "stone_floor_2x2", 1595.992f, 155.726f, 6925.069f, 157.5f),
        Piece(StairPieceKind.Landing, "stone_floor_2x2", 1596.758f, 155.726f, 6924.304f, 112.5f), Piece(StairPieceKind.Landing, "stone_floor_2x2", 1598.606f, 155.726f, 6923.539f, 112.5f),
        Piece(StairPieceKind.Filler, "stone_wall_2x1", 1599.991f, 155.726f, 6922.965f, 292.5f), Piece(StairPieceKind.Filler, "stone_wall_2x1", 1600.147f, 155.726f, 6922.732f, 0f),
        Piece(StairPieceKind.Stair, "stone_stair", 1600.147f, 156.226f, 6921.232f, 0f),
        Piece(StairPieceKind.Filler, "stone_wall_2x1", 1600.147f, 156.726f, 6919.732f, 0f), Piece(StairPieceKind.Filler, "stone_wall_1x1", 1600.561f, 156.726f, 6919.525f, 45f),
        Piece(StairPieceKind.Landing, "stone_floor_2x2", 1599.147f, 156.726f, 6918.818f, 225f),
        Piece(StairPieceKind.Stair, "stone_stair", 1597.733f, 156.226f, 6917.404f, 225f),
    };

    /// <summary>
    /// The cave's approach (<see cref="CaveApproach"/>) laid as a 4 m staircase by the layout (StairLayout.LayFlight): its
    /// stairs and floors up to the floor past the lip on their headings, each a row of two, the recorded stair onto the lip
    /// (1600.147,156.226,6921.232, its top at 1600.15,157.23,6920.23) the right lane of the row onto the lip and the second
    /// lane on its left (east of it); and the stair back down off that floor, a flight of one row climbing back onto it. Its
    /// top is the floor's far edge, as the plan in game had it; <paramref name="kept"/> the pieces up to and including the
    /// stair row onto the lip.
    /// </summary>
    private static StairPlan CaveApproach4m(Func<float, float, float> ground, out int kept)
    {
        StairPiece[] walked = CaveApproach.Where(p => p.Kind != StairPieceKind.Filler).ToArray();
        StairPiece[] climb = walked.Take(walked.Length - 1).ToArray();
        var headings = climb.Select(p => p.Kind == StairPieceKind.Stair ? StairLayout.Wrap(p.YawDegrees + 180f) : p.YawDegrees).ToList();
        var kinds = climb.Select(p => p.Kind).ToList();
        StairPlan Lay(Vector2 foot, float height, Func<float, float, float> g) =>
            StairLayout.LayFlight(foot, height, headings, StairKit.Stone, g, kinds, Width);
        // The stair row onto the lip: its right lane.
        static Vector3 LipStair(StairPlan p) => p.Pieces.Where(q => q.Kind == StairPieceKind.Stair && Mathf.Abs(Mathf.DeltaAngle(q.YawDegrees, 0f)) < 0.1f)
            .OrderBy(q => Vector2.Dot(new Vector2(q.Position.x, q.Position.z), StairLayout.Right(180f))).Last().Position;
        Vector3 recorded = new(1600.147f, 156.226f, 6921.232f);
        StairPlan probe = Lay(new Vector2(0f, 0f), 0f, (x, z) => -1000f);
        Vector3 off = recorded - LipStair(probe);
        StairPlan plan = Lay(new Vector2(off.x, off.z), off.y, ground);
        Assert.True(Vector3.Distance(LipStair(plan), recorded) < 0.01f, $"stair onto the lip at {LipStair(plan)}");
        kept = plan.Pieces.FindLastIndex(q => q.Kind == StairPieceKind.Stair) + 1;
        // The stair back down, straight on off the floor past the lip.
        Vector2 edge = new(plan.End.x, plan.End.z), on = StairLayout.Forward(plan.EndHeading);
        StairPlan down = StairLayout.LayFlight(edge + on * StairLayout.PieceRun, plan.End.y - StairLayout.PieceRise,
            new[] { StairLayout.Wrap(plan.EndHeading + 180f) }, StairKit.Stone, ground, width: Width);
        plan.Pieces.AddRange(down.Pieces.Where(q => q.Kind == StairPieceKind.Stair));
        return plan;
    }

    /// <summary>
    /// An approach ends where it first steps onto the landing level with it (RoadStairRuns.StopAtTheLip): the cave's approach
    /// at 4 m (<see cref="CaveApproach4m"/>), on the cave's record and the ground read round it, is ended on the stair row onto
    /// the lip, the turn, the floor and the stair down past it gone, and finished there as the hand did in game (one floor on
    /// from the top stair at 1600.15,6919.23, level with the ground, nothing past it): one row of floors on from the top stair
    /// row, level with it and the ground, its right floor the one laid by hand.
    /// </summary>
    [Fact]
    public void AnApproachEndsWhereItFirstStepsOntoTheLandingLevelWithIt()
    {
        var (record, ground) = CaveAtTheLip();
        PlacedLocationShape shape = PlacedLocationShape.Of(record.Centre, record.Yaw, RoadStairRuns.FlatOf(record.Ops)!.Value, record.RockRadius, record.Rocks,
            ground, record.KeepSmallRocks, record.Root, record.Prefab);
        PlacedLocationShape.LandingRegion landing = shape.ConnectedLanding(ground, 1f);
        // The landing reaches the approach's side: the step off the top stair is onto it, a metre inside its lip.
        Vector2 off = new(1600.15f, 6919.73f);
        Assert.True(landing.Contains(off));
        Assert.True(RoadStairRuns.WithinLip(landing.Depth(off)));
        StairPlan plan = CaveApproach4m(ground, out int kept);
        Assert.True(plan.Pieces.Count > kept);
        Assert.True(RoadStairRuns.StopAtTheLip(plan, landing, Width, StairKit.Stone));
        // Ended on the top stair row: the turn, the floor and the stair down past it gone; its top a lane east of the recorded one.
        Assert.Equal(kept, plan.Pieces.Count);
        Vector2 toMiddle = -StairLayout.Right(180f) * (StairLayout.PieceRun / 2f);
        Vector3 top = new(1600.147f + toMiddle.x, 157.226f, 6920.232f + toMiddle.y);
        Assert.True(Vector3.Distance(plan.End, top) < 0.01f, $"top at {plan.End}");
        Assert.Equal(180f, plan.EndHeading, 1);
        // Finished there as the hand did: one row of floors on from the top stair row, level with it and the ground, nothing past it.
        int walked = plan.Pieces.Count(p => p.Kind != StairPieceKind.Support);
        Assert.Equal(StairLayout.TopFinish.TopFloor, RoadStairRuns.FinishOverLedge(plan, ground, Width, _ => true, TestRecord.Current));
        Assert.Equal(walked + Lanes, plan.Pieces.Count(p => p.Kind != StairPieceKind.Support));
        var floors = plan.Pieces.Where(p => p.Kind != StairPieceKind.Support).Skip(walked).ToList();
        Assert.All(floors, f => Assert.Equal(StairPieceKind.Landing, f.Kind));
        Assert.Contains(floors, f => Vector3.Distance(f.Position, new Vector3(1600.147f, 156.726f, 6919.232f)) < 0.01f);
    }

    [Fact]
    public void ALastRowOfFloorsWhoseWayOffStandsOverTheGroundPastEitherCornerBecomesAStairDown()
    {
        // A 4 m staircase's last row of floors is read at its far corners (StairEnds.Lands). Its end lands only straight on,
        // across its whole width: where the ground past either corner is more than a step and up to a ledge under it, the row
        // becomes the rule's stair down, whether or not the other corner is within a step. Here a row facing +x at 10 m, the
        // ground in steps (StairLayout.StepUp), so the rule holds whatever StepUp is set to.
        StairPlan Floors() => new() { Kit = StairKit.Stone.Name, LastRowPieces = 0, LastRowClearances = 0, LastRowPieceCount = Lanes, LastRowClearanceCount = 0,
            LastRowKind = StairPieceKind.Landing, LastRowStart = new Vector2(0f, 0f), LastRowHeading = 90f, LastRowHeight = 10f, Landings = Lanes,
            Pieces =
            {
                new StairPiece { Kind = StairPieceKind.Landing, Prefab = StairKit.Stone.Floor, Position = new Vector3(1f, 9.5f, -1f), YawDegrees = 90f },
                new StairPiece { Kind = StairPieceKind.Landing, Prefab = StairKit.Stone.Floor, Position = new Vector3(1f, 9.5f, 1f), YawDegrees = 90f },
            } };
        float BothSides(float x, float z) => 10f - StairLayout.StepUp * (x < 2f ? 1f : 1.6f + Mathf.Abs(z) * 0.25f);
        float OneSide(float x, float z) => 10f - StairLayout.StepUp * (x < 2f ? 1f : z < 0f ? 0.5f : 3.1f);
        foreach (var (ground, name) in new (Func<float, float, float>, string)[] { (BothSides, "both sides"), (OneSide, "one side") })
        {
            StairPlan plan = Floors();
            var column = new StairPiece { Kind = StairPieceKind.Support, Prefab = "stone_pillar", Position = new Vector3(-5f, 3f, 0f) };
            plan.Pieces.Add(column);   // sunk later for an earlier piece: stays
            Assert.True(StairLayout.StepDownTop(plan, ground, Width), $"{name}: kept a floor");
            Assert.Contains(column, plan.Pieces);
            Assert.DoesNotContain(plan.Pieces, p => p.Kind == StairPieceKind.Landing);
            // A stair per lane in the floors' own place: base 9 m, its high end at the floors' back edge, nothing laid beyond them.
            List<StairPiece> steps = plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair).OrderBy(p => p.Position.z).ToList();
            Assert.Equal(Lanes, steps.Count);
            Assert.All(steps, s => Assert.Equal(9f, s.Position.y, 3));
            Assert.All(steps, s => Assert.InRange(s.Position.x, 0.9f, 1.1f));
            Assert.Equal(new[] { -1f, 1f }, steps.Select(s => Mathf.Round(s.Position.z)));
            Assert.True(Vector3.Distance(new Vector3(2f, 9f, 0f), plan.End) < 0.001f, $"{name}: end {plan.End}");
        }
        // Stepped off within a step across the whole way off, it stays a floor.
        Assert.False(StairLayout.StepDownTop(Floors(), (x, z) => 10f - StairLayout.StepUp / 2f, Width));
        // A staircase ending on a stair is left alone.
        var onAStair = new StairPlan { Kit = StairKit.Stone.Name, LastRowPieces = 0, LastRowPieceCount = 0, LastRowClearances = 0,
            LastRowKind = StairPieceKind.Stair, LastRowHeading = 90f, LastRowHeight = 10f };
        Assert.False(StairLayout.StepDownTop(onAStair, (x, z) => 5f, 2f));
    }
}
