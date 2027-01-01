using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A railing's or a
/// parapet's piece (StructurePiece.Railing) may clip a Location its road does not go to and a zone the network keeps, recorded
/// for a [DRESSCLIP] line (NetworkGround.StructureRefusal, NetworkGround.Record); a walking piece, a support and a step block
/// there are refused, by the same one owner.
/// </summary>
public sealed class DressClipTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithZoneSystem().WithNetwork(server: true);

    public DressClipTests()
    {
        NetworkCutoff.Forget();
        NetworkGround.ForgetClips();
    }

    public void Dispose()
    {
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        NetworkCutoff.Forget();
        NetworkGround.ForgetClips();
        _scope.Dispose();
    }

    private static StructurePiece Floor(float x, float z) =>
        new() { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(x, 10f, z) };

    private static StructurePiece Rail(float x, float z, bool railing = true) =>
        new() { Kind = StructurePieceKind.Beam, Prefab = BridgeLayout.BeamPrefab, Position = new Vector3(x, 11f, z), Railing = railing };

    [Fact]
    public void ARailingInAForeignLocationIsLetClipAndRecordedItsWalkAndSupportsAreRefused()
    {
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(10f, 0f), 3f) });
        var none = Array.Empty<RoadLocationProtection.Targets>();

        var clips = new List<NetworkGround.Clip>();
        Assert.Null(NetworkGround.StructureRefusal(new[] { Floor(0f, 0f), Rail(9f, 0f) }, none, out _, clips: clips));
        NetworkGround.Clip clip = Assert.Single(clips);
        Assert.Equal(new Vector3(9f, 11f, 0f), clip.Piece.Position);
        Assert.Equal("location ? at (10.0, 0.0) r=3.0", clip.Entered(_ => null));
        Assert.Equal("location Runestone at (10.0, 0.0) r=3.0", clip.Entered(_ => "Runestone"));

        // The same piece not a railing's, the walk, and a support there: refused as before.
        string? notRailing = NetworkGround.StructureRefusal(new[] { Floor(0f, 0f), Rail(9f, 0f, railing: false) }, none, out _);
        Assert.True(notRailing != null && notRailing.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal), notRailing ?? "not refused");
        Assert.NotNull(NetworkGround.StructureRefusal(new[] { Floor(9f, 0f) }, none, out _));
        var support = new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "blackmarble_out_1", Position = new Vector3(9f, 8f, 0f) };
        Assert.NotNull(NetworkGround.StructureRefusal(new[] { Floor(0f, 0f), support }, none, out _));

        // Its ground there is not needed: a railing's piece is never on ground not known.
        Func<int, int, float> unknown = (_, _) => float.NaN;
        Assert.Null(StructureGround.FirstOnUnknownGround(new[] { Rail(9f, 0f) }, unknown));
        Assert.NotNull(StructureGround.FirstOnUnknownGround(new[] { Rail(9f, 0f, railing: false) }, unknown));
    }

    [Fact]
    public void ARailingClippingAKeptZoneIsLetClipAndRecordedOneLaidInItAndTheWalkAreRefused()
    {
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        using IDisposable planning = NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { new(1, 0) }, 0f);
        var none = Array.Empty<RoadLocationProtection.Targets>();

        // A beam laid in zone (0, 0) whose body reaches over x = 32 into the kept zone (1, 0).
        var clips = new List<NetworkGround.Clip>();
        Assert.Null(NetworkGround.StructureRefusal(new[] { Floor(20f, 0f), Rail(31.5f, 0f) }, none, out _, clips: clips));
        Assert.Equal("kept zone (1, 0)", Assert.Single(clips).Entered(_ => null));
        // It holds its structure back by the zone it is laid in alone (StructurePlans.HeldZones): the build lays it.
        Assert.DoesNotContain(new Vector2s(1, 0), StructurePlans.ZonesOf(new[] { Rail(31.5f, 0f) }));

        // Not a railing's, laid in the kept zone, or a walking piece there: refused as before.
        string? notRailing = NetworkGround.StructureRefusal(new[] { Floor(20f, 0f), Rail(31.5f, 0f, railing: false) }, none, out _);
        Assert.True(notRailing != null && notRailing.StartsWith(NetworkGround.InAvoidedZone, StringComparison.Ordinal), notRailing ?? "not refused");
        Assert.NotNull(NetworkGround.StructureRefusal(new[] { Floor(20f, 0f), Rail(40f, 0f) }, none, out _));
        Assert.NotNull(NetworkGround.StructureRefusal(new[] { Floor(40f, 0f) }, none, out _));
    }

    private const string StairA = "staircase (0.0, 0.0) -> (0.0, 2.0)";
    private const string BridgeA = "bridge or viaduct (1.0, 1.0) -> (2.0, 2.0)";

    private static StructurePiece Post(float x, float z) =>
        new() { Kind = StructurePieceKind.Post, Prefab = BridgeLayout.RailPostPrefab, Position = new Vector3(x, 11f, z), Railing = true };

    private static List<NetworkGround.Clip> ClipsOf(params StructurePiece[] pieces)
    {
        var clips = new List<NetworkGround.Clip>();
        NetworkGround.ClipsOf(pieces, Array.Empty<RoadLocationProtection.Targets>(), clips);
        return clips;
    }

    [Fact]
    public void TheRecordKeepsOnlyStoredRoadsStructuresAndLogsThoseBuilt()
    {
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(10f, 0f), 3f) });
        List<NetworkGround.Clip> clips = ClipsOf(Floor(0f, 0f), Rail(9f, 0f));
        Assert.Single(clips);

        // Structure A, its road stored: kept.
        NetworkGround.Keep(new[] { new NetworkGround.Clipped(StairA, clips) });
        // B at the same ends, its road refused after its structure passed: its written footprint is never kept, so A stands.
        var refusedRoad = new RoadNetworkGenerator.ManualAppend();
        refusedRoad.Clipped.Add(new NetworkGround.Clipped(StairA, new List<NetworkGround.Clip>()));
        // A structure stored with nothing clipping keeps nothing and takes nothing away.
        NetworkGround.Keep(new[] { new NetworkGround.Clipped(StairA, new List<NetworkGround.Clip>()) });

        List<string> lines = NetworkGround.ClipLines(new[] { StairA, BridgeA }, c => c == new Vector2(10f, 0f) ? "Runestone" : null);
        Assert.Equal(new[]
        {
            "[DRESSCLIP] staircase (0.0, 0.0) -> (0.0, 2.0): its wood_beam at (9.0, 0.0, 11.0) in location Runestone at (10.0, 0.0) r=3.0",
            "[DRESSCLIP] structures built with a railing or parapet clipping a location or a kept zone: 1; clips: 1 (1 in a location, 0 in a kept zone)",
        }, lines);
        // Not built: not logged.
        Assert.Equal("[DRESSCLIP] structures built with a railing or parapet clipping a location or a kept zone: 0; clips: 0 (0 in a location, 0 in a kept zone)",
            Assert.Single(NetworkGround.ClipLines(new[] { BridgeA }, _ => null)));
    }

    [Fact]
    public void EveryDistinctClipIsSaidTwoLocationsOnOneStructureAndOnePieceInTwoFootprints()
    {
        // Rails at opposite ends of one bridge, each in a Location of its own; and one more rail in two overlapping footprints.
        RoadLocationProtection.Set(new[]
        {
            new RoadLocationProtection.Footprint(new Vector2(10f, 0f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(-10f, 0f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(0f, 30f), 3f),
            new RoadLocationProtection.Footprint(new Vector2(1f, 30f), 3f),
        });
        List<NetworkGround.Clip> clips = ClipsOf(Floor(0f, 0f), Rail(9f, 0f), Rail(-9f, 0f), Rail(0.5f, 30f));
        Assert.Equal(4, clips.Count);
        NetworkGround.Keep(new[] { new NetworkGround.Clipped(BridgeA, clips) });

        List<string> lines = NetworkGround.ClipLines(new[] { BridgeA }, _ => null);
        Assert.Equal(5, lines.Count);
        Assert.Contains(lines, l => l.Contains("at (9.0, 0.0, 11.0) in location ? at (10.0, 0.0) r=3.0"));
        Assert.Contains(lines, l => l.Contains("at (-9.0, 0.0, 11.0) in location ? at (-10.0, 0.0) r=3.0"));
        Assert.Contains(lines, l => l.Contains("at (0.5, 30.0, 11.0) in location ? at (0.0, 30.0) r=3.0"));
        Assert.Contains(lines, l => l.Contains("at (0.5, 30.0, 11.0) in location ? at (1.0, 30.0) r=3.0"));
        Assert.Equal("[DRESSCLIP] structures built with a railing or parapet clipping a location or a kept zone: 1; clips: 4 (4 in a location, 0 in a kept zone)", lines[4]);
    }

    [Fact]
    public void APieceInALocationAndAKeptZoneIsTwoClips()
    {
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(33f, 0f), 3f) });
        using IDisposable planning = NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { new(1, 0) }, 0f);
        List<NetworkGround.Clip> clips = ClipsOf(Floor(20f, 0f), Rail(31.5f, 0f));
        Assert.Equal(2, clips.Count);
        Assert.Equal("location ? at (33.0, 0.0) r=3.0", clips[0].Entered(_ => null));
        Assert.Equal("kept zone (1, 0)", clips[1].Entered(_ => null));
    }

    [Fact]
    public void ABridgesRecordIsTheLayItsKitAndWearBuild()
    {
        // The weathered lay is missing the rail at x = 9; the whole lay has it. Both have the rail at x = 5.
        StructurePiece[] weathered = { Floor(0f, 0f), Rail(5f, 0f) };
        StructurePiece[] whole = { Floor(0f, 0f), Rail(5f, 0f), Rail(9f, 0f) };

        // A clip unique to the rail the weathered bridge is missing: none for the weathered bridge built.
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(10f, 0f), 3f) });
        var lays = new List<NetworkGround.KitClips>
        {
            new(BridgeStructures.Kit.WoodRail, true, ClipsOf(weathered)),
            new(BridgeStructures.Kit.WoodRail, false, ClipsOf(whole)),
        };
        Assert.Empty(NetworkGround.ClipsLaid(lays, BridgeStructures.Kit.WoodRail, weathered: true));
        Assert.Single(NetworkGround.ClipsLaid(lays, BridgeStructures.Kit.WoodRail, weathered: false));
        // Another kit, or none: nothing of these lays.
        Assert.Empty(NetworkGround.ClipsLaid(lays, BridgeStructures.Kit.Stone, weathered: false));
        Assert.Empty(NetworkGround.ClipsLaid(lays, null, weathered: false));

        // A clip common to both lays: one, not one a lay.
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(5f, 0f), 1.5f) });
        Assert.Equal(2, ClipsOf(weathered.Concat(whole).ToArray()).Count);
        lays = new List<NetworkGround.KitClips>
        {
            new(BridgeStructures.Kit.WoodRail, true, ClipsOf(weathered)),
            new(BridgeStructures.Kit.WoodRail, false, ClipsOf(whole)),
        };
        List<NetworkGround.Clip> laid = NetworkGround.ClipsLaid(lays, BridgeStructures.Kit.WoodRail, weathered: true);
        Assert.Single(laid);
        NetworkGround.Keep(new[] { new NetworkGround.Clipped(BridgeA, laid) });
        Assert.EndsWith("clips: 1 (1 in a location, 0 in a kept zone)", NetworkGround.ClipLines(new[] { BridgeA }, _ => null).Last());
    }

    [Fact]
    public void APostTwoStaircasesMeetingShareIsSaidOnce()
    {
        // Two staircases met end to end each dress the corner's post (StairRailing.LeaveShared leaves one standing): one clip.
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(10f, 0f), 3f) });
        const string stairB = "staircase (0.0, 2.0) -> (0.0, 4.0)";
        NetworkGround.Keep(new[]
        {
            new NetworkGround.Clipped(StairA, ClipsOf(Floor(0f, 0f), Post(9f, 0f))),
            new NetworkGround.Clipped(stairB, ClipsOf(Floor(0f, 2f), Post(9.02f, 0f))),
        });
        List<string> lines = NetworkGround.ClipLines(new[] { StairA, stairB }, _ => null);
        Assert.Equal(2, lines.Count);
        Assert.StartsWith("[DRESSCLIP] " + StairA, lines[0]);
        Assert.Equal("[DRESSCLIP] structures built with a railing or parapet clipping a location or a kept zone: 1; clips: 1 (1 in a location, 0 in a kept zone)", lines[1]);

        // Posts apart are two.
        NetworkGround.ForgetClips();
        NetworkGround.Keep(new[]
        {
            new NetworkGround.Clipped(StairA, ClipsOf(Floor(0f, 0f), Post(9f, 0f))),
            new NetworkGround.Clipped(stairB, ClipsOf(Floor(0f, 2f), Post(9f, 1.5f))),
        });
        Assert.EndsWith("structures built with a railing or parapet clipping a location or a kept zone: 2; clips: 2 (2 in a location, 0 in a kept zone)",
            NetworkGround.ClipLines(new[] { StairA, stairB }, _ => null).Last());
    }

    [Fact]
    public void AStaircasesRailingIsMarkedAndItsStepsAndSupportsAreNot()
    {
        var world = new FlatWorld(10f);
        _scope.WithWorld(world);
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, 2f), Width = StairWidth.TwoStairsMetres, Kit = StairKit.BlackMarble };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.BlackMarble.Stair, Position = new Vector3(0f, 10f, 1f), YawDegrees = 180f });
        List<StructurePiece> dressed = StairKit.BlackMarble.Dress(run, (x, z) => world.GetHeight(x, z), StructureGround.Vertices(world, TestRecord.Current), weathered: false);
        Assert.Contains(dressed, p => p.Railing && StairRailing.IsParapet(p.Prefab));
        Assert.DoesNotContain(dressed, p => p.Railing && (p.Walked || p.Kind == StructurePieceKind.StairSupport));
    }

    private sealed class FlatWorld : WorldGenerator
    {
        private readonly float _height;
        public FlatWorld(float height) => _height = height;
        public override float GetHeight(float wx, float wy) => _height;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 1;
    }
}
