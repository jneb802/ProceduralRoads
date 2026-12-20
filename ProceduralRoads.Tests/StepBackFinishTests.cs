using System;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The approved overshoot step back (the owner's rule: "1-2 fewer stairs up and 1-2 more level floors", never a bare top
/// first; the finish table's last row before bare, StairLayout.FinishOrder): a top that is a floor laid off its last stair
/// steps back like one that is a stair, and a floor's or a stair down's case steps back where its own finishes are not kept.
/// It was tried on every approach top and laid on none, because its guard read the case at the top's own exit edge (the floor
/// past the top) and refused a floor top outright.
/// </summary>
[Collection("StairLayout")]
public class StepBackFinishTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public StepBackFinishTests() { RoadSpatialGrid.Clear(); StairStructures.Reset(); }
    public void Dispose() { RoadSpatialGrid.Clear(); StairStructures.Reset(); _scope.Dispose(); }

    private const float Run = StairLayout.PieceRun, Rise = StairLayout.PieceRise;

    /// <summary>The staircase's lanes: each of its rows that many pieces side by side (StairLanes).</summary>
    private static int Lanes => StairLayout.Lanes(RoadStairRuns.Width);

    /// <summary>A straight flight of <paramref name="stairs"/> rows climbing north from (0, 0, 0) as the layout lays it, each
    /// row its lanes side by side about x = 0.</summary>
    private static StairPlan Flight(int stairs)
    {
        var plan = new StairPlan { Kit = StairKit.Stone.Name, Reached = true, EndHeading = 0f, Width = RoadStairRuns.Width };
        for (int k = 0; k < stairs; k++)
            for (int lane = 0; lane < Lanes; lane++)
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair",
                    Position = new Vector3((lane - (Lanes - 1) / 2f) * Run, k * Rise, (k + 0.5f) * Run), YawDegrees = 180f });
        plan.Stairs = stairs * Lanes;
        plan.End = new Vector3(0f, stairs * Rise, stairs * Run);
        return plan;
    }

    /// <summary>The flight with the floor its search lays off its last stair (a top that is a floor), laid on ground level
    /// with it as the search saw it.</summary>
    private static StairPlan FlightWithItsFloor(int stairs)
    {
        StairPlan plan = Flight(stairs);
        Vector2 start = new Vector2(plan.End.x, plan.End.z);
        int row = plan.Pieces.Count;
        Assert.True(StairLayout.AddTopFloor(plan, (_, _) => stairs * Rise, RoadStairRuns.Width).pieces > 0);
        // As the layout search marks its last row: a floor row, its start, heading and height.
        plan.LastRowKind = StairPieceKind.Landing;
        plan.LastRowPieces = row;
        plan.LastRowPieceCount = plan.Pieces.Count - row;
        plan.LastRowStart = start;
        plan.LastRowHeading = plan.EndHeading;
        plan.LastRowHeight = stairs * Rise;
        return plan;
    }

    /// <summary>The ledge ground of the stair-end tests: it climbs with the flight to its fourth stair, stands level 4 rises up
    /// from 4 runs to 5.25 runs on, and falls away past it.</summary>
    private static float Ledge(float x, float z) =>
        z < 4f * Run ? z / Run * Rise : z <= 5.25f * Run ? 4f * Rise : 4f * Rise - (z - 5.25f * Run) / (1.75f * Run) * 0.5f;

    [Fact]
    public void AnOvershootingTopThatIsAFloorStepsBackToTheStairWhoseFloorLands()
    {
        StairPlan plan = FlightWithItsFloor(6);
        Assert.Equal(StairEnds.Case.StepBack, StairLayout.TopCase(plan, Ledge, RoadStairRuns.Width));
        StairLayout.TopFinish finish = StairLayout.FinishTop(plan, Ledge, RoadStairRuns.Width, StairCover.ApproachRefusal, _ => true, out _, down: true);
        Assert.Equal(StairLayout.TopFinish.StepBack, finish);
        Assert.Equal(4 * Lanes, plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair));
        AssertOneFloorRowAt(plan, 4f * Rise);
        Assert.Equal(new Vector3(0f, 4f * Rise, 4f * Run), plan.End);
    }

    /// <summary>One row of floors (the staircase's lanes) laid, its walking surface at <paramref name="height"/>.</summary>
    private static void AssertOneFloorRowAt(StairPlan plan, float height)
    {
        var floors = plan.Pieces.Where(p => p.Kind == StairPieceKind.Landing).ToList();
        Assert.Equal(Lanes, floors.Count);
        Assert.All(floors, floor => Assert.Equal(height, StairLayout.Footprint(floor).height, 3));
    }

    [Fact]
    public void AnOvershootingTopThatIsAFloorIsRefusedWhereNoFloorBackAlongTheFlightLands()
    {
        // Ground that climbs with the flight to its fourth stair and falls away in a cliff past it: no floor off any stair
        // back along it lands, and no stair down comes down onto the ground.
        static float Cliff(float x, float z) => z < 4f * Run ? z / Run * Rise : -20f;
        StairPlan plan = FlightWithItsFloor(6);
        int before = plan.Pieces.Count;
        StairLayout.TopFinish finish = StairLayout.FinishTop(plan, Cliff, RoadStairRuns.Width, StairCover.ApproachRefusal, _ => true, out _, down: true);
        Assert.Equal(StairLayout.TopFinish.None, finish);
        Assert.Equal(before, plan.Pieces.Count);
        Assert.Contains("no floor landing", StairLayout.LastStepBack);
    }

    [Fact]
    public void AStairDownsCaseStepsBackWhereItsOwnFinishesAreNotKept()
    {
        // The top, 6 rises up, stands 0.9 m over a terrace (a stair down's case: within a ledge). Everything laid past the top
        // (a stair down, a floor, more floors) is refused by the caller; a floor off the fifth stair lands on the terrace.
        static float Terrace(float x, float z) => z < 5f * Run ? z / Run * Rise : 5.1f;
        StairPlan plan = Flight(6);
        Assert.Equal(StairEnds.Case.Reverse, StairLayout.TopCase(plan, Terrace, RoadStairRuns.Width));
        Func<StairPlan, bool> nothingPastTheTop = p => p.Pieces.All(q => q.Position.z < 5.75f * Run);
        StairLayout.TopFinish finish = StairLayout.FinishTop(plan, Terrace, RoadStairRuns.Width, StairCover.ApproachRefusal, nothingPastTheTop, out _, down: true);
        Assert.Equal(StairLayout.TopFinish.StepBack, finish);
        Assert.Equal(5 * Lanes, plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair));
        AssertOneFloorRowAt(plan, 5f * Rise);
    }

    /// <summary>The flight with a top floor its search turned off its last stair (heading 45 off a flight heading 0), the turn's
    /// wedge laid before the floor and its first filler marked with the turn, as the layout lays a turned row (Emit).</summary>
    private static StairPlan FlightWithATurnedFloor(int stairs)
    {
        StairPlan plan = Flight(stairs);
        Vector2 start = new Vector2(plan.End.x, plan.End.z);
        int wedge = plan.Pieces.Count;
        plan.EndHeading = 45f;
        int row = plan.Pieces.Count + 1;
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Filler, Prefab = "stone_floor_2x2", YawDegrees = 0f, Turn = (2, false) });
        Assert.True(StairLayout.AddTopFloor(plan, (_, _) => stairs * Rise, RoadStairRuns.Width).pieces > 0);
        // The wedge level with the floor, at the stair's top edge.
        plan.Pieces[wedge].Position = new Vector3(0.5f, plan.Pieces[row].Position.y, stairs * Run + 0.5f);
        plan.LastRowKind = StairPieceKind.Landing;
        plan.LastRowPieces = row;
        plan.LastRowPieceCount = plan.Pieces.Count - row;
        plan.LastRowStart = start;
        plan.LastRowHeading = plan.EndHeading;
        plan.LastRowHeight = stairs * Rise;
        return plan;
    }

    [Fact]
    public void AnOvershootingTopFloorTurnedOffItsLastStairStepsBackWithItsOwnWedge()
    {
        // The wedge before a turned top floor is that floor's own turn, not a turn in the flight behind it: the step back takes
        // the floor and its wedge off and steps back along the straight flight to the stair whose floor lands.
        StairPlan plan = FlightWithATurnedFloor(6);
        StairLayout.TopFinish finish = StairLayout.FinishTop(plan, Ledge, RoadStairRuns.Width, StairCover.ApproachRefusal, _ => true, out _, down: true);
        Assert.Equal(StairLayout.TopFinish.StepBack, finish);
        Assert.Equal(4 * Lanes, plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair));
        Assert.DoesNotContain(plan.Pieces, p => p.Kind == StairPieceKind.Filler);
        AssertOneFloorRowAt(plan, 4f * Rise);
        Assert.Equal(new Vector3(0f, 4f * Rise, 4f * Run), plan.End);
    }

    /// <summary>A stair turned <paramref name="heading"/> off the top edge of the walked piece before it (base <paramref name="height"/>,
    /// that edge's middle at <paramref name="edge"/>), its turn's wedge laid just before it with its first filler marked, as the
    /// layout lays a turned row (Emit): the first stair of a new flight.</summary>
    private static Vector2 AddTurnedStair(StairPlan plan, Vector2 edge, float heading, float height)
    {
        float floorTop = StairKit.Of(plan.Kit).FloorTop;
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Filler, Prefab = "stone_floor_2x2", YawDegrees = 0f, Turn = (2, false),
            Position = new Vector3(edge.x + 0.5f, height - floorTop, edge.y + 0.5f) });
        Vector2 dir = new Vector2(Mathf.Sin(heading * Mathf.Deg2Rad), Mathf.Cos(heading * Mathf.Deg2Rad));
        Vector2 centre = edge + dir * (Run / 2f), right = new Vector2(dir.y, -dir.x);
        // A row of the staircase's lanes, its back edge's middle on the edge.
        for (int lane = 0; lane < Lanes; lane++)
        {
            Vector2 at = centre + right * ((lane - (Lanes - 1) / 2f) * Run);
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair",
                Position = new Vector3(at.x, height, at.y), YawDegrees = heading + 180f });
        }
        Vector2 top = edge + dir * Run;
        plan.End = new Vector3(top.x, height + Rise, top.y);
        plan.EndHeading = heading;
        return top;
    }

    [Fact]
    public void AnOvershootingTopStairTurnedOffTheFlightStepsBackWithItsWedgeAndFacesTheFlight()
    {
        // The top stair is the first of its flight, turned 45 off the straight flight below it, and stands over a cliff. Its turn
        // is the top's own: the step back takes the turned stair and its wedge off together and lays the floor off the flight's
        // last stair, facing the flight's heading (0), where it lands on the level ground.
        static float LevelThenCliff(float x, float z) => z < 4f * Run ? z / Run * Rise : z <= 5.25f * Run ? 4f * Rise : -20f;
        StairPlan plan = Flight(4);
        AddTurnedStair(plan, new Vector2(0f, 4f * Run), 45f, 4f * Rise);
        StairLayout.TopFinish finish = StairLayout.FinishTop(plan, LevelThenCliff, RoadStairRuns.Width, StairCover.ApproachRefusal, _ => true, out _, down: true);
        Assert.Equal(StairLayout.TopFinish.StepBack, finish);
        Assert.Equal(4 * Lanes, plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair));
        Assert.All(plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair), p => Assert.Equal(180f, p.YawDegrees));
        Assert.DoesNotContain(plan.Pieces, p => p.Kind == StairPieceKind.Filler);
        AssertOneFloorRowAt(plan, 4f * Rise);
        Assert.All(plan.Pieces.Where(p => p.Kind == StairPieceKind.Landing), floor => Assert.Equal(0f, StairLayout.Footprint(floor).heading, 3));
        Assert.Equal(0f, plan.EndHeading, 3);
        Assert.Equal(new Vector3(0f, 4f * Rise, 4f * Run), plan.End);
    }

    [Fact]
    public void AStepBackAcrossTheTopStairsOwnTurnStillStopsAtTheTurnBehindIt()
    {
        // Two turns: a straight flight of 3 (heading 0), one stair turned 45 off it, and the top stair turned to 90 off that.
        // The step back crosses the top's own turn and tries the floor off the 45 stair (over the cliff: no landing); the turn
        // behind it is the bound, though a floor off the straight flight's last stair would land on the level ground there.
        static float Pad(float x, float z) => FloatBits.Abs(x) <= 2.05f && z >= 3f * Run - 0.05f && z <= 4f * Run + 0.05f ? 3f * Rise : -20f;
        StairPlan plan = Flight(3);
        Vector2 edge = AddTurnedStair(plan, new Vector2(0f, 3f * Run), 45f, 3f * Rise);
        AddTurnedStair(plan, edge, 90f, 4f * Rise);
        Assert.True(StairEnds.Lands(new Vector2(0f, 3f * Run), new Vector2(0f, 1f), 3f * Rise, RoadStairRuns.Width, Pad));
        int before = plan.Pieces.Count;
        Assert.False(StairLayout.StepBack(plan, Pad, RoadStairRuns.Width, out _));
        Assert.Equal(before, plan.Pieces.Count);
        Assert.Equal("stepped back 1 stair(s) to a turn, no floor landing", StairLayout.LastStepBack);
    }
}
