using Xunit;

namespace ProceduralRoads.Tests;

public class RequiredLocationsTests
{
    [Fact]
    public void ARequiredIconedPortIsARequiredDestination()
    {
        var rules = RoadRules.Default with { RequiredLocations = LocationNames.Parse("MWL_Port1") };
        Assert.True(PlacedLocations.PlayerDecides("MWL_Port1", false, true, false, RoadRules.Default));
        Assert.True(RoadNetworkGenerator.IsCustomLocation("MWL_Port1", rules));
        Assert.False(PlacedLocations.PlayerDecides("MWL_Port1", false, true, false, rules));
        Assert.True(RoadNetworkGenerator.IsRequiredLocation("MWL_Port1", rules));
        Assert.False(RoadNetworkGenerator.IsRequiredLocation("MWL_Port2", rules));
    }

    [Fact]
    public void AUniquePlaceStaysThePlayersWhenRequired()
    {
        var rules = RoadRules.Default with { RequiredLocations = LocationNames.Parse("Vendor_Test") };
        Assert.True(PlacedLocations.PlayerDecides("Vendor_Test", true, false, false, rules));
    }

    [Fact]
    public void ABossIsRequiredButIsNoReasonToAddAnIsland()
    {
        Assert.True(RoadNetworkGenerator.IsRequiredLocation("Eikthyrnir", RoadRules.Default));
        Assert.False(RoadRules.Default.RequiredLocations.Contains("Eikthyrnir"));
    }
}
