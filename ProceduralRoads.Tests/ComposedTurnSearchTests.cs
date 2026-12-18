using System;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// The composed turns (StairLayout.Gallery): the search turns only by the gallery's two moves, the 90 off a square floor's side and
/// the small turn, 180 as 90 + 90, either carrying a small turn.
/// </summary>
public class ComposedTurnSearchTests
{
    private readonly ITestOutputHelper _out;
    public ComposedTurnSearchTests(ITestOutputHelper output) { _out = output; }

    /// <summary>A gully too narrow to curve round.</summary>
    private static float WideGully(float x, float z) => z + (Math.Abs(x) > 12f ? 50f : 0f);

    private static StairPlan Lay(Func<float, float, float> ground, Vector2 to, float width) =>
        StairLayout.Build(new Vector2(0, 0), to, ground, width: width);

    private string Describe(StairPlan plan, float width)
    {
        StairRun run = StairRun.FromPlan(new Vector2(0, 0), new Vector2(plan.End.x, plan.End.z), width, plan);
        return string.Join(", ", StairTurns.Of(run).Select(t => $"{t.Kind} {t.Degrees:0.#}"));
    }

    [Fact]
    public void AGullyIsClimbedWithoutASwitchbackNode()
    {
        const float width = 4f;
        StairPlan plan = Lay(WideGully, new Vector2(0, 16), width);
        _out.WriteLine($"composed: reached {plan.Reached} {plan.Reason} switchbacks {plan.Switchbacks} turns {plan.Turns}: {Describe(plan, width)}");
        Assert.True(plan.Reached, plan.Reason);
        Assert.Equal(0, plan.Switchbacks);
    }

    /// <summary>No stair pivots on a floor's corner by more than the small turn: every turn off a floor is a small turn or
    /// leaves a square's side (the 90, plus a small turn).</summary>
    [Fact]
    public void EveryTurnOffAFloorIsSmallOrOffASquaresSide()
    {
        const float width = 4f;
        Func<float, float, float> ground = (x, z) => 0.6f * z + 0.25f * x + (Math.Abs(x) > 14f ? 60f : 0f);
        StairPlan plan = Lay(ground, new Vector2(6, 22), width);
        _out.WriteLine($"composed: reached {plan.Reached} {plan.Reason} turns {plan.Turns}: {Describe(plan, width)}");
        Assert.True(plan.Reached, plan.Reason);
        Assert.Equal(0, plan.Switchbacks);
    }

    /// <summary>Every road staircase is laid two lanes wide, 4 m, and a plan keeps the width it was laid at.</summary>
    [Fact]
    public void RoadStaircasesAreLaidFourMetresWide()
    {
        Assert.Equal(4f, RoadStairRuns.Width);
        StairPlan wide = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 12), (x, z) => 0.5f * z, width: RoadStairRuns.Width);
        Assert.True(wide.Reached, wide.Reason);
        Assert.Equal(4f, RoadStairRuns.WidthOf(wide));
    }

    /// <summary>The 90's move off a square: the flight's back edge on the square's side, and with a small turn its first stair
    /// pivots on that side's inside corner, its wedge directly at the side (no straight stair between).</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void OffASquaresSideTheFlightStartsOnTheSideAndTurnsAtIt(int turn)
    {
        const float width = 4f;
        // A square ending on (0, width) walking north: its right side is the line x = width / 2.
        var (start, pivot, side, heading) = StairLayout.OffSide(new Vector2(0f, width), 0f, 1, turn, width);
        Assert.Equal(90f, side, 3);
        Assert.Equal(90f + turn * StairLayout.HeadingStep, heading, 3);
        if (turn == 0) { Assert.Equal(width / 2f, start.x, 3); Assert.Equal(width / 2f, start.y, 3); return; }
        // Turned right off heading east: the inside corner is the side's south end (x = width/2, z = 0).
        Assert.Equal(width / 2f, pivot.x, 3);
        Assert.Equal(0f, pivot.y, 3);
    }
}
