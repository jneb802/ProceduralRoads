using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A 4 m stair ends in a 4 m straight opening: a 4 m approach stopped at its
/// landing's lip (RoadStairRuns.StopAtTheLip) is cut back to a whole row and its top floor is laid off the row's middle
/// (StairLayout.RowExit), never one lane of the row (a 2 m neck, with the 4 m top floor centred on the kept lane,
/// a metre off the flight). A lane's joining piece is measured from its own lane's end (RoadStairRuns.JoinsAt).
/// </summary>
public sealed class TopJoinTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public void Dispose() { _scope.Dispose(); }

    private const float Width = 4f;

    /// <summary>The ground: a slope up north under the flight (half a metre a metre), level at 4 m from z = 7.5 on, the
    /// landing.</summary>
    private static float Ground(float x, float z) => z >= 7.5f ? 4f : z * 0.5f;

    /// <summary>A 4 m stone flight heading north (0 degrees), its lanes at x = -1 and +1, five rows: row r's back edge at z = 2r,
    /// its base at r m; each row's lanes laid left then right, as StairLayout.AddRow lays them. Its row 3 exits at z = 8,
    /// 4 m up, onto the landing's lip; row 4 overshoots onto the landing.</summary>
    private static StairPlan Flight()
    {
        var plan = new StairPlan { Kit = "stone", Reached = true, StartHeading = 0f, EndHeading = 0f, End = new Vector3(0f, 5f, 10f) };
        for (int r = 0; r < 5; r++)
            foreach (float x in new[] { -1f, 1f })
                // A stair's yaw faces back down its climb; its origin is its footprint's middle.
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(x, r, 2f * r + 1f), YawDegrees = 180f });
        plan.Stairs = 10;
        return plan;
    }

    /// <summary>The landing: level ground from z = 8 to 14, x -6 to 6, its lip along z = 8 facing south (down the flight).</summary>
    private static PlacedLocationShape.LandingRegion Landing()
    {
        var cells = new HashSet<(int, int)>();
        var lip = new List<(Vector2, Vector2)>();
        for (int x = -6; x <= 6; x++)
            for (int z = 8; z <= 14; z++)
            {
                cells.Add((x, z));
                if (z == 8) lip.Add((new Vector2(x, z), new Vector2(0f, -1f)));
            }
        return new PlacedLocationShape.LandingRegion(new List<(Vector2, float)> { (new Vector2(0f, 11f), 4f) }, cells, lip, Ground);
    }

    private static List<StairPiece> Walked(StairPlan plan, StairPieceKind kind) =>
        plan.Pieces.Where(p => p.Kind == kind && !p.Sunk).ToList();

    [Fact]
    public void A_4m_approach_stopped_at_the_lip_ends_on_a_whole_row_and_its_top_floor_opens_4m_straight_on_the_flight()
    {
        StairPlan plan = Flight();
        Assert.True(RoadStairRuns.StopAtTheLip(plan, Landing(), Width, StairKit.Stone));
        // Cut back to row 3, both its lanes kept: no 2 m neck.
        List<StairPiece> stairs = Walked(plan, StairPieceKind.Stair);
        Assert.Equal(8, stairs.Count);
        foreach (var row in stairs.GroupBy(p => Mathf.RoundToInt(p.Position.y)))
            Assert.Equal(new[] { -1f, 1f }, row.Select(p => p.Position.x).OrderBy(x => x).ToArray());
        // The end is the row's exit middle, on the axis, 4 m up at z = 8, straight on.
        Assert.Equal(0f, plan.End.x, 3);
        Assert.Equal(8f, plan.End.z, 3);
        Assert.Equal(4f, plan.End.y, 3);
        Assert.Equal(0f, plan.EndHeading, 3);
        // The top's floor (the end rule's, StairLayout.AddTopFloor): one row the staircase's width, centred on the flight's
        // axis, straight on (its heading the flight's), its back edge on the last row's exit edge.
        Assert.True(StairLayout.AddTopFloor(plan, Ground, Width).pieces > 0);
        List<StairPiece> floors = Walked(plan, StairPieceKind.Landing);
        Assert.Equal(new[] { -1f, 1f }, floors.Select(p => p.Position.x).OrderBy(x => x).Select(x => (float)Math.Round(x, 3)).ToArray());
        foreach (StairPiece floor in floors)
        {
            var (back, heading, across, depth, height) = StairLayout.Footprint(floor);
            Assert.Equal(0f, heading, 3);
            Assert.Equal(8f, back.y, 3);
            // The walk rule (StairLayout.Walkable, 0.2 m StepUp): the floor is level with the stair row's top.
            Assert.True(StairLayout.Walkable(height, plan.End.y));
        }
        // The opening is 4 m: the floor row's outer edges at x = -2 and +2, the flight's.
        Assert.Equal(-2f, floors.Min(p => p.Position.x) - 1f, 3);
        Assert.Equal(2f, floors.Max(p => p.Position.x) + 1f, 3);
    }

    /// <summary>A 4 m flight of <paramref name="rows"/> rows heading north, as <see cref="Flight"/> lays them, with its own
    /// accounting as emitted (StairLayout.Emit: <see cref="StairPlan.Rise"/> per row, <see cref="StairPlan.Stairs"/> per piece).</summary>
    private static StairPlan Counted(int rows, float width = Width)
    {
        var plan = new StairPlan { Kit = "stone", Reached = true, StartHeading = 0f, EndHeading = 0f, Width = width, End = new Vector3(0f, rows, 2f * rows) };
        for (int r = 0; r < rows; r++)
            foreach (float x in new[] { -1f, 1f })
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(x, r, 2f * r + 1f), YawDegrees = 180f });
        plan.Stairs = StairLayout.Lanes(width) * rows;
        plan.Rise = rows * StairLayout.PieceRise;
        plan.WalkedLength = rows * StairLayout.PieceRun;
        return plan;
    }

    [Fact]
    public void A_4m_approach_cut_at_the_lip_keeps_its_true_climb_and_is_not_read_as_under_a_players_height()
    {
        // Three rows up to a landing 2 m up (its lip at z = 4): the top row overshoots onto it and is cut, the approach
        // climbs 2 m, a player's height and more (RoadRockPolicy.PlayerHeight): it is built.
        float Ground2(float x, float z) => z >= 3.5f ? 2f : z * 0.5f;
        var cells = new HashSet<(int, int)>();
        var lip = new List<(Vector2, Vector2)>();
        for (int x = -6; x <= 6; x++)
            for (int z = 4; z <= 10; z++)
            {
                cells.Add((x, z));
                if (z == 4) lip.Add((new Vector2(x, z), new Vector2(0f, -1f)));
            }
        var landing = new PlacedLocationShape.LandingRegion(new List<(Vector2, float)> { (new Vector2(0f, 7f), 2f) }, cells, lip, Ground2);
        StairPlan plan = Counted(3);
        Assert.True(RoadStairRuns.StopAtTheLip(plan, landing, Width, StairKit.Stone));
        Assert.Equal(4, plan.Stairs);
        Assert.Equal(2f, plan.End.y, 3);
        Assert.Equal(2f, plan.Rise, 3);
        Assert.Equal(4f, plan.WalkedLength, 3);
        Assert.False(RoadStairRuns.ClimbsUnderAPlayer(plan));
    }

    [Fact]
    public void TrimAbove_takes_a_wide_staircases_climb_and_walk_off_by_the_row()
    {
        const float width = Width;
        // Above: the top row (two pieces) off a five-row 4 m flight takes one metre of climb and one piece run of walk.
        int lanes = StairLayout.Lanes(width);
        StairPlan above = Counted(5, width);
        Assert.Equal(lanes, StairLayout.TrimAbove(above, 4 * lanes - 1, false, StairKit.Stone, width));
        Assert.Equal(4 * lanes, above.Stairs);
        Assert.Equal(4f, above.Rise, 3);
        Assert.Equal(8f, above.WalkedLength, 3);
    }

    /// <summary>A 4 m flight in a bank (the ground over its treads), cut back above a row (StairLayout.TrimAbove, as a top
    /// stepped back or stopped at a lip), keeps the cuts under the row it keeps: every cut the same flight built a row short
    /// makes under its top row's lanes.</summary>
    [Fact]
    public void A_wide_flight_cut_back_above_a_row_keeps_that_rows_cuts()
    {
        const float width = Width;
        static float Bank(float x, float z) => 40.3f + z / 2f;
        StairPlan whole = StairLayout.LayFlight(new Vector2(0f, 0f), 40f, new[] { 0f, 0f, 0f, 0f, 0f }, StairKit.Stone, Bank, width: width);
        StairPlan shorter = StairLayout.LayFlight(new Vector2(0f, 0f), 40f, new[] { 0f, 0f, 0f, 0f }, StairKit.Stone, Bank, width: width);
        int row = whole.Pieces.FindLastIndex(p => p.Kind == StairPieceKind.Stair && Mathf.Abs(p.Position.y - 43f) < 0.01f);
        Assert.True(StairLayout.TrimAbove(whole, row, false, StairKit.Stone, width) > 0);
        var top = shorter.Pieces.Where(p => p.Kind == StairPieceKind.Stair && Mathf.Abs(p.Position.y - 43f) < 0.01f).ToList();
        Assert.Equal(StairLayout.Lanes(width), top.Count);
        var want = shorter.Cuts.Where(c => top.Any(p => StairLayout.CutUnder(p, c))).ToList();
        Assert.NotEmpty(want);
        foreach (Vector3 c in want)
            Assert.True(whole.Cuts.Any(k => Mathf.Abs(k.x - c.x) < 0.01f && Mathf.Abs(k.z - c.z) < 0.01f && Mathf.Abs(k.y - c.y) < 0.01f),
                System.FormattableString.Invariant($"the cut at ({c.x:F2}, {c.y:F2}, {c.z:F2}) under the row kept is gone"));
    }

    [Fact]
    public void TrimBelow_takes_a_wide_staircases_climb_and_walk_off_by_the_row()
    {
        const float width = Width;
        // Below, the mirror: the bottom row the same.
        int lanes = StairLayout.Lanes(width);
        StairPlan below = Counted(5, width);
        Assert.Equal(lanes, StairLayout.TrimBelow(below, 1f, StairKit.Stone, width));
        Assert.Equal(4 * lanes, below.Stairs);
        Assert.Equal(4f, below.Rise, 3);
        Assert.Equal(8f, below.WalkedLength, 3);
    }

    [Fact]
    public void RowExit_reads_a_lane_as_its_row_at_a_staircases_own_lane_count()
    {
        StairPlan plan = Flight();
        var row = StairLayout.RowExit(plan, 6, Width, out int last);
        Assert.Equal(7, last);
        Assert.Equal(0f, row.edge.x, 3);
        Assert.Equal(8f, row.edge.y, 3);
        Assert.Equal(4f, row.surface, 3);
        // One stair wide: the piece's own.
        StairLayout.RowExit(plan, 6, 2f, out last);
        Assert.Equal(6, last);
    }

    [Fact]
    public void A_lanes_joining_piece_is_measured_from_its_own_lanes_end()
    {
        // A 4 m staircase's end at the origin heading north: a lane piece 3.2 m along its lane, a metre off the axis.
        Vector2 end = new Vector2(0f, 0f), lane = new Vector2(1f, 3.2f);
        Assert.Equal(3.2f, RoadStairRuns.JoinsAt(lane, end, 0f, Width), 3);
        Assert.True(RoadStairRuns.JoinsAt(lane, end, 0f, Width) <= RoadStairRuns.JoiningStep);
        // Never past a lane's own end across the row: a piece 2 m off the axis reads a metre past the outer lane.
        Assert.Equal(Mathf.Sqrt(1f + 3.2f * 3.2f), RoadStairRuns.JoinsAt(new Vector2(2f, 3.2f), end, 0f, Width), 3);
    }

    /// <summary>
    /// A staircase's climb is its climb as built (StairPlan.Rise): its top floor made a
    /// stair down (StairLayout.StepDownTop) leaves its top a rise lower and its climb a rise less, so two rows up to a floor
    /// over a drop, a stair down in the floor's place, climb 1 m and are under a player's height
    /// (RoadStairRuns.ClimbsUnderAPlayer); a join's flight (StairLayout.JoinDown) adds what it climbs.
    /// </summary>
    [Fact]
    public void A_staircases_climb_is_its_climb_as_built()
    {
        const float width = Width;
        // Two stairs (bases 40 and 41, z 0 to 4) and a floor at 42 (z 4 to 6), the ground falling a metre off its far edge.
        static float Ground(float x, float z) => z < 6f ? 39.5f + z * 0.25f : 41f;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 40f, new[] { 0f, 0f, 0f }, StairKit.Stone, Ground,
            new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Landing }, width: width);
        Assert.Equal(2f, plan.Rise, 3);
        Assert.False(RoadStairRuns.ClimbsUnderAPlayer(plan));
        Assert.True(StairLayout.StepDownTop(plan, Ground, width));
        Assert.Equal(41f, plan.End.y, 3);
        Assert.Equal(plan.End.y - 40f, plan.Rise, 3);
        Assert.True(RoadStairRuns.ClimbsUnderAPlayer(plan));

        var joined = new StairPlan { Kit = "stone", Reached = true, Width = width };
        Assert.True(StairLayout.JoinDown(joined, new StairContinuation(new Vector2(0f, 0f), 0f, 45f, StairPieceKind.Landing), 0, 2,
            (x, z) => 30f, width, StairKit.Stone));
        Assert.Equal(2f, joined.Rise, 3);
    }
}
