using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The lists of zones the network owes work (ServerBakePlanner.NetworkZones, RoadSpatialGrid.ZonesChangedSince), read in one pass, hold
/// exactly the zones the one test of each says yes to, asked zone by zone.
/// </summary>
[Collection("RoadStatics")]
public sealed class NetworkZoneListTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly DvergrViaductTests.MistValley _world = new();

    public NetworkZoneListTests()
    {
        _scope.WithWorld(_world).WithZoneSystem();
        foreach ((string name, float x) in new[] { ("StartTemple", -100f), ("Eikthyrnir", 100f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 10f },
                m_position = new Vector3(x, _world.GetHeight(x, 0f), 0f),
            });
        _scope.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        PlacedLocations.Remember(new PlacedLocationRecord
        {
            Prefab = "Eikthyrnir", Centre = new Vector2(100f, 0f), Root = _world.GetHeight(100f, 0f), X0 = 40, Z0 = -60, W = 121, H = 121,
        });
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        _scope.Dispose();
    }

    private static List<Vector2s> Where(Func<Vector2s, bool> owed)
    {
        var zones = new List<Vector2s>();
        for (int x = -9; x <= 9; x++)
            for (int y = -9; y <= 9; y++)
                if (owed(new Vector2s(x, y))) zones.Add(new Vector2s(x, y));
        return zones;
    }

    private static void Same(Func<Vector2s, bool> owed, IEnumerable<Vector2s> listed)
    {
        List<Vector2s> expected = Where(owed);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, listed.OrderBy(z => z.x).ThenBy(z => z.y));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryListHoldsTheZonesItsTestSaysYesTo(bool viaducts)
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.Plain with { Viaducts = viaducts }, force: true);
        Assert.Equal(viaducts, StairStructures.Runs.Count == 0);
        void All()
        {
            Same(zone => RoadSpatialGrid.GetRoadPointsInZone(zone).Count > 0, RoadSpatialGrid.GetZonesWithRoadPoints());
            Same(zone => StructurePlans.WalksNear(zone).Count > 0, StructurePlans.ZonesWithWalks());
            Same(zone => RoadClearAreaManager.Reaches(zone, -1), RoadClearAreaManager.ZonesReached());
        }
        All();

        // Two roads added, the second beside a zone of the first: what each version owes.
        int first = RoadSpatialGrid.RoadNetworkVersion;
        Add(-60f, 0f);
        int second = RoadSpatialGrid.RoadNetworkVersion;
        Add(-60f, 70f);
        All();
        foreach (int older in new[] { first, second })
            Same(zone => RoadSpatialGrid.ZoneChangedSince(zone, older), RoadSpatialGrid.ZonesChangedSince(older)!);
        Assert.True(RoadSpatialGrid.ZonesChangedSince(second)!.Count < RoadSpatialGrid.ZonesChangedSince(first)!.Count);
        Assert.Empty(RoadSpatialGrid.ZonesChangedSince(RoadSpatialGrid.RoadNetworkVersion)!);

        void Add(float x, float z) => RoadSpatialGrid.CommitAppend(new[]
        {
            RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(x - 30f, 140f + z), new(x, 150f + z), new(x + 30f, 140f + z) }, 4f, _world, RoadRules.Plain)!,
        }, RoadSpatialGrid.RoadNetworkVersion);
    }
}
