using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Destination and island selection. Contains no game lifecycle or retained caches.</summary>
public static class RoadNetworkSelection
{
    /// <summary>Roughly how many sub-areas an island's destinations are spread over; the actual
    /// number depends on the island's shape.</summary>
    public const int TargetSubAreas = 9;

    /// <summary>
    /// Which islands get roads (docs/OWNERS.md): <paramref name="percentage"/> of the world's islands, with the starter island
    /// (<paramref name="starter"/>, if it has an eligible destination) guaranteed inside the share, and the remaining slots drawn
    /// without replacement by the world <paramref name="seed"/> weighted by <see cref="Weight"/> among islands that can fill
    /// <see cref="MinimumDestinationsPerIsland"/> (falling back to any island with eligible destinations only on a tiny world where
    /// none fills the floor). An island matching <paramref name="mustInclude"/> (the RequiredLocations setting) is added past the
    /// share in rank order. Zero percent opts out completely, including the starter island and required locations.
    /// <paramref name="mode"/> (<see cref="RoadRules.IslandSelection"/>) orders the draw only: the seeded weighted draw or the
    /// largest first, either one alone or kept in balance across <paramref name="spreadOver"/> by each island's land in them
    /// (<paramref name="landIn"/>, square metres; <see cref="Spread"/>). How many islands is the percentage's, whatever the mode.
    /// </summary>
    public static List<Island> Islands(IReadOnlyList<Island> islands,
        Func<Island, int> contentCount, int percentage, int seed = 0,
        Func<Island, bool>? mustInclude = null, Island? starter = null,
        IslandSelectionMode mode = IslandSelectionMode.Random, Func<Island, Heightmap.Biome, double>? landIn = null,
        IReadOnlyList<Heightmap.Biome>? spreadOver = null)
    {
        // Zero is a real opt-out, including the starter island and required destinations.
        if (percentage <= 0 || islands.Count == 0) return new List<Island>();
        int count = Math.Max(1, Mathf.RoundToInt(islands.Count * Math.Min(100, percentage) / 100f));
        // An island that can fill the budget's floor, and the rank order (most destinations, then largest, then by place).
        bool FillsFloor(Island i) => contentCount(i) >= MinimumDestinationsPerIsland && Weight(i.ApproxArea) > 0;
        IOrderedEnumerable<Island> ByRank(IEnumerable<Island> some) =>
            some.OrderByDescending(contentCount).ThenByDescending(i => i.ApproxArea).ThenBy(i => i.Id);
        var selected = new List<Island>();
        // The starter island is guaranteed roads (counted toward the share) whenever it has an eligible destination.
        if (starter != null && islands.Contains(starter) && contentCount(starter) > 0)
            selected.Add(starter);

        int remaining = Math.Max(0, count - selected.Count);
        if (remaining > 0)
        {
            // Drawn among islands that can fill the budget's floor, weighted by the budget's own weight (Weight): a seeded
            // weighted draw without replacement (largest log(u) / weight first), keyed by the island's place, not its detection
            // order. On a tiny/synthetic world where no island fills the floor, fall back to islands with eligible destinations.
            bool anyFillsFloor = islands.Any(FillsFloor);
            var pool = islands.Where(i => !selected.Contains(i) && (anyFillsFloor
                ? FillsFloor(i)
                : contentCount(i) > 0)).ToList();
            bool largestFirst = mode is IslandSelectionMode.LargestFirst or IslandSelectionMode.LargestFirstBiomeEqualSpread;
            var drawn = (largestFirst
                ? pool.OrderByDescending(i => i.ApproxArea).ThenBy(i => i.Id)
                : anyFillsFloor || pool.All(i => Weight(i.ApproxArea) > 0)
                ? pool.OrderByDescending(i => Math.Log(IslandDrawValue(seed, i)) / Weight(i.ApproxArea)).ThenBy(i => i.Id)
                : ByRank(pool)).ToList();
            bool spread = mode is IslandSelectionMode.RandomBiomeEqualSpread or IslandSelectionMode.LargestFirstBiomeEqualSpread;
            selected.AddRange(spread && landIn != null
                ? Spread(drawn, selected, remaining, spreadOver ?? RoadBiome.RoadBiomes, landIn)
                : drawn.Take(remaining));
        }

        // Bosses and quests are protected inside selected islands, not a reason to add more islands.
        // A place the RequiredLocations setting names is the one reason to add an island past the share, in rank order.
        if (mustInclude != null)
            foreach (Island island in ByRank(islands.Where(i => !selected.Contains(i) && mustInclude(i))))
                selected.Add(island);
        return selected;
    }

    /// <summary>The road biomes an equal spread (<see cref="Spread"/>) balances under <paramref name="rules"/>:
    /// <see cref="RoadBiome.RoadBiomes"/> it allows (<see cref="RoadRules.Allows"/>).</summary>
    public static IReadOnlyList<Heightmap.Biome> SpreadBiomes(RoadRules rules) => RoadBiome.RoadBiomes.Where(rules.Allows).ToList();

    /// <summary>How many of the mode's next islands each pick of the equal spread (<see cref="Spread"/>) chooses among: few
    /// enough that the seed (the random mode) or the size (the largest-first mode) still decides most of the set, enough to
    /// find an island whose land fills the biomes still short. Measured on a 75-island world against 3 and 8.</summary>
    internal const int SpreadWindow = 5;

    /// <summary>The equal spread (<see cref="IslandSelectionMode.RandomBiomeEqualSpread"/>,
    /// <see cref="IslandSelectionMode.LargestFirstBiomeEqualSpread"/>): <paramref name="count"/> islands of
    /// <paramref name="ordered"/> (the mode's order) so the land chosen, with <paramref name="already"/>'s (the starter island),
    /// is about equal in each of <paramref name="biomes"/>. Every island counts with its whole land mix:
    /// each pick looks at the next <see cref="SpreadWindow"/> islands, in order, that bring the chosen land nearer equal
    /// (or the next ones whatever they do, when none would) and takes the one that brings it nearest (<see cref="Concentration"/>
    /// lowest), the first in order on a tie. A biome with no land left gives its share to the others; islands with no land in
    /// any of them come last, in order, so the count is the same as without the spread.</summary>
    internal static List<Island> Spread(IReadOnlyList<Island> ordered, IReadOnlyList<Island> already, int count,
        IReadOnlyList<Heightmap.Biome> biomes, Func<Island, Heightmap.Biome, double> landIn)
    {
        var picked = new List<Island>();
        if (count <= 0) return picked;
        var chosen = biomes.Select(b => already.Sum(i => landIn(i, b))).ToArray();
        var rest = new List<(Island island, double[] land)>();
        var none = new List<Island>();
        foreach (Island island in ordered)
        {
            double[] land = biomes.Select(b => landIn(island, b)).ToArray();
            if (land.Sum() > 0) rest.Add((island, land)); else none.Add(island);
        }
        while (picked.Count < count && rest.Count > 0)
        {
            double now = Concentration(chosen, null);
            int best = Nearest(true);
            if (best < 0) best = Nearest(false);
            (Island island, double[] land) = rest[best];
            rest.RemoveAt(best);
            picked.Add(island);
            for (int b = 0; b < chosen.Length; b++) chosen[b] += land[b];

            int Nearest(bool nearerOnly)
            {
                int nearest = -1, seen = 0;
                double nearestAfter = 0;
                for (int k = 0; k < rest.Count && seen < SpreadWindow; k++)
                {
                    double after = Concentration(chosen, rest[k].land);
                    if (nearerOnly && !(after < now)) continue;
                    seen++;
                    if (nearest < 0 || after < nearestAfter) { nearest = k; nearestAfter = after; }
                }
                return nearest;
            }
        }
        picked.AddRange(none.Take(count - picked.Count));
        return picked;
    }

    /// <summary>How unequal the land <paramref name="chosen"/> (plus <paramref name="added"/>) is across the spread's biomes: the
    /// sum of each biome's share squared, one over the number of biomes when all are equal, one when all of it is in one biome;
    /// infinite when no land is chosen, so any island brings it nearer equal.</summary>
    private static double Concentration(double[] chosen, double[]? added)
    {
        double sum = 0, squares = 0;
        for (int b = 0; b < chosen.Length; b++)
        {
            double land = chosen[b] + (added?[b] ?? 0);
            sum += land; squares += land * land;
        }
        return sum > 0 ? squares / (sum * sum) : double.PositiveInfinity;
    }

    /// <summary>Each selected island keeps this quota even when the combined minimum exceeds the world target.</summary>
    public const int MinimumDestinationsPerIsland = 4;

    internal static long MinimumQuotaTotal(int islands) => (long)islands * MinimumDestinationsPerIsland;

    /// <summary>How an island's land weighs in its share of the world budget: its area to this power. Below one, a large island
    /// gets fewer destinations per square kilometre than a small one, so one continent does not take most of the budget from
    /// the other islands.</summary>
    public const double AreaWeightExponent = 0.75;

    /// <summary>An island's weight in the world budget's sharing (<see cref="AreaWeightExponent"/>), in square kilometres.</summary>
    public static double Weight(float area) => Math.Pow(Math.Max(0, area) / 1_000_000d, AreaWeightExponent);

    /// <summary>Destinations an island earns from the world's destination budget (Roads.WorldDestinationBudget,
    /// <see cref="RoadRules.WorldDestinationBudget"/>): <see cref="MinimumDestinationsPerIsland"/>, plus its
    /// share by <see cref="Weight"/> of what the floors of the <paramref name="islands"/> selected for roads leave
    /// (<paramref name="sharedWeight"/> is their weight, <see cref="Shared"/>), rounded independently. Required locations may exceed this
    /// quota and a shortage of candidates may leave it unfilled (<see cref="Destinations"/>). The one owner of how many destinations an island gets (docs/OWNERS.md).</summary>
    public static int Quota(float area, double sharedWeight, int islands, int budget)
    {
        double rest = Math.Max(0, budget - MinimumQuotaTotal(Math.Max(1, islands)));
        double share = sharedWeight > 0 ? rest * Weight(area) / sharedWeight : 0;
        return MinimumDestinationsPerIsland + (int)Math.Round(share, MidpointRounding.AwayFromZero);
    }

    /// <summary>The islands the world budget is shared over and their weight: the islands a whole-world generation selects for
    /// roads (<see cref="Islands"/>), and an island generated on its own if it is not one of them, so one island gets the same
    /// quota alone as in the whole world.</summary>
    public static (double weight, int islands) Shared(IEnumerable<Island> worldSelection, IEnumerable<Island> generated)
    {
        var all = worldSelection.Union(generated).ToList();
        return (all.Sum(i => Weight(i.ApproxArea)), all.Count);
    }

    public static List<(string name, Vector3 position, float radius)> Destinations(
        List<(string name, Vector3 position, float radius)> candidates, int quota, float area,
        Func<string, int> priority, Func<string, bool> required, int seed)
    {
        // Stable input makes the seeded draw independent of location enumeration order.
        var ordered = candidates.OrderBy(c => c.position.x).ThenBy(c => c.position.z)
            .ThenBy(c => c.name, StringComparer.Ordinal).ToList();
        var selected = ordered.Where(c => required(c.name)).ToList();
        var optional = ordered.Where(c => !required(c.name)).ToList();
        int room = Math.Max(0, quota - selected.Count);
        Spread(selected, optional, room, area, priority, seed);
        return selected;
    }

    /// <summary>
    /// Replacements for destinations that ended unreached, by the same rule as <see cref="Destinations"/>: up to
    /// <paramref name="count"/> more of <paramref name="candidates"/>, spread over the same sub-areas (the ones with the fewest
    /// of <paramref name="kept"/>, the destinations still standing, first) and drawn within each the same way. A candidate
    /// <paramref name="excluded"/> (already chosen or tried) is never drawn. Returns only the new ones.
    /// </summary>
    public static List<(string name, Vector3 position, float radius)> Replacements(
        List<(string name, Vector3 position, float radius)> candidates, IReadOnlyList<(string name, Vector3 position, float radius)> kept,
        Func<(string name, Vector3 position, float radius), bool> excluded, int count, float area,
        Func<string, int> priority, int seed)
    {
        var selected = new List<(string name, Vector3 position, float radius)>(kept);
        if (count <= 0) return new List<(string name, Vector3 position, float radius)>();
        var optional = candidates.Where(c => !excluded(c)).OrderBy(c => c.position.x).ThenBy(c => c.position.z)
            .ThenBy(c => c.name, StringComparer.Ordinal).ToList();
        Spread(selected, optional, count, area, priority, seed);
        return selected.GetRange(kept.Count, selected.Count - kept.Count);
    }

    /// <summary>Adds up to <paramref name="room"/> of <paramref name="optional"/> to <paramref name="selected"/>: spread over an
    /// island's sub-areas, those with the fewest already selected first, and drawn within each (<see cref="Draw"/>).</summary>
    private static void Spread(List<(string name, Vector3 position, float radius)> selected,
        List<(string name, Vector3 position, float radius)> optional, int room, float area,
        Func<string, int> priority, int seed)
    {
        if (room >= optional.Count) { selected.AddRange(optional); return; }
        if (room == 0) return;

        float side = area > 0 ? Mathf.Sqrt(area / TargetSubAreas) : 0;
        if (side <= 0)
        {
            selected.AddRange(Draw(optional, room, priority, seed));
            return;
        }
        (int, int) Cell(Vector3 p) => (Mathf.FloorToInt(p.x / side), Mathf.FloorToInt(p.z / side));
        var buckets = optional.GroupBy(c => Cell(c.position)).ToDictionary(g => g.Key, g => g.ToList());
        // Start in the richest sub-area, then visit the farthest from those already visited.
        var pool = buckets.Keys.OrderByDescending(k => buckets[k].Count)
            .ThenBy(k => k.Item1).ThenBy(k => k.Item2).ToList();
        var keys = new List<(int, int)>();
        while (pool.Count > 0)
        {
            int best = 0;
            if (keys.Count > 0)
            {
                double bestDistance = -1;
                for (int i = 0; i < pool.Count; i++)
                {
                    double nearest = keys.Min(k => SquaredDistance(k, pool[i]));
                    if (nearest > bestDistance) { bestDistance = nearest; best = i; }
                }
            }
            keys.Add(pool[best]); pool.RemoveAt(best);
        }
        var turns = keys.Select(k => selected.Count(c => Cell(c.position) == k)).ToArray();
        var grants = new int[keys.Count];
        while (room > 0)
        {
            int best = -1;
            for (int i = 0; i < keys.Count; i++)
                if (grants[i] < buckets[keys[i]].Count && (best < 0 || turns[i] < turns[best])) best = i;
            if (best < 0) break;
            turns[best]++; grants[best]++; room--;
        }
        for (int i = 0; i < keys.Count; i++)
            selected.AddRange(Draw(buckets[keys[i]], grants[i], priority, seed));
    }

    private static double SquaredDistance((int, int) a, (int, int) b)
    {
        double x = (double)a.Item1 - b.Item1, z = (double)a.Item2 - b.Item2;
        return x * x + z * z;
    }

    /// <summary>How strongly a destination's priority weighs in the draw (its weight is the priority to this power).</summary>
    private const double WeightExponent = 2;
    /// <summary>The distance, metres, over which a destination's weight falls by e from the nearest already drawn: the spread.</summary>
    private const double DistanceScale = 200;

    private static List<(string name, Vector3 position, float radius)> Draw(
        List<(string name, Vector3 position, float radius)> candidates, int count,
        Func<string, int> priority, int seed)
    {
        var result = new List<(string name, Vector3 position, float radius)>();
        var pool = new List<(string name, Vector3 position, float radius)>(candidates);
        while (result.Count < count && pool.Count > 0)
        {
            int best = 0;
            double bestScore = double.NegativeInfinity;
            for (int i = 0; i < pool.Count; i++)
            {
                double nearest = result.Count == 0 ? 0 : result.Min(p => Vector3.Distance(p.position, pool[i].position));
                double logWeight = WeightExponent * Math.Log(Math.Max(1, priority(pool[i].name)))
                    - nearest / DistanceScale;
                double u = DrawValue(unchecked(seed + result.Count * 7919), pool[i].position, pool[i].name);
                // Equivalent weighted-key ranking in log space, avoiding underflow at long distances.
                double score = logWeight - Math.Log(-Math.Log(u));
                if (score > bestScore) { bestScore = score; best = i; }
            }
            result.Add(pool[best]); pool.RemoveAt(best);
        }
        return result;
    }

    private static double IslandDrawValue(int seed, Island island) =>
        DrawValue(unchecked(seed * 31 + 104729), new Vector3(island.Min.x, 0, island.Min.y), "island");

    private static double DrawValue(int seed, Vector3 position, string name)
    {
        unchecked
        {
            uint hash = 2166136261u;
            foreach (char c in name) hash = (hash ^ c) * 16777619u;
            // By the zone the location stands in (a location is placed well inside its zone, one to a zone),
            // not its rounded metre: a position read back at 0.1 m (a dump of the world) rounds differently from
            // the game's float, and drew other destinations than the game's on the same world.
            hash = (hash ^ (uint)RoadConstants.ZoneIndex(position.x)) * 16777619u;
            hash = (hash ^ (uint)RoadConstants.ZoneIndex(position.z)) * 16777619u;
            hash = (hash ^ (uint)seed) * 16777619u;
            hash ^= hash >> 15;
            return Math.Max(1e-6, Math.Min(1 - 1e-6, (hash % 1000003u) / 1000003d));
        }
    }
}

/// <summary>Which islands fill the share of islands that get roads (Roads.IslandSelectionMode, <see cref="RoadRules.IslandSelection"/>;
/// <see cref="RoadNetworkSelection.Islands"/>). Every mode keeps the starter island, the number of islands and the world's
/// destination budget; it orders the draw only.</summary>
public enum IslandSelectionMode
{
    /// <summary>Drawn by the world seed, weighted by island land (<see cref="RoadNetworkSelection.Weight"/>).</summary>
    Random,
    /// <summary>The largest islands first.</summary>
    LargestFirst,
    /// <summary>Drawn as <see cref="Random"/>, keeping the chosen land about equal across the road biomes
    /// (<see cref="RoadNetworkSelection.Spread"/>).</summary>
    RandomBiomeEqualSpread,
    /// <summary>The largest first, keeping the chosen land about equal across the road biomes
    /// (<see cref="RoadNetworkSelection.Spread"/>).</summary>
    LargestFirstBiomeEqualSpread,
}
