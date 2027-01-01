using System;
using System.Linq;
using Xunit;
using static ProceduralRoads.PlayerRoadClientPlanner;

namespace ProceduralRoads.Tests;

/// <summary>The scouting lines under the game's F2 panel: their words, and the searches' own counts they are read from.</summary>
public sealed class ScoutingStatsTests
{
    private static readonly (int, int) NoThreads = (0, 7);
    private static PlayerRoadSearches Searches(PlayerRoadSearches.Ended? last, params PlayerRoadSearches.Working[] ways) => new(ways, last);

    [Fact]
    public void EachWayAtWorkIsOneLineInPlainWords() => Assert.Equal(string.Join("\n",
        "Scouting a road on 3 of 7 threads",
        "  Without stairs: looking for a way, 204 steps, 1.3 s",
        "  On stairs: laying a staircase, 1 step, 12 s",
        "  From the far end: trying a crossing, 26,579 steps, 1m 05s (to where you aimed before)"),
        ScoutingStats.Text(Searches(null,
            new(SearchLine.NoStairs, PlayerRoadStep.Path, 204, 1.3, false),
            new(SearchLine.OnStairs, PlayerRoadStep.Staircase, 1, 12.2, false),
            new(SearchLine.OtherWay, PlayerRoadStep.Crossing, 26579, 65.4, true)), (3, 7)));

    [Fact]
    public void TheLastSearchSaysWhoseRoadItIsOrWhyThereIsNone()
    {
        Assert.Equal("Last search: a road of 210 m in 3.2 s. Without stairs.",
            ScoutingStats.Text(Searches(new(SearchLine.NoStairs, true, 210.3f, null, 3.21)), NoThreads));
        Assert.Equal("Last search: no road in 37 s. The slope is too steep.",
            ScoutingStats.Text(Searches(new(SearchLine.Full, false, 0f, "The slope is too steep.", 36.7)), NoThreads));
    }

    /// <summary>A way tried again on the finer grid says so, while it works and where it found the road; the player's panel says a closer look
    /// goes on only while one does for where they aim now.</summary>
    [Fact]
    public void ACloserLookIsToldAsOne()
    {
        PlayerRoadSearches now = Searches(new(SearchLine.OtherWay, true, 90f, null, 8d, Closer: true),
            new PlayerRoadSearches.Working(SearchLine.NoStairs, PlayerRoadStep.Path, 204, 1.3, false, Closer: true));
        Assert.Equal("Scouting a road on 1 of 7 threads\n  Without stairs, a closer look: looking for a way, 204 steps, 1.3 s\n"
            + "Last search: a road of 90 m in 8.0 s. From the far end, a closer look.", ScoutingStats.Text(now, (1, 7)));
        Assert.True(now.LooksCloser);
        Assert.False(Searches(null, new PlayerRoadSearches.Working(SearchLine.NoStairs, PlayerRoadStep.Path, 204, 1.3, true, Closer: true),
            new PlayerRoadSearches.Working(SearchLine.Quick, PlayerRoadStep.Path, 3, 0.1, false)).LooksCloser);
        Assert.NotEqual(RoadExtensionMessages.LookingOn(false), RoadExtensionMessages.LookingOn(true));
    }

    [Fact]
    public void NothingSearchedIsNothingSaid() => Assert.Equal("", ScoutingStats.Text(Searches(null), NoThreads));

    [Fact]
    public void EveryWayAndStepHasItsOwnWords()
    {
        string[] names = Enum.GetValues(typeof(SearchLine)).Cast<SearchLine>().Select(ScoutingStats.Name).ToArray();
        Assert.Equal(names.Length, names.Distinct().Count());
        Assert.All(Enum.GetNames(typeof(SearchLine)), name => Assert.DoesNotContain(name, names));
        string[] steps = Enum.GetValues(typeof(PlayerRoadStep)).Cast<PlayerRoadStep>().Select(ScoutingStats.Doing).ToArray();
        Assert.Equal(steps.Length, steps.Distinct().Count());
    }

    [Fact]
    public void AWayTellsWhatItIsDoingAndThenWhatItDidBefore()
    {
        var way = new PlayerRoadSearchReport.Way(SearchLine.Full);
        using (PlayerRoadSearchReport.Way.At(PlayerRoadStep.Crossing)) Assert.Equal(PlayerRoadStep.None, way.Step);
        using (way.Turn())
        {
            Assert.Equal(PlayerRoadStep.Path, way.Step);
            using (PlayerRoadSearchReport.Way.At(PlayerRoadStep.Crossing)) Assert.Equal(PlayerRoadStep.Crossing, way.Step);
            way.Checking(() =>
            {
                Assert.Equal(PlayerRoadStep.Check, way.Step);
                using (PlayerRoadSearchReport.Way.At(PlayerRoadStep.Staircase)) Assert.Equal(PlayerRoadStep.Staircase, way.Step);
                Assert.Equal(PlayerRoadStep.Check, way.Step);
                return true;
            });
            Assert.Equal(PlayerRoadStep.Path, way.Step);
        }
        Assert.Equal(PlayerRoadStep.None, way.Step);
        using (PlayerRoadSearchReport.Way.At(PlayerRoadStep.Crossing)) Assert.Equal(PlayerRoadStep.None, way.Step);
    }
}
