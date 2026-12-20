using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Room beyond an end (StairEnds.RoomBeyond, in the one end reader's way-off test): past the
/// edge a staircase end is stepped off by, a zone the edge's width and one road width deep, free of the staircase's own pieces;
/// where no road is met there, its ground rising or falling over the whole zone within the road's grade cap (the step onto it is
/// the reader's own step-off read); the floors laid past the last stair count toward its depth; a road under
/// the flight's own pieces is never its walk-off. Tops and feet alike (one reader). Thresholds are the owners' own
/// (StairEnds.BeyondDepth, RoadRules.GradeCap).
/// </summary>
[Collection("StairLayout")]
public class StairEndsBeyondTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    public StairEndsBeyondTests() { RoadSpatialGrid.Clear(); StairStructures.Reset(); }
    public void Dispose()
    {
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        _scope.Dispose();
    }

    private const float Dry = 40f;
    private const int Stairs = 6;
    private static float TopWalk => Dry + Stairs * StairLayout.PieceRise;

    /// <summary>A 2 m flight walking +z from its foot at z = 0 (<see cref="Stairs"/> stairs), with a floor laid past its top
    /// (z 12..14) and, where asked, one laid past its foot (z -2..0).</summary>
    private static StairRun Flight(bool footFloor)
    {
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, Stairs * StairLayout.PieceRun), Width = 2f };
        for (int i = 0; i < Stairs; i++)
            run.Pieces.Add(new StructurePiece
            {
                Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", YawDegrees = 180f,
                Position = new Vector3(0f, Dry + i * StairLayout.PieceRise, (i + 0.5f) * StairLayout.PieceRun),
            });
        run.Pieces.Add(Floor(TopWalk, (Stairs + 0.5f) * StairLayout.PieceRun));
        if (footFloor) run.Pieces.Insert(0, Floor(Dry, -0.5f * StairLayout.PieceRun));
        return run;
    }

    private static StructurePiece Floor(float walk, float z) => new()
    {
        Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", YawDegrees = 180f,
        Position = new Vector3(0f, walk - StairKit.FloorTopOf("stone_floor_2x2"), z),
    };

    /// <summary>The ground: under the flight a tenth under its walk; past each end level with it for <paramref name="level"/>
    /// metres past the end's exit edge (the floor's far edge where one is laid, else the stair's), then <paramref name="beyond"/>
    /// (metres further out -> height off the level). Beside a floor laid past an end the ground falls away as the cliff does (a
    /// ridge's narrow crest), so the floor is walked off straight on alone (the way off is found, side or front).</summary>
    private static Func<float, float, float> Ground(float topLevel, float footLevel, Func<float, float> beyond, bool footFloor)
    {
        float topEdge = (Stairs + 1) * StairLayout.PieceRun, footEdge = footFloor ? -StairLayout.PieceRun : 0f;
        return (x, z) =>
        {
            if (Mathf.Abs(x) > 1.05f && (z >= topEdge - StairLayout.PieceRun || footFloor && z <= 0f))
                return (z > 0f ? TopWalk : Dry) - 0.05f + beyond(1000f);
            if (z >= topEdge) { float d = z - topEdge; return TopWalk - 0.05f + (d <= topLevel ? 0f : beyond(d - topLevel)); }
            if (z <= footEdge) { float d = footEdge - z; return Dry - 0.05f + (d <= footLevel ? 0f : beyond(d - footLevel)); }
            return Mathf.Clamp(Dry + z * StairLayout.PieceRise / StairLayout.PieceRun, Dry, TopWalk) - 0.1f;
        };
    }

    private static (StairEnds.End top, StairEnds.End foot) Ends(StairRun run, Func<float, float, float> ground)
    {
        List<StairEnds.End> ends = StairEnds.Read(run, ground, TestRecord.Current);
        return (ends.Single(e => e.Top), ends.Single(e => !e.Top));
    }

    private static Func<float, float> Cliff => _ => -3f;

    /// <summary>A foot (bare stair) and a top (a floor laid past it), the ground past each within a step a floor's size out,
    /// then a cliff: the zone beyond each exit is one road width deep less the floors laid past the last stair. The bare
    /// foot needs 4 m of walkable ground past its stair; the top's floor run of 2 m counts toward its 4 m (the owner's flex), so
    /// it needs 2 m past the floor. Mirror: the same rule at both ends, one reader. A cliff within a floor's size is the end
    /// reader's own step-off read (a plain gap, no edge steps off), not the room beyond.</summary>
    [Theory]
    [InlineData(1.5f, false, false)]
    [InlineData(2.5f, true, false)]
    [InlineData(4.5f, true, true)]
    public void AnEndNeedsARoadWidthOfWalkableGroundBeyondItsExitTheFloorsPastCounting(float level, bool topOk, bool footOk)
    {
        StairRun run = Flight(footFloor: false);
        var (top, foot) = Ends(run, Ground(level, level, Cliff, footFloor: false));
        Assert.True((top.Verdict == StairEnds.Verdict.Ok) == topOk, StairEnds.Line(top));
        Assert.True((foot.Verdict == StairEnds.Verdict.Ok) == footOk, StairEnds.Line(foot));
        if (!topOk && level >= StairLayout.PieceRun) Assert.Contains("no room beyond", top.Why);
        if (!footOk && level >= StairLayout.PieceRun) Assert.Contains("no room beyond", foot.Why);
    }

    /// <summary>The mirror: a floor laid past each end, the same ground past each, the same verdict at the top and the foot.</summary>
    [Theory]
    [InlineData(1.5f, false)]
    [InlineData(2.5f, true)]
    public void ATopAndAFootWithAFloorPastAreJudgedAlike(float level, bool ok)
    {
        StairRun run = Flight(footFloor: true);
        var (top, foot) = Ends(run, Ground(level, level, Cliff, footFloor: true));
        Assert.True((top.Verdict == StairEnds.Verdict.Ok) == ok, StairEnds.Line(top));
        Assert.True((foot.Verdict == StairEnds.Verdict.Ok) == ok, StairEnds.Line(foot));
    }

    /// <summary>Walkable at road grade, over the whole zone (its rise over the 4 m, not metre by metre): ground
    /// climbing away from the foot's edge within the road's cap is room beyond; climbing half as steep again is not.</summary>
    [Theory]
    [InlineData(0.30f, true)]
    [InlineData(0.55f, false)]
    public void GroundBeyondClimbingWithinTheRoadsCapIsRoom(float grade, bool ok)
    {
        Assert.True(grade < RoadConstants.DefaultMaxRoadGrade == ok);
        StairRun run = Flight(footFloor: false);
        var (_, foot) = Ends(run, Ground(0f, 0f, d => grade * d, footFloor: false));
        Assert.True((foot.Verdict == StairEnds.Verdict.Ok) == ok, StairEnds.Line(foot));
    }

    /// <summary>
    /// In game, a deck flight's foot at -4584,41,-4781, as the end reader read it: "foot at (-4584.0,42.00,-4783.0): drop
    /// -1.45/-1.49 -> short, laid bare stair, walk-off -0.03 OK": a 4 m flight of five rows down off a viaduct's deck, its bottom
    /// row sunk in the rock, the ground past its foot rising 1.45 m in a floor's size; its road starting under its second row and
    /// leaving sideways (west). The foot is not stepped off onto the road's surface under its own rows: that
    /// road is no way off, and straight on the rock climbs 2.5 m in 4 m: no room beyond, a gap, refused, the search's next finish
    /// or layout tried.
    /// </summary>
    [Fact]
    public void ADeckFlightsFootSunkInTheRockWithItsRoadUnderItsRowsHasNoRoomBeyond()
    {
        var run = new StairRun { From = new Vector2(-4584f, -4783f), To = new Vector2(-4584f, -4791f), Width = 4f };
        // The run as laid: rows y41..45, z -4782..-4790, lanes x -4583 and -4585, yaw 0 (climbing -z).
        for (int r = 0; r < 5; r++)
            foreach (float x in new[] { -4583f, -4585f })
                run.Pieces.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairStep, Prefab = "blackmarble_stair", YawDegrees = 0f,
                    Position = new Vector3(x, 41.002f + r, -4782f - 2f * r),
                });
        // Past the foot (z > -4783) the rock rises 1.45 m in a floor's size (the reader's far corners +1.45/+1.49), up to the
        // natural 44.5; under the flight the ground is cut to the road's 42.0 under its second row, then to just under its walk.
        float Ground(float x, float z) =>
            z >= -4783f ? Mathf.Min(42f + 0.725f * (z + 4783f), 44.5f)
            : z >= -4786f ? 42f
            : 42f + (-4783f - z) * 0.5f - 0.1f;
        // Its road: starting under the second row and leaving west at 42.0.
        var points = new List<Vector2> { new(-4584f, -4785f), new(-4584.95f, -4784.88f), new(-4585.9f, -4784.76f) };
        for (int k = 1; k <= 12; k++) points.Add(new Vector2(-4585.9f - k, -4784.6f));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.Select(_ => 42f).ToList(),
            points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 15f, false));
        StairEnds.End foot = StairEnds.Read(run, StairEnds.WithRoads(Ground), TestRecord.Current).Single(e => !e.Top);
        Assert.True(foot.Edge is Vector3 edge && Mathf.Abs(edge.z + 4783f) < 0.01f && Mathf.Abs(edge.y - 42f) < 0.01f, StairEnds.Line(foot));
        Assert.True(foot.Verdict == StairEnds.Verdict.Gap, StairEnds.Line(foot));
        Assert.Contains("no room beyond", foot.Why);
    }

    /// <summary>
    /// A bare foot whose low edge's slope meets ground 0.8 m over its walk (a rise over it at most, the end reader's step off a
    /// stair's low edge), the ground past a floor's size then climbing or falling <paramref name="change"/> m to the zone's far side:
    /// the rise is measured from the ground the walker steps onto, not the walk, so the two directions are judged alike (from the
    /// walk, falling ground passed up to 2.6 m and rising ground was refused from 0.7 m).
    /// </summary>
    [Theory]
    [InlineData(1.0f, true)]
    [InlineData(1.8f, false)]
    public void ASunkFootsRoomBeyondIsMeasuredFromTheGroundSteppedOntoBothWays(float change, bool ok)
    {
        const float sunk = 0.8f;
        StairRun run = Flight(footFloor: false);
        foreach (float sign in new[] { 1f, -1f })
        {
            float Ground(float x, float z)
            {
                if (z >= 0f) return Mathf.Clamp(Dry + z * StairLayout.PieceRise / StairLayout.PieceRun, Dry, TopWalk) - 0.1f;
                float d = -z;
                return Dry + sunk + (d <= StairLayout.PieceRun ? 0f : sign * change * (d - StairLayout.PieceRun) / StairLayout.PieceRun);
            }
            StairEnds.End foot = StairEnds.Read(run, Ground, TestRecord.Current).Single(e => !e.Top);
            Assert.True((foot.Verdict == StairEnds.Verdict.Ok) == ok, (sign > 0 ? "rising: " : "falling: ") + StairEnds.Line(foot));
            if (!ok) Assert.Contains("no room beyond", foot.Why);
        }
    }

    /// <summary>
    /// In game, the same deck flight's foot as the finished ground left it (the end audit: "foot at (-4584.0,42.00,-4783.0): drop
    /// -1.45/-1.49 -> short, laid bare stair, walk-off -0.03 OK"): stepped off over its sunk bottom row at the row's high edge, the
    /// ground there 42.0, then rising 1.45 m in a floor's size over the sunk row and levelling off; its road leaving west from
    /// under its second row. Read at the zone's far side alone (1.5 m up in 4 m, within the cap and a step) it was kept; 1.45 m up
    /// in the first 2 m is past the cap over that distance: no room beyond, a gap.
    /// </summary>
    [Fact]
    public void ADeckFlightsFootOverItsSunkRowAsTheFinishedGroundLeftItHasNoRoomBeyond()
    {
        var run = new StairRun { From = new Vector2(-4584f, -4783f), To = new Vector2(-4584f, -4791f), Width = 4f };
        for (int r = 0; r < 5; r++)
            foreach (float x in new[] { -4583f, -4585f })
                run.Pieces.Add(new StructurePiece
                {
                    Kind = StructurePieceKind.StairStep, Prefab = "blackmarble_stair", YawDegrees = 0f,
                    Position = new Vector3(x, 41.002f + r, -4782f - 2f * r),
                });
        float Ground(float x, float z) =>
            z >= -4783f ? Mathf.Min(42f + 0.735f * (z + 4783f), 43.47f)
            : z >= -4786f ? 42f
            : 42f + (-4783f - z) * 0.5f - 0.1f;
        var points = new List<Vector2> { new(-4584f, -4785f), new(-4584.95f, -4784.88f), new(-4585.9f, -4784.76f) };
        for (int k = 1; k <= 12; k++) points.Add(new Vector2(-4585.9f - k, -4784.6f));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.Select(_ => 42f).ToList(),
            points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 15f, false));
        StairEnds.End foot = StairEnds.Read(run, StairEnds.WithRoads(Ground), TestRecord.Current).Single(e => !e.Top);
        Assert.True(foot.Verdict == StairEnds.Verdict.Gap, StairEnds.Line(foot));
        Assert.Contains("no room beyond", foot.Why);
    }

    /// <summary>A foot with a floor laid past it, walked off ahead and to either side on level ground: each way off keeps its own
    /// room beyond; a body in one zone leaves the others (BeyondMet refuses only when every way off is met), and a body in every
    /// zone refuses.</summary>
    [Fact]
    public void AnEndKeepsAWayOffWhileAnyOfItsZonesBeyondIsClearOfTheBodies()
    {
        var plan = new StairPlan { Kit = "stone", Width = 2f, Reached = true, StartHeading = 0f, EndHeading = 0f, End = new Vector3(0f, Dry + 4f, 8f) };
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Prefab = "stone_floor_2x2", Position = new Vector3(0f, Dry - StairKit.FloorTopOf("stone_floor_2x2"), -1f), YawDegrees = 180f });
        for (int r = 0; r < 4; r++)
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(0f, Dry + r, 2f * r + 1f), YawDegrees = 180f });
        plan.Stairs = 4;
        float Ground(float x, float z) => Dry + (z <= 0f ? -0.05f : z >= 8f ? 3.95f : z * 0.5f - 0.1f);
        StairEnds.End? foot = RoadStairRuns.FootEnd(plan, Ground, TestRecord.Current);
        Assert.True(foot is { Verdict: StairEnds.Verdict.Ok }, foot == null ? "no foot" : StairEnds.Line(foot));
        Assert.True(foot!.Beyond is { Count: > 1 }, $"zones beyond: {foot.Beyond?.Count ?? 0}");
        StairKeepOut.Box Body(float x, float z) => new(new Vector2(x, z), new Vector2(1f, 0f), 0.5f, 0.5f, Dry - 1f, Dry + 3f);
        Assert.Null(RoadStairRuns.BeyondMet(plan, new StairKeepOut(new[] { Body(0f, -3.5f) }), Ground, TestRecord.Current));
        var everywhere = new List<StairKeepOut.Box>();
        foreach (float x in new[] { -3.5f, -2.5f, -1.5f, 0f, 1.5f, 2.5f, 3.5f })
            foreach (float z in new[] { -4.5f, -3.5f, -2.5f, -1.5f, -0.5f })
                if (Mathf.Abs(x) > 1.2f || z < -2.2f) everywhere.Add(Body(x, z));
        Assert.StartsWith(StairEnds.NoRoomBeyond, RoadStairRuns.BeyondMet(plan, new StairKeepOut(everywhere), Ground, TestRecord.Current));
    }

    /// <summary>Pinned as it stands (not yet changed, logged for later): an end is met by a road where any one of its edge's three
    /// points (its corners 0.8 of the way out and its middle) steps onto a road's surface just past it; then neither its ground
    /// nor bodies beyond are judged (the road's own planning is). A road passing one corner of a bare foot, the ground past it a
    /// cliff, reads the foot onto that road.</summary>
    [Fact]
    public void AFootTouchedByARoadAtOneCornerIsReadOntoThatRoad()
    {
        StairRun run = Flight(footFloor: false);
        float Ground(float x, float z) => z >= 0f ? Mathf.Clamp(Dry + z * StairLayout.PieceRise / StairLayout.PieceRun, Dry, TopWalk) - 0.1f : x <= -0.5f ? Dry - 0.05f : Dry - 3f;
        var points = new List<Vector2>();
        for (int k = 0; k <= 14; k++) points.Add(new Vector2(-2.5f, -0.5f - k));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.Select(_ => Dry).ToList(),
            points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 15f, false));
        StairEnds.End foot = StairEnds.Read(run, StairEnds.WithRoads(Ground), TestRecord.Current).Single(e => !e.Top);
        Assert.True(foot.OntoRoad, StairEnds.Line(foot));
    }
}
