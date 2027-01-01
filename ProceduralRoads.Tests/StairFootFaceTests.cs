using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// The foot's one rule (StairLayout.FootStep) holds whichever way a
/// staircase is searched and whatever its width: the first piece faces the road (or sets off back beside it for at most
/// StairLayout.MostSetOffBack), and no turn back (a switchback, the composed 180 off two squares) within
/// StairLayout.FirstFlightStairs stairs of the foot; the 90's flight off a square's side is free there (StairLayout.OffSideTurnsBack). A swing at the foot (StairLayout.Swings over RoadStairRuns.SettledPieces
/// stairs, RoadStairRuns.SwingsAtItsFoot's reading) stays a preference: a flight searched down whose foot swings is laid
/// once more held to none, kept only where that reaches. A flight searched down from a viaduct's deck is held to it over the
/// pieces it arrives at its foot on (StairLayout.FootHolds).
/// </summary>
public sealed class StairFootFaceTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    public StairFootFaceTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
    }

    private static string R(float v) => (Math.Round(v, 2) + 0.0).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
    private static List<string> Pieces(StairPlan plan) => plan.Pieces
        .Select(p => FormattableString.Invariant($"{p.Kind} {R(p.Position.x)} {R(p.Position.y)} {R(p.Position.z)} {Mathf.RoundToInt(p.YawDegrees) % 360}"))
        .ToList();
    private static List<string> Sorted(StairPlan plan) => Pieces(plan).OrderBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>The climb's stair rows from the foot up (a row's lanes read as one), each by its climbing heading.</summary>
    internal static List<float> StairRows(StairPlan plan)
    {
        var rows = new List<(float heading, float y)>();
        foreach (StairPiece p in plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair && !p.Sunk))
        {
            float h = StairLayout.Wrap(p.YawDegrees + 180f);
            if (rows.Count > 0 && Math.Abs(rows[rows.Count - 1].y - p.Position.y) < 0.01f && Math.Abs(StairLayout.Wrap(rows[rows.Count - 1].heading - h + 180f) - 180f) < 0.01f) continue;
            rows.Add((h, p.Position.y));
        }
        return rows.Select(r => r.heading).ToList();
    }

    /// <summary>Stairs climbed from the foot before the first stair row turned 90 degrees or more off the one before it
    /// (over any floors between); all of them where none is.</summary>
    internal static int StairsBeforeATurnBack(StairPlan plan, float degrees = 90f)
    {
        List<float> rows = StairRows(plan);
        for (int i = 1; i < rows.Count; i++)
            if (Math.Abs(StairLayout.Wrap(rows[i] - rows[i - 1] + 180f) - 180f) >= degrees - 0.01f) return i;
        return rows.Count;
    }

    private static string Describe(StairPlan plan) => plan.Reached
        ? FormattableString.Invariant($"start {plan.StartHeading:F1}, stairs {string.Join(" ", StairRows(plan).Select(h => h.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))}")
        : "none: " + plan.Reason;
    private static StairKit KitOf(float width) => width > 2f ? StairKit.BlackMarble : StairKit.Stone;

    /// <summary>A deck's end row 24 m north of the origin, facing south down a slope rising <paramref name="grade"/> a metre north,
    /// the flight searched down to a foot <paramref name="east"/> metres east of the origin on a road arriving there heading
    /// north (0).</summary>
    private static StairPlan DeckFlight(float width, float grade, float east, float? footFacing, bool holdSwing = false)
    {
        float g(float x, float z) => Mathf.Max(0f, grade * z);
        Vector2 deck = new(0f, 24f);
        var top = new StairContinuation(deck, 180f, g(deck.x, deck.y), StairPieceKind.Landing, 1);
        return StairLayout.BuildDown(top, new Vector2(east, 0f), g, width, KitOf(width), sunkFoot: false, footFacing: footFacing, holdSwing: holdSwing);
    }

    private static bool Swings(StairPlan plan) => plan.Foot is Vector3 f && RoadStairRuns.SwingsAtItsFoot(plan, new Vector2(f.x, f.z));

    /// <summary>A flight searched down from a deck to a road whose foot swings (RoadStairRuns.SwingsAtItsFoot, the reading a laid
    /// climb's foot is judged by: its first stair against the RoadStairRuns.SettledPieces-th, StairLayout.SwingTolerance or
    /// more) is laid again held to none (RoadStairRuns.RowLay's ladder, StairLayout.FootHolds), and that one does not swing. At 2 m
    /// and 4 m alike.</summary>
    [Theory]
    [InlineData(4f, 0.5f, 4f)]
    public void AFlightSearchedDownHeldToItsFootSwingsNoMore(float width, float grade, float east)
    {
        StairPlan unheld = DeckFlight(width, grade, east, null);
        StairPlan held = DeckFlight(width, grade, east, null, holdSwing: true);
        _out.WriteLine($"unheld: {Describe(unheld)}");
        _out.WriteLine($"held:   {Describe(held)}");
        Assert.True(unheld.Reached, unheld.Reason);
        Assert.True(Swings(unheld), "the case needs a swing at the foot");
        Assert.True(held.Reached, held.Reason);
        Assert.False(Swings(held));
    }

    /// <summary>An L-shaped cut, north then east, its corner a few stairs up from the foot: the 90 off a square's side (the
    /// composed turn) within StairLayout.FirstFlightStairs stairs of the foot is no switchback, laid there whichever way the
    /// staircase is searched (StairLayout.OffSideTurnsBack: the foot holds the 180 only), the same staircase both ways.</summary>
    [Fact]
    public void AQuarterTurnOffASquareWithinTheFirstFlightIsLaidEitherWay()
    {
        const float width = 4f;
        float w = width / 2f + 0.3f;
        float g(float x, float z)
        {
            bool inNorth = Math.Abs(x) <= w && z <= 6f + width + 0.3f, inEast = z >= 6f - 0.3f && z <= 6f + width + 0.3f && x >= -w;
            if (!inNorth && !inEast) return 60f;
            return 0.5f * Math.Min(z, 6f) + 0.5f * Math.Max(0f, x - width / 2f);
        }
        Vector2 goal = new(width / 2f + 6f, 6f + width / 2f);
        StairPlan up = StairLayout.Build(new Vector2(0f, 0f), goal, g, width: width, maxExpansions: 20000, sunkFoot: false, topLandings: 0);
        _out.WriteLine($"up: {Describe(up)}, stairs before a turn {StairsBeforeATurnBack(up)}");
        Assert.True(up.Reached, up.Reason);
        Assert.True(StairsBeforeATurnBack(up) < StairLayout.FirstFlightStairs, "the corner turned within the first flight");
        // Searched down from the climb's top (the goal, the climb arriving heading east), to the foot.
        var top = new StairContinuation(goal, 270f, g(goal.x, goal.y), StairPieceKind.Landing, 1);
        StairPlan down = StairLayout.BuildDown(top, new Vector2(0f, 0f), g, width, StairKit.Stone, maxExpansions: 20000, sunkFoot: false);
        _out.WriteLine($"down: {Describe(down)}, stairs before a turn {StairsBeforeATurnBack(down)}");
        Assert.True(down.Reached, down.Reason);
        Assert.True(StairsBeforeATurnBack(down) < StairLayout.FirstFlightStairs, "the corner turned within the first flight");
    }

    /// <summary>A shaft two 4 m lanes wide, walled round (StairOneDirectionTests' shaft), its lanes 6 m long: the climb's only way is
    /// the 180 off two squares three stairs up from the foot, within StairLayout.FirstFlightStairs, refused there whichever way
    /// the staircase is searched (StairLayout.FootStep; the second square and its flight are the 180's rows,
    /// StairLayout.OffSideTurnsBack).</summary>
    [Fact]
    public void NoSwitchbackWithinTheFirstFlightEitherWay()
    {
        const float spare = 0.15f, width = 4f, top = 10f;
        float south = 0.5f * (top - width);
        float g(float x, float z)
        {
            if (Math.Abs(x) > width + spare || z < -spare || z > top + 2f) return 60f;
            if (z <= width) return south;
            return x < 0f ? 0.5f * (top - Math.Min(z, top)) : south + 0.5f * (Math.Min(z, top) - width);
        }
        StairPlan up = StairLayout.Build(new Vector2(-width / 2f, top), new Vector2(width / 2f, top), g, width: width, kit: StairKit.BlackMarble,
            maxExpansions: 20000, sunkFoot: false, topLandings: 0);
        _out.WriteLine($"up: {(up.Reached ? Describe(up) : up.Reason)}, stairs before a 180 {StairsBeforeATurnBack(up, 180f)}");
        Assert.True(!up.Reached || StairsBeforeATurnBack(up, 180f) >= StairLayout.FirstFlightStairs);
        var from = new StairContinuation(new Vector2(width / 2f, top), 180f, 2f * south, StairPieceKind.Landing, 1);
        StairPlan down = StairLayout.BuildDown(from, new Vector2(-width / 2f, top), g, width, StairKit.BlackMarble, maxExpansions: 20000, sunkFoot: false);
        _out.WriteLine($"down: {(down.Reached ? Describe(down) : down.Reason)}, stairs before a 180 {StairsBeforeATurnBack(down, 180f)}");
        Assert.True(!down.Reached || StairsBeforeATurnBack(down, 180f) >= StairLayout.FirstFlightStairs);
    }

    /// <summary>A straight slope climbed up from its foot and searched down to it from the climb's top, held to a road arriving
    /// along the slope at the foot: with the rule on, the same staircase both ways (the rule is one, asked as each piece is tried
    /// climbing, where a finish is found coming down).</summary>
    [Fact]
    public void UpAndDownGiveTheSameFoot()
    {
        const float width = 4f;
        float g(float x, float z) => 0.5f * z;
        StairPlan up = StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 24f), g, width: width, sunkFoot: false, topLandings: 0, facing: 0f);
        Assert.True(up.Reached, up.Reason);
        var top = new StairContinuation(new Vector2(up.End.x, up.End.z), StairLayout.Wrap(up.EndHeading + 180f), up.End.y, StairPieceKind.Landing, 1);
        StairPlan down = StairLayout.BuildDown(top, new Vector2(0f, 0f), g, width, StairKit.Stone, sunkFoot: false, footFacing: 0f);
        Assert.True(down.Reached, down.Reason);
        _out.WriteLine($"up {Describe(up)}; down {Describe(down)}");
        Assert.Equal(Sorted(up), Sorted(down));
        Assert.Equal(up.StartHeading, down.StartHeading, 2);
    }

    /// <summary>The one reading of a swing at a foot (StairLayout.Swings), the search's and the laid climb's
    /// (RoadStairRuns.SwingsAtItsFoot): StairLayout.SwingTolerance or more either way round, across north.</summary>
    [Fact]
    public void ASwingIsReadOneWay()
    {
        Assert.False(StairLayout.Swings(0f, 22.5f));
        Assert.False(StairLayout.Swings(350f, 30f));
        Assert.True(StairLayout.Swings(0f, 315f));
        Assert.True(StairLayout.Swings(337.5f, 22.5f));
        Assert.True(StairLayout.Swings(90f, 270f));
    }

    /// <summary>A climb searched up from its foot, laid again for a swing there (RoadStairRuns.Unswung, the one remedy a road
    /// staircase shares with a deck flight): its search refuses a finish whose foot swings (StairLayout.HoldSwing,
    /// StairLayout.FootHolds), under the same holds (the road's heading arriving at the foot). On a slope where the plain
    /// search swings for some feet, no held layout swings. At 2 m and 4 m alike.</summary>
    [Fact]
    public void AClimbSearchedUpHeldToItsFootSwingsNoMore()
    {
        const float width = 4f;
        float g(float x, float z) => Mathf.Max(0f, 0.6f * z);
        int swung = 0, held = 0;
        foreach (float east in new[] { -8f, 4f })
            foreach (float arriving in new[] { 90f, 180f, 270f })
            {
                Vector2 foot = new(east, 0f), top = new(0f, 24f);
                StairPlan plain = StairLayout.Build(foot, top, g, width, KitOf(width), arriving: arriving);
                bool plainSwings = plain.Reached && RoadStairRuns.SwingsAtItsFoot(plain, foot);
                StairPlan holds;
                StairLayout.HoldSwing = true;
                try { holds = StairLayout.Build(foot, top, g, width, KitOf(width), arriving: arriving); }
                finally { StairLayout.HoldSwing = false; }
                _out.WriteLine($"east {east} arriving {arriving}: plain {Describe(plain)} swings {plainSwings}; held {Describe(holds)}");
                if (plainSwings) swung++;
                if (!holds.Reached) continue;
                held++;
                Assert.False(RoadStairRuns.SwingsAtItsFoot(holds, foot), $"east {east} arriving {arriving}: held swings: {Describe(holds)}");
            }
        Assert.True(swung > 0, "the case needs a plain search that swings at its foot");
        Assert.True(held > 0, "no held layout reached");
    }

    /// <summary>A road staircase's first layout is
    /// searched free of the road's headings (its facing prices them), in the road's cells, faced; the freer layouts are asked for
    /// where that search found nothing or found one it cannot use, and only then (a usable first is kept, never searched past).
    /// Its fixtures: RoadStairTests.TwoStaircasesMeetOverACrestOffTheRiseFromTheFirstsTop, ARidgeValleyRidgeChainIsCrossedBy...,
    /// ARidgeOrAGullyIsTwoStaircases.</summary>
    [Fact]
    public void ARoadStaircaseIsFirstSearchedWithItsHeadingsPricedAndLaidFreerWhereThatFoundNothingOrNothingUsable()
    {
        foreach (var ladder in new[] { RoadStairRuns.Ladder, RoadStairRuns.FacedLadder })
        {
            var (arriving, leaving, inCells, _, faced) = ladder[0];
            Assert.Null(arriving);
            Assert.Null(leaving);
            Assert.True(inCells);
            Assert.True(faced);
        }
        int read = 0;
        Func<bool, Func<StairPlan, bool>> usable = u => _ => { read++; return u; };
        Assert.False(RoadStairRuns.FreeLayoutsAsked(new StairPlan { Reached = true }, usable(true)));
        Assert.True(RoadStairRuns.FreeLayoutsAsked(new StairPlan { Reached = true }, usable(false)));
        Assert.Equal(2, read);
        Assert.True(RoadStairRuns.FreeLayoutsAsked(new StairPlan { Reached = false }, usable(true)));
        Assert.Equal(2, read);
    }

    /// <summary>A swing on a flight's bottom steps is told from a turn later up it, read in rows (RoadStairRuns.SettledHeading
    /// over StairLayout.LaneRows): a 4 m staircase's third stair row from its foot. The first flight is the foot of
    /// Ruin1 -> Hildir_cave: 247.5, 270, then 315 up the flight, its start aligned with the road.</summary>
    [Fact]
    public void ASwingIsReadInRows()
    {
        const float width = 4f;
        StairPlan Flight(params float[] headings)
        {
            var plan = new StairPlan { Width = width };
            int lanes = StairLayout.Lanes(width);
            for (int i = 0; i < headings.Length; i++)
            {
                Vector2 middle = new(2f * i + 1f, 0f), right = StairLayout.Right(headings[i]);
                for (int k = 0; k < lanes; k++)
                {
                    Vector2 at = middle + right * ((k + 0.5f) * StairLayout.PieceRun - width / 2f);
                    plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = KitOf(width).Stair, Position = new Vector3(at.x, i, at.y), YawDegrees = StairLayout.Wrap(headings[i] + 180f) });
                }
            }
            return plan;
        }
        Assert.True(RoadStairRuns.SwingsAtItsFoot(Flight(247.5f, 270f, 315f, 315f, 315f), new Vector2(0f, 0f)));
        Assert.False(RoadStairRuns.SwingsAtItsFoot(Flight(315f, 315f, 315f, 247.5f, 247.5f), new Vector2(0f, 0f)));
        Assert.False(RoadStairRuns.SwingsAtItsFoot(Flight(292.5f, 315f, 315f, 315f), new Vector2(0f, 0f)));
    }

    /// <summary>A climb laid by headings from a foot at the origin, a stair every 2 m east, reached.</summary>
    private static StairPlan Climb(params float[] headings)
    {
        var plan = new StairPlan { Reached = true };
        for (int i = 0; i < headings.Length; i++)
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Position = new Vector3(2f * i + 1f, i, 0f), YawDegrees = StairLayout.Wrap(headings[i] + 180f) });
        return plan;
    }

    /// <summary>A road staircase whose foot swings (a sharp turn right off the start), which the relay with the swing refused
    /// cannot fix (that layout is not usable), is laid on its own heading (RoadStairRuns.Unswung's third step), and that layout
    /// is taken where it is usable and its own foot does not swing.</summary>
    [Fact]
    public void ASwingTheHeldRelayCannotFixIsTakenOnItsOwnHeadingWhereThatDoesNotSwing()
    {
        StairPlan laid = Climb(247.5f, 270f, 315f, 315f, 315f), held = Climb(270f, 270f, 270f, 270f), own = Climb(315f, 315f, 315f, 315f);
        Vector2 foot = new(0f, 0f);
        Assert.True(RoadStairRuns.SwingsAtItsFoot(laid, foot));
        Assert.False(RoadStairRuns.SwingsAtItsFoot(own, foot));
        bool heldAsked = false;
        StairPlan kept = RoadStairRuns.Unswung(laid, foot, hold => { heldAsked = hold; return held; }, p => p != held, own: () => own, ownFoot: _ => foot);
        Assert.True(heldAsked);
        Assert.Same(own, kept);
        // Where the held relay is usable, it is taken and the own heading is never laid.
        Assert.Same(held, RoadStairRuns.Unswung(laid, foot, _ => held, _ => true, own: () => throw new InvalidOperationException("laid on its own heading"), ownFoot: _ => foot));
        // Not usable on its own heading either: the layout as laid.
        Assert.Same(laid, RoadStairRuns.Unswung(laid, foot, _ => held, p => p != held && p != own, own: () => own, ownFoot: _ => foot));
    }

    /// <summary>One swing remedy for every road staircase (RoadStairRuns.UnswungRoadStaircase):
    /// one the road comes down (laid from b, its foot at b) is laid again as one it climbs is, held first, then on its own
    /// heading with the road's heading at its foot dropped: at b (leaving) for one laid from b, at a (arriving) for a climb.</summary>
    [Fact]
    public void AStaircaseTheRoadComesDownIsUnswungAtItsFootAsAClimbIs()
    {
        Vector2 foot = new(0f, 0f), top = new(10f, 5f);
        foreach (bool down in new[] { true, false })
        {
            StairPlan laid = Climb(247.5f, 270f, 315f, 315f, 315f), held = Climb(270f, 270f, 270f, 270f), own = Climb(315f, 315f, 315f, 315f);
            laid.Reversed = held.Reversed = own.Reversed = down;
            Vector2 a = down ? top : foot, b = down ? foot : top;
            var asked = new List<(float? arriving, float? leaving)>();
            StairPlan Lay(float? arriving, float? leaving)
            {
                asked.Add((arriving, leaving));
                return asked.Count == 1 ? held : own;
            }
            StairPlan kept = RoadStairRuns.UnswungRoadStaircase(laid, a, b, 90f, 180f, Lay, p => p != held);
            Assert.Same(own, kept);
            Assert.Equal(new (float?, float?)[] { (90f, 180f), down ? (90f, null) : (null, 180f) }, asked);
        }
    }

    /// <summary>Where the own-heading relay swings at its foot too (read in rows, RoadStairRuns.SwingsAtItsFoot), it is refused
    /// though usable, and the layout as laid is kept (RoadStairRuns.Unswung's last step): nothing is refused for an early turn.
    /// A deck flight (no own heading given) goes from the held relay straight to the layout as laid.</summary>
    [Fact]
    public void AnOwnHeadingThatSwingsTooLeavesTheLayoutAsLaid()
    {
        StairPlan laid = Climb(247.5f, 270f, 315f, 315f, 315f), held = Climb(270f, 270f, 270f, 270f), own = Climb(202.5f, 247.5f, 270f, 270f, 270f);
        Vector2 foot = new(0f, 0f);
        Assert.True(RoadStairRuns.SwingsAtItsFoot(own, foot));
        Assert.Same(laid, RoadStairRuns.Unswung(laid, foot, _ => held, p => p != held, own: () => own, ownFoot: _ => foot));
        Assert.Same(laid, RoadStairRuns.Unswung(laid, foot, _ => held, p => p != held));
        // A foot that does not swing is never laid again.
        StairPlan straight = Climb(315f, 315f, 315f, 315f);
        Assert.Same(straight, RoadStairRuns.Unswung(straight, foot, _ => throw new InvalidOperationException("laid again"), _ => true,
            own: () => throw new InvalidOperationException("laid on its own heading")));
    }
}
