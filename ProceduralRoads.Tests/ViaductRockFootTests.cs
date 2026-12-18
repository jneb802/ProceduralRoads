using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Pier rocks (with no iron walked on and the ornament margin):
/// a Mistlands rock under a viaduct's pier at its limit (DvergrViaduct.PierRockOf), only where the support rule would not hold
/// the whole viaduct, its deck and every railing, on the shipped ceiling and mound (26 m, 5.5 m).
/// </summary>
public sealed class ViaductRockFootTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _out;

    public ViaductRockFootTests(ITestOutputHelper output)
    {
        _out = output;
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    /// <summary>A valley along z: flats at <see cref="Top"/>, a floor <see cref="Depth"/> under them within 16 m of x = 0, faces
    /// of <see cref="Face"/> between; the Mistlands, but where <see cref="Biome"/> says otherwise. Sea past 200 m.</summary>
    private sealed class Valley : WorldGenerator
    {
        public const float Top = 70f;
        public float Depth = 31f;
        public float Face = 6f;
        public Func<float, float, Heightmap.Biome> Biome = (_, _) => Heightmap.Biome.Mistlands;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return Mathf.Max(Top - Depth, Top - Mathf.Max(0f, 16f + Depth / Face - Mathf.Abs(wx)) * Face);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome(wx, wy);
        public override int GetSeed() => 64;
    }

    private static float Bank(Valley v) => 16f + v.Depth / v.Face + 2f;

    private RoadCrossing? Jump(Valley world)
    {
        _scope.WithWorld(world);
        float bank = Bank(world);
        RoadCrossing? c = DvergrViaduct.ValleyCrossing(new Vector2(-bank, 0f), new Vector2(bank, 0f), world, out string why, TestRecord.Current);
        if (c == null) _out.WriteLine($"depth {world.Depth}: no jump: {why}");
        return c;
    }

    private static float Along(RoadCrossing c, StructurePiece p) => c.Along(new Vector2(p.Position.x, p.Position.z));

    /// <summary>The pier ceiling: 26 m, through its one accessor
    /// (DvergrViaduct.PierCeiling); its mound is held to the one earthwork limit as every kit's (StructureGround.MayRaise); and the price's height factor follows the
    /// pier cap; the rock is the Mistlands' alone (RoadRules.PierRock, one override beside the globals).</summary>
    [Fact]
    public void WithRockFootTheCeilingAndMoundAreTheShippedOnesAndTheRockIsTheMistlands()
    {
        Assert.Equal(DvergrViaduct.DefaultPierCeiling, DvergrViaduct.PierCeiling);
        Assert.True(StructureGround.MayRaise(40f, 40f + RoadRules.Ambient.ShapedLimit, TestRecord.Current));
        Assert.Equal(DvergrViaduct.CeilingPriceShare, DvergrViaduct.HeightFactor(DvergrViaduct.DefaultPierCeiling), 4);
        Assert.False(RoadRules.PierRock);
        Assert.True(RoadRules.For(Heightmap.Biome.Mistlands).PierRock);
        foreach (Heightmap.Biome b in new[] { Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain,
                     Heightmap.Biome.Plains, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth, Heightmap.Biome.Ocean })
            Assert.False(RoadRules.For(b).PierRock, b.ToString());
    }

    /// <summary>
    /// A Mistlands pier at its limit (a valley 29 to 31.45 m deep: the pier 26 m on its mound, the course under the margin
    /// without iron, so refused without a rock) gets the smallest rock (scale 0.5) and the viaduct holds, whole and ruined:
    /// nothing carrying the deck under its margin, every railing over the deck kept, no iron walked on, every piece the rule
    /// reads at its margin on the rock's ground. Its footings end on the
    /// rock's lowest point under them, no deeper than a block; the rock is laid as one more piece (StructurePieceKind.ViaductRock)
    /// at its scale, nested as the vanilla viaduct's (its footings about 2 m over its root at 0.5, as Mistlands_Viaduct1's).
    /// </summary>
    [Theory]
    [InlineData(29f)]
    [InlineData(30f)]
    [InlineData(31.45f)]
    public void AMistlandsPierAtItsLimitGetsARockAndHoldsEveryRailing(float depth)
    {
        var world = new Valley { Depth = depth };
        RoadCrossing c = Jump(world)!;
        Assert.NotNull(c);
        foreach (bool ruined in new[] { false, true })
        {
            string label = $"depth {depth} {(ruined ? "ruined" : "whole")}";
            List<StructurePiece> laid = DvergrViaduct.Solve(c, world, world.GetSeed(), ruined, out DvergrViaduct.HoldReport report, TestRecord.Current, say: false);
            Assert.True(laid.Count > 0, $"{label}: refused, {report.Unheld.Count} unheld");
            Assert.Empty(report.Unheld);
            Assert.Empty(report.IronAlongs);
            DvergrViaduct.PierRock rock = Assert.Single(report.Rocks);
            Assert.Equal(BuriedPieces.PierRockScales[0], rock.Scale);
            StructurePiece piece = Assert.Single(laid, p => p.Kind == StructurePieceKind.ViaductRock);
            Assert.Equal(BuriedPieces.PierRockPrefab, piece.Prefab);
            Assert.Equal(rock.Scale, piece.Scale);
            Assert.Equal(rock.Root, piece.Position);
            Assert.All(laid.Where(p => p.Kind != StructurePieceKind.ViaductRock), p => Assert.Equal(1f, p.Scale));
            // Nested as vanilla's: its footings about 2 m over its root (2.01 measured on Mistlands_Viaduct1).
            Assert.InRange(rock.Low - rock.Root.y, 1.75f, 2.25f);
            // The footings under the pier end on the rock: at its lowest point under them, or under it by less than a block.
            var footings = laid.Where(p => p.Prefab == DvergrViaduct.Footing && Mathf.Abs(Along(c, p) - Along(c, piece)) < 4f).ToList();
            Assert.Equal(4, footings.Count);
            Assert.All(footings, f => Assert.InRange(f.Position.y - 4f, rock.Low - DvergrViaduct.Module - 1e-3f, rock.Low + 1e-3f));
            if (!ruined)
            {
                Assert.DoesNotContain(report.DroppedPieces, p => p.Kind == StructurePieceKind.ViaductParapet);
                Assert.DoesNotContain(report.DroppedPieces, p => !DvergrViaduct.IsOrnament(p));
            }
            var rocks = new DvergrViaduct.PierRocks(report.Rocks.ToList());
            var grounding = new ViaductSupport.Grounding(rocks.Over(StructureGround.Vertices(world, TestRecord.Current)));
            var weak = ViaductSupport.Of(grounding, laid).Where(h => !float.IsNaN(h.Support) && h.Share < DvergrViaduct.MarginOf(h.Piece)).ToList();
            Assert.True(weak.Count == 0, $"{label}: {weak.Count} under their margin: "
                + string.Join("; ", weak.OrderBy(h => h.Share).Take(6).Select(h => FormattableString.Invariant($"{h.Piece.Prefab} {Along(c, h.Piece):F0} m {h.Share:F2}"))));
        }
        Assert.False(DvergrViaduct.Refuses(c, world, world.GetSeed(), TestRecord.Current));
    }

    /// <summary>A viaduct that holds without a rock gets none (a top-up only): the valley 27 m deep, its pier a metre over the
    /// ceiling on its mound, holds on its own.</summary>
    [Fact]
    public void AViaductThatHoldsGetsNoRock()
    {
        var world = new Valley { Depth = 27f };
        RoadCrossing c = Jump(world)!;
        Assert.NotNull(c);
        foreach (bool ruined in new[] { false, true })
        {
            List<StructurePiece> laid = DvergrViaduct.Solve(c, world, world.GetSeed(), ruined, out DvergrViaduct.HoldReport report, TestRecord.Current, say: false);
            Assert.NotEmpty(laid);
            Assert.Empty(report.Rocks);
            Assert.DoesNotContain(laid, p => p.Kind == StructurePieceKind.ViaductRock || p.Scale != 1f);
        }
    }

    /// <summary>A pier at its limit outside the Mistlands (the valley's floor in the Plains, its banks in the Mistlands, so the
    /// crossing is a Mistlands one) gets no rock: refused, nothing laid.</summary>
    [Fact]
    public void ANonMistlandsPierAtItsLimitIsRefused()
    {
        var world = new Valley { Depth = 30f, Biome = (x, _) => Mathf.Abs(x) < 12f ? Heightmap.Biome.Plains : Heightmap.Biome.Mistlands };
        RoadCrossing c = Jump(world)!;
        Assert.NotNull(c);
        Assert.True(BridgeStructures.InMistlands(c, world));
        foreach (bool ruined in new[] { false, true })
        {
            List<StructurePiece> laid = DvergrViaduct.Solve(c, world, world.GetSeed(), ruined, out DvergrViaduct.HoldReport report, TestRecord.Current, say: false);
            Assert.Empty(laid);
            Assert.NotEmpty(report.Unheld);
            Assert.Empty(report.Rocks);
        }
        Assert.True(DvergrViaduct.Refuses(c, world, world.GetSeed(), TestRecord.Current));
    }

    /// <summary>A record of pieces without a pier rock is written with no byte added (a scale only follows a pier rock's
    /// piece, StructurePiece.Scaled).</summary>
    [Fact]
    public void ARecordWithoutAPierRockHasNoScale()
    {
        Assert.False(StructurePiece.Scaled(DvergrViaduct.Block));
        Assert.True(StructurePiece.Scaled(BuriedPieces.PierRockPrefab));
        var pieces = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.ViaductPier, Prefab = DvergrViaduct.Footing, Position = new Vector3(1f, 2f, 3f), YawDegrees = 90f },
            new() { Kind = StructurePieceKind.ViaductDeck, Prefab = DvergrViaduct.Block, Position = new Vector3(1f, 30f, 3f), HealthFraction = 0.5f },
        };
        // The record with no scale: version, count, the site's ends, kit, layout, piece count, each piece (kind, prefab, 7 floats), ground count.
        int expected = 4 + 4 + 16 + 4 + 4 + 4 + pieces.Sum(p => 4 + 1 + p.Prefab.Length + 7 * 4) + 4;
        Assert.Equal(expected, Record(new Vector2(-30f, 0f), new Vector2(30f, 0f), pieces).Length);
    }

    private static byte[] Record(Vector2 from, Vector2 to, List<StructurePiece> pieces)
    {
        BuiltBridges.Reset();
        try
        {
            Assert.NotNull(BuiltBridges.Store.Keep(from, to, (int)BridgeStructures.Kit.DvergrViaduct + 1, pieces, Array.Empty<GroundPin>()));
            return BuiltBridges.Serialize();
        }
        finally { BuiltBridges.Reset(); }
    }

    /// <summary>Save and load keep a pier's rock: the built record (BuiltBridges) and the append queue (StructureAppendQueue)
    /// read it back at its kind, place, turn and scale; a rock's record is any piece's and its scale, four bytes more.</summary>
    [Fact]
    public void SaveAndLoadKeepThePierRock()
    {
        var world = new Valley { Depth = 30f };
        RoadCrossing c = Jump(world)!;
        List<StructurePiece> laid = DvergrViaduct.Solve(c, world, world.GetSeed(), true, out DvergrViaduct.HoldReport _, TestRecord.Current, say: false);
        StructurePiece rock = Assert.Single(laid, p => p.Kind == StructurePieceKind.ViaductRock);
        Assert.Equal(0.5f, rock.Scale);
        var without = laid.Where(p => p != rock).ToList();
        Assert.Equal(Record(c.FromBank, c.ToBank, without).Length + 4 + 1 + rock.Prefab.Length + 7 * 4 + 4, Record(c.FromBank, c.ToBank, laid).Length);
        BuiltBridges.Reset();
        try
        {
            Assert.NotNull(BuiltBridges.Store.Keep(c.FromBank, c.ToBank, (int)BridgeStructures.Kit.DvergrViaduct + 1, laid, Array.Empty<GroundPin>()));
            byte[] saved = BuiltBridges.Serialize();
            BuiltBridges.Load(saved);
            BuiltBridge site = Assert.Single(BuiltBridges.Sites);
            StructurePiece back = Assert.Single(site.Pieces, p => p.Kind == StructurePieceKind.ViaductRock);
            Assert.Equal(rock.Prefab, back.Prefab);
            Assert.Equal(rock.Position, back.Position);
            Assert.Equal(rock.YawDegrees, back.YawDegrees);
            Assert.Equal(rock.Scale, back.Scale);
            Assert.Equal(rock.Scale, Assert.Single(site.PiecesFor(c), p => p.Kind == StructurePieceKind.ViaductRock).Scale);
            Assert.All(site.Pieces.Where(p => p != back), p => Assert.Equal(1f, p.Scale));
            Assert.Equal(saved, BuiltBridges.Serialize());
        }
        finally { BuiltBridges.Reset(); }

        StructureAppendQueue.Reset();
        try
        {
            Vector2s zone = ZoneSystem.GetZone(rock.Position);
            StructureAppendQueue.Enqueue(new Dictionary<Vector2s, List<StructurePiece>> { [zone] = new() { rock, without[0] } });
            StructureAppendQueue.Load(StructureAppendQueue.Serialize());
            List<StructurePiece> back = StructureAppendQueue.ForZone(zone)!;
            Assert.Equal(rock.Scale, Assert.Single(back, p => p.Prefab == BuriedPieces.PierRockPrefab).Scale);
            Assert.Equal(1f, Assert.Single(back, p => p.Prefab != BuriedPieces.PierRockPrefab).Scale);
        }
        finally { StructureAppendQueue.Reset(); }
    }

    /// <summary>The rock's dome (BuriedPieces.PierRockTop, the measured grid at scale 1): its highest hit 8.4 m over its root,
    /// a miss off it, read between its points; the scales tried, smallest first.</summary>
    [Fact]
    public void TheRocksDomeIsTheMeasuredGrid()
    {
        Assert.Equal(8.4f, BuriedPieces.PierRockTop(2f, 1f), 3);
        Assert.Equal(-10.1f, BuriedPieces.PierRockTop(0f, -7f), 3);
        Assert.True(float.IsNaN(BuriedPieces.PierRockTop(-9f, 0f)));
        Assert.True(float.IsNaN(BuriedPieces.PierRockTop(40f, 0f)));
        Assert.Equal((8.4f + 8.3f) / 2f, BuriedPieces.PierRockTop(2.5f, 0f), 3);
        Assert.Equal(new[] { 0.5f, 0.75f, 1f }, BuriedPieces.PierRockScales);
    }

    /// <summary>
    /// A pier rock is rooted only where the finished ground under every one of its pier's shafts is known
    /// (DvergrViaduct.PierRockOf): ground not known under any one shaft, the first as the last, roots no rock there. The least
    /// of the shafts' grounds is not what is tested, as Mathf.Min drops a NaN unless it is the last read: ground not known under
    /// the first three shafts would root the rock on the others'.
    /// </summary>
    [Fact]
    public void GroundNotKnownUnderAnyShaftRootsNoPierRock()
    {
        var world = new Valley { Depth = 30f };
        RoadCrossing c = Jump(world)!;
        Assert.NotNull(c);
        Func<Vector2, float> known = StructureGround.At(world, TestRecord.Current);
        float along = float.NaN;
        for (float a = 0f; a <= c.Width && float.IsNaN(along); a += 0.5f)
            if (DvergrViaduct.PierRockOf(c, world, known, 0, a, BuriedPieces.PierRockScales[0]) != null) along = a;
        Assert.False(float.IsNaN(along), "a rock stands somewhere along the crossing on known ground");
        // The shafts' reads come first, one each, before the footing cross's.
        var reads = new List<Vector2>();
        DvergrViaduct.PierRockOf(c, world, p => { reads.Add(p); return known(p); }, 0, along, BuriedPieces.PierRockScales[0]);
        List<Vector2> shafts = reads.Take(4).ToList();
        Assert.Equal(4, shafts.Distinct().Count());
        foreach (Vector2 unknown in shafts)
            Assert.Null(DvergrViaduct.PierRockOf(c, world, p => p == unknown ? float.NaN : known(p), 0, along, BuriedPieces.PierRockScales[0]));
    }
}

