using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Virtual piers: a viaduct pier's rock is no body
/// a walk keeps out of; the pier continued down through its rock to the ground, its virtual pier (DvergrViaduct.VirtualPier), is.
/// A walk or a road that meets the rock outside that column has the rock carved there by the one carve (RoadRockHit.Judged,
/// RoadRockPolicy.HowTaken), never removed whole; the pier stands on the rock under its column, which no walk enters.
/// </summary>
public sealed class VirtualPierTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _out;

    public VirtualPierTests(ITestOutputHelper output)
    {
        _out = output;
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    /// <summary>ViaductRockFootTests' valley at 30 m: a Mistlands pier at its limit that gets the smallest rock (scale 0.5).</summary>
    private sealed class Valley : WorldGenerator
    {
        public const float Top = 70f, Depth = 30f, Face = 6f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            return Mathf.Max(Top - Depth, Top - Mathf.Max(0f, 16f + Depth / Face - Mathf.Abs(wx)) * Face);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 64;
    }

    private (Valley world, RoadCrossing c, List<StructurePiece> laid, DvergrViaduct.PierRock rock) PierOnARock()
    {
        var world = new Valley();
        _scope.WithWorld(world);
        float bank = 16f + Valley.Depth / Valley.Face + 2f;
        RoadCrossing? c = DvergrViaduct.ValleyCrossing(new Vector2(-bank, 0f), new Vector2(bank, 0f), world, out string why, TestRecord.Current);
        Assert.True(c != null, why);
        List<StructurePiece> laid = DvergrViaduct.Solve(c!, world, world.GetSeed(), ruin: false, out DvergrViaduct.HoldReport report, TestRecord.Current, say: false);
        Assert.NotEmpty(laid);
        DvergrViaduct.PierRock rock = Assert.Single(report.Rocks);
        return (world, c!, laid, rock);
    }

    /// <summary>The laid footings of the pier on <paramref name="rock"/>: those over its rock, as ViaductRockFootTests finds them.</summary>
    private static List<StructurePiece> FootingsOn(RoadCrossing c, List<StructurePiece> laid, DvergrViaduct.PierRock rock)
    {
        float at = c.Along(new Vector2(rock.Root.x, rock.Root.z));
        return laid.Where(p => p.Prefab == DvergrViaduct.Footing && Mathf.Abs(c.Along(new Vector2(p.Position.x, p.Position.z)) - at) < 4f).ToList();
    }

    /// <summary>The walking box <paramref name="width"/> wide and a piece's run long (StairLayout.ClearanceOf, a floor) about
    /// <paramref name="centre"/>, heading along <paramref name="dir"/>, on <paramref name="surface"/>.</summary>
    private static StairClearance Walk(Vector2 centre, Vector2 dir, float surface, float width) =>
        StairLayout.ClearanceOf(false, centre - dir * (StairLayout.PieceRun * 0.5f), dir, StairLayout.Bearing(new Vector2(0f, 0f), dir), surface, width,
            StairLayout.PieceRun, 0);

    /// <summary>The virtual pier is the pier's four footings continued down through its rock: each laid footing's footprint
    /// (StairKeepOut.BodyOf) from the ground its rock's root stands on up to the rock's lowest point under them, where the
    /// footings end; a body (StairKeepOut.Built, read by every search, the road's check and the audit).</summary>
    [Fact]
    public void ThePierContinuedDownThroughItsRockIsABody()
    {
        var (world, c, laid, rock) = PierOnARock();
        List<StructurePiece> footings = FootingsOn(c, laid, rock);
        Assert.Equal(4, footings.Count);
        List<StructurePiece> column = DvergrViaduct.VirtualPier(c, rock, out float low, out float high);
        Assert.Equal(rock.Root.y, low);
        Assert.Equal(rock.Low, high);
        Assert.True(high > low);
        // One under each laid footing, on its footprint, turned as it is.
        Assert.Equal(4, column.Count);
        foreach (StructurePiece f in footings)
        {
            StairKeepOut.Box laidBody = StairKeepOut.BodyOf(f);
            Assert.Contains(column, v =>
            {
                StairKeepOut.Box b = StairKeepOut.BodyOf(v);
                return Vector2.Distance(b.Centre, laidBody.Centre) < 1e-3f && Mathf.Abs(Vector2.Dot(b.U, laidBody.U)) > 1f - 1e-4f
                    && Mathf.Abs(b.HalfU - laidBody.HalfU) < 1e-4f && Mathf.Abs(b.HalfV - laidBody.HalfV) < 1e-4f;
            });
            // The footing ends at the column's top or under it: the column and the pier are one body, no gap.
            Assert.True(laidBody.Low <= high + 1e-3f, $"footing bottom {laidBody.Low:F2} over the column's top {high:F2}");
        }

        StairKeepOut bodies = StairKeepOut.Built(c, world, TestRecord.Current)!;
        var columns = bodies.Boxes.Where(b => b.Kind == StructurePieceKind.ViaductPier && b.Low == low && b.High == high).ToList();
        Assert.Equal(4, columns.Count);
        // A walk in the column, under the footings, meets the pier.
        Vector2 centre = new Vector2(footings[0].Position.x, footings[0].Position.z);
        foreach (float width in new[] { 2f, 4f })
        {
            StairClearance under = Walk(centre, c.Direction, low, width);
            Assert.True(under.Centre.y - under.Half.y < high, "the walk must reach into the column");
            Assert.NotNull(bodies.MetAt(under, out StructurePieceKind kind));
            Assert.Equal(StructurePieceKind.ViaductPier, kind);
        }

    }

    /// <summary>A walk, 2 m or 4 m wide, standing in the pier's rock outside its virtual pier (the rock's top over the walk's
    /// bottom, as a generated deck flight's foot by 0.24 m): the
    /// rock is none, the walk meets no body (the road's check, StairKeepOut.FirstMet, says nothing): it is a walk in the
    /// pier's rock by construction (0.24 m under its top), which the rock pass carves in game.</summary>
    [Fact]
    public void AWalkInThePierRockOutsideItsVirtualPierIsNotRefused()
    {
        const float width = 4f;
        var (world, c, laid, rock) = PierOnARock();
        Vector2 dir = c.Direction, side = new(-dir.y, dir.x);
        Vector2 pier = new Vector2(rock.Root.x, rock.Root.z) - dir * (DvergrViaduct.RockNestAlong * rock.Scale) - side * (DvergrViaduct.RockNestAcross * rock.Scale);
        StairKeepOut with = StairKeepOut.Built(c, world, TestRecord.Current)!;
        // Round the pier, a walk heading along the deck whose bottom is 0.24 m under the rock's highest top under its footprint
        // (the rock's corner in it), clear of every body: the one nearest the pier.
        StairClearance? found = null;
        float best = float.PositiveInfinity;
        for (float u = -8f; u <= 8f; u += 0.5f)
            for (float v = -8f; v <= 8f; v += 0.5f)
            {
                Vector2 at = pier + dir * u + side * v;
                float highest = float.NegativeInfinity;
                for (float a = -StairLayout.PieceRun / 2f; a <= StairLayout.PieceRun / 2f + 1e-3f; a += 0.25f)
                    for (float s = -width / 2f; s <= width / 2f + 1e-3f; s += 0.25f)
                    {
                        Vector2 p = at + dir * a + side * s;
                        float top = rock.Top(p.x, p.y);
                        if (!float.IsNaN(top) && top > world.GetHeight(p.x, p.y)) highest = Mathf.Max(highest, top);
                    }
                if (float.IsNegativeInfinity(highest) || u * u + v * v >= best) continue;
                StairClearance walk = Walk(at, dir, highest - 0.24f - RockClearances.Bottom(0f), width);
                if (with.Meets(walk)) continue;
                found = walk;
                best = u * u + v * v;
            }
        Assert.True(found.HasValue, "no walk on the rock clear of its pier");
        StairClearance w = found!.Value;
        _out.WriteLine(FormattableString.Invariant($"walk at ({w.Centre.x:F1}, {w.Centre.z:F1}) bottom {w.Centre.y - w.Half.y:F2}"));
        Assert.False(with.Meets(w));
        Assert.Null(with.FirstMet(new[] { w }));
    }

    /// <summary>The support check after the carve: the rock pass takes only what of the rock the walks and roads meet, all of it
    /// outside the virtual pier, which no walk enters. Read on the rock under the column alone (every part of it outside carved
    /// away, the most a carve could take), the whole viaduct still holds: nothing that carries the deck or the walk under its
    /// margin (DvergrViaduct.MarginOf), as on the whole rock. The support model itself is unchanged (the rock's measured top,
    /// BuriedPieces.PierRockTop).</summary>
    [Fact]
    public void TheViaductHoldsOnTheRockUnderItsVirtualPierAlone()
    {
        var (world, c, laid, rock) = PierOnARock();
        List<StructurePiece> column = DvergrViaduct.VirtualPier(c, rock, out _, out _);
        var boxes = column.Select(StairKeepOut.BodyOf).ToList();
        bool InColumn(float x, float z) => boxes.Any(b =>
        {
            Vector2 d = new Vector2(x, z) - b.Centre, v = new(-b.U.y, b.U.x);
            return Mathf.Abs(Vector2.Dot(d, b.U)) <= b.HalfU + 1e-3f && Mathf.Abs(Vector2.Dot(d, v)) <= b.HalfV + 1e-3f;
        });
        Func<int, int, float> vertices = StructureGround.Vertices(world, TestRecord.Current);
        var rocks = new DvergrViaduct.PierRocks(new List<DvergrViaduct.PierRock> { rock });
        var whole = new ViaductSupport.Grounding(rocks.Over(vertices));
        var carved = new ViaductSupport.Grounding((x, z) => InColumn(x, z) ? rocks.On(vertices(x, z), x, z) : vertices(x, z));
        foreach (var (label, grounding) in new[] { ("whole", whole), ("carved to its virtual pier", carved) })
        {
            var weak = ViaductSupport.Of(grounding, laid).Where(DvergrViaduct.UnderMargin).ToList();
            Assert.True(weak.Count == 0, $"{label}: {weak.Count} under their margin: "
                + string.Join("; ", weak.OrderBy(h => h.Share).Take(6).Select(h => FormattableString.Invariant($"{h.Piece.Prefab} {h.Share:F2}"))));
        }
    }

    /// <summary>The rock pass on a viaduct pier's rock (one of the network's own structure pieces: StructurePlans.MarkerHash, no
    /// Piece): a box meets it outside the virtual pier, so it is cleared by the one carve, the live pass's and
    /// the bake's alike (RoadRockProbe.RunPass, RoadRockHit.Judged), whatever its size and even through a deck: carved, never
    /// removed whole; kept where it cannot be carved (no network view) or another peer owns it.</summary>
    [Fact]
    public void ThePierRockOutsideItsVirtualPierIsCarvedNeverRemovedWhole()
    {
        string name = BuriedPieces.PierRockPrefab;
        var natural = new List<string> { name };
        RoadRockHit Judge(bool owned = true, bool valid = true) =>
            RoadRockHit.Judged(name, 20f, new[] { name }, natural, true, true, false, false, null, false, true, valid, owned, structure: true);
        RoadRockHit ours = Judge();
        Assert.True(ours.Clears);
        Assert.True(ours.Structure);
        Assert.False(ours.DeckTakes);
        Assert.Equal(RoadRockHit.CarvedAsStructure, ours.Verdict);
        foreach (bool onDeck in new[] { false, true })
            foreach (float size in new[] { 1f, 20f, 60f })
                Assert.Equal(RoadRockPolicy.Taking.Carve, RoadRockPolicy.HowTaken(ours.Clears, ours.DeckTakes, onDeck, size, networked: true, structure: ours.Structure));
        Assert.Equal(RoadRockPolicy.Taking.Keep, RoadRockPolicy.HowTaken(ours.Clears, ours.DeckTakes, false, 20f, networked: false, structure: ours.Structure));
        RoadRockHit notOurs = Judge(owned: false);
        Assert.Equal(RoadRockHitKind.KeepNotOwner, notOurs.Kind);
        Assert.Equal(RoadRockHitKind.Keep, Judge(valid: false).Kind);
        // The pier's rock once carved is its fractured copy, the marker carried over (RoadRockCarve.Carve): still the pier's.
        var fracturedFrom = new Dictionary<string, List<string>> { [name + "_frac"] = new() { name } };
        Assert.True(RoadRockPolicy.IsStructureRock(RoadRockPolicy.PolicyNames(name, fracturedFrom), piece: false, marked: true));
        Assert.True(RoadRockPolicy.IsStructureRock(RoadRockPolicy.PolicyNames(name + "_frac", fracturedFrom), piece: false, marked: true));
        Assert.False(RoadRockPolicy.IsStructureRock(RoadRockPolicy.PolicyNames(name + "_frac", fracturedFrom), piece: false, marked: false));
        Assert.False(RoadRockPolicy.IsStructureRock(RoadRockPolicy.PolicyNames(name, fracturedFrom), piece: true, marked: true));
        Assert.False(RoadRockPolicy.IsStructureRock(new[] { "rock4_coast" }, piece: false, marked: true));
    }
}
