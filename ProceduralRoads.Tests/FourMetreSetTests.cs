using System;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>The gentle-going stall (StairLayout.StopFlat*), which no other
/// class pins.</summary>
public sealed class FourMetreSetTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _out;
    public FourMetreSetTests(ITestOutputHelper output) => _out = output;
    public void Dispose() { StairLayout.LaneKeep = null; _scope.Dispose(); }

    /// <summary>A search on gentle going (rise over run at most StopFlatRatio) still more than
    /// StopFlatLeft of its start's remaining walk from the goal after StopFlatAt pieces is stopped as a stall; steep going, a
    /// search closing in, or any other step count goes on.</summary>
    [Fact]
    public void StopFlatStopsOnlyAGentleSearchStillFarFromItsGoal()
    {
        int at = StairLayout.StopFlatAt;
        Assert.True(StairLayout.FlatGoing(StairLayout.StopFlatRatio * 100f, 100f));
        Assert.True(StairLayout.FlatGoing(-10f, 100f));
        Assert.False(StairLayout.FlatGoing(StairLayout.StopFlatRatio * 100f + 0.5f, 100f));
        Assert.False(StairLayout.FlatGoing(0f, 0f));
        Assert.True(StairLayout.StopsFlat(at, 60f, 100f));
        Assert.False(StairLayout.StopsFlat(at, 50f, 100f));
        Assert.False(StairLayout.StopsFlat(at - 1, 90f, 100f));
        Assert.False(StairLayout.StopsFlat(at + 1, 90f, 100f));
    }

    /// <summary>A gentle search that wanders, kept out of its way, is stopped at StopFlatAt pieces.</summary>
    [Fact]
    public void StopFlatStopsAWanderingGentleSearch()
    {
        Func<float, float, float> gentle = (x, z) => 0.1f * z + 0.05f * x;
        StairLayout.LaneKeep = p => p.y < 30f;
        StairPlan on = StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 120f), gentle, 4f, StairKit.Stone);
        _out.WriteLine($"on: {on.Reached} {on.Expansions} {on.Reason}");
        Assert.False(on.Reached);
        Assert.Contains("(stopflat)", on.Reason);
    }
}
