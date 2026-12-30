using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The searches a pathfinder remembers while an island is planned (RoadPathfinder.RemembersSearches), and the step fast paths
/// that read less per step (RoadLocationProtection.NoneWithin): each answers exactly as the search made afresh does.
/// </summary>
public class RememberedSearchTests : IDisposable
{
    private readonly ValheimWorldScope _world = new ValheimWorldScope();
    public RememberedSearchTests() { RoadLocationProtection.Reset(); RoadLocationProtection.Source = null; }
    public void Dispose() { PlacedLocations.Reset(); RoadLocationProtection.Reset(); RoadLocationProtection.Source = null; RoadSpatialGrid.Clear(); _world.Dispose(); }

    private static readonly Vector2 From = new(-400f, 100f), To = new(-100f, -300f);

    private static void SameAs(RoadPathfinder expected, List<Vector2>? expectedPath, RoadPathfinder actual, List<Vector2>? actualPath)
    {
        Assert.Equal(expectedPath == null, actualPath == null);
        if (expectedPath != null) Assert.Equal(expectedPath, actualPath!);
        Assert.Equal(expected.LastPathCost, actual.LastPathCost);
        Assert.Equal(expected.LastStairSteps, actual.LastStairSteps);
        Assert.Equal(expected.LastViaductJumps, actual.LastViaductJumps);
        Assert.Equal(expected.LastViaductGrounds, actual.LastViaductGrounds);
        Assert.Equal(expected.LastStartIndex, actual.LastStartIndex);
        Assert.Equal(expected.LastEndIndex, actual.LastEndIndex);
    }

    [Fact]
    public void ASearchAskedAgainOnTheSameNetworkIsAnsweredAsItWasMade()
    {
        var world = new SyntheticWorld { HasRiver = true, HasMountain = true };
        var fresh = new RoadPathfinder(world, RoadRules.Plain);
        var expected = fresh.FindPath(From, To);
        var remembering = new RoadPathfinder(world, RoadRules.Plain) { RemembersSearches = true };
        var first = remembering.FindPath(From, To);
        int before = RoadPathfinder.Recalled;
        var again = remembering.FindPath(From, To);
        Assert.Equal(before + 1, RoadPathfinder.Recalled);
        SameAs(fresh, expected, remembering, again);
        Assert.Equal(first, again);
        // The caller's list is its own: changing it changes nothing remembered.
        again!.Clear();
        Assert.Equal(expected, remembering.FindPath(From, To));
    }

    [Fact]
    public void ASearchAskedOtherwiseIsMadeAfresh()
    {
        var world = new SyntheticWorld { HasRiver = true, HasMountain = true };
        var remembering = new RoadPathfinder(world, RoadRules.Plain) { RemembersSearches = true };
        remembering.FindPath(From, To);
        int before = RoadPathfinder.Recalled;

        // Priced up round a point on its way: the search reads its price-ups.
        remembering.PenalizeAround(new Vector2(-250f, -100f), 40f);
        var penalised = remembering.FindPath(From, To);
        var fresh = new RoadPathfinder(world, RoadRules.Plain);
        fresh.PenalizeAround(new Vector2(-250f, -100f), 40f);
        SameAs(fresh, fresh.FindPath(From, To), remembering, penalised);

        // A setting of its own.
        remembering.ClearEarthworkPenalty();
        remembering.MaxGrade = 0.2f;
        var capped = remembering.FindPath(From, To);
        var freshCapped = new RoadPathfinder(world, RoadRules.Plain) { MaxGrade = 0.2f };
        SameAs(freshCapped, freshCapped.FindPath(From, To), remembering, capped);
        Assert.Equal(before, RoadPathfinder.Recalled);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void ASearchGoingOnFromAnEarlierOneFindsTheRoadOfOneFromTheStart(int seed)
    {
        var world = new SyntheticWorld { HasRiver = true, HasMountain = true };
        var rules = RoadRules.Plain;
        RoadSpatialGrid.Clear();
        Assert.True(RoadSpatialGrid.AddRoadPath(new() { To + new Vector2(-60f, 0f), To + new Vector2(60f, 20f) }, 4f, world, rules));
        RoadPathfinder Finder(bool remembers) => new(world, rules) { RemembersSearches = remembers, Stairs = true, Bridges = true, Fords = true, Viaducts = true, TurnWeight = 4f, Meander = 3f };
        RoadPathfinder afresh = Finder(false), again = Finder(true);
        var random = new System.Random(seed);
        long resumed = RoadPathfinder.SearchesResumed;
        List<Vector2>? path = null;
        var refused = new List<Vector2>();
        var hints = new List<Vector2> { To };
        for (int turn = 0; turn < 48; turn++)
        {
            if (path is { Count: > 3 })
            {
                int k = random.Next(1, path.Count - 1);
                Vector2 at = path[k], next = path[k + 1];
                // Refusals close, ban or price up; the rest hand back, open, lower a price, or change the network or the asking.
                int what = random.Next(14);
                if (what == 10)
                {
                    RoadSpatialGrid.AddRoadPath(new() { at + new Vector2(12f, 0f), at + new Vector2(44f, 6f) }, 4f, world, rules);
                    hints.Add(at + new Vector2(44f, 6f));
                }
                if (what == 11) refused.Clear();
                float random9 = random.Next(2) == 0 ? 0.5f : 1.5f;
                foreach (RoadPathfinder f in new[] { afresh, again })
                    switch (what)
                    {
                        case 0: f.PenalizeAround(at, 16f); break;
                        case 1: f.CloseToStairs(new[] { at }, 2); break;
                        case 2: f.BanJump(at, next); break;
                        case 3: f.BanViaduct(at, next); break;
                        case 4: f.KeepToGridHeadingsAt(at, 24f); break;
                        case 5: f.ClearNoStairs(); break;
                        case 6: f.ClearEarthworkPenalty(); break;
                        case 7: f.OpenToStairs(new[] { at }, 2); break;
                        case 8: f.StairLayerRefused(); break;
                        case 9: f.StairCostFixed *= random9; break;
                        case 12: f.TurnWeight = f.TurnWeight == 4f ? 2f : 4f; break;
                        case 13: f.Stairs = !f.Stairs; break;
                    }
            }
            bool join = random.Next(2) == 0;
            List<Vector2>? One(RoadPathfinder f) => join
                ? f.FindPathToNetwork(new[] { (From, 0f) }, RoadPathfinder.CellSize, () => false, hints, p => !refused.Exists(r => (r - p).sqrMagnitude < 64f))
                : f.FindPathBetween(new[] { (From, 0f), (From + new Vector2(24f, 0f), 5f) }, new[] { (To, 0f), (To + new Vector2(0f, 24f), 10f) }, From, To);
            path = One(afresh);
            SameAs(afresh, path, again, One(again));
            Assert.Equal(afresh.StepsSoFar, again.StepsSoFar);
            if (join && path != null && random.Next(3) == 0) refused.Add(path[path.Count - 1]);
        }
        Assert.True(RoadPathfinder.SearchesResumed > resumed, "no search went on from an earlier one");
    }

    /// <summary>As <see cref="ASearchGoingOnFromAnEarlierOneFindsTheRoadOfOneFromTheStart"/>, across a Mistlands valley a viaduct
    /// spans: its deferred crossings, its waiting gates, the discounted stretch before and after it and its far bank's closing to
    /// stairs all go on from the earlier search.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void ASearchGoingOnAcrossAViaductFindsTheRoadOfOneFromTheStart(int seed)
    {
        var world = new DvergrViaductTests.MistValley();
        _world.WithWorld(world);
        RoadSpatialGrid.Clear();
        Vector2 from = new(-100f, 0f), to = new(100f, 0f);
        Assert.True(RoadSpatialGrid.AddRoadPath(new() { to + new Vector2(0f, -40f), to + new Vector2(0f, 40f) }, 4f, world, RoadRules.Plain));
        RoadPathfinder Finder(bool remembers) => new(world, RoadRules.Plain)
        {
            RemembersSearches = remembers, Stairs = true, Viaducts = true, TerrainVarianceThreshold = 1000f, Meander = 0f,
            ViaductApproachReach = RoadConstants.DefaultViaductApproachReach,
        };
        RoadPathfinder afresh = Finder(false), again = Finder(true);
        var random = new System.Random(seed);
        long resumed = RoadPathfinder.SearchesResumed;
        int across = 0, acrossResumed = 0;
        List<Vector2>? path = null;
        var hints = new List<Vector2> { to };
        for (int turn = 0; turn < 40; turn++)
        {
            if (path is { Count: > 3 })
            {
                int k = random.Next(1, path.Count - 1), what = random.Next(8);
                Vector2 at = path[k], next = path[k + 1];
                var jumps = new List<(Vector2 from, Vector2 to)>(afresh.LastViaductJumps);
                foreach (RoadPathfinder f in new[] { afresh, again })
                    switch (what)
                    {
                        case 0: f.PenalizeAround(at, 16f); break;
                        case 1: f.CloseToStairs(new[] { at }, 2); break;
                        case 2: if (jumps.Count > 0) f.BanViaduct(jumps[0].from, jumps[0].to); break;
                        case 3: if (jumps.Count > 0) f.CloseToStairs(new[] { jumps[0].to }, 1); break;
                        case 4: f.KeepToGridHeadingsAt(at, 24f); break;
                        case 5: f.ClearNoStairs(); break;
                        case 6: f.ClearEarthworkPenalty(); break;
                        case 7: f.PenalizeAround(next, 8f); break;
                    }
            }
            bool join = random.Next(2) == 0;
            List<Vector2>? One(RoadPathfinder f) => join
                ? f.FindPathToNetwork(new[] { (from, 0f) }, RoadPathfinder.CellSize, () => false, hints, null)
                : f.FindPathBetween(new[] { (from, 0f), (from + new Vector2(0f, 24f), 5f) }, new[] { (to, 0f), (to + new Vector2(0f, 24f), 10f) }, from, to);
            path = One(afresh);
            long before = RoadPathfinder.SearchesResumed;
            SameAs(afresh, path, again, One(again));
            Assert.Equal(afresh.StepsSoFar, again.StepsSoFar);
            if (afresh.LastViaductJumps.Count == 0) continue;
            across++;
            if (RoadPathfinder.SearchesResumed > before) acrossResumed++;
        }
        Assert.True(RoadPathfinder.SearchesResumed > resumed, "no search went on from an earlier one");
        Assert.True(acrossResumed > 0, $"none of the {across} roads over a viaduct went on from an earlier search");
    }

    [Fact]
    public void AWriteToTheNetworkForgetsEverySearch()
    {
        var world = new SyntheticWorld { HasRiver = false };
        var remembering = new RoadPathfinder(world, RoadRules.Plain) { RemembersSearches = true };
        remembering.FindPath(From, To);
        RoadNetworkGenerator.IslandNetworkChanged();
        int before = RoadPathfinder.Recalled;
        remembering.FindPath(From, To);
        Assert.Equal(before, RoadPathfinder.Recalled);
    }

    [Fact]
    public void APathfinderNotRememberingSearchesEveryTime()
    {
        var world = new SyntheticWorld { HasRiver = false };
        var finder = new RoadPathfinder(world, RoadRules.Plain);
        int before = RoadPathfinder.Recalled;
        finder.FindPath(From, To);
        finder.FindPath(From, To);
        Assert.Equal(before, RoadPathfinder.Recalled);
    }

    /// <summary>Every field of a pathfinder is either read into what a remembered search is asked (its settings and closings), or
    /// what a search leaves, or a memo of terrain facts or a search's scratch. A field added is a fact a search might read: it
    /// fails here until it is put in one of these lists, and into RoadPathfinder.SettingsNow or the asking where a search reads it.</summary>
    [Fact]
    public void EveryFieldOfAPathfinderIsAskedOrKnownNotToChangeASearch()
    {
        string[] asked =
        {
            "SlopeMultiplier", "RiverPenalty", "WaterPenalty", "SteepSlopePenalty", "SteepSlopeThreshold", "TerrainVariancePenalty",
            "TerrainVarianceThreshold", "BaseCost", "StandingWaterPenalty", "Fords", "Bridges", "BridgeCostFixed", "BridgeCostPerMeter", "BridgeHeightShare",
            "Viaducts", "StopsAtItsGoal", "ViaductCostFixed", "ViaductCostPerMeter", "ViaductEndStairCostPerMeter", "ViaductApproachReach", "ViaductApproachFactor", "Stairs", "StairCostFixed",
            "StairCostPerMeterClimbed", "MaxGrade", "ReuseFactor", "LocationClearance", "TurnLimitDegrees", "Meander", "TurnWeight",
            "m_worldGen", "m_noStairs", "m_stairOpen", "m_noJumps", "m_noViaducts", "m_gridOnly", "m_earthworkPenalty",
            "m_stairLayerRefused",
        };
        string[] left =
        {
            "<LastStairSteps>k__BackingField", "<LastViaductJumps>k__BackingField", "<LastViaductGrounds>k__BackingField", "<LastPathCost>k__BackingField",
            "<AlreadyOnNetwork>k__BackingField", "<LastStartIndex>k__BackingField", "<LastEndIndex>k__BackingField", "m_lastIterations",
            "m_lastFailure", "m_squeezeHits", "m_shoreFills", "Activity", "m_stepsBefore",
        };
        string[] memos =
        {
            // Terrain facts for the pathfinder's life (QuadVariance is asked through m_terrain's setting).
            "m_terrain", "m_squeezed", "m_squeezeOwner", "m_viaductRow", "m_viaductCell", "m_offered", "m_crossings", "m_noCrossings", "m_cellRows", "m_cellRow", "m_cellRowCell",
            // What an island's searches remember together, or this one for itself (IslandMemos): the terrain's crossing and viaduct facts,
            // and the gates of a crossing's ends, by its cell and heading (keyed as the crossing facts are, with Shallows) or its deck
            // line. StructureEnds.Gates reads the terrain, the crossing, the earthwork cap and the stored roads where an end's landing
            // would raise them, no pathfinder field, closing or price; a gate is served only while every stored road it read is as it
            // was (StructureEnds.CrossingGates.Unchanged), else worked out again, the same as a fresh pathfinder works it out
            // (EndGateTests.ARoadLaidAcrossAnEndsLandingAfterItsGatesWereKeptTurnsThoseGatesOff...).
            "m_shared", "m_viaducts", "m_bridgeGates", "m_lineGates",
            // Whether the stored roads under a viaduct's line pass under it, by its line, on the network it was asked on.
            "m_roadUnder", "m_roadUnderNetwork",
            // What the searches before wrote, to go on from (RoadPathfinder.Resumed.cs): each read only as far as it was asked the same.
            "m_journals", "m_journalNetwork", "m_journal", "m_spareJournals",
            // Whether a river bridge jump is road (no gates), per cell and heading as its crossing facts (BridgeIsRoad): the
            // ground before roads alone (StructureEnds.IsRoad, the bank's natural ends).
            "m_bridgeIsRoad",
            // The network its island saw no stored road on (AnyRoadToReuse).
            "m_noRoadAt",
            // The bridge price a river viaduct is priced with, and the ground height delegate for InteriorWater, made once.
            "m_riverViaductBridgePrice", "m_groundHeightAt",
            // A search's own, set at its start.
            "m_searchStart", "m_searchEnd", "m_crossingDestination", "m_locations", "m_insideDeparture", "m_spareState", "m_fromRoadCell", "m_fromRoadKnown",
            "m_fromOnRoad", "m_fromClearCell", "m_fromClearKnown", "m_fromClear",
            // The heights of its goal cells (the mid-road entry share), read from its asked ends at its start.
            "m_goalHeights",
            // The fixed-point rule and the exact gates: the points a search pins its road to and the crossings' gates worked out with them (WithPins), set at its start (Pin).
            "m_pinStarts", "m_pinEnds", "m_pinnedGates",
            // A search's gated crossings, forgotten at its start (ClearGates): the states its far gates landed and the
            // crossings waiting for a near gate to be expanded, read only within the search (TurnAngle, OfferWaiting,
            // ReconstructPath; what it leaves is the path and its viaduct jumps, remembered above); and the gated crossing the
            // last TryGetViaduct or TryGetRiverCrossing found, set on their only way of returning true and read only just after.
            // And the river bridges deferred to their price (Defer), by their open-set mark, and the order its cells' plain and
            // discounted states closed in (ClosedInOrder), read only within the search.
            "m_gateJumps", "m_gateOffers", "m_gateOfferPool", "m_gateRoadClear", "m_gateCounters", "m_lastGated", "m_stairGates", "m_deferred", "m_closedOrder",
            // One expanded state's arrival and off-gate reading, forgotten at each state taken from the open set (TurnAngle, ReadOffGate).
            "m_turnFor", "m_turnAt", "m_turnArrived", "m_turnX", "m_turnY",
            "m_offGateAt", "m_offGateKnown", "m_offGateLanding", "m_offGateRun",
            // The memory itself.
            "m_remembers", "m_remembered",
            // How many searches it was asked, read between an island's steps (RoadNetworkGenerator.RouteIsland), never by a search.
            "<SearchesAsked>k__BackingField",
            // Whether its last search ended on its budget (LastSearchRanOut), that search's result read by the refusal it ended, never by a
            // search; set again by every search, a remembered one too, from m_lastIterations (left above, put back first).
            "<LastSearchRanOut>k__BackingField",
            // The settings it was made with (RoadRules): copied at its making into the fields asked (its prices, the viaduct
            // switch, its samples' measure); its junction step read through it is asked (JunctionStep).
            "Rules",
            // The cells it steps on, given at its making and never changed: its searches are remembered by it alone.
            "m_cell", "m_longestStepReach",
        };
        var known = new HashSet<string>(asked.Concat(left).Concat(memos));
        var fields = typeof(RoadPathfinder).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(f => f.Name).ToList();
        Assert.Empty(fields.Where(f => !known.Contains(f)));
        Assert.Empty(known.Where(f => !fields.Contains(f)));
    }

    /// <summary>What the terrain says of the viaducts from a cell is kept once for an island's searches, and a cell none leaves holds
    /// nothing of its own.</summary>
    [Fact]
    public void AnIslandsSearchesKeepACellsViaductsOnce()
    {
        var world = new SyntheticWorld { HasRiver = true, HasMountain = true };
        var alone = new RoadPathfinder(world, RoadRules.Plain) { Viaducts = true };
        var expected = alone.FindPath(From, To);
        var island = new IslandMemos(7);
        int rows = 0;
        for (int i = 0; i < 2; i++)
        {
            var search = new RoadPathfinder(world, RoadRules.Plain) { Viaducts = true };
            search.Share(island);
            SameAs(alone, expected, search, search.FindPath(From, To));
            if (i == 0) rows = island.Viaducts.Count;
        }
        Assert.True(rows > 0);
        Assert.Equal(rows, island.Viaducts.Count);
        Assert.All(island.Viaducts.Values, row => Assert.Same(RoadPathfinder.ViaductRow.None, row));
    }

    /// <summary>A search let go of (RoadPathfinder.LetGo) holds nothing it remembered, whoever still holds the search: every
    /// collection and memo of it that grows as it searches is gone. A field added is caught here.</summary>
    [Fact]
    public void ASearchLetGoOfHoldsNothingItRemembered()
    {
        var search = new RoadPathfinder(new SyntheticWorld { HasRiver = true, HasMountain = true }, RoadRules.Plain) { RemembersSearches = true };
        search.Share(new IslandMemos(7));
        Assert.NotNull(search.FindPath(From, To));
        FieldInfo turnFor = typeof(RoadPathfinder).GetField("m_turnFor", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Null(turnFor.GetValue(search));
        // As a search stopped in the middle of a turn's price would leave it.
        turnFor.SetValue(search, new CellMap<Vector2i>());
        // Its settings and closings, and what its last search left (the path's own steps).
        var kept = new HashSet<string> { "m_noStairs", "m_stairOpen", "m_noJumps", "m_noViaducts", "m_gridOnly", "m_earthworkPenalty", "m_pinStarts", "m_pinEnds",
            "m_squeezeHits", "m_shoreFills", "<LastStairSteps>k__BackingField", "<LastViaductJumps>k__BackingField", "<LastViaductGrounds>k__BackingField" };
        List<string> Holding() => typeof(RoadPathfinder).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(f => !kept.Contains(f.Name) && (typeof(System.Collections.IEnumerable).IsAssignableFrom(f.FieldType) || f.Name is "m_terrain" or "m_shared" or "m_spareState" or "m_remembered"
                || f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(CellMap<>))
                && f.GetValue(search) is object held
                // Emptied is not enough: a dictionary keeps the room its answers took. The journals and the paths of each search are few.
                && !(f.Name is "m_remembered" or "m_journals" or "m_spareJournals" && held.GetType().GetProperty("Count", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(held) is 0))
            .Select(f => f.Name).ToList();
        Assert.Contains("m_terrain", Holding());
        Assert.Contains("m_cellRows", Holding());
        search.LetGo();
        Assert.Empty(Holding());
    }

    /// <summary>A point no footprint comes near (RoadLocationProtection.NoneWithin, at the clearance and the longest step): no
    /// step of the search from it is refused for a footprint, as BlocksRoute refuses them one by one.</summary>
    [Fact]
    public void NoStepFromAPointNoFootprintComesNearIsRefusedForOne()
    {
        var rng = new System.Random(7);
        var footprints = new List<RoadLocationProtection.Footprint>();
        for (int i = 0; i < 40; i++)
            footprints.Add(new RoadLocationProtection.Footprint(new Vector2(rng.Next(-600, 600), rng.Next(-600, 600)), 5f + rng.Next(0, 40)));
        RoadLocationProtection.Set(footprints);
        const float clearance = 6f, cell = RoadPathfinder.CellSize;
        float reach = clearance + Mathf.Sqrt(5f) * cell + 1f;
        int clear = 0, near = 0;
        for (int i = 0; i < 4000; i++)
        {
            var p = new Vector2(rng.Next(-700, 700) * 1.03f, rng.Next(-700, 700) * 0.97f);
            if (!RoadLocationProtection.NoneWithin(p, reach)) { near++; continue; }
            clear++;
            foreach (Vector2Int d in RoadPathfinder.Directions)
                Assert.False(RoadLocationProtection.BlocksRoute(p, p + new Vector2(d.x, d.y) * cell, clearance, default));
        }
        Assert.True(clear > 100 && near > 100, $"{clear} clear, {near} near");
        // Right by a footprint's rim, it is never clear.
        Assert.False(RoadLocationProtection.NoneWithin(footprints[0].Centre + new Vector2(footprints[0].Radius + reach - 0.01f, 0f), reach));
    }
}
