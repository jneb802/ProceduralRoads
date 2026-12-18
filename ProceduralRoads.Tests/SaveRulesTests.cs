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
        ViaductRaiseShare = 0.3f, MinViaductPier = 10.5f, DeepWaterLanes = false, Weathered = WeatheredStructures.Stairs,
    };

    [Fact]
    public void TheLoadTimeSettingsReadBackAsSaved()
    {
        Assert.Equal(Changed, RoadRules.ReadWriter(RoadRules.SerializeWriter(Changed)));
        Assert.Equal(RoadRules.Default, RoadRules.ReadWriter(RoadRules.SerializeWriter(RoadRules.Default)));
        // A setting the record does not hold is the default's, not the record saved's.
        Assert.Equal(RoadRules.Default.TurnWeight, RoadRules.ReadWriter(RoadRules.SerializeWriter(RoadRules.Default with { TurnWeight = 9f }))!.TurnWeight);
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
        byte[] wear = (byte[])saved.Clone();
        BitConverter.GetBytes(8).CopyTo(wear, saved.Length - 4);
        Assert.Throws<InvalidDataException>(() => RoadRules.ReadWriter(wear));
    }

    /// <summary>Structures.Weathered is a generation setting saved with the network: the generation reads it from the .cfg, the
    /// record saves it, a load reads it back, and a run that adds to the network (road_regen_islands, the manual road commands)
    /// lays its structures with the network's wear whatever the .cfg says now. With no network record, the .cfg's (a first
    /// generation); a network saved without one (a 1.x world) is laid with the ambient record's (the shipped bridges and stairs).</summary>
    [Fact]
    public void TheStructureWearIsTheNetworksNotTheConfigsOnceANetworkExists()
    {
        using var config = new TestConfig();
        ProceduralRoadsPlugin.WeatheredStructures.Value = WeatheredStructures.Stairs;
        RoadRules generated = RoadRules.FromConfig();
        Assert.Equal(WeatheredStructures.Stairs, generated.Weathered);
        Assert.Equal(WeatheredStructures.Stairs, generated.WithTheNetworksWear().Weathered);

        RoadNetworkPersistence.NetworkGenerated(generated);
        ProceduralRoadsPlugin.WeatheredStructures.Value = WeatheredStructures.None;
        Assert.Equal(WeatheredStructures.None, RoadRules.FromConfig().Weathered);
        Assert.Equal(WeatheredStructures.Stairs, RoadRules.FromConfig().WithTheNetworksWear().Weathered);
        Assert.Equal(WeatheredStructures.Stairs, RoadRules.OfNetwork.Weathered);
        Assert.False(StructureWear.Bridges(RoadRules.OfNetwork));
        Assert.True(StructureWear.Stairs(RoadRules.OfNetwork));
        Assert.Equal(WeatheredStructures.Stairs, RoadRules.ReadWriter(RoadRules.SerializeWriter(generated))!.Weathered);

        RoadNetworkPersistence.Reset();
        Assert.Equal(WeatheredStructures.None, RoadRules.FromConfig().WithTheNetworksWear().Weathered);
        Assert.Equal(RoadRules.Ambient.Weathered, RoadRules.OfNetwork.Weathered);
        Assert.Equal(StructureWear.DefaultWeathered, RoadRules.Default.Weathered);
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
