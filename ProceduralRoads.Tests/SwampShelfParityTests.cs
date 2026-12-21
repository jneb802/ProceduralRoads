using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// A swamp bridge's banks are walked out over the shelf to dry ground (RoadRules.ShelfReach) where the crossing is a
/// swamp's, and the search and the detector read that biome at the same place: the middle of the jump's two shores
/// (RoadCrossingDetector.ShoreBiome). Read at the middle of the search's
/// two cells instead, a bridge at a biome edge would be priced at one length and built at another.
/// </summary>
[Collection("RoadStatics")]
public sealed class SwampShelfParityTests : System.IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly ValheimWorldScope _scope = new();
    public SwampShelfParityTests(ITestOutputHelper output) { _out = output; }
    public void Dispose() => _scope.Dispose();

    /// <summary>A river 24 m wide (bed 27, sailable) in a shelf at 29.5 out to |x| = 40, dry land at 31.5 past it (within a bridge's bank delta of the shelf); the Swamp
    /// west of <see cref="Edge"/>, the Meadows east of it.</summary>
    private sealed class EdgeWorld : WorldGenerator
    {
        public float Edge;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 150f || Mathf.Abs(wy) > 150f) return 20f;
            float a = Mathf.Abs(wx);
            return a < 12f ? 27f : a < 40f ? 29.5f : 31.5f;
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx < Edge ? Heightmap.Biome.Swamp : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / 24f);
            width = weight > 0f ? 48f : 0f;
        }
        public override int GetSeed() => 5;
    }

    private static readonly MethodInfo TerrainOf = typeof(RoadPathfinder).GetMethod("CrossingTerrainOf", BindingFlags.NonPublic | BindingFlags.Instance)!;

    /// <summary>The search's banks for the jump east from <paramref name="from"/> (its crossing facts), null where it finds none.</summary>
    private static (Vector2 from, Vector2 to, Vector2 landing)? SearchBanks(RoadPathfinder finder, Vector2i from)
    {
        object facts = TerrainOf.Invoke(finder, new object[] { from, RoadPathfinder.CellCentre(from), new Vector2Int(1, 0), false })!;
        System.Type t = facts.GetType();
        if (t.GetField("Kind")!.GetValue(facts)!.ToString() != "Crossing") return null;
        var landing = (Vector2i)t.GetField("Landing")!.GetValue(facts)!;
        return ((Vector2)t.GetField("FromBank")!.GetValue(facts)!, (Vector2)t.GetField("ToBank")!.GetValue(facts)!, RoadPathfinder.CellCentre(landing));
    }

    /// <summary>A swamp-side bridge at a biome edge: the search's west bank is walked out over the shelf where the detector's
    /// is, and not where it is not, whichever side of the edge the cells' middle and the shores' middle fall.</summary>
    [Theory]
    [InlineData(13f)]   // the cells' middle (x = 12) in the Swamp, the shores' (x = 14) in the Meadows: walked out by neither
    [InlineData(20f)]   // both middles in the Swamp: walked out by both
    [InlineData(100f)]  // all Swamp
    public void TheSearchAndTheDetectorWalkASwampBridgesBanksOutAlike(float edge)
    {
        var world = new EdgeWorld { Edge = edge };
        _scope.WithWorld(world);
        var finder = new RoadPathfinder(world, RoadRules.Plain);
        var banks = SearchBanks(finder, new Vector2i(-2, 0));
        Assert.True(banks.HasValue, "the search finds a crossing east from the shelf");
        var (from, to, landing) = banks!.Value;
        var built = RoadCrossingDetector.Detect(new List<Vector2> { RoadPathfinder.CellCentre(new Vector2i(-2, 0)), landing }, world, RoadRules.Plain, bridges: true);
        RoadCrossing c = Assert.Single(built);
        _out.WriteLine($"edge {edge}: search {from}..{to}, detector {c.Kind} {c.FromBank}..{c.ToBank}");
        Assert.Equal(CrossingKind.Bridge, c.Kind);
        // Walked out over the shelf: the west bank on the dry land past it (x <= -40), not on the shelf.
        bool searchWalked = from.x <= -39.5f, detectorWalked = c.FromBank.x <= -39.5f;
        Assert.True(searchWalked == detectorWalked,
            $"edge {edge}: the search priced banks {from}..{to} (walked out: {searchWalked}), the detector built {c.FromBank}..{c.ToBank} (walked out: {detectorWalked})");
    }

    /// <summary>The river's water between a bridge's bank and the shelf beside it is one crossing with the shelf
    /// (RoadCrossingDetector.JoinStripsToShallows): on a road whose cells reach the bank past the shelf's own edge, the detector
    /// makes no short river ford of the strip, only the bridge and the shelf's run beside it.</summary>
    [Fact]
    public void TheRiverStripBetweenABridgesBankAndTheShelfIsOneCrossingWithTheShelf()
    {
        var world = new EdgeWorld { Edge = 13f };
        _scope.WithWorld(world);
        var path = new List<Vector2>();
        for (float x = -64f; x <= -16f; x += 8f) path.Add(new Vector2(x, 0f));
        path.Add(new Vector2(-11.5f, 0f));
        path.Add(new Vector2(40f, 0f));
        path.Add(new Vector2(48f, 0f));
        var found = RoadCrossingDetector.Detect(path, world, RoadRules.Plain, bridges: true, fords: true);
        foreach (RoadCrossing c in found) _out.WriteLine($"{c} idx {c.FromIndex}..{c.ToIndex} shallow {c.Shallow}");
        Assert.Single(found, c => c.Kind == CrossingKind.Bridge);
        Assert.Single(found, c => c.Shallow);
        Assert.DoesNotContain(found, c => c.Kind == CrossingKind.Ford && !c.Shallow);
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    /// <summary>
    /// A river bridge whose swamp-side bank stands on ground under the dry floor, on a crossing read in another biome (edge
    /// 13: its shores' middle in the Meadows, so no shelf walks the bank out), is still built dry: the road generated across
    /// it (RoadNetworkGenerator.GenerateRoad) meets both structure ends (StructureEnds.Of) and lays its road at each bank no
    /// lower than RoadConstants.DryRoadFloor, and its deck ends no lower than BridgeLayout.MinDeck. The waded swamp shelf the
    /// road walks to that bank, natural ground under the water line, is laid the same way: every land piece stands on the
    /// dry floor (RoadNetworkGenerator's land floor). The bank point's ground is not what is built.
    /// </summary>
    [Fact]
    public void ASwampBankUnderTheDryFloorOnACrossingReadInAnotherBiomeIsBuiltDry()
    {
        var world = new EdgeWorld { Edge = 13f };
        _scope.WithWorld(world);
        RoadNetworkGenerator.Reset();
        var pieces = new List<RoadSpatialGrid.PlannedPath>();
        try
        {
            RoadNetworkGenerator.PieceCommitted = (plan, _) => pieces.Add(plan);
            SetPathfinder(new RoadPathfinder(world, RoadRules.Plain) { Fords = true, Bridges = true });
            Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-120f, 0f), 0f, new Vector2(120f, 0f), 0f, 4f, TestRecord.Current, "swamp edge"),
                RoadSpatialGrid.LastRefusal);

            // The bridge, and the shelf out to it as one raised ford beside it (one crossing from the bridge's bank out over the
            // shelf, as the build reads it): road, no structure.
            var crossings = RoadNetworkGenerator.GetRoadCrossings();
            RoadCrossing c = Assert.Single(crossings, x => x.Kind == CrossingKind.Bridge);
            foreach (RoadCrossing other in crossings)
                if (other != c) Assert.True(other.Kind == CrossingKind.Ford && other.Style == FordStyle.Raise, $"{other} beside the bridge");
            Vector2 wet = c.FromBank.x < c.ToBank.x ? c.FromBank : c.ToBank;
            float wetGround = RoadWater.Ground(world, wet);
            _out.WriteLine($"bridge {c.FromBank}..{c.ToBank}; swamp bank {wet} on {wetGround:F2} m");
            // The case: the swamp-side bank on ground under the dry floor, on a crossing read in the Meadows.
            Assert.Equal(Heightmap.Biome.Swamp, RoadBiome.At(world, wet));
            Assert.Equal(Heightmap.Biome.Meadows, RoadBiome.OfCrossing(c.FromBank, c.ToBank, world));
            Assert.True(wetGround < RoadConstants.DryRoadFloor, $"the swamp bank stands on {wetGround:F2} m, not under the dry floor");

            var (near, far) = StructureEnds.Of(c, world, TestRecord.Current);
            var deck = BridgeLayout.DeckEndHeights(c, world);
            _out.WriteLine($"ends meet {near.MeetHeight:F2} / {far.MeetHeight:F2}; deck ends {deck.from:F2} / {deck.to:F2}");
            Assert.True(near.MeetHeight >= RoadConstants.DryRoadFloor && far.MeetHeight >= RoadConstants.DryRoadFloor,
                $"an end met at {near.MeetHeight:F2} / {far.MeetHeight:F2} m, under the dry floor {RoadConstants.DryRoadFloor}");
            float minDeck = BridgeLayout.MinDeck(c.WaterLevel);
            Assert.True(deck.from >= minDeck && deck.to >= minDeck, $"a deck end at {deck.from:F2} / {deck.to:F2} m, under {minDeck:F2}");

            foreach (Vector2 bank in new[] { c.FromBank, c.ToBank })
            {
                int n = 0;
                foreach (var p in pieces)
                    for (int i = 0; i < p.Points.Count; i++)
                        if (Vector2.Distance(p.Points[i], bank) <= 8f)
                        {
                            n++;
                            Assert.True(p.Heights[i] >= RoadConstants.DryRoadFloor,
                                $"the road at {p.Points[i]} by the bank {bank} stands at {p.Heights[i]:F2} m, under the dry floor");
                        }
                Assert.True(n > 0, $"no road meets the bank {bank}");
            }

            // The waded shelf: every land piece over ground under the water line stands on the dry floor.
            int waded = 0;
            foreach (var p in pieces)
                for (int i = 0; i < p.Points.Count; i++)
                {
                    if (!RoadWater.Wet(RoadWater.Ground(world, p.Points[i]))) continue;
                    waded++;
                    Assert.True(p.Heights[i] >= RoadConstants.DryRoadFloor,
                        $"the road over the waded shelf at {p.Points[i]} stands at {p.Heights[i]:F2} m, under the dry floor");
                }
            _out.WriteLine($"{waded} road points over natural ground under the water line, all on the dry floor");
            Assert.True(waded > 0, "the road walks no waded shallow, so the shelf case is not exercised");
        }
        finally
        {
            RoadNetworkGenerator.PieceCommitted = null;
            SetPathfinder(null);
            RoadNetworkGenerator.Reset();
        }
    }
}
