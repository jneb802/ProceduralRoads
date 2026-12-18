using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Reversed Location-to-network joins (RoadNetworkGenerator.JoinTo, RoadPathfinder.FindPathToNetwork):
/// multi-target search from the Location to any road cell of the existing network, strict 4-tier start order
/// (entrance, landing near entrance, anywhere on landing, Reached ring), and reuse of Reached rules.
/// </summary>
public sealed class ReverseLegTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public void Dispose()
    {
        LocationLevelling.Source = null;
        RoadNetworkGenerator.Reset();
        RoadLocationProtection.Reset();
        PlacedLocations.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    private sealed class FlatWorld : WorldGenerator
    {
        private readonly Heightmap.Biome _biome;
        private readonly Func<float, float, float>? _height;
        public FlatWorld(Heightmap.Biome biome = Heightmap.Biome.Meadows, Func<float, float, float>? height = null)
        {
            _biome = biome;
            _height = height;
        }
        public override float GetHeight(float x, float z) => _height?.Invoke(x, z) ?? 40f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => _biome;
        public override int GetSeed() => 42;
        public override void GetRiverWeight(float x, float z, out float w, out float width) { w = 0f; width = 0f; }
    }

    private static void SetPathfinder(RoadPathfinder finder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, finder);

    private static void CommitRoad(Vector2 a, Vector2 b, float height)
    {
        var points = new List<Vector2>();
        int n = Mathf.CeilToInt(Vector2.Distance(a, b) / 2f);
        for (int i = 0; i <= n; i++) points.Add(Vector2.Lerp(a, b, i / (float)n));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => height),
            points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, RoadConstants.RoadWidth, false));
    }

    private PlacedLocation SetupPlaced(WorldGenerator world, string prefab, float footprint, float level,
        IReadOnlyList<LocationRock>? rocks = null, bool withLevelledArea = true, float flatRadius = 14f)
    {
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), footprint) });
        PlacedLocations.Reset();
        RoadSpatialGrid.Clear();
        var ops = new List<LevelOp> { new(0f, 0f, 0f, flatRadius, false, flatRadius + 4f, 1f, 0) };
        var record = new PlacedLocationRecord
        {
            Prefab = prefab, Centre = new Vector2(0f, 0f), Yaw = 0f, Root = level, RockRadius = 0f,
            Ops = ops, X0 = -60, Z0 = -60, W = 121, H = 121,
        };
        if (rocks != null) record.Rocks.AddRange(rocks);
        Func<float, float, float> ground = (x, z) => world.GetHeight(x, z);
        var entrances = new List<PlacedLocationShape>();
        int count = PlacedLocationShape.EntranceCount(prefab);
        for (int i = 0; i < count; i++)
            entrances.Add(PlacedLocationShape.Of(record.Centre, record.Yaw, ops[0], record.RockRadius, record.Rocks, ground, false, record.Root, prefab, entrance: i, bodyKnown: true));
        PlacedLocationShape? area = withLevelledArea
            ? PlacedLocationShape.Of(record.Centre, record.Yaw, ops[0], record.RockRadius, record.Rocks, ground, false, record.Root, prefab, bodyKnown: true, levelledArea: true)
            : null;
        PlacedLocationShape? own = PlacedLocationShape.Of(record.Centre, record.Yaw, ops[0], record.RockRadius, record.Rocks, ground, false, record.Root, prefab, bodyKnown: true);
        PlacedLocationShape? fallback = PlacedLocations.FallbackOf(own, entrances, area);
        var placed = new PlacedLocation
        {
            Record = record, Ground = ground, Shape = entrances.Count > 0 ? entrances[0] : own,
            Entrances = entrances, Fallback = fallback,
        };
        PlacedLocations.Ready(placed);
        LocationLevelling.Source = c => c.magnitude < 0.5f ? ops : null;
        return placed;
    }

    private bool Join(WorldGenerator world, PlacedLocation placed, float radius = 12f, bool stairs = false)
    {
        var finder = RoadNetworkGenerator.NewFinder(world, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), TestRecord.Current);
        finder.Stairs = stairs;
        finder.TerrainVarianceThreshold = 1000f;
        finder.Meander = 0f;
        SetPathfinder(finder);
        Vector3 pos = new(placed.Centre.x, 0f, placed.Centre.y);
        List<Vector2> hints = RoadNetworkGenerator.JoinTargets(_ => true);
        return RoadNetworkGenerator.JoinTo(finder, placed.Centre, hints, placed.Record.Prefab, pos, radius, null,
            () => RoadNetworkGenerator.Reached(placed.Centre, radius, TestRecord.Current, placed.Record.Prefab), hints, TestRecord.Current);
    }

    /// <summary>Searching from the Location to any road cell of the existing network hits a reachable road cell to the east when
    /// the nearer straight-ahead road to the north is separated by an impassable cliff.</summary>
    [Fact]
    public void ReversedSearchHitsAReachableNetworkCellWhenTheNearestRoadIsBlockedByACliff()
    {
        // Flat 40 m everywhere except a sheer cliff along z > 22 m (rises 20 m -> impassable for road).
        var world = new FlatWorld(Heightmap.Biome.Meadows, (x, z) => z > 22f ? 60f : 40f);
        PlacedLocation house = SetupPlaced(world, "WoodHouse1", footprint: 14f, level: 40f);
        // Nearer road to the north on the cliff (z=34, 27.5 m from door at (0, 6.5)): unreachable.
        CommitRoad(new Vector2(-20f, 34f), new Vector2(20f, 34f), 60f);
        // Reachable road to the east on level ground (x=48, 48 m from door).
        CommitRoad(new Vector2(48f, -10f), new Vector2(48f, 20f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();

        Assert.True(Join(world, house), RoadSpatialGrid.LastRefusal ?? "refused");
        Assert.Equal(RoadNetworkGenerator.ReverseLegTier.Entrance, RoadNetworkGenerator.LastReverseLegTier);
        Assert.True(PlacedLocations.Landed(house.Centre));
        Assert.True(RoadSpatialGrid.TryGetRoadHeightWithin(new Vector2(24f, 6.5f), 8f, out float h) && Mathf.Abs(h - 40f) < 1f,
            "road should run east from the door to the reachable network cell");
    }

    /// <summary>Strict tier order: Tier 1 (door) wins when clear; blocking the door falls through to Tier 2 (landing near door);
    /// blocking the entire entrance side falls through to Tier 3 (anywhere on the levelled landing).</summary>
    [Fact]
    public void TiersFallThroughInStrictOrderOnlyWhenTheEarlierTierFindsNoWay()
    {
        var world = new FlatWorld(Heightmap.Biome.Meadows);

        // Tier 1: WoodHouse1 entrance at (0, 6.5), road east at x=48.
        PlacedLocation t1 = SetupPlaced(world, "WoodHouse1", footprint: 14f, level: 40f);
        CommitRoad(new Vector2(48f, -20f), new Vector2(48f, 20f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Assert.True(Join(world, t1), RoadSpatialGrid.LastRefusal ?? "refused");
        Assert.Equal(RoadNetworkGenerator.ReverseLegTier.Entrance, RoadNetworkGenerator.LastReverseLegTier);

        // Tier 2: built obstacle directly on the door (0, 6.5) so Tier 1 has no start, while landing nearby within LandingReach is clear.
        var doorRock = new LocationRock(new Vector2(0f, 6.5f), 1.5f, 1.5f, 0f, 35f, 50f, "piece_door", built: true);
        PlacedLocation t2 = SetupPlaced(world, "WoodHouse1", footprint: 14f, level: 40f, rocks: new[] { doorRock });
        CommitRoad(new Vector2(48f, -20f), new Vector2(48f, 20f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Assert.True(Join(world, t2), RoadSpatialGrid.LastRefusal ?? "refused");
        Assert.Equal(RoadNetworkGenerator.ReverseLegTier.LandingNearEntrance, RoadNetworkGenerator.LastReverseLegTier);

        // Tier 3: large boulder blocking the entire north entrance landing (within LandingReach of (0, 6.5)),
        // while the south side of the levelled-area landing (z ~ -14) is open to a road south at z=-48.
        var entranceWall = new LocationRock(new Vector2(0f, 7f), 12f, 10f, 0f, 35f, 55f, "rock_front", built: true);
        PlacedLocation t3 = SetupPlaced(world, "WoodHouse1", footprint: 16f, level: 40f, rocks: new[] { entranceWall }, flatRadius: 16f);
        CommitRoad(new Vector2(-20f, -48f), new Vector2(20f, -48f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Assert.True(Join(world, t3), RoadSpatialGrid.LastRefusal ?? "refused");
        Assert.Equal(RoadNetworkGenerator.ReverseLegTier.AnywhereOnLanding, RoadNetworkGenerator.LastReverseLegTier);

        // Tier 4: landing completely enclosed by built walls (out to 17 m, past the 16.5 m edge of LandingReach from the door)
        // on a ring-enterable location (footprint 20 m, DoorRing 24.5 m, no levelled-area fallback) -> falls through to Tier 4 (Ring).
        var fullCover = new LocationRock(new Vector2(0f, 0f), 17f, 17f, 0f, 35f, 55f, "piece_enclosure", built: true);
        PlacedLocation t4 = SetupPlaced(world, "WoodHouse1", footprint: 20f, level: 40f, rocks: new[] { fullCover }, withLevelledArea: false);
        CommitRoad(new Vector2(48f, -20f), new Vector2(48f, 20f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Assert.True(Join(world, t4, radius: 20f), RoadSpatialGrid.LastRefusal ?? "refused");
        Assert.Equal(RoadNetworkGenerator.ReverseLegTier.Ring, RoadNetworkGenerator.LastReverseLegTier);
    }

    /// <summary>Tier 4 reuses Reached's exact rules: door-only locations (Crypt4), boss entrances (Mistlands_DvergrBossEntrance1)
    /// and Mountain locations get Tier 4 ring starts ONLY with ringRequiresLanding=true (so PlanArrival may lay a 4 m road or
    /// approach stair onto their landing, never standing at the ring); ring-enterable locations keep ringRequiresLanding=false,
    /// filter out BehindRidge starts and place Tier 4 on DoorRing (KeepOutEdge + AimOut), not an arbitrary 64 m radius.</summary>
    [Fact]
    public void TierFourReusesReachedRulesForDoorsBossesMountainsAndBehindRidge()
    {
        // Door-only location (Crypt4, ReachedOnlyAtADoor == true): Tier 4 ring starts require landing via PlanArrival.
        var meadows = new FlatWorld(Heightmap.Biome.Meadows);
        PlacedLocation crypt = SetupPlaced(meadows, "Crypt4", footprint: 18f, level: 40f);
        var cryptRing = RoadNetworkGenerator.ReverseLegStarts(RoadNetworkGenerator.ReverseLegTier.Ring, crypt.Centre, 18f, "Crypt4", null, TestRecord.Current, null, out _, out _, out bool cryptReq);
        Assert.NotEmpty(cryptRing);
        Assert.True(cryptReq);

        // Boss entrance (OwnLandingOnly == true): Tier 4 ring starts require landing via PlanArrival.
        var mistlands = new FlatWorld(Heightmap.Biome.Mistlands);
        PlacedLocation boss = SetupPlaced(mistlands, "Mistlands_DvergrBossEntrance1", footprint: 24f, level: 40f);
        var bossRing = RoadNetworkGenerator.ReverseLegStarts(RoadNetworkGenerator.ReverseLegTier.Ring, boss.Centre, 24f, "Mistlands_DvergrBossEntrance1", null, TestRecord.Current, null, out _, out _, out bool bossReq);
        Assert.NotEmpty(bossRing);
        Assert.True(bossReq);

        // Mountain placed location (ApproachStairsAt == true, RingEnterable == false): Tier 4 ring starts require landing via PlanArrival.
        var mountain = new FlatWorld(Heightmap.Biome.Mountain);
        PlacedLocation cave = SetupPlaced(mountain, "MountainCave02", footprint: 18f, level: 120f);
        var caveRing = RoadNetworkGenerator.ReverseLegStarts(RoadNetworkGenerator.ReverseLegTier.Ring, cave.Centre, 18f, "MountainCave02", null, TestRecord.Current, null, out _, out _, out bool caveReq);
        Assert.NotEmpty(caveRing);
        Assert.True(caveReq);

        // Ring-enterable Meadows location with a 12 m ridge to the east (between centre and east ring) -> east ring starts filtered by BehindRidge,
        // ringRequiresLanding == false, and remaining Tier 4 starts stand on DoorRing (KeepOutEdge + AimOut), never 64 m.
        var ridged = new FlatWorld(Heightmap.Biome.Meadows, (x, z) => x > 8f && x < 16f && Mathf.Abs(z) < 8f ? 54f : 40f);
        PlacedLocation house = SetupPlaced(ridged, "WoodHouse1", footprint: 14f, level: 40f, withLevelledArea: false);
        var ringStarts = RoadNetworkGenerator.ReverseLegStarts(RoadNetworkGenerator.ReverseLegTier.Ring, house.Centre, 14f, "WoodHouse1", null, TestRecord.Current, null, out _, out bool usesDoors, out bool houseReq);
        Assert.True(usesDoors);
        Assert.False(houseReq);
        Assert.NotEmpty(ringStarts);
        float expectedRing = RoadNetworkGenerator.DoorRing(house.Centre, 14f, RoadConstants.RoadWidth, placed: true);
        Assert.All(ringStarts, s => Assert.InRange(s.At.magnitude, expectedRing - 0.1f, expectedRing + 0.1f));
        // Due east (expectedRing, 0) lies behind the 14 m ridge at x in (8, 16) -> must be excluded by BehindRidge.
        Assert.DoesNotContain(ringStarts, s => s.At.x > expectedRing - 1f && Mathf.Abs(s.At.y) < 1f);
        // Due west (-expectedRing, 0) is open -> must be included.
        Assert.Contains(ringStarts, s => s.At.x < -(expectedRing - 1f) && Mathf.Abs(s.At.y) < 1f);
    }

    /// <summary>A !RingEnterable / door-only location (Crypt4) whose landing is completely enclosed never keeps a road standing
    /// at its ring on Tier 4 or on the JoinOnce fallback.</summary>
    [Fact]
    public void NonRingEnterableLocationNeverStandsAtRingWithoutLanding()
    {
        var world = new FlatWorld(Heightmap.Biome.BlackForest);
        // Crypt4's door stands at (0, 11) and fallback at (0, 11.5), so LandingReach (10 m) reaches ~21.5 m; a 24x24 boulder
        // blocks every entrance and fallback landing (including DoorClearance=NaN fallback) while leaving DoorRing (30.5 m) open.
        var fullCover = new LocationRock(new Vector2(0f, 0f), 24f, 24f, 0f, 35f, 55f, "rock_enclosure", built: false);
        PlacedLocation crypt = SetupPlaced(world, "Crypt4", footprint: 26f, level: 40f, rocks: new[] { fullCover }, withLevelledArea: false);
        CommitRoad(new Vector2(60f, -20f), new Vector2(60f, 20f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();

        bool joined = Join(world, crypt, radius: 26f);
        Assert.False(joined, $"tier={RoadNetworkGenerator.LastReverseLegTier} landed={PlacedLocations.Landed(crypt.Centre)} reached={RoadNetworkGenerator.Reached(crypt.Centre, 26f, TestRecord.Current, "Crypt4")}");
        Assert.Equal(RoadNetworkGenerator.ReverseLegTier.None, RoadNetworkGenerator.LastReverseLegTier);
        Assert.False(PlacedLocations.Landed(crypt.Centre));
    }

    /// <summary>ReverseLandingRefusal judges the actual built start (Plans[0].Points[0]), never an unbuilt Path[0] clipped
    /// away by a crossing: a road whose built start lies past LandingReach from the door is refused.</summary>
    [Fact]
    public void ClippedStartAwayFromLandingIsRefusedByReverseLandingRefusal()
    {
        var world = new FlatWorld(Heightmap.Biome.Meadows);
        PlacedLocation house = SetupPlaced(world, "WoodHouse1", footprint: 14f, level: 40f);
        PlacedLocationShape entrance = house.Entrances[0];
        Vector2 door = entrance.Door!.Value;

        // Path[0] stands on the door, but Plans[0].Points[0] was clipped 15 m away (past LandingReach = 10 m).
        var clippedPts = new List<Vector2> { door + new Vector2(0f, 15f), door + new Vector2(0f, 30f) };
        var clippedPlan = new RoadSpatialGrid.PlannedPath(clippedPts, new List<float> { 40f, 40f },
            clippedPts.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 15f, false);
        var clippedRoad = new RoadNetworkGenerator.PlannedRoad
        {
            StartCenter = house.Centre,
            EndCenter = door + new Vector2(0f, 30f),
            Path = new List<Vector2> { door, door + new Vector2(0f, 15f), door + new Vector2(0f, 30f) },
            Plans = new List<RoadSpatialGrid.PlannedPath> { clippedPlan },
            Crossings = new List<RoadCrossing>(),
            Stairs = new List<RoadStairSpan>(),
        };

        string? clippedWhy = RoadNetworkGenerator.ReverseLandingRefusal(clippedRoad, house, entrance, RoadConstants.RoadWidth);
        Assert.NotNull(clippedWhy);

        // Built start right on the door passes ReverseLandingRefusal.
        var onDoorPts = new List<Vector2> { door, door + new Vector2(0f, 15f) };
        var onDoorPlan = new RoadSpatialGrid.PlannedPath(onDoorPts, new List<float> { 40f, 40f },
            onDoorPts.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 15f, false);
        var onDoorRoad = new RoadNetworkGenerator.PlannedRoad
        {
            StartCenter = house.Centre,
            EndCenter = door + new Vector2(0f, 15f),
            Path = onDoorPts,
            Plans = new List<RoadSpatialGrid.PlannedPath> { onDoorPlan },
            Crossings = new List<RoadCrossing>(),
            Stairs = new List<RoadStairSpan>(),
        };
        Assert.Null(RoadNetworkGenerator.ReverseLandingRefusal(onDoorRoad, house, entrance, RoadConstants.RoadWidth));
    }

    /// <summary>Start-side refusals (moving ground under a Location's own piece, no way onto landing, or within lead-round ring)
    /// are classified as start refusals so TryReverseTier drops that start instead of moving the far network junction;
    /// far hillside grade refusals remain junction refusals.</summary>
    [Fact]
    public void StartRefusalClassificationSeparatesStartAndFarRefusals()
    {
        var world = new FlatWorld(Heightmap.Biome.Meadows);
        PlacedLocation house = SetupPlaced(world, "WoodHouse1", footprint: 14f, level: 40f);

        Assert.True(RoadNetworkGenerator.IsReverseStartRefusal(house, house.Shape, RoadNetworkGenerator.GroundUnderALocationsPieces, new Vector2(100f, 0f)));
        Assert.True(RoadNetworkGenerator.IsReverseStartRefusal(house, house.Shape, RoadNetworkGenerator.NoWayOntoLandingRefusal, new Vector2(100f, 0f)));
        Assert.True(RoadNetworkGenerator.IsReverseStartRefusal(house, house.Shape, RoadSpatialGrid.TooSteepForRestsRefusal, new Vector2(4f, 4f)));
        Assert.False(RoadNetworkGenerator.IsReverseStartRefusal(house, house.Shape, RoadSpatialGrid.TooSteepForRestsRefusal, new Vector2(120f, 0f)));
    }

    /// <summary>Tier 5 (T5-forward): when Tiers 1-4 find no route at all (a ring-enterable location on a steep plateau whose
    /// north entrance cannot step off the sheer cliff or backwards through its body, and whose DoorRing sits past RingLevel
    /// below the plateau everywhere so Tier 4 produces zero starts), Tier 5 falls back once to JoinOnce (FindPathBetween +
    /// PlanArrival approach stairs), connects the location onto its landing, and records ReverseLegTier.Forward.</summary>
    [Fact]
    public void TierFiveForwardFallbackConnectsWhenTiersOneToFourFindNoRoute()
    {
        // Plateau at 48 m inside r <= 12 m, dropping sheer to 40 m north/east/west (z > -8), with a gentle 30% ramp
        // running south (z <= -8: 48 m down to 40 m at z = -34.7 m).
        // At DoorRing (18.5 m): north/east/west is 40 m (8 m below 48 m) and south (0, -18.5) is 44.85 m (3.15 m below 48 m),
        // so EVERY DoorRing point exceeds RingLevel (3 m) -> Tier 4 has zero starts (ringFoundRoute == false).
        // A built house body across z in [-4, 4] keeps Tiers 1-2 (north door at (0, 6.5)) from walking south through the house.
        // Tier 5 (JoinOnce) searches from centre down the south ramp, builds to DoorRing, and PlanArrival climbs onto the landing.
        var plateau = new FlatWorld(Heightmap.Biome.Meadows, (x, z) =>
        {
            float r = Mathf.Sqrt(x * x + z * z);
            if (r <= 12f) return 48f;
            if (z <= -8f && Mathf.Abs(x) <= 14f)
                return Mathf.Max(40f, 48f - 0.30f * (-8f - z));
            return 40f + Mathf.Clamp(8f - 4f * (r - 12f), 0f, 8f);
        });
        var body = new LocationRock(new Vector2(0f, 0f), 14f, 4f, 0f, 40f, 58f, "piece_house_body", built: true);
        PlacedLocation house = SetupPlaced(plateau, "WoodHouse1", footprint: 14f, level: 48f,
            rocks: new[] { body }, withLevelledArea: false, flatRadius: 12f);
        CommitRoad(new Vector2(-20f, -48f), new Vector2(20f, -48f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();

        // Confirm Tier 4 genuinely has zero ring starts (ringFoundRoute == false path).
        var ringStarts = RoadNetworkGenerator.ReverseLegStarts(RoadNetworkGenerator.ReverseLegTier.Ring, house.Centre, 14f, "WoodHouse1",
            null, TestRecord.Current, null, out _, out _, out bool ringReq);
        Assert.Empty(ringStarts);
        Assert.False(ringReq);

        bool joined = Join(plateau, house, radius: 14f, stairs: false);
        Assert.True(joined, RoadSpatialGrid.LastRefusal ?? "refused");
        Assert.Equal(RoadNetworkGenerator.ReverseLegTier.Forward, RoadNetworkGenerator.LastReverseLegTier);
        Assert.True(PlacedLocations.Landed(house.Centre), "T5-forward should enter the landing via approach stairs");
    }

    /// <summary>Tier 5 (T5-forward) still enforces OwnLandingOnly on a boss entrance: when its landing is completely enclosed,
    /// neither Tiers 1-4 nor Tier 5 ever leaves a road standing at its ring.</summary>
    [Fact]
    public void TierFiveRespectsOwnLandingOnlyAndNeverStandsAtBossRing()
    {
        var world = new FlatWorld(Heightmap.Biome.Mistlands);
        var fullCover = new LocationRock(new Vector2(0f, 0f), 40f, 40f, 0f, 35f, 55f, "rock_enclosure", built: false);
        PlacedLocation boss = SetupPlaced(world, "Mistlands_DvergrBossEntrance1", footprint: 44f, level: 40f, rocks: new[] { fullCover }, withLevelledArea: false);
        CommitRoad(new Vector2(84f, -20f), new Vector2(84f, 20f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();

        bool joined = Join(world, boss, radius: 44f, stairs: false);
        Assert.False(joined, $"tier={RoadNetworkGenerator.LastReverseLegTier} landed={PlacedLocations.Landed(boss.Centre)}");
        Assert.Equal(RoadNetworkGenerator.ReverseLegTier.None, RoadNetworkGenerator.LastReverseLegTier);
        Assert.False(PlacedLocations.Landed(boss.Centre));
    }

    /// <summary>The public multi-start FindPathToNetwork overload (shared with component stitching) accepts multiple starts
    /// and honours an explicit iterationLimit without overload ambiguity.</summary>
    [Fact]
    public void PublicMultiStartFindPathToNetworkHonoursIterationLimit()
    {
        var world = new FlatWorld(Heightmap.Biome.Meadows);
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene();
        RoadNetworkGenerator.Reset();
        RoadLocationProtection.Reset();
        PlacedLocations.Reset();
        RoadSpatialGrid.Clear();
        CommitRoad(new Vector2(80f, -20f), new Vector2(80f, 20f), 40f);
        RoadSpatialGrid.FinalizeRoadNetwork();

        var finder = RoadNetworkGenerator.NewFinder(world, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), TestRecord.Current);
        finder.Stairs = false;
        finder.Meander = 0f;
        var starts = new[] { (new Vector2(0f, 0f), 0f), (new Vector2(40f, 0f), 0f) };
        List<Vector2>? bounded = finder.FindPathToNetwork(starts, RoadPathfinder.CellSize, () => false, new[] { new Vector2(80f, 0f) }, iterationLimit: 1);
        Assert.Null(bounded);
        Assert.True(finder.LastSearchRanOut);

        List<Vector2>? reached = finder.FindPathToNetwork(starts, RoadPathfinder.CellSize, () => false, new[] { new Vector2(80f, 0f) }, iterationLimit: 500);
        Assert.NotNull(reached);
        Assert.Equal(1, finder.LastStartIndex);
    }

    /// <summary>A reversed join whose earthwork re-route is not taken keeps its first search's choice: the junction its road
    /// joins at (RoadNetworkGenerator.PassesTheNetwork reads it), and the end its next try leaves (TryReverseTier). Replan plans
    /// a re-route with its own choice and puts the kept plan's back. Here both network roads stand on fills past a 1 m
    /// earthwork cap; the first search joins the nearer, east; its re-route, priced off that end, joins the west road, higher,
    /// and is not taken. The road kept to the east reads the east junction as the one it joins at, so its next try does not
    /// go back to the east end it was refused at.</summary>
    [Fact]
    public void AReversedJoinWhoseReRouteIsNotTakenKeepsItsFirstChoice()
    {
        var world = new FlatWorld();
        PlacedLocation house = SetupPlaced(world, "WoodHouse1", footprint: 14f, level: 40f);
        CommitRoad(new Vector2(36f, -20f), new Vector2(36f, 30f), 41.6f);
        CommitRoad(new Vector2(-44f, -20f), new Vector2(-44f, 30f), 42.6f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        var rules = TestRecord.Current with { EarthworkCap = 1f, EarthworkRetries = 2 };
        var finder = RoadNetworkGenerator.NewFinder(world, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), rules);
        finder.Stairs = false;
        finder.TerrainVarianceThreshold = 1000f;
        finder.Meander = 0f;
        SetPathfinder(finder);
        FieldInfo reverse = typeof(RoadNetworkGenerator).GetField("t_reverseJoin", BindingFlags.Static | BindingFlags.NonPublic)!;
        FieldInfo joining = typeof(RoadNetworkGenerator).GetField("t_joiningAt", BindingFlags.Static | BindingFlags.NonPublic)!;
        // Before each re-route of each reversed try: the choice the road holds, and the junction it joins at.
        var seen = new List<(Vector2 end, Vector2? joiningAt)>();
        RoadNetworkGenerator.AfterEarthworkPenalty = active =>
        {
            if (reverse.GetValue(null) is not object rev) return;
            var end = (Vector2)rev.GetType().GetField("ChosenEnd")!.GetValue(rev)!;
            seen.Add((end, (Vector2?)joining.GetValue(null)));
            if (seen.Count == 1) active.PenalizeAround(end, 40f);
        };
        try
        {
            Vector3 pos = new(house.Centre.x, 0f, house.Centre.y);
            List<Vector2> hints = RoadNetworkGenerator.JoinTargets(_ => true);
            RoadNetworkGenerator.JoinTo(finder, house.Centre, hints, house.Record.Prefab, pos, 12f, null,
                () => RoadNetworkGenerator.Reached(house.Centre, 12f, TestRecord.Current, house.Record.Prefab), hints, rules);
        }
        finally { RoadNetworkGenerator.AfterEarthworkPenalty = null; }

        Assert.True(seen.Count >= 3, $"re-routes seen: {string.Join(" | ", seen)}");
        Assert.True(seen[0].end.x > 0f, $"the first search joins at {seen[0].end}");
        // Its second re-route: the first re-route (west) was planned and not taken; the road holds its first choice.
        Assert.Equal(seen[0].end, seen[1].end);
        Assert.Equal(seen[0].end, seen[1].joiningAt);
        // Refused past the cap, the road's next try leaves the end it kept.
        Assert.True(Vector2.Distance(seen[2].end, seen[0].end) >= RoadNetworkGenerator.JoinRetryApart,
            $"the next try joins at {seen[2].end}, the refused road kept {seen[0].end}");
    }

    /// <summary>A reversed join whose earthwork re-route is taken ends with the re-route's choice: its start, that start's shape
    /// and its end, the junction it joins at, and the planned road's end (PlannedRoad.EndCenter) there. The east road, the
    /// nearer, stands on a fill past a 1 m earthwork cap, the west one within it; the first search joins the east road, its
    /// re-route, priced off that end, joins the west road with no earthwork past the cap and is taken. The road's end moves
    /// with it: held at the east junction, the road taken west would be refused for passing the network.</summary>
    [Fact]
    public void AReversedJoinWhoseReRouteIsTakenEndsWithItsChoice()
    {
        FieldInfo reverse = typeof(RoadNetworkGenerator).GetField("t_reverseJoin", BindingFlags.Static | BindingFlags.NonPublic)!;
        FieldInfo joining = typeof(RoadNetworkGenerator).GetField("t_joiningAt", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? Field(object rev, string name) => rev.GetType().GetField(name)!.GetValue(rev);
        // Joined once stored (BeforeRoadStorage: the choice it is stored with, and its junction) and once captured (its end).
        (Vector2 first, Vector2 start, PlacedLocationShape? shape, Vector2 end, Vector2? joiningAt, bool paired, Vector2? planned, int reroutes) Join(bool captured)
        {
            int reroutes = 0, reroutesStored = -1;
            var world = new FlatWorld();
            PlacedLocation house = SetupPlaced(world, "WoodHouse1", footprint: 14f, level: 40f);
            CommitRoad(new Vector2(36f, -20f), new Vector2(36f, 30f), 41.6f);
            CommitRoad(new Vector2(-44f, -20f), new Vector2(-44f, 30f), 40.6f);
            RoadSpatialGrid.FinalizeRoadNetwork();
            var rules = TestRecord.Current with { EarthworkCap = 1f, EarthworkRetries = 2 };
            var finder = RoadNetworkGenerator.NewFinder(world, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), rules);
            finder.Stairs = false;
            finder.TerrainVarianceThreshold = 1000f;
            finder.Meander = 0f;
            SetPathfinder(finder);
            Vector2? first = null;
            (Vector2 start, PlacedLocationShape? shape, Vector2 end, Vector2? joiningAt, bool paired)? stored = null;
            RoadNetworkGenerator.AfterEarthworkPenalty = active =>
            {
                if (reverse.GetValue(null) is not object rev) return;
                reroutes++;
                if (first != null) return;
                first = (Vector2)Field(rev, "ChosenEnd")!;
                active.PenalizeAround(first.Value, 40f);
            };
            RoadNetworkGenerator.BeforeRoadStorage = () =>
            {
                if (reverse.GetValue(null) is not object rev) return;
                var start = (Vector2)Field(rev, "ChosenStart")!;
                var shape = (PlacedLocationShape?)Field(rev, "ChosenShape");
                reroutesStored = reroutes;
                bool paired = ((Array)Field(rev, "Starts")!).Cast<RoadNetworkGenerator.ReverseLegStart>().Any(s => s.At == start && ReferenceEquals(s.Shape, shape));
                stored = (start, shape, (Vector2)Field(rev, "ChosenEnd")!, (Vector2?)joining.GetValue(null), paired);
            };
            var capture = new RoadNetworkGenerator.RoadCapture();
            try
            {
                Vector3 pos = new(house.Centre.x, 0f, house.Centre.y);
                List<Vector2> hints = RoadNetworkGenerator.JoinTargets(_ => true);
                bool Run() => RoadNetworkGenerator.JoinTo(finder, house.Centre, hints, house.Record.Prefab, pos, 12f, null,
                    () => RoadNetworkGenerator.Reached(house.Centre, 12f, TestRecord.Current, house.Record.Prefab), hints, rules);
                bool joined;
                if (captured) { using (RoadNetworkGenerator.PlanningWith(finder, capture)) joined = Run(); }
                else joined = Run();
                Assert.True(joined, RoadSpatialGrid.LastRefusal ?? "refused");
            }
            finally
            {
                RoadNetworkGenerator.AfterEarthworkPenalty = null;
                RoadNetworkGenerator.BeforeRoadStorage = null;
            }
            Assert.True(first.HasValue, "no earthwork re-route");
            if (captured) return (first!.Value, default, null, default, null, true, capture.Road?.EndCenter, reroutes);
            Assert.True(stored.HasValue, "not stored");
            var (st, sh, en, ja, pa) = stored!.Value;
            return (first!.Value, st, sh, en, ja, pa, null, reroutesStored);
        }

        var built = Join(captured: false);
        // The road stored is the one whose re-route was taken: its first try, one re-route. (Holding the east junction, it was
        // refused for passing the network, and a later try was stored instead.)
        Assert.Equal(1, built.reroutes);
        Assert.True(built.first.x > 0f, $"the first search joins at {built.first}");
        Assert.True(built.end.x < 0f, $"the road is stored with its end at {built.end}, the first search's was {built.first}");
        Assert.Equal(built.end, built.joiningAt);
        Assert.True(built.paired, $"its start {built.start} is stored with that start's shape");
        var planned = Join(captured: true);
        Assert.Equal(built.first, planned.first);
        Assert.Equal(1, planned.reroutes);
        Assert.Equal(built.end, planned.planned);
    }
}
