using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// The staircase search is one owner for both directions (StairLayout's Expand, Route.Down the one parameter): searched up from
/// its foot or down from its top (StairLayout.BuildDown: a crest's second flight, a flight off a viaduct's deck), it offers the
/// same moves, and a staircase searched down is turned round into the climb it is laid as with each move where it was tried
/// (StairLayout.Reverse). Which end is the root is the caller's (a laid row carried straight on: Route.StraightOffRoot).
/// </summary>
public class StairOneDirectionTests
{
    private readonly ITestOutputHelper _out;
    public StairOneDirectionTests(ITestOutputHelper output) => _out = output;

    public static IEnumerable<object[]> Shapes() =>
        from rows in new[] { "sss", "ssff", "ssf", "sffff", "ssffs" }
        select new object[] { rows };

    /// <summary>Off any piece (stairs, a floor, a square of floors, a second square off a square's side), the search offers the
    /// same moves searched up as searched down: the small turns, the 90's side exits with and without a small turn, the 180 as
    /// 90 + 90, and floors.</summary>
    [Theory]
    [MemberData(nameof(Shapes))]
    public void TheSearchOffersTheSameMovesUpAndDown(string rows)
    {
        const float width = 4f;
        List<string> up = StairLayout.MovesOffForTests(rows, width, down: false);
        List<string> down = StairLayout.MovesOffForTests(rows, width, down: true);
        _out.WriteLine($"up {up.Count}: {string.Join("; ", up)}");
        Assert.NotEmpty(up);
        Assert.Equal(up, down);
    }

    /// <summary>A search on a thread whose node pool the last generation's end released (GenerationScratch.ReleaseAll) takes
    /// new nodes until the next layout makes a pool: in the full gate a test ran after another test's generation on its thread
    /// hit the released pool's emptied array.</summary>
    [Fact]
    public void ASearchAfterTheGenerationReleasedItsNodePoolTakesNewNodes()
    {
        Type pool = typeof(StairLayout).GetNestedType("NodePool", System.Reflection.BindingFlags.NonPublic)!;
        pool.GetMethod("Mark")!.Invoke(null, null);
        RoadNetworkGenerator.ReleaseGenerationResources();
        Assert.NotEmpty(StairLayout.MovesOffForTests("sss", 4f, down: false));
    }

    /// <summary>The block model's 180 is not offered as one move off a piece the search has not seen before:
    /// there the two moves lay it (a second square off a square's side, the flight off its side); offered off every piece it would be a
    /// quarter of every row the searches tried. Off a piece of its squares whose state another run took, its remaining rows are
    /// (StairLayout.InA180; the shaft test above).</summary>
    [Theory]
    [InlineData(4f, "ssff")]
    [InlineData(4f, "sffff")]
    public void TheSearchOffersNo180AsOneMoveOffAPieceItHasNotSeen(float width, string rows)
    {
        foreach (bool down in new[] { false, true })
        {
            List<string> moves = StairLayout.MovesOffForTests(rows, width, down);
            Assert.DoesNotContain(moves, m => m.StartsWith("180 toward", StringComparison.Ordinal));
            Assert.NotEmpty(moves);
        }
    }

    private static string Describe(StairPlan plan)
    {
        if (!plan.Reached || plan.Pieces.Count == 0) return "none";
        Vector3 foot = plan.Foot ?? plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair).OrderBy(p => p.Position.y).First().Position;
        StairRun run = StairRun.FromPlan(new Vector2(foot.x, foot.z), new Vector2(plan.End.x, plan.End.z), plan.Width, plan);
        return string.Join(", ", StairTurns.Of(run).Select(t => $"{t.Kind} {t.Degrees:0.#}"));
    }

    /// <summary>The walled shaft two 4 m lanes wide (15 cm to spare), 16 m long, walls at 60 round it: the west lane rises south from 0 at z 16
    /// to 6, the south 4 m level at 6 (the turn's floor), the east lane rises north from 6 to 12 at z 16. Its one climb from (-2, 16) to (2, 16) is the 180 off two squares at the south end, past the foot's
    /// first flight (StairLayout.FirstFlightStairs).</summary>
    internal static float Shaft(float x, float z)
    {
        const float spare = 0.15f, width = 4f;
        if (Math.Abs(x) > width + spare || z < -spare || z > 18f) return 60f;
        if (z <= width) return 6f;
        return x < 0f ? 0.5f * (16f - Math.Min(z, 16f)) : 6f + 0.5f * (Math.Min(z, 16f) - width);
    }

    /// <summary>A shaft two 4 m lanes wide, walled round (15 cm to spare): the climb goes south up its west lane, turns back
    /// across its south end and goes north up its east lane to the top. A flight searched down from the top (a deck's row,
    /// straight on) turns back on two 4x4 squares side by side (the 180 as 90 + 90, counted as a switchback), no switchback node; and it is the
    /// staircase the climb up from the foot lays, its pieces the same pieces.</summary>
    [Fact]
    public void AFourMetreFlightSearchedDownTurnsBackOnTwoSquares()
    {
        const float width = 4f;
        Func<float, float, float> g = Shaft;
        // The shaft is long enough that the turn back is past the foot's first flight (StairLayout.FirstFlightStairs).
        var top = new StairContinuation(new Vector2(width / 2f, 16f), 180f, 12f, StairPieceKind.Landing, 1);
        StairPlan down = StairLayout.BuildDown(top, new Vector2(-width / 2f, 16f), g, width, StairKit.BlackMarble, sunkFoot: false);
        _out.WriteLine($"down: reached {down.Reached} {down.Reason} switchbacks {down.Switchbacks} stairs {down.Stairs} floors {down.Landings}: {Describe(down)}");
        Assert.True(down.Reached, down.Reason);
        // The 180 is the 4 m switchback, counted as one (StairPlan.Switchbacks), up as down.
        Assert.Equal(1, down.Switchbacks);
        // Two squares, each two rows of two 2 m floors.
        Assert.Equal(8, down.Landings);
        var floors = down.Pieces.Where(p => p.Kind == StairPieceKind.Landing).Select(p => new Vector2(p.Position.x, p.Position.z)).ToList();
        Assert.All(floors, f => Assert.True(f.y < width + 0.01f && Math.Abs(f.x) < width, $"a floor at {f} outside the shaft's south end"));
        StairPlan up = StairLayout.Build(new Vector2(-width / 2f, 16f), new Vector2(width / 2f, 16f), g, width: width, kit: StairKit.BlackMarble, sunkFoot: false, topLandings: 0);
        _out.WriteLine($"up: reached {up.Reached} {up.Reason} switchbacks {up.Switchbacks} stairs {up.Stairs} floors {up.Landings}: {Describe(up)}");
        Assert.Equal(1, up.Switchbacks);
        Assert.Equal(Pieces(up), Pieces(down));
    }

    /// <summary>An L-shaped cut climbing half a metre a metre north, then east, walled either side: climbed up from its foot and
    /// searched down from the up staircase's top (its last row carried on as the laid row), with the ends equivalent the same
    /// staircase, its pieces the same pieces.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpAndDownLayTheSameStaircaseReversed(bool corner)
    {
        const float width = 4f;
        // The cut exactly the staircase's width (30 cm to spare): no turn cuts its corner, a 90 on a square only. The corner is
        // past the foot's first flight (StairLayout.FirstFlightStairs), where the foot's rule allows a turn.
        float w = width / 2f + 0.3f;
        const float leg = 14f;
        float g(float x, float z)
        {
            if (!corner) return 0.5f * z;
            bool inNorth = Math.Abs(x) <= w && z <= leg + width + 0.3f, inEast = z >= leg - 0.3f && z <= leg + width + 0.3f && x >= -w;
            if (!inNorth && !inEast) return 60f;
            return 0.5f * Math.Min(z, leg) + 0.5f * Math.Max(0f, x - width / 2f);
        }
        Vector2 goal = corner ? new Vector2(width / 2f + 6f, leg + width / 2f) : new Vector2(0f, 24f);
        StairPlan up = StairLayout.Build(new Vector2(0f, 0f), goal, g, width: width, sunkFoot: false, topLandings: 0);
        Assert.True(up.Reached, up.Reason);
        var top = new StairContinuation(new Vector2(up.End.x, up.End.z), StairLayout.Wrap(up.EndHeading + 180f), up.End.y, StairPieceKind.Landing, 1);
        StairPlan down = StairLayout.BuildDown(top, new Vector2(0f, 0f), g, width, StairKit.Stone, sunkFoot: false);
        Assert.True(down.Reached, down.Reason);
        _out.WriteLine($"up: {up.Stairs} stairs {up.Landings} floors: {Describe(up)}");
        _out.WriteLine($"down: {down.Stairs} stairs {down.Landings} floors: {Describe(down)}");
        _out.WriteLine("up: " + string.Join("; ", Pieces(up)));
        _out.WriteLine("down: " + string.Join("; ", Pieces(down)));
        Assert.Equal(Pieces(up), Pieces(down));
    }

    private static string R(float v) => (Math.Round(v, 2) + 0.0).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
    private static List<string> Pieces(StairPlan plan) => plan.Pieces
        .Select(p => FormattableString.Invariant($"{p.Kind} {R(p.Position.x)} {R(p.Position.y)} {R(p.Position.z)}{(p.Kind == StairPieceKind.Stair ? $" {Mathf.RoundToInt(p.YawDegrees) % 360}" : "")}"))
        .OrderBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>A flight searched down off a square's side, with and without the small turn, and the 180 as 90 + 90 (a second
    /// square off the first's side, the flight off its side): turned round, every join edge to edge.</summary>
    [Theory]
    [InlineData(4f, 1, 0)]
    [InlineData(4f, -1, 3)]
    public void The90OffASquaresSideSearchedDownJoins(float width, int hand, int turn)
    {
        int lanes = Mathf.RoundToInt(width / StairLayout.PieceRun);
        var top = new StairContinuation(new Vector2(0f, 0f), 0f, 20f, StairPieceKind.Landing, 1);
        var moves = new List<string> { "s", "s" };
        moves.AddRange(Enumerable.Repeat("f", lanes));
        moves.Add(FormattableString.Invariant($"o{hand},{turn}"));
        moves.AddRange(new[] { "s", "s" });
        StairPlan ninety = StairLayout.LayDownForTests(top, moves, width, StairKit.Stone, (x, z) => 0f);
        Assert.Empty(FlatRunJoinTests.JoinFaults(ninety.Pieces, StairKit.Stone));
        Assert.True(ninety.Turns > 0);

        var back = new List<string> { "s", "s" };
        back.AddRange(Enumerable.Repeat("f", lanes));
        back.Add(FormattableString.Invariant($"q{hand}"));
        back.AddRange(Enumerable.Repeat("f", lanes - 1));
        back.Add(FormattableString.Invariant($"o{hand},0"));
        back.AddRange(new[] { "s", "s" });
        StairPlan oneEighty = StairLayout.LayDownForTests(top, back, width, StairKit.Stone, (x, z) => 0f);
        Assert.Empty(FlatRunJoinTests.JoinFaults(oneEighty.Pieces, StairKit.Stone));
        Assert.Equal(2 * lanes * lanes, oneEighty.Landings);
    }
}
