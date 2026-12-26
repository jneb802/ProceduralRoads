using System;
using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>A road searched again once the zones it goes round are others (NetworkCutoff.PlanningStamp: land explored while an island is
/// built) is searched from the start, not on from the search made before.</summary>
public sealed class SearchRoundZonesTests : IDisposable
{
    private readonly ValheimWorldScope _world = new();
    public SearchRoundZonesTests() { RoadLocationProtection.Reset(); RoadLocationProtection.Source = null; RoadSpatialGrid.Clear(); RoadPathfinder.t_leastResumed = 1; }
    public void Dispose() { RoadPathfinder.t_leastResumed = null; RoadLocationProtection.Reset(); RoadSpatialGrid.Clear(); _world.Dispose(); }

    [Fact]
    public void ARoadSearchedAgainGoesRoundAZoneExploredSinceItsLastSearch()
    {
        Vector2 from = new(-400f, 100f), to = new(-100f, -300f);
        var world = new SyntheticWorld { HasRiver = true, HasMountain = true };
        List<Vector2>? Search(RoadPathfinder f) => f.FindPathBetween(new[] { (from, 0f) }, new[] { (to, 0f) }, from, to);
        var again = new RoadPathfinder(world, RoadRules.Plain) { RemembersSearches = true };
        List<Vector2> before = Search(again)!;
        Vector2s Zone(Vector2 p) => ZoneSystem.GetZone(new Vector3(p.x, 0f, p.y));
        Vector2s explored = Zone(before[before.Count / 2]);
        Assert.False(explored == Zone(from) || explored == Zone(to));
        using (NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { explored }, 0f))
        {
            var afresh = new RoadPathfinder(world, RoadRules.Plain);
            List<Vector2> round = Search(afresh)!;
            Assert.DoesNotContain(round, p => Zone(p) == explored);
            Assert.Equal(round, Search(again));
            Assert.Equal(afresh.LastPathCost, again.LastPathCost);
        }
        Assert.Equal(before, Search(again));
    }
}
