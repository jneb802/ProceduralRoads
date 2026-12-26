using System.Collections.Generic;
using Xunit;

namespace ProceduralRoads.Tests;

public class LoadingScreenPaceTests
{
    [Theory]
    [InlineData(1, -1, 30)]
    [InlineData(0, -1, 30)]
    [InlineData(0, 144, 30)]
    [InlineData(0, 20, 20)]
    public void TheScreenIsHeldWhileIslandsAreBuiltBehindItAndTheGamesOwnSettingComesBack(int vsync, int rate, int held)
    {
        var now = (vsync, rate);
        var set = new List<(int, int)>();
        var pace = new LoadingScreenPace(() => now, (v, r) => { now = (v, r); set.Add(now); });

        pace.Frame(building: false);
        Assert.Empty(set);
        pace.Frame(building: true);
        pace.Frame(building: true);
        Assert.True(pace.Held);
        Assert.Equal((0, held), now);
        pace.Frame(building: false);
        pace.Frame(building: false);
        Assert.False(pace.Held);
        Assert.Equal((vsync, rate), now);
        Assert.Equal(2, set.Count);
    }
}
