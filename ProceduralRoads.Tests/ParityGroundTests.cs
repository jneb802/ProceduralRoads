using System;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The ground: the ground between the 1 m heightmap vertices is what
/// the game renders there (Heightmap.RebuildCollisionMesh's two triangles a cell, BuriedPieces.BetweenVertices over
/// HeightmapBuilder.Build's vertex heights), so the game-side planners and the offline ones read the same ground wherever
/// the offline world holds the game's vertices: a 1 m dump of the blended ground (the gp overlay's blended_height, ValheimCLI
/// #990) answering every corner biome, bilinear between its nodes as CsvWorld is.
/// </summary>
public class ParityGroundTests
{
    /// <summary>The game side: two biomes with their own rough noise (a 0.7 m wavelength among others, so the noise between
    /// vertices is not the mesh), a Black Forest strip across a Meadows world so heightmaps straddle a border.</summary>
    private sealed class NoiseWorld : WorldGenerator
    {
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx > 40f && wx < 150f ? Heightmap.Biome.BlackForest : Heightmap.Biome.Meadows;
        public override float GetBiomeHeight(Heightmap.Biome biome, float wx, float wy, out Color mask, bool preGeneration = false, bool riverPreDN = true)
        {
            mask = default;
            float h = 30f + 4f * Mathf.Sin(wx * 0.05f) + 3f * Mathf.Cos(wy * 0.07f) + 0.6f * Mathf.Sin(wx * 9f + wy * 7f);
            return biome == Heightmap.Biome.BlackForest ? h + 6f + 1.5f * Mathf.Sin(wx * 1.3f - wy * 2.1f) : h;
        }
        public override float GetHeight(float wx, float wy) => GetBiomeHeight(GetBiome(wx, wy), wx, wy, out _);
    }

    /// <summary>The offline side: the game's blended ground dumped at every whole metre over a window, answered for every biome,
    /// bilinear between nodes (CsvWorld.Sample).</summary>
    private sealed class DumpWorld : WorldGenerator
    {
        private readonly int m_x0, m_z0, m_n;
        private readonly float[] m_h;
        public DumpWorld(WorldGenerator game, int x0, int z0, int n)
        {
            m_x0 = x0; m_z0 = z0; m_n = n;
            m_h = new float[n * n];
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                    m_h[k * n + i] = BiomeBlendedHeight.GetBlendedHeight(x0 + i, z0 + k, game);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx > 40f && wx < 150f ? Heightmap.Biome.BlackForest : Heightmap.Biome.Meadows;
        public override float GetBiomeHeight(Heightmap.Biome biome, float wx, float wy, out Color mask, bool preGeneration = false, bool riverPreDN = true)
        {
            mask = default;
            float fx = wx - m_x0, fz = wy - m_z0;
            int i = Mathf.Clamp(Mathf.FloorToInt(fx), 0, m_n - 2), k = Mathf.Clamp(Mathf.FloorToInt(fz), 0, m_n - 2);
            float tx = fx - i, tz = fz - k;
            float a = Mathf.Lerp(m_h[k * m_n + i], m_h[k * m_n + i + 1], tx);
            float b = Mathf.Lerp(m_h[(k + 1) * m_n + i], m_h[(k + 1) * m_n + i + 1], tx);
            return Mathf.Lerp(a, b, tz);
        }
        public override float GetHeight(float wx, float wy) => GetBiomeHeight(default, wx, wy, out _);
    }

    private static Vector2[] Points()
    {
        var random = new System.Random(19);
        var points = new Vector2[600];
        // Inside a window over the Meadows/Black Forest border (a zone corner at x = 32, 96, ...), never on a vertex.
        for (int n = 0; n < points.Length; n++)
            points[n] = new Vector2(10f + (float)random.NextDouble() * 170f, -60f + (float)random.NextDouble() * 170f);
        return points;
    }

    [Fact]
    public void TheOfflineGroundIsTheGamesBetweenVertices()
    {
        var game = new NoiseWorld();
        var offline = new DumpWorld(game, 0, -70, 200);
        float worst = 0f;
        foreach (Vector2 p in Points())
        {
            float inGame = NaturalGround.ForSearch(p.x, p.y, game), inDump = NaturalGround.ForSearch(p.x, p.y, offline);
            worst = Mathf.Max(worst, Mathf.Abs(inGame - inDump));
            // ... and it is the mesh the game renders over its vertices (the stairs' lattice reads the same: RoadStairRuns.GroundAt).
            float mesh = BuriedPieces.MeshHeight(p.x, p.y, (i, k) => NaturalGround.ForLevelling(i, k, game));
            Assert.Equal(mesh, inGame, 4);
        }
        Assert.True(worst < 1e-3f, $"offline and game ground differ by {worst} m between vertices");
    }

    /// <summary>Two flat biomes, Meadows west of x = 64 and Black Forest east of it, so the heightmap of zone (64, 0) blends them.</summary>
    private sealed class BorderWorld : WorldGenerator
    {
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx < 64f ? Heightmap.Biome.Meadows : Heightmap.Biome.BlackForest;
        public override float GetBiomeHeight(Heightmap.Biome biome, float wx, float wy, out Color mask, bool preGeneration = false, bool riverPreDN = true)
        {
            mask = default;
            return biome == Heightmap.Biome.Meadows ? 31.37f : 46.113f;
        }
        public override float GetHeight(float wx, float wy) => GetBiomeHeight(GetBiome(wx, wy), wx, wy, out _);
    }

    /// <summary>A blended vertex is HeightmapBuilder.Build's own arithmetic to the bit (DUtils.SmoothStep and
    /// DUtils.Lerp: doubles, rounded where the game rounds), the same under the game's runtime and this one; proven on world
    /// dumps against the game (48.8 M vertices, 100 % bit-exact).</summary>
    [Fact]
    public void ABlendedVertexIsTheGamesArithmetic()
    {
        var world = new BorderWorld();
        for (int l = 0; l <= 64; l += 3)
        {
            // Zone (64, 0)'s heightmap runs 32..96; its west corners are Meadows, its east ones Black Forest.
            float x = 32f + l, z = 10f;
            float n = (float)((double)l / 64.0);
            float t = (float)((double)n * n * (3.0 - 2.0 * n));
            float Lerp(float a, float b, float u) => u <= 0f ? a : u >= 1f ? b : (float)((double)a * (1.0 - u) + (double)b * u);
            float bottom = Lerp(31.37f, 46.113f, t), top = Lerp(31.37f, 46.113f, t);
            float tz = (float)((double)(float)((double)(10f + 32f) / 64.0) * (float)((double)(10f + 32f) / 64.0) * (3.0 - 2.0 * (float)((double)(10f + 32f) / 64.0)));
            float expected = Lerp(bottom, top, tz);
            Assert.Equal(FloatBits.ToInt(expected), FloatBits.ToInt(BiomeBlendedHeight.GetBlendedHeight(x, z, world)));
        }
    }
}
