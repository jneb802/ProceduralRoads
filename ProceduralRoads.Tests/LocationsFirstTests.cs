using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// Locations placed before their roads ("locations first"): the
/// load-time generation waits for them, and a road to one goes onto its real landing.
/// </summary>
public partial class LocationsFirstTests : LocationsFirstTestBase
{
    /// <summary>A road ending 58 m from a placed location's landing is still carried on onto it (a ring point
    /// at the side of a Dvergr entrance is 41 m out, its landing 24 m in), by the one reach every way onto a landing reads (the
    /// request's own, RoadNetworkGenerator.PlacedLocationReach); one ending past that reach is too far.</summary>
    [Fact]
    public void AWayOntoAPlacedLocationsLandingReachesTheOneReach()
    {
        PlacedLocation cave = Cave();
        PlacedLocations.Ready(cave);
        RoadSpatialGrid.PlannedPath? From(float away, out string why)
        {
            Vector2 end = cave.Shape.Landing + new Vector2(0f, away);
            var request = new LocationApproachRequest
            {
                RoadEnd = end, RoadHeight = 50f, Arriving = 180f, Centre = cave.Centre,
                RoadTail = new List<Vector2> { end + new Vector2(0f, 20f), end },
            };
            Assert.Equal(RoadNetworkGenerator.PlacedLocationReach, request.Reach);
            return RoadLocationEntry.Plan(request, cave.Shape, 4f, cave.Ground, out why, TestRecord.Current);
        }

        Assert.True(From(58f, out string placed) != null, placed);
        Assert.True(From(RoadNetworkGenerator.PlacedLocationReach + 16f, out string far) == null && far.Contains("too far"), far);
    }

    /// <summary>A road to a placed location goes onto its landing as part of the road, and nothing is left to lay
    /// later (no 'give up at outskirts' approach that leaves the zone load to finish it off).</summary>
    [Fact]
    public void ARoadToAPlacedLocationGoesOntoItsLanding()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        PlacedLocations.Reset();
        PlacedLocation cave = Cave();
        PlacedLocations.Ready(cave);
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        SetPathfinder(new RoadPathfinder(_world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave"));

        var walked = RoadSpatialGrid.GetRoadPointsNearPosition(Vector3.zero, 60f).Where(p => p.IsRoad).Select(p => p.p)
            .Concat(StairStructures.Runs.SelectMany(r => r.Pieces).Select(p => new Vector2(p.Position.x, p.Position.z))).ToList();
        float toLanding = walked.Min(p => Vector2.Distance(p, cave.Shape.Landing));
        string outcomes = "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none");
        // A road keeps its own reach (half its width and its blend) off the entrance's pit, so it
        // stops a little short of the shape's nominal landing, but inside the location's footprint.
        Assert.True(toLanding <= 6f, $"nearest the landing {cave.Shape.Landing} is {toLanding:F1} m off; {outcomes}");
        Assert.Contains(walked, p => p.magnitude < Footprint);
        // Reached because it was carried on onto the landing, wherever on it that ended.
        Assert.True(PlacedLocations.Landed(cave.Centre));
        Assert.True(RoadNetworkGenerator.Reached(Vector3.zero, 10f, TestRecord.Current));
    }

    /// <summary>A regeneration forgets which locations the old network landed on (its roads are gone), not the
    /// locations placed: they are the world's.</summary>
    [Fact]
    public void ARegenerationForgetsWhichLocationsTheOldNetworkLandedOn()
    {
        PlacedLocation cave = Cave();
        PlacedLocations.Remember(cave.Record);
        PlacedLocations.MarkLanded(cave.Centre);
        RoadNetworkGenerator.Reset();
        Assert.False(PlacedLocations.Landed(cave.Centre));
        Assert.True(PlacedLocations.TryGet(cave.Centre, out _));
    }

    /// <summary>A road carried on onto a level landing further out than the shape's own landing point reaches
    /// the location: the staircases onto a frost cave's ledge and a Dvergr entrance's landing (5440,4800) ended 9.3 m
    /// and 9.0 m from it and were counted unreached.</summary>
    [Fact]
    public void ARoadCarriedOntoALevelLandingFurtherOutReachesTheLocation()
    {
        PlacedLocation cave = Cave();
        Vector2 point = cave.Shape.Landing;
        // Uneven ground round the shape's landing point: the level landing is further out.
        Func<float, float, float> rippled = (x, z) =>
        {
            float h = cave.Ground(x, z);
            float d = Vector2.Distance(new Vector2(x, z), point);
            return d < 10f && d > 1.5f ? h + 0.6f * Mathf.Sin(x * 1.7f) * Mathf.Sin(z * 1.7f) : h;
        };
        var shape = PlacedLocationShape.Of(cave.Centre, 90f, CaveFloor[0], 0f, null, rippled, false, cave.Record.Root);
        PlacedLocations.Ready(new PlacedLocation { Record = cave.Record, Ground = rippled, Shape = shape });
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        SetPathfinder(new RoadPathfinder(_world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave"));

        var landings = shape.Landings(rippled, 4f);
        Vector2 nearest = RoadSpatialGrid.GetRoadPointsNearPosition(Vector3.zero, 60f).Where(p => p.IsRoad).OrderBy(p => Vector2.Distance(p.p, point)).First().p;
        string outcomes = "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none");
        Assert.True(Vector2.Distance(nearest, point) > RoadNetworkGenerator.LandingReach,
            $"the road came {Vector2.Distance(nearest, point):F1} m from {point}; landings {string.Join(" ", landings.Select(l => l.at))}; {outcomes}");
        Assert.True(RoadNetworkGenerator.Reached(Vector3.zero, 10f, TestRecord.Current), outcomes);
    }

    /// <summary>Where nothing gets from the ring onto a placed location's landing, the road is refused, not left at
    /// the outskirts: the planner tries its other candidates.</summary>
    [Fact]
    public void ARoadThatCannotGetOntoAPlacedLocationsLandingIsRefused()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        PlacedLocations.Reset();
        PlacedLocation cave = Cave();
        // The placed ground a sheer wall 40 m high everywhere but the ring the road ends on.
        Func<float, float, float> wall = (x, z) => new Vector2(x, z).magnitude < 22f ? 90f : 50f;
        PlacedLocations.Ready(new PlacedLocation { Record = cave.Record, Ground = wall, Shape = PlacedLocationShape.Of(cave.Centre, 90f, CaveFloor[0], 0f, null, wall, false, 90f) });
        // Its footprint, as every placed Location has: the levelled ground before roads reads its ground there.
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(cave.Centre, Footprint) });
        RoadStairRuns.ForgetGround();
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        // Each staircase tried onto the landing fails within a small search budget (RoadRules.EntryTotalExpansions, EntryStall, read
        // from the record the road is searched with), as in AFailedStaircaseOntoAPlacedLocationsLandingIsNotLaidOutAgain: what is
        // asserted is what GenerateRoad does with no way onto the landing, not how long each attempt searched before it failed.
        SetPathfinder(new RoadPathfinder(_world, RoadRules.Plain with { EntryTotalExpansions = 1000, EntryStall = 500 })
            { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        bool built = RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave");

        Assert.False(built);
        Assert.Equal("no way onto a placed location's landing", RoadSpatialGrid.LastRefusal);
        Assert.Empty(RoadSpatialGrid.GetRoadPointsNearPosition(Vector3.zero, 60f));
    }

    /// <summary>Where the landing's side cannot be reached from beyond the ring, the road still comes in as
    /// near that side as it can, further round the ring, not wherever a search to the location arrives (three Dvergr
    /// entrances on one test world found no route to their landing's side, and one then came in on
    /// the far side, too far from its landing).</summary>
    [Fact]
    public void ARoadThatCannotReachAPlacedLocationsLandingSideComesInFurtherRoundTheRing()
    {
        var sea = new SeaOnTheLandingsSide();
        _scope.WithWorld(sea);
        PlacedLocation cave = Cave();
        Func<float, float, float> ground = PlacedLocationGround.Sampler(cave.Record.Ground((x, z) => sea.GetHeight(x, z)), cave.Record.X0, cave.Record.Z0, cave.Record.W, cave.Record.H);
        PlacedLocations.Ready(new PlacedLocation { Record = cave.Record, Ground = ground, Shape = PlacedLocationShape.Of(cave.Centre, 90f, CaveFloor[0], 0f, null, ground, false, cave.Record.Root) });
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        SetPathfinder(new RoadPathfinder(sea, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-20f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave"));

        Vector2 nearest = RoadSpatialGrid.GetRoadPointsNearPosition(Vector3.zero, 60f).Where(p => p.IsRoad && p.p.magnitude > Footprint)
            .OrderBy(p => p.p.magnitude).First().p;
        float offLanding = Mathf.Abs(Mathf.Atan2(nearest.y, nearest.x) * Mathf.Rad2Deg);
        string outcomes = "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none");
        Assert.True(offLanding <= 60f, $"the road's nearest point outside the cave is {nearest}, {offLanding:F0} deg round from its landing's side; {outcomes}");
    }

    /// <summary>A staircase onto a placed location's landing that could not be laid is not laid out again from
    /// the same start, and a location gets no more than EntryStairsPerLocation of them: the slowest islands took
    /// 570 and 537 s, most of it laying the same failing staircases for each road tried to a location. The road tries
    /// several starts onto the cave's landing: held to one, it lays one; let lay them all, it lays the rest; asked
    /// again, none (with the cap left high, so only the failed starts can hold it: at the cap, a road asked again
    /// laid none even when its failed starts were laid out again).</summary>
    [Fact]
    public void AFailedStaircaseOntoAPlacedLocationsLandingIsNotLaidOutAgain()
    {
        RoadRules? config = RoadRules.AmbientForTests;
        try
        {
            // What is counted is the layouts tried, not how long each searched before it failed: a small search budget
            // (RoadRules.EntryTotalExpansions, EntryStall, read from the record the road is searched with) fails the same six
            // starts sooner, each in a fraction of the 2.5 s it took at the generation's.
            PlacedLocation cave = Cave();
            Func<float, float, float> wall = (x, z) => new Vector2(x, z).magnitude < 22f ? 90f : 50f;
            PlacedLocations.Ready(new PlacedLocation { Record = cave.Record, Ground = wall, Shape = PlacedLocationShape.Of(cave.Centre, 90f, CaveFloor[0], 0f, null, wall, false, 90f) });
            LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
            SetPathfinder(new RoadPathfinder(_world, RoadRules.Plain with { EntryTotalExpansions = 1000, EntryStall = 500 })
                { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
            RoadNetworkGenerator.EntryStairLayouts = 0;

            Assert.False(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current with { EntryStairsPerLocation = 1 }, "to the cave"));
            Assert.Equal(1, RoadNetworkGenerator.EntryStairLayouts);

            RoadRules unlimited = TestRecord.Current with { EntryStairsPerLocation = int.MaxValue };
            Assert.False(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, unlimited, "to the cave, every start"));
            int all = RoadNetworkGenerator.EntryStairLayouts;
            Assert.True(all > 1, $"{all} staircase(s) laid: the road tried one start, so the cap held nothing back");
            Assert.False(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, unlimited, "to the cave again"));
            Assert.Equal(all, RoadNetworkGenerator.EntryStairLayouts);
        }
        finally { RoadRules.AmbientForTests = config; }
    }

    /// <summary>The level ground with the cave on an islet: deep sea from 30 to 80 m out all round.</summary>
    private sealed class Islet : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            float r = new Vector2(wx, wy).magnitude;
            return Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f || (r > 30f && r < 80f) ? 0f : 50f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>A road from the north to a location facing east comes in on the east, its landing's side.</summary>
    [Fact]
    public void ARoadToAPlacedLocationComesInOnItsLandingsSide()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        PlacedLocations.Reset();
        PlacedLocations.Ready(Cave());
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        SetPathfinder(new RoadPathfinder(_world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave"));

        Vector2 nearest = RoadSpatialGrid.GetRoadPointsNearPosition(Vector3.zero, 60f).Where(p => p.IsRoad)
            .OrderBy(p => p.p.magnitude).First().p;
        Assert.True(nearest.x > Mathf.Abs(nearest.y), $"the road's nearest point to the cave is {nearest}");
    }
}
