using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The Dvergr viaduct's pier ceiling (DvergrViaduct.PierCeiling): 26 m, over a valley and over a ship's
/// way alike; the game's support rule (DvergrViaduct.Solve, SupportGraph) judges every pier under it,
/// and a viaduct with a piece carrying its deck under the margin (DvergrViaduct.HoldMargin) is refused, never laid.
/// </summary>
public sealed class ViaductPierCeilingTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public ViaductPierCeilingTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    /// <summary>A dry valley whose floor stands <paramref name="depth"/> under its 80 m flats, 16 m wide, its faces of 2.</summary>
    private static DvergrViaductTests.MistValley Valley(float depth) => new() { Top = 80f, Depth = depth, FloorHalf = 8f, Face = 2f };

    /// <summary><see cref="Valley"/> outside the Mistlands, where no rock stands under a pier (RoadRules.PierRock: the Mistlands
    /// override alone lays one, DvergrViaduct.RocksFor): the support rule alone holds its piers, as a sweep of the margin needs.</summary>
    private static DvergrViaductTests.MistValley BareValley(float depth) => new() { Top = 80f, Depth = depth, FloorHalf = 8f, Face = 2f, Biome = Heightmap.Biome.Plains };

    /// <summary>The weakest share of its least (ViaductSupport.Held.Share) of the pieces of <paramref name="laid"/> the
    /// support rule may not leave out (every one but an ornament, DvergrViaduct.IsOrnament), on the ground the solve grounds
    /// them on: the finished ground with the rocks it laid under its piers (the report's, DvergrViaduct.RocksFor; the
    /// Mistlands' rock feet).</summary>
    private static (float share, string prefab) WeakestCarrying(RoadCrossing c, WorldGenerator world, List<StructurePiece> laid,
        DvergrViaduct.HoldReport report)
    {
        var weakest = (share: float.PositiveInfinity, prefab: "");
        var grounding = new ViaductSupport.Grounding(new DvergrViaduct.PierRocks(report.Rocks).Over(StructureGround.Vertices(world, TestRecord.Current)));
        foreach (ViaductSupport.Held h in ViaductSupport.Of(grounding, laid))
            if (!float.IsNaN(h.Support) && !DvergrViaduct.IsOrnament(h.Piece) && h.Share < weakest.share) weakest = (h.Share, h.Piece.Prefab);
        return weakest;
    }

    /// <summary>A valley jump on piers of 25 to 26 m (the search's own probe, DvergrViaduct.ValleyCrossing) is a viaduct, and
    /// the support rule holds every piece of it, whole and ruined, at the margin: the corbel band's top course rests on
    /// the pier's iron plates (DvergrViaduct.CorbelBand), so its outer blocks hold at 26 m.</summary>
    [Fact]
    public void AValleyViaductOnTwentySixMetrePiersHoldsEveryCarryingPieceAtTheMargin()
    {
        Assert.Equal(26f, DvergrViaduct.PierCeiling);
        var world = Valley(26f);
        _scope.WithWorld(world);
        RoadCrossing? c = DvergrViaduct.ValleyCrossing(new Vector2(-32f, 0f), new Vector2(32f, 0f), world, out string why, TestRecord.Current);
        Assert.True(c != null, why);
        float tallest = DvergrViaduct.TallestPier(c!, world, TestRecord.Current);
        Assert.InRange(tallest, 25f, DvergrViaduct.PierCeiling);
        Assert.Empty(DvergrViaduct.Mounds(c!, world, TestRecord.Current));
        foreach (bool ruin in new[] { false, true })
        {
            List<StructurePiece> laid = DvergrViaduct.Solve(c!, world, world.GetSeed(), ruin, out DvergrViaduct.HoldReport report, TestRecord.Current, say: false);
            Assert.True(laid.Count > 0, $"ruin {ruin}: refused, {report.Unheld.Count} carrying piece(s) under the margin");
            Assert.Empty(report.Unheld);
            var (share, prefab) = WeakestCarrying(c!, world, laid, report);
            Assert.True(share >= DvergrViaduct.HoldMargin, $"ruin {ruin}, piers {tallest:F1} m: {prefab} at {share:F2} of its least");
        }
    }

    /// <summary>A ship's way (DvergrViaduct.ShipWayUnder: its 32 m navigation bay, the pier on the way's line left out) has
    /// the one ceiling, 26 m, as a valley: a river viaduct on piers of 24 and 26 m needs no mound, is offered
    /// (DvergrViaduct.Refusal) and is laid, whole and ruined, with every carrying piece at the margin or more (18 to 27 m
    /// laid), and the check before its road is stored
    /// (DvergrViaduct.Refuses) agrees. Its bay, beyond what piers this tall carry, is left open over the modules they do not carry (StandsOf).</summary>
    [Theory]
    [InlineData(24f)]
    [InlineData(26f)]
    public void AShipWayViaductOnPiersToTheCeilingIsLaid(float pier)
    {
        var river = new DvergrViaductTests.MistRiver { Bank = 26f + pier, Bed = 26f };
        _scope.WithWorld(river);
        RoadCrossing c = DvergrViaductTests.River();
        Assert.NotNull(DvergrViaduct.ShipWayUnder(c, river));
        BridgeLayout.ShipWay way = DvergrViaduct.ShipWayUnder(c, river)!.Value;
        // The navigation bay: the pier on the way's line left out, its piers half a bay either side of it.
        Assert.Contains(DvergrViaduct.PierAlongs(c, river, TestRecord.Current), a => Mathf.Abs(a - DvergrViaduct.BayPiers(way).near) < 1e-3f);
        Assert.Contains(DvergrViaduct.PierAlongs(c, river, TestRecord.Current), a => Mathf.Abs(a - DvergrViaduct.BayPiers(way).far) < 1e-3f);
        float tallest = DvergrViaduct.TallestPier(c, river, TestRecord.Current);
        Assert.InRange(tallest, pier - 1.5f, DvergrViaduct.PierCeiling);
        Assert.Null(DvergrViaduct.Refusal(c, river, TestRecord.Current));
        // Under the one ceiling a ship's way needs no mound.
        Assert.Empty(DvergrViaduct.Mounds(c, river, TestRecord.Current));
        // Its deck stands over the ship, but piers this tall carry its 32 m bay even on a mound and a rock (DvergrViaduct.Stand)
        // no further than a few modules: the deck is left open over the modules they do not carry, in whole modules centred on
        // the way, as the wooden and stone kits open whole bays.
        DvergrViaduct.PierStands stands = DvergrViaduct.StandsOf(c, river, DvergrViaduct.DeckHeight(c, river, TestRecord.Current), earth: true, TestRecord.Current)!;
        Assert.True(stands.Open);
        Assert.True(stands.Gap > 0f);
        Assert.Equal(1, Mathf.RoundToInt(stands.Gap / DvergrViaduct.Module) % 2);
        Assert.All(stands.Stands, s => Assert.False(s.Raised));
        var floors = DvergrViaduct.SolveComplete(c, river, river.GetSeed(), TestRecord.Current)
            .Where(p => p.Kind == StructurePieceKind.ViaductDeck && p.Prefab == DvergrViaduct.Floor).Select(p => c.Along(new Vector2(p.Position.x, p.Position.z))).ToList();
        Assert.DoesNotContain(floors, a => Mathf.Abs(a - way.Centre) < stands.Gap * 0.5f - 0.01f);
        Assert.Contains(floors, a => Mathf.Abs(Mathf.Abs(a - way.Centre) - (stands.Gap * 0.5f + DvergrViaduct.Module * 0.5f)) < 0.05f);
        foreach (bool ruin in new[] { false, true })
        {
            List<StructurePiece> laid = DvergrViaduct.Solve(c, river, river.GetSeed(), ruin, out DvergrViaduct.HoldReport report, TestRecord.Current, say: false);
            Assert.True(laid.Count > 0, $"ruin {ruin}, piers {tallest:F1} m: refused, {report.Unheld.Count} carrying piece(s) under the margin");
            Assert.Empty(report.Unheld);
            var (share, prefab) = WeakestCarrying(c, river, laid, report);
            Assert.True(share >= DvergrViaduct.HoldMargin, $"ruin {ruin}, piers {tallest:F1} m: {prefab} at {share:F2} of its least");
        }
        // The check before a road is stored asks the solve as the structures are worn (StructureWear.Enabled, from its record).
        Assert.False(DvergrViaduct.Refuses(c, river, river.GetSeed(), TestRecord.Current), $"a river viaduct on {tallest:F1} m piers is refused");
    }

    /// <summary>Viaducts over valleys from 20 m to 34 m deep, laid as they stand (DvergrViaduct.Solve asks no ceiling, as for
    /// a deck stored taller than the rules build): each is laid with every carrying piece at the margin or more, or not at
    /// all. A piece held under the margin but not broken refuses the viaduct as one broken does: the sweep reaches piers just
    /// over the 26-27 m that the plates hold, where a carrying piece stands under the margin unbroken, and nothing is laid.</summary>
    [Fact]
    public void AViaductWithACarryingPieceUnderTheMarginIsRefusedNotLaid()
    {
        int laidCount = 0, underNotBroken = 0;
        for (float depth = 20f; depth <= 34f; depth += 1f)
        {
            var world = BareValley(depth);
            _scope.WithWorld(world);
            RoadCrossing c = RoadCrossing.Between(new Vector2(-32f, 0f), new Vector2(32f, 0f), 80f - depth, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
            c.ValleyJump = true;
            List<StructurePiece> laid = DvergrViaduct.Solve(c, world, world.GetSeed(), false, out DvergrViaduct.HoldReport report, TestRecord.Current, say: false);
            string at = FormattableString.Invariant($"{depth} m deep, piers {DvergrViaduct.TallestPier(c, world, TestRecord.Current):F1} m");
            if (laid.Count == 0)
            {
                Assert.True(report.Unheld.Count > 0, $"{at}: nothing laid and nothing under the margin");
                if (report.Falling.Count == 0) underNotBroken++;
                continue;
            }
            laidCount++;
            Assert.Empty(report.Unheld);
            var (share, prefab) = WeakestCarrying(c, world, laid, report);
            Assert.True(share >= DvergrViaduct.HoldMargin, $"{at}: laid with {prefab} at {share:F2} of its least");
        }
        Assert.True(laidCount > 0, "the sweep should lay some");
        Assert.True(underNotBroken > 0, "the sweep should refuse one whose carrying pieces are under the margin but not broken");
    }

    /// <summary>The check made before a road is stored (BridgeStructures.BuiltInNoKit, through the viaduct's own verdict,
    /// DvergrViaduct.Refuses) refuses a viaduct whose carrying piece stands under the margin unbroken, as its solve does: over
    /// the same sweep, each depth's verdict is its solve's (whole or ruined as StructureWear.Enabled says), and at least one
    /// depth is refused with no piece broken. Else a road would be stored up to a viaduct that lays nothing.</summary>
    [Fact]
    public void TheCheckBeforeARoadIsStoredRefusesAViaductUnderTheMarginAsItsSolveDoes()
    {
        int refusedUnbroken = 0;
        for (float depth = 20f; depth <= 34f; depth += 1f)
        {
            var world = BareValley(depth);
            _scope.WithWorld(world);
            RoadCrossing c = RoadCrossing.Between(new Vector2(-32f, 0f), new Vector2(32f, 0f), 80f - depth, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
            c.ValleyJump = true;
            c.Kit = BridgeStructures.Kit.DvergrViaduct;
            bool solveRefuses = DvergrViaduct.Solve(c, world, world.GetSeed(), StructureWear.Enabled(TestRecord.Current), out DvergrViaduct.HoldReport report, TestRecord.Current, say: false).Count == 0
                && report.Unheld.Count > 0;
            string at = FormattableString.Invariant($"{depth} m deep, piers {DvergrViaduct.TallestPier(c, world, TestRecord.Current):F1} m");
            Assert.True(solveRefuses == DvergrViaduct.Refuses(c, world, world.GetSeed(), TestRecord.Current), $"{at}: Refuses disagrees with the solve ({solveRefuses})");
            Assert.True(solveRefuses == BridgeStructures.BuiltInNoKit(c, world, TestRecord.Current), $"{at}: BuiltInNoKit disagrees with the solve ({solveRefuses})");
            if (solveRefuses && report.Falling.Count == 0) refusedUnbroken++;
        }
        Assert.True(refusedUnbroken > 0, "the sweep should refuse, before its road is stored, a viaduct under the margin with nothing broken");
    }

    /// <summary>A support not read (NaN, ViaductSupport.Held) is no reading: never a piece under the margin
    /// (DvergrViaduct.UnderMargin), so it neither refuses the viaduct (HoldReport.Unheld) nor is left out; a read one under
    /// the margin is.</summary>
    [Fact]
    public void ASupportNotReadIsNeverUnderTheMargin()
    {
        var floor = new StructurePiece { Kind = StructurePieceKind.ViaductDeck, Prefab = DvergrViaduct.Floor };
        Assert.False(DvergrViaduct.UnderMargin(new ViaductSupport.Held(floor, float.NaN, 20f)));
        Assert.True(DvergrViaduct.UnderMargin(new ViaductSupport.Held(floor, 20f * (DvergrViaduct.HoldMargin - 0.01f), 20f)));
        Assert.False(DvergrViaduct.UnderMargin(new ViaductSupport.Held(floor, 20f * (DvergrViaduct.HoldMargin + 0.01f), 20f)));
    }

    /// <summary>The corbel band's iron plates (DvergrViaduct.CorbelBand) stay hidden on a whole viaduct, its ornaments left
    /// out at the margin (DvergrViaduct.Hold) or not, on piers of 14 to 27 m: every point of every plate's top face has black
    /// marble laid on it, the two plates under the top course (4 m under the deck) the core's blocks, a shaft's head plate
    /// (8 m under the deck) the core's blocks and the corbels beside them; no piece the rule left out stood on a plate (those
    /// left out are the top course's outermost corbels and, on 26 m piers and over, its corner pieces, none over a plate).
    /// Only a ruin, taking a corbel, shows the iron under it, as vanilla's ruins do.</summary>
    [Fact]
    public void EveryIronPlateIsCoveredByMarbleOnAWholeViaduct()
    {
        foreach (float depth in new[] { 14f, 22f, 24f, 26f, 27f })
        {
            var world = Valley(depth);
            _scope.WithWorld(world);
            RoadCrossing? c = DvergrViaduct.ValleyCrossing(new Vector2(-32f, 0f), new Vector2(32f, 0f), world, out string why, TestRecord.Current);
            Assert.True(c != null, why);
            float deck = DvergrViaduct.DeckHeight(c!, world, TestRecord.Current);
            List<StructurePiece> laid = DvergrViaduct.Solve(c!, world, world.GetSeed(), false, out DvergrViaduct.HoldReport report, TestRecord.Current, say: false);
            Assert.NotEmpty(laid);
            var plates = laid.Where(p => p.Kind == StructurePieceKind.ViaductPier && p.Prefab == DvergrViaduct.Floor).ToList();
            Assert.NotEmpty(plates);
            var marble = laid.Where(p => p.Prefab.StartsWith("blackmarble_", StringComparison.Ordinal)).ToList();
            foreach (StructurePiece plate in plates)
            {
                bool top = plate.Position.y > deck - 6f;
                Assert.True(BuriedPieces.BoundsOf(plate.Prefab, out Vector3 pMin, out Vector3 pMax), plate.Prefab);
                float above = plate.Position.y + pMax.y + 0.05f;
                for (float du = pMin.x + 0.1f; du < pMax.x; du += 0.2f)
                    for (float dv = pMin.z + 0.1f; dv < pMax.z; dv += 0.2f)
                    {
                        var point = new Vector3(plate.Position.x + du, above, plate.Position.z + dv);
                        string at = FormattableString.Invariant($"{depth} m, plate ({plate.Position.x:F1}, {plate.Position.y - deck:F1} under the deck, {plate.Position.z:F1}) at ({point.x:F2}, {point.z:F2})");
                        List<StructurePiece> on = marble.Where(m => Contains(m, point)).ToList();
                        Assert.True(on.Count > 0, $"{at}: iron shows, no marble on it");
                        if (top) Assert.True(on.Any(m => !DvergrViaduct.IsOrnament(m)), $"{at}: only an ornament on a top-course plate");
                        Assert.False(report.DroppedPieces.Any(m => Contains(m, point)), $"{at}: a piece left out stood on it");
                    }
            }
        }
    }

    /// <summary>Whether <paramref name="point"/> is inside <paramref name="p"/>'s measured bounds (BuriedPieces.BoundsOf),
    /// turned about the vertical by its yaw (a quarter turn's multiple, as every viaduct piece is laid).</summary>
    private static bool Contains(StructurePiece p, Vector3 point)
    {
        if (!BuriedPieces.BoundsOf(p.Prefab, out Vector3 min, out Vector3 max)) return false;
        Vector3 d = Quaternion.Euler(0f, -p.YawDegrees, 0f) * (point - p.Position);
        const float e = 1e-3f;
        return d.x > min.x + e && d.x < max.x - e && d.y > min.y + e && d.y < max.y - e && d.z > min.z + e && d.z < max.z - e;
    }
}
