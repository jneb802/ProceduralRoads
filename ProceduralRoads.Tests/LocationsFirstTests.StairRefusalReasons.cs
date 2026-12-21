using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

public partial class LocationsFirstPlateauTests
{
    /// <summary>A staircase refused down onto a custom location below the road's end names that reason, not the biome's
    /// (<see cref="RoadNetworkGenerator.ApproachStairsRefusal"/>); a target it may serve names none.</summary>
    [Fact]
    public void ARefusedStaircaseNamesItsOwnReason()
    {
        PlacedLocation cave = OnAPlateau();
        RoadNetworkGenerator.RestoreReachedLocations(new[] { (cave.Centre, false, true) });
        float own = cave.LandingHeight;
        string? down = RoadNetworkGenerator.ApproachStairsRefusal(cave.Centre, null, TestRecord.Current, own + 50f);
        Assert.Equal(RoadNetworkGenerator.DownOntoCustomLocation, down);
        Assert.NotEqual(RoadNetworkGenerator.OutsideTheMountains, down);
        Assert.Null(RoadNetworkGenerator.ApproachStairsRefusal(cave.Centre, null, TestRecord.Current, own, null));
    }
}
