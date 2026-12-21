using System;
using System.Globalization;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// The layout search does not fit a row that ends in a state it has already expanded (StairLayout.AlreadyExpanded): made, the
/// row would only be dropped as it came off the queue. Pure speed: every layout, its reason, its budget verdict, its expansions
/// and its counts (HeldToFace, FitOffRoot, BuriedOffRoot) are as when every row is fitted, on
/// ground that needs a 180, an arrival held to face a location, and at every budget and stall of a search whose queue
/// empties as it stops (there the search runs again fitting every row).
/// </summary>
public sealed class StairExpandedRowTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    public StairExpandedRowTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        StairLayout.FitsEveryRowForTests = false;
    }

    private static string Print(StairPlan p)
    {
        string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        return $"reached {p.Reached} '{p.Reason}' out {p.OutOfBudget} exp {p.Expansions} held {p.HeldToFace} fit {p.FitOffRoot} buried {p.BuriedOffRoot}"
            + $" back {p.Backtracks} rev {p.Reversed}: "
            + string.Join(" ", p.Pieces.Select(x => $"{x.Kind}/{x.Prefab}/{F(x.Position.x)},{F(x.Position.y)},{F(x.Position.z)}/{F(x.YawDegrees)}"));
    }

    /// <summary>The plan <paramref name="build"/> makes with every row fitted and with rows into an expanded state skipped; equal,
    /// and the rows skipped.</summary>
    private (string every, string skipping, long skipped) Both(Func<StairPlan> build)
    {
        StairLayout.FitsEveryRowForTests = true;
        string every = Print(build());
        StairLayout.FitsEveryRowForTests = false;
        long before = StairLayout.SkippedRowsForTests;
        string skipping = Print(build());
        return (every, skipping, StairLayout.SkippedRowsForTests - before);
    }

    private static float Slope(float x, float z) => z / 3f;
    private static float Steep(float x, float z) => z * 1.2f;
    private static float Bumpy(float x, float z) => z * 0.6f + 2f * Mathf.Sin(x * 0.3f) * Mathf.Cos(z * 0.25f);
    /// <summary>A gully too narrow to curve round (ComposedTurnSearchTests): it turns back on squares (the 180).</summary>
    private static float WideGully(float x, float z) => z + (Math.Abs(x) > 12f ? 50f : 0f);

    private static Func<float, float, float> Ground(string name) => name switch
    {
        "slope" => Slope,
        "steep" => Steep,
        "bumpy" => Bumpy,
        _ => WideGully,
    };

    [Theory]
    [InlineData("steep")]
    [InlineData("bumpy")]
    [InlineData("gully")]
    public void ALayoutIsAsWhenEveryRowIsFitted(string ground)
    {
        const float width = 4f;
        Func<float, float, float> g = Ground(ground);
        Vector2 to = ground == "gully" ? new Vector2(0f, 16f) : new Vector2(6f, 30f);
        (string every, string skipping, long skipped) = Both(() => StairLayout.Build(new Vector2(0f, 0f), to, g, width, StairKit.Stone));
        _out.WriteLine($"skipped {skipped}: {skipping}");
        Assert.Equal(every, skipping);
        Assert.True(skipped > 0, "no row was skipped");
    }

    /// <summary>A staircase searched down onto a location's landing, its arrival held to face the location
    /// (StairPlan.HeldToFace, which RoadStairRuns reads): its finishes turned away are counted as when every row is fitted.</summary>
    [Fact]
    public void AnArrivalHeldToFaceALocationCountsAsWhenEveryRowIsFitted()
    {
        const float width = 4f;
        (string every, string skipping, long skipped) = Both(() => StairLayout.Build(new Vector2(0f, 0f), new Vector2(4f, 24f), Bumpy, width, StairKit.Stone,
            intoLocation: new Vector2(4f, 40f)));
        _out.WriteLine($"skipped {skipped}: {skipping}");
        Assert.Equal(every, skipping);
    }

    /// <summary>A search shut in a small round clearing: every state is expanded and its queue empties. At each budget and stall
    /// it stops as when every row is fitted (out of budget, or no piece fits), and where its queue had emptied as it stopped it
    /// was run again fitting every row.</summary>
    [Fact]
    public void EveryBudgetAndStallStopsAsWhenEveryRowIsFitted()
    {
        const float width = 4f, radius = 4f;
        Func<Vector2, bool> clearing = p => p.magnitude <= radius;
        StairPlan Lay(int budget, int stall) => StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 60f), Slope, width, StairKit.Stone,
            maxExpansions: budget, stallExpansions: stall, allowed: clearing);
        StairLayout.FitsEveryRowForTests = true;
        StairPlan whole = Lay(StairLayout.MaxExpansions, int.MaxValue);
        _out.WriteLine(Print(whole));
        Assert.False(whole.Reached);
        Assert.False(whole.OutOfBudget, whole.Reason);
        int all = whole.Expansions;
        int again = StairLayout.SearchedAgainForTests;
        for (int budget = 1; budget <= all + 1; budget++)
        {
            (string every, string skipping, _) = Both(() => Lay(budget, int.MaxValue));
            Assert.Equal(every, skipping);
        }
        for (int stall = 0; stall <= all; stall++)
        {
            (string every, string skipping, _) = Both(() => Lay(StairLayout.MaxExpansions, stall));
            Assert.Equal(every, skipping);
        }
        _out.WriteLine($"{all} expansions; searched again {StairLayout.SearchedAgainForTests - again}");
        Assert.True(StairLayout.SearchedAgainForTests > again, "no search was run again");
    }
}
