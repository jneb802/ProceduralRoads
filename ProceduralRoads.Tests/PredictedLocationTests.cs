using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A Location the game does not turn, with one flat round its centre (a boss's entrance, a simple custom Location), is not placed
/// before its roads: its ground is predicted (<see cref="PlacedLocations.Predictable"/>) and it is made ready from that ground
/// (PlacedLocations.PrepareSteps, PrepareOne), so the one placed approach owner (RoadNetworkGenerator.PlanLocationEnds) lays its
/// landing and its way in, as for a Location placed first.
/// </summary>
public class PredictedLocationTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>The synthetic island, every piece of land in the Meadows.</summary>
    private sealed class MeadowsWorld : SyntheticWorld
    {
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false)
        {
            Heightmap.Biome biome = base.GetBiome(x, z, oceanLevel, waterAlwaysOcean);
            return biome == Heightmap.Biome.Ocean ? biome : Heightmap.Biome.Meadows;
        }
    }

    /// <summary>A boss's entrance (its name carries RoadRules.BossEntranceMatch: reached only on its own landing), registered
    /// as a custom Location, never turned by the game.</summary>
    private const string Entrance = "FixtureBossEntrance";
    private static readonly Vector2 EntranceAt = new(-220f, 150f);
    private const float EntranceRadius = 10f;
    /// <summary>Its levelling: one flat 8 m round its centre at the centre's height, smoothed out to 14 m.</summary>
    private static readonly IReadOnlyList<LevelOp> Flat = new[] { new LevelOp(0f, 0f, 0f, 8f, false, 14f, 3f) };

    private MeadowsWorld SetUp()
    {
        var world = new MeadowsWorld { HasRiver = false, HasMountain = false };
        _scope.WithWorld(world);
        _scope.WithZoneSystem();
        var zones = ZoneSystem.instance!;
        foreach (var (name, x, z, radius) in new[] { ("StartTemple", 0f, 0f, 25f), (Entrance, EntranceAt.x, EntranceAt.y, EntranceRadius) })
            TestLocations.Add(zones, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation
                {
                    m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = radius,
                    m_slopeRotation = false, m_randomRotation = false,
                },
                m_position = new Vector3(x, world.GetHeight(x, z), z),
            });
        LocationLevelling.Source = c => Vector2.Distance(c, EntranceAt) < 0.5f ? Flat : null;
        _scope.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.RegisterLocation(Entrance);
        PlacedLocations.Reset();
        return world;
    }

    public void Dispose()
    {
        RoadNetworkGenerator.UnregisterLocation(Entrance);
        LocationLevelling.Source = null;
        PlacedLocations.Reset();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    /// <summary>While the game is played a location's prefab is loaded behind it: frames pass until it is in, it is held while it is
    /// read, and let go after, the read failing or the preparation given up too. Under a loading screen, or run in one go, it is read
    /// at once.</summary>
    [Fact]
    public void APrefabIsLoadedBehindTheGameBeforeItIsRead()
    {
        int held = 0, frames = 0, heldAsRead = -1;
        var was = LocationPrefabLevelling.LoadBehind;
        LocationPrefabLevelling.LoadBehind = (_, _) => { held++; return (() => frames < 3, () => held--); };
        RoadPreparation Reading(bool playing, Action read) =>
            new(p => LocationPrefabLevelling.ReadLoaded(EntranceAt, p, levellingOnly: false, read)) { WhilePlaying = playing };
        try
        {
            using (var paced = Reading(true, () => heldAsRead = held))
                while (!paced.Advance()) { Assert.Equal(-1, heldAsRead); frames++; }
            Assert.Equal((3, 1, 0), (frames, heldAsRead, held));

            foreach (bool playing in new[] { false, true })
            {
                (frames, heldAsRead) = (0, -1);
                using var atOnce = Reading(playing, () => heldAsRead = held);
                if (playing) atOnce.Drain(); else Assert.True(atOnce.Advance());
                Assert.Equal((0, 0), (heldAsRead, held));
            }

            frames = 3;
            using (var failing = Reading(true, () => throw new InvalidOperationException("unreadable")))
                Assert.Throws<InvalidOperationException>(() => failing.Advance());
            Assert.Equal(0, held);

            frames = 0;
            using (var givenUp = Reading(true, () => { }))
            {
                Assert.False(givenUp.Advance());
                Assert.Equal(1, held);
            }
            Assert.Equal(0, held);
        }
        finally { LocationPrefabLevelling.LoadBehind = was; }
    }

    /// <summary>Making the destinations ready reads one destination a step (PlacedLocations.PrepareSteps): each may read its prefab
    /// and build its predicted ground, and a queue prepared again while the game plays has a frame between them.</summary>
    [Fact]
    public void OneDestinationIsPredictedAStep()
    {
        MeadowsWorld world = SetUp();
        var asked = new HashSet<Vector2>();
        LocationLevelling.Source = c => { asked.Add(c); return Vector2.Distance(c, EntranceAt) < 0.5f ? Flat : null; };
        var zones = ZoneSystem.instance!;
        var destinations = new List<Vector2> { EntranceAt };
        for (int i = 0; i < 3; i++)
        {
            var at = new Vector3(-220f + 70f * i, 0f, 240f);
            destinations.Add(new Vector2(at.x, at.z));
            TestLocations.Add(zones, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(Entrance), m_exteriorRadius = EntranceRadius },
                m_position = at,
            });
        }
        using var preparation = new RoadPreparation(p => PlacedLocations.PrepareSteps((x, z) => world.GetHeight(x, z), p, world, RoadRules.Default, destinations));
        RoadPreparation.CheckpointsPerTickForTests = 1;
        int all = 0;
        try
        {
            bool done = false;
            while (!done)
            {
                asked.Clear();
                done = preparation.Advance();
                Assert.InRange(asked.Count, 0, 1);
                all += asked.Count;
            }
        }
        finally { RoadPreparation.CheckpointsPerTickForTests = int.MaxValue; }
        Assert.True(all >= destinations.Count);
        Assert.True(PlacedLocations.TryGetReady(EntranceAt, out _));
    }

    /// <summary>
    /// A predicted (unplaced) boss entrance gets its landing and its way in from the placed owner on its predicted ground: not
    /// placed first, it is made ready from the ground its levelling is predicted to leave (no record of its placing before the
    /// generation), and the network arrives level with its landing, so it is reached.
    /// </summary>
    [Fact]
    public void APredictedBossEntranceGetsItsLandingAndWayInFromThePlacedOwnerOnPredictedGround()
    {
        MeadowsWorld world = SetUp();
        ZoneSystem.LocationInstance instance = ZoneSystem.instance!.m_locationInstances[ZoneSystem.GetZone(new Vector3(EntranceAt.x, 0f, EntranceAt.y))];
        Assert.False(PlacedLocations.PlacesFirst(instance, world));
        Assert.False(PlacedLocations.TryGetReady(EntranceAt, out _));

        RoadNetworkGenerator.GenerateRoads(RoadRules.Plain, force: true);

        Assert.True(RoadNetworkGenerator.RoadsAvailable);
        // Made ready from its predicted ground by the one preparation: its own landing round its centre, at its root.
        Assert.True(PlacedLocations.TryGetReady(EntranceAt, out PlacedLocation predicted), "not made ready from its predicted ground");
        Assert.Equal(Entrance, predicted.Record.Prefab);
        Assert.True(PlacedLocations.Predictable(EntranceAt, Entrance, predicted.Record.Root, predicted.Record.Ops, TestRecord.Current));
        Assert.Equal(predicted.Record.Root, predicted.Ground(EntranceAt.x, EntranceAt.y), 2);
        // Reached on its landing, level with it.
        Assert.True(RoadNetworkGenerator.Reached(new Vector3(EntranceAt.x, 0f, EntranceAt.y), EntranceRadius, TestRecord.Current, Entrance), "not reached");
        int connected = (int)typeof(RoadNetworkGenerator).GetField("m_destinationsConnected", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        Assert.True(connected >= 1, $"{connected} destination(s) connected");
        Assert.True(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(EntranceAt.x, 0f, EntranceAt.y), 30f).Any(p => p.IsRoad)
            || StairStructures.PiecesNear(new Vector3(EntranceAt.x, 0f, EntranceAt.y), 30f).Count > 0, "no way in near its landing");
    }
}
