using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class LocationWaysIn
{
    private static string Name(Way way) => FormattableString.Invariant(
        $"{(way.Approach != null ? "staircase" : "road")} ({way.Outer.x:F1}, {way.Outer.y:F1}) -> ({way.Inner.x:F1}, {way.Inner.y:F1})");

    /// <summary>
    /// The whole network's twins: every location with two ways in that arrive the same way (<see cref="SameWay"/>, the rule's own
    /// test), each pair once, with a line naming the location and both ways by their ends. Read over the network as it stands
    /// (its approach staircases, <see cref="RoadStairRuns.LocationOf"/>, and the roads recorded arriving as road), whether or
    /// not the rule was on: the invariant beside the staircase-end audit (StairEnds), which a gate holds at none.
    /// The one owner of ways into a location, and twin ways (docs/OWNERS.md).
    /// </summary>
    public static List<(Vector2 location, Way first, Way second, string line)> Twins()
    {
        var byLocation = new List<(Vector2 into, List<Way> ways)>();
        List<Way> At(Vector2 into)
        {
            foreach (var (at, ways) in byLocation) if ((at - into).sqrMagnitude < 1f) return ways;
            var added = new List<Way>();
            byLocation.Add((into, added));
            return added;
        }
        foreach (StairRun run in StairStructures.Runs)
            if (RoadStairRuns.LocationOf(run) is Vector2 into && Of(run, into) is Way w) At(into).Add(w);
        var view = CrossIslandReads.Capture();
        lock (s_roads)
            foreach (var (location, way, island) in s_roads)
                if (view.Sees(island)) At(RoadStairRuns.IntoTheLocation(location)).Add(way);
        var twins = new List<(Vector2, Way, Way, string)>();
        foreach (var (into, ways) in byLocation)
            for (int i = 0; i < ways.Count; i++)
                for (int j = i + 1; j < ways.Count; j++)
                    if (SameWay(ways[j], ways[i]))
                        twins.Add((into, ways[i], ways[j], FormattableString.Invariant(
                            $"[STAIRS] twin ways in at ({into.x:F1}, {into.y:F1}): {Name(ways[i])} and {Name(ways[j])} arrive the same way")));
        return twins;
    }
}
