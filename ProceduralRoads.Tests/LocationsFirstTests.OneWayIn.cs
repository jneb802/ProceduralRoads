using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

public partial class LocationsFirstTests
{
    /// <summary>The level ground falling away east of the cave's landing, 1 in 5 from x 12 to x 72, level again beyond.</summary>
    private sealed class SlopeBelowTheLanding : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f ? 0f : wx <= 12f ? 50f : wx <= 72f ? 50f - (wx - 12f) * 0.2f : 38f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>The road from the east to the cave on the slope, generated afresh: whether built, and its arrival (its points
    /// within the reach of a way onto a placed landing, and its walking surface there), nearest the location last.</summary>
    private (bool built, List<Vector3> arrival) RoadFromTheEast(SlopeBelowTheLanding slope, StairRun? approach, List<Vector2>? approachRoad, bool fromTheLocation)
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        PlacedLocations.Reset();
        // The cave's footprint, which the reset cleared: an approach's location is the footprint its top stands in (LocationOf).
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), Footprint) });
        PlacedLocation cave = Cave();
        Func<float, float, float> ground = PlacedLocationGround.Sampler(cave.Record.Ground((x, z) => slope.GetHeight(x, z)), cave.Record.X0, cave.Record.Z0, cave.Record.W, cave.Record.H);
        PlacedLocations.Ready(new PlacedLocation { Record = cave.Record, Ground = ground, Shape = PlacedLocationShape.Of(cave.Centre, 90f, CaveFloor[0], 0f, null, ground, false, cave.Record.Root) });
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        SetPathfinder(new RoadPathfinder(slope, RoadRules.Ambient) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
        if (approachRoad != null)
            RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(approachRoad, approachRoad.ConvertAll(p => slope.GetHeight(p.x, p.y)),
                approachRoad.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, Vector2.Distance(approachRoad[0], approachRoad[approachRoad.Count - 1]), false));
        // Laid as an earlier road laid it (the network may keep a trimmed copy of it: told by its pieces below).
        if (approach != null) { StairStructures.Add(approach); StairStructures.MarkStanding(approach); }
        bool built = fromTheLocation
            ? RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 0f), 10f, new Vector2(150f, 0f), 0f, 4f, TestRecord.Current, "from the cave")
            : RoadNetworkGenerator.GenerateRoad(new Vector2(150f, 0f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave");
        var arrival = RoadSpatialGrid.GetRoadPointsNearPosition(Vector3.zero, RoadNetworkGenerator.PlacedLocationReach)
            .Where(q => q.IsRoad && q.p.magnitude <= RoadNetworkGenerator.PlacedLocationReach && (approachRoad == null || !approachRoad.Exists(a => Vector2.Distance(a, q.p) < 1.5f)))
            .Select(q => new Vector3(q.p.x, q.h, q.p.y))
            .Concat(StairStructures.Runs.Where(r => approach == null || !r.Pieces.Exists(p => approach.Pieces.Exists(q => Vector3.Distance(q.Position, p.Position) < 0.1f))).SelectMany(r => r.Pieces)
                .Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor)
                .Select(p => new Vector3(p.Position.x, RoadStairRuns.Surface(p), p.Position.z)))
            .OrderByDescending(p => new Vector2(p.x, p.z).magnitude).ToList();
        return (built, arrival);
    }

    /// <summary>A location has one way in up a face: a road whose way onto a placed location's landing would climb beside the approach
    /// another road laid up that face (the corridor rule, RoadStairRuns.ArrivalBesideAnApproach) is a duplicate of that way in
    /// (RoadNetworkGenerator.ReEndOnAWayIn), dropped: it is not built and nothing replaces it. The Location is already reached, so
    /// nothing is lost. The approach here is laid 8 m beside the way the road comes in on its own, at its heights, up the
    /// same slope, its own road leaving its foot to the north, levelled as generation stores a road; or 15 m to its side, past
    /// the corridor's reach (a layout refused in the corridor laid just outside it is beside the first all the same). The
    /// approach stands as generation leaves a laid one (StairStructures.MarkStanding): no road is searched through it, nor
    /// snapped onto it. Two ways in going opposite ways are allowed: the same approach on the far side of the location,
    /// climbing to it the other way, leaves the road its own way in.</summary>
    /// <remarks>Either way along: the road set off from the location (the planner builds a location's road from a location already
    /// reached) or arriving at it. Neither way is it ended at the approach's foot instead.</remarks>
    [Theory]
    [InlineData(false, 8f, false)]
    [InlineData(true, 8f, false)]
    [InlineData(true, 15f, false)]
    [InlineData(true, 8f, true)]
    [InlineData(false, 8f, true)]
    public void ASecondRoadUpTheFaceAnApproachClimbsIsDropped(bool fromTheLocation, float across, bool farSide)
    {
        var slope = new SlopeBelowTheLanding();
        _scope.WithWorld(slope);
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);

        var (alone, own) = RoadFromTheEast(slope, null, null, fromTheLocation);
        Assert.True(alone, "on its own: " + RoadSpatialGrid.LastRefusal);
        Assert.True(own.Count >= 8, $"on its own it comes in on {own.Count} points");
        float rise = own.Max(p => p.y) - own.Min(p => p.y);
        Assert.True(rise >= 2f, $"on its own its arrival climbs {rise:F1} m");

        // The approach: a stair every 2 m along the road's own arrival, 8 m to its side, at its heights.
        var plan = new StairPlan { Kit = "stone", Reached = true };
        Vector2 last = new Vector2(float.MaxValue, 0f);
        foreach (Vector3 p in own)
        {
            var at = farSide ? new Vector2(-p.x, -p.z - across) : new Vector2(p.x, p.z + across); // the far side: through the location, 180 degrees round (a mirror leaves it 87 degrees off the road's diagonal arrival, under LocationWaysIn.SameSideAngle)
            if (Vector2.Distance(at, last) < StairLayout.PieceRun) continue;
            last = at;
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(at.x, p.y - StairLayout.PieceRise / 2f, at.y) });
        }
        StairPiece footPiece = plan.Pieces.OrderBy(p => p.Position.y).First(), topPiece = plan.Pieces.OrderBy(p => p.Position.y).Last();
        Vector2 foot = new(footPiece.Position.x, footPiece.Position.z), top = new(topPiece.Position.x, topPiece.Position.z);
        plan.End = topPiece.Position;
        var approach = StairRun.FromPlan(foot, top, RoadStairRuns.Width, plan, StairKit.Stone);
        approach.KeepsLocationRocks = true;
        var itsRoad = new List<Vector2>();
        for (float d = 0f; d <= 40f; d += 1f) itsRoad.Add(foot + new Vector2(0f, d));

        var (built, arrival) = RoadFromTheEast(slope, approach, itsRoad, fromTheLocation);

        if (farSide)
        {
            Assert.True(built, "beside the approach: " + RoadSpatialGrid.LastRefusal);
            // Its own way in, as on its own: up the slope onto the landing, nowhere near the other approach's foot.
            Assert.Contains(arrival, p => p.x > 0f && p.x < 20f);
            Assert.DoesNotContain(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(foot.x, 0f, foot.y), 6f), q => q.IsRoad && Vector2.Distance(q.p, foot) <= 3f
                && !itsRoad.Exists(a => Vector2.Distance(a, q.p) < 1.5f));
            return;
        }
        // On this side, either way along, a duplicate of the approach's way in: dropped, nothing of it built, nothing in its place
        // (it is not searched again to end at the approach's foot).
        Assert.False(built, "a second road up the face the approach climbs was built");
        Assert.Equal(RoadNetworkGenerator.BesideItsApproachRefusal, RoadSpatialGrid.LastRefusal);
        Assert.DoesNotContain(RoadSpatialGrid.SnapshotAllRoadPoints(), q => q.IsRoad && !itsRoad.Exists(a => Vector2.Distance(a, q.p) < 0.5f));
        Assert.Single(LocationWaysIn.There(new Vector2(0f, 0f)));
    }

    /// <summary>A road arriving at a location as road is a way into it too (LocationWaysIn.Record). A second road on the same side as
    /// the serving road or staircase is a duplicate and is dropped; a far-side road keeps its own way in, unless it would join
    /// the same serving road straight away. A second
    /// road from the same side, up the same slope, is dropped: not built, nothing in its place, one way in. One from the far
    /// side keeps its own way in.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondRoadUpTheSameFaceIsDropped(bool farSide)
    {
        var slope = new SlopeBelowTheLanding();
        _scope.WithWorld(slope);
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        RoadFromTheEast(slope, null, null, fromTheLocation: true);
        var first = LocationWaysIn.There(new Vector2(0f, 0f));
        Assert.True(first.Count == 1, $"{first.Count} ways in after the first road");
        int firstRoad = RoadSpatialGrid.SnapshotAllRoadPoints().Count(q => q.IsRoad);

        Vector2 from = farSide ? new Vector2(-150f, 30f) : new Vector2(150f, -40f);
        bool built = RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 0f), 10f, from, 0f, 4f, TestRecord.Current, "from the cave again");

        var ways = LocationWaysIn.There(new Vector2(0f, 0f));
        foreach (LocationWaysIn.Way w in ways)
            if (w != first[0]) Assert.False(LocationWaysIn.SameWay(w, first[0]), $"a second way in as the first arrives: {w.Outer}->{w.Inner}");
        if (farSide)
        {
            Assert.True(built, "the far side's road: " + RoadSpatialGrid.LastRefusal);
            Assert.True(ways.Count == 2, $"{ways.Count} ways in: the far side's is its own");
            return;
        }
        Assert.False(built, "the same side's second road was built");
        Assert.Equal(RoadNetworkGenerator.BesideItsApproachRefusal, RoadSpatialGrid.LastRefusal);
        Assert.True(ways.Count == 1, $"{ways.Count} ways in");
        Assert.Equal(firstRoad, RoadSpatialGrid.SnapshotAllRoadPoints().Count(q => q.IsRoad));
    }

    /// <summary>The refusal order: a road whose other end arrives at its location the way a way in there already does is a
    /// duplicate (ReEndOnAWayIn), and that is found before its way onto a placed location's landing at this end is planned
    /// (PlanLocationEnds), so no approach is searched for a road the one list drops anyway; the one list says the duplicate
    /// first, before "no way onto a placed location's landing" and the meeting (LocationEndRefusal). Either way along: the placed location at the road's start (its other end's way in settled) or its end
    /// (the start's settled before).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEndThatDuplicatesAWayInIsRefusedBeforeTheOtherEndsApproach(bool placedAtStart)
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        PlacedLocations.Reset();
        LocationWaysIn.Reset();
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        PlacedLocation cave = Cave();
        Vector2 other = new(150f, 0f);
        // A way into the other location already, a road arriving from the west 6 m north of where this one will.
        var theirs = new List<Vector2>();
        for (float x = 95f; x <= 145f; x += 2f) theirs.Add(new Vector2(x, 6f));
        LocationWaysIn.Record(other, LocationWaysIn.Of(theirs, theirs.ConvertAll(p => _world.GetHeight(p.x, p.y)), other)!);
        // This road: from the cave's ring east to the other location's, level, arriving the same way.
        var path = new List<Vector2>();
        for (float x = 12f; x <= 145f; x += 2f) path.Add(new Vector2(x, 0f));
        if (!placedAtStart) path.Reverse();
        var heights = path.ConvertAll(p => _world.GetHeight(p.x, p.y));
        var road = new RoadNetworkGenerator.PlannedRoad
        {
            StartCenter = placedAtStart ? cave.Centre : other, EndCenter = placedAtStart ? other : cave.Centre, Path = path,
            Plans = new List<RoadSpatialGrid.PlannedPath> { new(path, heights, path.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, Vector2.Distance(path[0], path[path.Count - 1]), false) },
            Ends = new RoadNetworkGenerator.LocationEndContext(placedAtStart ? 10f : 5f, placedAtStart ? 5f : 10f, true, true,
                placedAtStart ? cave : null, placedAtStart ? null : cave, 4f, 0f, 0f),
        };

        RoadNetworkGenerator.PlanLocationEnds(road, "to the other location", tally: false, landOnFlight: false, rules);

        // The cave's way onto its landing was never planned: no entry, and no reason it failed.
        Assert.Empty(road.Entries);
        Assert.Null(road.Ends.NoEntry[0]);
        Assert.Null(road.Ends.NoEntry[1]);
        var refused = RoadNetworkGenerator.RoadRefusal(road, out _, rules);
        Assert.NotNull(refused);
        Assert.Equal(RoadNetworkGenerator.BesideItsApproachRefusal, refused!.Reason);
        Assert.True(refused.ReEnd is (Vector2 at, _) && at == other, $"the duplicate's location: {refused.ReEnd}");
    }

    /// <summary>The same side's second road, its other end a Location not reached (a planner road from a served Location X to an
    /// unreached Y; the case above ends at a junction, which counts as reached). On the same side as on the far side, only the duplicate
    /// part is dropped. Its stretch at the cave, beside the first road's way in,
    /// is not built and no second way in is added; the road to Y is still built, from the first road (never dropped whole, Y
    /// left unconnected).</summary>
    [Fact]
    public void ASecondRoadUpTheSameFaceToALocationNotReachedIsBuiltFromTheServingRoad()
    {
        var slope = new SlopeBelowTheLanding();
        _scope.WithWorld(slope);
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        RoadFromTheEast(slope, null, null, fromTheLocation: true);
        var first = LocationWaysIn.There(new Vector2(0f, 0f));
        Assert.True(first.Count == 1, $"{first.Count} ways in after the first road");
        var firstRoad = RoadSpatialGrid.SnapshotAllRoadPoints().Where(q => q.IsRoad).Select(q => q.p).ToList();

        Vector2 y = new(150f, -40f);
        const float yRadius = 5f;
        Assert.False(RoadNetworkGenerator.EndReached(y, yRadius, TestRecord.Current), "the other end is reached already");
        bool built = RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 0f), 10f, y, yRadius, 4f, TestRecord.Current, "from the cave to a location not reached");

        Assert.True(built, "the road to the location not reached: " + RoadSpatialGrid.LastRefusal);
        Assert.True(RoadNetworkGenerator.EndReached(y, yRadius, TestRecord.Current), "the location is not reached");
        var ways = LocationWaysIn.There(new Vector2(0f, 0f));
        Assert.True(ways.Count == 1, $"{ways.Count} ways in: a second way in at the cave");
        var second = RoadSpatialGrid.SnapshotAllRoadPoints().Where(q => q.IsRoad && !firstRoad.Exists(a => Vector2.Distance(a, q.p) < 0.5f)).Select(q => q.p).ToList();
        // It sets off on the first road: its point nearest the cave is on it, not at the cave's ring beside it.
        Vector2 nearest = second.OrderBy(p => p.magnitude).First();
        float off = firstRoad.Min(a => Vector2.Distance(a, nearest));
        Assert.True(off <= rules.RoadSnap, $"its nearest point to the cave, {nearest} ({nearest.magnitude:F1} m), is {off:F1} m off the first road");
    }
}
