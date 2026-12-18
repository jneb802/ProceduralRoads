using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// Staircases on generated roads: the pathfinder buys a step too steep for road as a stair
/// step, and the generator lays the staircase and cuts the road at it.
/// </summary>
public class RoadStairTests : RoadStairTestBase
{
    [Fact]
    public void AFaceTooSteepForRoadIsClimbedOnStairSteps()
    {
        Assert.Null(Finder(stairs: false).FindPath(new Vector2(-80f, 0f), new Vector2(100f, 0f)));

        RoadPathfinder finder = Finder(stairs: true);
        List<Vector2>? path = finder.FindPath(new Vector2(-80f, 0f), new Vector2(100f, 0f));
        Assert.NotNull(path);
        Assert.NotEmpty(finder.LastStairSteps);
        foreach (var (from, to) in finder.LastStairSteps)
        {
            float slope = Mathf.Abs(_world.GetHeight(to.x, to.y) - _world.GetHeight(from.x, from.y)) / Vector2.Distance(from, to);
            Assert.InRange(slope, RoadPathfinder.StairMinGrade, RoadPathfinder.StairMaxGrade);
        }
        // Every stair step is a step of the path.
        foreach (var (from, to) in finder.LastStairSteps)
            Assert.Contains(Enumerable.Range(1, path!.Count - 1), i => path[i - 1] == from && path[i] == to);
    }

    /// <summary>A face of 0.6 from 40 m to 64 m: too steep for road straight up, so a road
    /// switches back across it; steep enough for stairs.</summary>
    private sealed class SwitchbackFaceWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Mathf.Clamp(wx * 0.6f, 0f, 24f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>Cells opened to stairs (the generator opens them round switchback turns too close
    /// to fit) are climbed on stairs where road would switch back; elsewhere the road keeps its
    /// switchbacks (swap to stairs for tight switchbacks, then back to roads).</summary>
    [Fact]
    public void CellsOpenedToStairsAreClimbedOnStairsWhereRoadWouldSwitchBack()
    {
        var world = new SwitchbackFaceWorld();
        _scope.WithWorld(world);
        var finder = new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f };
        Assert.NotNull(finder.FindPath(new Vector2(-60f, 0f), new Vector2(100f, 0f)));
        Assert.Empty(finder.LastStairSteps);

        finder.OpenToStairs(new[] { new Vector2(20f, 0f) }, 3);
        Assert.NotNull(finder.FindPath(new Vector2(-60f, 0f), new Vector2(100f, 0f)));

        Assert.NotEmpty(finder.LastStairSteps);
        foreach (var (from, to) in finder.LastStairSteps)
            Assert.True(Mathf.Abs(from.x - 20f) <= 4 * RoadPathfinder.CellSize && Mathf.Abs(to.x - 20f) <= 4 * RoadPathfinder.CellSize, $"stair step {from}->{to} outside the opened cells");
        finder.ClearNoStairs();
        Assert.Equal(0, finder.OpenStairCells);
    }

    /// <summary>A staircase whose climb leaves its road square to it sets off from the ring at the road's end (RoadEndRing),
    /// not its middle: no step stands inside the ring or in the lane back along the road (a bottom step on the road would
    /// cover half the road). The face rises east, the road arrives heading north. Its foot clips the road, on the circle.</summary>
    [Fact]
    public void AStaircaseLeavingItsRoadSquareStartsAtTheRoadsEdge()
    {
        // North up x = 0 to the foot of the face, then east up it.
        var path = new List<Vector2>();
        for (int z = -40; z <= 0; z += 8) path.Add(new Vector2(0f, z));
        for (int x = 8; x <= 32; x += 8) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2, Vector2)> { (new Vector2(0f, 0f), new Vector2(8f, 0f)), (new Vector2(8f, 0f), new Vector2(16f, 0f)), (new Vector2(16f, 0f), new Vector2(24f, 0f)) };

        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), _world, TestRecord.Current);

        Assert.NotNull(spans);
        RoadStairSpan span = Assert.Single(spans!);
        // The road ends at the ring's centre, the path's point; the flight sets off from the circle (straight on first where
        // that fits, turning on its stairs: the ring prices the start by its turn off the road).
        var ring = new RoadEndRing(new Vector2(0f, 0f), 0f, span.FromHeight);
        Assert.Equal(new Vector2(0f, 0f), span.FromPoint);
        Assert.True(span.Plan.RingStart is Vector2 start && Mathf.Abs(start.magnitude - ring.Radius) < 0.01f, $"set off from {span.Plan.RingStart}");
        Assert.False(ring.Intrudes(span.Plan, out string piece), piece);
    }

    /// <summary>A staircase that carries on roughly the way its road goes (here 27 degrees off it)
    /// sets off from the front of the ring at the road's end, not beside the road (a stair going the same direction as the
    /// road stays centred).</summary>
    [Fact]
    public void AStaircaseCarryingOnRoughlyTheWayItsRoadGoesStartsFromTheMiddle()
    {
        // North-east by knight's moves to the foot of the face, then east up it.
        var path = new List<Vector2>();
        for (int i = -3; i <= 0; i++) path.Add(new Vector2(16f * i, 8f * i));
        for (int x = 8; x <= 32; x += 8) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2, Vector2)> { (new Vector2(0f, 0f), new Vector2(8f, 0f)), (new Vector2(8f, 0f), new Vector2(16f, 0f)), (new Vector2(16f, 0f), new Vector2(24f, 0f)) };

        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), _world, TestRecord.Current);

        Assert.NotNull(spans);
        RoadStairSpan span = Assert.Single(spans!);
        // Its foot on the ring at the road's end, within the road's width, not a road's width to one side of it.
        float travel = StairLayout.Bearing(path[2], path[3]);
        var ring = new RoadEndRing(new Vector2(0f, 0f), travel, span.FromHeight);
        Assert.True(span.Plan.RingStart is Vector2 start && Mathf.Abs(start.magnitude - ring.Radius) < 0.01f
            && Mathf.Abs(Vector2.Dot(start, StairLayout.Right(travel))) <= ring.Radius + 0.01f, $"set off from {span.Plan.RingStart}, the road arriving on {travel}");
        Assert.False(ring.Intrudes(span.Plan, out string piece), piece);
        StairPiece foot = span.Plan.Pieces.First(p => p.Kind == StairPieceKind.Stair || p.Kind == StairPieceKind.Landing);
        Assert.True(Mathf.Abs(foot.Position.z) < RoadConstants.RoadWidth / 2f, $"foot at {foot.Position} is beside the road");
    }

    /// <summary>East along z = 0, a last search step in from the north-west, then east up a face of 0.45: the
    /// road as a player sees it runs the staircase's way, though its last 8 m step is 45 degrees off it.</summary>
    private (List<Vector2> path, List<(Vector2, Vector2)> steps) EastWithAJogIn()
    {
        // A face a staircase climbs straight up: steeper than road, gentler than a flight (0.5).
        _world.Grade = 0.45f;
        var path = new List<Vector2>();
        for (int x = -48; x <= -16; x += 8) path.Add(new Vector2(x, 0f));
        path.Add(new Vector2(-8f, 8f));
        for (int x = 0; x <= 32; x += 8) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2, Vector2)> { (new Vector2(0f, 0f), new Vector2(8f, 0f)), (new Vector2(8f, 0f), new Vector2(16f, 0f)), (new Vector2(16f, 0f), new Vector2(24f, 0f)) };
        return (path, steps);
    }

    /// <summary>The road's direction at a staircase's foot is read over its last stretch, and the
    /// staircase's from its settled flight: one carrying on the road's way starts from its middle though
    /// the last search step is 45 degrees off (MountainCave02 -2560,1536: the bottom of the
    /// stairs was not aligned).</summary>
    [Fact]
    public void AStaircaseCarryingOnTheRoadsWayPastAJogInItsLastStepStartsFromTheMiddle()
    {
        var (path, steps) = EastWithAJogIn();

        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), _world, TestRecord.Current);

        Assert.NotNull(spans);
        RoadStairSpan only = Assert.Single(spans!);
        float arc = only.Plan.RingStart is Vector2 start ? RoadEndRing.Turn(StairLayout.Bearing(new Vector2(0f, 0f), start), 90f) : 999f;
        Assert.True(Mathf.Abs(arc) <= 45.01f,
            $"set off from the ring {arc:F1} round: start {only.Plan.StartHeading}, settled {RoadStairRuns.SettledHeading(only.Plan, new Vector2(0f, 0f))}, travel {StairLayout.Bearing(RoadStairRuns.Back(path, 6, -1, RoadStairRuns.TravelReach), new Vector2(0f, 0f))}, pieces "
            + string.Join(" ", only.Plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair).Take(6).Select(p => $"({p.Position.x:F1},{p.Position.z:F1})h{StairLayout.Wrap(p.YawDegrees + 180f)}")));
    }

    /// <summary>A flight that swings round on its bottom steps is told from one that turns later: the
    /// stairs at the foot of Ruin1 -> Hildir_cave faced 247.5, 270, then 315 up the flight
    /// (a weird jog; start aligned with the road).</summary>
    [Fact]
    public void ASwingOnTheBottomStepsIsToldFromALaterTurn()
    {
        StairPlan Flight(params float[] headings)
        {
            var plan = new StairPlan();
            for (int i = 0; i < headings.Length; i++)
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Position = new Vector3(2f * i + 1f, i, 0f), YawDegrees = StairLayout.Wrap(headings[i] + 180f) });
            return plan;
        }

        Assert.True(RoadStairRuns.SwingsAtItsFoot(Flight(247.5f, 270f, 315f, 315f, 315f), new Vector2(0f, 0f)));
        Assert.False(RoadStairRuns.SwingsAtItsFoot(Flight(315f, 315f, 315f, 247.5f, 247.5f), new Vector2(0f, 0f)));
        Assert.False(RoadStairRuns.SwingsAtItsFoot(Flight(292.5f, 315f, 315f, 315f), new Vector2(0f, 0f)));
    }

    /// <summary>Each layout of a road staircase is unswung as it is made, before it is judged:
    /// a face of 0.5 rising east, the road arriving at its foot heading 337.5. The first layout searched sets
    /// off swinging round on its bottom steps and is laid again held to the road's heading (RoadStairRuns.UnswungRoadStaircase);
    /// a small location where only the swung layout put a stair, 9 m off the held one, leaves the staircase laid exactly as
    /// without it (judged swung, the first would be refused for that location before its held relay was laid, and with every
    /// other layout refused too, so would the whole staircase). The last mile: one hand-made road, no search.</summary>
    [Fact]
    public void AStaircaseWhoseSwungFirstLayoutStandsInALocationIsLaidUnswung()
    {
        _world.Grade = 0.5f;
        _world.Rise = 12f;
        RoadSpatialGrid.Clear();
        var path = new List<Vector2>();
        Vector2 back = -StairLayout.Forward(337.5f);
        for (int i = 5; i >= 1; i--) path.Add(back * (8f * i));
        path.Add(new Vector2(0f, 0f));
        for (int x = 8; x <= 40; x += 8) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2, Vector2)> { (new Vector2(0f, 0f), new Vector2(8f, 0f)), (new Vector2(8f, 0f), new Vector2(16f, 0f)), (new Vector2(16f, 0f), new Vector2(24f, 0f)) };
        static List<string> Pieces(StairPlan plan) => plan.Pieces
            .Select(p => FormattableString.Invariant($"{p.Kind} {p.Position.x:F2} {p.Position.y:F2} {p.Position.z:F2} {Mathf.RoundToInt(p.YawDegrees) % 360}")).ToList();

        RoadStairSpan clear = Assert.Single(RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), _world, TestRecord.Current)!);
        Vector2 foot = clear.Plan.RingStart ?? new Vector2(0f, 0f);
        Assert.False(RoadStairRuns.SwingsAtItsFoot(clear.Plan, foot));
        // Where the swung first layout climbed, well off the held one.
        Vector2 location = new(21.88f, 7.00f);
        Assert.True(clear.Plan.Pieces.All(p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), location) > 8f));
        try
        {
            RoadNetworkGenerator.Reset();
            RoadSpatialGrid.Clear();
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(location, 1f) });
            List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), _world, TestRecord.Current, out RoadStairRuns.LayRefusal refused);
            Assert.True(spans != null, "refused: " + RoadStairRuns.Said(refused.Why));
            RoadStairSpan laid = Assert.Single(spans!);
            Assert.Equal(Pieces(clear.Plan), Pieces(laid.Plan));
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
    }

    /// <summary>A stretch whose staircase could not be laid is closed to stairs and the road
    /// searched again: the staircase moves off it, stairs still open elsewhere. Closing the whole
    /// face leaves what a search without stairs finds (none here). Cleared, the first route is back.</summary>
    [Fact]
    public void A_stretch_closed_to_stairs_moves_the_staircase_off_it()
    {
        RoadPathfinder finder = Finder(stairs: true);
        Vector2 from = new(-80f, 0f), to = new(100f, 0f);
        List<Vector2> first = finder.FindPath(from, to)!;
        var firstSteps = finder.LastStairSteps.ToList();
        Assert.NotEmpty(firstSteps);

        finder.CloseToStairs(firstSteps.SelectMany(s => new[] { s.from, s.to }), RoadNetworkGenerator.StairStretchReachCells);
        Assert.NotNull(finder.FindPath(from, to));
        Assert.NotEmpty(finder.LastStairSteps);
        float Off(Vector2 p) => firstSteps.Min(s => Mathf.Min(Vector2.Distance(p, s.from), Vector2.Distance(p, s.to)));
        foreach (var (a, b) in finder.LastStairSteps)
            Assert.True(Off(a) > RoadPathfinder.CellSize && Off(b) > RoadPathfinder.CellSize,
                $"stair step {a}->{b} is in a closed cell");

        var face = new List<Vector2>();
        for (float y = -200f; y <= 200f; y += RoadPathfinder.CellSize)
            for (float x = -8f; x <= 32f; x += RoadPathfinder.CellSize) face.Add(new Vector2(x, y));
        finder.CloseToStairs(face, 0);
        Assert.Null(finder.FindPath(from, to));

        finder.ClearNoStairs();
        Assert.Equal(first, finder.FindPath(from, to));
    }

    /// <summary>A face too steep for road, then 40 m of slope a road can climb:
    /// the staircase takes the face and the road the slope. Offered wherever it
    /// was cheaper, the staircase carried on up the slope too, and roads lost
    /// their traverses and switchbacks.</summary>
    private sealed class FaceThenSlopeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Mathf.Clamp(wx * 1.2f, 0f, 24f) + Mathf.Clamp((wx - 20f) * 0.44f, 0f, 17.6f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 77;
    }

    [Fact]
    public void StairsOnlyWhereTheRoadCannotClimb()
    {
        var world = new FaceThenSlopeWorld();
        _scope.WithWorld(world);
        var finder = new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f };

        Assert.NotNull(finder.FindPath(new Vector2(-80f, 0f), new Vector2(120f, 0f)));

        Assert.NotEmpty(finder.LastStairSteps);
        // A staircase starts only where road cannot climb, and carries on only over
        // ground steeper than StairMinGrade: never onto the gentle ground beyond.
        float roadLimit = RoadGrade.Configured + RoadConstants.SearchGradeMargin;
        float Slope((Vector2 from, Vector2 to) s) => Mathf.Abs(world.GetHeight(s.to.x, s.to.y) - world.GetHeight(s.from.x, s.from.y)) / Vector2.Distance(s.from, s.to);
        Assert.True(Slope(finder.LastStairSteps[0]) > roadLimit, $"the staircase starts on {Slope(finder.LastStairSteps[0]):F2}");
        foreach (var step in finder.LastStairSteps)
            Assert.True(Slope(step) >= RoadPathfinder.StairMinGrade, $"a stair step of {Slope(step):F2} at {step.from} -> {step.to}");
    }

    /// <summary>A face whose rim lies between search cells (x = 20): the climb's last step, from the flight's top cell over
    /// the rim, is 27% end to end, so the search takes it as road. The road could climb on from the flight's top on its ground
    /// at the cap (RoadPitches.ClimbToFoot), so the top is not ended higher (RoadStairRuns.EndHigher skips that ground, the
    /// mirror of StartLower at a foot): the flight stays under the rim where the search put
    /// it, and its road on from it is judged by its own owners. Past the rim the road is cut into the plateau: outside the
    /// Mistlands that is a trench (RoadRidges) and the road is refused (rejected, never protected); in the Mistlands, where a
    /// trench counts only past the earthwork cap (RoadRules.MistlandsTrenchDepth), the road is laid, cut no deeper than that.
    /// The top is not carried to the rim.</summary>
    [Theory]
    [InlineData(Heightmap.Biome.Mountain)]
    [InlineData(Heightmap.Biome.Mistlands)]
    public void AFlightUnderASharpRimItsRoadCouldClimbOnFromStaysUnderTheRim(Heightmap.Biome biome)
    {
        _world.Rise = 14.4f;
        _world.Biome = biome;
        SetPathfinder(Finder(stairs: true));
        var pieces = new List<RoadSpatialGrid.PlannedPath>();
        RoadNetworkGenerator.PieceCommitted = (plan, _) => pieces.Add(plan);
        bool laid;
        try { laid = RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(100f, 0f), 0f, 4f, TestRecord.Current, "scarp"); }
        finally { RoadNetworkGenerator.PieceCommitted = null; }
        float plateau = 40f + _world.Rise, rim = _world.Rise / _world.Grade;
        if (biome != Heightmap.Biome.Mistlands)
        {
            Assert.False(laid, "a road cut into the rim past its top, laid outside the Mistlands");
            Assert.Contains("in a trench", RoadSpatialGrid.LastRefusal);
            return;
        }
        Assert.True(laid, RoadSpatialGrid.LastRefusal);
        StairRun run = Assert.Single(StairStructures.Runs);
        float top = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairFloor || p.Kind == StructurePieceKind.StairStep).Max(p => p.Position.y);
        Assert.True(top + (run.Kit ?? StairKit.Stone).FloorTop < plateau - StairLayout.StepUp, $"the flight's top at {top:F2} ended higher, the plateau at {plateau:F2}");
        foreach (var plan in pieces)
            for (int i = 0; i < plan.Points.Count; i++)
                if (plan.Points[i].x > rim && plan.Points[i].x < rim + 30f)
                    Assert.True(plan.Heights[i] >= plateau - RoadRules.MistlandsTrenchDepth(TestRecord.Current), $"the road at {plan.Points[i]} stands {plan.Heights[i]:F2}, the plateau {plateau:F2}");
    }

    [Fact]
    public void TheRoadStopsAtTheStaircaseAndCarriesOnFromItsTop()
    {
        SetPathfinder(Finder(stairs: true));

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(100f, 0f), 0f, 4f, TestRecord.Current, "scarp"));

        StairRun run = Assert.Single(StairStructures.Runs);
        Assert.All(run.Pieces, p => Assert.StartsWith("stone_", p.Prefab)); // a Mountain staircase
        Assert.Contains(run.Pieces, p => p.Kind == StructurePieceKind.StairStep);
        // Road on the flats both sides, none levelled on the face (cuts are not road).
        Assert.NotEmpty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(-40f, 0f, 0f), 12f).Where(p => p.IsRoad));
        Assert.NotEmpty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(60f, 0f, 0f), 12f).Where(p => p.IsRoad));
        float faceTop = _world.Rise / _world.Grade;
        foreach (StructurePiece step in run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep))
            Assert.DoesNotContain(RoadSpatialGrid.GetRoadPointsNearPosition(step.Position, 0.5f), p => p.IsRoad && p.p.x > 2f && p.p.x < faceTop - 2f);
        // No walked piece lies on the road away from the two junctions (the stairs must not go over the road they start from).
        // A junction is where the road meets each end (StairEnd.Meet, as ARoadsStaircaseRecordsWhereTheRoadMeetsEachEnd pins):
        // on a 4 m top landing that is off the recorded end, and the road comes onto the landing there.
        foreach (StructurePiece piece in run.Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport))
        {
            var at = new Vector2(piece.Position.x, piece.Position.z);
            if (run.Ends.Any(e => Vector2.Distance(at, e.Meet) <= RoadStairRuns.JunctionReach + 2f)) continue;
            Assert.DoesNotContain(RoadSpatialGrid.GetRoadPointsNearPosition(piece.Position, 1.5f), p => p.IsRoad);
        }
        // The road meets the staircase level at both ends. The foot is the first step's base: the
        // lowest stair is sunk a rise below it, or, for a staircase set beside its road, stands on
        // the road's height itself (BesideItsRoad lays it from the road's height).
        float lowest = run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep).Min(p => p.Position.y);
        Assert.Contains(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(run.From.x, 0f, run.From.y), 3f),
            p => p.IsRoad && (Mathf.Abs(p.h - (lowest + StairLayout.PieceRise)) < 0.6f || Mathf.Abs(p.h - lowest) < 0.6f));
    }

    /// <summary>A road's own staircase is recorded at the path points it climbs, and with them where the road meets each end:
    /// the road's own last point before it and first after it, on the far edge of its top landing, which its railing leaves
    /// bare (staircase -1880,6632 in game: the road came onto its top landing 3.4 m on from the recorded end, and the landing
    /// was railed across it).</summary>
    [Fact]
    public void ARoadsStaircaseRecordsWhereTheRoadMeetsEachEnd()
    {
        SetPathfinder(Finder(stairs: true));
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(100f, 0f), 0f, 4f, TestRecord.Current, "scarp"));
        StairRun run = Assert.Single(StairStructures.Runs);
        Assert.NotNull(run.FromMeet);
        Assert.NotNull(run.ToMeet);
        foreach (StairEnd end in run.Ends)
        {
            Assert.False(end.AtLocation);
            Assert.Contains(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(end.Meet.x, 0f, end.Meet.y), 0.25f), p => p.IsRoad);
        }
        // The top, its landing laid on past the recorded end: no rail where the road comes onto it.
        StairEnd top = run.Ends.OrderByDescending(e => _world.GetHeight(e.Meet.x, e.Meet.y)).First();
        Assert.True(Vector2.Distance(top.At, top.Meet) > 1f, $"top recorded at {top.At}, met at {top.Meet}");
        List<StructurePiece> dressed = StairKit.Stone.Dress(run, (x, z) => _world.GetHeight(x, z), (x, z) => _world.GetHeight(x, z), false);
        Assert.DoesNotContain(dressed, p => p.Kind == StructurePieceKind.Beam && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), top.Meet) < 1.5f);
    }

    [Fact]
    public void WithoutStairsTheRoadIsNotBuiltAndNothingIsLaid()
    {
        SetPathfinder(Finder(stairs: false));

        Assert.False(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(100f, 0f), 0f, 4f, TestRecord.Current, "scarp"));
        Assert.Empty(StairStructures.Runs);
    }

    [Fact]
    public void AStaircaseIsBuiltOfItsBiomesPieces()
    {
        _world.Biome = Heightmap.Biome.Mistlands;
        SetPathfinder(Finder(stairs: true));

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(100f, 0f), 0f, 4f, TestRecord.Current, "scarp"));

        Assert.All(Assert.Single(StairStructures.Runs).Pieces, p => Assert.StartsWith("blackmarble_", p.Prefab));
    }

    /// <summary>A second road over the same face walks the staircase the first
    /// one laid: two laid side by side spawned every piece twice.</summary>
    [Fact]
    public void ASecondRoadOverTheSameFaceWalksTheFirstOnesStaircase()
    {
        SetPathfinder(Finder(stairs: true));

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(100f, 0f), 0f, 4f, TestRecord.Current, "first"));
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 6f), 0f, new Vector2(100f, 6f), 0f, 4f, TestRecord.Current, "second"));

        Assert.Single(StairStructures.Runs);
    }

    /// <summary>A road built after a staircase goes round it, never under or through
    /// it.</summary>
    [Fact]
    public void ALaterRoadGoesRoundAStaircase()
    {
        var flat = new ScarpWorld { Grade = 0f, Biome = Heightmap.Biome.Meadows };
        _scope.WithWorld(flat);
        // A staircase standing across the straight line, north to south at x = 0.
        var run = new StairRun { From = new Vector2(0f, -40f), To = new Vector2(0f, 40f), Width = 2f };
        for (float z = -40f; z <= 40f; z += 2f)
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(0f, 40f, z) });
        StairStructures.Add(run);
        StairStructures.MarkStanding(run);

        var finder = new RoadPathfinder(flat, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f };
        List<Vector2>? path = finder.FindPath(new Vector2(-60f, 0f), new Vector2(60f, 0f));

        Assert.NotNull(path);
        Assert.DoesNotContain(path!, p => Mathf.Abs(p.x) < 4f && Mathf.Abs(p.y) < 36f);
    }

    /// <summary>Two staircases with less than 20 m of road between them are one;
    /// further apart they stay two, with road between.</summary>
    [Theory]
    [InlineData(16f, 1)]
    [InlineData(24f, 2)]
    public void StaircasesCloseTogetherAreOne(float between, int runs)
    {
        var path = new List<Vector2> { new(0, 0), new(8, 0), new(16, 0), new(16 + between, 0), new(24 + between, 0), new(40 + between, 0) };
        var steps = new List<(Vector2, Vector2)> { (path[1], path[2]), (path[3], path[4]) };

        var found = RoadStairRuns.Find(path, steps);

        Assert.Equal(runs, found.Count);
        Assert.Equal(1, found[0].from);
        Assert.Equal(4, found[found.Count - 1].to);
    }

    /// <summary>Two staircases further apart than the stone gap stay two, unless
    /// the ground between them is too steep for the road to be built there:
    /// then they are one (217 roads on one world were refused between two).</summary>
    [Theory]
    [InlineData(0.1f, 2)]
    [InlineData(0.4f, 1)]
    public void StaircasesWithRoadTooSteepBetweenThemAreOne(float gapGrade, int runs)
    {
        // Steps at 0.6 either side of a 30 m stretch climbing at gapGrade.
        var path = new List<Vector2> { new(0, 0), new(8, 0), new(16, 0), new(46, 0), new(54, 0), new(70, 0) };
        float H(Vector2 p) => p.x <= 8f ? 0f
            : p.x <= 16f ? (p.x - 8f) * 0.6f
            : p.x <= 46f ? 4.8f + (p.x - 16f) * gapGrade
            : p.x <= 54f ? 4.8f + 30f * gapGrade + (p.x - 46f) * 0.6f
            : 4.8f + 30f * gapGrade + 4.8f;
        var steps = new List<(Vector2, Vector2)> { (path[1], path[2]), (path[3], path[4]) };

        Assert.Equal(runs, RoadStairRuns.Find(path, steps, H).Count);
    }

    /// <summary>The path's ends are moved a little after the search (trimmed to
    /// the locations' edges); a step shortened that way still reads as stairs.</summary>
    [Fact]
    public void AStepTrimmedShortIsStillAStairStep()
    {
        var path = new List<Vector2> { new(0, 0), new(8, 0), new(13, 0.4f) };
        var found = RoadStairRuns.Find(path, new List<(Vector2, Vector2)> { (new Vector2(8, 0), new Vector2(16, 0)) });

        Assert.Equal((1, 2), Assert.Single(found));
    }

    /// <summary>Flat at 40 m north of z = 0, rising south at <see cref="Grade"/> to 40 + <see cref="Rise"/>; sea past 200 m.</summary>
    private sealed class BehindWorld : WorldGenerator
    {
        public float Grade = 1.6f, Rise = 12f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Mathf.Clamp(-wy * Grade, 0f, Rise);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>A road arriving heading east along the foot of a face, its climb lying back the way it came (south-west):
    /// the staircase sets off within 90 degrees of the road's travel and turns on the stairs. Free, or relaid beside
    /// the road on its own heading, it set off 157.5 degrees off it, back alongside the road (the foot at
    /// Hildir_cave 1664,768; offline its staircase set off 158 degrees off its road). Held to 90, it sets off square across
    /// the road's end from the road's middle, its first stair a metre past the road's line, and no layout from beside the
    /// road fits: on the road as planned to it, it crossed its road. Set off from the ring at the road's end
    /// (RoadEndRing), it does not (RoadStairRuns.SpanAcrossItsRoad).</summary>
    [Fact]
    public void ARoadStaircaseSetsOffWithin90DegreesOfItsRoadsTravel()
    {
        var world = new BehindWorld();
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (int x = -40; x <= 0; x += 8) path.Add(new Vector2(x, 4f));
        var stair = new List<Vector2> { new(-4f, -1f), new(-8f, -6f), new(-12f, -11f) };
        path.AddRange(stair);
        path.Add(stair[2] + new Vector2(-8f, 0f));
        path.Add(stair[2] + new Vector2(-16f, 0f));
        var steps = new List<(Vector2, Vector2)> { (new Vector2(0f, 4f), stair[0]), (stair[0], stair[1]), (stair[1], stair[2]) };
        RoadNetworkGenerator.Reset();
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        Assert.NotNull(spans);
        RoadStairSpan span = Assert.Single(spans!);
        StairPlan plan = span.Plan;
        Assert.True(plan.Reached, plan.Reason);
        float off = Math.Abs(StairLayout.Wrap(plan.StartHeading - 90f + 180f) - 180f);
        Assert.True(off <= 90.01f, $"set off on {plan.StartHeading}");
        // The road as planned to its foot, arriving heading east: across it there.
        Vector2 foot = plan.Reversed ? span.ToPoint : span.FromPoint;
        var points = Enumerable.Range(0, 13).Select(k => foot - new Vector2(12 - k, 0f)).ToList();
        var road = new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(q => world.GetHeight(q.x, q.y)),
            points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 12f, true);
        Assert.Null(RoadStairRuns.SpanAcrossItsRoad(span, new[] { road }, out string piece));
        Assert.True(piece == "", piece);
    }
}
