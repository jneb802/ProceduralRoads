using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A road's grade and walk are judged on the finished ground (RoadNetworkGenerator.FinishedRefusal, in the one list):
/// the ground the terrain writer builds once it is stored, every cut and fill of the network so far and its own in it (StructureGround.At
/// as the road is written), by the judges its stored heights are judged by (RoadSpatialGrid.WorstOverLimit at the cap, WalkStep); the laid
/// roads its earthwork moves are judged again with it, and a later road that spoils one is refused. Each refusal is where the ground the
/// writer builds once the road is stored fails the same judge (parity with the offline gate's builtroutes.csv).
/// </summary>
[Collection("RoadStatics")]
public sealed class FinishedGroundRefusalTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly IDisposable _grade = GradeCap.At(0.35f);

    public FinishedGroundRefusalTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _grade.Dispose();
        _scope.Dispose();
    }

    private sealed class Ground : WorldGenerator
    {
        private readonly Func<float, float, float> _h;
        public Ground(Func<float, float, float> h) { _h = h; }
        public override float GetHeight(float x, float z) => _h(x, z);
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 7;
    }

    private void Begin(Func<float, float, float> h)
    {
        _scope.WithWorld(new Ground(h)).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
    }

    private static RoadSpatialGrid.PlannedPath Piece(IEnumerable<(float x, float z, float y)> at, bool follow = false)
    {
        var list = at.ToList();
        var points = list.Select(p => new Vector2(p.x, p.z)).ToList();
        return new RoadSpatialGrid.PlannedPath(points, list.Select(p => p.y).ToList(), points.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f,
            points.Zip(points.Skip(1), Vector2.Distance).Sum(), follow);
    }

    [Theory]
    [InlineData(10000f, 0f)]
    [InlineData(-10001f, 0f)]
    [InlineData(6000f, 8000f)]
    public void RimRoadCannotMakeTheNetworkUnreadable(float x, float z)
    {
        Begin((_, _) => 50f);
        var world = new Ground((_, _) => 50f);
        RoadSpatialGrid.PlannedPath Plan(Vector2 end, Vector2 step) =>
            Assert.IsType<RoadSpatialGrid.PlannedPath>(RoadSpatialGrid.PlanRoadPath(
                Enumerable.Range(0, 21).Select(i => end - step * (20 - i)).ToList(), 4f, world, RoadRules.Plain));

        var inside = Plan(new Vector2(0f, 9999f), new Vector2(0f, 2f));
        Assert.Null(Refused(inside));
        RoadSpatialGrid.Commit(inside);
        var length = RoadSpatialGrid.CommittedPathLengthMeters;

        var rim = Plan(new Vector2(x, z), new Vector2(Math.Sign(x) * 2f, 0f));
        var refusal = Refused(rim);
        if (refusal == null) RoadSpatialGrid.Commit(rim);

        var saved = RoadSpatialGrid.SerializeAllRoadPoints()!;
        RoadSpatialGrid.Clear();
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(saved), RoadSpatialGrid.LastReadRefusal);
        Assert.Equal(length, RoadSpatialGrid.CommittedPathLengthMeters);
        Assert.Equal("road point outside the world", refusal?.Reason);
        Assert.False(RoadConstants.InWorld(refusal!.At));
    }

    [Fact]
    public void DirectAppendRejectsTheWholeBatchBeforePublication()
    {
        Begin((_, _) => 50f);
        RoadSpatialGrid.Commit(Piece(new[] { (0f, 0f, 50f), (2f, 0f, 50f) }));
        int version = RoadSpatialGrid.RoadNetworkVersion;
        int count = RoadSpatialGrid.AppendCount;
        var before = RoadSpatialGrid.SerializeAllRoadPoints();
        var lines = new[]
        {
            Piece(new[] { (9996f, 0f, 50f), (9998f, 0f, 50f) }),
            Piece(new[] { (9998f, 2f, 50f), (10000f, 2f, 50f) })
        };
        var error = Assert.Throws<InvalidOperationException>(() => RoadNetworkGenerator.AppendManualRoad(
            lines, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), lines[0].Points[0], version, TestRecord.Current));
        Assert.Contains("outside the world", error.Message);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(count, RoadSpatialGrid.AppendCount);
        Assert.Equal(before, RoadSpatialGrid.SerializeAllRoadPoints());
    }

    [Fact]
    public void EarthworkBeyondTheRoadIsCheckedInTheHorizontalPlane()
    {
        var footprint = new RoadNetworkGenerator.ManualAppend();
        var flights = new List<(StairRun run, StairPlan Plan)>();
        var cut = new Vector3(6000f, 50f, 8000f);
        footprint.Ground.Cuts.Add(cut);
        Assert.Equal(new Vector2(cut.x, cut.z), RoadNetworkGenerator.WorldEdgeRefusal(footprint, flights)?.At);
        footprint.Ground.Cuts.Clear();
        footprint.StairCuts.Add(cut);
        Assert.Equal("road cut outside the world", RoadNetworkGenerator.WorldEdgeRefusal(footprint, flights)?.Reason);
        footprint.StairCuts.Clear();
        flights.Add((new StairRun(), new StairPlan { Cuts = { cut } }));
        Assert.Equal("road cut outside the world", RoadNetworkGenerator.WorldEdgeRefusal(footprint, flights)?.Reason);
        // A pier's mound is stored as road points too (CrossingGround.CommitGround): one at the world's rim is refused, as the
        // loader would refuse its points.
        flights.Clear();
        footprint.Ground.Mounds.Add(new StructureGround.Mound(new List<Vector2> { new(3000f, 4000f), new(3002f, 4000f) }, 50f));
        Assert.Null(RoadNetworkGenerator.WorldEdgeRefusal(footprint, flights));
        footprint.Ground.Mounds.Add(new StructureGround.Mound(new List<Vector2> { new(3000f, 4000f), new(6000f, 8000f) }, 50f));
        Assert.Equal("road mound outside the world", RoadNetworkGenerator.WorldEdgeRefusal(footprint, flights)?.Reason);
        Assert.Equal(new Vector2(6000f, 8000f), RoadNetworkGenerator.WorldEdgeRefusal(footprint, flights)?.At);
    }

    private static RoadNetworkGenerator.Refusal? Refused(params RoadSpatialGrid.PlannedPath[] plans)
    {
        var road = new RoadNetworkGenerator.PlannedRoad { Path = plans.SelectMany(p => p.Points).ToList() };
        road.Plans.AddRange(plans);
        road.Ends = new RoadNetworkGenerator.LocationEndContext(0f, 0f, false, false, null, null, 4f, 0f, 0f);
        return RoadNetworkGenerator.RoadRefusal(road, out _, TestRecord.Current);
    }

    /// <summary>The road's pieces stored as the network (RoadSpatialGrid.Commit) and judged on the ground the terrain writer then builds
    /// (StructureGround.At, what the maps export's builtroutes.csv reads and the offline gate judges), by the same judge at the cap:
    /// the first point of a piece past it, or null.</summary>
    private static Vector2? PastTheCapOnceStored(params RoadSpatialGrid.PlannedPath[] plans)
    {
        foreach (var p in plans) RoadSpatialGrid.Commit(p);
        RoadSpatialGrid.FinalizeRoadNetwork();
        var built = StructureGround.At(WorldGenerator.instance!, TestRecord.Current);
        foreach (var p in plans)
        {
            if (Stretch(p.Points, p.Points.Select(q => built(q)).ToList()) is int i) return p.Points[i];
        }
        return null;
    }

    /// <summary>The first point of a profile with a step past the cap on both sides (RoadSpatialGrid.WorstOverLimit's steps): a stretch,
    /// as the offline gate fails it (with the built ground's allowance, RoadGrade.BuiltRiseAllowance).</summary>
    private static int? Stretch(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights)
    {
        var over = new List<int>();
        RoadSpatialGrid.WorstOverLimit(points, heights, null, RoadGrade.Configured, RoadSpatialGrid.RoadStep(4f), null, over, built: true);
        foreach (int i in over) if (over.Contains(i + 1)) return i;
        return null;
    }

    /// <summary>The built ground is judged with the offline gate's allowance, named once (RoadGrade.BuiltRiseAllowance 0.01 m,
    /// BuiltRunAllowance 0.015 m): a road planned at the cap that the writer leaves a centimetre steeper (0.355 m a metre) is within it;
    /// 0.37 m a metre is past it. The stored profile's judge keeps its float slack only.</summary>
    [Theory]
    [InlineData(0.355f, false)]
    [InlineData(0.37f, true)]
    public void TheBuiltGroundIsJudgedWithTheGatesAllowance(float rise, bool past)
    {
        var points = Enumerable.Range(0, 6).Select(i => new Vector2(i, 0f)).ToList();
        var heights = points.Select(p => 40f + rise * p.x).ToList();
        Assert.Equal(past, Stretch(points, heights) != null);
        Assert.True(RoadSpatialGrid.WorstOverLimit(points, heights, null, RoadGrade.Configured, 1f) >= 0, "stored: float slack only");
    }

    /// <summary>
    /// A staircase's start pad on the finished ground with one row dug 1.25 m by its own flight's cuts (as at (8927.5,-337.5) on a test world: a top's pad
    /// whose south row its folded lower flight digs, outside every walked piece, 124 % / 1.25 m on the built ground): read point by point
    /// (FinishedRefusal's reading of a pad or a junction's fill) the dug row is a step no one walks up; read as one level pad, as its stored
    /// heights are, its points are never paired and it passes.
    /// </summary>
    [Fact]
    public void APadRowDugByItsOwnFlightIsAStepNoOneWalksUp()
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        for (int x = 0; x < 3; x++)
            for (int z = 0; z < 3; z++) { points.Add(new Vector2(8926.5f + x, -335.5f - z)); heights.Add(z == 2 ? 39.75f : 41.00f); }
        var pad = new RoadSpatialGrid.PlannedPath(points, heights, points.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 0f, false);
        var road = Piece(Enumerable.Range(0, 8).Select(i => (8927.5f, -334.5f + i, 41.0f)));
        Assert.Null(RoadNetworkGenerator.WalkStep(new List<RoadSpatialGrid.PlannedPath> { road }, out _, new[] { pad }));
        string? step = RoadNetworkGenerator.WalkStep(new List<RoadSpatialGrid.PlannedPath> { road }, out Vector2 at,
            RoadNetworkGenerator.PointByPoint(new[] { pad }).ToList());
        Assert.NotNull(step);
        Assert.Contains("1.25 m", step);
        Assert.True(at.y <= -336.4f, $"at {at}");
    }

    /// <summary>
    /// The same pad, its dug row under a walked piece of its staircase (RoadEndRing.Pad.UnderAPiece, as the pad owner's lattice marks
    /// the points under its floors and its first stair): the walker stands on the piece there, whose walk the staircase's judges read
    /// (StairEnds.Read through RoadStairRuns.NoWayOff), so the finished judge leaves those points out (RoadNetworkGenerator.OffItsWalkedPieces)
    /// and the pad passes; the dug row outside every walked piece is still a step no one walks up (the ridge tops of
    /// RoadStairTests.ARidgeWithATopWiderThanARestIsCrossedAsStaircaseRoadStaircase (8, 12, 1.6) and (10, 24, 1.6): a top floor's and a
    /// filler floor's own step cuts dug the pad under them 0.37 m and 2.94 m, and the road was refused).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APadRowDugUnderItsStaircasesWalkedPieceIsWalkedOnThePiece(bool underAPiece)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        var under = new List<bool>();
        for (int x = 0; x < 3; x++)
            for (int z = 0; z < 3; z++) { points.Add(new Vector2(8926.5f + x, -335.5f - z)); heights.Add(z == 2 ? 39.75f : 41.00f); under.Add(z == 2 && underAPiece); }
        var pad = new RoadSpatialGrid.PlannedPath(points, heights, points.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 0f, false)
            { UnderAWalkedPiece = under };
        var road = Piece(Enumerable.Range(0, 8).Select(i => (8927.5f, -334.5f + i, 41.0f)));
        string? step = RoadNetworkGenerator.WalkStep(new List<RoadSpatialGrid.PlannedPath> { road }, out _,
            RoadNetworkGenerator.PointByPoint(new[] { RoadNetworkGenerator.OffItsWalkedPieces(pad) }).ToList());
        if (underAPiece) Assert.Null(step);
        else Assert.Contains("1.25 m", step);
    }

    // ---------------------------------------------------------------- a waded ford's bank lip

    /// <summary>Land level at 30.7 m to x = 0, its bank falling 30 % to a bed at 29.5 m (x = 4).</summary>
    private static float Bank(float x, float z) => x <= 0f ? 30.7f : Mathf.Max(29.5f, 30.7f - 0.3f * x);

    /// <summary>
    /// A raised land road ending at a waded ford's bank (0.9 m fill at 31.6 m meeting a painted wade falling 30 % from
    /// 30.7 m to 29.5 m): the land road's fill raises the bank top and forces a drop steeper than the 35 % cap into the
    /// wade. Judged on its stored heights it passes; on the finished ground it is refused at the lip, and the ground the
    /// writer builds once it is stored fails there as the judge predicted.
    /// </summary>
    [Fact]
    public void AWadedFordsBankLipLeftByTheLandRoadsLevellingIsRefused()
    {
        Begin(Bank);
        var land = Piece(Enumerable.Range(-20, 21).Select(i => ((float)i, 0f, 31.6f)));
        var wade = Piece(Enumerable.Range(0, 11).Select(i => ((float)i, 0f, Bank(i, 0f))), follow: true);
        RoadNetworkGenerator.Refusal? finished = Refused(land, wade);
        Assert.NotNull(finished);
        Assert.Equal(RoadNetworkGenerator.FinishedGradeRefusal, finished!.Reason);
        Assert.True(Vector2.Distance(finished.At, new Vector2(2f, 0f)) <= 2.5f, $"at {finished.At}: {finished.Said}");
        Assert.Equal(finished.At, PastTheCapOnceStored(land, wade));
    }

    /// <summary>
    /// A waded ford stored before the road (its points painted on the bed), and a later raised land road ending at its
    /// bank: the later road's levelling lifts the wade's bank edge and leaves a lip past the 35 % cap. The later road is
    /// refused, the wade laid before it never moved.
    /// </summary>
    [Fact]
    public void ALaterRoadWhoseLevellingLeavesALipOnAStoredWadeIsRefused()
    {
        Begin(Bank);
        var wade = Piece(Enumerable.Range(0, 11).Select(i => ((float)i, 0f, Bank(i, 0f))), follow: true);
        RoadSpatialGrid.Commit(wade);
        RoadSpatialGrid.RecordLaid(new[] { wade });
        RoadSpatialGrid.FinalizeRoadNetwork();
        var land = Piece(Enumerable.Range(-20, 21).Select(i => ((float)i, 0f, 31.6f)));
        RoadNetworkGenerator.Refusal? finished = Refused(land);
        Assert.NotNull(finished);
        Assert.Equal(RoadNetworkGenerator.SpoilsALaidRoadRefusal, finished!.Reason);
        Assert.True(Vector2.Distance(finished.At, new Vector2(2f, 0f)) <= 2.5f, $"at {finished.At}: {finished.Said}");
    }

    // ---------------------------------------------------------------- a hairpin

    /// <summary>
    /// A road level west at 50.68 m, then hooking south and back north at 34 % within 4 m (as at (3216.2,6401.1) on a test world: a structure end's
    /// line approach turned back onto the gate road), its two legs about 3 m apart and 2.7 m apart in height.
    /// </summary>
    private static RoadSpatialGrid.PlannedPath Hairpin()
    {
        var xz = new List<Vector2>();
        for (float x = 20f; x >= 4f - 1e-3f; x -= 1f) xz.Add(new Vector2(x, 0f));
        xz.AddRange(new[] { new Vector2(3.5f, 0f), new Vector2(3.0f, -1.1f), new Vector2(2.3f, -3.0f), new Vector2(1.3f, -3.4f), new Vector2(0.6f, -2.4f),
            new Vector2(0.4f, -1.0f), new Vector2(0.4f, 0f) });
        for (float z = 1f; z <= 12f; z += 1f) xz.Add(new Vector2(0.4f, z));
        var h = new List<float> { 50.68f };
        for (int i = 1; i < xz.Count; i++)
            h.Add(xz[i].x < 3.5f - 1e-3f || xz[i].y < -1e-3f ? h[i - 1] - 0.34f * Vector2.Distance(xz[i - 1], xz[i]) : 50.68f);
        return Piece(xz.Select((p, i) => (p.x, p.y, h[i])));
    }

    /// <summary>
    /// The hairpin's two legs spoil each other on the finished ground: the upper leg's fill lifts the lower (+0.22 m at (0.4, 0)) and the
    /// lower's cut digs the upper (-0.45 m at (3.5, 0)); live +0.17/+0.23 and -0.28/-0.59 m, built 45-57 %. Stored, every step is within
    /// the cap (34 %) and it is built; on the finished ground the lower leg climbs 46 % and it is refused, and the ground the writer builds
    /// once it is stored fails there as the judge predicted.
    /// </summary>
    [Fact]
    public void AHairpinWhoseLegsSpoilEachOtherIsRefused()
    {
        Begin((x, z) => 47.9f + 0.16f * x);
        var road = Hairpin();
        RoadNetworkGenerator.Refusal? finished = Refused(road);
        Assert.NotNull(finished);
        Assert.Equal(RoadNetworkGenerator.FinishedGradeRefusal, finished!.Reason);
        Assert.True(Vector2.Distance(finished.At, new Vector2(0.4f, 2f)) <= 1f, $"at {finished.At}: {finished.Said}");
        Assert.Equal(finished.At, PastTheCapOnceStored(road));
    }

    /// <summary>
    /// One walk surface: with the finished-ground judge on, the final check judges a road's walk on the finished ground only (its stored
    /// heights' walk, WalkStep, is asked only with the judge off). Two stretches of one road side by side a metre apart, 0.6 m apart in
    /// stored height: off, refused for the stored step; on, whatever its verdict, never for the stored step.
    /// </summary>
    [Fact]
    public void TheWalkIsJudgedOnTheFinishedGroundOnly()
    {
        Begin((x, z) => 50f);
        var road = Piece(Enumerable.Range(0, 11).Select(i => ((float)i, 0f, 50f)).Concat(Enumerable.Range(0, 11).Select(i => (10f - i, 1f, 50.6f))));
        RoadNetworkGenerator.Refusal? finished = Refused(road);
        Assert.NotEqual(RoadNetworkGenerator.WalkStepRefusal, finished?.Reason);
    }

    // ---------------------------------------------------------------- an ordinary road

    /// <summary>
    /// An ordinary road climbing a hillside at 30 %, over bumps the writer levels: built on the finished ground as on its stored heights,
    /// its finished ground within the cap once stored.
    /// </summary>
    [Fact]
    public void AnOrdinaryRoadIsBuiltAsBefore()
    {
        Begin((x, z) => 40f + 0.3f * x + 0.4f * Mathf.Sin(x * 0.7f) + 0.3f * Mathf.Sin(z * 0.5f));
        var road = Piece(Enumerable.Range(0, 41).Select(i => ((float)i, 0f, 40f + 0.3f * i)));
        RoadNetworkGenerator.Refusal? finished = Refused(road);
        Assert.True(finished == null, finished?.Said);
        Assert.Null(PastTheCapOnceStored(road));
    }

    // ---------------------------------------------------------------- a structure's end met by its road

    /// <summary>
    /// A structure's end is walked onto from its road on the finished ground (StructureEnds.WalksOntoItsRoad, the staircase ends' reader
    /// StairEnds.StepsOntoItsRoad): the ground with the roads on it just past the edge the road meets (StairLayout.EndReach) within a step
    /// (StairLayout.FinishedStepUp, 0.22: the finished ground's flex over the planned StepUp) of the walking height there, and at a stair's low edge (steps down, a flight's foot) up to a rise over it, its
    /// slope meeting the ground. Up, down and flush alike. Steps up from live numbers (a stone bridge's far end, 12 steps up, its top walk
    /// 46.73 m and the finished road 46.33 m 0.2 m past it): not walked onto.
    /// </summary>
    [Theory]
    [InlineData(-12, -0.40f, false)]
    [InlineData(-12, -0.15f, true)]
    [InlineData(-2, 0.25f, false)]
    [InlineData(2, -0.35f, false)]
    [InlineData(2, -0.15f, true)]
    [InlineData(2, 0.6f, true)]
    [InlineData(2, 1.2f, false)]
    [InlineData(0, -0.3f, false)]
    [InlineData(0, 0.1f, true)]
    [InlineData(0, -0.21f, true)]
    [InlineData(0, -0.23f, false)]
    [InlineData(-2, 0.21f, true)]
    [InlineData(-2, -0.23f, false)]
    public void AStructureEndMoreThanAStepOffItsRoadIsNotWalkedOntoUpDownAndFlush(int steps, float off, bool walked)
    {
        var end = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 46.73f - (steps < 0 ? -steps : 0), steps);
        if (steps == -12) Assert.Equal(46.73f, end.MeetHeight, 3);
        // The road's side of the meet (back along the road, -Up) at the meeting height plus off; the structure's side level with it.
        float Ground(float x, float z) => x < end.Meet.x ? end.MeetHeight + off : end.MeetHeight;
        Assert.Equal(walked, StructureEnds.WalksOntoItsRoad(end, Ground, out float read));
        Assert.Equal(off, read, 3);
    }



    /// <summary>
    /// The end judge reads the edge across its width, as the staircase judge does (F3: it read one centre point, passed unknown
    /// ground): one corner of the edge a step and more off the walking height refuses the end though its middle reads level, and
    /// ground not known at a corner refuses it (never passed unread).
    /// </summary>
    [Theory]
    [InlineData(0f, true)]
    [InlineData(0.6f, false)]
    [InlineData(float.NaN, false)]
    public void AStructureEndIsReadAcrossItsWholeEdgeAndUnknownGroundRefuses(float cornerOff, bool walked)
    {
        var end = new StructureEnds.End(new Vector2(0f, 0f), new Vector2(1f, 0f), 46.73f, 0);
        // The road's side of the meet is level with the deck except across one side of the edge (beyond 1 m across), off by cornerOff.
        float Ground(float x, float z) => x >= end.Meet.x ? end.MeetHeight : z > 1f ? end.MeetHeight + cornerOff : end.MeetHeight;
        Assert.Equal(walked, StructureEnds.WalksOntoItsRoad(end, Ground, out _));
    }
    /// <summary>
    /// One walker's step, two readings (0.2 is the goal, flexing to 0.22): everything is planned
    /// to StairLayout.StepUp (0.21 m apart is not walkable); judged on the finished ground (StairLayout.OnTheFinishedGround, as
    /// FinishedRefusal, the staircase-end readers and the structure-end check read it) 0.21 m is walkable and 0.23 m is not. The scope
    /// ends with its block, nested scopes restore the outer.
    /// </summary>
    [Fact]
    public void AStepIsPlannedToStepUpAndJudgedOnTheFinishedGroundToItsFlex()
    {
        Assert.Equal(0.2f, StairLayout.StepUp);
        Assert.Equal(0.22f, StairLayout.FinishedStepUp);
        Assert.False(StairLayout.Walkable(40.21f, 40f));
        using (StairLayout.OnTheFinishedGround())
        {
            Assert.True(StairLayout.Walkable(40.21f, 40f));
            Assert.True(StairLayout.Walkable(40f, 40.21f));
            Assert.False(StairLayout.Walkable(40.23f, 40f));
            using (StairLayout.OnTheFinishedGround()) Assert.True(StairLayout.Walkable(40.21f, 40f));
            Assert.True(StairLayout.Walkable(40.21f, 40f));
        }
        Assert.False(StairLayout.Walkable(40.21f, 40f));
    }
    /// <summary>A gorge 24 m wide across x = 0, its bed at <paramref name="bed"/> (20 m), its banks at <paramref name="bank"/>.</summary>
    private static Func<float, float, float> GorgeAt(float bank, float bed = 20f) => (x, z) => Mathf.Abs(x) < 12f ? bed : bank;

    /// <summary>
    /// A stone bridge whose deck stands at 31.5 m over a gorge, each end met by two steps up to banks at 33.5 m, its road brought in level
    /// with the top step at 33.5 m (as the end rule lands it). An end's steps are its deck flight's, cut by the
    /// staircase cutter and held at its CutFloor (ManualRoadPipelineTests.AShortEndsFlightsCutNeverDigsBelowTheRoadItLandsOn),
    /// so nothing digs the road's first metre under the top step's edge: built.
    /// The same bridge met flush on banks level with its deck: its road walks onto it, built. A ford's span (FordStyle.Span, the short
    /// footbridge whose end steps the same bridge code lays; its bed at 30 m, where a span stands) is a structure's end alike
    /// (StructureEnds.Of, End.IsStructure), judged by
    /// the same check: refused and built the same.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ARoadLevelWithAStructureEndsTopStepIsBuilt(bool climbs, bool span)
    {
        var rules = RoadRules.Plain with { BridgeEndsToWater = true };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules); // the build's reads with no search (TestRecord.Current)
        float deck = 31.5f, bank = climbs ? 33.5f : deck;
        Begin(GorgeAt(bank, span ? 30f : 20f));
        var c = span ? RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 20f, new Vector2(0f, 0f), 24f, CrossingKind.Ford, FordStyle.Span)
            : RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 20f, new Vector2(0f, 0f), 24f, CrossingKind.Bridge);
        c.Kit = BridgeStructures.Kit.Stone;
        int steps = climbs ? -2 : 0;
        c.FromEnd = new StructureEnds.End(c.FromBank, c.Direction, deck, steps);
        c.ToEnd = new StructureEnds.End(c.ToBank, -c.Direction, deck, steps);
        StructureEnds.End near = c.FromEnd.Value, far = c.ToEnd.Value;
        Assert.Equal(bank, near.MeetHeight, 3);
        var west = Piece(Enumerable.Range(0, 41).Select(i => (near.Joint.x - 40f + i, 0f, bank)));
        var east = Piece(Enumerable.Range(0, 41).Select(i => (far.Joint.x + i, 0f, bank)));
        RoadNetworkGenerator.Refusal? Judged()
        {
            var road = new RoadNetworkGenerator.PlannedRoad { Path = west.Points.Concat(east.Points).ToList() };
            road.Plans.AddRange(new[] { west, east });
            road.Crossings.Add(c);
            road.Ends = new RoadNetworkGenerator.LocationEndContext(0f, 0f, false, false, null, null, 4f, 0f, 0f);
            return RoadNetworkGenerator.RoadRefusal(road, out _, TestRecord.Current);
        }
        // The ends a road meets are judged on the finished ground, as are its grade and walk.
        RoadNetworkGenerator.Refusal? finished = Judged();
        // The steps up have no cut of their own (an end's steps are its deck flight's, cut by the staircase cutter and held at
        // its CutFloor): nothing digs the road's first metre, built either way.
        Assert.True(finished == null, finished?.Said);
    }

    /// <summary>
    /// Every kit's end, up and down, is walked onto from its road by the one finished-ground check (StructureEnds.WalksOntoItsRoad
    /// through RoadNetworkGenerator.FinishedRefusal), whatever the kit (the check reads the end's meet, not its pieces): the gorge
    /// bridge of <see cref="ARoadLevelWithAStructureEndsTopStepIsBuilt"/> in each kit, each end met by two steps up
    /// or down, its road brought in 0.4 m under the meet (more than the finished ground's step, StairLayout.FinishedStepUp, at a top
    /// step's walking edge and at a bottom step's low edge alike): refused as a structure end not walked onto. The kinds
    /// WalkOntoKindTests lists as reached.
    /// </summary>
    [Theory]
    [MemberData(nameof(KitsUpAndDown))]
    public void EveryKitsEndIsWalkedOntoFromItsRoadUpAndDown(BridgeStructures.Kit kit, bool climbs)
    {
        var rules = RoadRules.Plain with { BridgeEndsToWater = true };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules); // the build's reads with no search (TestRecord.Current)
        float deck = 31.5f, meet = deck + (climbs ? 2f : -2f), road = meet - 0.4f;
        Begin(GorgeAt(road, climbs ? 20f : 25f));
        var c = RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 20f, new Vector2(0f, 0f), 24f, CrossingKind.Bridge);
        c.Kit = kit;
        c.FromEnd = new StructureEnds.End(c.FromBank, c.Direction, deck, climbs ? -2 : 2);
        c.ToEnd = new StructureEnds.End(c.ToBank, -c.Direction, deck, climbs ? -2 : 2);
        StructureEnds.End near = c.FromEnd.Value, far = c.ToEnd.Value;
        Assert.Equal(meet, near.MeetHeight, 3);
        var west = Piece(Enumerable.Range(0, 41).Select(i => (near.Joint.x - 40f + i, 0f, road)));
        var east = Piece(Enumerable.Range(0, 41).Select(i => (far.Joint.x + i, 0f, road)));
        var planned = new RoadNetworkGenerator.PlannedRoad { Path = west.Points.Concat(east.Points).ToList() };
        planned.Plans.AddRange(new[] { west, east });
        planned.Crossings.Add(c);
        planned.Ends = new RoadNetworkGenerator.LocationEndContext(0f, 0f, false, false, null, null, 4f, 0f, 0f);
        RoadNetworkGenerator.Refusal? refused = RoadNetworkGenerator.RoadRefusal(planned, out _, TestRecord.Current);
        Assert.True(refused?.Reason == RoadNetworkGenerator.FinishedEndRefusal, $"{kit} {(climbs ? "up" : "down")}: {refused?.Reason ?? "built"}: {refused?.Said}");
    }

    public static IEnumerable<object[]> KitsUpAndDown() =>
        Enum.GetValues(typeof(BridgeStructures.Kit)).Cast<BridgeStructures.Kit>().Where(k => k != BridgeStructures.Kit.Undecided)
            .SelectMany(k => new[] { new object[] { k, true }, new object[] { k, false } });

    // ---------------------------------------------------------------- the order: a later road spoiling a laid one

    /// <summary>
    /// A road laid at 34 % up a hillside on its own ground, and a later level spur on a metre of fill ending 2.5 m beside it: the spur's fill
    /// lifts the laid road and takes it past the cap there, beyond the built ground's allowance (42.73 -> 43.13 -> 43.51 m with it, 34 % a
    /// step without). The spur is refused
    /// (the later road; the laid one is never moved) and searched again like any refused road; laid far from it, it is built.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALaterRoadWhoseFillSpoilsALaidRoadIsRefused(bool beside)
    {
        Begin((x, z) => 40f + 0.34f * x);
        var laid = Piece(Enumerable.Range(0, 21).Select(i => ((float)i, 0f, 40f + 0.34f * i)));
        RoadSpatialGrid.Commit(laid);
        RoadSpatialGrid.RecordLaid(new[] { laid });
        RoadSpatialGrid.FinalizeRoadNetwork();
        var spur = Piece(Enumerable.Range(0, 13).Select(i => (10f, (beside ? 2.5f : 30f) + i, 44.4f)));
        RoadNetworkGenerator.Refusal? finished = Refused(spur);
        if (!beside)
        {
            Assert.True(finished == null, finished?.Said);
            return;
        }
        Assert.NotNull(finished);
        Assert.Equal(RoadNetworkGenerator.SpoilsALaidRoadRefusal, finished!.Reason);
        Assert.True(Vector2.Distance(finished.At, new Vector2(10f, 0f)) <= 1.5f, $"at {finished.At}: {finished.Said}");
        // Once stored the laid road fails there (the spur's own pieces first: none of them past the cap).
        RoadSpatialGrid.Commit(spur);
        RoadSpatialGrid.FinalizeRoadNetwork();
        var built = StructureGround.At(WorldGenerator.instance!, TestRecord.Current);
        int? worst = Stretch(laid.Points, laid.Points.Select(q => built(q)).ToList());
        Assert.True(worst != null, "the laid road within the cap once the spur is stored");
        Assert.Equal(finished.At, laid.Points[worst!.Value]);
    }
}
