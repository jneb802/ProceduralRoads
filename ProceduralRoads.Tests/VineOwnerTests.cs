using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The one owner of hanging vines (Vines): the Dvergr viaduct's piers and corbels and black marble staircases' supports hang
/// theirs through it, each with its own values. Pinned here: the viaduct's pieces, vines and the rest, are the pinned ones
/// (the same floats), and a vine is dressing only: every other piece is the same with vines or none.
/// </summary>
public sealed class VineOwnerViaductTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public VineOwnerViaductTests() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); }
    public void Dispose() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); _scope.Dispose(); }

    /// <summary>FNV-1a over a text: the same in every process.</summary>
    internal static ulong Fnv(string s)
    {
        ulong h = 14695981039346656037UL;
        foreach (char c in s) { h ^= c; h *= 1099511628211UL; }
        return h;
    }

    /// <summary>Each piece as integers at a fixed precision (positions and health to 1e-4, angles to
    /// 1e-3): quantised, not printed, as .NET Framework and net10 print a float's last digit apart on a half-unit edge (net48 is
    /// the gate's .NET Framework run, not the game's Mono).</summary>
    internal static string Sig(IEnumerable<StructurePiece> ps) => string.Join("|", ps.Select(p => FormattableString.Invariant(
        $"{p.Kind}:{p.Prefab}@{Q(p.Position.x, 1e4f)},{Q(p.Position.y, 1e4f)},{Q(p.Position.z, 1e4f)}/{Q(p.PitchDegrees, 1e3f)},{Q(p.YawDegrees, 1e3f)},{Q(p.RollDegrees, 1e3f)}/{Q(p.HealthFraction, 1e4f)}")));

    private static long Q(float v, float scale) => (long)Math.Round((double)v * scale, MidpointRounding.AwayFromZero);

    private List<StructurePiece> All()
    {
        var pieces = new List<StructurePiece>();
        var river = new DvergrViaductTests.MistRiver();
        _scope.WithWorld(river);
        RoadCrossing r = DvergrViaductTests.River();
        for (int s = 1; s <= 12; s++)
        {
            pieces.AddRange(DvergrViaduct.Solve(r, river, s, TestRecord.Current));
            pieces.AddRange(DvergrViaduct.SolveComplete(r, river, s, TestRecord.Current));
        }
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear();
        var valley = new DvergrViaductTests.MistValley();
        _scope.WithWorld(valley);
        RoadCrossing v = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), valley, out _, TestRecord.Current)!;
        for (int s = 1; s <= 12; s++)
        {
            pieces.AddRange(DvergrViaduct.Solve(v, valley, s, TestRecord.Current));
            pieces.AddRange(DvergrViaduct.SolveComplete(v, valley, s, TestRecord.Current));
        }
        return pieces;
    }

    /// <summary>The viaduct's pieces on a river and over a valley, twelve seeds, ruined and whole, as pinned:
    /// every vine and every other piece the same, in the same order.</summary>
    [Fact]
    public void TheViaductLaysItsPinnedPieces()
    {
        List<StructurePiece> all = All();
        var vines = all.Where(p => p.Prefab == "vines").ToList();
        var rest = all.Where(p => p.Prefab != "vines").ToList();
        string got = FormattableString.Invariant($"{vines.Count} vines {Fnv(Sig(vines)):X16}, {rest.Count} others {Fnv(Sig(rest)):X16}");
        Assert.True(got == PinnedViaduct, "pinned " + PinnedViaduct + ", got " + got);
    }

    /// <summary>The viaduct's pieces, pinned as a signature: vines and the other pieces. An ornament is
    /// held to <see cref="DvergrViaduct.OrnamentMargin"/> rather than <see cref="DvergrViaduct.HoldMargin"/>: every
    /// ornament the stricter margin would leave out is laid (75 parapet arches on the river's deck near its ends, 7 to 11 m out, and one
    /// corbel out_1 in a valley ruin). The river's 32 m bay is laid, its bay piers on rocks
    /// on the bare bed (DvergrViaduct.RocksFor; their mounds are its road's, not stored here). The signature is quantised
    /// (<see cref="Sig"/>), so .NET Framework reads it as net10 does.</summary>
    private const string PinnedViaduct = "1945 vines 80D9B5182F32F00F, 15359 others ED01201088F0E6B4";
}

/// <summary>A black marble staircase held by its cornice columns hangs its pinned vines, its supports the
/// same (StairVineTests' flight on its bank).</summary>
public class VineOwnerStairTests
{
    private static float Slope(float x, float z) => 8.7f + z / 2f + (-1f - x);

    private static List<StructurePiece> Flight(int n) => Enumerable.Range(0, n).Select(i => new StructurePiece
    {
        Kind = StructurePieceKind.StairStep, Prefab = StairKit.BlackMarble.Stair, Position = new Vector3(0f, 10f + i, 1f + 2f * i), YawDegrees = 180f,
    }).ToList();

    [Fact]
    public void ACorniceFlightHangsItsPinnedVines()
    {
        List<StructurePiece> walking = Flight(40);
        var vines = new List<StructurePiece>();
        List<StructurePiece> supports = StairSupport.Lay(StairKit.BlackMarble, walking, Slope, (x, z) => Slope(x, z), vines: vines,
            biomeAt: (x, z) => Heightmap.Biome.Mistlands);
        string got = FormattableString.Invariant(
            $"{vines.Count} vines {VineOwnerViaductTests.Fnv(VineOwnerViaductTests.Sig(vines)):X16}, {supports.Count} supports {VineOwnerViaductTests.Fnv(VineOwnerViaductTests.Sig(supports)):X16}");
        Assert.True(got == PinnedCornice, "pinned " + PinnedCornice + ", got " + got);
    }

    /// <summary>The cornice staircase's pieces, pinned as a signature, quantised as the viaduct's pin is
    /// (<see cref="Sig"/>).</summary>
    private const string PinnedCornice = "17 vines 9F90FD1A7591CC88, 160 supports 3A86E1971B09354F";
}

/// <summary>Every vine piece is made by its one owner (Vines.Hang): outside Vines.cs no source names the vine's prefab (the
/// literal) or makes a piece of it (Vines.Prefab), and no structure has a vine member of its own. A caller asks the owner.</summary>
public class VineOwnerPinTests
{
    private static readonly System.Text.RegularExpressions.Regex Literal = new(@"""vines""");
    private static readonly System.Text.RegularExpressions.Regex Made = new(@"\bVines\.Prefab\b");
    private static readonly System.Text.RegularExpressions.Regex Old = new(@"\b(?:CorbelVine\w*|VineCurtainChance|VineGroundClear|VineTouch|VineHalfAcross|VineBelow|VineAbove|VineFront)\b");

    /// <summary>A source file's path under the sources' root, with forward slashes.</summary>
    private static string Rel(string root, string file) =>
        file.Substring(root.Length).Replace(System.IO.Path.DirectorySeparatorChar, '/').TrimStart('/');

    [Fact]
    public void OnlyTheOwnerMakesAVine()
    {
        string root = System.IO.Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src");
        string[] files = System.IO.Directory.GetFiles(root, "*.cs", System.IO.SearchOption.AllDirectories);
        Assert.True(files.Length > 50, $"only {files.Length} source files under {root}");
        Assert.Contains(files, f => Rel(root, f) == "Roads/Vines.cs");
        var hits = new List<string>();
        foreach (string file in files.OrderBy(f => f, StringComparer.Ordinal))
        {
            string rel = Rel(root, file);
            if (rel == "Roads/Vines.cs") continue;
            string text = System.IO.File.ReadAllText(file);
            string[] raw = text.Split('\n'), code = OwnerLiteralTests.Code(text).Split('\n');
            for (int i = 0; i < code.Length; i++)
            {
                // The literal in code, not in a comment (a comment's line is blank in the code view).
                if (Literal.IsMatch(raw[i]) && code[i].Trim().Length > 0) hits.Add($"{rel}:{i + 1}: the prefab named: {raw[i].Trim()}");
                if (Made.IsMatch(code[i])) hits.Add($"{rel}:{i + 1}: a vine made outside the owner: {code[i].Trim()}");
                if (Old.IsMatch(code[i])) hits.Add($"{rel}:{i + 1}: an old vine member: {code[i].Trim()}");
            }
        }
        Assert.True(hits.Count == 0, "Vines are made by their one owner (Vines.Hang, docs/OWNERS.md ornaments):\n" + string.Join("\n", hits));
    }

    /// <summary>The owner's callers: the viaduct's piers, black marble's supports and roadside clutter (its packs' vine pieces and the planner's flush ornament), and no other.</summary>
    [Fact]
    public void TheOwnersCallersAreTheViaductTheStaircasesSupportsAndRoadsideClutter()
    {
        string root = System.IO.Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src");
        var callers = new SortedSet<string>(StringComparer.Ordinal);
        var call = new System.Text.RegularExpressions.Regex(@"\bVines\.(?:Hang|OnCorbel|OnFace)\s*\(");
        foreach (string file in System.IO.Directory.GetFiles(root, "*.cs", System.IO.SearchOption.AllDirectories))
        {
            string rel = Rel(root, file);
            if (rel != "Roads/Vines.cs" && call.IsMatch(OwnerLiteralTests.Code(System.IO.File.ReadAllText(file)))) callers.Add(rel);
        }
        Assert.Equal(new[] { "Roads/DvergrViaduct.cs", "Roads/RoadClutterCatalog.cs", "Roads/RoadClutterPlanner.cs", "Roads/StairSupport.cs" }, callers);
    }

    /// <summary>A vine is dressing: its structure is held back by the zone its origin hangs in, never by a zone its box reaches
    /// across a border (its bounds are not measured, <see cref="BuriedPieces.BoundsOf"/>).</summary>
    [Fact]
    public void AVineHoldsItsStructureBackByItsOriginsZoneAlone()
    {
        StructurePiece vine = Vines.OnFace(new Vector2(RoadConstants.HalfZoneSize - 0.2f, 0f), 40f, 0f);
        Assert.False(BuriedPieces.BoundsOf(vine.Prefab, out _, out _));
        var zones = new HashSet<Vector2s>();
        StructurePlans.HeldZones(vine, zones);
        Assert.Equal(new[] { ZoneSystem.GetZone(vine.Position) }, zones);
    }
}
