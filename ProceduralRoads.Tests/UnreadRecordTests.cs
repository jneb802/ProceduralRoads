using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A saved record of the network this build cannot read is logged as an error, kept as saved and written back
/// unchanged on every save, with nothing new under its key; the roads load without it.
/// </summary>
public class UnreadRecordTests : System.IDisposable
{
    private readonly ValheimWorldScope _world = new ValheimWorldScope();

    public void Dispose()
    {
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StructureAppendQueue.Reset(); StairStructures.Reset(); BuiltBridges.Reset(); BuiltStairs.Reset();
        RoadNetworkGenerator.RestoreReachedLocations();
        _world.Dispose();
    }

    private static void Save() => RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());
    private static bool Load() => RoadNetworkPersistence.TryLoadGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());

    [Theory]
    [InlineData("ProceduralRoads_StairRuns")]
    [InlineData("ProceduralRoads_BuiltStairs")]
    public void ADevelopmentWoodStairRecordIsKeptUnread(string key)
    {
        _world.WithZdos();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StairStructures.Reset(); BuiltStairs.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new[] { new Vector2(0, 0), new Vector2(8, 0) }, new[] { 40f, 40f }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        var run = new StairRun { From = new Vector2(0, 0), To = new Vector2(0, 2), Width = 2f, Kit = StairKit.Stone };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.Stone.Floor, Position = new Vector3(0, 40, 1) });
        StairStructures.Add(run);
        Assert.NotNull(BuiltStairs.Keep(run, StairKit.Stone, run.Pieces, world: null, TestRecord.Current));
        Save();
        byte[] saved = RoadNetworkPersistence.SavedRecord(key)!;
        if (key == "ProceduralRoads_StairRuns")
        {
            using var input = new MemoryStream(saved);
            using var reader = new BinaryReader(input);
            reader.ReadInt32(); reader.ReadInt32(); // format, run count
            for (int i = 0; i < 5; i++) reader.ReadSingle(); // ends, width
            reader.ReadBoolean();
            int kitAt = (int)input.Position;
            Assert.Equal("stone", reader.ReadString());
            int rest = (int)input.Position;
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(saved, 0, kitAt); writer.Write("wood"); writer.Write(saved, rest, saved.Length - rest);
            saved = output.ToArray();
        }
        else
        {
            // Format and count, four endpoint floats, then a kit record number no kit has.
            const int kitAt = 6 * sizeof(int);
            Assert.Equal(StairKit.Stone.Number, System.BitConverter.ToInt32(saved, kitAt));
            System.BitConverter.GetBytes(3).CopyTo(saved, kitAt);
        }
        RoadNetworkPersistence.SetSavedRecord(key, saved);
        StairStructures.Reset(); BuiltStairs.Reset(); RoadSpatialGrid.Clear();
        Assert.True(Load());
        if (key == "ProceduralRoads_StairRuns") Assert.Empty(StairStructures.Runs);
        else Assert.Empty(BuiltStairs.Sites);
        Assert.Single(RoadNetworkPersistence.KeptRecords);
        Save(); Save();
        Assert.Equal(saved, RoadNetworkPersistence.SavedRecord(key));
    }

    /// <summary>A bridge or viaduct's own stair kits (StairKit.Wood, StairKit.DvergrWood, StairKit.BlackMarble) are
    /// saved and read back as every kit is, by their own numbers and names (never "wood", 3, which names no kit).</summary>
    [Theory]
    [InlineData("wooden")]
    [InlineData("dvergrwood")]
    [InlineData("blackmarble")]
    public void AWoodenStairKitsRecordIsReadBack(string name)
    {
        StairKit kit = StairKit.Named(name)!;
        _world.WithZdos();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StairStructures.Reset(); BuiltStairs.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new[] { new Vector2(0, 0), new Vector2(8, 0) }, new[] { 40f, 40f }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        var run = new StairRun { From = new Vector2(0, 0), To = new Vector2(0, 2), Width = 2f, Kit = kit };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(0, 40, 1) });
        StairStructures.Add(run);
        Assert.NotNull(BuiltStairs.Keep(run, kit, run.Pieces, world: null, TestRecord.Current));
        Save();
        StairStructures.Reset(); BuiltStairs.Reset(); RoadSpatialGrid.Clear();
        Assert.True(Load());
        Assert.Same(kit, Assert.Single(StairStructures.Runs).Kit);
        Assert.Same(kit, Assert.Single(BuiltStairs.Sites).Kit);
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
    }

    [Theory]
    [InlineData("ProceduralRoads_StairRuns")]
    [InlineData("ProceduralRoads_BuiltBridges")]
    [InlineData("ProceduralRoads_BuiltStairs")]
    [InlineData("ProceduralRoads_AppendBridges")]
    [InlineData("ProceduralRoads_Crossings")]
    [InlineData("ProceduralRoads_BridgeZones")]
    [InlineData("ProceduralRoads_StartPoints")]
    [InlineData("ProceduralRoads_ReachedLocations")]
    [InlineData("ProceduralRoads_LaidRoads")]
    [InlineData("ProceduralRoads_StairRuns", true)]
    [InlineData("ProceduralRoads_PlayerExtensions")]
    public void ARecordThatCannotBeReadIsWrittenBackAsItWas(string key, bool legacy = false)
    {
        _world.WithZdos();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StructureAppendQueue.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0, 0), new(8, 0), new(16, 0) }, new List<float> { 40, 40, 40 }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Save();
        byte[] damaged = legacy ? new byte[] { 7, 0, 0, 0, 1, 0, 0, 0 } : new byte[] { 99, 1, 2, 3, 4, 5, 6 };
        RoadNetworkPersistence.SetSavedRecord(key, damaged);

        RoadSpatialGrid.Clear();
        Assert.True(Load(), "the roads did not load");
        if (key == "ProceduralRoads_StairRuns") Assert.True(RoadNetworkPersistence.StairRecordKept);
        Assert.Single(RoadNetworkPersistence.KeptRecords);
        Save();
        Save();

        Assert.Equal(damaged, RoadNetworkPersistence.SavedRecord(key));
    }

    /// <summary>The road history is no part of the network: one that cannot be read (damaged, another layout under the same number,
    /// a newer build's) is said once, in plain words, and holds nothing back. A new one is saved, and the old kept aside as it was.</summary>
    [Theory]
    [InlineData(new byte[] { 99, 1, 2, 3, 4, 5, 6 })]
    [InlineData(new byte[] { 3, 0, 0, 0, 5, 0, 0, 0, 1, 0, 0, 0, 7, 0, 0, 0 })]
    [InlineData(new byte[] { 5, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 3 })]
    public void AnUnreadableRoadHistoryIsBegunAgainAndHoldsNothingBack(byte[] unreadable)
    {
        const string key = "ProceduralRoads_CommitLog", aside = "ProceduralRoads_CommitLogAside";
        var log = _world.CaptureLog();
        _world.WithZdos();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StructureAppendQueue.Reset(); RoadNetworkCommitLog.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0, 0), new(8, 0), new(16, 0) }, new List<float> { 40, 40, 40 }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Save();
        RoadNetworkPersistence.SetSavedRecord(key, unreadable);

        RoadSpatialGrid.Clear();
        Assert.True(Load(), "the roads did not load");
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
        Assert.Equal(0, RoadNetworkCommitLog.Count);
        Assert.Single(log, l => l.Contains("can no longer be undone"));
        RoadNetworkPersistence.SaveBridgeZones(new HashSet<Vector2s>());
        Assert.Equal(RoadNetworkCommitLog.Serialize(), RoadNetworkPersistence.SavedRecord(key));
        Assert.Equal(unreadable, RoadNetworkPersistence.SavedRecord(aside));

        RoadSpatialGrid.Clear();
        Assert.True(Load());
        Save();
        Assert.Single(log, l => l.Contains("can no longer be undone"));
        Assert.Equal(unreadable, RoadNetworkPersistence.SavedRecord(aside));
    }

    private const string LaidKey = "ProceduralRoads_LaidRoads";

    private static RoadSpatialGrid.PlannedPath Line(float x, float z)
    {
        var points = new List<Vector2> { new(x, z), new(x + 8f, z), new(x + 16f, z) };
        return new RoadSpatialGrid.PlannedPath(points, new List<float> { 40f, 40f, 40f },
            RoadConstants.RoadWidth, 16f, false);
    }

    private static byte[] LaidBytes(params (int island, float z)[] inOrder)
    {
        RoadSpatialGrid.Clear();
        try
        {
            foreach (var (island, z) in inOrder)
            {
                CrossIslandReads.Current = island;
                RoadSpatialGrid.RecordLaid(new[] { Line(island * 100f, z) }, $"island {island} road {z}");
            }
        }
        finally { CrossIslandReads.Current = 0; }
        return RoadSpatialGrid.SerializeLaid();
    }

    /// <summary>Islands lay their roads side by side, so which finished first is not the network's: the saved laid record is the same
    /// whether the roads of island 2 and island 1 were recorded interleaved or one island after the other (SerializeLaid writes the
    /// laid order, RoadSpatialGrid.LaidBefore), a manual road laid after them included.</summary>
    [Fact]
    public void TheLaidRecordsBytesAreTheSameWhicheverIslandFinishedFirst()
    {
        byte[] interleaved = LaidBytes((2, 10f), (1, 20f), (2, 30f), (1, 40f), (0, 50f));
        byte[] twoFirst = LaidBytes((2, 10f), (2, 30f), (1, 20f), (1, 40f), (0, 50f));
        byte[] oneFirst = LaidBytes((1, 20f), (1, 40f), (2, 10f), (2, 30f), (0, 50f));
        Assert.Equal(interleaved, twoFirst);
        Assert.Equal(interleaved, oneFirst);
    }

    /// <summary>A save from an earlier build has no laid record: it loads with an empty one, nothing is marked unreadable or kept,
    /// and a manual road is still allowed.</summary>
    [Fact]
    public void ASaveWithNoLaidRecordLoadsWithAnEmptyOneAndManualRoadsStayAllowed()
    {
        _world.WithZdos();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StructureAppendQueue.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0, 0), new(8, 0), new(16, 0) }, new List<float> { 40, 40, 40 }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadSpatialGrid.RecordLaid(new[] { Line(0f, 0f) });
        Save();
        Assert.NotNull(RoadNetworkPersistence.SavedRecord(LaidKey));
        RoadNetworkPersistence.SetSavedRecord(LaidKey, null!);
        Assert.Null(RoadNetworkPersistence.SavedRecord(LaidKey));

        RoadSpatialGrid.Clear();
        Assert.True(Load(), RoadSpatialGrid.LastReadRefusal);
        Assert.Equal(0, RoadSpatialGrid.LaidCount);
        Assert.False(RoadNetworkPersistence.LastLoadUnreadable);
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
        Assert.True(RoadNetworkPersistence.AllowsNetworkChanges);
    }

    private static byte[] WithCount(byte[] empty, int count)
    {
        byte[] bytes = (byte[])empty.Clone();
        System.BitConverter.GetBytes(count).CopyTo(bytes, sizeof(int)); // after the format
        return bytes;
    }

    /// <summary>A corrupt huge count is bounded by the bytes left in the record: the record is unreadable (set aside as saved, the
    /// roads load without it), not an out-of-memory that loses the whole network.</summary>
    [Theory]
    [InlineData(LaidKey)]
    [InlineData("ProceduralRoads_Pitches")]
    public void ACorruptHugeCountMakesTheRecordUnreadableNotAnOutOfMemory(string key)
    {
        _world.WithZdos();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StructureAppendQueue.Reset(); RoadPitches.ForgetStored();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0, 0), new(8, 0), new(16, 0) }, new List<float> { 40, 40, 40 }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Save();
        byte[] empty = key == LaidKey ? RoadSpatialGrid.SerializeLaid() : RoadPitches.Serialize();
        byte[] corrupt = WithCount(empty, int.MaxValue / 2);
        Assert.Throws<InvalidDataException>(() => { if (key == LaidKey) RoadSpatialGrid.LoadLaid(corrupt); else RoadPitches.Load(corrupt); });
        RoadNetworkPersistence.SetSavedRecord(key, corrupt);

        RoadSpatialGrid.Clear();
        Assert.True(Load(), "the roads did not load");
        Assert.Single(RoadNetworkPersistence.KeptRecords);
        Save();
        Assert.Equal(corrupt, RoadNetworkPersistence.SavedRecord(key));
    }

    [Fact]
    public void AnUnreadArrivalRecordIsReplacedAfterTheArrivalStateIsRewritten()
    {
        _world.WithZdos();
        RoadNetworkGenerator.Reset(); RoadNetworkPersistence.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new[] { new Vector2(0, 0), new Vector2(8, 0) }, new[] { 40f, 40f }, RoadConstants.RoadWidth);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Save();
        const string key = "ProceduralRoads_ReachedLocations";
        byte[] damaged = { 99, 1, 2, 3, 4, 5, 6 };
        RoadNetworkPersistence.SetSavedRecord(key, damaged);
        RoadSpatialGrid.Clear();
        Assert.True(Load());
        Save();
        Assert.Equal(damaged, RoadNetworkPersistence.SavedRecord(key));
        var arrivals = new[] { (new Vector2(16f, 0f), true, true) };
        RoadNetworkGenerator.RestoreReachedLocations(arrivals);
        Save();
        Assert.NotEqual(damaged, RoadNetworkPersistence.SavedRecord(key));
        RoadSpatialGrid.Clear();
        Assert.True(Load());
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
        Assert.Equal(arrivals, RoadNetworkGenerator.ReachedLocations());
    }

    [Fact]
    public void ABridgeZoneRecordThatCannotBeReadIsRecordedAfreshFromThisSession()
    {
        // The spawned-zone record is a cache: kept unread, every later session's zones would be lost with it.
        _world.WithZdos();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StructureAppendQueue.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0, 0), new(8, 0), new(16, 0) }, new List<float> { 40, 40, 40 }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Save();
        byte[] damaged = { 2, 0, 0, 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF };   // format 2, layout 1, a negative count
        RoadNetworkPersistence.SetSavedRecord("ProceduralRoads_BridgeZones", damaged);

        RoadSpatialGrid.Clear();
        var zones = new HashSet<Vector2s>();
        Assert.True(RoadNetworkPersistence.TryLoadGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), zones));
        Assert.Empty(RoadNetworkPersistence.KeptRecords);
        Assert.Empty(zones);
        zones.Add(new Vector2s(3, 4));
        RoadNetworkPersistence.SaveBridgeZones(zones);
        var again = new HashSet<Vector2s>();
        RoadSpatialGrid.Clear();
        Assert.True(RoadNetworkPersistence.TryLoadGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), again));
        Assert.Equal(zones, again);
    }

    [Fact]
    public void ARecordWhoseTextCannotBeReadIsKeptLikeAnyOther()
    {
        // A malformed string length (BinaryReader.ReadString throws FormatException) is one more way a record cannot be
        // read: the record is kept, the roads load.
        _world.WithZdos();
        RoadNetworkPersistence.Reset(); RoadSpatialGrid.Clear(); StructureAppendQueue.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0, 0), new(8, 0), new(16, 0) }, new List<float> { 40, 40, 40 }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Save();
        var damaged = new List<byte>();
        damaged.AddRange(System.BitConverter.GetBytes(3)); damaged.AddRange(System.BitConverter.GetBytes(1));
        damaged.AddRange(new byte[16]); damaged.AddRange(System.BitConverter.GetBytes(2f)); damaged.Add(0);
        damaged.AddRange(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });   // the kit's name: no 7-bit length ends
        RoadNetworkPersistence.SetSavedRecord("ProceduralRoads_StairRuns", damaged.ToArray());

        RoadSpatialGrid.Clear();
        Assert.True(Load(), "the roads did not load");
        Assert.Single(RoadNetworkPersistence.KeptRecords);
    }
}
