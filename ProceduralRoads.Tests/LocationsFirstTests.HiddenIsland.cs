using System;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// An island hidden while it builds (CrossIslandReads.Hide) reads the locations prepared for every island as any island does,
/// but what it changes of them stays its own until its show: a landing it makes (PlacedLocations.Landed) and the doors it builds
/// (RoadNetworkGenerator.DoorsOf) are its worker's alone, joined at the show (PlacedLocations.FoldStaged,
/// RoadNetworkGenerator.FoldStagedDoors) or gone with it (RoadNetworkGenerator.ForgetStagedIsland). The ready locations are one
/// concurrent map, made whole before each is added, so any thread reads them.
/// </summary>
public partial class LocationsFirstTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHiddenIslandsLandingAndDoorsAreItsOwnUntilItsShow(bool shown)
    {
        const int hidden = 3;
        PlacedLocation cave = Cave();
        PlacedLocations.Ready(cave);
        Vector2 open = new(80f, 0f);
        T OnWorker<T>(Func<T> read) { CrossIslandReads.Current = hidden; try { return read(); } finally { CrossIslandReads.Current = 0; } }
        try
        {
            CrossIslandReads.Hide(hidden);
            var (doors, landed, ready) = OnWorker(() =>
            {
                PlacedLocations.MarkLanded(cave.Centre);
                return (RoadNetworkGenerator.DoorsOf(open, 10f, 4f, TestRecord.Current), PlacedLocations.Landed(cave.Centre),
                    PlacedLocations.TryGetReady(cave.Centre, out _));
            });
            Assert.True(landed);
            Assert.True(ready);
            Assert.NotEmpty(doors);
            Assert.True(OnWorker(() => ReferenceEquals(doors, RoadNetworkGenerator.DoorsOf(open, 10f, 4f, TestRecord.Current))));
            // Off a worker, and on another island's, the prepared location is there and the landing is not.
            Assert.True(PlacedLocations.TryGetReady(cave.Centre, out _));
            Assert.False(PlacedLocations.Landed(cave.Centre));
            CrossIslandReads.Current = hidden + 1;
            try { Assert.False(PlacedLocations.Landed(cave.Centre)); } finally { CrossIslandReads.Current = 0; }

            if (shown)
            {
                CrossIslandReads.Show(hidden);
                PlacedLocations.FoldStaged(hidden);
                RoadNetworkGenerator.FoldStagedDoors(hidden);
                Assert.True(PlacedLocations.Landed(cave.Centre));
                Assert.Same(doors, RoadNetworkGenerator.DoorsOf(open, 10f, 4f, TestRecord.Current));
            }
            else
            {
                RoadNetworkGenerator.ForgetStagedIsland(hidden, _ => false);
                CrossIslandReads.Discard(hidden);
                Assert.False(PlacedLocations.Landed(cave.Centre));
                Assert.False(OnWorker(() => PlacedLocations.Landed(cave.Centre)));
                Assert.NotSame(doors, RoadNetworkGenerator.DoorsOf(open, 10f, 4f, TestRecord.Current));
            }
            Assert.True(PlacedLocations.TryGetReady(cave.Centre, out _));
        }
        finally { CrossIslandReads.Current = 0; CrossIslandReads.EndStaging(); }
    }

    /// <summary>A staged queue's run prepared again during play (RoadNetworkGenerator.BeginStagedResume) makes the locations
    /// ready again in place (PlacedLocations.PrepareSteps whilePlaying): one made ready before stays readable from its first step
    /// on, never cleared and missing for frames, as a world's own preparation, under its hold, clears them first.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocationsMadeReadyAgainDuringPlayStayReadableWhileTheStepsRun(bool whilePlaying)
    {
        PlacedLocation cave = Cave();
        PlacedLocations.Ready(cave);
        using var steps = PlacedLocations.PrepareSteps((x, z) => _world.GetHeight(x, z), new RoadPreparation(_ => Enumerable.Empty<bool>()),
            _world, TestRecord.Current, whilePlaying: whilePlaying).GetEnumerator();
        steps.MoveNext();
        Assert.Equal(whilePlaying, PlacedLocations.TryGetReady(cave.Centre, out _));
    }
}
