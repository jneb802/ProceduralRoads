using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// One stretch that cannot get a staircase does not strip its road of every other staircase (no
/// collateral). Each failing stretch is closed to stairs in turn and the road searched again with stairs open everywhere
/// else; it is never searched again without stairs.
/// </summary>
public class StairCollateralTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>A scarp of 1.2 from 40 to 49.6 (no road climbs it; its rim at x = 8, on a search cell line), a 50 m bench, then a long slope of 0.5 to 73.6 (to x = 108, on a cell line) a road
    /// climbs in switchbacks. Sea past 200 m.</summary>
    private sealed class TwoFaceWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Mathf.Clamp(wx * 1.2f, 0f, 9.6f) + Mathf.Clamp((wx - 60f) * 0.5f, 0f, 24f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    public StairCollateralTests() => RoadNetworkGenerator.Reset();

    public void Dispose()
    {
        RoadRules.AmbientForTests = RoadRules.Ambient with { MaxStairSpan = 250f };
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    [Fact]
    public void AStretchThatCannotGetStairsLeavesTheRoadItsOtherStaircases()
    {
        // The long slope's staircase is never laid (longer than a staircase is laid); the scarp's is.
        var rules = RoadRules.Plain with { BendRadius = 24f, MaxStairSpan = 24f };
        var world = new TwoFaceWorld();
        _scope.WithWorld(world);
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, new RoadPathfinder(world, rules) { TerrainVarianceThreshold = 1000f, Meander = 0f });
        RoadRules.AmbientForTests = RoadRules.Ambient with { MaxStairSpan = 24f };
        // The road climbs the slope in switchbacks: its bends are the bend owner's (RoadSwitchbacks.Shape), as the mod lays them.

        bool built = RoadNetworkGenerator.GenerateRoad(new Vector2(-60f, 0f), 0f, new Vector2(140f, 0f), 0f, 4f, rules, "two faces");

        Assert.True(built, RoadSpatialGrid.LastRefusal ?? "not built");
        Assert.Contains(StairStructures.Runs, r => r.Pieces.Any(p => p.Position.x > 0f && p.Position.x < 12f));
        Assert.DoesNotContain(StairStructures.Runs, r => r.Pieces.Any(p => p.Position.x > 62f));
    }

    /// <summary>A long slope of 0.5 a road climbs in switchbacks, flats either side. Sea past 200 m.</summary>
    private sealed class SlopeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f ? 0f : 40f + Mathf.Clamp(wx * 0.5f, 0f, 24f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>Where no stretch can get its staircase, the road, after closing them in turn, is searched once as a plain
    /// road before it is refused (a last-resort plain road): a routing fallback, within the grade cap.</summary>
    [Fact]
    public void ARoadWhoseStaircasesNeverLayIsSearchedOnceAsAPlainRoad()
    {
        // Stairs cost the search nothing, so it buys them across the whole slope; none is ever laid.
        var rules = RoadRules.Plain with { BendRadius = 24f, MaxStairSpan = 1f };
        var world = new SlopeWorld();
        _scope.WithWorld(world);
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, new RoadPathfinder(world, rules) { TerrainVarianceThreshold = 1000f, Meander = 0f, StairCostFixed = 0f, StairCostPerMeterClimbed = 0f });
        RoadRules.AmbientForTests = RoadRules.Ambient with { MaxStairSpan = 1f };
        // The road climbs the slope in switchbacks: its bends are the bend owner's (RoadSwitchbacks.Shape), as the mod lays them.

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-60f, 0f), 0f, new Vector2(100f, 0f), 0f, 4f, rules, "slope"), "not built");
        Assert.Empty(StairStructures.Runs);
    }
}
