using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>A location another mod or the settings name whose centre stands in the water at a shore (a port): it is a destination on the
/// island its road ends on (RoadNetworkGenerator.ComesAshoreOn).</summary>
public class ShorePortTests : IDisposable
{
    private const string Port = "ShoreFixture";
    private readonly ValheimWorldScope _world = new ValheimWorldScope();
    public void Dispose() => _world.Dispose();

    /// <summary>Land from x = 0 east; the rest water, with a rock of its own round (-100, 0).</summary>
    private sealed class Shore : WorldGenerator
    {
        public override float GetHeight(float x, float z) =>
            x >= 0f || Vector2.Distance(new Vector2(x, z), new Vector2(-100f, 0f)) <= 6f ? 35f : 28f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    private static readonly RoadRules Named = RoadRules.Plain with { RequiredLocations = LocationNames.Parse(Port) };

    /// <summary>The land of <see cref="Shore"/> as the detector's cells, x 0 to 392 and z -200 to 200.</summary>
    private static Island Land()
    {
        const float offset = 1000f, cell = RoadIslandDetector.SampleSpacing;
        var cells = new List<Vector2Int>();
        for (int x = 0; x < 50; x++)
            for (int z = -25; z <= 25; z++) cells.Add(new Vector2Int(x + 125, z + 125));
        return new Island { Id = 1, CellSize = cell, WorldOffset = offset, Cells = cells, Min = new Vector2(0f, -200f), Max = new Vector2(392f, 200f) };
    }

    private bool Chosen(string name, float x, RoadRules rules, float radius = 20f)
    {
        var world = new Shore();
        _world.WithWorld(world);
        (string, Vector3, float) location = (name, new Vector3(x, 28f, 0f), radius);
        return (bool)typeof(RoadNetworkGenerator).GetMethod("IsIslandDestination", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { Land(), location, world, rules })!;
    }

    [Theory]
    [InlineData(8f, true)]     // on the land
    [InlineData(-6f, true)]    // the cell beside it
    [InlineData(-20f, true)]   // in the water, its edge on the land
    [InlineData(-31f, true)]   // the farthest its road's end is looked for
    [InlineData(-60f, false)]  // out at sea
    [InlineData(-104f, false)] // on a rock of its own
    [InlineData(-120f, false)] // beside that rock
    public void ANamedLocationIsOnTheIslandItsRoadEndsOn(float x, bool chosen) => Assert.Equal(chosen, Chosen(Port, x, Named));

    /// <summary>The choice runs before the footprint index is built over frames (LocationPrefabLevelling.PrimeFootprintSteps): it must not
    /// ask for it, which reads every location prefab of the world in one frame.</summary>
    [Fact]
    public void ChoosingAPortDoesNotBuildTheFootprintIndex()
    {
        int built = 0;
        RoadLocationProtection.Reset();
        RoadLocationProtection.Source = () => { built++; return new RoadLocationProtection.Footprint[0]; };
        try
        {
            Assert.True(Chosen(Port, -20f, Named));
            Assert.Equal(0, built);
        }
        finally { RoadLocationProtection.Source = null; RoadLocationProtection.Reset(); }
    }

    [Fact]
    public void ARegisteredLocationIsTreatedTheSame()
    {
        Assert.False(Chosen(Port, -20f, RoadRules.Plain));
        RoadNetworkGenerator.RegisterLocation(Port);
        try { Assert.True(Chosen(Port, -20f, RoadRules.Plain)); }
        finally { RoadNetworkGenerator.UnregisterLocation(Port); }
    }

    [Fact]
    public void AVanillaLocationIsOnTheIslandItsCentreIsOn()
    {
        Assert.True(Chosen("GoblinKing", 8f, Named));
        Assert.False(Chosen("GoblinKing", -20f, Named));
    }

    /// <summary>The whole generation, as a world's first load runs it: the port in the water gets a road that ends on dry ground at its
    /// edge, where RoadTravelApi's topology looks for one.</summary>
    [Fact]
    public void AGenerationBuildsARoadToAPortStandingInTheWater()
    {
        var world = new SyntheticWorld { HasRiver = false, HasMountain = false };
        float shore = 0f;
        while (RoadWater.OnLand(world, new Vector2(shore, 0f))) shore += 1f;
        var port = new Vector3(shore + 12f, 0f, 0f);
        Assert.True(world.GetHeight(port.x, port.z) < RoadWater.LandingFloor);
        _world.WithWorld(world);
        _world.WithZoneSystem();
        foreach (var (name, at, radius) in new[] { ("StartTemple", Vector3.zero, 25f), ("WoodVillage1", new Vector3(-220f, 0f, 150f), 18f), (Port, port, 20f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = radius },
                m_position = new Vector3(at.x, world.GetHeight(at.x, at.z), at.z),
            });
        _world.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        try
        {
            RoadNetworkGenerator.GenerateRoads(Named, force: true);
            var centre = new Vector2(port.x, port.z);
            float reach = RoadNetworkGenerator.ArrivalReach(centre, 20f);
            var near = RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => Vector2.Distance(p.p, centre) <= reach).ToList();
            Assert.NotEmpty(near);
            Assert.All(near, p => Assert.True(p.h >= RoadConstants.SeaLevel, $"the road stands in the sea at {p.p}: {p.h}"));
            // It stops at the port's edge, not in it.
            Assert.All(near, p => Assert.True(Vector2.Distance(p.p, centre) >= 20f, $"the road runs into the port at {p.p}"));
        }
        finally { RoadNetworkGenerator.Reset(); }
    }

    /// <summary>A port's roads stop at its painted ground, farther out than its radius (MWL_Port4: 28 m round a radius of 20). Another
    /// mod is told of that road end; a road stopping a path cell farther out than any road to it does is not one.</summary>
    [Theory]
    [InlineData(28.25f, 0f, true)]
    [InlineData(28.25f, 7.9f, true)]
    [InlineData(28.25f, 8.1f, false)]
    [InlineData(20f, 0f, true)]
    public void ARoadStoppingAtAPortsPaintedGroundIsItsRoadEnd(float painted, float past, bool told)
    {
        _world.WithWorld(new Shore());
        const float radius = 20f;
        Vector2 centre = new(0f, 0f);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(centre, painted) });
        try
        {
            float stop = RoadNetworkGenerator.KeepOutEdge(centre, radius, RoadConstants.RoadWidth) + past;
            List<RoadTopology.SourcePoint> road = Enumerable.Range(0, 30)
                .Select(i => new RoadTopology.SourcePoint(new Vector2(stop + i, 0f), 32f, RoadConstants.RoadWidth, true)).ToList();
            RoadTopology topology = RoadTopology.Build(1, RoadRide.Reach, road, new RoadTopology.SourceLink[0],
                new[] { new RoadTopology.SourceLocation(centre, RoadNetworkGenerator.RoadEndReach(centre, radius), true) });
            Assert.Equal(told, topology.TryGetLocationAccess(Vector3.zero, out _, out _, out _, out _));
        }
        finally { RoadLocationProtection.Reset(); }
    }
}
