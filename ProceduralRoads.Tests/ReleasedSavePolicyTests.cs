using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A network a released build saved, opened by this one, is saved through every entry point the same way
/// (<see cref="RoadNetworkPersistence.AllowsNetworkChanges"/>): its network, start points and crossings stay as that build wrote
/// them, no record of this build's built structures is written and no road is added, while the zones given their bridge
/// pieces are still saved. The same input in this build's own format is a control: there the crossings are written.
/// The network is the records of a world a 1.4.3 build saved, its network record cut down to its first cells as that build
/// wrote them (Fixtures/released-network/README.md).
/// </summary>
public sealed class ReleasedSavePolicyTests : IDisposable
{
    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    private const string Network = "ProceduralRoads_GlobalData";
    private const string Starts = "ProceduralRoads_StartPoints";
    private const string Crossings = "ProceduralRoads_Crossings";
    private static readonly string[] NewerRecords =
        { "ProceduralRoads_BuiltBridges", "ProceduralRoads_BuiltStairs" };
    private static readonly Vector2s Built = new(2, -3);
    /// <summary>The cut-down network record's grid cells and stored points (Fixtures/released-network/README.md).</summary>
    private const int ReleasedCells = 4, ReleasedPoints = 232;

    private readonly ValheimWorldScope _world = new ValheimWorldScope().WithWorld(new FlatWorld()).WithZdos().WithZoneSystem().WithScene().AsServer();
    private readonly byte[] _network = Fixture("global-data.bin.gz");
    private readonly byte[] _starts = Fixture("start-points.bin");

    public ReleasedSavePolicyTests()
    {
        LegacyWorldTests.SetWorldDataLoaded(false);
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld();
        StructurePlans.Reset(); NetworkCutoff.Forget();
    }

    public void Dispose()
    {
        LegacyWorldTests.SetWorldDataLoaded(false);
        NetworkCutoff.Forget(); StructurePlans.Reset();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld();
        _world.Dispose();
    }

    private static byte[] Fixture(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "released-network", name);
        if (!name.EndsWith(".gz", StringComparison.Ordinal)) return File.ReadAllBytes(path);
        using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        return ms.ToArray();
    }

    private static void SetGenerator(string field, bool value) =>
        typeof(RoadNetworkGenerator).GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, value);

    /// <summary>The world opened with the released records on its metadata object; <paramref name="released"/> false puts
    /// the same network there in this build's own format instead.</summary>
    private byte[] Open(bool released)
    {
        byte[] network = _network;
        if (!released)
        {
            Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(_network));
            network = RoadSpatialGrid.SerializeAllRoadPoints()!;
            RoadSpatialGrid.Clear();
        }
        RoadNetworkPersistence.EnsureMetadataInstance();
        ZDO metadata = LegacyWorldTests.Metadata();
        metadata.Set(Network.GetStableHashCode(), network);
        metadata.Set(Starts.GetStableHashCode(), _starts);
        RoadNetworkPersistence.Reset();
        LegacyWorldTests.OpenWorld();
        Assert.True(RoadNetworkGenerator.RoadsLoadedFromZDO, "the saved network must load");
        Assert.False(RoadNetworkGenerator.RoadsGenerated, "a network was generated over the saved one");
        Assert.Equal(released, RoadSpatialGrid.LoadedFromReleasedFormat);
        return network;
    }

    /// <summary>The released records as they were saved, the network still read by 1.4.4 point for point, and no record
    /// a released build never wrote.</summary>
    private void AssertReleasedRecordsKept()
    {
        Assert.Equal(_network, RoadNetworkPersistence.SavedRecord(Network));
        Assert.Equal(_starts, RoadNetworkPersistence.SavedRecord(Starts));
        Assert.Null(RoadNetworkPersistence.SavedRecord(Crossings));
        foreach (string key in NewerRecords) Assert.Null(RoadNetworkPersistence.SavedRecord(key));
        Assert.True(Released144.Reads(RoadNetworkPersistence.SavedRecord(Network)!, out int read), "1.4.4 must still read the network");
        Assert.Equal(ReleasedPoints, read);
    }

    [Fact]
    public void TheReleasedRecordsAreTheirBuildsOwnBytes()
    {
        // The fixture is the save's own bytes, the network record cut down to its first cells with only its cell count
        // rewritten (Fixtures/released-network/released-network.sha256), format 1.
        static string Sha(byte[] bytes) { using var sha = SHA256.Create(); return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2"))); }
        Assert.Equal("c7c1449f89032ab81f4049ff4266bafd66e75384ed9279f0c758c19a3a23bab2", Sha(_network));
        Assert.Equal("297ae76bdb0b85c589aedbe3c5c8aef9f29f6e2c02cc6e0f9cdd33f3aa95cfed", Sha(_starts));
        Open(released: true);
        Assert.Equal(ReleasedPoints, RoadSpatialGrid.StoredPointRecords);
        Assert.Equal(ReleasedCells, RoadSpatialGrid.GridCellsWithRoads);
    }

    /// <summary>A released network with an earlier format's staircases beside it (another build's network, which 1.4.4 could not
    /// read and generated over): none of them stands on the released roads, said without an error, and the record is kept.</summary>
    [Fact]
    public void AnEarlierFormatsStaircasesDoNotStandOnAReleasedNetwork()
    {
        const string Stairs = "ProceduralRoads_StairRuns";
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(3);
        writer.Write(1);
        foreach (float coordinate in new[] { 1f, 2f, 3f, 4f, 4f }) writer.Write(coordinate);
        writer.Write(false);
        writer.Write("");
        writer.Write(1);
        writer.Write((int)StructurePieceKind.StairStep);
        writer.Write("stone_stair");
        foreach (float value in new[] { 2f, 40f, 3f, 0f }) writer.Write(value);
        writer.Write(false);
        writer.Write(0);
        byte[] record = stream.ToArray();
        RoadNetworkPersistence.EnsureMetadataInstance();
        LegacyWorldTests.Metadata().Set(Stairs.GetStableHashCode(), record);

        Open(released: true);

        Assert.Empty(StairStructures.Runs);
        Assert.True(RoadNetworkPersistence.StairRecordKept);
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(record, RoadNetworkPersistence.SavedRecord(Stairs));
    }

    /// <summary>Every full save over the released network leaves it as saved, an addition refused first; in this build's
    /// format the same save writes the crossings.</summary>
    [Theory]
    [InlineData("lifecycle", true)]
    [InlineData("generator", true)]
    [InlineData("persistence", true)]
    [InlineData("lifecycle", false)]
    [InlineData("generator", false)]
    [InlineData("persistence", false)]
    public void EveryFullSaveKeepsAReleasedNetwork(string entry, bool released)
    {
        Open(released);
        if (released)
            Assert.Throws<InvalidOperationException>(() =>
                ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(-20f, 100f), new Vector2(60f, 100f) }, false));

        SetGenerator("m_networkDirty", true); // as an append marks it
        switch (entry)
        {
            case "lifecycle": RoadLifecycleManager.OnPrepareSave(); break;
            case "generator": RoadNetworkGenerator.SaveGlobalRoadData(); break;
            default: RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), new HashSet<Vector2s>()); break;
        }

        if (!released)
        {
            Assert.NotNull(RoadNetworkPersistence.SavedRecord(Crossings));
            return;
        }
        AssertReleasedRecordsKept();
        // And the next session reads it as released again.
        RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear();
        LegacyWorldTests.OpenWorld();
        Assert.True(RoadSpatialGrid.LoadedFromReleasedFormat);
        Assert.Equal(ReleasedPoints, RoadSpatialGrid.StoredPointRecords);
    }

    /// <summary>A bridge save over the released network keeps its crossings as saved and still saves the zones built;
    /// in this build's format the same save writes the crossings too.</summary>
    [Theory]
    [InlineData("generator", true)]
    [InlineData("persistence", true)]
    [InlineData("generator", false)]
    [InlineData("persistence", false)]
    public void EveryBridgeSaveKeepsAReleasedNetworksCrossingsAndSavesTheZonesBuilt(string entry, bool released)
    {
        Open(released);
        StructurePlans.MarkSpawned(Built);
        if (entry == "generator")
        {
            SetGenerator("m_kitsChosen", true); // a crossing's kit chosen as its bridge was built
            RoadNetworkGenerator.SaveBridgeZones();
        }
        else
            RoadNetworkPersistence.SaveBridgeZones(StructurePlans.SpawnedZones, new List<RoadCrossing>());

        if (released) AssertReleasedRecordsKept();
        else Assert.NotNull(RoadNetworkPersistence.SavedRecord(Crossings));

        // The zones built are the network's bookkeeping, saved either way.
        RoadSpatialGrid.Clear();
        var zones = new HashSet<Vector2s>();
        Assert.True(RoadNetworkPersistence.TryLoadGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), zones));
        Assert.Equal(new[] { Built }, zones.ToArray());
    }

    /// <summary>
    /// A network an older version (1.x) made loads exactly as it is, with no
    /// question and nothing upgraded or generated; the host and the log are told once per load that it was made by 1.x and is
    /// not updated by 2.0. Its records stay that build's own bytes through a save, and the next load says so once again.
    /// </summary>
    [Fact]
    public void AnOlderVersionsNetworkLoadsAsItIsWithOneMessageAndNoQuestion()
    {
        Func<bool> canAsk = ExistingWorldFirstLoad.CanAsk;
        Action<string>? tell = ExistingWorldFirstLoad.Tell;
        var told = new List<string>();
        try
        {
            ExistingWorldFirstLoad.CanAsk = () => true;
            ExistingWorldFirstLoad.Tell = told.Add;
            RoadNetworkGenerator.GenerateOnLoad = true;
            var log = _world.CaptureLog();
            Open(released: true);
            Assert.False(RoadLifecycleManager.ChoicePending, "a load asked about an older version's network");
            Assert.False(RoadLifecycleManager.IsGenerating, "a load generated over an older version's network");
            string said = Assert.Single(told);
            Assert.Equal(RoadNetworkPersistence.OlderVersionNetworkText, said);
            Assert.Contains("older version of Procedural Roads (1.x)", said);
            Assert.Contains("Procedural Roads 2.0 keeps it exactly as it is and does not update it", said);
            Assert.Single(log, l => l.Contains(RoadNetworkPersistence.OlderVersionNetworkText));

            // Later signals of the same load say nothing more; a save keeps the records as 1.x wrote them.
            RoadLifecycleManager.OnWorldDataLoaded();
            RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
            Assert.Single(told);
            SetGenerator("m_networkDirty", true);
            RoadLifecycleManager.OnPrepareSave();
            AssertReleasedRecordsKept();

            // The next load: the same, said once again.
            RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
            RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear();
            RoadNetworkGenerator.GenerateOnLoad = true;
            LegacyWorldTests.OpenWorld();
            Assert.True(RoadSpatialGrid.LoadedFromReleasedFormat);
            Assert.False(RoadLifecycleManager.ChoicePending);
            Assert.False(RoadLifecycleManager.IsGenerating);
            Assert.Equal(2, told.Count);
            AssertReleasedRecordsKept();
        }
        finally
        {
            ExistingWorldFirstLoad.CanAsk = canAsk;
            ExistingWorldFirstLoad.Tell = tell;
        }
    }

    /// <summary>
    /// Every command that would change an older version's network refuses with the same words and changes nothing:
    /// road_regen_islands (every unexplored island, or the island at x z), road_generate over it (its developer form,
    /// replaceall, is the only way to replace it) and a manual road. This version's own network is a control: nothing is
    /// told on its load.
    /// </summary>
    [Fact]
    public void EveryCommandThatWouldChangeAnOlderVersionsNetworkRefusesWithTheSameWords()
    {
        Action<string>? tell = ExistingWorldFirstLoad.Tell;
        var told = new List<string>();
        try
        {
            ExistingWorldFirstLoad.Tell = told.Add;
            Open(released: true);
            RoadRules rules = RoadRules.FromConfig();
            string text = RoadNetworkPersistence.OlderVersionNetworkText;
            Assert.Equal(text, RoadLifecycleManager.RegenerateIslands(rules, _ => { }, "road_regen_islands", force: true));
            Assert.Equal(text, RoadLifecycleManager.RegenerateIslands(rules, _ => { }, "road_regen_islands", force: true, at: Vector3.zero));
            Assert.Equal(text, RoadLifecycleManager.BeginForOperator(rules, Vector3.zero, _ => { }, command: "road_regen_islands", force: true,
                islands: RoadNetworkGenerator.IslandSet.There(Vector3.zero, keepTheRest: true)));
            Assert.Equal(text, RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll: false));
            Assert.Null(RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll: true));
            Assert.Equal(text, Assert.Throws<InvalidOperationException>(() => ManualRoads.RefuseOnReleasedNetwork()).Message);
            Assert.False(RoadLifecycleManager.IsGenerating);
            RoadLifecycleManager.OnPrepareSave();
            AssertReleasedRecordsKept();
        }
        finally { ExistingWorldFirstLoad.Tell = tell; }

        // This version's network: loads with nothing told.
        RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); RoadNetworkGenerator.Reset();
        told.Clear();
        ExistingWorldFirstLoad.Tell = told.Add;
        try
        {
            Open(released: false);
            Assert.Empty(told);
        }
        finally { ExistingWorldFirstLoad.Tell = tell; }
    }
}
