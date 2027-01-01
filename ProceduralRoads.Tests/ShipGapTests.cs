using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The navigation gap: a river the world generator laid gets one, within the river's part of the crossing and over its
/// deepest water there (not the deepest water the whole crossing measured); water off a river gets one where a ship floats
/// for a ship's way across (<see cref="RoadCrossingDetector.FairwayMinDepth"/>, <see cref="Ships.NarrowestWay"/>), over
/// its deepest water; as wide as a longship's way at the deck's height and none under a deck it passes under
/// (<see cref="Ships"/>), river or not, for every kit: the wooden kit, the stone kit, the Dvergr wood bridge (in whole
/// bays of its grid) and the Dvergr viaduct (in modules).
/// </summary>
public sealed class ShipGapTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public ShipGapTests() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); }
    public void Dispose() { RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); _scope.Dispose(); }

    /// <summary>Banks at <see cref="Bank"/> for |x| &gt; <see cref="BedHalf"/>, a bed between (26 m, or <see cref="Bed"/>),
    /// the water at sea level; a river whose centreline runs along x = <see cref="RiverLine"/> (its weight one at the line,
    /// none <see cref="RiverHalf"/> out, as the game's), or none.</summary>
    private sealed class Channel : WorldGenerator
    {
        /// <summary>Its banks' height; set, the ground changed: the lattice the ground before roads is read through is forgotten, as a change of the ground does.</summary>
        public float Bank { get => m_bank; set { m_bank = value; RoadStairRuns.ForgetGround(); } }
        private float m_bank = 34f;
        public float BedHalf = 30f;
        public Func<float, float>? Bed;
        public float? RiverLine = 6f;
        public float RiverHalf = 40f;
        public Heightmap.Biome Biome = Heightmap.Biome.Meadows;
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) <= BedHalf ? Bed?.Invoke(wx) ?? 26f : Bank;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = RiverLine is float line ? Mathf.Max(0f, 1f - Mathf.Abs(wx - line) / RiverHalf) : 0f;
            width = RiverLine.HasValue ? 2f * RiverHalf : 0f;
        }
        public override int GetSeed() => 76;
    }

    /// <summary>Bank to bank across the channel, its measured fairway (the deepest water) 15 m left of the middle, 16 m
    /// out from the near bank: 21 m short of the river's centreline at x = 6 (37 m out).</summary>
    private static RoadCrossing Crossing() =>
        RoadCrossing.Between(new Vector2(-31f, 0f), new Vector2(31f, 0f), 26f, new Vector2(-15f, 0f), 10f, CrossingKind.Bridge);

    private const float RiverAlong = 37f;

    private static float Along(RoadCrossing c, StructurePiece p) => c.Along(new Vector2(p.Position.x, p.Position.z));

    private (RoadCrossing c, Channel w) Make(Channel w)
    {
        _scope.WithWorld(w);
        return (Crossing(), w);
    }

    /// <summary>A ship's way kept from an earlier asking is the one read from the terrain: at every deck's height and kit, for
    /// the crossing's water as it is, and after the ground changed.</summary>
    [Fact]
    public void AShipsWayKeptIsTheOneReadFromTheTerrain()
    {
        var (c, w) = Make(new Channel());
        // Every asking, in order; read afresh, each with nothing kept from the one before.
        List<BridgeLayout.ShipWay?> All(bool afresh)
        {
            var ways = new List<BridgeLayout.ShipWay?>();
            foreach (float water in new[] { 30f, 28.5f })
                foreach (float under in new[] { 1f, 5f, 7.5f, 12f })
                    foreach (var kit in new[] { BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.DvergrViaduct })
                    {
                        c.WaterLevel = water;
                        if (afresh) BridgeLayout.ForgetThreadChannels();
                        ways.Add(BridgeLayout.NavigationChannel(c, w, water + under, water + under + 1f, kit));
                    }
            return ways;
        }
        BridgeLayout.ForgetThreadChannels();
        All(afresh: false);
        List<BridgeLayout.ShipWay?> kept = All(afresh: false), read = All(afresh: true);
        Assert.Equal(read, kept);
        Assert.True(read.Distinct().Count() > 2, "the askings do not differ");
        // Kept once more, then the ground changes under them: none kept is answered.
        All(afresh: false);
        w.BedHalf = 12f;
        w.Bank = 33f;
        List<BridgeLayout.ShipWay?> after = All(afresh: false), readAfter = All(afresh: true);
        Assert.Equal(readAfter, after);
        Assert.NotEqual(read, readAfter);
    }

    // ------------------------------------------------------------- the owner

    [Fact]
    public void TheGapIsTheLongshipsSolidWidthAtTheDecksHeightAndRoomEachSide()
    {
        float Hull = Ships.Longship.Hull + 2f * Ships.PassingMargin, Yard = 9.2f + 2f * Ships.PassingMargin;
        Assert.Equal(9.8f, Hull, 4);
        Assert.Equal(Hull, Ships.NarrowestWay, 4);
        // Heights over the water, the deck's underside and walking surface; the deck's gap and the way between the piers:
        // a low deck meets the hull ...
        Assert.Equal((Hull, Hull), Ships.NavigationGapWidth(1f, 2f));
        // ... under the yard the mast meets it, and the yard sweeps over it: the hull between the piers is the widest ...
        Assert.Equal((Hull, Hull), Ships.NavigationGapWidth(5f, 7.9f));
        // ... a deck at the yard's height (8-9 m) meets the yard, and nothing stands in its way below ...
        Assert.Equal((Yard, Yard), Ships.NavigationGapWidth(7.5f, 8.5f));
        Assert.Equal((Yard, Yard), Ships.NavigationGapWidth(8.5f, 9.5f));
        // ... over it only the mast's top ...
        Assert.Equal((Hull, Hull), Ships.NavigationGapWidth(9.5f, 10.5f));
        // ... and a deck over the ship needs no gap, but its piers still stand clear of the hull's way.
        Assert.Equal((0f, Hull), Ships.NavigationGapWidth(Ships.Longship.Top, Ships.Longship.Top + 1f));
        // The viaduct's in whole modules, an odd number of them: 10 m under the yard, 14 m at it.
        Assert.Equal(10f, DvergrViaduct.NavigationGap(new BridgeLayout.ShipWay(0f, Hull, Hull)), 4);
        Assert.Equal(14f, DvergrViaduct.NavigationGap(new BridgeLayout.ShipWay(0f, Yard, Yard)), 4);
        // The wooden kit keeps its clearance each side of the ship's way.
        var (c, w) = Make(new Channel());
        BridgeLayout.ShipWay way = BridgeLayout.NavigationGap(c, w)!.Value;
        Assert.Equal(Hull, way.DeckWidth, 4);
        Assert.Equal(Hull, way.PierWidth, 4);
        float edge = way.DeckWidth * 0.5f + BridgeLayout.FairwayClearance;
        Assert.True(BridgeLayout.InNavigationGap(c, w, RiverAlong + edge - 0.01f));
        Assert.True(BridgeLayout.InNavigationGap(c, w, RiverAlong - edge + 0.01f));
        Assert.False(BridgeLayout.InNavigationGap(c, w, RiverAlong + edge + 0.01f));
        Assert.False(BridgeLayout.InNavigationGap(c, w, RiverAlong - edge - 0.01f));
    }

    [Fact]
    public void ADeckClearsAShipOnlyOverItsTop()
    {
        Assert.Equal(11f, Ships.Longship.Top, 4);
        Assert.True(Ships.Clears(Ships.Longship.Top, Ships.Longship));
        Assert.False(Ships.Clears(Ships.Longship.Top - 0.1f, Ships.Longship));
    }

    // ---------------------------------------------------------- over a river

    [Fact]
    public void OverAnEvenRiverBedTheGapIsOnItsCentrelineNotTheCrossingsDeepestWater()
    {
        var (c, w) = Make(new Channel());
        Assert.Equal(16f, c.Along(c.FairwayCenter), 3);
        BridgeLayout.ShipWay? river = BridgeLayout.NavigationGap(c, w);
        Assert.True(river.HasValue);
        Assert.Equal(RiverAlong, river!.Value.Centre, 1);
        Assert.False(BridgeLayout.InNavigationGap(c, w, c.Along(c.FairwayCenter)));
        Assert.False(BridgeLayout.IsFreeSpan(c, w));
        // The wooden kit: nothing in the gap, ruined or not; the complete bridge fills it.
        for (int s = 1; s <= 10; s++)
            Assert.DoesNotContain(BridgeStructures.Solve(c, w, s, TestRecord.Current), p => BridgeLayout.InNavigationGap(river, Along(c, p)));
        Assert.Contains(BridgeStructures.SolveComplete(c, w, 1, TestRecord.Current), p => p.Kind == StructurePieceKind.Deck && Mathf.Abs(Along(c, p) - RiverAlong) < 2f);
    }

    [Fact]
    public void OverARiverTheDvergrWoodBridgeOpensWholeBaysOverTheShipsWay()
    {
        var (c, w) = Make(new Channel { Biome = Heightmap.Biome.Mistlands });
        Assert.Equal(BridgeStructures.Kit.DvergrWood, BridgeStructures.KitFor(c, w, TestRecord.Current));
        Assert.NotNull(DvergrWoodBridge.NavigationBays(c, w));
        for (int s = 1; s <= 10; s++)
            Assert.DoesNotContain(DvergrWoodBridge.Solve(c, w, s, TestRecord.Current), p => p.Kind != StructurePieceKind.Debris && DvergrWoodBridge.InNavigationGap(c, w, Along(c, p)));
        Assert.True(DvergrWoodBridge.InNavigationGap(c, w, RiverAlong));
        Assert.Contains(DvergrWoodBridge.Solve(c, w, 1, TestRecord.Current), p => p.Prefab == DvergrWoodBridge.Pile && Mathf.Abs(Along(c, p) - c.Along(c.FairwayCenter)) < DvergrWoodBridge.BentSpacing * 0.5f);
    }

    /// <summary>A viaduct over a river, its deck <paramref name="bank"/> high (the water at 30 m) over a bed at <paramref name="bed"/>.</summary>
    private (RoadCrossing c, Channel w) Viaduct(float bank, float bed = 20f) =>
        Make(new Channel { Bank = bank, Bed = _ => bed, Biome = Heightmap.Biome.Mistlands });

    [Theory]
    [InlineData(38f, 14f)]   // its iron floors under the yard, its parapet arches at it: the yard's, 13.2 m, in 7 modules
    [InlineData(40f, 14f)]   // its floors at the yard's height: the yard's, in 7
    public void OverARiverTheViaductsGapIsTheShipsWayAtItsDeckInModules(float bank, float open)
    {
        var (c, w) = Viaduct(bank);
        Assert.Equal(BridgeStructures.Kit.DvergrViaduct, BridgeStructures.KitFor(c, w, TestRecord.Current));
        BridgeLayout.ShipWay way = DvergrViaduct.ShipWayUnder(c, w)!.Value;
        Assert.Equal(open, DvergrViaduct.NavigationGap(way), 3);
        Assert.Equal(RiverAlong, way.Centre, 1);
        List<StructurePiece> complete = DvergrViaduct.SolveComplete(c, w, 1, TestRecord.Current);
        var floors = complete.Where(p => p.Kind == StructurePieceKind.ViaductDeck && p.Prefab == DvergrViaduct.Floor).Select(p => Along(c, p)).ToList();
        float nearEdge = floors.Where(a => a < RiverAlong).Max() + 1f, farEdge = floors.Where(a => a > RiverAlong).Min() - 1f;
        Assert.Equal(open, farEdge - nearEdge, 1);
        Assert.Equal(RiverAlong, (nearEdge + farEdge) * 0.5f, 1);
    }

    [Fact]
    public void ADeckOverTheShipIsWholeButNoPierStandsInTheHullsWay()
    {
        // The viaduct's iron floors 11 m and more over the water: no navigation bay in its deck, which is whole, but the
        // bay's piers (+- 16 m), so no pier piece under the ship's top reaches the hull's 9.8 m way.
        var (c, w) = Viaduct(43f, bed: 24f);
        Assert.Equal(BridgeStructures.Kit.DvergrViaduct, BridgeStructures.KitFor(c, w, TestRecord.Current));
        Assert.True(DvergrViaduct.DeckHeight(c, w, TestRecord.Current) - DvergrViaduct.FloorDrop - c.WaterLevel >= Ships.Longship.Top);
        Assert.False(DvergrViaduct.HasNavigationBay(c, w));
        BridgeLayout.ShipWay way = DvergrViaduct.ShipWayUnder(c, w)!.Value;
        Assert.Equal(0f, way.DeckWidth);
        Assert.Equal(Ships.NarrowestWay, way.PierWidth, 3);
        Assert.Contains(DvergrViaduct.PierAlongs(c, w, TestRecord.Current), a => Mathf.Abs(a - DvergrViaduct.BayPiers(way).near) < 1e-3f);
        Assert.DoesNotContain(DvergrViaduct.SolveComplete(c, w, 1, TestRecord.Current), p => p.Kind == StructurePieceKind.ViaductPier
            && Mathf.Abs(Along(c, p) - way.Centre) < way.PierWidth * 0.5f && p.Position.y < c.WaterLevel + Ships.Longship.Top);
        var floors = DvergrViaduct.SolveComplete(c, w, 1, TestRecord.Current).Where(p => p.Kind == StructurePieceKind.ViaductDeck && p.Prefab == DvergrViaduct.Floor)
            .Select(p => Mathf.Round(Along(c, p) * 2f) / 2f).Distinct().OrderBy(a => a).ToList();
        for (int i = 1; i < floors.Count; i++)
            Assert.Equal(DvergrViaduct.Module, floors[i] - floors[i - 1], 3);

        // A railed wooden bridge as high: each railed kit lays a whole deck, no column in the way, built or repaired. The
        // support rule breaks it (its deck carried over the pier opening, 16 m over the bed), so the builder builds it in
        // neither railed kit and, in the Meadows, in none (BridgeStructures.KitFor): the layout is what is read here.
        var (wc, ww) = Make(new Channel { Bank = 42f });
        BridgeLayout.ShipWay wood = BridgeLayout.NavigationGap(wc, ww)!.Value;
        Assert.Equal(0f, wood.DeckWidth);
        Assert.Equal(Ships.NarrowestWay, wood.PierWidth, 3);
        Assert.False(BridgeLayout.InNavigationGap(wc, ww, wood.Centre));
        foreach (BridgeLayout.RailedKit kit in new[] { BridgeLayout.Rail, BridgeLayout.Braced })
        {
            var complete = BridgeLayout.SolveRailedComplete(wc, ww, 1, kit, TestRecord.Current);
            Assert.DoesNotContain(complete, p => p.Prefab == BridgeLayout.PostPrefab && p.Kind == StructurePieceKind.Post && BridgeLayout.InPierOpening(wood, Along(wc, p)));
            Assert.Contains(complete, p => p.Kind == StructurePieceKind.Deck && Mathf.Abs(Along(wc, p) - wood.Centre) < 1.5f);
            for (int s = 1; s <= 10; s++)
                Assert.DoesNotContain(BridgeLayout.SolveRailed(wc, ww, s, kit, TestRecord.Current), p => p.Prefab == BridgeLayout.PostPrefab && p.Kind == StructurePieceKind.Post && BridgeLayout.InPierOpening(wood, Along(wc, p)));
        }
        Assert.All(new[] { BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.WoodBraced }, kit => Assert.True(BridgeStructures.CheckSupport(wc, ww, kit, TestRecord.Current).Breaks));
        Assert.Null(BridgeStructures.KitFor(wc, ww, TestRecord.Current));

        // The Dvergr wood bridge as high: whole bays of its grid without bents, their deck carried over.
        var (dc, dw) = Make(new Channel { Bank = 43.5f, Biome = Heightmap.Biome.Mistlands }); // its stringers hang 1.3 m under the planks
        var (first, count, deckOpen) = DvergrWoodBridge.NavigationBays(dc, dw)!.Value;
        Assert.False(deckOpen);
        float[] bents = DvergrWoodBridge.BentAlongs(BridgeLayout.BuiltLength(dc.Width));
        float bay = bents[1] - bents[0];
        // Holds the ship's way where it lies (every kit's open bays by position): the hull's way and its clearance each side
        // of its centre between the two bents, less half a pile each; no run of one bay fewer does.
        float deckH = BridgeLayout.WoodDeckHeight(dc, dw);
        BridgeLayout.ShipWay dway = BridgeLayout.NavigationChannel(dc, dw, deckH - DvergrWoodBridge.DeckDepth, deckH, BridgeStructures.Kit.DvergrWood)!.Value;
        Assert.Equal(Ships.NarrowestWay, dway.PierWidth, 3);
        float pile = DvergrWoodBridge.PileWidth * 0.5f, clear = Ships.NarrowestWay * 0.5f + BridgeLayout.FairwayClearance;
        Assert.True(first * bay + pile <= dway.Centre - clear && (first + count) * bay - pile >= dway.Centre + clear);
        for (int a = 0; a + count - 1 < bents.Length; a++)
            Assert.False(BridgeLayout.HoldsTheWay(dway, a * bay, (a + count - 1) * bay, pile));
        // Their deck is carried over the opening where its bents either side stand within a free span of each other
        // (BridgeLayout.RunCarried, as every run without a bent); a way held by position that takes more is left open.
        bool carried = BridgeLayout.RunCarried(bents, first + 1, first + count - 1);
        foreach (var pieces in new[] { DvergrWoodBridge.SolveComplete(dc, dw, 1, TestRecord.Current), DvergrWoodBridge.Solve(dc, dw, 1, TestRecord.Current) })
        {
            Assert.DoesNotContain(pieces, p => p.Prefab == DvergrWoodBridge.Pile && Along(dc, p) > bents[first] + 0.01f && Along(dc, p) < bents[first + count] - 0.01f);
            Assert.Equal(carried, pieces.Any(p => p.Kind == StructurePieceKind.Beam && Along(dc, p) > bents[first] && Along(dc, p) < bents[first + count]));
        }
        int planks = DvergrWoodBridge.SolveComplete(dc, dw, 1, TestRecord.Current)
            .Count(p => p.Kind == StructurePieceKind.Deck && Along(dc, p) > bents[first] && Along(dc, p) < bents[first + count]);
        if (carried) Assert.InRange(planks, Mathf.FloorToInt(count * bay) - 1, Mathf.CeilToInt(count * bay));
        else Assert.Equal(0, planks);
        Assert.False(DvergrWoodBridge.InNavigationGap(dc, dw, bents[first] + count * bay * 0.5f));
    }

    [Fact]
    public void WithinTheRiverTheGapSlidesOverItsDeepestWater()
    {
        // The river's part of the crossing is x -14..26 (along 17..57). Over its centreline the bed shoals to 1.5 m of water;
        // from x = 4 on it is 8 m deep, inside the river part and past it (x 26..30), where no gap may go.
        var (c, w) = Make(new Channel { Bed = x => x >= 4f ? 22f : x >= -6f && x <= 2f ? 28.5f : 26f });
        BridgeLayout.ShipWay? river = BridgeLayout.NavigationGap(c, w);
        Assert.True(river.HasValue);
        float mid = river!.Value.Centre, half = river.Value.PierWidth * 0.5f;
        float Depth(float along) => c.WaterLevel - BiomeBlendedHeight.GetBlendedHeight(c.FromBank.x + along, 0f, w);
        // The ship's way lies wholly in the river's part, over the deep water: off the centreline and its shoal ...
        Assert.InRange(mid + half, 0f, 57f);
        for (float a = mid - half; a <= mid + half; a += 0.5f)
            Assert.True(Depth(a) > 7.5f, $"{Depth(a):F1} m of water at {a:F1} m along, gap at {mid:F1}");
        Assert.False(BridgeLayout.InNavigationGap(river, RiverAlong - 8f));
        // ... and, of the windows as deep, the one nearest the centreline.
        Assert.InRange(mid, RiverAlong - 2.5f + half, RiverAlong + 2f + half);
        // Every kit leaves it there.
        for (int s = 1; s <= 5; s++)
            Assert.DoesNotContain(BridgeStructures.Solve(c, w, s, TestRecord.Current), p => BridgeLayout.InNavigationGap(river, Along(c, p)));
    }

    /// <summary>
    /// The ship's way measures a structure up to its top over the gap, every kit alike (BridgeStructures.TopOverDeck): a
    /// railed deck 7-8 m over the water, under the yard (8-9 m), has its handrail at the yard's height, so its gap holds the
    /// yard and the passing margin each side, not the hull's way the deck alone would ask; the open bays hold it.
    /// </summary>
    [Fact]
    public void AWoodDeckUnderTheYardOpensForTheYardItsRailingMeets()
    {
        float yard = 9.2f + 2f * Ships.PassingMargin;
        var w = new Channel();
        _scope.WithWorld(w);
        RoadCrossing c = Crossing();
        float over = float.NaN;
        for (w.Bank = 34f; w.Bank < 45f; w.Bank += 0.25f)
        {
            over = BridgeLayout.DeckHeight(c, w) - c.WaterLevel;
            if (over >= 7f && over < 8f) break;
        }
        Assert.True(over >= 7f && over < 8f, $"no bank puts the deck 7-8 m over the water ({over:F2})");
        // The deck alone, under the yard, would ask only the hull's way.
        Assert.Equal(Ships.NarrowestWay, Ships.NavigationGapWidth(over - BridgeLayout.DeckDepth, over).deck, 3);
        BridgeLayout.ShipWay way = BridgeLayout.NavigationGap(c, w)!.Value;
        Assert.Equal(yard, way.DeckWidth, 3);
        foreach (BridgeLayout.RailedKit kit in new[] { BridgeLayout.Rail, BridgeLayout.Braced })
        {
            var (_, count, deckOpen) = BridgeLayout.RailedNavigationBays(c, w, kit)!.Value;
            Assert.True(deckOpen);
            Assert.True(count * BridgeLayout.BayLength(kit) - BridgeLayout.PoleWidth >= yard, $"{kit.Name}: {count} bays");
        }
        // Every kit measures its own top: the stone kit's railing, the Dvergr wood kit's piles, the viaduct's parapet.
        Assert.Equal(BridgeLayout.RailHeight + 0.2f, BridgeStructures.TopOverDeck(BridgeStructures.Kit.WoodBraced), 4);   // the handrail beam's measured top
        Assert.Equal(1f, BridgeStructures.TopOverDeck(BridgeStructures.Kit.Stone), 4);
        Assert.True(BridgeStructures.TopOverDeck(BridgeStructures.Kit.DvergrWood) > DvergrWoodBridge.PileAboveDeck);
        Assert.Equal(2f, BridgeStructures.TopOverDeck(BridgeStructures.Kit.DvergrViaduct), 4);
    }

    [Fact]
    public void ARiverNarrowerThanTheShipsWayCentresTheGapOnIt()
    {
        // A deck at the yard's height (a 13.2 m way); weight past 0.5 for 6 m either side of x = 6 (along 31..43: wider than
        // the hull's way, narrower than the yard's); the deepest water is 12 m off it, outside the river.
        var (c, w) = Make(new Channel { Bank = 38.5f, RiverHalf = 14f, Bed = x => x >= 18f ? 20f : 26f });
        BridgeLayout.ShipWay? river = BridgeLayout.NavigationGap(c, w);
        Assert.True(river.HasValue);
        Assert.Equal(13.2f, river!.Value.DeckWidth, 3);
        Assert.Equal(RiverAlong, river.Value.Centre, 1);
    }

    /// <summary>Shaped like a 95 m Mistlands river bridge whose ruin left 25 m between piles: a crossing 95.2 m bank to
    /// bank, the river's centreline 61.6 m out, a low deck (the hull's 9.8 m way).</summary>
    [Fact]
    public void TheDvergrWoodBridgeOpensTheFewestWholeBaysThatHoldTheShipsWay()
    {
        var w = new Channel { BedHalf = 46f, RiverLine = 14f, Biome = Heightmap.Biome.Mistlands };
        _scope.WithWorld(w);
        RoadCrossing c = RoadCrossing.Between(new Vector2(-47.6f, 0f), new Vector2(47.6f, 0f), 26f, new Vector2(-30f, 0f), 60f, CrossingKind.Bridge);
        Assert.Equal(BridgeStructures.Kit.DvergrWood, BridgeStructures.KitFor(c, w, TestRecord.Current));
        Assert.False(BridgeLayout.IsFreeSpan(c, w));
        float deck = BridgeLayout.WoodDeckHeight(c, w);
        BridgeLayout.ShipWay way = BridgeLayout.NavigationChannel(c, w, deck - DvergrWoodBridge.DeckDepth, deck, BridgeStructures.Kit.DvergrWood)!.Value;
        Assert.Equal(61.6f, way.Centre, 1);
        Assert.Equal(9.8f, way.DeckWidth, 3);
        // The even grid, untouched: 19 bays of 4.95 m.
        float length = BridgeLayout.BuiltLength(c.Width);
        float[] bents = DvergrWoodBridge.BentAlongs(length);
        float bay = bents[1] - bents[0];
        for (int i = 1; i < bents.Length; i++) Assert.Equal(bay, bents[i] - bents[i - 1], 3);
        var (first, count, deckOpen) = DvergrWoodBridge.NavigationBays(c, w)!.Value;
        Assert.True(deckOpen);
        // What reaches past a bent toward the gap: half a pile, or a bay's 6 m stringer centred on its bay.
        float reach = Mathf.Max(DvergrWoodBridge.PileWidth * 0.5f, (DvergrWoodBridge.BeamLength - bay) * 0.5f);
        float need = way.PierWidth + 2f * BridgeLayout.FairwayClearance;
        Assert.True(count * bay - 2f * reach >= need, $"{count} bays open {count * bay - 2f * reach:F2} m, {need:F2} needed");
        Assert.True((count - 1) * bay - 2f * reach < need, $"{count - 1} bays would do");
        Assert.Equal(3, count);
        // As near the ship's way as whole bays go.
        Assert.True(Mathf.Abs(bents[first] + count * bay * 0.5f - way.Centre) <= bay * 0.5f + 1e-3f);
        float Half(StructurePiece p) => p.Kind switch
        {
            StructurePieceKind.Post => DvergrWoodBridge.PileWidth * 0.5f,
            StructurePieceKind.Deck => DvergrWoodBridge.BeamWidth * 0.5f,
            StructurePieceKind.Beam => DvergrWoodBridge.BeamLength * 0.5f,
            _ => 0f,
        };
        float mid = (bents[first] + bents[first + count]) * 0.5f;
        for (int s = 1; s <= 10; s++)
        {
            var pieces = DvergrWoodBridge.Solve(c, w, s, TestRecord.Current).Where(p => p.Kind != StructurePieceKind.Debris).ToList();
            // Every pile on the grid ...
            Assert.All(pieces.Where(p => p.Prefab == DvergrWoodBridge.Pile && Along(c, p) > -0.01f && Along(c, p) < length + 0.01f),
                p => Assert.Contains(bents, b => Mathf.Abs(b - Along(c, p)) < 1e-2f));
            // ... and the open stretch is the opened bays' and no more.
            float near = pieces.Where(p => Along(c, p) < mid).Max(p => Along(c, p) + Half(p));
            float far = pieces.Where(p => Along(c, p) > mid).Min(p => Along(c, p) - Half(p));
            Assert.Equal(bents[first] + reach, near, 2);
            Assert.Equal(bents[first + count] - reach, far, 2);
        }
    }

    /// <summary>Shaped like a 66 m Mistlands bridge over a harbour's water whose first 21 m of deck was left open: the
    /// river weight passes the river line over the near bank (peaking 10 m out, over dry ground) and only the edge of the
    /// deep water, narrower than a ship's way. The river's part opens nothing; the harbour's deep water, river or not, is
    /// where the gap goes, never the bank.</summary>
    [Fact]
    public void ARiversWeightOverABankOpensNoGapOverTheBank()
    {
        float[] t = { 0f, 4f, 8f, 12f, 16f, 20f, 24f, 30f, 40f, 50f, 60f, 66f };
        float[] h = { 39.5f, 36f, 32.9f, 30.5f, 28.2f, 25f, 23.5f, 22.3f, 22.3f, 25.3f, 34f, 39.5f };
        float Ground(float along)
        {
            int k = 1;
            while (k < t.Length - 1 && along > t[k]) k++;
            return h[k - 1] + (h[k] - h[k - 1]) * Mathf.Clamp01((along - t[k - 1]) / (t[k] - t[k - 1]));
        }
        const float half = 32.95f;
        var w = new Channel { BedHalf = 60f, Bed = x => Ground(x + half), RiverLine = 10f - half, RiverHalf = 24f, Biome = Heightmap.Biome.Mistlands };
        _scope.WithWorld(w);
        RoadCrossing c = RoadCrossing.Between(new Vector2(-half, 0f), new Vector2(half, 0f), 22.3f, new Vector2(35f - half, 0f), 40f, CrossingKind.Bridge);
        BridgeLayout.ShipWay way = BridgeLayout.NavigationGap(c, w)!.Value;
        float edge = way.PierWidth * 0.5f + BridgeLayout.FairwayClearance;
        // The whole ship's way over water a ship floats in, clear of the bank the river weight peaks over.
        for (float a = way.Centre - way.PierWidth * 0.5f; a <= way.Centre + way.PierWidth * 0.5f; a += 0.5f)
            Assert.True(c.WaterLevel - Ground(a) >= RoadCrossingDetector.FairwayMinDepth, $"{c.WaterLevel - Ground(a):F2} m of water at {a:F1} m, gap at {way.Centre:F1}");
        Assert.True(way.Centre - edge > 21f, $"gap from {way.Centre - edge:F1} m");
        Assert.NotNull(DvergrWoodBridge.NavigationBays(c, w));
        for (int s = 1; s <= 10; s++)
        {
            // Over the near bank's first 21 m the deck runs: a plank missing now and then, never a bay's worth.
            var planks = DvergrWoodBridge.Solve(c, w, s, TestRecord.Current).Where(p => p.Kind == StructurePieceKind.Deck).Select(p => Along(c, p))
                .Where(a => a < 21f).OrderBy(a => a).ToList();
            Assert.True(planks.Count > 0 && planks.First() < 1f && planks.Last() > 21f - DvergrWoodBridge.BentSpacing, $"seed {s}: deck {planks.FirstOrDefault():F1}..{planks.LastOrDefault():F1}");
            for (int i = 1; i < planks.Count; i++)
                Assert.True(planks[i] - planks[i - 1] < DvergrWoodBridge.BentSpacing, $"seed {s}: no deck {planks[i - 1]:F1}..{planks[i]:F1}");
        }
    }

    // ------------------------------------------------------- deep water off a river

    /// <summary>The ship's way under the same deck over the same channel, river or lake: the lane over deep water off a
    /// river keeps the river lane's width and clear height (the one owner, <see cref="Ships.NavigationGapWidth"/>).</summary>
    [Fact]
    public void OverADeepLakeTheWoodenKitLeavesTheRiversLane()
    {
        var (rc, rw) = Make(new Channel());
        BridgeLayout.ShipWay river = BridgeLayout.NavigationGap(rc, rw)!.Value;
        var (c, w) = Make(new Channel { RiverLine = null });
        BridgeLayout.ShipWay? lake = BridgeLayout.NavigationGap(c, w);
        Assert.True(lake.HasValue, "4 m of water over 60 m: a ship sails it");
        Assert.Equal(river.DeckWidth, lake!.Value.DeckWidth, 4);
        Assert.Equal(river.PierWidth, lake.Value.PierWidth, 4);
        // An even bed: the middle of the deep water, the whole 60 m bed afloat.
        Assert.Equal(c.Width * 0.5f, lake.Value.Centre, 1);
        Assert.False(BridgeLayout.IsFreeSpan(c, w));
        for (int s = 1; s <= 10; s++)
            Assert.DoesNotContain(BridgeStructures.Solve(c, w, s, TestRecord.Current), p => BridgeLayout.InNavigationGap(lake, Along(c, p)));
        Assert.Contains(BridgeStructures.SolveComplete(c, w, 1, TestRecord.Current), p => p.Kind == StructurePieceKind.Deck && BridgeLayout.InNavigationGap(lake, Along(c, p)));
    }

    /// <summary>
    /// Shaped like a 121 m stone bridge over deep water no river runs in (a Black Forest lake): every kit the crossing may be
    /// built in leaves the boat lane open, through the builder's own solve (BridgeStructures.Solve with the kit saved on the
    /// crossing), stone with its opening between two half arches.
    /// </summary>
    [Fact]
    public void ALongBridgeOverDeepWaterOffARiverLeavesTheBoatLaneInEveryKit()
    {
        var w = new Channel { RiverLine = null, Bank = 31f, BedHalf = 59.5f, Bed = _ => 27f, Biome = Heightmap.Biome.BlackForest };
        _scope.WithWorld(w);
        RoadCrossing c = RoadCrossing.Between(new Vector2(-60.5f, 0f), new Vector2(60.5f, 0f), 27f, new Vector2(0f, 0f), 119f, CrossingKind.Bridge);
        Assert.Equal(121f, c.Width, 3);
        Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current), "the stone kit fits, its opening over the ship's way");
        BridgeLayout.ShipWay stone = BridgeLayout.StoneShipWay(c, w)!.Value;
        Assert.True(stone.DeckWidth > 0f);
        Assert.Equal(c.Width * 0.5f, stone.Centre, 1);
        BridgeLayout.ShipWay wood = BridgeLayout.NavigationGap(c, w)!.Value;
        foreach (BridgeStructures.Kit kit in new[] { BridgeStructures.Kit.Stone, BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.WoodBraced })
        {
            c.Kit = kit;
            for (int s = 1; s <= 5; s++)
            {
                var plan = BridgeStructures.Solve(c, w, s, TestRecord.Current);
                Assert.NotEmpty(plan);
                if (kit == BridgeStructures.Kit.Stone)
                    Assert.DoesNotContain(plan, p => BridgeLayout.InStoneNavigationGap(c, w, Along(c, p)));
                else
                    Assert.DoesNotContain(plan, p => BridgeLayout.InNavigationGap(wood, Along(c, p)));
            }
        }
        Assert.True(BridgeLayout.InStoneNavigationGap(c, w, stone.Centre));
    }

    /// <summary>A crossing with no lane for boats (<see cref="RoadCrossing.NoBoatLane"/>) is whole in every kit where it would have one, a deck over all of the lane and what
    /// carries it standing there.</summary>
    [Theory]
    [InlineData(BridgeStructures.Kit.WoodRail)]
    [InlineData(BridgeStructures.Kit.WoodBraced)]
    [InlineData(BridgeStructures.Kit.Stone)]
    [InlineData(BridgeStructures.Kit.DvergrWood)]
    [InlineData(BridgeStructures.Kit.DvergrViaduct)]
    public void WithNoBoatLaneEveryKitIsWhole(BridgeStructures.Kit kit)
    {
        bool dvergr = kit is BridgeStructures.Kit.DvergrWood or BridgeStructures.Kit.DvergrViaduct, tall = kit == BridgeStructures.Kit.DvergrViaduct;
        var (c, w) = Make(new Channel { Bank = tall ? 40f : 34f, Bed = _ => tall ? 20f : 26f, Biome = dvergr ? Heightmap.Biome.Mistlands : Heightmap.Biome.BlackForest });
        if (dvergr) Assert.Equal(kit, BridgeStructures.KitFor(c, w, TestRecord.Current));
        else c.Kit = kit;
        RoadRules rules = TestRecord.Current with { Weathered = false };
        BridgeLayout.ShipWay way = BridgeLayout.NavigationGap(c, w) ?? DvergrViaduct.ShipWayUnder(c, w)!.Value;
        bool Whole()
        {
            var deck = BridgeStructures.Solve(c, w, 3, rules).Where(p => p.Kind is StructurePieceKind.Deck or StructurePieceKind.ViaductDeck).Select(p => Along(c, p)).ToList();
            for (float a = way.Centre - 8f; a <= way.Centre + 8f; a += 1f)
                if (!deck.Any(d => Mathf.Abs(d - a) <= 2f)) return false;
            return true;
        }
        Assert.False(Whole());
        c.NoBoatLane = true;
        Assert.True(Whole());
        Assert.Null(BridgeLayout.NavigationGap(c, w));
        Assert.False(DvergrViaduct.HasNavigationBay(c, w));
    }

    /// <summary>A road laid by hand leaves no lane in its bridges, a generated one does, whichever was asked first.</summary>
    [Fact]
    public void OnlyARoadLaidByHandLeavesNoBoatLane()
    {
        var (_, w) = Make(new Channel());
        var road = new List<Vector2> { new(-60f, 0f), new(-34f, 0f), new(34f, 0f), new(60f, 0f) };
        foreach (bool byHand in new[] { false, true, false })
        {
            RoadRules rules = byHand ? TestRecord.Current.OfAManualRoad() : TestRecord.Current;
            RoadCrossing bridge = Assert.Single(RoadCrossingDetector.Detect(new List<Vector2>(road), w, rules, bridges: true), x => x.Kind == CrossingKind.Bridge);
            Assert.Equal(byHand, bridge.NoBoatLane);
            Assert.Equal(!byHand, BridgeLayout.NavigationGap(bridge, w).HasValue);
        }
    }

    [Fact]
    public void OverADeepLakeTheDvergrWoodBridgeOpensWholeBays()
    {
        var (c, w) = Make(new Channel { RiverLine = null, Biome = Heightmap.Biome.Mistlands });
        Assert.Equal(BridgeStructures.Kit.DvergrWood, BridgeStructures.KitFor(c, w, TestRecord.Current));
        Assert.NotNull(DvergrWoodBridge.NavigationBays(c, w));
        for (int s = 1; s <= 10; s++)
            Assert.DoesNotContain(DvergrWoodBridge.Solve(c, w, s, TestRecord.Current), p => p.Kind != StructurePieceKind.Debris && DvergrWoodBridge.InNavigationGap(c, w, Along(c, p)));
    }

    [Fact]
    public void OverADeepLakeTheViaductKeepsANavigationBay()
    {
        // The river viaduct's deck at the yard's height (the yard's 13.2 m way, in 7 modules: 14 m), the river taken away.
        var (c, w) = Make(new Channel { RiverLine = null, Bank = 40f, Bed = _ => 20f, Biome = Heightmap.Biome.Mistlands });
        Assert.Equal(BridgeStructures.Kit.DvergrViaduct, BridgeStructures.KitFor(c, w, TestRecord.Current));
        Assert.True(DvergrViaduct.HasNavigationBay(c, w));
        BridgeLayout.ShipWay way = DvergrViaduct.ShipWayUnder(c, w)!.Value;
        Assert.Equal(14f, DvergrViaduct.NavigationGap(way), 3);
    }

    [Theory]
    [InlineData(31.37f, 9.8f, 9.8f)]   // a deck under the yard: the hull's way (Ships.NavigationGapWidth)
    [InlineData(31.37f, 13.2f, 13.2f)] // a deck at the yard's height: the yard's way
    [InlineData(57.9f, 0f, 9.8f)]      // a deck the ship passes under: the hull's way between the piers
    public void TheViaductsNavigationBayIsEveryKitsOpenBaysTwoVanillaBaysCentredOnTheWay(float centre, float deck, float piers)
    {
        // The viaduct's bay piers are the opening every kit's grid leaves over the ship's way (BridgeLayout.OpenBays), on its
        // vanilla bays clear of its corbels either side; its grid hangs on the way, so the run is centred on it: two bays, 32 m.
        var way = new BridgeLayout.ShipWay(centre, deck, piers);
        var (near, far) = DvergrViaduct.BayPiers(way);
        Assert.Equal(BridgeLayout.OpenBays(way, DvergrViaduct.PierSpacing, DvergrViaduct.CorbelReach), (near, far));
        Assert.Equal(centre - 16f, near, 4);
        Assert.Equal(centre + 16f, far, 4);
        // Both forms hold the way by position (BridgeLayout.HoldsTheWay, every kit's rule): the hung run, and a grid fixed from
        // the deck's near end, which takes a third bay where the way does not sit mid-run (57.9 m: bays 32-80 m).
        Assert.True(BridgeLayout.HoldsTheWay(way, near, far, DvergrViaduct.CorbelReach));
        var (first, count) = BridgeLayout.OpenBays(way, DvergrViaduct.PierSpacing, 8, DvergrViaduct.CorbelReach);
        Assert.True(BridgeLayout.HoldsTheWay(way, first * DvergrViaduct.PierSpacing, (first + count) * DvergrViaduct.PierSpacing, DvergrViaduct.CorbelReach));
        Assert.Equal(centre > 50f ? 3 : 2, count);
    }

    // ---------------------------------------------------- shallow water off a river

    /// <summary>Water no ship floats in (under <see cref="RoadCrossingDetector.FairwayMinDepth"/>), or deep for less than
    /// a ship's way (<see cref="Ships.NarrowestWay"/>), off a river: no lane, every kit's deck and supports bank to bank.</summary>
    [Theory]
    [InlineData(29f, 30f)]     // a metre of water over the whole 60 m bed
    [InlineData(28.9f, 8f)]    // 1.1 m: still under a ship's depth
    [InlineData(24f, 9f)]      // 6 m deep, but for 9 m only (shallow either side)
    public void OverShallowWaterOffARiverNoKitLeavesALane(float bed, float deepWidth)
    {
        float Bed(float x) => Mathf.Abs(x) <= deepWidth * 0.5f ? bed : 29f;
        var (c, w) = Make(new Channel { RiverLine = null, Bed = Bed });
        Assert.Null(BridgeLayout.NavigationGap(c, w));
        Assert.False(BridgeLayout.InNavigationGap(c, w, c.Width * 0.5f));
        Assert.False(BridgeLayout.IsFreeSpan(c, w));
        // Every station over the water stands in the complete layout's place in some ruin: nothing is kept open.
        var posts = Enumerable.Range(1, 40).SelectMany(s => BridgeStructures.Solve(c, w, s, TestRecord.Current))
            .Where(p => p.Kind == StructurePieceKind.Post).Select(p => Mathf.Round(Along(c, p))).Distinct().ToList();
        Assert.Contains(posts, a => Mathf.Abs(a - c.Width * 0.5f) <= 1f);
        var (dc, dw) = Make(new Channel { RiverLine = null, Bed = Bed, Biome = Heightmap.Biome.Mistlands });
        Assert.Null(DvergrWoodBridge.NavigationBays(dc, dw));
        var (vc, vw) = Make(new Channel { RiverLine = null, Bed = Bed, Bank = 45f, Biome = Heightmap.Biome.Mistlands });
        Assert.False(DvergrViaduct.HasNavigationBay(vc, vw));
    }

    /// <summary>One test of the water a ship floats in (RoadCrossingDetector.Afloat), asked by the detector's fairway and the
    /// bridge's boat lane alike: off a river, a bed 1.5 m under the water has both a fairway and a boat lane; one 1 m under
    /// it, neither.</summary>
    [Theory]
    [InlineData(28.5f, true)]
    [InlineData(29f, false)]
    public void TheFairwayAndTheBoatLaneAskOneDepthAShipFloatsIn(float bed, bool afloat)
    {
        var (c, w) = Make(new Channel { RiverLine = null, Bed = _ => bed });
        Assert.Equal(afloat, RoadCrossingDetector.Afloat(c.WaterLevel, bed));
        var profile = typeof(RoadCrossingDetector).GetMethod("Profile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var (_, _, fairway) = ((float, Vector2, float))profile.Invoke(null, new object[] { c.FromBank, c.ToBank, (WorldGenerator)w })!;
        Assert.Equal(afloat, fairway > 0f);
        Assert.Equal(afloat, BridgeLayout.NavigationGap(c, w).HasValue);
    }

    /// <summary>
    /// Every kit's open bays hold the ship's way where it lies (boat lane): the way kept
    /// free of piers and the <see cref="BridgeLayout.FairwayClearance"/> each side of its centre lie between the two supports
    /// either side of the opening, less what reaches past each into it, for the railed kits (2 m and 4 m bays, half a pole),
    /// the Dvergr wood bridge (its bents, half a pile; with its deck open, a stringer's overhang), the Dvergr viaduct (its
    /// bay piers, the corbels) and the stone kit (its piers and 4 or 6 m openings, the half arches the ship passes): one
    /// rule, <see cref="BridgeLayout.OpenBays(BridgeLayout.ShipWay, IReadOnlyList{ValueTuple{float, float}}, float, Func{float, float, bool}?)"/>
    /// through <see cref="BridgeLayout.HoldsTheWay"/>, read here by plain arithmetic over ways anywhere along the deck.
    /// </summary>
    [Fact]
    public void EveryKitsOpenBaysHoldTheShipsWayByPosition()
    {
        float beamReach = Mathf.Max(DvergrWoodBridge.PileWidth * 0.5f, (DvergrWoodBridge.BeamLength - 4.5f) * 0.5f);
        var grids = new (string kit, float bay, float reach)[]
        {
            ("WoodRail", BridgeLayout.BayLength(BridgeLayout.Rail), BridgeLayout.PoleWidth * 0.5f),
            ("WoodBraced", BridgeLayout.BayLength(BridgeLayout.Braced), BridgeLayout.PoleWidth * 0.5f),
            ("DvergrWood", 4.5f, DvergrWoodBridge.PileWidth * 0.5f),
            ("DvergrWood deck open", 4.5f, beamReach),
        };
        void Holds(string kit, BridgeLayout.ShipWay way, float near, float far, float reach)
        {
            float clear = way.PierWidth * 0.5f + BridgeLayout.FairwayClearance;
            Assert.True(near + reach <= way.Centre - clear && far - reach >= way.Centre + clear,
                $"{kit}: supports at {near:F2} and {far:F2} m (reach {reach:F2}) stand in the way {way.Centre:F2} +- {clear:F2} m");
        }
        foreach (float piers in new[] { Ships.NarrowestWay, 13.2f })
        {
            foreach (var (kit, bay, reach) in grids)
                for (int bays = 8; bays <= 20; bays += 3)
                    for (float centre = 12f; centre < bays * bay - 12f; centre += 0.37f)
                    {
                        var way = new BridgeLayout.ShipWay(centre, piers, piers);
                        var (first, count) = BridgeLayout.OpenBays(way, bay, bays, reach);
                        Holds(kit, way, first * bay, (first + count) * bay, reach);
                    }
            for (float centre = 20f; centre < 80f; centre += 0.37f)
            {
                var way = new BridgeLayout.ShipWay(centre, piers, piers);
                var (near, far) = DvergrViaduct.BayPiers(way);
                Holds("DvergrViaduct", way, near, far, DvergrViaduct.CorbelReach);
            }
            // The stone kit's grid, its openings from pier face to pier face, the half arches read by the ship's pass.
            var layout = BridgeLayout.StoneBays(30)!;
            var openings = new List<(float from, float to)>();
            for (int j = 0; j < layout.Length; j++)
            {
                if (layout[j] == BridgeLayout.StoneBay.Pier) continue;
                int k = j;
                while (k + 1 < layout.Length && layout[k + 1] != BridgeLayout.StoneBay.Pier) k++;
                openings.Add((j * BridgeLayout.DeckSpan, (k + 1) * BridgeLayout.DeckSpan));
                j = k;
            }
            int stone = 0;
            for (float centre = 14f; centre < 46f; centre += 0.37f)
            {
                var way = new BridgeLayout.ShipWay(centre, piers, piers);
                if (BridgeLayout.OpenBays(way, openings, 0f, (from, to) => BridgeLayout.StoneGapHoldsShip(way, from, to, 2f)) is not (int a, int n))
                    continue;
                stone++;
                Holds("Stone", way, openings[a].from, openings[a + n - 1].to, 0f);
            }
            Assert.True(stone > 0);
        }
    }
}
