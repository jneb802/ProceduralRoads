using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The finish order of a proud top and of a foot (StairLayout.FinishTop, StairLayout.FinishFoot, the one owner): back to back
/// before a landing ("floor -> stair down in place (back to
/// back) -> floor + stair down -> step back -> bare"). A tower's approach top, its last stair's walk 0.75 and 0.32 m
/// over the ground at the far corners of a floor off it, is finished back to back rather than with a floor and a stair down off it
/// aimed well onto the landing: a stair down straight off the stair comes down onto the ground there. Where the stair down in place
/// fits it is laid; where it does not, the floor and a stair down still are.
/// </summary>
[Collection("StairLayout")]
public class BackToBackFinishTests
{
    /// <summary>The tower's top, read in game: four stairs north from (0, 0) at 67.35 m, their walk's top 71.35 m at z = 8;
    /// past it the ground across the floor's far corners at 70.60 m (left) and 71.03 m (right), 0.75 and 0.32 m under the
    /// top (the end rule's stair down, StairEnds.Case.Reverse); far below under the flight.</summary>
    private static float Tower(float x, float z) => z < 8f ? -50f : 70.815f + 0.215f * Mathf.Clamp(x, -1f, 1f);

    private static StairPlan TowerTop() => StairLayout.LayFlight(new Vector2(0f, 0f), 67.35f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Tower);

    private static bool HasFloor(StairPlan p) => p.Pieces.Exists(q => q.Kind == StairPieceKind.Landing);

    [Fact]
    public void AProudTopWhereBothFinishesFitIsFinishedBackToBack()
    {
        Assert.Equal(StairEnds.Case.Reverse, StairLayout.TopCase(TowerTop(), Tower, 2f));
        // The floor and a stair down off it fits here (the finish laid in game).
        StairPlan landing = TowerTop();
        Assert.Equal(StairLayout.TopFinish.FloorThenDown, RoadStairRuns.FinishOverLedge(landing, Tower, 2f, HasFloor, TestRecord.Current));
        // Both fitting, the stair down straight off the last stair is laid, no floor between them.
        StairPlan plan = TowerTop();
        int stairs = plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair);
        Assert.Equal(StairLayout.TopFinish.LandingThenDown, RoadStairRuns.FinishOverLedge(plan, Tower, 2f, _ => true, TestRecord.Current));
        Assert.False(HasFloor(plan));
        Assert.Equal(stairs + 1, plan.Pieces.Count(p => p.Kind == StairPieceKind.Stair));
        StairLayout.TerminalExit down = StairLayout.Terminal(plan)!;
        Assert.True(down.Descending && down.StepsDownOnto(Tower));
        StairEnds.End top = RoadStairRuns.TopEnd(plan, Tower, TestRecord.Current)!;
        Assert.True(top.Verdict == StairEnds.Verdict.Ok && top.FloorsPast == 0 && top.StairsPast == 1 && StairEnds.Unfinished(top) == null, StairEnds.Line(top));
    }

    /// <summary>The tower's top with a lip at its exit edge (<paramref name="lip"/> over the top's walk for the first half metre
    /// past it), the rest as <see cref="Tower"/>.</summary>
    private static Func<float, float, float> Lipped(float lip) => (x, z) => z >= 8f && z < 8.5f ? 71.35f + lip : Tower(x, z);

    /// <summary>A stair down back to back off a top whose exit edge stands in a lip of the bank comes down onto the ground where
    /// that edge is no more than a step under it (TerminalExit.StepsDownOnto's high edge read by the one walk-under
    /// allowance, RoadStairRuns.SurfaceUnderGroundAllowed, as the flight up to that same edge is): finished back to back, not
    /// a floor and a stair down 2 m further on. Past a step it is not finished back to back. The
    /// high edge is not read at a centimetre: a mountain cave's top 0.15 m under its rim is finished back to back, not by a floor
    /// and a stair down 4 m onto its landing.</summary>
    [Theory]
    [InlineData(0.15f, true)]
    [InlineData(0.25f, false)]
    public void AStairDownBackToBackTakesItsHighEdgeAStepUnderTheGround(float lip, bool backToBack)
    {
        var ground = Lipped(lip);
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 67.35f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, ground);
        StairLayout.TopFinish finish = RoadStairRuns.FinishOverLedge(plan, ground, 2f, _ => true, TestRecord.Current);
        Assert.Equal(backToBack, finish == StairLayout.TopFinish.LandingThenDown);
        if (backToBack) Assert.False(HasFloor(plan));
    }

    [Fact]
    public void AProudTopWhereBackToBackDoesNotFitIsFinishedWithTheFloorAndAStairDown()
    {
        // The stair down in place is tried first and refused (here: nothing may stand within 2 m past the top but a floor),
        // then the floor and a stair down off it is laid.
        var seen = new List<bool>();
        bool Fits(StairPlan p) { seen.Add(HasFloor(p)); return !p.Pieces.Exists(q => q.Kind == StairPieceKind.Stair && q.Position.z > 8f && q.Position.z < 10f); }
        StairPlan plan = TowerTop();
        Assert.Equal(StairLayout.TopFinish.FloorThenDown, RoadStairRuns.FinishOverLedge(plan, Tower, 2f, Fits, TestRecord.Current));
        Assert.True(seen.Count >= 2 && !seen[0], "back to back not tried first: " + string.Join(",", seen));
        Assert.True(seen[seen.Count - 1]);
        Assert.Single(plan.Pieces, p => p.Kind == StairPieceKind.Landing);
        StairEnds.End top = RoadStairRuns.TopEnd(plan, Tower, TestRecord.Current)!;
        Assert.True(top.Verdict == StairEnds.Verdict.Ok && top.FloorsPast == 1 && top.StairsPast == 1 && StairEnds.Unfinished(top) == null, StairEnds.Line(top));
    }

    /// <summary>A foot with no road past it at (0, 60, 0), four stairs climbing north from it; out back from it (south) the
    /// ground the tower's top stood over, mirrored: 0.75 and 0.32 m under the foot at a floor's far corners.</summary>
    private static float Foot(float x, float z) => z >= 0f ? 60f + z * 0.5f - 0.05f : 60f - 0.535f + 0.215f * Mathf.Clamp(x, -1f, 1f);

    private static StairPlan FootFlight()
    {
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 60f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Foot);
        plan.Foot ??= new Vector3(0f, 60f, 0f);
        return plan;
    }

    private static bool FloorOut(StairPlan p) => p.Pieces.Exists(q => q.Kind == StairPieceKind.Landing && q.Position.z < 0f);

    /// <summary>The staircase's lanes: a floor row is that many floors side by side.</summary>
    private static int Lanes => StairLayout.Lanes(RoadStairRuns.Width);

    [Fact]
    public void AFootWhereBothFinishesFitIsFinishedBackToBack()
    {
        Assert.Contains(StairEnds.Case.Reverse, StairLayout.FootCases(FootFlight(), Foot, RoadStairRuns.Width));
        // The floor and stairs on down off it fits here.
        StairPlan landing = FootFlight();
        Assert.Equal(StairLayout.FootFinish.FloorThenDown, StairLayout.FinishFoot(landing, Foot, RoadStairRuns.Width, FloorOut,
            p => RoadStairRuns.FootFinished(p, Foot, TestRecord.Current)));
        // Both fitting, the stair on down in place.
        StairPlan plan = FootFlight();
        Assert.Equal(StairLayout.FootFinish.DownInPlace, StairLayout.FinishFoot(plan, Foot, RoadStairRuns.Width, _ => true,
            p => RoadStairRuns.FootFinished(p, Foot, TestRecord.Current)));
        Assert.DoesNotContain(plan.Pieces, p => p.Kind == StairPieceKind.Landing);
        Assert.True(plan.Foot!.Value.y < 60f - 0.5f, $"foot at {plan.Foot}");
    }

    [Fact]
    public void AFootWhereBackToBackDoesNotFitIsFinishedWithTheFloorAndAStairDown()
    {
        var seen = new List<bool>();
        bool Fits(StairPlan p) { bool floor = FloorOut(p); seen.Add(floor); return floor; }
        StairPlan plan = FootFlight();
        Assert.Equal(StairLayout.FootFinish.FloorThenDown, StairLayout.FinishFoot(plan, Foot, RoadStairRuns.Width, Fits,
            p => RoadStairRuns.FootFinished(p, Foot, TestRecord.Current)));
        Assert.True(seen.Count >= 2 && !seen[0], "back to back not tried first: " + string.Join(",", seen));
        // One row of floors.
        Assert.Equal(Lanes, plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing));
    }

    /// <summary>A foot with no road past it at (0, 60, 0), four stairs climbing north from it; out back from it (south) level
    /// ground at the foot's height (the end rule's floor).</summary>
    private static float LevelFoot(float x, float z) => z >= 0f ? 60f + z * 0.5f - 0.05f : 60f;

    /// <summary>One finish table for a top and a foot (StairLayout.FinishOrder): a foot whose
    /// end rule's case is a floor gets its floor laid, as a top's does (a top in a floor's case: StairLayout.FinishCase's
    /// floor), not left bare; and the foot's order is the top's by case, the step back left out.</summary>
    [Fact]
    public void AFootInAFloorsCaseGetsItsFloorAsATopDoes()
    {
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 60f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, LevelFoot);
        plan.Foot ??= new Vector3(0f, 60f, 0f);
        Assert.Equal(StairEnds.Case.Floor, StairLayout.FootCases(plan, LevelFoot, RoadStairRuns.Width)[0]);
        Assert.Equal(StairLayout.FootFinish.Floor, StairLayout.FinishFoot(plan, LevelFoot, RoadStairRuns.Width, _ => true,
            p => RoadStairRuns.FootFinished(p, LevelFoot, TestRecord.Current)));
        Assert.Equal(Lanes, plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing && p.Position.z < 0f));
        // A foot runs its case's own rows, as a top does, the step back left out (none for a short case).
        foreach (StairEnds.Case rule in new[] { StairEnds.Case.Floor, StairEnds.Case.Reverse })
            Assert.Equal(StairLayout.FinishOrder(rule, foot: false).Where(t => t != StairLayout.Try.StepBack).ToArray(),
                StairLayout.FinishOrder(rule, foot: true));
        Assert.Equal(new[] { StairLayout.Try.DownInPlace, StairLayout.Try.FloorThenDown, StairLayout.Try.FloorsOn },
            StairLayout.FinishOrder(StairEnds.Case.Reverse, foot: true));
        // A step back's case: the step back goes at a foot, its more floors on stay, last.
        Assert.Equal(new[] { StairLayout.Try.DownInPlace, StairLayout.Try.FloorThenDown, StairLayout.Try.FloorsOn },
            StairLayout.FinishOrder(StairEnds.Case.StepBack, foot: true));
        Assert.Empty(StairLayout.FinishOrder(StairEnds.Case.Short, foot: true));
    }

    /// <summary>A foot with no road past it at (0, 53, 0), four stairs climbing north from it; out back from it (south) a ditch
    /// across its first floor's far edge, then level ground at the foot's height: the shape of the foot at (-6377.2, 53.00,
    /// -3904.0) on the test world (cases StepBack, Short), finished by more floors on before a foot ran its case's rows.</summary>
    private static float DitchFoot(float x, float z) => z >= 0f ? 53f + z * 0.5f - 0.05f : z > -3.5f && z < -0.5f ? 49f : 53f;

    /// <summary>A foot in a step back's case keeps the step back's more floors on (a foot
    /// runs the top's rows by case, the step back left out at a foot but not its more floors on). Where no stair down onto
    /// the ditch is kept (as at the foot at -6377.2,-3904.0 on the test world: its stairs down and floor then down were not), more
    /// level floors out over it to the ground past it are; with the step back's row left out whole that foot had no finish.</summary>
    [Fact]
    public void AFootInAStepBacksCaseKeepsItsMoreFloorsOn()
    {
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 53f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, DitchFoot);
        plan.Foot ??= new Vector3(0f, 53f, 0f);
        Assert.Equal(StairEnds.Case.StepBack, StairLayout.FootCases(plan, DitchFoot, RoadStairRuns.Width)[0]);
        Assert.Equal(StairLayout.FootFinish.FloorsOn, StairLayout.FinishFoot(plan, DitchFoot, RoadStairRuns.Width, NoStairDown,
            p => RoadStairRuns.FootFinished(p, DitchFoot, TestRecord.Current)));
        Assert.True(plan.Pieces.Count(p => p.Kind == StairPieceKind.Landing && p.Position.z < 0f) >= 2);
    }

    /// <summary>A finish kept only where no stair is laid below the foot (the stairs down not kept, as at the site).</summary>
    private static bool NoStairDown(StairPlan p) => p.Pieces.First(q => q.Kind != StairPieceKind.Support).Kind != StairPieceKind.Stair;

    /// <summary>One finish table for every end: the table's head rows
    /// (StairLayout.EndHead) are tried before any case's row and are none of them a case's row. A road's top: the met row
    /// alone, first, its extra floor rows trimmed to its landing row where met (the
    /// carry's trim is part of the met row). A foot: the carry (RoadStairRuns.CarryRoadOntoStairs), then the met row
    /// (left as laid where its road meets it; a deck flight's end, up or down, by the same rows).</summary>
    [Fact]
    public void TheMetRowHeadsATopAndTheCarryThenTheMetRowAFoot()
    {
        Assert.Equal(new[] { StairLayout.Try.Met }, StairLayout.EndHead(foot: false));
        Assert.Equal(new[] { StairLayout.Try.Carry, StairLayout.Try.Met }, StairLayout.EndHead(foot: true));
        foreach (StairEnds.Case rule in Enum.GetValues(typeof(StairEnds.Case)))
            foreach (bool foot in new[] { false, true })
                Assert.DoesNotContain(StairLayout.FinishOrder(rule, foot), t => StairLayout.EndHead(foot).Contains(t));
    }
}
