using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>An island's planner root (RoadConnectionPlanner.Connect, <c>rooted</c>): only the spawn's island is rooted at the
/// spawn; every other island's tree starts from a destination.</summary>
public class IslandRootTests
{
    private static RoadConnectionPlanner.Location P(string name, float x) => new(name, new Vector3(x, 0, 0), 0);

    /// <summary>A non-spawn island (not rooted) builds no road ending at index 0, the root's slot: it is never priced or built,
    /// and the tree starts from a destination.</summary>
    [Fact]
    public void ANonSpawnIslandBuildsNoRoadEndingAtTheRootSlot()
    {
        var priced = new List<string>(); var built = new List<string>();
        RoadConnectionPlanner.Connect(new[] { P("root", 0), P("a", 100), P("boss", 200), P("c", 300) },
            (a, b) => { lock (priced) priced.Add(a.Name + "-" + b.Name); return Mathf.Abs(a.Position.x - b.Position.x); },
            (a, b) => { built.Add(a.Name + "-" + b.Name); return true; },
            _ => false, name => name == "boss" ? 100 : 1, (_, _) => { }, rooted: false);
        Assert.DoesNotContain(priced, p => p.Contains("root"));
        Assert.DoesNotContain(built, p => p.Contains("root"));
        // The root is the location the rule for one with no priced edge takes: highest priority, then index.
        Assert.Equal(new[] { "boss-a", "boss-c" }, built);
    }
}
