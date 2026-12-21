using System.Linq;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public class NetworkEligibilityTests
{
    private static object Call(string name, params object[] args) => typeof(RoadNetworkGenerator)
        .GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;

    [Fact]
    public void RemovingConfiguredNameDoesNotLeaveItRegisteredOrRemoveApiNames()
    {
        var running = typeof(RoadNetworkGenerator).GetField("m_generationRules", BindingFlags.Static | BindingFlags.NonPublic)!;
        try
        {
            RoadNetworkGenerator.RegisterLocation("ApiFixture");
            // A run whose record names the location (the .cfg's CustomLocations at its entry), then the next run's, which does not.
            running.SetValue(null, RoadRules.Plain with { CustomLocations = LocationNames.Parse("ConfigFixture") });
            Assert.True((bool)Call("IsRoadLocation", "ConfigFixture", TestRecord.Current));
            running.SetValue(null, RoadRules.Plain);
            Assert.False((bool)Call("IsRoadLocation", "ConfigFixture", TestRecord.Current));
            Assert.True((bool)Call("IsRoadLocation", "ApiFixture", TestRecord.Current));
        }
        finally
        {
            RoadNetworkGenerator.UnregisterLocation("ApiFixture");
            running.SetValue(null, null);
        }
    }

    private sealed class AshWorld : WorldGenerator
    {
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.AshLands;
    }

    [Fact]
    public void ExcludedBiomeFiltersApiAndRequiredLocationsBeforeSelection()
    {
        using var scope = new ValheimWorldScope();
        try
        {
            var world = new AshWorld();
            scope.WithWorld(world);
            RoadNetworkGenerator.RegisterLocation("ApiAshFixture");
            // The API is how a content mod opts in; there is no prefix rule.
            RoadNetworkGenerator.RegisterLocation("MWL_Test");
            var island = new Island { Min=new Vector2(-10,-10), Max=new Vector2(10,10),
                CellSize=128, Cells=new() { new Vector2Int(0,0) } };
            var locations = new List<(string,Vector3,float)> {
                ("ApiAshFixture",Vector3.zero,1), ("MWL_Test",Vector3.zero,1), ("GoblinKing",Vector3.zero,1) };
            int Found(RoadRules rules) => locations.Count(p => (bool)Call("IsIslandDestination", island, p, world, rules));
            Assert.Equal(0, Found(RoadRules.Default));
            Assert.Equal(3, Found(RoadRules.Default with { ExcludedBiomes = 0 }));
        }
        finally { RoadNetworkGenerator.UnregisterLocation("ApiAshFixture"); RoadNetworkGenerator.UnregisterLocation("MWL_Test"); }
    }
}
