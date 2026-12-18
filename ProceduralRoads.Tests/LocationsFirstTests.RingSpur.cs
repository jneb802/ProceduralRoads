using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A second road at a placed Location the network already serves, kept at its ring (no way onto its landing laid) and meeting the
/// road already serving it straight away (within its stub's reach, RoadNetworkGenerator.DropStubs). As at a Mistlands guard
/// tower (5886.3, -6020.8) served by a road onto its landing from the east: a road from it to a cave sets off from its
/// north-west ring, (5874.8, -5994.6), and meets that road again 60 m out, (5816, -5975), past the serving road's last 40 m:
/// a spur from the tower's ring to its own road. The stretch from that Location's ring to the road already serving it is
/// dropped, and only that duplicate part.
/// </summary>
public partial class LocationsFirstTests
{
    /// <summary>The tower at the origin on the level Mistlands ground, its levelled flat 8 m round its centre.</summary>
    private PlacedLocation RingTower()
    {
        var flat = new LevelOp(0f, 0f, 0f, 8f, false, 12f, 3f);
        var record = new PlacedLocationRecord
        {
            Prefab = "Mistlands_GuardTower1_ruined_new", Centre = new Vector2(0f, 0f), Yaw = 0f, Root = 50f, RockRadius = 0f,
            Ops = new List<LevelOp> { flat }, X0 = -60, Z0 = -60, W = 121, H = 121,
        };
        Func<float, float, float> ground = PlacedLocationGround.Sampler(record.Ground((x, z) => _world.GetHeight(x, z)), record.X0, record.Z0, record.W, record.H);
        return new PlacedLocation { Record = record, Ground = ground, Shape = PlacedLocationShape.Of(record.Centre, 0f, flat, 0f, null, ground, false, record.Root) };
    }

    /// <summary>A line through <paramref name="corners"/>, a point every 2 m.</summary>
    private static List<Vector2> Through(params Vector2[] corners)
    {
        var points = new List<Vector2> { corners[0] };
        for (int c = 1; c < corners.Length; c++)
        {
            int n = Mathf.Max(1, Mathf.RoundToInt(Vector2.Distance(corners[c - 1], corners[c]) / 2f));
            for (int i = 1; i <= n; i++) points.Add(Vector2.Lerp(corners[c - 1], corners[c], i / (float)n));
        }
        return points;
    }

    private RoadSpatialGrid.PlannedPath Laid(List<Vector2> points) =>
        new(points, points.ConvertAll(p => _world.GetHeight(p.x, p.y)), points.ConvertAll(_ => default(RoadPointDebugInfo)), 4f,
            points.Zip(points.Skip(1), Vector2.Distance).Sum(), false);

    /// <summary>The road serving the tower: from the north down its west side (x = -60), round its south and up its east side onto
    /// its east ring at (12, 0), recorded as its way in as generation records a road it stores (its last 40 m, x 12 to 40 and up
    /// to (40, -12), arriving heading west), the tower landed; or (not <paramref name="landed"/>) only the road down its west side,
    /// passing 60 m off: the tower not reached.</summary>
    private void TowerServedFromTheEast(PlacedLocation tower, bool landed)
    {
        if (!landed)
        {
            RoadSpatialGrid.Commit(Laid(Through(new Vector2(-60f, 120f), new Vector2(-60f, -40f))));
            return;
        }
        var points = Through(new Vector2(-60f, 120f), new Vector2(-60f, -40f), new Vector2(40f, -40f), new Vector2(40f, 0f), new Vector2(12f, 0f));
        RoadSpatialGrid.PlannedPath road = Laid(points);
        RoadSpatialGrid.Commit(road);
        LocationWaysIn.Record(tower.Centre, LocationWaysIn.Of(road.Points, road.Heights, tower.Centre, locationEndIsLast: true)!);
        PlacedLocations.MarkLanded(tower.Centre);
    }

    /// <summary>The second road as planned with its stub: from the tower's north-west ring (-8, 12), kept there (no way onto its
    /// landing), west onto the serving road at (-60, 30), 56 m along it, where it ends (a junction, reached).</summary>
    private RoadNetworkGenerator.PlannedRoad SpurFromTheRing(PlacedLocation tower)
    {
        var path = new List<Vector2> { new(-8f, 12f), new(-14f, 16f), new(-20f, 20f), new(-30f, 22.5f), new(-40f, 25f), new(-50f, 27.5f), new(-60f, 30f) };
        return new RoadNetworkGenerator.PlannedRoad
        {
            StartCenter = tower.Centre, EndCenter = path[path.Count - 1], Path = path, Plans = new List<RoadSpatialGrid.PlannedPath> { Laid(Through(path.ToArray())) },
            Ends = new RoadNetworkGenerator.LocationEndContext(10f, 0f, true, false, tower, null, 4f, 0f, 0f),
        };
    }

    /// <summary>The guard tower's spur: a road kept at the tower's ring, the tower reached already, meeting the road serving it 56 m
    /// out (past that road's way in, so not joining the way in itself, and from the far side of the way it arrives, so no twin of
    /// it): a duplicate as on the same side, refused for its stretch at the tower and searched again from that junction
    /// (RoadNetworkGenerator.Refusal.ReEnd, read by GenerateRoad through DuplicateWhole). It was built, a spur from the tower's
    /// ring to its own road. Not reached, the tower keeps it: the network's only road to it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARoadKeptAtTheRingOfALocationAlreadyServedThatMeetsItsRoadIsADuplicate(bool reached)
    {
        _world.Biome = Heightmap.Biome.Mistlands;
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        RoadSpatialGrid.Clear();
        LocationWaysIn.Reset();
        PlacedLocation tower = RingTower();
        PlacedLocations.Ready(tower);
        TowerServedFromTheEast(tower, landed: reached);
        Assert.Equal(reached, RoadNetworkGenerator.EndReached(tower.Centre, 10f, TestRecord.Current));
        RoadNetworkGenerator.PlannedRoad spur = SpurFromTheRing(tower);
        var mine = LocationWaysIn.Of(spur.Plans[0].Points, spur.Plans[0].Heights, tower.Centre)!;
        Assert.DoesNotContain(LocationWaysIn.There(tower.Centre), way => LocationWaysIn.SameWay(mine, way));

        RoadNetworkGenerator.Refusal? refused = RoadNetworkGenerator.RoadRefusal(spur, out _, TestRecord.Current);

        if (!reached)
        {
            Assert.True(refused?.ReEnd == null, $"the only road to a tower not reached is a duplicate: {refused?.Reason}");
            return;
        }
        Assert.True(refused?.ReEnd is (Vector2 location, Vector2 junction) && location == tower.Centre && Vector2.Distance(junction, new Vector2(-60f, 30f)) <= RoadBeside.OnRoad,
            $"the spur from the tower's ring onto its own road is not a duplicate: {refused?.Reason ?? "built"} {refused?.ReEnd}");
        Assert.False(refused!.Farther, "meeting its road straight away, the spur is dropped whole where its other end is reached");
    }

    /// <summary>The road serving the tower from the east only: from (120, 0) west onto its east ring at (12, 0), recorded as its way
    /// in, the tower landed.</summary>
    private List<Vector2> TowerServedFromTheEastOnly(PlacedLocation tower, WorldGenerator world)
    {
        List<Vector2> points = Through(new Vector2(120f, 0f), new Vector2(12f, 0f));
        var road = new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(p => world.GetHeight(p.x, p.y)), points.ConvertAll(_ => default(RoadPointDebugInfo)), 4f,
            points.Zip(points.Skip(1), Vector2.Distance).Sum(), false);
        RoadSpatialGrid.Commit(road);
        LocationWaysIn.Record(tower.Centre, LocationWaysIn.Of(road.Points, road.Heights, tower.Centre, locationEndIsLast: true)!);
        PlacedLocations.MarkLanded(tower.Centre);
        return points;
    }

    /// <summary>Mistlands_DvergrTownEntrance1 (-4608, -4992) on the test world: reached by a road onto its north ring, a second
    /// road setting off from its south ring (kept there, no way onto its landing) toward a guard tower would never meet the
    /// first: two ways in, 150 degrees apart, the second a duplicate the 80 m "straight away" reach (DropStubs) does not see. A
    /// second road kept at the ring of a Location already reached is searched again
    /// from the serving road however far from it it sets off (RoadNetworkGenerator.KeptAtItsRingBesideItsRoad, Refusal.Farther:
    /// from the serving road's way in outside the footprint, nearest where it sets off), never dropped whole. Here the tower is
    /// served from the east, the road kept at its west ring heading west: a duplicate, to be searched again from the serving road
    /// just outside the tower's footprint.</summary>
    [Fact]
    public void ARoadKeptAtTheRingOfALocationAlreadyServedFarFromItsRoadIsSearchedAgainFromIt()
    {
        _world.Biome = Heightmap.Biome.Mistlands;
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        RoadSpatialGrid.Clear();
        LocationWaysIn.Reset();
        PlacedLocation tower = RingTower();
        PlacedLocations.Ready(tower);
        TowerServedFromTheEastOnly(tower, _world);
        var path = Through(new Vector2(-10f, 0f), new Vector2(-150f, 0f));
        var west = new RoadNetworkGenerator.PlannedRoad
        {
            StartCenter = tower.Centre, EndCenter = path[path.Count - 1], Path = path, Plans = new List<RoadSpatialGrid.PlannedPath> { Laid(path) },
            Ends = new RoadNetworkGenerator.LocationEndContext(10f, 0f, true, false, tower, null, 4f, 0f, 0f),
        };

        RoadNetworkGenerator.Refusal? refused = RoadNetworkGenerator.RoadRefusal(west, out _, TestRecord.Current);

        Assert.True(refused?.ReEnd is (Vector2 location, Vector2 junction) && location == tower.Centre
                && Mathf.Abs(junction.y) < 0.5f && junction.x > Footprint + RoadLocationProtection.Clearance(4f) - 0.5f && junction.x <= Footprint + RoadLocationProtection.Clearance(4f) + 2.5f,
            $"the road kept at the tower's west ring is not searched again from its serving road outside the footprint: {refused?.Reason ?? "built"} {refused?.ReEnd}");
        Assert.True(refused!.Farther, "a road meeting its serving road farther than straight away is dropped whole");
    }

    /// <summary>The level Mistlands ground, or (<see cref="Causeway"/>) deep sea all round but the mainland west of x -24, the tower's
    /// ground 24 m round its centre, and a causeway 12 m wide east of it, from which the only way west is through the tower.</summary>
    private sealed class TowerCausewayWorld : WorldGenerator
    {
        public bool Causeway;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            if (!Causeway) return 50f;
            return wx < -16f || new Vector2(wx, wy).magnitude < 24f || Mathf.Abs(wy) < 6f && wx > 0f ? 50f : 0f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 77;
    }

    /// <summary>Generated as the planner builds it (GenerateRoad): the same second road, the tower served from the east, from the
    /// tower west to a junction 150 m out. Searched again from the serving road, round the tower's footprint, it is built from
    /// there: no second way in at the tower's ring. Where that search is refused (the causeway: from the serving road the only way
    /// west is through the tower), the road keeps its own way in from the west ring (the duplicate is kept where the roads
    /// cannot be connected), never left unbuilt.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARoadKeptAtTheRingOfALocationAlreadyServedJoinsItsRoadOrKeepsItsOwnWayIn(bool causeway)
    {
        var world = new TowerCausewayWorld { Causeway = causeway };
        _scope.WithWorld(world);
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        RoadSpatialGrid.Clear();
        LocationWaysIn.Reset();
        var flat = new LevelOp(0f, 0f, 0f, 8f, false, 12f, 3f);
        var record = new PlacedLocationRecord
        {
            Prefab = "Mistlands_GuardTower1_ruined_new", Centre = new Vector2(0f, 0f), Yaw = 0f, Root = 56f, RockRadius = 0f,
            Ops = new List<LevelOp> { flat }, X0 = -60, Z0 = -60, W = 121, H = 121,
        };
        Func<float, float, float> ground = PlacedLocationGround.Sampler(record.Ground((x, z) => world.GetHeight(x, z)), record.X0, record.Z0, record.W, record.H);
        // Its landing all its own floor (a built piece over the whole flat): no way onto it, a road kept at its ring.
        var floor = new List<LocationRock> { new LocationRock(record.Centre, 4f, 4f, 0f, record.Root, record.Root + 0.5f, "blackmarble_floor_large", built: true) };
        var tower = new PlacedLocation { Record = record, Ground = ground, Shape = PlacedLocationShape.Of(record.Centre, 0f, flat, 0f, floor, ground, false, record.Root, record.Prefab, bodyKnown: true) };
        PlacedLocations.Ready(tower);
        List<Vector2> serving = TowerServedFromTheEastOnly(tower, world);
        SetPathfinder(new RoadPathfinder(world, rules) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        bool built = RoadNetworkGenerator.GenerateRoad(tower.Centre, 10f, new Vector2(-150f, 0f), 0f, 4f, rules with { EntryStairsPerLocation = 0 }, "from the tower west");

        Assert.True(built, "the second road: " + RoadSpatialGrid.LastRefusal);
        var second = RoadSpatialGrid.SnapshotAllRoadPoints().Where(q => q.IsRoad && !serving.Exists(a => Vector2.Distance(a, q.p) < 0.5f)).Select(q => q.p).ToList();
        Vector2 nearest = second.OrderBy(p => p.magnitude).First();
        if (causeway)
        {
            // Its own way in, from the tower's west ring.
            Assert.True(nearest.x < 0f && nearest.magnitude < Footprint + 8f, $"refused from the serving road it was not built from the tower's ring on its west side: nearest {nearest}");
            return;
        }
        // Set off from the serving road, outside the footprint, never from the ring.
        Assert.True(nearest.magnitude >= Footprint - 1f, $"it still sets off from the tower's ring: nearest {nearest} ({nearest.magnitude:F1} m)");
        float off = serving.Min(a => Vector2.Distance(a, second.OrderBy(p => Vector2.Distance(p, new Vector2(Footprint, 0f))).First()));
        Assert.True(off <= rules.RoadSnap, $"it does not set off on the serving road: {off:F1} m off it");
    }
}
