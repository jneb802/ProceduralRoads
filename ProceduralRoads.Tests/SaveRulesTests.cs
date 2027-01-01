using System;
using System.IO;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The settings a load lays a network with are saved with it: the terrain
/// writer's (shore squeeze and fill, batter, fill spread, face variation, flat core, paint), a viaduct's raise share, its least
/// pier and the ship lane. A generation's record is the network's (<see cref="RoadNetworkPersistence.NetworkGenerated"/>); a load
/// reads the values saved with it (<see cref="RoadRules.ReadWriter"/>), never the config's (<see cref="RoadRules.OfNetwork"/>).
/// </summary>
public sealed class SaveRulesTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly RoadRules? _config = RoadRules.AmbientForTests;

    public void Dispose()
    {
        RoadRules.AmbientForTests = _config;
        RoadNetworkGenerator.Reset();
        RoadNetworkPersistence.Reset();
        _scope.Dispose();
    }

    /// <summary>Every saved value set off its default, so a value the record drops or swaps reads back wrong.</summary>
    private static readonly RoadRules Changed = RoadRules.Default with
    {
        FaceNoise = 0.7f, FaceWidthVariation = 0.11f, FillSpread = 1.3f, FlatCoreRatio = 0.8f, SqueezeCorridor = 9f, ShoreFillDepth = 1.4f,
        CullFarPoints = false, PaintBelow = 0.35f, PaintFace = 1.2f, BatterPerMetre = 1.7f, BatterThreshold = 2.6f, BatterMaxExtra = 3.1f,
        ViaductRaiseShare = 0.3f, MinViaductPier = 10.5f, DeepWaterLanes = false, Weathered = false,
    };

    [Fact]
    public void TheLoadTimeSettingsReadBackAsSaved()
    {
        Assert.Equal(Changed, RoadRules.ReadWriter(RoadRules.SerializeWriter(Changed)));
        Assert.Equal(RoadRules.Default, RoadRules.ReadWriter(RoadRules.SerializeWriter(RoadRules.Default)));
        // A setting the record does not hold is the default's, not the record saved's.
        Assert.Equal(RoadRules.Default.TurnWeight, RoadRules.ReadWriter(RoadRules.SerializeWriter(RoadRules.Default with { TurnWeight = 9f }))!.TurnWeight);
    }

    /// <summary>The clutter settings are saved with the network only while clutter is on. Off, whatever the other clutter
    /// settings are, the record is byte for byte the one a network saves with clutter at its defaults, and reads back with
    /// clutter off; on, every clutter setting reads back as saved. Clutter never changes how a network is laid.</summary>
    [Fact]
    public void TheClutterSettingsAreSavedOnlyWhileClutterIsOn()
    {
        RoadRules offButSet = Changed with
        {
            Clutter = RoadClutterConfig.Default with
            {
                Density = ClutterDensity.Rich, AllowArches = true, AllowLights = true, AllowSigns = false, DisabledIds = "vanilla.milepost_wood",
            },
        };
        Assert.Equal(RoadRules.SerializeWriter(Changed), RoadRules.SerializeWriter(offButSet));
        Assert.Equal(RoadClutterConfig.Default, RoadRules.ReadWriter(RoadRules.SerializeWriter(offButSet))!.Clutter);

        RoadRules on = offButSet with { Clutter = offButSet.Clutter with { Enabled = true } };
        Assert.Equal(on, RoadRules.ReadWriter(RoadRules.SerializeWriter(on)));
        Assert.True(Changed.LaysTheSame(on));
        byte[] saved = RoadRules.SerializeWriter(on);
        Assert.ThrowsAny<Exception>(() => RoadRules.ReadWriter(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Take(saved, saved.Length - 1))));
        byte[] density = (byte[])saved.Clone();
        BitConverter.GetBytes(99).CopyTo(density, RoadRules.SerializeWriter(Changed).Length + 1);
        Assert.Throws<InvalidDataException>(() => RoadRules.ReadWriter(density));
    }

    [Fact]
    public void NoRecordIsReadAsNoneAndARecordOfAnotherFormatOrLengthIsRefused()
    {
        Assert.Null(RoadRules.ReadWriter(null));
        Assert.Null(RoadRules.ReadWriter(Array.Empty<byte>()));
        byte[] saved = RoadRules.SerializeWriter(Changed);
        byte[] other = (byte[])saved.Clone();
        BitConverter.GetBytes(RoadRules.WriterFormat + 1).CopyTo(other, 0);
        Assert.Throws<InvalidDataException>(() => RoadRules.ReadWriter(other));
        byte[] longer = new byte[saved.Length + 1];
        saved.CopyTo(longer, 0);
        Assert.Throws<InvalidDataException>(() => RoadRules.ReadWriter(longer));
        Assert.ThrowsAny<Exception>(() => RoadRules.ReadWriter(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Take(saved, saved.Length - 1))));
        byte[] negative = (byte[])saved.Clone();
        BitConverter.GetBytes(-1f).CopyTo(negative, 4);
        Assert.Throws<InvalidDataException>(() => RoadRules.ReadWriter(negative));
    }

    /// <summary>Structures.Weathered is a generation setting saved with the network: the generation reads it from the .cfg, the
    /// record saves it, a load reads it back, and a run that adds to the network (road_regen_islands, the manual road commands)
    /// lays its structures with the network's wear whatever the .cfg says now. With no network record, the .cfg's (a first
    /// generation); a network saved without one (a 1.x world) is laid with the ambient record's (weathered by default).</summary>
    [Fact]
    public void TheStructureWearIsTheNetworksNotTheConfigsOnceANetworkExists()
    {
        using var config = new TestConfig();
        ProceduralRoadsPlugin.WeatheredStructures.Value = false;
        RoadRules generated = RoadRules.FromConfig();
        Assert.False(generated.Weathered);
        Assert.False(generated.WithTheNetworksWear().Weathered);

        RoadNetworkPersistence.NetworkGenerated(generated);
        ProceduralRoadsPlugin.WeatheredStructures.Value = true;
        Assert.True(RoadRules.FromConfig().Weathered);
        Assert.False(RoadRules.FromConfig().WithTheNetworksWear().Weathered);
        Assert.False(RoadRules.OfNetwork.Weathered);
        Assert.False(StructureWear.Enabled(RoadRules.OfNetwork));
        Assert.False(RoadRules.ReadWriter(RoadRules.SerializeWriter(generated))!.Weathered);

        RoadNetworkPersistence.Reset();
        Assert.True(RoadRules.FromConfig().WithTheNetworksWear().Weathered);
        Assert.Equal(RoadRules.Ambient.Weathered, RoadRules.OfNetwork.Weathered);
        Assert.Equal(StructureWear.DefaultWeathered, RoadRules.Default.Weathered);
        Assert.True(StructureWear.Enabled(RoadRules.Default));
    }

    private sealed class Island : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Max(Mathf.Abs(wx), Mathf.Abs(wy)) <= 500f ? 33f : 5f;

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;

        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }

        public override int GetSeed() => 17;
    }

    [Fact]
    public void ANetworkIsLaidAtLoadWithTheSettingsItWasGeneratedWithNotTheConfigs()
    {
        var world = new Island();
        _scope.WithWorld(world).WithZoneSystem();
        foreach ((string name, float x, float z) in new[] { ("StartTemple", -150f, 0f), ("Eikthyrnir", 150f, 0f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 10f },
                m_position = new Vector3(x, world.GetHeight(x, z), z),
            });
        _scope.WithZdos().WithNetwork(server: true);
        RoadRules generated = RoadRules.Plain with
        {
            BatterPerMetre = Changed.BatterPerMetre, PaintBelow = Changed.PaintBelow, ShoreFillDepth = Changed.ShoreFillDepth,
            ViaductRaiseShare = Changed.ViaductRaiseShare, MinViaductPier = Changed.MinViaductPier, DeepWaterLanes = false,
        };
        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.GenerateRoads(generated, force: true);
        Assert.True(RoadSpatialGrid.StoredPointRecords > 0, "the two Locations should be joined by a road");
        Assert.Same(generated, RoadNetworkPersistence.NetworkRules);
        Assert.Equal(Changed.BatterPerMetre, RoadTerrainModifier.BatterPerMetre);

        RoadNetworkGenerator.SaveGlobalRoadData();
        RoadNetworkGenerator.Reset();
        Assert.Null(RoadNetworkPersistence.NetworkRules);
        // The config a later build or session runs with: every saved value different.
        RoadRules.AmbientForTests = RoadRules.Plain with
        {
            BatterPerMetre = 0.4f, PaintBelow = 0.9f, ShoreFillDepth = 0.6f, ViaductRaiseShare = 0.9f, MinViaductPier = 14f, DeepWaterLanes = true,
        };

        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), RoadSpatialGrid.LastReadRefusal);
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
        Assert.Equal(Changed.BatterPerMetre, RoadTerrainModifier.BatterPerMetre);
        Assert.Equal(Changed.PaintBelow, RoadTerrainModifier.PaintBelow);
        Assert.Equal(Changed.ShoreFillDepth, RoadShoreFill.FillDepth);
        Assert.Equal(Changed.ViaductRaiseShare, RoadRules.OfNetwork.ViaductRaiseShare);
        Assert.Equal(Changed.MinViaductPier, DvergrViaduct.MinViaductPier);
        Assert.False(BridgeLayout.DeepWaterLanes);
    }
}
