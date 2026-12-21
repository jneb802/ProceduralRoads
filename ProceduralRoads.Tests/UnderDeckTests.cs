using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using static ProceduralRoads.Tests.DvergrViaductTests;

namespace ProceduralRoads.Tests;

/// <summary>
/// A road under a deck (BridgeStructures.PassUnder, the one pass-under rule): under any kit's deck where its player box (a
/// player's headroom, RockClearances.Bottom to RockClearances.Top over its surface, its width across) meets none of the deck's
/// bodies (the deck, its supports, every kit), at RoadRules.ViaductUnderPriceShare of its price. Both ways: a road under a laid
/// deck (the search's step cost, the build's UnderALaidDeck), and a viaduct over a stored road (the search's viaduct line, the
/// build's BuiltRefusal).
/// </summary>
public sealed class UnderDeckTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public UnderDeckTests()
    {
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

    private static RoadPathfinder Finder(WorldGenerator world, bool viaducts) =>
        new(world, RoadRules.Plain) { Stairs = true, Viaducts = viaducts, TerrainVarianceThreshold = 1000f, Meander = 0f };

    private static readonly MethodInfo UnderDecksStep = typeof(RoadPathfinder).GetMethod("UnderDecks", BindingFlags.NonPublic | BindingFlags.Instance)!;

    /// <summary>The valley's viaduct, laid by a generated road west to east, and the deck as a road under it reads it.</summary>
    private (RoadCrossing viaduct, BridgeStructures.UnderDeck deck) LayViaduct(MistValley world)
    {
        _scope.WithWorld(world);
        SetPathfinder(Finder(world, viaducts: true));
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(-100f, 0f, 0f), 0f, new Vector3(100f, 0f, 0f), 0f, 4f, TestRecord.Current, "valley"));
        RoadCrossing viaduct = Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), c => c.ValleyJump);
        BridgeStructures.UnderDeck? deck = BridgeStructures.UnderDeckOf(viaduct, world, TestRecord.Current);
        Assert.NotNull(deck);
        Assert.Equal(BridgeStructures.Kit.DvergrViaduct, deck!.Kit);
        return (viaduct, deck);
    }

    /// <summary>The cell columns x (search cell centres on the valley's floor) a road north to south passes under the deck at
    /// the floor's height (clear of every pier), and those it may not (on a pier).</summary>
    private static (List<float> clear, List<float> onPier) Columns(MistValley world, BridgeStructures.UnderDeck deck)
    {
        var clear = new List<float>();
        var onPier = new List<float>();
        for (float x = -16f; x <= 16f; x += RoadPathfinder.CellSize)
        {
            float h = world.GetHeight(x, 0f);
            var v = BridgeStructures.PassUnder(new Vector2(x, 0f), h, RoadConstants.RoadWidth, deck, out _);
            if (v == BridgeStructures.Under.Under) clear.Add(x);
            else if (v == BridgeStructures.Under.Refused) onPier.Add(x);
        }
        return (clear, onPier);
    }

    private static RoadSpatialGrid.PlannedPath Plan(float x, float h, float from = -30f, float to = 30f)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        for (float z = from; z <= to; z += 2f) { points.Add(new Vector2(x, z)); heights.Add(h); }
        return new RoadSpatialGrid.PlannedPath(points, heights, new List<RoadPointDebugInfo>(), RoadConstants.RoadWidth, to - from, false);
    }

    /// <summary>A road along the valley's floor under a high viaduct (its floor 12 m over the road) passes under it, between
    /// its piers, and pays half for its stretch under the deck: cheaper than the same road with no viaduct there.</summary>
    [Fact]
    public void ARoadPassesUnderAHighDeckDiscounted()
    {
        var world = Valley();
        var (viaduct, deck) = LayViaduct(world);
        var (clear, _) = Columns(world, deck);
        Assert.NotEmpty(clear);
        float x = clear[0];
        RoadPathfinder later = Finder(world, viaducts: false);
        List<Vector2>? path = later.FindPath(new Vector2(x, -64f), new Vector2(x, 64f));
        Assert.NotNull(path);
        float under = later.LastPathCost;
        // Every point of it misses the piers, and some of it is under the deck.
        bool anyUnder = false;
        for (int i = 1; i < path!.Count; i++)
            for (float t = 0f; t <= 1f; t += 0.05f)
            {
                Vector2 q = Vector2.Lerp(path[i - 1], path[i], t);
                var v = BridgeStructures.PassUnder(q, world.GetHeight(q.x, q.y), RoadConstants.RoadWidth, deck, out string? why);
                Assert.True(v != BridgeStructures.Under.Refused, why);
                anyUnder |= v == BridgeStructures.Under.Under;
            }
        Assert.True(anyUnder, "the road does not pass under the deck");

        // The same road with no viaduct over the valley.
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        RoadPathfinder bare = Finder(world, viaducts: false);
        Assert.NotNull(bare.FindPath(new Vector2(x, -64f), new Vector2(x, 64f)));
        Assert.True(under < bare.LastPathCost - 1f, $"under the deck {under:F1}, with no deck {bare.LastPathCost:F1}");
        Assert.True(under > bare.LastPathCost * RoadRules.ViaductUnderPriceShare, $"under the deck {under:F1}, with no deck {bare.LastPathCost:F1}");
    }

    /// <summary>Under a deck whose floor stands less than a player's headroom over the road (RockClearances.Top over its
    /// surface), the road is refused, by the rule and by the build (UnderALaidDeck); with the headroom and off the piers it
    /// passes. No 4 m clearance of its own: 2.6 m under the floor passes.</summary>
    [Fact]
    public void ARoadUnderALowDeckIsRefused()
    {
        var world = Valley();
        var (_, deck) = LayViaduct(world);
        var (clear, _) = Columns(world, deck);
        float x = clear[0];
        float floor = deck.Deck - BridgeStructures.DeckDepth(BridgeStructures.Kit.DvergrViaduct);
        float low = floor - RockClearances.Top(0f) + 0.5f, high = floor - RockClearances.Top(0f) - 0.5f;
        Assert.True(floor - high < 4f, "the old 4 m clearance");
        Assert.Equal(BridgeStructures.Under.Refused, BridgeStructures.PassUnder(new Vector2(x, 0f), low, 4f, deck, out _));
        Assert.Equal(BridgeStructures.Under.Under, BridgeStructures.PassUnder(new Vector2(x, 0f), high, 4f, deck, out _));
        Assert.NotNull(RoadNetworkGenerator.UnderALaidDeck(new List<RoadSpatialGrid.PlannedPath> { Plan(x, low) }, out _));
        Assert.Null(RoadNetworkGenerator.UnderALaidDeck(new List<RoadSpatialGrid.PlannedPath> { Plan(x, high) }, out _));
    }

    /// <summary>A road through a pier is refused, however high the deck over it: by the rule, by the build, and the search
    /// takes no step through one.</summary>
    [Fact]
    public void ARoadThroughAPierIsRefused()
    {
        var world = Valley();
        var (viaduct, deck) = LayViaduct(world);
        List<float> piers = DvergrViaduct.PierAlongs(viaduct, world, TestRecord.Current);
        Assert.NotEmpty(piers);
        Vector2 pier = viaduct.FromBank + viaduct.Direction * piers[0];
        float h = world.GetHeight(pier.x, pier.y);
        Assert.Equal(BridgeStructures.Under.Refused, BridgeStructures.PassUnder(pier, h, 4f, deck, out string? why));
        Assert.Contains("support", why);
        Assert.NotNull(RoadNetworkGenerator.UnderALaidDeck(new List<RoadSpatialGrid.PlannedPath> { Plan(pier.x, h) }, out _));
        // The search: a step along the pier's column, through it, is refused.
        RoadPathfinder later = Finder(world, viaducts: false);
        int cx = Mathf.RoundToInt(pier.x / RoadPathfinder.CellSize);
        var (_, onPier) = Columns(world, deck);
        if (onPier.Contains(cx * RoadPathfinder.CellSize))
        {
            object[] args = { new Vector2i(cx, -1), new Vector2i(cx, 0), DirectionIndex(0, 1), h, h, 0f };
            Assert.False((bool)UnderDecksStep.Invoke(later, args)!);
        }
    }

    /// <summary>A viaduct is bought and built over a stored road along the valley's floor that it clears (its floor over the
    /// road by the clearance, the road off its piers); over one on a pier's line it is not (the search buys no jump there, and
    /// the build refuses it).</summary>
    [Fact]
    public void AViaductOverAnExistingRoadIsBuiltWhenItClears()
    {
        var probe = Valley();
        var (viaduct, deck) = LayViaduct(probe);
        var (clear, onPier) = Columns(probe, deck);
        Assert.NotEmpty(clear);
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();

        var world = Valley();
        _scope.WithWorld(world);
        Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(clear[0], -198f), new(clear[0], 198f) }, 4f, world, RoadRules.Plain));
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadPathfinder finder = Finder(world, viaducts: true);
        Assert.NotNull(finder.FindPath(new Vector2(-100f, 0f), new Vector2(100f, 0f)));
        Assert.NotEmpty(finder.LastViaductJumps);
        // The build lets it stand over the road.
        Assert.Null(RoadNetworkGenerator.BuiltRefusal(new List<RoadSpatialGrid.PlannedPath>(), new List<RoadCrossing> { viaduct }, out _, out _, TestRecord.Current));

        if (onPier.Count == 0) return;
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        Assert.True(RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(onPier[0], -198f), new(onPier[0], 198f) }, 4f, world, RoadRules.Plain));
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadPathfinder refused = Finder(world, viaducts: true);
        refused.FindPath(new Vector2(-100f, 0f), new Vector2(100f, 0f));
        Assert.DoesNotContain(refused.LastViaductJumps, j => DvergrViaduct.SameJump(j.from, j.to, viaduct.FromBank, viaduct.ToBank));
        Assert.NotNull(RoadNetworkGenerator.BuiltRefusal(new List<RoadSpatialGrid.PlannedPath>(), new List<RoadCrossing> { viaduct }, out _, out string why, TestRecord.Current));
        Assert.StartsWith("road under the deck", why);
    }

    /// <summary>Search and build give one verdict: for straight road steps north to south across the deck, in every cell
    /// column of the valley and at heights from the floor's to over the clearance, the search's step (RoadPathfinder.UnderDecks)
    /// passes exactly where the build (UnderALaidDeck, the same line planned at the same heights) does.</summary>
    [Fact]
    public void TheSearchsVerdictEqualsTheBuilds()
    {
        var world = Valley();
        var (_, deck) = LayViaduct(world);
        RoadPathfinder later = Finder(world, viaducts: false);
        float floor = deck.Deck - BridgeStructures.DeckDepth(BridgeStructures.Kit.DvergrViaduct);
        int passed = 0, refused = 0;
        for (int cx = -2; cx <= 2; cx++)
            foreach (float h in new[] { world.GetHeight(cx * RoadPathfinder.CellSize, 0f), floor - 6f, floor - 2.3f, floor - 1.9f, floor - 1f })
                foreach (var (z0, z1) in new[] { (-1, 0), (0, 1) })
                {
                    object[] args = { new Vector2i(cx, z0), new Vector2i(cx, z1), DirectionIndex(0, z1 - z0), h, h, 0f };
                    bool search = (bool)UnderDecksStep.Invoke(later, args)!;
                    var line = new RoadSpatialGrid.PlannedPath(
                        new List<Vector2> { new(cx * RoadPathfinder.CellSize, z0 * RoadPathfinder.CellSize), new(cx * RoadPathfinder.CellSize, z1 * RoadPathfinder.CellSize) },
                        new List<float> { h, h }, new List<RoadPointDebugInfo>(), RoadConstants.RoadWidth, RoadPathfinder.CellSize, false);
                    bool build = RoadNetworkGenerator.UnderALaidDeck(new List<RoadSpatialGrid.PlannedPath> { line }, out _) == null;
                    Assert.True(search == build, $"column {cx}, {z0}->{z1}, road at {h:F1}: search {search}, build {build}");
                    if (search) passed++; else refused++;
                }
        Assert.True(passed > 0 && refused > 0, $"passed {passed}, refused {refused}");
    }

    /// <summary>A road under a stone arch bridge passes where its player box clears the arches and misses every pier bay; on a
    /// pier bay, or with the arches' feet in its headroom, it is refused.</summary>
    [Fact]
    public void ARoadPassesUnderAStoneArch()
    {
        // The stone kit's reference bridge (StoneBridgeTests): 20 m along +x, its deck at 34.83 m, the bed 2.5 m lower, on the
        // first seed whose draw is the stone kit (BridgeStructures.KitFor, the one owner of a crossing's kit).
        var world = new StoneBridgeTests.ReferenceWorld { Drop = 2.5f };
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-10f, 0f), new Vector2(10f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        c.WaterLevel = 34.83f - BridgeLayout.DeckFreeboard;
        BridgeStructures.DecideKind(c, world, TestRecord.Current);
        for (world.Seed = 1; BridgeStructures.KitFor(c, world, TestRecord.Current) != BridgeStructures.Kit.Stone; world.Seed++) Assert.True(world.Seed < 60);
        BridgeStructures.UnderDeck? deck = BridgeStructures.UnderDeckOf(c, world, TestRecord.Current);
        Assert.NotNull(deck);
        Assert.Equal(BridgeStructures.Kit.Stone, deck!.Kit);
        List<BridgeStructures.KeptOut> piers = BridgeLayout.StoneKeepOut(c, world);
        Assert.NotEmpty(piers);
        float floor = deck.Deck - BridgeLayout.StoneDeckDepth;
        float h = floor - RockClearances.Top(0f) - 0.5f;
        // An opening: no pier bay within the road's half width of its centre.
        float? opening = null;
        for (float x = -9f; x <= 9f && opening == null; x += 0.5f)
            if (piers.All(s => Mathf.Abs(x - s.Centre.x) > s.HalfAlong + 2.5f)) opening = x;
        Assert.NotNull(opening);
        Assert.Equal(BridgeStructures.Under.Under, BridgeStructures.PassUnder(new Vector2(opening!.Value, 0f), h, 4f, deck, out _));
        Assert.Equal(BridgeStructures.Under.Refused, BridgeStructures.PassUnder(new Vector2(opening.Value, 0f), floor - RockClearances.Top(0f) + 0.5f, 4f, deck, out _));
        BridgeStructures.KeptOut inner = piers.OrderBy(s => Mathf.Abs(s.Centre.x)).First();
        Assert.Equal(BridgeStructures.Under.Refused, BridgeStructures.PassUnder(inner.Centre, h, 4f, deck, out string? why));
        Assert.Contains("support", why);
        // The build reads the same rule of its own deck over the road.
        var road = new RoadSpatialGrid.PlannedPath(new List<Vector2> { new(opening.Value, -10f), new(opening.Value, 10f) }, new List<float> { h, h },
            new List<RoadPointDebugInfo>(), 4f, 20f, false);
        Assert.Null(RoadNetworkGenerator.BuiltRefusal(new List<RoadSpatialGrid.PlannedPath> { road }, new List<RoadCrossing> { c }, out _, out _, TestRecord.Current));
    }

    /// <summary>No kit keeps every road from under its deck: a railed wooden kit is judged by
    /// its own pieces. Over a river ships sail, its deck is left open over the ship's way between columns: a road along the bed
    /// passes under it there; through a column it is refused; the build reads the same rule of its own deck over the road. Its
    /// columns 2 m apart leave no 4 m road a way through elsewhere.</summary>
    [Fact]
    public void ARoadPassesUnderAWoodenDeckOnlyClearOfItsPieces()
    {
        var world = new StoneBridgeTests.ReferenceWorld { Drop = 2.5f };
        _scope.WithWorld(world);
        var c = RoadCrossing.Between(new Vector2(-10f, 0f), new Vector2(10f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        c.WaterLevel = 34.83f - BridgeLayout.DeckFreeboard;
        BridgeStructures.DecideKind(c, world, TestRecord.Current);
        c.Kit = BridgeStructures.Kit.WoodRail;
        StairKeepOut.Reset();
        BridgeStructures.UnderDeck? wood = BridgeStructures.UnderDeckOf(c, world, TestRecord.Current);
        Assert.NotNull(wood);
        Assert.Equal(BridgeStructures.Kit.WoodRail, wood!.Kit);
        Assert.NotNull(wood.Bodies);
        var columns = wood.Bodies!.Boxes.Where(b => b.Kind == StructurePieceKind.Post && b.Low < wood.Deck - 3f && Mathf.Abs(b.Centre.x) < 9f).ToList();
        Assert.NotEmpty(columns);
        float bed = world.GetHeight(0f, 0f);
        Assert.Equal(BridgeStructures.Under.Under, BridgeStructures.PassUnder(new Vector2(0f, 0f), bed, 4f, wood, out string? why));
        Assert.Equal(BridgeStructures.Under.Refused, BridgeStructures.PassUnder(columns[0].Centre, world.GetHeight(columns[0].Centre.x, columns[0].Centre.y), 4f, wood, out why));
        Assert.Contains("support", why);
        var road = new RoadSpatialGrid.PlannedPath(new List<Vector2> { new(0f, -10f), new(0f, 10f) }, new List<float> { bed, bed },
            new List<RoadPointDebugInfo>(), 4f, 20f, false);
        Assert.Null(RoadNetworkGenerator.BuiltRefusal(new List<RoadSpatialGrid.PlannedPath> { road }, new List<RoadCrossing> { c }, out _, out _, TestRecord.Current));
    }

    /// <summary>One pass-under rule for roads and staircases: a staircase's walking box (StairLayout.ClearanceOf, a
    /// player's headroom over its treads) under a laid viaduct meets the deck's bodies exactly where a road at the same surface is
    /// refused (BridgeStructures.PassUnder): the same bodies (UnderDeck.Bodies), the same headroom (RockClearances). A flight under
    /// the deck with a player's headroom over it is not refused, one whose box reaches the deck's floor is.</summary>
    [Fact]
    public void AStaircaseUnderADeckIsJudgedAsARoadIs()
    {
        var world = Valley();
        var (_, deck) = LayViaduct(world);
        var (clear, _) = Columns(world, deck);
        float x = clear[0];
        float floor = deck.Deck - BridgeStructures.DeckDepth(BridgeStructures.Kit.DvergrViaduct);
        int passed = 0, refused = 0;
        foreach (float under in new[] { 6f, 3.4f, 3.2f, 2.4f, 1.5f })
        {
            // A flat floor (a level walk) and a stair's first stretch, 4 m wide, walked north across the deck's line.
            float surface = floor - under;
            StairClearance flat = StairLayout.ClearanceOf(false, new Vector2(x, -1f), new Vector2(0f, 1f), 0f, surface, 4f, 2f, 0);
            bool stair = deck.Bodies!.Meets(flat);
            bool road = BridgeStructures.PassUnder(new Vector2(x, 0f), surface, 4f, deck, out _) == BridgeStructures.Under.Refused;
            Assert.True(stair == road, FormattableString.Invariant($"{under} m under the floor: staircase met {stair}, road refused {road}"));
            if (road) refused++; else passed++;
        }
        Assert.True(passed > 0 && refused > 0, $"passed {passed}, refused {refused}");
    }

    /// <summary>A 0.10 m flex on the pass-under box top leaves 2.00 m clear under a deck for both roads
    /// (BridgeStructures.PassUnder) and staircases (StairKeepOut.Meets): passes at 2.00 m clear, refused below 2.00 m.</summary>
    [Fact]
    public void PassUnderFlexAllowsTwoMetresUnderADeckAndRefusesBelow()
    {
        var world = Valley();
        var (_, deck) = LayViaduct(world);
        var (clear, _) = Columns(world, deck);
        float x = clear[0];
        // Lowest solved deck body directly over the 4 m road box at (x, 0).
        float ceiling = deck.Bodies!.Boxes
            .Where(b =>
            {
                float ex = Mathf.Abs(b.U.x) * b.HalfU + Mathf.Abs(b.U.y) * b.HalfV;
                float ez = Mathf.Abs(b.U.y) * b.HalfU + Mathf.Abs(b.U.x) * b.HalfV;
                return Mathf.Abs(b.Centre.x - x) < ex + 2f && Mathf.Abs(b.Centre.y) < ez + 2f && b.Low > world.GetHeight(x, 0f);
            })
            .Min(b => b.Low);
        float atTwo = ceiling - BridgeStructures.PassUnderTop(0f);
        float belowTwo = atTwo + 0.02f;

        Assert.Equal(BridgeStructures.Under.Under, BridgeStructures.PassUnder(new Vector2(x, 0f), atTwo, 4f, deck, out _));
        Assert.Equal(BridgeStructures.Under.Refused, BridgeStructures.PassUnder(new Vector2(x, 0f), belowTwo, 4f, deck, out _));

        // Staircase box centred at (x, 0) (from z = -1 to +1, 4 m wide, 2 m deep), matching the road box over the same deck span.
        StairClearance stairAtTwo = StairLayout.ClearanceOf(false, new Vector2(x, -1f), new Vector2(0f, 1f), 0f, atTwo, 4f, 2f, 0);
        StairClearance stairBelowTwo = StairLayout.ClearanceOf(false, new Vector2(x, -1f), new Vector2(0f, 1f), 0f, belowTwo, 4f, 2f, 0);
        Assert.False(deck.Bodies!.Meets(stairAtTwo), "staircase passes at 2.00 m clear under deck");
        Assert.True(deck.Bodies!.Meets(stairBelowTwo), "staircase refused below 2.00 m under deck");
    }

    /// <summary>A Mistlands valley whose viaduct (32 m from rim to rim, its deck at 60 m, 16 m over the floor) stands on piers 16 m
    /// apart: x = -16, 0 and 16, so a road on the search cells x = -8 or 8 passes between them.</summary>
    private static MistValley Valley() => new() { Depth = 16f, FloorHalf = 12f, Face = 1.5f };

    private static int DirectionIndex(int dx, int dz) =>
        Array.FindIndex(RoadPathfinder.Directions, d => d.x == dx && d.y == dz);
}
