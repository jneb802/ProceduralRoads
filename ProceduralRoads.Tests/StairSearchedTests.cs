using System;
using System.Collections.Generic;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// The one way a staircase layout is searched (StairLayout.Searched): a flight searched
/// down from a top (StairLayout.BuildDown) goes through the same wrapper as a climb searched up (StairLayout.Build): trusting the
/// kit (StairSupport.TrustedInside) and read with the full support check (StairLayout.PlanHeld), searched again untrusted where it
/// refuses; and searched again relaxed where it finds nothing (StairLayout.Relaxing).
/// </summary>
public sealed class StairSearchedTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    public StairSearchedTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        StairLayout.Relaxing = false;
    }

    /// <summary>A flight searched down that finds no layout is searched again relaxed, as a climb is
    /// (StairWidthTests.AStaircaseThatFindsNothingIsRetriedRelaxedAtEveryWidth): down a wall too high for any layout, the
    /// relaxed search's steps are spent too.</summary>
    [Fact]
    public void AFlightSearchedDownThatFindsNothingIsRetriedRelaxedAsAClimbIs()
    {
        static float Wall(float x, float z) => z > 6f ? 60f : 0f;
        var top = new StairContinuation(new Vector2(0f, 12f), 180f, 60f, StairPieceKind.Landing, 1);
        int before = StairLayout.RelaxedRetries;
        StairPlan plan = StairLayout.BuildDown(top, new Vector2(0f, 0f), Wall, StairWidth.TwoStairsMetres, StairKit.Stone, maxExpansions: 2000,
            totalExpansions: 2000, stallExpansions: 500);
        Assert.False(plan.Reached);
        Assert.True(StairLayout.RelaxedRetries > before, "searched down, not searched again relaxed");
    }

    /// <summary>A flight searched down trusting the kit is read with the full support check
    /// (StairLayout.PlanHeld) between its foot and its top edge, as a climb is; one it refuses is searched again untrusted, so the
    /// flight laid is one the full check holds. Down a narrow crest, one stair of black marble wide (its fillers are where the
    /// trust is wrong): the trusted search lays a walk the full check refuses. Laid as a flight off a deck (StairLayout.OffADeck,
    /// the flights searched down): a road's staircase down a narrow crest stands over ground falling away on both sides, a ridge
    /// stair the road's ridge judge refuses (RoadRidges.OnAWalk); a deck flight is judged for
    /// trenches only.</summary>
    [Fact]
    public void AFlightSearchedDownTrustingTheKitIsReadWithTheFullCheckAsAClimbIs()
    {
        static float Crest(float x, float z) => 0.5f * z - 2f * Mathf.Abs(x - 0.3f * z);
        var top = new StairContinuation(new Vector2(7.2f, 24f), 180f, Crest(7.2f, 24f), StairPieceKind.Landing, 1);
        int before = StairLayout.TrustRejects;
        bool deck = StairLayout.OffADeck;
        StairLayout.OffADeck = true;
        StairPlan plan;
        try
        {
            plan = StairLayout.BuildDown(top, new Vector2(0f, 0f), Crest, StairWidth.TwoStairsMetres, StairKit.BlackMarble, maxExpansions: 20000,
                totalExpansions: 40000, stallExpansions: 8000);
        }
        finally { StairLayout.OffADeck = deck; }
        Assert.True(plan.Reached, plan.Reason);
        Vector3 foot = plan.Foot!.Value;
        Assert.True(StairLayout.PlanHeld(new Vector2(foot.x, foot.z), top.Edge, StairWidth.TwoStairsMetres, plan, StairKit.BlackMarble, Crest),
            "a flight laid with a walk the full check refuses");
        Assert.True(StairLayout.TrustRejects > before, "the case needs a trusted layout the full check refuses");
    }

    /// <summary>Every reached trusted layout (stone and black marble alike) is verified once untrusted with the full support
    /// check (StairLayout.PlanHeldWhy), because trusted search screens supports with coarse ±0.9*half edge reads. The same
    /// climb up a plain slope in each kit.</summary>
    [Fact]
    public void EveryTrustedLayoutIsReadWithTheFullCheck()
    {
        static float Slope(float x, float z) => 0.8f * z;
        int Reads(StairKit kit)
        {
            int before = StairLayout.PlanHeldReads;
            StairPlan plan = StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 16f), Slope, StairWidth.TwoStairsMetres, kit, maxExpansions: 20000);
            Assert.True(plan.Reached, plan.Reason);
            return StairLayout.PlanHeldReads - before;
        }
        Assert.True(Reads(StairKit.Stone) > 0);
        Assert.True(Reads(StairKit.BlackMarble) > 0);
    }
}
