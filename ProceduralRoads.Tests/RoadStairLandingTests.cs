using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>Staircase feet on through-roads, landings onto standing flights, and biome-border joined staircases.</summary>
public class RoadStairLandingTests : RoadStairTestBase
{
    /// <summary>A flat world: a road built north-south, then one east-west across it. The second would cross the first at
    /// grade and is not built (roads that cross at grade are disallowed even if that rejects a POI); one that
    /// ends on the first (a T) is.</summary>
    private sealed class FlatWorld : WorldGenerator
    {
        public float Height = 40f;
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f ? 0f : Height;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 77;
    }

    /// <summary>A foot straight on with its road stays in the road's middle only where the road ends there; where another road
    /// goes on past it (the ridge at -6961,3369, the foot at -6951.1,3360.4 on a junction, road all round it:
    /// the stairs would get in the way of the straight-through road versus branching off to the side), it is a spur: its ring
    /// keeps the lane clear both ways (RoadEndRing.Through).</summary>
    [Fact]
    public void AFootOnARoadGoingOnPastItIsASpur()
    {
        bool GoesOn(bool trunk, bool pad = false)
        {
            RoadNetworkGenerator.Reset();
            var world = new FlatWorld();
            _scope.WithWorld(world);
            SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { TerrainVarianceThreshold = 1000f, Meander = 0f });
            if (trunk) Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, -80f), 0f, new Vector2(0f, 80f), 0f, 4f, TestRecord.Current, "trunk"));
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0.5f), 0f, new Vector2(-1f, 0.5f), 0f, 4f, TestRecord.Current, "arriving"));
            if (pad)
            {
                // A start pad straight on past the end, out to 5 m (StartPads, stored unpainted), as one is laid under a
                // staircase's first pieces: its own, or one an earlier road laid there.
                var points = new List<Vector2>();
                for (float x = 0f; x <= 5f; x += RoadEndRing.PadSpacing)
                    for (float z = -1f; z <= 2f; z += RoadEndRing.PadSpacing) points.Add(new Vector2(x, z));
                RoadSpatialGrid.CommitLevelled(points, points.ConvertAll(_ => 40f), RoadEndRing.PadPointWidth, unpainted: true);
            }
            var path = new List<Vector2>();
            for (float x = 0f; x >= -60f; x -= 4f) path.Add(new Vector2(x, 0.5f));
            path.Reverse();
            int foot = path.Count - 1;
            return RoadStairRuns.RoadGoesOnPast(path[foot], path, foot, -1);
        }
        Assert.True(GoesOn(trunk: true), "the trunk going on past the foot was not seen");
        Assert.False(GoesOn(trunk: false), "the arriving road's own end was taken for another road");
        Assert.False(GoesOn(trunk: false, pad: true), "a start pad past the road's end was taken for a road going on past it");
        Assert.True(GoesOn(trunk: true, pad: true), "the trunk going on past the foot was not seen beside a start pad");
    }

    /// <summary>A road's plain end is not through for its own staircase's start pad: read once the road is stored (as the
    /// ring is tallied, after the road's start pads are stored), the black marble foot at (1808,-6616) was through for its
    /// pad's corner (1809,-6611.5), 4.6 m out toward its stairs and over 3 m off the road arriving from the south-south-east.
    /// The road's points and the pad's 58 as stored live.</summary>
    [Fact]
    public void AFootsOwnStartPadIsNoRoadGoingOnPastIt()
    {
        RoadSpatialGrid.Clear();
        var end = new Vector2(1808f, -6616f);
        Vector2[] back =
        {
            new(0.00f, 0.00f), new(0.41f, -0.81f), new(0.81f, -1.63f), new(1.22f, -2.44f), new(1.63f, -3.25f), new(2.03f, -4.06f),
            new(2.44f, -4.88f), new(2.85f, -5.69f), new(3.25f, -6.50f), new(3.66f, -7.32f), new(4.10f, -8.10f), new(4.62f, -8.84f),
            new(5.21f, -9.52f), new(5.87f, -10.14f), new(6.59f, -10.69f), new(7.35f, -11.16f), new(8.16f, -11.56f), new(9.01f, -11.87f),
            new(9.82f, -12.13f),
        };
        var road = back.Select(o => end + o).ToList();
        RoadSpatialGrid.CommitLevelled(road, road.ConvertAll(_ => 92.7f), RoadConstants.RoadWidth);
        Assert.False(RoadStairRuns.RoadGoesOnPast(end, road), "the road's own end alone was through");

        // Its start pad: 14 points at 92.587 toward its stairs, 44 at 92.687 round the end.
        Vector2[] low =
        {
            new(-1f, 1.5f), new(-1f, 2f), new(-0.5f, 1.5f), new(-0.5f, 2f), new(0f, 1.5f), new(0f, 2f), new(0f, 2.5f), new(0.5f, 1.5f),
            new(0.5f, 2f), new(0.5f, 2.5f), new(0.5f, 3f), new(1f, 3.5f), new(1f, 4f), new(1f, 4.5f),
        };
        var pad = low.Select(o => end + o).ToList();
        var heights = pad.ConvertAll(_ => 92.587f);
        Vector2[] high =
        {
            new(-2f, 0f), new(-1.5f, -1f), new(-1.5f, -0.5f), new(-1.5f, 0f), new(-1.5f, 0.5f), new(-1.5f, 1f), new(-1f, -1.5f),
            new(-1f, -1f), new(-1f, -0.5f), new(-1f, 0f), new(-1f, 0.5f), new(-1f, 1f), new(-0.5f, -1.5f), new(-0.5f, -1f),
            new(-0.5f, -0.5f), new(-0.5f, 0f), new(-0.5f, 0.5f), new(-0.5f, 1f), new(0f, -2f), new(0f, -1.5f), new(0f, -1f),
            new(0f, -0.5f), new(0f, 0f), new(0f, 0.5f), new(0f, 1f), new(0.5f, -1.5f), new(0.5f, -1f), new(0.5f, -0.5f),
            new(0.5f, 0f), new(0.5f, 0.5f), new(0.5f, 1f), new(1f, -1.5f), new(1f, -1f), new(1f, -0.5f), new(1f, 0f),
            new(1f, 0.5f), new(1f, 1f), new(1f, 1.5f), new(1.5f, -1f), new(1.5f, -0.5f), new(1.5f, 0f), new(1.5f, 0.5f),
            new(1.5f, 1f), new(2f, 0f),
        };
        foreach (Vector2 o in high) { pad.Add(end + o); heights.Add(92.687f); }
        Assert.Equal(58, pad.Count);
        RoadSpatialGrid.CommitLevelled(pad, heights, RoadEndRing.PadPointWidth, unpainted: true);
        Assert.False(RoadStairRuns.RoadGoesOnPast(end, road), "its own start pad was taken for a road going on past the foot");
        Assert.False(RoadStairRuns.RoadGoesOnPast(end, road, foot: 0, step: 1), "its own start pad was taken for a road going on past the foot");

        // The same corner painted, a road: through (the read still sees road going on there).
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { end + new Vector2(1f, 4.5f) }, new List<float> { 92.587f }, RoadEndRing.PadPointWidth);
        Assert.True(RoadStairRuns.RoadGoesOnPast(end, road), "a painted road 4.6 m past the foot was not seen");
    }

    /// <summary>The walked pieces of the staircase at the foot -6951.1,3360.4 as laid (6952 m west and 3360 m north of where
    /// they stood, raised <paramref name="up"/>): up from the road's middle on 247.5, round to the north and onto the floors at
    /// 40 at its top. Its road came to the foot straight on from the north-east; its columns are left out.</summary>
    private static StairRun JunctionFootRun(float up)
    {
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(-8f, 8f), Width = RoadStairRuns.Width, Kit = StairKit.BlackMarble };
        void Add(StructurePieceKind kind, string prefab, float x, float y, float z, float yaw) =>
            run.Pieces.Add(new StructurePiece { Kind = kind, Prefab = prefab, Position = new Vector3(x, y + up, z), YawDegrees = yaw });
        void S(float x, float y, float z, float yaw) => Add(StructurePieceKind.StairStep, StairKit.BlackMarble.Stair, x, y, z, yaw);
        void B(float x, float y, float z, float yaw) => Add(StructurePieceKind.StairFiller, "blackmarble_2x1x1", x, y, z, yaw);
        void C(float x, float y, float z, float yaw) => Add(StructurePieceKind.StairFiller, "blackmarble_1x1", x, y, z, yaw);
        void F(float x, float y, float z, float yaw) => Add(StructurePieceKind.StairFloor, StairKit.BlackMarble.Floor, x, y, z, yaw);
        S(0.924f, 31.477f, 0.383f, 67.5f); S(-0.924f, 32.477f, -0.383f, 67.5f); B(-2.310f, 32.977f, -0.957f, 67.5f);
        S(-3.230f, 33.477f, -0.842f, 90f); B(-4.730f, 33.977f, -0.842f, 90f); S(-5.537f, 34.477f, -0.383f, 112.5f);
        S(-7.385f, 35.477f, 0.383f, 112.5f); B(-8.771f, 35.977f, 0.957f, 112.5f); S(-9.340f, 36.477f, 1.689f, 135f);
        S(-10.754f, 37.477f, 3.104f, 135f); B(-11.814f, 37.977f, 4.164f, 135f); C(-12.254f, 37.977f, 4.018f, 180f);
        S(-11.754f, 38.477f, 5.518f, 180f); B(-11.754f, 38.977f, 7.018f, 180f); S(-11.295f, 39.477f, 7.824f, 202.5f);
        F(-8.683f, 39.977f, 8.906f, 292.5f); F(-10.530f, 39.977f, 9.672f, 22.5f);
        return run;
    }

    /// <summary>A road meets a staircase laid before it only at its foot or top, straight on, never on or under its flight: a
    /// road laid later joined the network at the foot at -6951.1,3360.4 from the south-west, levelled to the foot's height,
    /// and ran on under the first stairs, which stood in its middle (the spur rule, <see cref="AFootOnARoadGoingOnPastItIsASpur"/>,
    /// sees only the roads laid before the staircase). That road, as stored there, is refused; the staircase's own road, straight
    /// on from the north-east, is not. Generated, a road to the foot from the south-west stores nothing on the flight.</summary>
    [Fact]
    public void ARoadLaidLaterNeverRunsUnderAStaircasesFlight()
    {
        RoadSpatialGrid.PlannedPath Road(params (float x, float z, float h)[] points) => new(points.Select(p => new Vector2(p.x, p.z)).ToList(),
            points.Select(p => p.h).ToList(), points.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 40f, false);
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld());
        StairStructures.Add(JunctionFootRun(0f));
        // As stored on the integration build: down the slope to the foot's height 7 m short of it, level from there.
        var underIt = Road((-15.09f, -7.54f, 36.02f), (-13.15f, -6.57f, 35.12f), (-11.11f, -5.55f, 34.14f), (-9.04f, -4.52f, 33.34f),
            (-7.00f, -3.50f, 32.48f), (-6.01f, -3.01f, 32.48f), (-5.06f, -2.53f, 32.48f), (-4.15f, -2.07f, 32.48f), (-3.28f, -1.64f, 32.48f),
            (-2.48f, -1.24f, 32.48f), (-1.74f, -0.87f, 32.48f), (-1.08f, -0.54f, 32.48f), (-0.49f, -0.25f, 32.48f), (0f, 0f, 32.48f));
        Assert.Equal(RoadNetworkGenerator.OnAFlightRefusal, RoadNetworkGenerator.MeetingRefusal(new() { underIt }, out Vector2 at, TestRecord.Current));
        Assert.InRange(Vector2.Distance(at, new Vector2(-5f, -2.5f)), 0f, 4f);
        var straightOn = Road((0f, 0f, 32.48f), (0.85f, 0.42f, 32.48f), (1.70f, 0.85f, 32.48f), (2.54f, 1.27f, 32.51f),
            (3.39f, 1.70f, 32.57f), (4.24f, 2.12f, 32.66f), (5.09f, 2.54f, 32.78f), (5.94f, 2.97f, 32.94f), (6.78f, 3.39f, 33.13f));
        Assert.Null(RoadNetworkGenerator.MeetingRefusal(new() { straightOn }, out _, TestRecord.Current));

        // Generated on flat ground at 40 (the staircase raised to stand on it): the road from the south-west to the foot.
        RoadNetworkGenerator.Reset();
        var world = new FlatWorld();
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { TerrainVarianceThreshold = 1000f, Meander = 0f });
        StairRun laid = JunctionFootRun(40f - 32.48f);
        StairStructures.Add(laid);
        StairStructures.MarkStanding(laid);
        RoadNetworkGenerator.GenerateRoad(new Vector2(-60f, -30f), 0f, new Vector2(0f, 0f), 0f, 4f, TestRecord.Current, "to the foot");
        var stored = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(-6f, 0f, 2f), 20f).Where(rp => rp.IsRoad).ToList();
        Assert.False(RoadStairRuns.OnALaidFlight(stored.Select(rp => rp.p).ToList(), stored.Select(rp => rp.h).ToList(), out Vector2 onIt),
            FormattableString.Invariant($"road stored on the flight at ({onIt.x:F1}, {onIt.y:F1})"));
    }

    /// <summary>The road from the south-west onto the lower stairs of the staircase at the foot -6951.1,3360.4 (as stored on
    /// the integration build, <see cref="ARoadLaidLaterNeverRunsUnderAStaircasesFlight"/>), the staircase laid
    /// <paramref name="up"/> higher than it stood.</summary>
    private static RoadSpatialGrid.PlannedPath OntoTheLowerStairs(float up = 0f)
    {
        var points = new (float x, float z, float h)[] { (-15.09f, -7.54f, 36.02f), (-13.15f, -6.57f, 35.12f), (-11.11f, -5.55f, 34.14f),
            (-9.04f, -4.52f, 33.34f), (-7.00f, -3.50f, 32.48f), (-6.01f, -3.01f, 32.48f), (-5.06f, -2.53f, 32.48f), (-4.15f, -2.07f, 32.48f),
            (-3.28f, -1.64f, 32.48f), (-2.48f, -1.24f, 32.48f), (-1.74f, -0.87f, 32.48f), (-1.08f, -0.54f, 32.48f), (-0.49f, -0.25f, 32.48f), (0f, 0f, 32.48f) };
        return new(points.Select(p => new Vector2(p.x, p.z)).ToList(), points.Select(p => p.h + up).ToList(),
            points.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 40f, false);
    }

    /// <summary>A road laid later onto a staircase's lower stairs, not its foot, is not refused where a landing fits: the
    /// flight is cut back from below to the row the road reaches and the road's ground there filled level with that row, the
    /// road meeting its foot. The south-west road at the foot -6951.1,3360.4 lands on the row whose base stands at 34.48 (two
    /// metres over the foot), its fill within the cap; the three stairs under it, their two wedges and their cuts go, the staircase's
    /// record keeps its foot where the road meets it, and the road runs on or under no flight. Generated on flat ground, a
    /// road from the south-west to the foot comes in from the south-west's diagonal (a knight's step from the west-south-west
    /// would pass over the cell the lower stairs stand on, RoadPathfinder.KnightBetweenPair) and lands on the row it reaches
    /// there, the one whose base stands at 33.48: nothing stored on the flight, the road level with the row at its new foot.</summary>
    [Fact]
    public void ARoadOntoAStaircasesLowerStairsLandsOnTheRowItReaches()
    {
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld());
        StairRun standing = JunctionFootRun(0f);
        StairStructures.Add(standing);
        StairStructures.MarkStanding(standing);
        var road = OntoTheLowerStairs();
        var plans = new List<RoadSpatialGrid.PlannedPath> { road };
        Assert.Null(RoadNetworkGenerator.MeetingRefusal(plans, out _, out var landing, landOnFlight: true, TestRecord.Current));
        Assert.NotNull(landing);
        Assert.Equal(34.477f, landing!.Height, 3);
        Assert.Equal(5, landing.Removed.Count);
        foreach (var (p, h) in road.Points.Zip(landing.Heights, (p, h) => (p, h)))
            Assert.InRange(Mathf.Abs(h - 40f), 0f, RoadConstants.TerrainDeltaMax);
        // Level with the row where it meets the row's foot.
        var atFoot = Enumerable.Range(0, road.Points.Count).Where(i => Vector2.Distance(road.Points[i], landing.Foot) <= RoadStairRuns.JoiningStep).ToList();
        Assert.NotEmpty(atFoot);
        Assert.All(atFoot, i => Assert.Equal(landing.Height, landing.Heights[i], 3));

        // Its cuts as laid, one under the second stair, one under the sixth (a road far off: the network stands).
        var far = new List<Vector2> { new(300f, 300f), new(340f, 300f) };
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(far, far.Select(_ => 40f).ToList(), far.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 40f, false));
        RoadSpatialGrid.CommitCuts(new[] { new Vector3(-0.924f, 32.327f, -0.383f), new Vector3(-9.34f, 36.327f, 1.689f) }, StairLayout.CutRadius * 2f);
        Assert.Null(RoadNetworkGenerator.MeetingRefusal(plans, out _, out landing, landOnFlight: true, TestRecord.Current));

        RoadNetworkGenerator.LandOnTheFlight(plans, landing!);
        Assert.True(RoadStairRuns.LayLanding(landing!));
        // The cut under the stair taken away would dig through the landing's fill: it goes; the one up the flight stays.
        List<float> Cuts(float x, float z) => RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(x, 0f, z), 0.1f).Where(rp => rp.cutOnly).Select(rp => rp.h).ToList();
        Assert.Empty(Cuts(-0.924f, -0.383f));
        Assert.NotEmpty(Cuts(-9.34f, 1.689f));
        StairRun trimmed = Assert.Single(StairStructures.Runs);
        Assert.Same(landing.Trimmed, trimmed);
        Assert.Equal(landing.Foot, trimmed.From);
        Assert.Equal(standing.To, trimmed.To);
        Assert.Equal(standing.Pieces.Count - 5, trimmed.Pieces.Count);
        Assert.DoesNotContain(trimmed.Pieces, p => p.Kind == StructurePieceKind.StairStep && p.Position.y < landing.Height - 0.01f);
        Assert.False(RoadStairRuns.OnALaidFlight(road.Points, road.Heights, out Vector2 onIt),
            FormattableString.Invariant($"landed road on the flight at ({onIt.x:F1}, {onIt.y:F1})"));
        // Saved and read back as cut back.
        StairRun read = Assert.Single(StairStructures.Parse(StairStructures.Serialize()));
        Assert.Equal(trimmed.From, read.From);
        Assert.Equal(trimmed.Pieces.Select(p => p.Position), read.Pieces.Select(p => p.Position));
        // The cells under the stairs taken away are open to road again.
        foreach (Vector2 r in landing.Removed.Where(r => Vector2.Distance(r, trimmed.From) > RoadPathfinder.CellSize))
            Assert.False(StairStructures.Standing(Mathf.RoundToInt(r.x / RoadPathfinder.CellSize), Mathf.RoundToInt(r.y / RoadPathfinder.CellSize)));

        // Generated on flat ground at 40 (the staircase raised to stand on it): the road from the south-west to the foot.
        RoadNetworkGenerator.Reset();
        var world = new FlatWorld();
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { TerrainVarianceThreshold = 1000f, Meander = 0f });
        StairRun laid = JunctionFootRun(40f - 32.48f);
        StairStructures.Add(laid);
        StairStructures.MarkStanding(laid);
        RoadNetworkGenerator.GenerateRoad(new Vector2(-60f, -30f), 0f, new Vector2(0f, 0f), 0f, 4f, TestRecord.Current, "to the foot");
        var stored = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(-6f, 0f, 2f), 20f).Where(rp => rp.IsRoad).ToList();
        Assert.False(RoadStairRuns.OnALaidFlight(stored.Select(rp => rp.p).ToList(), stored.Select(rp => rp.h).ToList(), out onIt),
            FormattableString.Invariant($"road stored on the flight at ({onIt.x:F1}, {onIt.y:F1})"));
        // It landed on the row it reaches from the diagonal, 33.48 + 7.52: the staircase cut back to it (two stairs and a
        // wedge) and the road stored level with it at its foot.
        Assert.Equal(1, RoadStairRuns.FlightLandings);
        StairRun cutBack = Assert.Single(StairStructures.Runs);
        Assert.Equal(laid.Pieces.Count - 3, cutBack.Pieces.Count);
        var footRoad = stored.Where(rp => Vector2.Distance(rp.p, cutBack.From) <= RoadStairRuns.JoiningStep).ToList();
        Assert.NotEmpty(footRoad);
        Assert.All(footRoad, rp => Assert.Equal(41f, rp.h, 2));
        // The road that meets its new foot is the landing's road, recorded on the moved end (RoadStairRuns.MeetLanding), and
        // the foot reads onto it, on the finished ground as the audit reads it (StairEnds.GroundOf: the road stands on its
        // fill), so the foot is not read NOT VERIFIED.
        Assert.NotNull(cutBack.FromRoad);
        Assert.True(Vector2.Distance(cutBack.FromRoad!.Points[0], cutBack.From) <= RoadStairRuns.JoiningStep);
        Assert.NotNull(cutBack.FromRoad.Stored());
        StairEnds.End newFoot = StairEnds.Read(cutBack, StairEnds.GroundOf(world, TestRecord.Current), TestRecord.Current, StairStructures.MetAtEnds(cutBack)).Single(e => !e.Top);
        Assert.True(newFoot.Verdict == StairEnds.Verdict.Ok, StairEnds.Line(newFoot));
    }

    /// <summary>The landing of <see cref="ARoadOntoAStaircasesLowerStairsLandsOnTheRowItReaches"/> on a 4 m flight as the
    /// layout lays it (StairLayout.LayFlight: each row two lanes side by side): the road meets the foot of the whole row it
    /// lands on, the middle of the row's low edge, and the flight is cut back to that row with both its lanes, the
    /// foot never beside the row.</summary>
    [Fact]
    public void ARoadLandingOnAWideFlightMeetsTheRowsFootInItsMiddle()
    {
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld());
        StairKit kit = StairKit.BlackMarble;
        StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 31.477f, Enumerable.Repeat(247.5f, 8).ToList(), kit, (_, _) => 31f,
            width: RoadStairRuns.Width);
        Vector2 top = new Vector2(plan.End.x, plan.End.z);
        StairRun standing = StairRun.FromPlan(new Vector2(0f, 0f), top, RoadStairRuns.Width, plan, kit);
        StairStructures.Add(standing);
        StairStructures.MarkStanding(standing);
        var road = OntoTheLowerStairs();
        Assert.Null(RoadNetworkGenerator.MeetingRefusal(new() { road }, out _, out var landing, landOnFlight: true, TestRecord.Current));
        Assert.NotNull(landing);
        // The lowest row left: both its lanes, its foot the middle of their low edges.
        var row = landing!.Plan.Pieces.Where(p => p.Kind == StairPieceKind.Stair && Mathf.Abs(p.Position.y - landing.Height) < 0.01f).ToList();
        Assert.Equal(2, row.Count);
        Vector2 middle = row.Select(p => StairLayout.Footprint(p).back).Aggregate((a, b) => a + b) * (1f / row.Count);
        Assert.True(Vector2.Distance(landing.Foot, middle) < 0.1f, FormattableString.Invariant($"foot at {landing.Foot}, the row's at {middle}"));
    }

    /// <summary>
    /// Generation stores the road its final check read (RoadNetworkGenerator.WrittenRoad), a landing's edits made first in
    /// what was checked: the south-west road to the foot lands on the row two metres up (RoadStairRuns.LayLanding), raising
    /// the staircase's own road from the north-east there. What is stored is exactly the network before it with the raises the check read
    /// (RoadSpatialGrid.Raises, the commit's own rule) and the cuts the landing takes back gone, plus the points the check
    /// read (RoadNetworkGenerator.WrittenPoints: its road, junction fills, start pads, ways into its locations and cuts), and
    /// its staircases are the runs the check read: no fill or pad is read again after the check, and no staircase made again.
    /// </summary>
    [Fact]
    public void GenerationStoresTheRoadItsFinalCheckRead()
    {
        RoadNetworkGenerator.Reset();
        var world = new FlatWorld();
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { TerrainVarianceThreshold = 1000f, Meander = 0f });
        StairRun laid = JunctionFootRun(40f - 32.48f);
        StairStructures.Add(laid);
        StairStructures.MarkStanding(laid);
        // The staircase's own road from the north-east, at the old foot's height, which the landing raises with it.
        RoadSpatialGrid.PlannedPath own = StaircasesOwnRoad();
        own = new RoadSpatialGrid.PlannedPath(own.Points, own.Heights.Select(h => h + 40f - 32.48f).ToList(), own.DebugInfos, own.Width, own.TotalLength, false);
        RoadSpatialGrid.Commit(own);
        laid.FromRoad = StairRoad.Of(own, atStart: false);
        var centre = new Vector3(-30f, 0f, -15f);
        RoadNetworkGenerator.WrittenRoad? read = null;
        List<RoadSpatialGrid.RoadPoint>? before = null;
        RoadNetworkGenerator.RoadChecked = w => { read = w; before = RoadSpatialGrid.GetRoadPointsNearPosition(centre, 150f); };
        try { Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-60f, -30f), 0f, new Vector2(0f, 0f), 0f, 4f, TestRecord.Current, "to the foot")); }
        finally { RoadNetworkGenerator.RoadChecked = null; }
        Assert.Equal(1, RoadStairRuns.FlightLandings);
        Assert.NotNull(read);
        Assert.NotEmpty(read!.Ground.Raised);

        var after = RoadSpatialGrid.GetRoadPointsNearPosition(centre, 150f);
        static string Key(RoadSpatialGrid.RoadPoint rp) => FormattableString.Invariant(
            $"{rp.p.x:R},{rp.p.y:R} h{rp.h:R} w{rp.w:R} {(rp.cutOnly ? "c" : "")}{(rp.intoLocation ? "i" : "")}{(rp.unpainted ? "u" : "")}{(rp.mound ? "m" : "")}{(rp.paintOnly ? "p" : "")}");
        var raises = new RoadSpatialGrid.Raises(read.Ground.Raised);
        var afterKeys = after.Select(Key).ToList();
        var expected = new List<string>();
        foreach (RoadSpatialGrid.RoadPoint rp in before!)
        {
            RoadSpatialGrid.RoadPoint now = rp;
            if (raises.To(rp, CrossIslandReads.Me, out float to)) now.h = to;
            // The cuts under the stairs the landing takes away go (RoadSpatialGrid.TakeBack).
            if (now.cutOnly && !afterKeys.Contains(Key(now))) continue;
            expected.Add(Key(now));
        }
        expected.AddRange(RoadNetworkGenerator.WrittenPoints(read.Footprint).Select(Key));
        expected.Sort(StringComparer.Ordinal);
        afterKeys.Sort(StringComparer.Ordinal);
        var missing = expected.Except(afterKeys).ToList();
        var extra = afterKeys.Except(expected).ToList();
        Assert.True(missing.Count == 0 && extra.Count == 0 && expected.Count == afterKeys.Count,
            $"{expected.Count} checked, {afterKeys.Count} stored; checked not stored: {string.Join("; ", missing.Take(6))}; stored not checked: {string.Join("; ", extra.Take(6))}");
        // Its staircases are the runs its check read; the staircase it landed on stands cut back.
        foreach (var (run, _, _) in read.Footprint.Runs) Assert.Contains(StairStructures.Runs, r => ReferenceEquals(r, run));
        Assert.DoesNotContain(StairStructures.Runs, r => ReferenceEquals(r, laid));
    }

    /// <summary>
    /// A road's checks read the ground its landing leaves (RoadNetworkGenerator.AsWritten, RoadTerrainModifier.AsStored with
    /// its landing): the south-west road to the foot lands on the row two metres up over the staircase's lower stairs, whose
    /// cuts as laid dug under them. The landing takes back the cut under the stairs it takes away (RoadStairRuns.CutsTakenBack)
    /// and cuts the staircase back (its walk floor with it), and the ground its final check read round the landing is the
    /// ground the network leaves once it is stored.
    /// </summary>
    [Fact]
    public void ALandingsChecksReadTheGroundItsCommitLeaves()
    {
        RoadNetworkGenerator.Reset();
        var world = new FlatWorld();
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { TerrainVarianceThreshold = 1000f, Meander = 0f });
        float up = 40f - 32.48f;
        StairRun laid = JunctionFootRun(up);
        StairStructures.Add(laid);
        StairStructures.MarkStanding(laid);
        // Its cuts as laid, one under the second stair (taken back with it), one under the sixth.
        RoadSpatialGrid.CommitCuts(new[] { new Vector3(-0.924f, 32.327f + up, -0.383f), new Vector3(-9.34f, 36.327f + up, 1.689f) }, StairLayout.CutWidth);
        var far = new List<Vector2> { new(300f, 300f), new(340f, 300f) };
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(far, far.Select(_ => 40f).ToList(), far.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 40f, false));
        var vertices = new List<(int x, int z)>();
        for (int x = -14; x <= 4; x++) for (int z = -8; z <= 12; z++) vertices.Add((x, z));
        Dictionary<(int, int), float>? read = null;
        RoadNetworkGenerator.RoadChecked = w =>
        {
            using (RoadNetworkGenerator.AsWritten(w.Footprint))
            {
                Func<int, int, float> finished = StructureGround.Vertices(world, TestRecord.Current);
                read = vertices.ToDictionary(v => v, v => finished(v.x, v.z));
            }
        };
        try { Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-60f, -30f), 0f, new Vector2(0f, 0f), 0f, 4f, TestRecord.Current, "to the foot")); }
        finally { RoadNetworkGenerator.RoadChecked = null; }
        Assert.Equal(1, RoadStairRuns.FlightLandings);
        Assert.Empty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(-0.924f, 0f, -0.383f), 0.1f).Where(rp => rp.cutOnly));
        Func<int, int, float> stored = StructureGround.Vertices(world, TestRecord.Current);
        var differ = vertices.Where(v => Mathf.Abs(stored(v.x, v.z) - read![v]) > 1e-4f)
            .Select(v => FormattableString.Invariant($"({v.x}, {v.z}) {read![v]:F2} checked, {stored(v.x, v.z):F2} stored")).ToList();
        Assert.True(differ.Count == 0, string.Join("; ", differ.Take(8)));
    }

    /// <summary>
    /// The keep-clear judges the ground a road's landing changes (RoadNetworkGenerator.UnderAPlannedStructure over its landing's
    /// edits): a landing onto the staircase at the foot -6951.1,3360.4 takes back the cut under the second stair, whose batter
    /// reaches under another staircase planned 2.5 m south of it. Nothing else of the road reaches that staircase, but taking
    /// the cut back changes the ground under it, so the road is refused for it: the scan is not bounded by the road's own
    /// points and raises alone.
    /// </summary>
    [Fact]
    public void ALandingsTakenBackCutUnderAnotherStructureIsJudged()
    {
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld());
        StairRun standing = JunctionFootRun(0f);
        StairStructures.Add(standing);
        StairStructures.MarkStanding(standing);
        var road = OntoTheLowerStairs();
        var plans = new List<RoadSpatialGrid.PlannedPath> { road };
        var far = new List<Vector2> { new(300f, 300f), new(340f, 300f) };
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(far, far.Select(_ => 40f).ToList(), far.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 40f, false));
        RoadSpatialGrid.CommitCuts(new[] { new Vector3(-0.924f, 32.327f, -0.383f) }, StairLayout.CutWidth);
        Assert.Null(RoadNetworkGenerator.MeetingRefusal(plans, out _, out var landing, landOnFlight: true, TestRecord.Current));
        Assert.NotNull(landing);
        // Another staircase, 2.5 m south of the cut, under its batter.
        var other = new StairRun { From = new Vector2(-0.924f, -3.4f), To = new Vector2(-0.924f, -2.4f), Width = RoadStairRuns.Width, Kit = StairKit.Stone };
        other.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(-0.924f, 38f, -2.9f), YawDegrees = 180f });
        StairStructures.Add(other);
        // The road's landing alone, as its checks read it: no points of its own, no other raise.
        var written = new RoadNetworkGenerator.ManualAppend { Landing = landing };
        string? refused = RoadNetworkGenerator.UnderAPlannedStructure(written, new List<RoadCrossing>(), new List<RoadStairSpan>(), out Vector2 at, TestRecord.Current, landing!.Run);
        Assert.True(refused != null && refused.Contains("staircase (-0.9, -3.4)"), refused ?? "not refused");
        Assert.True(Vector2.Distance(at, new Vector2(-0.924f, -2.9f)) <= 2f, $"at {at}");
    }

    /// <summary>
    /// A road's meeting with the network is judged as generation judges it, through the one planner of its location ends
    /// (RoadNetworkGenerator.PlanLocationEnds) and the one list (RoadRefusal). The south-west road onto the staircase's lower
    /// stairs meets the network as planned (a landing fits) and is laid with its landing: its plans changed since that meeting
    /// (LocationEndContext.ChangedSinceMeeting), so the list meets it again as finished. A road that nothing changed after its
    /// meeting is not met again. And with that landed arrival a way into the location it ends at already (LocationWaysIn), the
    /// duplicate is judged before the finished meeting: dropped (Refusal.ReEnd), as generation does.
    /// </summary>
    [Fact]
    public void ARoadChangedByItsLandingIsMetAgainAfterItsReEnd()
    {
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld { Height = 33f });
        StairRun standing = JunctionFootRun(0f);
        StairStructures.Add(standing);
        StairStructures.MarkStanding(standing);
        var far = new List<Vector2> { new(300f, 300f), new(340f, 300f) };
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(far, far.Select(_ => 40f).ToList(), far.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 40f, false));
        Vector2 location = new(4f, 2f);
        RoadNetworkGenerator.PlannedRoad Planned(RoadSpatialGrid.PlannedPath road, float radius)
        {
            var planned = new RoadNetworkGenerator.PlannedRoad
            {
                StartCenter = road.Points[0], EndCenter = location, Path = new List<Vector2>(road.Points), Plans = new List<RoadSpatialGrid.PlannedPath> { road },
                Ends = new RoadNetworkGenerator.LocationEndContext(0f, radius, false, radius > 0f, null, null, 4f, 0f, radius),
            };
            RoadNetworkGenerator.PlanLocationEnds(planned, null, tally: false, landOnFlight: true, TestRecord.Current);
            return planned;
        }
        int MeetingsIn(RoadNetworkGenerator.PlannedRoad road)
        {
            int before = RoadNetworkGenerator.t_meetingsAsked;
            RoadNetworkGenerator.RoadRefusal(road, out _, TestRecord.Current);
            return RoadNetworkGenerator.t_meetingsAsked - before;
        }

        // Landed on the flight: met as planned, changed by its landing, met again as finished.
        RoadNetworkGenerator.PlannedRoad landed = Planned(OntoTheLowerStairs(), 0f);
        Assert.True(landed.Ends.MeetingAsked && landed.Ends.MeetingRefused == null, landed.Ends.MeetingRefused);
        Assert.NotNull(landed.Landing);
        Assert.True(landed.Ends.ChangedSinceMeeting);
        Assert.Equal(1, MeetingsIn(landed));

        // A road off the flight that nothing changes after its meeting: not met again.
        var off = Enumerable.Range(0, 12).Select(k => new Vector2(100f + 2f * k, 100f)).ToList();
        RoadNetworkGenerator.PlannedRoad plain = Planned(new RoadSpatialGrid.PlannedPath(off, off.Select(_ => 40f).ToList(),
            off.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 22f, false), 0f);
        Assert.True(plain.Ends.MeetingAsked && plain.Landing == null && !plain.Ends.ChangedSinceMeeting);
        Assert.Equal(0, MeetingsIn(plain));

        // Its landed arrival a way into the location at its end already: a duplicate, dropped, before the finished meeting.
        var rules = RoadRules.Plain with { CorridorSnap = RoadRules.Default.CorridorSnap };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        RoadNetworkGenerator.PlannedRoad reEnded = Planned(OntoTheLowerStairs(), 6f);
        Assert.NotNull(reEnded.Landing);
        RoadSpatialGrid.PlannedPath laid = reEnded.Plans[0];
        LocationWaysIn.Record(location, LocationWaysIn.Of(laid.Points, laid.Heights, location)!);
        try
        {
            RoadNetworkGenerator.Refusal? refused = RoadNetworkGenerator.RoadRefusal(reEnded, out _, TestRecord.Current);
            Assert.Equal(RoadNetworkGenerator.BesideItsApproachRefusal, refused?.Reason);
            Assert.NotNull(refused!.ReEnd);
        }
        finally { LocationWaysIn.Reset(); }
    }

    /// <summary>
    /// Generation writes a landing's raises once, with the road's other raises in their order (CrossingGround.Raises,
    /// RaiseOthers), and the landing does not raise them again (RoadStairRuns.LayLanding with its own road raised already):
    /// the south-west road landing on the staircase whose own road from the north-east it raises, generated, writes one set
    /// of raises naming that road's points, once.
    /// </summary>
    [Fact]
    public void GenerationWritesALandingsRaisesOnce()
    {
        RoadNetworkGenerator.Reset();
        var world = new FlatWorld();
        _scope.WithWorld(world);
        SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { TerrainVarianceThreshold = 1000f, Meander = 0f });
        StairRun laid = JunctionFootRun(40f - 32.48f);
        StairStructures.Add(laid);
        StairStructures.MarkStanding(laid);
        RoadSpatialGrid.PlannedPath own = StaircasesOwnRoad();
        own = new RoadSpatialGrid.PlannedPath(own.Points, own.Heights.Select(h => h + 40f - 32.48f).ToList(), own.DebugInfos, own.Width, own.TotalLength, false);
        RoadSpatialGrid.Commit(own);
        laid.FromRoad = StairRoad.Of(own, atStart: false);
        RoadSpatialGrid.t_raisesWritten = new List<RoadSpatialGrid.Raises>();
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-60f, -30f), 0f, new Vector2(0f, 0f), 0f, 4f, TestRecord.Current, "to the foot"));
        List<RoadSpatialGrid.Raises> written = RoadSpatialGrid.t_raisesWritten!;
        RoadSpatialGrid.t_raisesWritten = null;
        Assert.Equal(1, RoadStairRuns.FlightLandings);
        var ownPoints = new HashSet<Vector2>(own.Points);
        int naming = written.Count(r => r.Sources.Any(rp => ownPoints.Contains(rp.p)));
        Assert.True(naming == 1, $"{naming} sets of raises written naming the staircase's own road");
    }

    /// <summary><see cref="FlatWorld"/> with a ditch 7.5 m deep beside the south-west road's last metres to the foot at the
    /// origin, on the south-west diagonal it comes in on, 1.4 to 3 m off its line on the side away from the flight: under the
    /// road's edge, not its centre.</summary>
    private sealed class DitchWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            float along = (wx + wy) / Mathf.Sqrt(2f), off = (wy - wx) / Mathf.Sqrt(2f);
            return along > -14f && along < 2f && off < -1.4f && off > -3f ? 32.5f : 40f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 77;
    }

    /// <summary>A landing onto a staircase's lower stairs changes the road after its earthwork was first judged: the south-west
    /// road to the foot at the origin, level at 40 over a ditch 7.5 m under its edge (within the 8 m cap), lands on the row a
    /// metre up, and its edge then stands 8.5 m over the ditch. Its fill at its centre is within the cap, as the landing judges
    /// it; as finished, across its width, it is not: the road is refused, nothing of it stored and the staircase not cut back.</summary>
    [Fact]
    public void ARoadPastTheEarthworkCapOnceLandedOnAFlightIsRefused()
    {
        RoadNetworkGenerator.Reset();
        var world = new DitchWorld();
        _scope.WithWorld(world);
        using var cap1 = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });
        SetPathfinder(new RoadPathfinder(world, RoadRules.Ambient) { TerrainVarianceThreshold = 1000f, Meander = 0f });
        StairRun laid = JunctionFootRun(40f - 32.48f);
        StairStructures.Add(laid);
        StairStructures.MarkStanding(laid);
        bool built;
        built = RoadNetworkGenerator.GenerateRoad(new Vector2(-60f, -30f), 0f, new Vector2(0f, 0f), 0f, 4f, TestRecord.Current, "to the foot");
        var stored = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(-6f, 0f, -3f), 20f).Where(rp => rp.IsRoad).ToList();
        Assert.False(built, "built: " + string.Join(" ", stored.Select(rp => FormattableString.Invariant($"({rp.p.x:F1},{rp.p.y:F1},{rp.h:F2})"))));
        Assert.Empty(stored);
        Assert.Equal(0, RoadStairRuns.FlightLandings);
        Assert.Equal(laid.Pieces.Count, Assert.Single(StairStructures.Runs).Pieces.Count);
    }

    /// <summary>The staircase's own road at the foot -6951.1,3360.4, laid before the road from the south-west: from the
    /// east to the foot, at the foot's height.</summary>
    private static RoadSpatialGrid.PlannedPath StaircasesOwnRoad()
    {
        var own = new List<Vector2> { new(10.17f, 5.09f), new(6.78f, 3.39f), new(3.39f, 1.70f), new(0f, 0f) };
        return new RoadSpatialGrid.PlannedPath(own, own.Select(_ => 32.48f).ToList(), own.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 11.4f, false);
    }

    /// <summary>At -6952,3360 the staircase's own road meets its old foot about two metres under the row the south-west road
    /// lands on. That road is raised to the landing as well, its end level with the row on the landing's ground and eased
    /// down to where it was at the road grade, within the earthwork cap: both roads end level on the landing, and the
    /// network and the staircase save and read back so.</summary>
    [Fact]
    public void TheRoadAtTheOldFootIsRaisedToTheLandingToo()
    {
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld());
        StairRun standing = JunctionFootRun(0f);
        StairStructures.Add(standing);
        StairStructures.MarkStanding(standing);
        RoadSpatialGrid.Commit(StaircasesOwnRoad());
        standing.FromRoad = StairRoad.Of(StaircasesOwnRoad(), atStart: false);
        var road = OntoTheLowerStairs();
        var plans = new List<RoadSpatialGrid.PlannedPath> { road };
        Assert.Null(RoadNetworkGenerator.MeetingRefusal(plans, out _, out var landing, landOnFlight: true, TestRecord.Current));
        Assert.NotNull(landing);
        Assert.Equal(34.477f, landing!.Height, 3);
        // The old road's end at the old foot goes up the two metres; on along it, eased at the road grade.
        Assert.Contains(landing.Others, o => o.at.p == default(Vector2) && Mathf.Abs(o.to - landing.Height) < 1e-3f);
        foreach (var (at, to) in landing.Others)
        {
            float off = landing.Removed.Min(r => Vector2.Distance(r, at.p));
            Assert.True(to >= at.h && to <= landing.Height + 1e-3f, FormattableString.Invariant($"the old road at {at.p} goes from {at.h:F2} to {to:F2}"));
            Assert.True(Mathf.Abs(to - 40f) <= RoadConstants.TerrainDeltaMax);
            if (off >= RoadStairRuns.OnRoad) Assert.True(landing.Height - to <= RoadGrade.Configured * Vector2.Distance(at.p, default) + 1e-3f, FormattableString.Invariant($"the old road at {at.p} stands {landing.Height - to:F2} under the landing"));
        }

        RoadNetworkGenerator.LandOnTheFlight(plans, landing);
        Assert.True(RoadStairRuns.LayLanding(landing));
        RoadSpatialGrid.Commit(road);
        // Both roads end level on the landing: every stored road point on its ground stands at the row's height.
        void AssertLevel(string when)
        {
            var onLanding = landing.Removed.SelectMany(r => RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(r.x, 0f, r.y), 0.5f))
                .Concat(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(0f, 0f, 0f), 0.1f)).Where(rp => rp.IsRoad).ToList();
            Assert.NotEmpty(onLanding);
            Assert.All(onLanding, rp => Assert.True(Mathf.Abs(rp.h - landing.Height) < 0.01f,
                FormattableString.Invariant($"{when}: road at {rp.p} stands {rp.h:F2}, the landing {landing.Height:F2}")));
            var old = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(3.39f, 0f, 1.70f), 0.1f).Where(rp => rp.IsRoad).ToList();
            Assert.NotEmpty(old);
            Assert.All(old, rp => Assert.True(rp.h > 32.48f + 0.1f, FormattableString.Invariant($"{when}: the old road at {rp.p} still at {rp.h:F2}")));
        }
        AssertLevel("laid");
        // Saved and read back.
        byte[]? roads = RoadSpatialGrid.SerializeAllRoadPoints();
        byte[] stairs = StairStructures.Serialize();
        RoadSpatialGrid.Clear();
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(roads!));
        AssertLevel("read back");
        StairRun read = Assert.Single(StairStructures.Parse(stairs));
        Assert.Equal(landing.Foot, read.From);
        Assert.Equal(landing.Trimmed.Pieces.Select(p => p.Position), read.Pieces.Select(p => p.Position));
    }

    /// <summary>The road's width at each of its points, as a landing measures its earthwork (RoadStairRuns.LandingOnto).</summary>
    private static List<float> Widths(RoadSpatialGrid.PlannedPath road) => Enumerable.Range(0, road.Points.Count).Select(road.WidthAt).ToList();

    /// <summary>
    /// A landing raises only the staircase's own road (the landing fill raises its own road, nothing else). At the
    /// foot -6951.1,3360.4 the staircase's own road from the east is raised to the landing; another road laid
    /// beside it, 3 m south of it and off the landing's ground, is left exactly as it stood (the raise does not walk from
    /// point to point within 4 m whatever road each is). And where the other road runs onto the
    /// landing's ground itself, at the foot's old height, the landing is refused rather than raise it.
    /// </summary>
    [Fact]
    public void ALandingRaisesOnlyTheStaircasesOwnRoad()
    {
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld());
        StairRun standing = JunctionFootRun(0f);
        StairStructures.Add(standing);
        StairStructures.MarkStanding(standing);
        RoadSpatialGrid.Commit(StaircasesOwnRoad());
        standing.FromRoad = StairRoad.Of(StaircasesOwnRoad(), atStart: false);
        // Beside the own road, 3 m south of it, from 4 m to 12 m east of the foot: within 4 m of the own road's points.
        var beside = new List<Vector2> { new(12f, 3.0f), new(9f, 1.5f), new(6f, 0f), new(4f, -1.0f) };
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(beside, beside.Select(_ => 32.48f).ToList(), beside.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 9f, false));
        var road = OntoTheLowerStairs();
        RoadStairRuns.FlightLanding? landing = RoadStairRuns.LandingOnto(road.Points, road.Heights, Widths(road), (_, _) => 40f, _ => 40f, RoadConstants.TerrainDeltaMax, TestRecord.Current);
        Assert.NotNull(landing);
        Assert.Contains(landing!.Others, o => o.at.p == default(Vector2) && Mathf.Abs(o.to - landing.Height) < 1e-3f);
        var besideAt = new HashSet<Vector2>(beside);
        Assert.DoesNotContain(landing.Others, o => besideAt.Contains(o.at.p));
        Assert.All(landing.Others, o => Assert.Contains(o.at.p, StaircasesOwnRoad().Points));

        // Another road onto the landing's ground at the old foot's height: refused, nothing raised.
        RoadSpatialGrid.Clear();
        RoadSpatialGrid.Commit(StaircasesOwnRoad());
        var onto = new List<Vector2> { new(-2f, 6f), new(-1f, 3f), new(-0.5f, 1.5f) };
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(onto, onto.Select(_ => 32.48f).ToList(), onto.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, 5f, false));
        Assert.Null(RoadStairRuns.LandingOnto(road.Points, road.Heights, Widths(road), (_, _) => 40f, _ => 40f, RoadConstants.TerrainDeltaMax, TestRecord.Current));
    }

    /// <summary>The refusal of a landing names which check refused it (log text only): past the earthwork cap, and with a location over
    /// the stairs; the refusal text itself stays <see cref="RoadNetworkGenerator.OnAFlightRefusal"/>.</summary>
    [Fact]
    public void ALandingRefusalNamesTheCheckThatRefusedIt()
    {
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld());
        StairRun standing = JunctionFootRun(0f);
        StairStructures.Add(standing);
        StairStructures.MarkStanding(standing);
        var road = OntoTheLowerStairs();
        Assert.Null(RoadStairRuns.LandingOnto(road.Points, road.Heights, Widths(road), (_, _) => 50f, _ => 50f, RoadConstants.TerrainDeltaMax, TestRecord.Current));
        Assert.Contains("landing fill over the earthwork cap", RoadStairRuns.Reasons);
        Assert.NotNull(RoadStairRuns.LandingOnto(road.Points, road.Heights, Widths(road), (_, _) => 40f, _ => 40f, RoadConstants.TerrainDeltaMax, TestRecord.Current));
    }

    /// <summary>A landing whose fill would pass the earthwork cap, or that would fill into water or a location, is not laid: the
    /// road is refused as before. The south-west road onto the lower stairs at -6951.1,3360.4: on ground at 50 every row's
    /// landing is past the 8 m cap (with no cap, the row at 34.48 is taken); on ground at 30, under the shallows, and on
    /// ground at 40 with a location over the stairs, or with the staircase's own road at its foot under the landing's ground
    /// and a location over that road where it would be raised, none is laid; with nothing in the way, one is.</summary>
    [Fact]
    public void ALandingPastTheCapOrIntoWaterOrALocationIsRefused()
    {
        RoadNetworkGenerator.Reset();
        _scope.WithWorld(new FlatWorld());
        StairRun standing = JunctionFootRun(0f);
        StairStructures.Add(standing);
        StairStructures.MarkStanding(standing);
        var road = OntoTheLowerStairs();
        RoadStairRuns.FlightLanding? Landing(float ground, float cap) => RoadStairRuns.LandingOnto(road.Points, road.Heights, Widths(road), (_, _) => ground, _ => ground, cap, TestRecord.Current);
        Assert.NotNull(Landing(40f, RoadConstants.TerrainDeltaMax));
        Assert.Null(Landing(50f, RoadConstants.TerrainDeltaMax));
        Assert.Equal(34.477f, Landing(50f, float.PositiveInfinity)!.Height, 3);
        Assert.Null(Landing(30f, float.PositiveInfinity));
        try
        {
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(-3f, -1.5f), 3f) });
            Assert.Null(Landing(40f, float.PositiveInfinity));
            Assert.Equal(RoadNetworkGenerator.OnAFlightRefusal, RoadNetworkGenerator.MeetingRefusal(new() { road }, out _, out var none, landOnFlight: true, TestRecord.Current));
            Assert.Null(none);
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
        // A road on the landing's ground under it that is not the staircase's own (none is recorded at its foot) is never
        // raised: the landing is refused. The staircase's own road there (StairRun.FromRoad) is.
        RoadSpatialGrid.Commit(StaircasesOwnRoad());
        Assert.Null(Landing(40f, RoadConstants.TerrainDeltaMax));
        standing.FromRoad = StairRoad.Of(StaircasesOwnRoad(), atStart: false);
        Assert.NotNull(Landing(40f, RoadConstants.TerrainDeltaMax));
        // Nor where the staircase's own road comes to its foot at the foot's height and cannot be raised to the landing: a
        // location stands over it where it would be.
        try
        {
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(4f, 2f), 1.5f) });
            Assert.Null(Landing(40f, RoadConstants.TerrainDeltaMax));
        }
        finally { RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>()); }
        // Nothing laid: the staircase stands as it was.
        Assert.Same(standing, Assert.Single(StairStructures.Runs));
    }

    /// <summary>A boss's entrance is reached only by a road onto its own landing (at the Queen's entrance
    /// 7552,3392: a passing road counted as reaching it); any other location still by a road passing within reach.</summary>
    [Fact]
    public void ABossEntranceIsReachedOnlyAtItsOwnLanding()
    {
        Assert.True(RoadNetworkGenerator.OwnLandingOnly("Mistlands_DvergrBossEntrance1"));
        Assert.False(RoadNetworkGenerator.OwnLandingOnly("Crypt4"));
    }

    /// <summary>A narrow valley along z: faces of 1.4 down to a bottom 4 m wide at x = 0, 16 m under the flats either side,
    /// where 4 m staircases meet and span the valley cleanly within a rest.</summary>
    private sealed class SharpValleyWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 64f - Mathf.Clamp(16f - Mathf.Max(0f, Mathf.Abs(wx) - 2f) * 1.4f, 0f, 16f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>Through a narrow valley the two staircases meet at their feet on a shared floor at the bottom, with no road
    /// between them (the same rule applies to valleys): the
    /// second sets off from the first's foot point. Where the second, kept within the walkway cap, comes back close enough
    /// higher up, the valley is spanned there instead, the second setting off from the first's cut-back foot.</summary>
    [Fact]
    public void TwoStaircasesThroughASharpValleyMeetOnASharedFloor()
    {
        string Lay(out int shared, out int spanned)
        {
            RoadNetworkGenerator.Reset();
            var world = new SharpValleyWorld();
            _scope.WithWorld(world);
            SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
            bool built = RoadNetworkGenerator.GenerateRoad(new Vector2(-80f, 0f), 0f, new Vector2(80f, 0f), 0f, 4f, TestRecord.Current, "valley");
            shared = RoadStairRuns.ValleysMet;
            spanned = RoadStairRuns.ValleysSpanned;
            var low = new List<Vector2>();
            for (float x = -12f; x <= 12f; x += 1f) for (float z = -30f; z <= 30f; z += 1f)
                if (world.GetHeight(x, z) < 50f && RoadSpatialGrid.TryGetRoadWithin(new Vector2(x, z), 0.5f, out Vector2 at)) low.Add(at);
            Assert.True(built, "not built");
            return $"{StairStructures.Runs.Count} staircase(s), road in the valley at {string.Join(" ", low.Distinct().Take(6))}";
        }
        string laid = Lay(out int met, out int spans);
        Assert.True(met >= 1, "not met on a shared floor: " + laid);
        // Snapped: the shared floor straight on from the first's foot, its heading the first flight's turned round (the two runs
        // must line up where they connect in the valley).
        StairRun downRun = StairStructures.Runs[0], upRun = StairStructures.Runs[1];
        StructurePiece footStair = downRun.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep).OrderBy(p => p.Position.y).First();
        var footAt = new Vector2(footStair.Position.x, footStair.Position.z);
        if (spans >= 1)
        {
            // Spanned: the second's first piece on the first's foot, edge to edge (the span's own joins: ValleySpanRoadTests).
            Assert.InRange(upRun.Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport)
                .Min(p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), footAt)), 0f, StairLayout.PieceRun + 0.3f);
            Assert.EndsWith("at ", laid);
            return;
        }
        // The shared floor directly straight on from the foot stair (on a 4 m turn, a second floor row off the shared floor can
        // sit closer to the inside lane than PieceRun while the actual shared floor sits straight on at PieceRun).
        Vector2 ahead = footAt + StairLayout.Forward(footStair.YawDegrees) * StairLayout.PieceRun;
        StructurePiece floor = upRun.Pieces.Where(p => p.Kind == StructurePieceKind.StairFloor)
            .OrderBy(p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), ahead)).First();
        var at = new Vector2(floor.Position.x, floor.Position.z);
        // The floor one piece on from the foot stair (edge to edge), and nothing of
        // the first standing in it (the step sunk under its foot taken away).
        Assert.InRange(Vector2.Distance(at, footAt), StairLayout.PieceRun - 0.3f, StairLayout.PieceRun + 0.3f);
        Assert.DoesNotContain(downRun.Pieces, p => p.Kind != StructurePieceKind.StairSupport && Vector2.Distance(new Vector2(p.Position.x, p.Position.z), at) < 1f);
        float turned = Mathf.Abs(StairLayout.Wrap(floor.YawDegrees - footStair.YawDegrees + 180f) - 180f) % 180f;
        Assert.True(turned < 0.5f, $"the shared floor turned {turned} off the foot's line (foot yaw {footStair.YawDegrees} at {footStair.Position}, floor yaw {floor.YawDegrees} at {floor.Position}); runs {string.Join(" | ", StairStructures.Runs.Select(r => r.From + "->" + r.To + ": " + string.Join(" ", r.Pieces.Where(p => p.Kind != StructurePieceKind.StairSupport && p.Position.y < 48.5f).Select(p => $"{p.Kind.ToString().Substring(5, 2)}({p.Position.x:F1},{p.Position.y:F1},{p.Position.z:F1})y{p.YawDegrees}"))))}");
        Assert.Contains("road in the valley at ", laid);
        Assert.EndsWith("at ", laid);
    }

    /// <summary>The Queen's entrance (Mistlands_DvergrBossEntrance1 at 7552,3392 turned 315): its landing is
    /// where its own stairs meet the ground in front of its door, about 7538,3409, not its levelled flat's edge against the
    /// entrance building's west wall, where the road ended (the aims along the flat's joined edges); a road (<see cref="PlacedLocationShape.Ends"/>)
    /// may walk up to the door landing, while a staircase (<see cref="PlacedLocationShape.Aims"/>) stops at the flat
    /// landing's outer rim outside <see cref="PlacedLocationShape.StairDoorSetback"/> within <see cref="RoadNetworkGenerator.LandingReach"/>
    /// (falling back to <see cref="PlacedLocationShape.Ends"/> when the forecourt setback is off). Another location has no door landing.</summary>
    [Fact]
    public void ABossEntrancesLandingIsAtTheFootOfItsOwnStairs()
    {
        var flat = new LevelOp(0f, 6.5f, 1f, 15f, false, 24f, 3f, 1);
        var centre = new Vector2(7552f, 3392f);
        PlacedLocationShape queen = PlacedLocationShape.Of(centre, 315f, flat, 32f, null, (x, z) => 46f, prefab: "Mistlands_DvergrBossEntrance1");
        Assert.True(Vector2.Distance(queen.Landing, new Vector2(7538f, 3409f)) < 1f, $"landing at {queen.Landing}");
        var from = new Vector2(7525f, 3415f);
        var ends = queen.Ends((x, z) => 46f, from, 1f, 4);
        Assert.NotEmpty(ends);
        Assert.All(ends, e => Assert.True(Vector2.Distance(e.at, queen.Landing) <= RoadNetworkGenerator.LandingReach));
        var aims = queen.Aims((x, z) => 46f, from, 1f, 4);
        Assert.NotEmpty(aims);
        Assert.All(aims, a =>
        {
            float d = Vector2.Distance(a.at, queen.Landing);
            Assert.True(d >= PlacedLocationShape.StairDoorSetback - 0.01f, $"stair aim {a.at} intruded into door forecourt ({d:F2} m < {PlacedLocationShape.StairDoorSetback:F1} m)");
            Assert.True(d <= RoadNetworkGenerator.LandingReach + 0.01f, $"stair aim {a.at} exceeded LandingReach ({d:F2} m)");
        });
        var noSetback = queen.EntranceAims((x, z) => 46f, from, 1f, 4, forecourt: false, out _);
        Assert.Equal(ends.Select(e => e.at), noSetback.Select(a => a.at));
        PlacedLocationShape other = PlacedLocationShape.Of(centre, 315f, flat, 32f, null, (x, z) => 46f, prefab: "MountainCave02");
        Assert.Null(other.Door);
    }

    /// <summary>A Queen approach: from the road's end at 41.5 over a dip to 39.5 and up to the entrance at 46,
    /// laid as stairs down, a floor and stairs up; it should be a straight run of floors over the dip. A valley no
    /// deeper than the walkway cap under both ends is no turn: the approach crosses it level, on columns.</summary>
    [Fact]
    public void AnApproachCrossesADipWithinTheWalkwayCapLevel()
    {
        float Ground(float x, float z) => x < 4f ? 41.5f - x * 0.4f : x < 8f ? 39.9f : Mathf.Min(46f, 39.9f + (x - 8f) * 0.8f);
        Assert.Null(RoadStairRuns.Turn(new Vector2(0f, 0f), new Vector2(20f, 0f), Ground));
        float Within(float x, float z) => x < 4f ? 41.5f - x * 1.2f : x < 8f ? 36.5f : Mathf.Min(46f, 36.5f + (x - 8f) * 1.2f);
        Assert.Null(RoadStairRuns.Turn(new Vector2(0f, 0f), new Vector2(20f, 0f), Within));
        float Deep(float x, float z) => x < 4f ? 41.5f - x * 1.75f : x < 8f ? 34.5f : Mathf.Min(46f, 34.5f + (x - 8f) * 1.2f);
        Assert.NotNull(RoadStairRuns.Turn(new Vector2(0f, 0f), new Vector2(20f, 0f), Deep));
    }

    /// <summary>A sharp ridge (x = 0, 24 m over the flats, faces of 1) whose west side is rock (the stone kit) and whose east side
    /// is the Mistlands (black marble), the east face coming down in two steps with a shallow, long run between them.</summary>
    private sealed class MixedKitRidgeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            if (wx <= 0f) return 40f + Mathf.Clamp(14f + wx, 0f, 14f);
            if (wx <= 8f) return 54f - wx;
            if (wx <= 16f) return 46f - 0.35f * (wx - 8f);
            return 43.2f - Mathf.Min(wx - 16f, 11.2f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx < 0f ? Heightmap.Biome.Mountain : Heightmap.Biome.Mistlands;
        public override int GetSeed() => 77;
    }

    /// <summary>Two stretches that merge over a ridge: the east face's two stretches are laid as one, and the first staircase (west,
    /// stone alone) and the merged one share ONE kit over the crest (RoadStairRuns.JoinedKitRelay: the combined corridor leans black
    /// marble), so the crest's 2x2 carried on from the first's top is that kit's floor too (RoadStairRuns.DownFromCrest).</summary>
    [Fact]
    public void ACrestFloorOverAMergedRidgeTakesTheOneKitBothStaircasesShare()
    {
        var world = new MixedKitRidgeWorld();
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (float x = -48f; x <= 48.01f; x += 8f) path.Add(new Vector2(x, 0f));
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(world.GetHeight(path[i].x, 0f) - world.GetHeight(path[i - 1].x, 0f)) / 8f > 0.5f) steps.Add((path[i - 1], path[i]));
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current, out RoadStairRuns.LayRefusal refused);
        string laid = spans == null ? $"not laid ({refused.Why} at {refused.Stretch} idx {refused.StretchIndex}, reason: {refused.Plan?.Reason})" : string.Join(" | ", spans.Select(s => FormattableString.Invariant(
            $"{s.FromIndex}..{s.ToIndex} {s.Kit.Name} {s.FromHeight:F2}->{s.ToHeight:F2}")));
        Assert.True(spans != null && spans.Count == 2, laid);
        // The east face's two stretches merged into one staircase; both staircases are in the kit their combined corridor guesses.
        Assert.Equal(StairKit.BlackMarble, spans![0].Kit);
        Assert.Equal(StairKit.BlackMarble, spans[1].Kit);
        Assert.True(spans[1].ToIndex - spans[1].FromIndex > 3, laid);
        var floors = spans[0].Plan.Pieces.Where(p => p.Kind == StairPieceKind.Landing).ToList();
        Assert.Contains(floors, p => Mathf.Abs(p.Position.y + StairKit.BlackMarble.FloorTop - 54f) < 0.05f);
        Assert.All(floors, p => Assert.Equal(StairKit.BlackMarble.Floor, p.Prefab));
    }

    /// <summary>At (3762.7, 47.2, 5897.4): a steep Mistlands slope descending from 60 m down into a shallow
    /// 2 m Black Forest gully (y = 38 at x = 0) and climbing 2 m back up to a 40 m Black Forest road at x = -8.</summary>
    private sealed class ShallowGullyBiomeBorderWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            // East (x > 0): Mistlands slope climbing from 38 at x=0 to 60 at x=32, flat at 60 beyond.
            if (wx >= 0f) return Mathf.Min(60f, 38f + wx * (22f / 32f));
            // West (x < 0): tiny 2 m gully climbing from 38 at x=0 back up to 40 at x=-8, flat at 40 beyond.
            if (wx >= -8f) return 38f + (-wx) * (2f / 8f);
            return 40f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx > 2f ? Heightmap.Biome.Mistlands : Heightmap.Biome.BlackForest;
        public override int GetSeed() => 78;
    }

    /// <summary>A Mistlands descent dipping 2 m into a shallow Black Forest gully and climbing 2 stairs
    /// back up to the road merges into ONE monotonic Black Marble staircase directly to the 40 m road in both travel
    /// directions — no bottom-gully dip, no hairpin, and no mixed BlackMarble/Stone kit.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShallowGullyAtBiomeBorderMergesIntoSingleUnifiedKitStaircase(bool reverse)
    {
        var world = new ShallowGullyBiomeBorderWorld();
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (float x = 48f; x >= -24.01f; x -= 8f) path.Add(new Vector2(x, 0f));
        if (reverse) path.Reverse();
        // Mark the descent (x=32..0) and the 1-cell gully exit (x=0..-8) as stair steps.
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
        {
            float a = path[i - 1].x, b = path[i].x;
            if (Mathf.Min(a, b) >= -8.01f && Mathf.Max(a, b) <= 32.01f)
                steps.Add((path[i - 1], path[i]));
        }
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        Assert.NotNull(spans);
        Assert.Single(spans!);
        Assert.Equal(StairKit.BlackMarble, spans![0].Kit);
        // Never dives down to the 38 m gully floor: every walked piece stands at or above the 39.5 m road-level approach.
        Assert.All(spans[0].Plan.Pieces.Where(p => p.Walked), p => Assert.True(p.Position.y >= 39f, $"piece dove into gully at y = {p.Position.y}"));
    }

    /// <summary>A deep valley (> WalkwayCap = 5 m) straddling a Mistlands/BlackForest biome border: the Mistlands descent
    /// drops 16 m over 32 m (56 -> 40) and the Black Forest ascent climbs 8 m over 16 m (40 -> 48), so the two staircases
    /// physically join at a shared valley floor with Mistlands carrying over 60% of their combined length.</summary>
    private sealed class DeepValleyBiomeBorderWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            if (wx >= 0f) return Mathf.Min(56f, 40f + wx * 0.5f);
            return Mathf.Min(48f, 40f + (-wx) * 0.5f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx > 2f ? Heightmap.Biome.Mistlands : Heightmap.Biome.BlackForest;
        public override int GetSeed() => 79;
    }

    /// <summary>When two staircases genuinely meet on a shared floor at the bottom of a deep valley across
    /// a Mistlands/BlackForest biome border, both joined staircases keep the SAME unified kit in both travel directions.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeepValleyJoinedStaircasesAcrossBiomeBorderKeepSameKit(bool reverse)
    {
        var world = new DeepValleyBiomeBorderWorld();
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (float x = 48f; x >= -32.01f; x -= 8f) path.Add(new Vector2(x, 0f));
        if (reverse) path.Reverse();
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(world.GetHeight(path[i].x, 0f) - world.GetHeight(path[i - 1].x, 0f)) / 8f > 0.4f)
                steps.Add((path[i - 1], path[i]));
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current);
        Assert.NotNull(spans);
        Assert.True(spans!.Count == 2, $"expected 2 deep-valley spans, got {spans.Count}");
        Assert.Equal(spans[0].Kit, spans[1].Kit);
        Assert.Equal(StairKit.BlackMarble, spans[0].Kit);
    }

    /// <summary>A ridge over a biome border (at (-8972.7, 2620.8)): a sharp crest, faces of 0.8
    /// rising 16.3 m, the west side Mountain (the stone kit) and the east the Mistlands (black marble), the border on the crest.</summary>
    private sealed class CrestAtBiomeBorderWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Mathf.Clamp(16.3f - Mathf.Abs(wx) * 0.8f, 0f, 16.3f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx < 0f ? Heightmap.Biome.Mountain : Heightmap.Biome.Mistlands;
        public override int GetSeed() => 80;
    }

    /// <summary>Two staircases joined directly over a crest, one in each biome (up the Mountain face and down the Mistlands
    /// face, or the other way round), are one kit in both travel directions: not a stone flight met by a black marble one at the
    /// crest landing (StairKit.ForLine over their combined corridor, the same owner as a valley's pair).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoStaircasesJoinedOverACrestAcrossABiomeBorderShareOneKit(bool reverse)
    {
        var world = new CrestAtBiomeBorderWorld();
        _scope.WithWorld(world);
        RoadNetworkGenerator.Reset();
        var path = new List<Vector2>();
        for (float x = -48f; x <= 48.01f; x += 8f) path.Add(new Vector2(x, 0f));
        if (reverse) path.Reverse();
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 1; i < path.Count; i++)
            if (Mathf.Abs(world.GetHeight(path[i].x, 0f) - world.GetHeight(path[i - 1].x, 0f)) / 8f > 0.5f) steps.Add((path[i - 1], path[i]));
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current, out RoadStairRuns.LayRefusal refused);
        string laid = spans == null ? $"not laid ({refused.Why} at {refused.Stretch} idx {refused.StretchIndex}, reason: {refused.Plan?.Reason})" : string.Join(" | ", spans.Select(s => $"{s.FromIndex}..{s.ToIndex} {s.Kit.Name}"));
        Assert.True(spans != null && spans.Count == 2, laid);
        Assert.True(Vector2.Distance(spans![0].ToPoint, spans[1].FromPoint) < 0.05f, laid);
        Assert.Equal(spans[0].Kit, spans[1].Kit);
        Assert.Equal(StairKit.BlackMarble, spans[0].Kit);
    }
}
