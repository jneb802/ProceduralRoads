using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

public class NetworkSelectionTests
{
    private static (string name, Vector3 position, float radius) Location(string name, float x, float z = 0)
        => (name, new Vector3(x, 0, z), 5);
    private static List<(string name, Vector3 position, float radius)> Choose(
        List<(string name, Vector3 position, float radius)> locations, int quota, int seed = 1,
        float area = 0) => RoadNetworkSelection.Destinations(
            locations, quota, area, name => name.StartsWith("high") ? 80 : 30,
            name => name.StartsWith("required"), seed);


    /// <summary>The draw does not change when the locations' positions are read to 0.1 m, as an offline world
    /// carries them: rounded to the metre, 4815.48 (the game's float) and 4815.5 (the dump) drew different
    /// places.</summary>
    [Fact]
    public void TheDrawIsTheSameForPositionsReadToATenthOfAMetre()
    {
        var locations = Enumerable.Range(0, 40).Select(i => Location(i % 3 == 0 ? "high" : "low", i * 97f + 0.48f, (i * 53) % 700 + 0.46f)).ToList();
        var dumped = locations.Select(p => (p.name, new Vector3(Mathf.Round(p.position.x * 10f) / 10f, 0, Mathf.Round(p.position.z * 10f) / 10f), p.radius)).ToList();
        foreach (int seed in new[] { 1, 301358575 })
            Assert.Equal(Choose(locations, 9, seed).Select(p => Mathf.FloorToInt(p.position.x)),
                Choose(dumped, 9, seed).Select(p => Mathf.FloorToInt(p.position.x)));
    }

    [Fact]
    public void ExclusionsApplyToBiomeFlags()
    {
        var rules = RoadRules.Default;
        Assert.False(rules.Allows(Heightmap.Biome.AshLands));
        Assert.False(rules.Allows(Heightmap.Biome.DeepNorth | Heightmap.Biome.Meadows));
        Assert.True(rules.Allows(Heightmap.Biome.Meadows));
        Assert.True((rules with { ExcludedBiomes = 0 }).Allows(Heightmap.Biome.AshLands));
    }

    [Fact]
    public void IslandPercentageIsRespectedAndZeroRemainsOff()
    {
        var islands = new[] {
            new Island { Id=1, ApproxArea=1_000_000, Min=new Vector2(0, 0) },
            new Island { Id=2, ApproxArea=100_000, Min=new Vector2(2000, 0) },
            new Island { Id=3, ApproxArea=10_000_000, Min=new Vector2(4000, 0) } };
        Assert.Equal(new[] { 1 }, RoadNetworkSelection.Islands(islands,
            i => i.Id == 1 ? 10 : 1, 33, seed: 1234).Select(i => i.Id));
        Assert.Empty(RoadNetworkSelection.Islands(islands, _ => 10, 0, seed: 1234));
        // Tiny/synthetic world where no island fills the floor: still selects by percentage.
        Assert.Single(RoadNetworkSelection.Islands(islands, _ => 1, 33, seed: 1234));
        Assert.Equal(3, RoadNetworkSelection.Islands(islands, _ => 1, 100, seed: 1234).Count);
    }

    /// <summary>The starter island is guaranteed roads whenever it has an eligible destination, counts toward the share, is never
    /// duplicated, and respects zero opt-out.</summary>
    [Fact]
    public void StarterIslandIsAlwaysIncludedAndCountsTowardTheShare()
    {
        var islands = Enumerable.Range(1, 20).Select(i => new Island {
            Id = i, ApproxArea = i == 1 ? 100_000f : 4_000_000f, Min = new Vector2(i * 1000f, -i * 700f) }).ToList();
        var starter = islands[0];
        // Even tiny with 1 eligible destination (below floor), starter is guaranteed and counts toward the 25% share (5 islands).
        foreach (int seed in new[] { 1, 42, 999, 12345 })
        {
            var picked = RoadNetworkSelection.Islands(islands, i => i == starter ? 1 : 20, 25, seed: seed, starter: starter);
            Assert.Equal(5, picked.Count);
            Assert.Contains(starter, picked);
            Assert.Equal(5, picked.Distinct().Count());
        }
        // Starter with 0 eligible destinations does not waste a slot.
        var emptyStarter = RoadNetworkSelection.Islands(islands, i => i == starter ? 0 : 20, 25, seed: 1234, starter: starter);
        Assert.Equal(5, emptyStarter.Count);
        Assert.DoesNotContain(starter, emptyStarter);
        // Zero opt-out still disables roads on the starter island too.
        Assert.Empty(RoadNetworkSelection.Islands(islands, _ => 20, 0, seed: 1234, starter: starter));
    }

    /// <summary>A place the RequiredLocations setting names gives its island roads past the share, in rank order; zero is
    /// still off.</summary>
    [Fact]
    public void AnIslandHoldingAConfiguredRequiredPlaceIsAddedPastTheShare()
    {
        var islands = new[] {
            new Island { Id=1, ApproxArea=1_000_000, Min=new Vector2(0, 0) },
            new Island { Id=2, ApproxArea=100_000, Min=new Vector2(2000, 0) },
            new Island { Id=3, ApproxArea=10_000_000, Min=new Vector2(4000, 0) } };
        Assert.Equal(new[] { 1, 2 }, RoadNetworkSelection.Islands(islands,
            i => i.Id == 1 ? 10 : 1, 33, seed: 1234, mustInclude: i => i.Id == 2).Select(i => i.Id));
        // Already selected (drawn or starter): not added twice.
        Assert.Equal(new[] { 1 }, RoadNetworkSelection.Islands(islands,
            i => i.Id == 1 ? 10 : 1, 33, seed: 1234, mustInclude: i => i.Id == 1, starter: islands[0]).Select(i => i.Id));
        Assert.Empty(RoadNetworkSelection.Islands(islands, _ => 10, 0, seed: 1234, mustInclude: _ => true, starter: islands[0]));
    }

    /// <summary>The islands are drawn by default, seeded by the world, among those whose candidates fill the budget's floor, at
    /// the percentage's count; the same seed draws the same islands whatever order they are found in, and small islands are drawn
    /// too.</summary>
    [Fact]
    public void DrawnIslandsAreSeededAmongThoseThatFillTheFloor()
    {
        var islands = Enumerable.Range(1, 40).Select(i => new Island {
            Id = i, ApproxArea = (i % 8 + 1) * 500_000f, Min = new Vector2(i * 1000f, -i * 700f) }).ToList();
        int Content(Island i) => i.Id % 5 == 0 ? RoadNetworkSelection.MinimumDestinationsPerIsland - 1 : 20;
        var drawn = RoadNetworkSelection.Islands(islands, Content, 25, seed: 1234);
        Assert.Equal(10, drawn.Count);
        Assert.All(drawn, i => Assert.True(Content(i) >= RoadNetworkSelection.MinimumDestinationsPerIsland));
        var again = RoadNetworkSelection.Islands(Enumerable.Reverse(islands).ToList(), Content, 25, seed: 1234);
        Assert.Equal(drawn.Select(i => i.Id).OrderBy(i => i), again.Select(i => i.Id).OrderBy(i => i));
        var other = RoadNetworkSelection.Islands(islands, Content, 25, seed: 99);
        Assert.NotEqual(drawn.Select(i => i.Id).OrderBy(i => i), other.Select(i => i.Id).OrderBy(i => i));
        // Not simply the largest: the ranking by content would take ten of the 0.5..4 km² islands by size alone.
        Assert.Contains(drawn, i => i.ApproxArea <= 2_000_000f);
        // Never more than can fill the floor.
        Assert.Equal(islands.Count(i => Content(i) >= RoadNetworkSelection.MinimumDestinationsPerIsland),
            RoadNetworkSelection.Islands(islands, Content, 100, seed: 1234).Count);
    }

    // The world budget: a floor for every island selected for roads, then any remainder shared by land.
    private const int Floor = RoadNetworkSelection.MinimumDestinationsPerIsland;
    private static double W(float area) => RoadNetworkSelection.Weight(area);

    [Fact]
    public void QuotaIsTheFloorPlusTheIslandsShareOfWhatTheFloorsLeave()
    {
        // Two equal islands halve what is left after both floors.
        Assert.Equal(Floor + (100 - 2 * Floor) / 2, RoadNetworkSelection.Quota(3_000_000, 2 * W(3_000_000), 2, 100));
        // Alone, an island takes the whole budget.
        Assert.Equal(300, RoadNetworkSelection.Quota(10_000_000, W(10_000_000), 1, 300));
    }

    [Theory]
    [InlineData(25, 50, 100)]
    [InlineData(68, 272, 272)]
    [InlineData(69, 272, 276)]
    [InlineData(3, 50, 51)] // Three equal shares round up.
    [InlineData(3, 52, 51)] // Three equal shares round down.
    public void WorldTargetPreservesSelectedIslandsAndRoundsEachShare(int count, int target, int expected)
    {
        var islands = Enumerable.Range(1, count).Select(id => new Island { Id = id, ApproxArea = 1_000_000 }).ToList();
        var selected = RoadNetworkSelection.Islands(islands, _ => 20, 100, starter: islands[0]);
        var shared = RoadNetworkSelection.Shared(selected, selected);
        Assert.Equal(count, shared.islands);
        Assert.Equal(expected, selected.Sum(i => RoadNetworkSelection.Quota(i.ApproxArea, shared.weight, shared.islands, target)));
    }

    [Fact]
    public void LandWeightedQuotasApproximateTheTargetWhenTheFloorsFit()
    {
        // A continent world and a vanilla-size one: the same total, each share rounded.
        foreach (float[] areas in new[] {
            new float[] { 36_600_000, 5_600_000, 3_500_000, 2_000_000, 1_000_000, 500_000, 300_000 },
            new float[] { 5_400_000, 5_300_000, 4_700_000, 3_000_000, 2_000_000, 1_500_000, 1_000_000 } })
        {
            double shared = areas.Sum(W);
            int total = areas.Sum(a => RoadNetworkSelection.Quota(a, shared, areas.Length, 272));
            Assert.InRange(total, 272 - areas.Length / 2, 272 + areas.Length / 2);
        }
    }

    [Fact]
    public void ALargerIslandGetsMoreButNoMorePerSquareKilometre()
    {
        float[] areas = { 36_600_000, 5_600_000, 1_000_000 };
        double shared = areas.Sum(W);
        int[] q = areas.Select(a => RoadNetworkSelection.Quota(a, shared, areas.Length, 272)).ToArray();
        Assert.True(q[0] > q[1] && q[1] > q[2]);
        Assert.True(q[0] / 36.6 <= q[1] / 5.6 && q[1] / 5.6 <= q[2] / 1.0);
    }

    // A tiny island, or a budget the floors use up, still gets the floor.
    [Theory]
    [InlineData(0, 100.0, 25, 272)]
    [InlineData(10_000, 100.0, 25, 272)]
    [InlineData(1_000_000, 0.0, 25, 272)]
    [InlineData(5_000_000, 10.0, 200, 272)]
    public void QuotaKeepsTheFloor(float area, double sharedWeight, int islands, int budget) =>
        Assert.Equal(Floor, RoadNetworkSelection.Quota(area, sharedWeight, islands, budget));

    [Fact]
    public void AnIslandsCandidatesAreTheLastCeilingOnItsQuota()
    {
        var locations = new List<(string, Vector3, float)> { Location("a",0), Location("b",100), Location("c",200) };
        int quota = RoadNetworkSelection.Quota(10_000_000, W(10_000_000), 1, 300);
        Assert.Equal(300, quota);
        Assert.Equal(3, Choose(locations, quota, area: 10_000_000).Count);
    }

    // One island generated alone shares the budget over the same islands as in the whole world.
    [Fact]
    public void AnIslandAloneSharesTheBudgetOverTheWorldSelection()
    {
        var a = new Island { Id = 1, ApproxArea = 4_000_000 };
        var b = new Island { Id = 2, ApproxArea = 6_000_000 };
        var c = new Island { Id = 3, ApproxArea = 1_000_000 };
        var world = new List<Island> { a, b };
        Assert.Equal((W(4_000_000) + W(6_000_000), 2), RoadNetworkSelection.Shared(world, world));
        Assert.Equal((W(4_000_000) + W(6_000_000), 2), RoadNetworkSelection.Shared(world, new[] { b }));
        // An island the world selection left out is counted with it.
        Assert.Equal((W(4_000_000) + W(6_000_000) + W(1_000_000), 3), RoadNetworkSelection.Shared(world, new[] { c }));
    }

    [Fact]
    public void RequiredLocationsConsumeSlotsAndMayExceedBudget()
    {
        var locations = new List<(string, Vector3, float)> {
            Location("required1",0), Location("required2",100), Location("low",200), Location("high",300) };
        Assert.Equal(2, Choose(locations, 1).Count);
        Assert.All(Choose(locations, 2), p => Assert.StartsWith("required", p.name));
        Assert.Equal(3, Choose(locations, 3).Count);
    }

    [Fact]
    public void RequiredLocationsUseTheirSubAreaTurnWithoutGrantingExtraOptionalSlots()
    {
        var locations = new List<(string, Vector3, float)> {
            Location("required",10), Location("near",20), Location("far",210) };
        var selected = Choose(locations, 2, area: 90000);
        Assert.Equal(new[] { "required", "far" }, selected.Select(p => p.name));
    }

    [Fact]
    public void SpreadingIncludesSparseDistantArea()
    {
        var locations = Enumerable.Range(0,20).Select(i => Location("high"+i,i)).ToList();
        locations.Add(Location("far",210));
        var selected = Choose(locations, 2, area: 90000);
        Assert.Equal(2, selected.Count);
        Assert.Contains(selected, p => p.name == "far");
    }

    [Fact]
    public void DrawIsStableAcrossInputOrderAndDoesNotDuplicate()
    {
        var locations = Enumerable.Range(0,30).Select(i => Location("location"+i,i*60)).ToList();
        var chosen = Choose(locations, 12, seed: 123, area: 900000);
        locations.Reverse();
        Assert.Equal(chosen, Choose(locations, 12, seed: 123, area: 900000));
        Assert.Equal(12, chosen.Select(p => p.name).Distinct().Count());
    }

    [Fact]
    public void WeightedDrawCanChooseLowerPriorityAndChangesWithSeed()
    {
        var locations = new List<(string, Vector3, float)> { Location("high",0), Location("low",1) };
        var results = Enumerable.Range(0,1000).Select(seed => Choose(locations,1,seed)[0].name).ToHashSet();
        Assert.Contains("high", results);
        Assert.Contains("low", results);
    }
}
