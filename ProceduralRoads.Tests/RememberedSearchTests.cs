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
            "m_lastFailure", "m_squeezeHits", "m_shoreFills", "Activity",
        };
        string[] memos =
        {
            // Terrain facts for the pathfinder's life (QuadVariance is asked through m_terrain's setting).
            "m_terrain", "m_squeezed", "m_squeezeOwner", "m_viaducts", "m_viaductRow", "m_viaductCell", "m_crossings", "m_noCrossings", "m_cellRows", "m_cellRow", "m_cellRowCell",
            // Terrain-only crossing facts shared across one island's finders (ViaductOverTerrain, CrossingTerrainOf, BridgeIsRoad).
            "m_islandCrossings",
            // The gates of a crossing's ends, a memo while the network they read is unchanged (StructureEnds.Gates reads
            // the terrain, the crossing, the earthwork cap, through the crossing detector its switches Shallows and ToWater, which no
            // generation code changes, and the stored roads where an end's landing would raise them, RoadStairRuns.RaiseOnTheGround;
            // no pathfinder field, closing or price): a river bridge jump's per cell and heading, keyed as the crossing facts it is
            // worked out from are (CrossingKey, with Shallows; BridgeGates); a valley viaduct's per deck line with the viaduct, kept
            // with its jump in m_viaducts (ViaductOverTerrain, LineGates). Each is served only while every stored road it read is as
            // it was (StructureEnds.CrossingGates.Unchanged), else worked out again: a fresh pathfinder works out the same gates for
            // the same key on the same network (EndGateTests.ARoadLaidAcrossAnEndsLandingAfterItsGatesWereKeptTurnsThoseGatesOff...).
            "m_bridgeGates", "m_lineGates",
            // Whether a river bridge jump is road (no gates), per cell and heading as its crossing facts (BridgeIsRoad): the
            // ground before roads alone (StructureEnds.IsRoad, the bank's natural ends).
            "m_bridgeIsRoad",
            // The bridge price a river viaduct is priced with, made once (BridgePrice, which reads the asked bridge settings when called).
            "m_riverViaductBridgePrice",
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
        };
        var known = new HashSet<string>(asked.Concat(left).Concat(memos));
        var fields = typeof(RoadPathfinder).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(f => f.Name).ToList();
        Assert.Empty(fields.Where(f => !known.Contains(f)));
        Assert.Empty(known.Where(f => !fields.Contains(f)));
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
