using System.Reflection;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Hildir's quest locations are never destinations (no setting; like the traders' pool): left for a player, as the game leaves
/// them.
/// </summary>
public class HildirQuestLocationTests
{
    private static bool Call(string name, params object[] args) => (bool)typeof(RoadNetworkGenerator)
        .GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;

    [Theory]
    [InlineData("Hildir_cave")]
    [InlineData("Hildir_crypt")]
    [InlineData("Hildir_plainsfortress")]
    public void HildirQuestLocationsAreNeverDestinations(string location)
    {
        Assert.True(LocationRules.For(location).NeverADestination);
        Assert.True(LocationRules.For(location).KeepsEveryRock);
        Assert.False(Call("IsRoadLocation", location, TestRecord.Current));
        Assert.False(RoadNetworkGenerator.IsRequiredLocation(location, TestRecord.Current));
    }

    [Fact]
    public void HildirsCampIsNotAQuestLocation()
    {
        Assert.False(LocationRules.For("Hildir_camp").NeverADestination);
        Assert.True(LocationRules.For("Hildir_camp").KeepsEveryRock);
        Assert.False(Call("IsRoadLocation", "Hildir_camp", TestRecord.Current));
        // Unique and on the map: still the player's to find.
        Assert.True(PlacedLocations.PlayerDecides("Hildir_camp", true, true, false));
    }

    /// <summary>The hard rule: a location the game leaves for a player to find, whatever makes it so (unique, icon once placed,
    /// icon always, a trader), is never a destination.</summary>
    [Theory]
    [InlineData("Vendor_BlackForest", true, false, false, true)]
    [InlineData("SomeShrine", false, true, false, true)]
    [InlineData("SomeShrine", false, false, true, true)]
    [InlineData("Hildir_cave", false, true, false, true)]
    [InlineData("Crypt2", false, false, false, false)]
    public void ALocationTheGameLeavesForAPlayerIsNeverADestination(string prefab, bool unique, bool iconPlaced, bool iconAlways, bool leftForAPlayer) =>
        Assert.Equal(leftForAPlayer, PlacedLocations.PlayerDecides(prefab, unique, iconPlaced, iconAlways));
}
