using System.Threading;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>A player's road search and the islands built in the background share one budget of threads (RoadParallel).</summary>
[Collection("RoadStatics")]
public sealed class PlayerSearchShareTests
{
    [Theory]
    [InlineData(14, 0, 5, 5)] // a big machine: every way at once
    [InlineData(4, 0, 5, 4)]
    [InlineData(2, 0, 5, 2)]
    [InlineData(1, 0, 5, 2)] // one on stairs and one with none, always
    [InlineData(8, 5, 5, 3)] // beside a search left to end by itself
    [InlineData(4, 4, 2, 2)]
    public void AsManyWaysAreSearchedAtOnceAsTheMachineHasToSpare(int workers, int taken, int ways, int atOnce) =>
        Assert.Equal(atOnce, RoadParallel.WaysOf(workers, taken, ways));

    [Fact]
    public void NoFurtherIslandStartsOnThreadsAPlayersSearchHas()
    {
        var budget = new RoadParallel.BackgroundBudget(2, 14, 7);
        Assert.True(budget.TakesAnotherIsland(2));
        Assert.False(budget.TakesAnotherIsland(2, taken: 3));
        Assert.True(budget.TakesAnotherIsland(0, taken: 7)); // never none at all
    }

    [Fact]
    public async System.Threading.Tasks.Task ASearchCountsWhileItRunsAndNoLonger()
    {
        using var gate = new ManualResetEventSlim();
        System.Threading.Tasks.Task<int> work = RoadParallel.BehindTheGame(() => { gate.Wait(); return 3; }, CancellationToken.None);
        Assert.True(RoadParallel.PlayerWaits);
        gate.Set();
        Assert.Equal(3, await work);
        Assert.False(RoadParallel.PlayerWaits);
    }
}
