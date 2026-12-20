using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The one shortest-road number: 10 m of road, measured as the road is, between
/// two structures' ends and between two staircase tops joined over a crest. StructureEnds.StubLength is it; the crest join reads it.
/// </summary>
public sealed class StubLengthTests
{
    private static List<Vector2> Road(float length) => new() { new Vector2(-3586.6f, -3564.8f), new Vector2(-3586.6f + length, -3564.8f) };

    /// <summary>Both rules read one number, 10 m.</summary>
    [Fact]
    public void TheShortestRoadBetweenTwoStructuresIsOneNumberForStructureEndsAndCrestJoins()
    {
        Assert.Equal(10f, StructureEnds.StubLength);
        Assert.Equal(StructureEnds.StubLength, RoadStairRuns.CrestStubJoinReach);
    }

    /// <summary>A stub between 8 and 10 m (as at -3586.6, -3564.8 on a test world: 9.7 m of road, its two ends 1.0 m apart in
    /// height) is a stub, refused; 10 m of road between the same ends is
    /// road; ends that share one level landing are never a stub.</summary>
    [Fact]
    public void RoadShorterThanTheOneNumberBetweenTwoStructuresIsAStub()
    {
        Assert.NotNull(StructureEnds.IsStub(Road(9.7f), 31.0f, 32.0f));
        Assert.Null(StructureEnds.IsStub(Road(10f), 31.0f, 32.0f));
        Assert.Null(StructureEnds.IsStub(Road(9.7f), 31.0f, 31.2f));
    }

    /// <summary>The one number read bank to bank (the shared-bank rule, a staircase foot over a structure's end): a bank measure has
    /// no joining piece in it, so the road between two banks is a stub under StubLength less the joining overlap, 8 m. At 10 m bank to bank, two decks 9 m apart (as on StoneTowerRuins08's road at
    /// (-7728, -2252) on a test world) would be read as sharing a bank.</summary>
    [Fact]
    public void TheOneShortestRoadNumberReadBankToBankLeavesOutTheJoiningOverlap()
    {
        Assert.Equal(8f, StructureEnds.StubLength - StructureEnds.JoinOverlap);
        Assert.True(StructureEnds.StubBetweenBanks(7.9f));
        Assert.False(StructureEnds.StubBetweenBanks(8f));
        Assert.False(StructureEnds.StubBetweenBanks(9f));
    }
}
