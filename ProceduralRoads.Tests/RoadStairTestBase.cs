using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;
using Valheim.Testing;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>Shared world fixtures and pathfinder setup for road staircase tests.</summary>
public abstract class RoadStairTestBase : IDisposable
{
    protected readonly ValheimWorldScope _scope = new();
    /// <summary>Flat ground at 40 m west of x = 0 and at 40 + Rise east of
    /// x = Rise / Grade, joined by a face of <see cref="Grade"/>: too steep
    /// for road even across it (a knight's move along it climbs Grade / 2.24).
    /// Sea beyond |x|, |y| = 200.</summary>
    protected sealed class ScarpWorld : WorldGenerator
    {
        public float Grade = 1.2f;
        /// <summary>28.8 m: the face ends at x = 24, on a search cell line, so the flight's last step reaches the rim. At 24 m
        /// it ends mid-cell (x = 20) and the climb's last step crosses the rim (<see cref="AFlightUnderASharpRimItsRoadCouldClimbOnFromStaysUnderTheRim"/>).</summary>
        public float Rise = 9.6f;
        public Heightmap.Biome Biome = Heightmap.Biome.Mountain;

        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return 40f + Mathf.Clamp(wx * Grade, 0f, Rise);
        }

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => 77;
    }

    /// <summary>A ridge (or a gully) along z: a flat top (or floor) 2 * Flat wide (8 m), faces
    /// of Slope (1.2) rising Rise (24 m) either side, flats beyond, sea past 200 m. A crest
    /// narrower than a pathfinding cell would be stepped over as level ground. A top wider than a rest is crossed by road
    /// between the two staircases (<see cref="ARidgeWithATopWiderThanARestIsCrossedAsStaircaseRoadStaircase"/>).</summary>
    protected sealed class RidgeWorld : WorldGenerator
    {
        public bool Gully;
        /// <summary>Half the flat top's (or floor's) width, metres.</summary>
        public float Flat = 4f;
        /// <summary>The faces' height (m) and slope (rise over run).</summary>
        public float Rise = 12f, Slope = 1.2f;
        /// <summary>The whole world's biome: the Mountains, or the Deep North (the Mountains' stair price, no mid-road staircases,
        /// RoadRules.MidRoadStairs) where the subject is the ridge's crossing, not where the search enters a staircase.</summary>
        public Heightmap.Biome Biome = Heightmap.Biome.Mountain;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            float bump = Mathf.Clamp(Rise - (Mathf.Abs(wx) - Flat) * Slope, 0f, Rise);
            return Gully ? 40f + Rise - bump : 40f + bump;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override int GetSeed() => 77;
    }

    protected readonly ScarpWorld _world = new();

    protected RoadStairTestBase()
    {
        _scope.WithWorld(_world);
        RoadNetworkGenerator.Reset();
    }

    public void Dispose()
    {
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    protected static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, pathfinder);

    protected RoadPathfinder Finder(bool stairs) =>
        new(_world, RoadRules.Plain) { Stairs = stairs, TerrainVarianceThreshold = 1000f, Meander = 0f };
}
