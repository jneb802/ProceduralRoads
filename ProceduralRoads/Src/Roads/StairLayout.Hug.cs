using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Staircases that hug the slope where their biome says so
/// (RoadRules.HugsSlope: the Mountains and the Mistlands). The
/// values are RoadRules' (one place, beside the globals); this reads them for a point of a staircase, its biome read once a
/// 2 m cell (<see cref="BiomeAt"/>). A flight off a structure's deck never hugs.
/// </summary>
public static partial class StairLayout
{
    [ThreadStatic] private static GenerationCache<long, Heightmap.Biome>? t_biomes;

    /// <summary>The biome a staircase's piece at <paramref name="p"/> is in: the generation's world's at the middle of its 2 m cell
    /// (one reading a cell, kept on the thread for that world), BiomeForTests' in a test, none without a world.</summary>
    internal static Heightmap.Biome BiomeAt(Vector2 p)
    {
#if ROADS_TESTS
        if (BiomeForTests != null) return BiomeForTests(p.x, p.y);
#endif
        WorldGenerator? world = RoadNetworkGenerator.GenerationWorld;
        if (world == null) return Heightmap.Biome.None;
        var biomes = t_biomes ??= new GenerationCache<long, Heightmap.Biome>("biomes", 1 << 18, CacheEviction.ClearAll, 40);
        biomes.Enter(0, world);
        int cx = Mathf.FloorToInt(p.x / PieceRun), cz = Mathf.FloorToInt(p.y / PieceRun);
        long key = ((long)cx << 32) ^ (uint)cz;
        if (!biomes.TryGet(key, out Heightmap.Biome biome))
            biomes.Set(key, biome = RoadBiome.At(world, (cx + 0.5f) * PieceRun, (cz + 0.5f) * PieceRun));
        return biome;
    }

    /// <summary>Whether a staircase's piece at <paramref name="p"/> is priced to hug the slope: a staircase on land
    /// only, never a flight off a structure's deck (<see cref="OffADeck"/>).</summary>
    private static bool HugsAt(Vector2 p) => !OffADeck && RoadRules.HugPricedIn(BiomeAt(p));

    /// <summary>The factor on digging's price at <paramref name="p"/> (RoadRules.HugShapeFactor where it hugs).</summary>
    private static float HugShapeShare(Vector2 p) => HugsAt(p) ? RoadRules.HugShapeFactor : 1f;

    /// <summary>The footprints the approach being searched on this thread is held off shaping in (the
    /// terrain writer's own rule, RoadLocationProtection.Contains: it leaves a footprint's ground to its location), null when no
    /// approach that hugs is being searched. Its battered faces are kept out of them too (<see cref="Face"/>).</summary>
    [ThreadStatic] private static Func<Vector2, float, bool>? t_hugApproach;

    /// <summary>The footprints an approach from <paramref name="from"/> to <paramref name="to"/>,
    /// searched to <paramref name="maxBuried"/>, is held off shaping in where it hugs the slope (kept off earthwork, an end in a
    /// biome that hugs, RoadRules.HugsSlope); null for any other search.</summary>
    private static Func<Vector2, float, bool>? HugApproachFootprint(Vector2 from, Vector2 to, float maxBuried) =>
        maxBuried < StairCover.RoadStaircase && (HugsSlopeAt(from) || HugsSlopeAt(to)) ? HugFootprint : null;

    /// <summary>The footprint test an approach that hugs is held to, a cut at a point to a height (the
    /// writer's line, RoadLocationProtection.KeepsGround(Vector2, float)); tests may stand another in.</summary>
    internal static Func<Vector2, float, bool> HugFootprint = RoadLocationProtection.KeepsGround;

    /// <summary>Whether staircases at <paramref name="p"/> hug the slope (RoadRules.HugsSlope of its biome).</summary>
    internal static bool HugsSlopeAt(Vector2 p) => RoadRules.For(BiomeAt(p)).HugsSlope;

    /// <summary>Whether a row set off from <paramref name="start"/> along <paramref name="dir"/>, its half
    /// width <paramref name="half"/>, stands in a footprint by its middle or any corner: where its cut (<see cref="CutBelowSurface"/>
    /// under its walk, from <paramref name="height"/> rising <paramref name="rise"/>) would go into the ground the writer keeps
    /// (RoadLocationProtection.KeepsGround(Vector2, float): over a kept rock, under its real top).</summary>
    private static bool InFootprint(Func<Vector2, float, bool> footprint, Vector2 start, Vector2 dir, Vector2 right, float half,
        float height, float rise)
    {
        Vector2 far = start + dir * PieceRun;
        float near = height - CutBelowSurface, beyond = near + rise;
        return footprint(start + dir * (PieceRun / 2f), near + rise / 2f) || footprint(start + right * half, near)
            || footprint(start - right * half, near) || footprint(far + right * half, beyond) || footprint(far - right * half, beyond);
    }

}
