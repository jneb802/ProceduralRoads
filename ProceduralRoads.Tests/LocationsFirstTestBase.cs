using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>Shared world fixtures and helpers for locations-first tests.</summary>
public abstract class LocationsFirstTestBase : IDisposable
{
    protected readonly ValheimWorldScope _scope = new();
    /// <summary>Level ground at 50 m out to 200 m, sea beyond.</summary>
    protected sealed class LevelWorld : WorldGenerator
    {
        /// <summary>The Mountains, where a location gets a staircase onto its landing (<see cref="RoadNetworkGenerator.ApproachStairsAt"/>).</summary>
        public Heightmap.Biome Biome = Heightmap.Biome.Mountain;
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f ? 0f : 50f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => 77;
    }

    protected const float Footprint = 20f;
    /// <summary>MountainCave02's levelling: a floor 4 m across, 4.75 m behind the centre and 4.09 m down, smoothed out to 7 m.</summary>
    protected static readonly IReadOnlyList<LevelOp> CaveFloor = new[] { new LevelOp(-0.06f, -4.75f, -4.09f, 4f, false, 7f, 3f) };
    protected readonly LevelWorld _world = new();

    protected LocationsFirstTestBase()
    {
        _scope.WithWorld(_world);
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), Footprint) });
    }

    public void Dispose()
    {
        SetPathfinder(null);
        PlacedLocations.Reset();
        LocationLevelling.Source = null;
        RoadLocationProtection.Reset();
        RoadNetworkGenerator.LocationsFirst = null;
        RoadNetworkGenerator.Reset();
        LocationRules.TestExceptions = null;
        _scope.Dispose();
    }

    protected static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, pathfinder);

    /// <summary>The level ground with a deep sea east of x 28 for 12 m either side of the cave's facing:
    /// its ring point on that side is dry, but just beyond it is water.</summary>
    protected sealed class SeaOnTheLandingsSide : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f || (wx > 28f && Mathf.Abs(wy) < 12f) ? 0f : 50f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>A frost cave at the origin turned to face +x (yaw 90), as placed on the level ground.</summary>
    protected PlacedLocation Cave()
    {
        var record = new PlacedLocationRecord
        {
            Prefab = "MountainCave02", Centre = new Vector2(0f, 0f), Yaw = 90f, Root = 50f, RockRadius = 0f,
            Ops = new List<LevelOp>(CaveFloor), X0 = -60, Z0 = -60, W = 121, H = 121,
        };
        Func<float, float, float> ground = PlacedLocationGround.Sampler(record.Ground((x, z) => _world.GetHeight(x, z)), record.X0, record.Z0, record.W, record.H);
        return new PlacedLocation { Record = record, Ground = ground, Shape = PlacedLocationShape.Of(record.Centre, record.Yaw, CaveFloor[0], 0f, null, ground, false, record.Root) };
    }


    /// <summary>The ground, the pathfinder's and the placed location's alike: level at 50, rising <c>slope</c> in 1 from 16 m
    /// out of the centre toward it to <c>top</c> over it, flat on top inside 16 m.</summary>
    protected sealed class MoundWorld : WorldGenerator
    {
        public Func<float, float, float> Ground = (_, _) => 50f;
        public Heightmap.Biome Biome = Heightmap.Biome.Mountain;
        public override float GetHeight(float x, float z) => Ground(x, z);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => 77;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }


    /// <summary>The cave placed on a plateau 16 m over the level ground out to 16 m from its centre (room for a 4 m black-marble
    /// cornice staircase around its rim as well as stone), its edge falling 1 in 1 to the ground 32 m out: too steep for a road
    /// onto its landing, a staircase climbs it. <paramref name="prefab"/> in place of the cave's own.</summary>
    protected PlacedLocation OnAPlateau(string? prefab = null)
    {
        RoadNetworkGenerator.Reset();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), Footprint) });
        PlacedLocations.Reset();
        PlacedLocation cave = Cave();
        PlacedLocationRecord record = cave.Record;
        if (prefab != null) record.Prefab = prefab;
        Func<float, float, float> plateau = (x, z) => cave.Ground(x, z) + Mathf.Clamp(14f - 2f * (new Vector2(x, z).magnitude - 16f), 0f, 14f);
        var location = new PlacedLocation { Record = record, Ground = plateau, Shape = PlacedLocationShape.Of(cave.Centre, 90f, CaveFloor[0], 0f, null, plateau, false, 58f) };
        PlacedLocations.Ready(location);
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        SetPathfinder(new RoadPathfinder(_world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
        return location;
    }


    /// <summary>A Dvergr guard tower (its entrance 13.5 m out of its front, facing out) on a plateau 10 m over the level ground
    /// out to 16 m from its centre, its edge falling 2 in 1 to the ground 21 m out, its front toward the road's start: its
    /// entrance landing on the plateau's top, its ring (20 m) at the plateau's foot. <paramref name="withFallback"/>: with its
    /// entrance, its fallback landing too, as a placed tower has.</summary>
    protected PlacedLocation TowerOnAPlateau(bool withEntrance, bool withFallback = false)
    {
        const string tower = "Mistlands_GuardTower1_ruined_new";
        RoadNetworkGenerator.Reset();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), Footprint) });
        PlacedLocations.Reset();
        var flat = new List<LevelOp> { PlacedLocationShape.DoorFlat };
        var record = new PlacedLocationRecord
        {
            Prefab = tower, Centre = new Vector2(0f, 0f), Yaw = 0f, Root = 59f, RockRadius = 0f,
            Ops = flat, X0 = -60, Z0 = -60, W = 121, H = 121,
        };
        Func<float, float, float> plateau = (x, z) => _world.GetHeight(x, z) + Mathf.Clamp(9f - 2f * (new Vector2(x, z).magnitude - 16f), 0f, 9f);
        PlacedLocationShape fallback = PlacedLocationShape.Of(record.Centre, record.Yaw, PlacedLocationShape.DoorFlat, 0f, null, plateau, false, record.Root, tower);
        PlacedLocationShape entrance = PlacedLocationShape.Of(record.Centre, record.Yaw, PlacedLocationShape.DoorFlat, 0f, null, plateau, false, record.Root,
            tower, entrance: 0);
        var location = new PlacedLocation
        {
            Record = record, Ground = plateau, Shape = withEntrance ? entrance : fallback, Fallback = withEntrance && !withFallback ? null : fallback,
            Entrances = withEntrance ? new[] { entrance } : Array.Empty<PlacedLocationShape>(),
        };
        PlacedLocations.Ready(location);
        LocationLevelling.Source = c => c.magnitude < 0.5f ? flat : null;
        SetPathfinder(new RoadPathfinder(_world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });
        return location;
    }


    protected static void CommitRoad(Vector2 a, Vector2 b, float height)
    {
        var points = new List<Vector2>();
        int n = Mathf.CeilToInt(Vector2.Distance(a, b) / 2f);
        for (int i = 0; i <= n; i++) points.Add(Vector2.Lerp(a, b, i / (float)n));
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => height),
            points.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 4f, false));
    }


    /// <summary>A road's clearance onto a landing (RoadLocationEntry.Plan's).</summary>
    protected static float RoadClearance => RoadLocationEntry.InsideReach(RoadConstants.RoadWidth) + RoadLocationEntry.EndSlack;

    /// <summary>Whether <paramref name="p"/> is on <paramref name="shape"/>'s lip for a road (its region for a road's clearance, within a
    /// metre: a road's own points are not its lattice).</summary>
    protected static bool OnTheLip(PlacedLocationShape shape, Vector2 p)
    {
        PlacedLocationShape.LandingRegion region = shape.RegionFor(shape.Ground!, RoadClearance);
        if (PlacedLocationShape.OnItsLip(region, p)) return true;
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                if (PlacedLocationShape.OnItsLip(region, new Vector2(Mathf.Round(p.x) + dx, Mathf.Round(p.y) + dz))) return true;
        return false;
    }


    /// <summary>A built piece of the Location: a 2 m box standing from <paramref name="bottom"/> to <paramref name="top"/>.</summary>
    protected static LocationRock Piece(Vector2 at, float bottom, float top) => new(at, 1f, 1f, 0f, bottom, top, "piece", built: true);
}
