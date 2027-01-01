using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The one end reader (StairEnds.Read) reads every end the same way whatever the order of its pieces: a wide staircase's row
/// is one unit of the walk (its lanes together), a turn's wedge filler is never the end alone, and a way off or a join off any
/// lane of the end's row is the end's. Read piece by piece, the walk stepped across a row's lanes as well as along them, and a
/// 4 m end's verdict hung on which lane the walk set off from and on float noise: a viaduct's end stair joined to the deck off
/// one lane read a miss, a top finished on two floors read a stair down laid past them. Each case here is read with its
/// pieces in their laid order, reversed, and with each row's lanes swapped, and must read the same.
/// </summary>
[Collection("StairLayout")]
public class StairEndsRowTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public StairEndsRowTests() { RoadSpatialGrid.Clear(); StairStructures.Reset(); }
    public void Dispose()
    {
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        _scope.Dispose();
    }

    private const float Dry = 40f;

    /// <summary>The run with its pieces in three orders: as laid, reversed, and each pair of pieces abreast (a row's two lanes:
    /// one kind, one height, side by side) swapped.</summary>
    private static IEnumerable<(string order, StairRun run)> Orders(StairRun laid)
    {
        StairRun With(IEnumerable<StructurePiece> pieces)
        {
            var r = new StairRun { From = laid.From, To = laid.To, Width = laid.Width, FromMeet = laid.FromMeet, ToMeet = laid.ToMeet };
            r.Pieces.AddRange(pieces);
            return r;
        }
        yield return ("as laid", With(laid.Pieces));
        yield return ("reversed", With(Enumerable.Reverse(laid.Pieces)));
        var swapped = new List<StructurePiece>(laid.Pieces);
        for (int i = 0; i + 1 < swapped.Count; i++)
            if (swapped[i].Kind == swapped[i + 1].Kind && FloatBits.Abs(swapped[i].Position.y - swapped[i + 1].Position.y) < 0.01f)
            {
                (swapped[i], swapped[i + 1]) = (swapped[i + 1], swapped[i]);
                i++;
            }
        yield return ("lanes swapped", With(swapped));
    }

    /// <summary>The end (top or foot) read in every order, and its one line: every order reads it the same.</summary>
    private static StairEnds.End ReadInEveryOrder(StairRun laid, Func<float, float, float> ground, IReadOnlyList<StructurePiece>? others, bool top)
    {
        StairEnds.End? firstRead = null;
        string? firstLine = null;
        foreach (var (order, run) in Orders(laid))
        {
            StairEnds.End end = StairEnds.Read(run, ground, TestRecord.Current, others).Single(e => e.Top == top);
            string line = StairEnds.Line(end);
            if (firstLine == null) (firstRead, firstLine) = (end, line);
            else Assert.True(line == firstLine, $"{order}: {line}; as laid: {firstLine}");
        }
        return firstRead!;
    }

    private static StructurePiece Piece(StructurePieceKind kind, string prefab, float x, float y, float z, float yaw) =>
        new() { Kind = kind, Prefab = prefab, Position = new Vector3(x, y, z), YawDegrees = yaw };

    /// <summary>A viaduct's end stair as generated (a 4 m blackmarble flight turning onto the deck's end at -8929,2640, its top
    /// row's lanes at -8930,2641 and -8930,2639, a turn's wedge fillers behind it), the deck on past its top: joined to the
    /// next staircase in every order. Read piece by piece, its filler off the near lane read first and the join off the far
    /// lane was never tried: a miss as built.</summary>
    [Fact]
    public void AViaductsEndStairIsJoinedToTheDeckInEveryOrder()
    {
        // Its top pieces as generated (the stair end's last turns; its foot, further down, is not read here).
        var run = new StairRun { From = new Vector2(-8935.568f, 2647.334f), To = new Vector2(-8929f, 2640f), Width = 4f };
        const StructurePieceKind S = StructurePieceKind.StairStep, F = StructurePieceKind.StairFiller;
        run.Pieces.AddRange(new[]
        {
            Piece(S, "blackmarble_stair", -8935.568f, 86.162f, 2647.334f, 22.5f),
            Piece(F, "blackmarble_floor", -8934.486f, 86.662f, 2645.803f, 337.5f), Piece(F, "blackmarble_floor", -8936.334f, 86.662f, 2645.038f, 337.5f),
            Piece(F, "blackmarble_floor", -8936.334f, 86.662f, 2645.486f, 22.5f),
            Piece(S, "blackmarble_stair", -8933.721f, 87.162f, 2643.955f, 337.5f), Piece(S, "blackmarble_stair", -8935.568f, 87.162f, 2643.190f, 337.5f),
            Piece(F, "blackmarble_2x1x1", -8933.475f, 87.662f, 2643.061f, 135f), Piece(F, "blackmarble_2x1x1", -8934.889f, 87.662f, 2641.646f, 135f),
            Piece(F, "blackmarble_2x1x1", -8934.994f, 87.662f, 2641.804f, 157.5f),
            Piece(S, "blackmarble_stair", -8932.414f, 88.162f, 2642.000f, 315f), Piece(S, "blackmarble_stair", -8933.828f, 88.162f, 2640.586f, 315f),
            Piece(F, "blackmarble_floor", -8932.000f, 88.662f, 2641.000f, 270f), Piece(F, "blackmarble_floor", -8932.000f, 88.662f, 2639.000f, 270f),
            Piece(F, "blackmarble_floor", -8932.414f, 88.662f, 2639.171f, 315f),
            Piece(S, "blackmarble_stair", -8930.000f, 89.162f, 2641.000f, 270f), Piece(S, "blackmarble_stair", -8930.000f, 89.162f, 2639.000f, 270f),
        });
        // The deck on from the end stair's top, level with it, well over the ground.
        var deck = new List<StructurePiece>();
        foreach (float z in new[] { 2639f, 2641f })
            foreach (float x in new[] { -8928f, -8926f, -8924f })
                deck.Add(Piece(StructurePieceKind.StairFloor, "blackmarble_floor", x, 89.66f, z, 0f));
        StairEnds.End end = ReadInEveryOrder(run, (x, z) => 60f, deck, top: true);
        Assert.True(end.Joined && end.Verdict == StairEnds.Verdict.Ok, StairEnds.Line(end));
    }

    /// <summary>A straight flight (a deck flight's or a road's) <paramref name="lanes"/> lanes wide, its top and foot each met by
    /// the next staircase off one lane only (<paramref name="laneX"/>), the ground falling away off both ends: both ends
    /// joined, in every order, off either lane.</summary>
    [Theory]
    [InlineData(2, 1f)]
    [InlineData(2, -1f)]
    public void AFlightsTopAndFootMetOffOneLaneAreJoinedInEveryOrder(int lanes, float laneX)
    {
        const int rows = 4;
        float width = 2f * lanes;
        float[] xs = { -1f, 1f };
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, rows * StairLayout.PieceRun), Width = width };
        for (int r = 0; r < rows; r++)
            foreach (float x in xs)
                run.Pieces.Add(Piece(StructurePieceKind.StairStep, "stone_stair", x, Dry + r * StairLayout.PieceRise, (r + 0.5f) * StairLayout.PieceRun, 180f));
        float top = Dry + rows * StairLayout.PieceRise;
        var next = new List<StructurePiece>
        {
            Piece(StructurePieceKind.StairFloor, "stone_floor_2x2", laneX, top - StairLayout.PieceRise / 2f, (rows + 0.5f) * StairLayout.PieceRun, 180f),
            Piece(StructurePieceKind.StairFloor, "stone_floor_2x2", laneX, Dry - StairLayout.PieceRise / 2f, -0.5f * StairLayout.PieceRun, 180f),
        };
        float Ground(float x, float z) => Dry - 6f;
        foreach (bool atTop in new[] { true, false })
        {
            StairEnds.End end = ReadInEveryOrder(run, Ground, next, atTop);
            Assert.True(end.Joined && end.Verdict == StairEnds.Verdict.Ok, FormattableString.Invariant($"{lanes} lane(s), next off x {laneX}, {(atTop ? "top" : "foot")}: {StairEnds.Line(end)}"));
        }
    }

    /// <summary>An approach's top finished on its floors (StairLayout.AddTopFloor), 4 m, at six headings, read as laid
    /// (RoadNetworkGenerator.RunOf) in every order: finished, its floors laid past its top stair row and no stair down, as its
    /// plan's finish reads it (RoadStairRuns.TopEnd). This is the geometry the 4 m top read "2 floors + 1 stair down" in, its
    /// far lane and the floor off its near lane as far along the walk, float noise deciding which came first.</summary>
    [Fact]
    public void AnApproachsTopFinishedOnItsFloorsIsFinishedInEveryOrder()
    {
        const int lanes = 2;
        const int rows = 4;
        float width = 2f * lanes;
        float[] xs = { -1f, 1f };
        float top = Dry + rows * StairLayout.PieceRise;
        float Flat(float x, float z) => z >= rows * StairLayout.PieceRun ? top - StairLayout.StepUp / 2f
            : Dry + z * StairLayout.PieceRise / StairLayout.PieceRun - 0.1f;
        foreach (float heading in new[] { 0f, 0.001f, -0.001f, 22.5f, 45f, 337.5f })
        {
            Quaternion turn = Quaternion.Euler(0f, heading, 0f);
            Func<float, float, float> ground = (x, z) => { Vector3 b = Quaternion.Inverse(turn) * new Vector3(x, 0f, z); return Flat(b.x, b.z); };
            var plan = new StairPlan
            {
                Kit = "stone", Reached = true, StartHeading = heading, EndHeading = heading, Width = width,
                End = turn * new Vector3(0f, top, rows * StairLayout.PieceRun),
            };
            for (int r = 0; r < rows; r++)
                foreach (float x in xs)
                    plan.Pieces.Add(new StairPiece
                    {
                        Kind = StairPieceKind.Stair, Prefab = "stone_stair", YawDegrees = 180f + heading,
                        Position = turn * new Vector3(x, Dry + r * StairLayout.PieceRise, (r + 0.5f) * StairLayout.PieceRun),
                    });
            plan.Stairs = lanes * rows;
            Assert.True(StairLayout.AddTopFloor(plan, ground, width).pieces > 0, FormattableString.Invariant($"heading {heading}: no floor laid"));
            Vector2 foot = new(plan.Pieces[0].Position.x, plan.Pieces[0].Position.z);
            StairRun laid = RoadNetworkGenerator.RunOf(foot, new Vector2(plan.End.x, plan.End.z), plan, StairKit.Stone, atLocation: true);
            // Read where its walker steps off it (StairRun.ToMeet = RoadStairRuns.TopOf, its finish's exit edge), not at its top
            // stair's edge.
            Assert.Equal(RoadStairRuns.TopOf(plan), laid.ToMeet);
            StairEnds.End end = ReadInEveryOrder(laid, ground, null, top: true);
            StairEnds.End planned = RoadStairRuns.TopEnd(plan, ground, TestRecord.Current)!;
            string at = FormattableString.Invariant($"{lanes} lane(s), heading {heading}: as laid {StairEnds.Line(end)}; as planned {StairEnds.Line(planned)}");
            Assert.True(StairEnds.Finished(end) && StairEnds.Finished(planned), at);
            Assert.True(end.StairsPast == 0 && end.FloorsPast == lanes, at);
            Assert.Equal(StairEnds.Line(planned), StairEnds.Line(end));
            Assert.Equal(StairEnds.Line(planned), StairEnds.Line(StairEnds.Read(laid, ground, TestRecord.Current).Single(e => e.Top)));
        }
    }
}
