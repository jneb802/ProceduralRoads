using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The road-end report behind the road_ends debug command, on the synthetic one-island world.</summary>
public class RoadEndReportTests : System.IDisposable
{
    private readonly ValheimWorldScope _world = new ValheimWorldScope();

    private SyntheticWorld SetUp()
    {
        var world = new SyntheticWorld { HasRiver = false, HasMountain = false };
        _world.WithWorld(world);
        _world.WithZoneSystem();
        var zones = ZoneSystem.instance!;
        foreach (var (name, x, z, radius) in new[]
        {
            ("StartTemple", 0f, 0f, 25f),
            ("Eikthyrnir", 260f, 40f, 10f),
            ("WoodVillage1", -220f, 150f, 18f),
            ("WoodVillage1", 120f, -260f, 18f),
        })
        {
            TestLocations.Add(zones, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = radius },
                m_position = new Vector3(x, world.GetHeight(x, z), z),
            });
        }

        _world.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        return world;
    }

    private static void TearDown()
    {
        RoadNetworkGenerator.Reset();
    }

    public void Dispose() => _world.Dispose();

    [Fact]
    public void RoadEndReportListsEveryConnectedLocationWithItsNearestPoint()
    {
        var world = SetUp();
        try
        {
            RoadNetworkGenerator.GenerateRoads(RoadRules.Plain, force: true);
            var locations = new List<(string name, Vector3 position, float radius)>();
            foreach (var inst in ZoneSystem.instance!.GetLocationList())
                locations.Add((inst.m_location.m_prefab.name!, inst.m_position, inst.m_location.m_exteriorRadius));

            var rows = RoadEndReport.Compute(locations, 8f, world);
            Assert.True(rows.Count >= 2, $"expected road ends at several locations, got {rows.Count}");
            for (int i = 1; i < rows.Count; i++)
                Assert.True(Mathf.Abs(rows[i - 1].DeltaRing) >= Mathf.Abs(rows[i].DeltaRing), "rows are not sorted by |delta ring|");
            foreach (var r in rows)
            {
                Assert.Equal(8f, r.RingRadius);
                Assert.Contains(locations, loc => loc.name == r.Name &&
                    loc.position.x == r.LocationCentre.x && loc.position.z == r.LocationCentre.y);
                var near = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(r.Point.x, 0f, r.Point.y), 0.5f);
                Assert.True(near.Count > 0, $"{r.Name}: reported point is not a road point");
                Assert.True(Mathf.Abs(r.TerrainAtEnd - world.GetHeight(r.Point.x, r.Point.y)) < 0.5f, $"{r.Name}: terrain height is not the world's");
                Assert.True(r.RingMin <= r.RingMean && r.RingMean <= r.RingMax, $"{r.Name}: ring stats inconsistent");
            }
        }
        finally { TearDown(); }
    }
}
