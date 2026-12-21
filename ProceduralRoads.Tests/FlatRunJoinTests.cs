using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A flat run is a stair run that does not climb: where a run of floors and a stair meet, at 0, 22.5, 45, 67.5 or 90
/// degrees, they snap edge to edge as two stairs do (one corner shared, the wedge filled), laid by the one search.
/// </summary>
public sealed class FlatRunJoinTests
{
    /// <summary>One end of a walked row: its edge's two corners, the way out across it and its walking height.</summary>
    private readonly record struct End(Vector2 A, Vector2 B, Vector2 Out, float Height, int Row)
    {
        public Vector2 Centre => (A + B) * 0.5f;
    }

    /// <summary>The walked pieces (stairs and floors) by row: a staircase's row its lanes side by side, walked as one walk
    /// across them (StairLanes, read as StairLayout.LaneRows reads a 4 m staircase's rows); a piece in no row its own.</summary>
    private static List<List<int>> Rows(IReadOnlyList<StairPiece> pieces, float width)
    {
        List<int> walked = Enumerable.Range(0, pieces.Count).Where(i => pieces[i].Kind is StairPieceKind.Stair or StairPieceKind.Landing).ToList();
        var (_, rows) = StairLayout.LaneRows(walked.ConvertAll(i => pieces[i]), width);
        List<List<int>> all = rows.ConvertAll(row => row.ConvertAll(k => walked[k]));
        var inRow = new HashSet<int>(all.SelectMany(r => r));
        all.AddRange(walked.Where(i => !inRow.Contains(i)).Select(i => new List<int> { i }));
        return all;
    }

    private static IEnumerable<End> Ends(IReadOnlyList<StairPiece> pieces, List<List<int>> rows, StairKit kit)
    {
        for (int r = 0; r < rows.Count; r++)
        {
            StairPiece p = pieces[rows[r][0]];
            var c = new Vector2(rows[r].Average(i => pieces[i].Position.x), rows[r].Average(i => pieces[i].Position.z));
            bool stair = p.Kind == StairPieceKind.Stair;
            float heading = stair ? StairLayout.Wrap(p.YawDegrees + 180f) : p.YawDegrees;
            if (!stair && !StairLayout.WholeFloor(p))
            {
                // A floor of a piece smaller than a floor (a join's column of the kit's small pieces, its size StairKit.FlatOf):
                // walked along its length (its long side along the run), so its ends are its short edges; its long sides are the
                // run's side, as a lane's are.
                var (_, _, across, depth, _) = StairLayout.Footprint(p);
                float height = p.Position.y + kit.FloorTop;
                foreach (var (dir, along, wide) in new[] { (StairLayout.Right(heading), across, depth) })
                {
                    Vector2 out1 = dir * (along / 2f), side = new Vector2(dir.y, -dir.x) * (wide / 2f);
                    yield return new End(c - out1 - side, c - out1 + side, -dir, height, r);
                    yield return new End(c + out1 - side, c + out1 + side, dir, height, r);
                }
                continue;
            }
            // Half a piece deep, half the row wide (its lanes a piece each).
            Vector2 f = StairLayout.Forward(heading) * (StairLayout.PieceRun / 2f), w = StairLayout.Right(heading) * (rows[r].Count * StairLayout.PieceRun / 2f);
            float low = stair ? p.Position.y : p.Position.y + kit.FloorTop, high = stair ? low + StairLayout.PieceRise : low;
            yield return new End(c - f - w, c - f + w, -f.normalized, low, r);
            yield return new End(c + f - w, c + f + w, f.normalized, high, r);
        }
    }

    /// <summary>Every pair of row ends that meet: level, facing each other, within a corner's reach (1.5 m a piece wide, as
    /// many times that as the wider row has lanes; ends square to each other with no corner shared, a piece's), neither inside the other row (overlapping floors). Faulty where they share
    /// no corner, or not both where they run straight on: a gap or a sideways jog. Each join's two rows, and a piece of each.</summary>
    private static List<(StairPiece a, StairPiece b, List<StairPiece> aRow, List<StairPiece> bRow, bool straight, bool faulty)> Joins(
        IReadOnlyList<StairPiece> pieces, StairKit kit, float width = StairWidth.TwoStairsMetres)
    {
        const float corner = 0.05f;
        List<List<int>> rows = Rows(pieces, width);
        var ends = Ends(pieces, rows, kit).ToList();
        var joins = new List<(StairPiece, StairPiece, List<StairPiece>, List<StairPiece>, bool, bool)>();
        for (int i = 0; i < ends.Count; i++)
            for (int j = i + 1; j < ends.Count; j++)
            {
                End e = ends[i], o = ends[j];
                float reach = 1.5f * Math.Max(rows[e.Row].Count, rows[o.Row].Count);
                if (e.Row == o.Row || Mathf.Abs(e.Height - o.Height) > 0.05f) continue;
                if (Vector2.Distance(e.Centre, o.Centre) > reach || Vector2.Dot(e.Out, o.Out) > 0.05f) continue;
                // One end inside the other row: floors set back over each other overlap, they do not join. Nor where either
                // end, or the ground between them, lies under a third floor level with them (a floor set back over both).
                if (Vector2.Dot(o.Centre - e.Centre, e.Out) < -0.05f) continue;
                var both = new HashSet<int>(rows[e.Row].Concat(rows[o.Row]));
                if (Vector2.Distance(e.Centre, o.Centre) > 0.05f
                    && new[] { e.Centre, o.Centre, (e.Centre + o.Centre) * 0.5f }.Any(at => Covered(pieces, kit, at, e.Height, both))) continue;
                int shared = new[] { e.A, e.B }.Count(a => Vector2.Distance(a, o.A) < corner || Vector2.Distance(a, o.B) < corner);
                bool straight = Vector2.Dot(e.Out, o.Out) < -0.999f;
                // Ends square to each other (a turn at 90 degrees) that share no corner and stand further apart than a piece's reach are no
                // joint: a flight off a square's side meets the side (a row has no side edges here), not the square's rows' ends two metres off.
                // Within a piece's reach they are read as every turned joint was before rows: faulty.
                if (shared == 0 && Mathf.Abs(Vector2.Dot(e.Out, o.Out)) < 0.05f && Vector2.Distance(e.Centre, o.Centre) > 1.5f) continue;
                // Straight on, an edge met over its whole length by the ends facing it on its line (a row and a join's column of
                // small pieces beside it, StairLayout.JoinTops' small-piece join) is met edge to edge, with no jog.
                bool met = straight && (MetWhole(e, ends) || MetWhole(o, ends));
                joins.Add((pieces[rows[e.Row][0]], pieces[rows[o.Row][0]], rows[e.Row].ConvertAll(k => pieces[k]), rows[o.Row].ConvertAll(k => pieces[k]),
                    straight, !met && (shared == 0 || (straight && shared < 2))));
            }
        return joins;
    }

    /// <summary>Whether the ends facing <paramref name="e"/> on its own line, level with it, cover its edge from corner to corner.</summary>
    private static bool MetWhole(End e, List<End> ends)
    {
        Vector2 along = (e.B - e.A).normalized;
        float length = Vector2.Distance(e.A, e.B);
        var spans = ends.Where(o => o.Row != e.Row && Vector2.Dot(o.Out, e.Out) < -0.999f && Mathf.Abs(o.Height - e.Height) < 0.05f
                && Mathf.Abs(Vector2.Dot(o.A - e.A, e.Out)) < 0.05f && Mathf.Abs(Vector2.Dot(o.B - e.A, e.Out)) < 0.05f)
            .Select(o => (lo: Mathf.Min(Vector2.Dot(o.A - e.A, along), Vector2.Dot(o.B - e.A, along)), hi: Mathf.Max(Vector2.Dot(o.A - e.A, along), Vector2.Dot(o.B - e.A, along))))
            .OrderBy(s => s.lo).ToList();
        float reached = 0f;
        foreach (var (lo, hi) in spans)
        {
            if (lo > reached + 0.05f) break;
            reached = Mathf.Max(reached, hi);
        }
        return spans.Count > 0 && reached >= length - 0.05f;
    }

    /// <summary>Whether a floor not among <paramref name="joined"/> covers <paramref name="at"/> (inside it, not on its
    /// edge; or on the seam between two lanes' floors side by side, a row's middle), its walking surface there at
    /// <paramref name="height"/>.</summary>
    private static bool Covered(IReadOnlyList<StairPiece> pieces, StairKit kit, Vector2 at, float height, HashSet<int> joined)
    {
        int onSeam = 0;
        for (int i = 0; i < pieces.Count; i++)
        {
            StairPiece p = pieces[i];
            if (joined.Contains(i) || p.Kind != StairPieceKind.Landing || Mathf.Abs(p.Position.y + kit.FloorTop - height) > 0.05f) continue;
            Vector2 d = at - new Vector2(p.Position.x, p.Position.z);
            // Its own footprint (StairKit.FlatOf: a 2 x 2 floor, or a join's column of the kit's small pieces).
            var (_, _, wide, deep, _) = StairLayout.Footprint(p);
            float along = Mathf.Abs(Vector2.Dot(d, StairLayout.Forward(p.YawDegrees))), across = Mathf.Abs(Vector2.Dot(d, StairLayout.Right(p.YawDegrees)));
            if (along < deep / 2f - 0.05f && across < wide / 2f - 0.05f) return true;
            if (along < deep / 2f - 0.05f && across < wide / 2f + 0.01f) onSeam++;
        }
        return onSeam >= 2;
    }

    /// <summary>No faulty join (<see cref="JoinFaults"/>), each listed in full where there is one.</summary>
    private static void AssertNoFaults(IReadOnlyList<StairPiece> pieces, StairKit kit)
    {
        List<string> faults = JoinFaults(pieces, kit);
        Assert.True(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    /// <summary>The faulty joins (<see cref="Joins"/>), read in rows of a staircase <paramref name="width"/> wide (the release's 4 m; a fixture captured one stair wide at its own).</summary>
    internal static List<string> JoinFaults(IReadOnlyList<StairPiece> pieces, StairKit kit, float width = StairWidth.TwoStairsMetres) =>
        Joins(pieces, kit, width).Where(j => j.faulty).Select(j => FormattableString.Invariant(
            $"{j.a.Prefab} {j.a.Position} yaw {j.a.YawDegrees} meets {j.b.Prefab} {j.b.Position} yaw {j.b.YawDegrees} (rows of {j.aRow.Count} and {j.bRow.Count}: {string.Join(" ", j.aRow.Select(p => p.Position))} / {string.Join(" ", j.bRow.Select(p => p.Position))})")).ToList();

    /// <summary>The second flight of a valley laid again from the first's row, up to <paramref name="top"/>, as
    /// RoadStairRuns lays it.</summary>
    internal static Func<StairContinuation, StairPlan> Relay(Func<float, float, float> ground, Vector2 top, StairKit kit) =>
        row => StairLayout.Build(row.Edge, top, ground, StairWidth.TwoStairsMetres, kit, after: row, relayPads: false);

    public static IEnumerable<object[]> Turns() =>
        from steps in Enumerable.Range(-StairLayout.MaxJoinTurnSteps, 2 * StairLayout.MaxJoinTurnSteps + 1)
        from floorFirst in new[] { true, false }
        select new object[] { steps, floorFirst };

    /// <summary>A flight searched down from a crest (StairLayout.BuildDown) and turned round into the climb meets its switchbacks'
    /// pads edge to edge. Bent a step off the way back below a pad, as a climbing flight may bend above one, the bend would fall on
    /// the side the climb arrives from, where it lays the pad square to the flight arriving: the pad would stand 22.5 degrees off the
    /// flight it was searched for, its floors 0.4 m off the stair below and 0.7 m off each other.
    /// At 4 m the ridge's 1.2 face is climbed on turning flights (a 4 m zigzag needs a face no steeper than about 0.8:1 bare,
    /// the 180's two squares spanning 7.3 m across it): its turns still meet edge to edge. The 180 itself is searched down where
    /// it is the only way, the walled shaft (StairOneDirectionTests.Shaft): its two squares meet the flights edge to edge.</summary>
    [Fact]
    public void AFlightSearchedDownMeetsItsSwitchbacksEdgeToEdge()
    {
        float Ridge(float x, float z) => 40f + Mathf.Clamp(24f - (Mathf.Abs(x) - 16f) * 1.2f, 0f, 24f);
        var top = new StairContinuation(new Vector2(15f, 5f), 112.5f, 64f, StairPieceKind.Landing);
        StairPlan plan = StairLayout.BuildDown(top, new Vector2(40f, 0f), Ridge, StairWidth.TwoStairsMetres, StairKit.Stone, 50000, 160000, 4000);
        Assert.True(plan.Reached, plan.Reason);
        Assert.True(plan.Turns > 0, "the face is climbed turning");
        AssertNoFaults(plan.Pieces, StairKit.Stone);
        const float width = StairWidth.TwoStairsMetres;
        var shaftTop = new StairContinuation(new Vector2(width / 2f, 16f), 180f, 12f, StairPieceKind.Landing, 1);
        StairPlan shaft = StairLayout.BuildDown(shaftTop, new Vector2(-width / 2f, 16f), StairOneDirectionTests.Shaft, width, StairKit.BlackMarble, sunkFoot: false);
        Assert.True(shaft.Reached, shaft.Reason);
        Assert.True(shaft.Switchbacks > 0, "the shaft needs a switchback");
        AssertNoFaults(shaft.Pieces, StairKit.BlackMarble);
    }

    /// <summary>Two floors then two stairs turned off them, or a flight that comes onto a landing, straight on, and leaves
    /// it turned: at every heading change a join may take, edge to edge, the wedge filled level with the join.</summary>
    [Theory]
    [MemberData(nameof(Turns))]
    public void AFlatRunAndAStairJoinEdgeToEdgeAtEveryAllowedTurn(int steps, bool floorFirst)
    {
        StairKit kit = StairKit.BlackMarble;
        float turned = StairLayout.Wrap(steps * StairLayout.HeadingStep);
        StairPieceKind floor = StairPieceKind.Landing, stair = StairPieceKind.Stair;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 5f, new[] { 0f, 0f, turned, turned }, kit, (x, z) => 0f,
            floorFirst ? new[] { floor, floor, stair, stair } : new[] { stair, floor, stair, stair });
        AssertNoFaults(plan.Pieces, kit);
        var fillers = plan.Pieces.Where(p => p.Kind == StairPieceKind.Filler).ToList();
        float join = 5f + (floorFirst ? 0f : StairLayout.PieceRise);
        if (steps == 0) { Assert.Empty(fillers); return; }
        Assert.NotEmpty(fillers);
        Assert.All(fillers, f => Assert.Equal(join, f.Position.y + kit.FloorTop, 3));
    }

    /// <summary>A staircase's last row, where it meets a road or another flight, is a floor turned off the stair below it:
    /// at every heading change a join may take, edge to edge, the wedge filled level with the top stair.</summary>
    [Theory]
    [MemberData(nameof(LastRowTurns))]
    public void ALastRowFloorJoinsTheStairBelowEdgeToEdgeAtEveryAllowedTurn(int steps)
    {
        StairKit kit = StairKit.BlackMarble;
        float turned = StairLayout.Wrap(steps * StairLayout.HeadingStep);
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 5f, new[] { 0f, 0f, turned }, kit, (x, z) => 0f,
            new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Landing });
        AssertNoFaults(plan.Pieces, kit);
        Assert.Contains(Joins(plan.Pieces, kit), j => j.a.Kind != j.b.Kind && (steps == 0) == j.straight);
        var fillers = plan.Pieces.Where(p => p.Kind == StairPieceKind.Filler).ToList();
        if (steps == 0) { Assert.Empty(fillers); return; }
        Assert.NotEmpty(fillers);
        Assert.All(fillers, f => Assert.Equal(7f, f.Position.y + kit.FloorTop, 3));
    }

    public static IEnumerable<object[]> LastRowTurns() =>
        Enumerable.Range(-StairLayout.MaxJoinTurnSteps, 2 * StairLayout.MaxJoinTurnSteps + 1).Select(s => new object[] { s });

    /// <summary>The search lays a floor turned off the stair below it only as the staircase's last row: up a 1:2 slope
    /// north to a level top, the road leaving it south-east (135), the top floor turned off the top stair; nowhere else down the
    /// flight.</summary>
    [Fact]
    public void TheSearchTurnsAFloorOffAStairOnlyAsItsLastRow()
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 0.5f * Mathf.Clamp(z, 0f, 8f);
        StairPlan plan = StairLayout.Build(new Vector2(0f, 0f), new Vector2(3f, 9f), Ground, kit: kit, arriving: 0f, leaving: 135f);
        Assert.True(plan.Reached, plan.Reason);
        AssertNoFaults(plan.Pieces, kit);
        var walked = plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair || p.Kind == StairPieceKind.Landing).ToList();
        var turnedOff = Joins(plan.Pieces, kit).Where(j => !j.straight && j.a.Kind != j.b.Kind
            && (j.a.Kind == StairPieceKind.Landing ? j.a : j.b) is var floor && floor.Position.y + kit.FloorTop > (j.a.Kind == StairPieceKind.Stair ? j.a : j.b).Position.y + 0.5f).ToList();
        Assert.True(turnedOff.Count > 0, string.Join(" ", walked.Select(p => $"{p.Kind}({p.Position.x:F1},{p.Position.y:F1},{p.Position.z:F1})y{p.YawDegrees}")));
        Assert.All(turnedOff, j => Assert.Contains(walked[walked.Count - 1], j.a.Kind == StairPieceKind.Landing ? j.aRow : j.bRow));
    }

    /// <summary>Two flights meeting top to top over a ridge, level: the first up north from 0,0 to its top edge at 0,6, the
    /// second up to its top edge <paramref name="gap"/> on and <paramref name="aside"/> to the east, climbing on
    /// <paramref name="heading"/>; the gap laid as a flat run (StairLayout.JoinTops) meets both tops edge to edge, with no gap
    /// and no jog, its wedges filled.</summary>
    [Theory]
    [InlineData(0f, 4f, 180f)]
    [InlineData(0.6f, 4f, 180f)]
    [InlineData(1.0f, 4f, 180f)]
    [InlineData(-0.6f, 5f, 180f)]
    [InlineData(0f, 4f, 202.5f)]
    [InlineData(1.0f, 4f, 202.5f)]
    public void TwoTopsAreJoinedByAFlatRunEdgeToEdge(float aside, float gap, float heading)
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        StairPlan first = StairLayout.LayFlight(new Vector2(0f, 0f), 42f, new[] { 0f, 0f, 0f }, kit, Ground);
        Vector2 top = new(aside, 6f + gap);
        StairPlan second = StairLayout.LayFlight(top - StairLayout.Forward(heading) * 6f, 42f, new[] { heading, heading, heading }, kit, Ground);
        Assert.Equal(top.x, second.End.x, 3);
        Assert.Equal(top.y, second.End.z, 3);
        var from = new StairContinuation(new Vector2(0f, 6f), 0f, 45f, StairPieceKind.Stair);
        var to = new StairContinuation(top, heading, 45f, StairPieceKind.Stair);
        int before = second.Pieces.Count;
        TopJoin laid = StairLayout.JoinTops(second, from, to, Ground, StairWidth.TwoStairsMetres, kit, RoadStairRuns.CrestStubJoinReach);
        Assert.True(laid.Laid, laid.Why);
        var run = second.Pieces.Skip(before).ToList();
        Assert.All(run.Where(p => p.Kind == StairPieceKind.Landing || p.Kind == StairPieceKind.Filler), p => Assert.Equal(45f, p.Position.y + kit.FloorTop, 3));
        var all = first.Pieces.Concat(second.Pieces).ToList();
        AssertNoFaults(all, kit);
        // Both tops met by the run's floors: the first's top stair and the second's each join one.
        StairPiece topOf(StairPlan plan) => plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair).OrderBy(p => p.Position.y).Last();
        var joins = Joins(all, kit);
        foreach (StairPiece t in new[] { topOf(first), topOf(second) })
            Assert.Contains(joins, j => (j.aRow.Contains(t) || j.bRow.Contains(t)) && (j.a.Kind == StairPieceKind.Landing || j.b.Kind == StairPieceKind.Landing));
        // Into the second's top head-on, straight.
        Assert.Contains(joins, j => (j.aRow.Contains(topOf(second)) || j.bRow.Contains(topOf(second))) && j.straight);
    }

    /// <summary>Carried floors between two tops are a short walkway, not a bridge: refused where a floor would stand higher
    /// over the ground than the walkway cap, over water, or past the reach; laid within all three.</summary>
    [Theory]
    [InlineData(4f, 4f, true, "")]
    [InlineData(6f, 4f, false, "walkway cap")]
    [InlineData(25f, 4f, false, "water")]
    [InlineData(4f, 12f, false, "longer than")]
    public void TwoTopsAreJoinedOnlyByAShortWalkway(float under, float gap, bool laid, string why)
    {
        StairKit kit = StairKit.BlackMarble;
        // Tops at 45, the ground between them (6 to 6 + gap north) under them by `under`.
        float Ground(float x, float z) => z > 6.5f && z < 5.5f + gap ? 45f - under : 41f;
        var plan = new StairPlan { Kit = kit.Name, Reached = true };
        var from = new StairContinuation(new Vector2(0f, 6f), 0f, 45f, StairPieceKind.Stair);
        var to = new StairContinuation(new Vector2(0f, 6f + gap), 180f, 45f, StairPieceKind.Stair);
        TopJoin join = StairLayout.JoinTops(plan, from, to, Ground, 2f, kit, RoadStairRuns.CrestStubJoinReach);
        Assert.Equal(laid, join.Laid);
        Assert.Equal(laid, plan.Pieces.Count > 0);
        Assert.Contains(why, join.Why);
        Assert.Equal(gap, join.Length, 2);
    }

    /// <summary>Two tops a step apart in height (refused as a flat run, 30 of 48 top-to-top joins over six worlds lost their
    /// pair of staircases) are joined by a run that climbs to the higher on straight stairs at its end, on the other's line:
    /// floors then a stair, or in line two metres apart the stair straight on from the lower top. Edge to edge, both ways
    /// asked (the caller asks from either top); from the higher it is refused.</summary>
    [Theory]
    [InlineData(0f, 4f, 180f, 1)]
    [InlineData(1f, 6f, 180f, 1)]
    [InlineData(0f, 7f, 202.5f, 1)]
    [InlineData(0f, 2f, 180f, 1)]
    [InlineData(0f, 6f, 180f, 2)]
    public void TopsAStepApartAreJoinedByARunUpToTheHigher(float aside, float gap, float heading, int rises)
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        StairPlan first = StairLayout.LayFlight(new Vector2(0f, 0f), 42f, new[] { 0f, 0f, 0f }, kit, Ground);
        Vector2 top = new(aside, 6f + gap);
        float high = 45f + rises;
        StairPlan second = StairLayout.LayFlight(top - StairLayout.Forward(heading) * 6f, high - 3f, new[] { heading, heading, heading }, kit, Ground);
        var from = new StairContinuation(new Vector2(0f, 6f), 0f, 45f, StairPieceKind.Stair);
        var to = new StairContinuation(top, heading, high, StairPieceKind.Stair);
        Assert.False(StairLayout.JoinTops(second, to, from, Ground, StairWidth.TwoStairsMetres, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp).Laid);
        int before = second.Pieces.Count;
        TopJoin laid = StairLayout.JoinTops(second, from, to, Ground, StairWidth.TwoStairsMetres, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp);
        Assert.True(laid.Laid, laid.Why);
        var run = second.Pieces.Skip(before).ToList();
        // A row of stairs a rise: each its two lanes.
        int lanes = StairLayout.Lanes(StairWidth.TwoStairsMetres);
        Assert.Equal(rises * lanes, run.Count(p => p.Kind == StairPieceKind.Stair));
        Assert.All(run.Where(p => p.Kind == StairPieceKind.Landing), p => Assert.Equal(45f, p.Position.y + kit.FloorTop, 3));
        var all = first.Pieces.Concat(second.Pieces).ToList();
        var faults = JoinFaults(all, kit);
        Assert.True(faults.Count == 0, string.Join("\n", faults));
        // The run's top row of stairs meets the second's top stair at its edge, back to back: the row's middle on it.
        float highest = run.Where(p => p.Kind == StairPieceKind.Stair).Max(p => p.Position.y);
        var topRow = run.Where(p => p.Kind == StairPieceKind.Stair && Mathf.Abs(p.Position.y - highest) < 0.01f).ToList();
        Assert.Equal(lanes, topRow.Count);
        StairPiece runTop = topRow[0];
        Vector2 middle = new(topRow.Average(p => p.Position.x), topRow.Average(p => p.Position.z));
        Vector2 edge = middle + StairLayout.Forward(StairLayout.Wrap(runTop.YawDegrees + 180f)) * (StairLayout.PieceRun / 2f);
        Assert.True(Vector2.Distance(edge, top) < 0.02f, $"run tops out at {edge}, the other's edge {top}");
        Assert.Equal(high, runTop.Position.y + StairLayout.PieceRise, 3);
    }

    /// <summary>
    /// A join's run lays no piece twice: each stretch of floors takes a whole number of floors where its length is within the
    /// join's in-line reach of one (StairLayout.JoinInLine). Two tops a rise apart, 7 m on, the higher climbing on 202.5: the
    /// first stretch on 337.5 came out 4.015 m long and took three floors, the last set back 0.015 m past the one before it,
    /// the same floor laid twice ((-2.22, 9.15) and (-2.23, 9.16); (-0.38, 9.92) twice). Every case of the two join theories.
    /// </summary>
    [Theory]
    [InlineData(0f, 4f, 180f, 0)]
    [InlineData(0.6f, 4f, 180f, 0)]
    [InlineData(1.0f, 4f, 180f, 0)]
    [InlineData(-0.6f, 5f, 180f, 0)]
    [InlineData(0f, 4f, 202.5f, 0)]
    [InlineData(1.0f, 4f, 202.5f, 0)]
    [InlineData(0f, 4f, 180f, 1)]
    [InlineData(1f, 6f, 180f, 1)]
    [InlineData(0f, 7f, 202.5f, 1)]
    [InlineData(0f, 2f, 180f, 1)]
    [InlineData(0f, 6f, 180f, 2)]
    public void AJoinsRunLaysNoPieceTwice(float aside, float gap, float heading, int rises)
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        Vector2 top = new(aside, 6f + gap);
        float high = 45f + rises;
        var plan = new StairPlan { Kit = kit.Name, Reached = true };
        TopJoin laid = StairLayout.JoinTops(plan, new StairContinuation(new Vector2(0f, 6f), 0f, 45f, StairPieceKind.Stair),
            new StairContinuation(top, heading, high, StairPieceKind.Stair), Ground, StairWidth.TwoStairsMetres, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp);
        Assert.True(laid.Laid, laid.Why);
        var pieces = plan.Pieces.Where(p => p.Kind != StairPieceKind.Support).ToList();
        for (int i = 0; i < pieces.Count; i++)
            for (int j = i + 1; j < pieces.Count; j++)
                Assert.False(pieces[i].Prefab == pieces[j].Prefab && Mathf.Abs(StairLayout.Wrap(pieces[i].YawDegrees - pieces[j].YawDegrees + 180f) - 180f) < 1f
                    && Vector3.Distance(pieces[i].Position, pieces[j].Position) < 0.1f, $"{pieces[i].Prefab} at {pieces[i].Position} and {pieces[j].Position}");
    }

    /// <summary>
    /// Two tops facing each other head on, the second's edge aside of the first's by the kit's small piece (1 m) to a lane
    /// (2 m), both stone kits: the run laid in line with the second top,
    /// and between it and the first top's row a column of the kit's 2 x 1 pieces laid as floors along the run. Met edge to
    /// edge at both tops (the first's edge over its whole width by the row and the column, the second's head on), with no
    /// heap: no filler, no turned floor, the run's floors on its heading, the column's across it, and two floors over one
    /// point only where the strip is not whole (the inner column over the run's edge, half a metre at 1.5). The column's outer
    /// edge railed as any floor's, and held as any floor is (no 4 m turn pair heaping a 45 pair and overlapping rows
    /// into the jog). A rise up at the end too (the run's stairs in line with the second top).
    /// </summary>
    [Theory]
    [InlineData("stone", 1.0f, 0)]
    [InlineData("stone", 1.5f, 0)]
    [InlineData("stone", 2.0f, 0)]
    [InlineData("stone", -1.5f, 0)]
    [InlineData("blackmarble", 1.0f, 0)]
    [InlineData("blackmarble", 1.5f, 0)]
    [InlineData("blackmarble", 2.0f, 0)]
    [InlineData("blackmarble", 1.0f, 1)]
    [InlineData("stone", -2.0f, 1)]
    public void TopsAsideByLessThanALaneAreJoinedWithAColumnOfTheKitsSmallPieces(string kitName, float aside, int rises)
    {
        StairKit kit = StairKit.Named(kitName)!;
        static float Ground(float x, float z) => 41f;
        float width = StairWidth.TwoStairsMetres, half = width / 2f, gap = 4f + rises * StairLayout.PieceRun;
        StairPlan first = StairLayout.LayFlight(new Vector2(0f, 0f), 42f, new[] { 0f, 0f, 0f }, kit, Ground);
        Vector2 top = new(aside, 6f + gap);
        float high = 45f + rises;
        StairPlan second = StairLayout.LayFlight(top - StairLayout.Forward(180f) * 6f, high - 3f, new[] { 180f, 180f, 180f }, kit, Ground);
        var from = new StairContinuation(new Vector2(0f, 6f), 0f, 45f, StairPieceKind.Stair);
        var to = new StairContinuation(top, 180f, high, StairPieceKind.Stair);
        int before = second.Pieces.Count;
        TopJoin laid = StairLayout.JoinTops(second, from, to, Ground, width, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp);
        Assert.True(laid.Laid, laid.Why);
        var run = second.Pieces.Skip(before).Where(p => p.Kind != StairPieceKind.Support).ToList();
        FillerKind small = kit.HalfFloor!.Value;
        // No heap: no filler, the run's floors and stairs on its heading, its column of small pieces across it.
        Assert.DoesNotContain(run, p => p.Kind == StairPieceKind.Filler);
        var floors = run.Where(p => p.Kind == StairPieceKind.Landing && p.Prefab == kit.Floor).ToList();
        var column = run.Where(p => p.Kind == StairPieceKind.Landing && p.Prefab == small.Prefab).ToList();
        Assert.Equal(run.Count(p => p.Kind == StairPieceKind.Landing), floors.Count + column.Count);
        int lanes = StairLayout.Lanes(width), along = 2, across = Mathf.CeilToInt(Mathf.Abs(aside) - 0.02f);
        Assert.Equal(lanes * along, floors.Count);
        Assert.Equal(across * along, column.Count);
        Assert.Equal(rises * lanes, run.Count(p => p.Kind == StairPieceKind.Stair));
        Assert.All(floors, p => Assert.Equal(0f, p.YawDegrees, 2));
        Assert.All(column, p => Assert.True(Mathf.Abs(Mathf.Abs(StairLayout.Wrap(p.YawDegrees - 180f) - 180f) - 90f) < 0.01f, $"column piece yaw {p.YawDegrees}"));
        Assert.All(floors.Concat(column), p => Assert.Equal(45f, p.Position.y + kit.FloorTop, 3));
        // Two floors over one point only where the strip is not whole, the inner column over the run's edge.
        bool whole = Mathf.Abs(Mathf.Abs(aside) - Mathf.Round(Mathf.Abs(aside))) < 0.01f;
        int most = 0;
        for (float x = -half - 0.25f; x <= aside + half + 0.25f; x += 0.25f)
            for (float z = 6.125f; z < 10f; z += 0.25f)
                most = Math.Max(most, floors.Concat(column).Count(p => Inside(p, new Vector2(x, z))));
        Assert.Equal(whole ? 1 : 2, most);
        // The first top's edge met over its whole width, the second's head on, by the run's floors.
        for (float x = -half + 0.05f; x < half; x += 0.1f)
            Assert.True(floors.Concat(column).Any(p => Inside(p, new Vector2(x, 6.05f))), $"the first top's edge open at x {x:F2}");
        for (float x = aside - half + 0.05f; x < aside + half; x += 0.1f)
            Assert.True(run.Any(p => Inside(p, new Vector2(x, 6f + gap - 0.05f))), $"the second top's edge open at x {x:F2}");
        var all = first.Pieces.Concat(second.Pieces).ToList();
        List<string> faults = JoinFaults(all, kit);
        Assert.True(faults.Count == 0, string.Join("\n", faults));
        // The column's outer edge (the first top's outer side carried on along the run) railed as any floor's:
        // wooden rails sit on the edge; masonry parapets sit half a block (0.5 m) outside the edge above the walk.
        float outward = aside < 0f ? 1f : -1f;
        float outer = outward * half;
        float railX = kit.Railing == StairKit.RailingKind.Parapet ? outer + outward * 0.5f : outer;
        List<StructurePiece> dressed = kit.Dress(StairRun.FromPlan(new Vector2(0f, 0f), top, width, second, kit), Ground, (x, z) => Ground(x, z), false);
        Assert.Contains(dressed, p => p.Kind == StructurePieceKind.Beam && Mathf.Abs(p.Position.x - railX) < 0.1f && p.Position.y >= 45f && p.Position.z > 6.5f && p.Position.z < 9.5f);

        static bool Inside(StairPiece p, Vector2 at)
        {
            var (back, heading, wide, deep, _) = StairLayout.Footprint(p);
            Vector2 d = at - back;
            float a = Vector2.Dot(d, StairLayout.Forward(heading)), s = Vector2.Dot(d, StairLayout.Right(heading));
            return a > 0.01f && a < deep - 0.01f && Mathf.Abs(s) < wide / 2f - 0.01f;
        }
    }

    /// <summary>A wooden kit has no small piece (a 2 x 2 deck or plank only): its tops aside by a lane's half are joined as
    /// before (the turned runs), with no piece smaller than a floor.</summary>
    [Fact]
    public void AWoodenKitsJoinAsideLaysNoSmallPiece()
    {
        StairKit kit = StairKit.Wood;
        Assert.Null(kit.HalfFloor);
        static float Ground(float x, float z) => 41f;
        var plan = new StairPlan { Kit = kit.Name, Reached = true };
        TopJoin laid = StairLayout.JoinTops(plan, new StairContinuation(new Vector2(0f, 6f), 0f, 45f, StairPieceKind.Stair),
            new StairContinuation(new Vector2(1f, 10f), 180f, 45f, StairPieceKind.Stair), Ground, StairWidth.TwoStairsMetres, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp);
        Assert.True(laid.Laid, laid.Why);
        Assert.DoesNotContain(plan.Pieces, p => p.Kind == StairPieceKind.Landing && !StairLayout.WholeFloor(p));
    }

    /// <summary>More rises apart than a short flight: refused, as before.</summary>
    [Fact]
    public void TopsFourRisesApartAreNotJoined()
    {
        var plan = new StairPlan { Kit = StairKit.BlackMarble.Name, Reached = true };
        TopJoin join = StairLayout.JoinTops(plan, new StairContinuation(new Vector2(0f, 6f), 0f, 45f, StairPieceKind.Stair),
            new StairContinuation(new Vector2(0f, 16f), 180f, 49f, StairPieceKind.Stair), (x, z) => 44f, 2f, StairKit.BlackMarble, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp);
        Assert.False(join.Laid);
        Assert.Contains("4 rises apart", join.Why);
        Assert.Empty(plan.Pieces);
    }

    /// <summary>A top floor less than a floor short of the other's top edge, straight ahead and level (no flat run fitted:
    /// a floor on from it reached into the other's top): one floor set back over the top floor, ending on the edge.</summary>
    [Fact]
    public void ATopFloorJustShortOfTheOtherIsJoinedByAFloorSetBackOverIt()
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        StairPlan first = StairLayout.LayFlight(new Vector2(0f, 0f), 42f, new[] { 0f, 0f, 0f, 0f }, kit, Ground,
            new[] { StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Stair, StairPieceKind.Landing });
        Vector2 top = new(0f, 9f);
        StairPlan second = StairLayout.LayFlight(top - StairLayout.Forward(180f) * 6f, 42f, new[] { 180f, 180f, 180f }, kit, Ground);
        var from = new StairContinuation(new Vector2(0f, 8f), 0f, 45f, StairPieceKind.Landing);
        var to = new StairContinuation(top, 180f, 45f, StairPieceKind.Stair);
        int before = second.Pieces.Count;
        TopJoin laid = StairLayout.JoinTops(second, from, to, Ground, StairWidth.TwoStairsMetres, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp);
        Assert.True(laid.Laid, laid.Why);
        // One row of floors (its two lanes), its middle at (0, 8).
        var floors = second.Pieces.Skip(before).Where(p => p.Kind == StairPieceKind.Landing).ToList();
        Assert.Equal(StairLayout.Lanes(StairWidth.TwoStairsMetres), floors.Count);
        Vector2 middle = new(floors.Average(p => p.Position.x), floors.Average(p => p.Position.z));
        Assert.True(Vector2.Distance(middle, new Vector2(0f, 8f)) < 0.01f, $"floors' middle at {middle}");
        AssertNoFaults(first.Pieces.Concat(second.Pieces).ToList(), kit);
    }

    /// <summary>A staircase climbing on <paramref name="heading"/> to its top edge <paramref name="top"/> at
    /// <paramref name="height"/>: three stairs, then a floor where <paramref name="floor"/>.</summary>
    private static StairPlan TopAt(Vector2 top, float heading, float height, bool floor, StairKit kit, Func<float, float, float> ground)
    {
        int n = floor ? 4 : 3;
        var headings = Enumerable.Repeat(heading, n).ToArray();
        var kinds = Enumerable.Repeat(StairPieceKind.Stair, 3).Concat(floor ? new[] { StairPieceKind.Landing } : Array.Empty<StairPieceKind>()).ToArray();
        return StairLayout.LayFlight(top - StairLayout.Forward(heading) * (n * StairLayout.PieceRun), height - 3f, headings, kit, ground, kinds);
    }

    /// <summary>Two tops met as the ridge meet meets them: a snapped run from either, else a clipped one from either.</summary>
    private static TopJoin Meet(StairPlan plan, StairContinuation a, StairContinuation b, Func<float, float, float> ground, StairKit kit)
    {
        TopJoin join = default;
        foreach (bool clip in new[] { false, true })
            foreach (var (from, to) in new[] { (a, b), (b, a) })
                if ((join = StairLayout.JoinTops(plan, from, to, ground, 2f, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp, clip)).Laid)
                    return join;
        return join;
    }

    /// <summary>Whether a piece's footprint holds <paramref name="at"/> (within <paramref name="pad"/> of its sides), and its
    /// walking surface there: a floor level, a stair rising from its foot to its top edge.</summary>
    private static bool Surface(StairPiece p, StairKit kit, Vector2 at, float pad, out float height)
    {
        Vector2 d = at - new Vector2(p.Position.x, p.Position.z);
        float along = Vector2.Dot(d, StairLayout.Forward(p.YawDegrees)), aside = Vector2.Dot(d, StairLayout.Right(p.YawDegrees));
        float h = StairLayout.PieceRun / 2f + pad;
        // A stair faces down its flight: its top edge behind it.
        height = p.Kind == StairPieceKind.Stair ? p.Position.y + StairLayout.PieceRise * (1f - along / (StairLayout.PieceRun / 2f)) / 2f : p.Position.y + kit.FloorTop;
        return Mathf.Abs(along) <= h && Mathf.Abs(aside) <= h;
    }

    /// <summary>
    /// Whether two tops' join can be walked: no floor stands on or over a stair's tread (a floor inside its footprint at or
    /// above its surface; a stair sunk into a floor is buried on purpose, its slope coming up out of it), and the walk from
    /// <paramref name="start"/> through the run's pieces (nearest first) to <paramref name="end"/> stays on a stair or floor
    /// (or by a turn's filler) with no step taller than <paramref name="step"/> (a rise by default).
    /// </summary>
    internal static List<string> WalkFaults(IReadOnlyList<StairPiece> pieces, IReadOnlyList<StairPiece> run, StairKit kit, Vector2 start, Vector2 end, float height,
        float step = StairLayout.PieceRise)
    {
        var faults = new List<string>();
        var walked = pieces.Where(p => p.Kind == StairPieceKind.Stair || p.Kind == StairPieceKind.Landing).ToList();
        foreach (StairPiece s in walked.Where(p => p.Kind == StairPieceKind.Stair && !p.Sunk))
            for (float u = -0.9f; u <= 0.91f; u += 0.3f)
                for (float v = -0.9f; v <= 0.91f; v += 0.3f)
                {
                    Vector2 at = new Vector2(s.Position.x, s.Position.z) + StairLayout.Forward(s.YawDegrees) * u + StairLayout.Right(s.YawDegrees) * v;
                    Surface(s, kit, at, 0f, out float tread);
                    foreach (StairPiece f in walked.Where(p => p.Kind == StairPieceKind.Landing))
                        if (Surface(f, kit, at, -0.05f, out float top) && top > tread - 0.05f)
                            faults.Add(FormattableString.Invariant($"floor {f.Position} over the stair {s.Position} at {at}"));
                }
        var path = new List<Vector2> { start };
        var left = run.Where(p => p.Kind == StairPieceKind.Stair || p.Kind == StairPieceKind.Landing).Select(p => new Vector2(p.Position.x, p.Position.z)).ToList();
        while (left.Count > 0)
        {
            Vector2 next = left.OrderBy(c => Vector2.Distance(c, path[path.Count - 1])).First();
            left.Remove(next);
            path.Add(next);
        }
        path.Add(end);
        float at0 = height;
        for (int i = 1; i < path.Count; i++)
        {
            float len = Vector2.Distance(path[i - 1], path[i]);
            for (float t = 0f; t <= len; t += 0.1f)
            {
                Vector2 at = Vector2.Lerp(path[i - 1], path[i], len < 0.001f ? 0f : t / len);
                var under = walked.Select(p => Surface(p, kit, at, 0.02f, out float h) ? h : float.NaN).Where(h => !float.IsNaN(h)).ToList();
                if (under.Count == 0)
                {
                    if (!pieces.Any(p => p.Kind == StairPieceKind.Filler && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), at) < 1.5f))
                        faults.Add(FormattableString.Invariant($"nothing to walk on at {at}"));
                    continue;
                }
                float on = under.OrderBy(h => Mathf.Abs(h - at0)).First();
                if (Mathf.Abs(on - at0) > step + 0.01f)
                    faults.Add(FormattableString.Invariant($"a step of {on - at0:F2} m at {at}"));
                at0 = on;
            }
        }
        return faults;
    }

    /// <summary>Two tops no snapped run joins, the pair otherwise lost (50 of 51 top-to-top joins over six worlds were refused):
    /// off the rise (half a rise, a rise and a half, 0.4 of one), closer than a floor and out of line, or the other top lower.
    /// Joined by snapping to one top and clipping the other: the end floor over the other's top floor (or on its top stair's
    /// edge) within a walker's step, or, more than a step over a top floor, on its far edge with one more stair sunk into that
    /// floor (<paramref name="sunk"/>), its slope coming up out of it. Walkable at the walker's step: no tread covered, no step
    /// over 0.2 m (no clip stands up to half a rise over the top it meets: the half-rise
    /// row meets on a sunk stair, not with a 0.5 m step; the rows 0.6 apart between two top stairs and 1.4
    /// apart half a metre aside would leave a 0.4 m step and are refused, see TopsAClipCannotJoinAreRefused; the rise and a half
    /// between two top floors is joined in line: AClipTheCapRefusesGivesWayToTheOneItTiedWith).</summary>
    [Theory]
    [InlineData(0f, 4f, 0.5f, true, true, 1, 1)]
    [InlineData(0.6f, 1f, 0f, true, true, 0, 0)]
    [InlineData(0f, 4f, -0.4f, false, true, 0, 1)]
    public void TopsNoSnappedRunJoinsAreJoinedByClippingOne(float aside, float gap, float rise, bool firstFloor, bool secondFloor, int stairs, int sunk)
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        float firstEnd = firstFloor ? 8f : 6f;
        StairPlan first = TopAt(new Vector2(0f, firstEnd), 0f, 45f, firstFloor, kit, Ground);
        Vector2 top = new(aside, firstEnd + gap);
        StairPlan second = TopAt(top, 180f, 45f + rise, secondFloor, kit, Ground);
        var a = new StairContinuation(new Vector2(0f, firstEnd), 0f, 45f, firstFloor ? StairPieceKind.Landing : StairPieceKind.Stair);
        var b = new StairContinuation(top, 180f, 45f + rise, secondFloor ? StairPieceKind.Landing : StairPieceKind.Stair);
        Assert.False(StairLayout.JoinTops(second, a, b, Ground, 2f, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp).Laid);
        Assert.False(StairLayout.JoinTops(second, b, a, Ground, 2f, kit, RoadStairRuns.CrestStubJoinReach, StairLayout.StepUp).Laid);
        int before = second.Pieces.Count;
        TopJoin laid = Meet(second, a, b, Ground, kit);
        Assert.True(laid.Laid, laid.Why);
        var run = second.Pieces.Skip(before).ToList();
        Assert.Equal(stairs, run.Count(p => p.Kind == StairPieceKind.Stair && !p.Sunk));
        Assert.Equal(sunk, run.Count(p => p.Sunk));
        Assert.Equal(sunk == 1, laid.Sunk);
        var all = first.Pieces.Concat(second.Pieces).ToList();
        // From the middle of the first's top row to the middle of the second's.
        Vector2 Row(StairContinuation t) => t.Edge - StairLayout.Forward(t.Heading) * (StairLayout.PieceRun / 2f);
        var faults = WalkFaults(all, run, kit, Row(a), Row(b), 45f - (firstFloor ? 0f : 0.5f), StairLayout.StepUp);
        Assert.True(faults.Count == 0, string.Join("\n", faults.Take(10)));
    }

    /// <summary>
    /// A clip whose end floor would stand more than a step over the top floor it meets ("0.2, if above
    /// an extra stair clipping into the one below it", as a foot over a road): the run ends on that top's far edge, in line and
    /// centred on its row, and one stair is sunk into the top's floor, as a foot's into a road (StairLayout.SinkStep's
    /// geometry): its top on the edge at the run's floor, a rise down, its footprint the top's row exactly, uncut and marked
    /// sunk, its slope coming up out of the floor. From a top stair at 45, level floors north to a top floor 0.4 under it.
    /// </summary>
    [Fact]
    public void AClipMoreThanAStepOverATopFloorMeetsItOnAStairSunkIntoIt()
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        var a = new StairContinuation(new Vector2(0f, 6f), 0f, 45f, StairPieceKind.Stair);
        var b = new StairContinuation(new Vector2(0f, 10f), 180f, 44.6f, StairPieceKind.Landing);
        StairPlan first = TopAt(a.Edge, 0f, 45f, false, kit, Ground);
        StairPlan second = TopAt(b.Edge, 180f, 44.6f, true, kit, Ground);
        int before = second.Pieces.Count;
        TopJoin laid = Meet(second, a, b, Ground, kit);
        Assert.True(laid.Laid, laid.Why);
        Assert.True(laid.Sunk);
        var run = second.Pieces.Skip(before).ToList();
        StairPiece sunk = Assert.Single(run, p => p.Sunk);
        Assert.Equal(StairPieceKind.Stair, sunk.Kind);
        Assert.Equal(kit.Stair, sunk.Prefab);
        // On the top's row (its far edge at 0,10, its back at 0,12): centred on it, climbing to the edge (a stair faces down).
        Assert.Equal(0f, sunk.Position.x, 3);
        Assert.Equal(11f, sunk.Position.z, 3);
        Assert.Equal(0f, sunk.YawDegrees, 3);
        // A rise down from the run's floor: its top at 45 on the edge, its low edge at 44 inside the floor at 44.6.
        Assert.Equal(44f, sunk.Position.y, 3);
        StairPiece end = run.Where(p => p.Kind == StairPieceKind.Landing).OrderBy(p => p.Position.z).Last();
        Assert.True(StairLayout.Walkable(sunk.Position.y + StairLayout.PieceRise, end.Position.y + kit.FloorTop), "the stair's top meets the run's floor");
        Assert.True(sunk.Position.y < 44.6f && sunk.Position.y + StairLayout.PieceRise > 44.6f, "its slope comes up out of the top's floor");
        // The run's floors stop on the edge: none reaches into the top's row.
        Assert.All(run.Where(p => p.Kind == StairPieceKind.Landing), p => Assert.True(p.Position.z <= 9.01f, $"floor at {p.Position}"));
        Assert.Equal(1, run.Count(p => p.Kind == StairPieceKind.Stair));
        var faults = WalkFaults(first.Pieces.Concat(second.Pieces).ToList(), run, kit, new Vector2(0f, 5f), new Vector2(0f, 11f), 44.5f, StairLayout.StepUp);
        Assert.True(faults.Count == 0, string.Join("\n", faults.Take(10)));
    }

    /// <summary>Two top floors that already overlap, the higher within a walker's step of the other, are joined as they stand,
    /// nothing laid: at RoadSeedD 8605,-2712 two level top floors with centres 1.3 m apart, turned 45 degrees, are joined rather than refused
    /// (closer than a floor, no run fits). More than a step apart they are not (at RoadSeedC 496,-6882 two 0.2 m apart, the
    /// second's half a rise under the first's, would leave a 0.5 m
    /// step): a stair sunk into the lower would lie under the higher, which overlaps it, so none is laid, and no run fits
    /// these two either.</summary>
    [Theory]
    [InlineData(3.0f, -0.7f, 135f, 0f, true)]
    [InlineData(0.4f, -0.5f, 225f, -0.15f, true)]
    [InlineData(0.4f, -0.5f, 225f, -0.35f, false)]
    [InlineData(0.4f, -0.5f, 225f, -0.5f, false)]
    [InlineData(3.0f, -0.7f, 135f, 0.35f, false)]
    public void TopFloorsThatAlreadyOverlapAreJoinedAsTheyStandWithinAStep(float x, float z, float heading, float rise, bool joined)
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        var plan = new StairPlan { Kit = kit.Name, Reached = true };
        var first = new StairContinuation(new Vector2(0f, 0f), 270f, 45f, StairPieceKind.Landing);
        var second = new StairContinuation(new Vector2(x, z), heading, 45f + rise, StairPieceKind.Landing);
        TopJoin join = Meet(plan, first, second, Ground, kit);
        Assert.True(join.Laid == joined, join.Why);
        Assert.Empty(plan.Pieces);
    }

    /// <summary>The walk check fails a floor laid over a stair's treads, and a walk that steps more than a rise.</summary>
    [Fact]
    public void TheWalkCheckFailsACoveredTreadAndATallStep()
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        StairPlan flight = TopAt(new Vector2(0f, 6f), 0f, 45f, false, kit, Ground);
        StairPlan over = TopAt(new Vector2(0f, 10f), 0f, 45f, true, kit, Ground);
        StairPiece floor = over.Pieces.Last(p => p.Kind == StairPieceKind.Landing);
        // The floor set back two metres, over the flight's top stair.
        floor.Position = new Vector3(floor.Position.x, 44.6f - kit.FloorTop, 5f);
        var pieces = flight.Pieces.Append(floor).ToList();
        Assert.Contains(WalkFaults(pieces, new[] { floor }, kit, new Vector2(0f, 1f), new Vector2(0f, 5f), 42.5f), f => f.Contains("over the stair"));
        floor.Position = new Vector3(0f, 47f - kit.FloorTop, 7f);
        Assert.Contains(WalkFaults(pieces, new[] { floor }, kit, new Vector2(0f, 5f), new Vector2(0f, 7f), 44.5f), f => f.Contains("a step of"));
    }

    /// <summary>
    /// Two top floors facing each other 6 m apart, a rise and a half apart (45 and 46.5, the ground at 41): the clip ranked
    /// first, on from the lower top to the higher one's edge with a stair sunk into that floor, has its floors 6 m over the
    /// ground, over the walkway cap, and is refused; the one it ties with (the same length), in line with the higher top
    /// from the lower one's edge with a stair sunk into the lower floor, stands within the cap and is laid. Until the join
    /// tried the next run in rank it kept the first and lost the pair. The walk is checked down from the higher top: the
    /// walk check follows the nearest surface, so it cannot climb a sunk stair's slope out of the floor it is sunk into.
    /// </summary>
    [Fact]
    public void AClipTheCapRefusesGivesWayToTheOneItTiedWith()
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        var a = new StairContinuation(new Vector2(0f, 8f), 0f, 45f, StairPieceKind.Landing);
        var b = new StairContinuation(new Vector2(0f, 14f), 180f, 46.5f, StairPieceKind.Landing);
        StairPlan first = TopAt(a.Edge, a.Heading, a.Height, true, kit, Ground);
        StairPlan second = TopAt(b.Edge, b.Heading, b.Height, true, kit, Ground);
        int before = second.Pieces.Count;
        TopJoin laid = Meet(second, a, b, Ground, kit);
        Assert.True(laid.Laid, laid.Why);
        Assert.InRange(laid.Highest, 0f, StairKit.WalkwayCap);
        Assert.True(laid.Sunk);
        var run = second.Pieces.Skip(before).ToList();
        StairPiece sunk = Assert.Single(run, p => p.Sunk);
        // Sunk into the lower top's floor, on its row: the run's floors a rise over it at 45.5, half a rise under the higher.
        Assert.Equal(7f, sunk.Position.z, 3);
        Assert.All(run.Where(p => p.Kind == StairPieceKind.Landing), p => Assert.Equal(45.5f, p.Position.y + kit.FloorTop, 3));
        Vector2 Row(StairContinuation top) => top.Edge - StairLayout.Forward(top.Heading) * (StairLayout.PieceRun / 2f);
        var faults = WalkFaults(first.Pieces.Concat(second.Pieces).ToList(), run, kit, Row(b), Row(a), b.Height, StairLayout.StepUp);
        Assert.True(faults.Count == 0, string.Join("\n", faults.Take(10)));
    }

    /// <summary>What a clip never joins: tops four rises apart, and two tops side by side climbing the same way (a join would
    /// double back alongside both). Nor a clip that would leave a step over 0.2 m where no stair can be sunk under it:
    /// a top stair 0.4 or 0.6 under the run's floor (a stair laid over it would cover its treads),
    /// and a top floor 0.4 under it but half a metre aside (the sunk stair is aimed at the 2 m row, not a road's width), and
    /// tops 1.4 apart half a metre aside.</summary>
    [Theory]
    [InlineData(0f, 10f, 180f, 4f, true, true)]
    [InlineData(3f, 0f, 0f, 0f, true, true)]
    [InlineData(0f, 4f, 180f, -0.4f, false, false)]
    [InlineData(0f, 4f, 180f, 0.6f, false, false)]
    [InlineData(0.5f, 4f, 180f, -0.4f, false, true)]
    [InlineData(0.5f, 6f, 180f, -1.4f, true, true)]
    public void TopsAClipCannotJoinAreRefused(float aside, float gap, float heading, float rise, bool firstFloor, bool secondFloor)
    {
        StairKit kit = StairKit.BlackMarble;
        static float Ground(float x, float z) => 41f;
        var plan = new StairPlan { Kit = kit.Name, Reached = true };
        float firstEnd = firstFloor ? 8f : 6f;
        TopJoin join = Meet(plan, new StairContinuation(new Vector2(0f, firstEnd), 0f, 45f, firstFloor ? StairPieceKind.Landing : StairPieceKind.Stair),
            new StairContinuation(new Vector2(aside, firstEnd + gap), heading, 45f + rise, secondFloor ? StairPieceKind.Landing : StairPieceKind.Stair), Ground, kit);
        Assert.False(join.Laid);
        Assert.Empty(plan.Pieces);
    }

    /// <summary>The search turns a flight off a flat run with the one owner's rule: edge to edge.</summary>
    [Fact]
    public void TheSearchTurnsAFlightOffAFlatRunEdgeToEdge()
    {
        // Level ground north from the foot, a 1:2 slope rising east beside it: floors north, then a flight turned off them.
        static float Ground(float x, float z) => 0.5f * Mathf.Max(0f, x - 2f);
        StairPlan plan = StairLayout.Build(new Vector2(0f, 0f), new Vector2(12f, 6f), Ground, kit: StairKit.BlackMarble, arriving: 0f);
        Assert.True(plan.Reached, plan.Reason);
        AssertNoFaults(plan.Pieces, StairKit.BlackMarble);
        Assert.Contains(Joins(plan.Pieces, StairKit.BlackMarble), j => !j.straight && j.a.Kind != j.b.Kind);
    }
}
