using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Which biome a point, a search cell, a location, a crossing, a line or a structure is in: the one owner every rule asks
/// (docs/OWNERS.md). A rule names its scope here and reads its values for that biome
/// from <see cref="RoadRules.For"/>; no other code asks the world for a biome. The scopes are different questions and stay
/// named apart:
/// <list type="bullet">
/// <item><see cref="At(WorldGenerator, Vector2)"/>: the game's biome at a point (WorldGenerator.GetBiome), the one source.</item>
/// <item><see cref="OfLocation"/>: a location's, at its centre.</item>
/// <item><see cref="LandOf"/>: an island's land in each biome (the equal spread of the island draw).</item>
/// <item><see cref="OfCrossing"/>: a crossing's, at the middle of its two shores.</item>
/// <item><see cref="AnyIn"/>: a line or stretch is in a biome where any of its points is.</item>
/// <item><see cref="Leans"/>: a structure is where at least <see cref="Share"/> of its places are.</item>
/// <item><see cref="GroundAt"/>: the biomes a point's ground is built from, and how much of each, as the game blends its
/// heights (a value that must change with the ground across a border, such as the earthwork faces' detail).</item>
/// </list>
/// The search reads its cells' biomes through its own cache (RoadTerrainSamples.Biome), each one <see cref="At(WorldGenerator, Vector2)"/>
/// at the cell's centre.
/// </summary>
public static class RoadBiome
{
    // The world's biome readers are banned at compile time outside this owner and the blend (BannedSymbols.txt): this is the one read.
#pragma warning disable RS0030
    /// <summary>The game's biome at a point: the one source every scope reads.</summary>
    public static Heightmap.Biome At(WorldGenerator world, float x, float z) => world.GetBiome(x, z);
#pragma warning restore RS0030

    /// <summary><see cref="At(WorldGenerator, float, float)"/> at <paramref name="p"/>.</summary>
    public static Heightmap.Biome At(WorldGenerator world, Vector2 p) => At(world, p.x, p.y);

    /// <summary><see cref="At(WorldGenerator, float, float)"/> at a position in the world (its x and z), on the game's world (as the
    /// game's own WorldGenerator.GetBiome(Vector3) reads it).</summary>
    public static Heightmap.Biome At(Vector3 position) => At(WorldGenerator.instance, position.x, position.z);

    /// <summary>The biomes the ground at <paramref name="p"/> is built from and their weights: the four corners of its heightmap,
    /// blended as the game's HeightmapBuilder blends their heights (<see cref="BiomeBlendedHeight.Ground"/>, the same weights
    /// the blended height uses). <paramref name="corners"/> memoises the corner biomes (null: the generation's open corner
    /// grid, else the world).</summary>
    internal static BiomeBlendedHeight.Ground GroundAt(WorldGenerator world, Vector2 p, BiomeBlendedHeight.Corners? corners) =>
        BiomeBlendedHeight.GroundAt(p.x, p.y, world, corners);

    /// <summary>A location's biome: the biome at its centre.</summary>
    public static Heightmap.Biome OfLocation(WorldGenerator world, Vector2 centre) => At(world, centre.x, centre.y);

    /// <summary>The biomes roads are built in: the island draw's equal spread keeps the chosen land about equal across those
    /// the rules allow (RoadNetworkSelection.SpreadBiomes).</summary>
    public static readonly IReadOnlyList<Heightmap.Biome> RoadBiomes = new[] {
        Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp,
        Heightmap.Biome.Mountain, Heightmap.Biome.Plains, Heightmap.Biome.Mistlands };

    /// <summary>How far apart, in the island's cells, <see cref="LandOf"/> reads the biome each way: one cell in this many
    /// squared stands for them all.</summary>
    internal const int IslandLandStride = 4;

    /// <summary>An island's land in each biome, square metres: <see cref="CellsOf"/> at <see cref="IslandLandStride"/>, each read
    /// standing for that many squared cells.</summary>
    public static Dictionary<Heightmap.Biome, double> LandOf(WorldGenerator world, Island island)
    {
        var land = new Dictionary<Heightmap.Biome, double>();
        double each = (double)island.CellSize * island.CellSize * IslandLandStride * IslandLandStride;
        foreach (KeyValuePair<Heightmap.Biome, int> read in CellsOf(world, island, IslandLandStride)) land[read.Key] = read.Value * each;
        return land;
    }

    /// <summary>How many of an island's cells read each biome: the biome at the centre of every <paramref name="stride"/>th cell each
    /// way of the island's cells (1: every cell), the one walk of an island's land by biome (<see cref="LandOf"/>, the start
    /// order's steepness, RoadNetworkGenerator.StartSteepness).</summary>
    public static Dictionary<Heightmap.Biome, int> CellsOf(WorldGenerator world, Island island, int stride)
    {
        var cells = new Dictionary<Heightmap.Biome, int>();
        foreach (Vector2Int cell in island.Cells)
        {
            if (cell.x % stride != 0 || cell.y % stride != 0) continue;
            Heightmap.Biome biome = At(world, island.CellToWorld(cell));
            cells[biome] = (cells.TryGetValue(biome, out int had) ? had : 0) + 1;
        }
        return cells;
    }

    /// <summary>A crossing's biome: the biome at the middle of its two shores (<paramref name="from"/> and <paramref name="to"/>).</summary>
    public static Heightmap.Biome OfCrossing(Vector2 from, Vector2 to, WorldGenerator world)
    {
        Vector2 center = (from + to) * 0.5f;
        return At(world, center.x, center.y);
    }

    /// <summary>Whether any of <paramref name="points"/> is in a biome <paramref name="pick"/> chooses: a line or stretch is in a
    /// biome where any point of it is.</summary>
    public static bool AnyIn(IEnumerable<Vector2> points, Func<Vector2, Heightmap.Biome> biomeAt, Func<Heightmap.Biome, bool> pick)
    {
        foreach (Vector2 p in points)
            if (pick(biomeAt(p))) return true;
        return false;
    }

    /// <summary>Share of a structure's places in a biome from which the structure is that biome's (<see cref="Leans"/>).</summary>
    public const float Share = 0.4f;

    /// <summary><paramref name="line"/> sampled every 2 m: the places a structure's line is judged at (<see cref="Leans"/>).</summary>
    public static List<Vector2> Samples(IReadOnlyList<Vector2> line)
    {
        var samples = new List<Vector2>();
        for (int i = 0; i < line.Count; i++)
        {
            Vector2 a = line[i], b = i + 1 < line.Count ? line[i + 1] : line[i];
            int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 2f));
            for (int k = 0; k < n; k++) samples.Add(Vector2.Lerp(a, b, k / (float)n));
            if (i + 1 >= line.Count) break;
        }
        return samples;
    }

    /// <summary>The one rule for a structure across a biome edge: it is where at least <see cref="Share"/> of
    /// <paramref name="places"/> stand where <paramref name="advanced"/> holds, so a structure on a boundary leans to the more
    /// advanced kit (black marble over stone, stone over wood).</summary>
    public static bool Leans(IReadOnlyList<Vector2> places, Func<float, float, Heightmap.Biome> biomeAt, Func<Heightmap.Biome, bool> advanced)
    {
        int count = 0;
        foreach (Vector2 p in places)
            if (advanced(biomeAt(p.x, p.y))) count++;
        return Leans(count, places.Count);
    }

    /// <summary><see cref="Leans(IReadOnlyList{Vector2}, Func{float, float, Heightmap.Biome}, Func{Heightmap.Biome, bool})"/> of
    /// <paramref name="line"/>'s <see cref="Samples"/>, read as they are walked: no list of them is made (a structure's kit is asked
    /// this for every bridge and staircase line a road's search prices).</summary>
    public static bool LeansAlong(IReadOnlyList<Vector2> line, Func<float, float, Heightmap.Biome> biomeAt, Func<Heightmap.Biome, bool> advanced)
    {
        int count = 0, places = 0;
        for (int i = 0; i < line.Count; i++)
        {
            Vector2 a = line[i], b = i + 1 < line.Count ? line[i + 1] : line[i];
            int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 2f));
            for (int k = 0; k < n; k++)
            {
                Vector2 p = Vector2.Lerp(a, b, k / (float)n);
                places++;
                if (advanced(biomeAt(p.x, p.y))) count++;
            }
            if (i + 1 >= line.Count) break;
        }
        return Leans(count, places);
    }

    /// <summary>Zero-allocation <see cref="LeansAlong(IReadOnlyList{Vector2}, Func{float, float, Heightmap.Biome}, Func{Heightmap.Biome, bool})"/>
    /// over a single segment from <paramref name="a"/> to <paramref name="b"/>.</summary>
    internal static bool LeansAlong(Vector2 a, Vector2 b, WorldGenerator world, Func<Heightmap.Biome, bool> advanced)
    {
        int count = 0;
        int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 2f));
        for (int k = 0; k < n; k++)
        {
            Vector2 p = Vector2.Lerp(a, b, k / (float)n);
            if (advanced(At(world, p.x, p.y))) count++;
        }
        if (advanced(At(world, b.x, b.y))) count++;
        return Leans(count, n + 1);
    }

    /// <summary>The share rule itself: <paramref name="count"/> of <paramref name="places"/> are enough.</summary>
    private static bool Leans(int count, int places) => places > 0 && count >= Share * places;

    /// <summary>How many of a segment's places (<see cref="LeansAlong(Vector2, Vector2, WorldGenerator, Func{Heightmap.Biome, bool})"/>'s)
    /// stand in each biome, read once: a crossing asked of several biome sets walks its line once.</summary>
    internal sealed class Tally
    {
        private readonly List<Heightmap.Biome> m_biomes = new(4);
        private readonly List<int> m_counts = new(4);

        /// <summary>How many places were read.</summary>
        public int Places { get; private set; }

        internal void Add(Heightmap.Biome biome)
        {
            Places++;
            int i = m_biomes.IndexOf(biome);
            if (i >= 0) m_counts[i]++;
            else { m_biomes.Add(biome); m_counts.Add(1); }
        }

        /// <summary>How many places stand in a biome of <paramref name="mask"/>.</summary>
        public int Count(Heightmap.Biome mask)
        {
            int count = 0;
            for (int i = 0; i < m_biomes.Count; i++)
                if ((m_biomes[i] & mask) != 0) count += m_counts[i];
            return count;
        }

        /// <summary>The share rule over the biomes of <paramref name="mask"/> (<see cref="LeansAlong(Vector2, Vector2, WorldGenerator, Func{Heightmap.Biome, bool})"/>).</summary>
        public bool LeansTo(Heightmap.Biome mask) => Leans(Count(mask), Places);

        /// <summary>The biome of <paramref name="mask"/> the most places stand in, a tie to the later in <see cref="LandBiomes"/>
        /// (the more advanced); <see cref="Heightmap.Biome.None"/> where none does.</summary>
        public Heightmap.Biome Most(Heightmap.Biome mask)
        {
            Heightmap.Biome best = Heightmap.Biome.None;
            int bestCount = 0;
            for (int i = 0; i < LandBiomes.Count; i++)
            {
                Heightmap.Biome b = LandBiomes[i];
                if ((mask & b) == 0) continue;
                int c = Count(b);
                if (c > 0 && c >= bestCount) { best = b; bestCount = c; }
            }
            return best;
        }
    }

    /// <summary>The <see cref="Tally"/> of the segment from <paramref name="a"/> to <paramref name="b"/>: the places
    /// <see cref="LeansAlong(Vector2, Vector2, WorldGenerator, Func{Heightmap.Biome, bool})"/> reads.</summary>
    internal static Tally TallyAlong(Vector2 a, Vector2 b, WorldGenerator world)
    {
        var tally = new Tally();
        int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 2f));
        for (int k = 0; k < n; k++)
        {
            Vector2 p = Vector2.Lerp(a, b, k / (float)n);
            tally.Add(At(world, p.x, p.y));
        }
        tally.Add(At(world, b.x, b.y));
        return tally;
    }

    /// <summary>Bitmask of every Valheim land biome.</summary>
    public const Heightmap.Biome AllLandBiomes =
        Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest | Heightmap.Biome.Swamp | Heightmap.Biome.Mountain
        | Heightmap.Biome.Plains | Heightmap.Biome.Mistlands | Heightmap.Biome.AshLands | Heightmap.Biome.DeepNorth;

    /// <summary>Every Valheim land biome in canonical progression order.</summary>
    public static readonly IReadOnlyList<Heightmap.Biome> LandBiomes = new[]
    {
        Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain,
        Heightmap.Biome.Plains, Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth,
    };

    /// <summary>Parses a single biome token (<c>"Meadows"</c>, <c>"BlackForest"</c>, ..., <c>"All"</c>) into its <see cref="Heightmap.Biome"/> mask.</summary>
    public static bool TryParseName(string raw, out Heightmap.Biome biome)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
        Heightmap.Biome? parsed = s switch
        {
            "all" or "any" => AllLandBiomes,
            "meadows" or "meadow" => Heightmap.Biome.Meadows,
            "blackforest" => Heightmap.Biome.BlackForest,
            "swamp" or "swamps" => Heightmap.Biome.Swamp,
            "mountain" or "mountains" => Heightmap.Biome.Mountain,
            "plains" or "plain" => Heightmap.Biome.Plains,
            "mistlands" or "mistland" => Heightmap.Biome.Mistlands,
            "ashlands" or "ashland" => Heightmap.Biome.AshLands,
            "deepnorth" => Heightmap.Biome.DeepNorth,
            _ => null,
        };
        if (parsed.HasValue) { biome = parsed.Value; return true; }
        biome = Heightmap.Biome.None;
        return false;
    }

    /// <summary>Returns the first canonical land biome present in <paramref name="mask"/> (or Meadows when <see cref="Heightmap.Biome.None"/>).</summary>
    public static Heightmap.Biome FirstLandBiome(Heightmap.Biome mask)
    {
        if (mask == Heightmap.Biome.None) return Heightmap.Biome.Meadows;
        for (int i = 0; i < LandBiomes.Count; i++)
            if ((mask & LandBiomes[i]) != 0) return LandBiomes[i];
        return Heightmap.Biome.Meadows;
    }
}
