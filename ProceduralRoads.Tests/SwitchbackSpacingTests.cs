using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The flight between two switchbacks (StairLayout.MinFlightBetweenSwitchbacks), held by the 4 m search's 180. Up and
/// down alike.</summary>
public sealed class SwitchbackSpacingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A180FewerThanAFlightAfterTheLastSwitchbackIsNotOffered(bool down)
    {
        Assert.Equal(3, StairLayout.MinFlightBetweenSwitchbacks);
        Assert.True(StairLayout.TooSoonAfterASwitchbackForTests("sssspss", 4f, down));
        Assert.True(StairLayout.TooSoonAfterASwitchbackForTests("sssspsfs", 4f, down));
        Assert.False(StairLayout.TooSoonAfterASwitchbackForTests("sssspsss", 4f, down));
        Assert.False(StairLayout.TooSoonAfterASwitchbackForTests("sssspssfs", 4f, down));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BeforeTheFirstSwitchbackTheFootsRuleHoldsNotThisOne(bool down) =>
        Assert.False(StairLayout.TooSoonAfterASwitchbackForTests("s", 4f, down));
}
