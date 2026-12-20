using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// StairLayout.Forward and Right hand out the headings on the hammer's step from a table read once: the same bits as the sine and
/// cosine read afresh, for every step, and every heading off the step (or -0, or wrapped past a turn) still read afresh.
/// </summary>
public sealed class StairHeadingTableTests
{
    private static Vector2 ForwardRead(float h) { float r = h * Mathf.Deg2Rad; return new Vector2(Mathf.Sin(r), Mathf.Cos(r)); }
    private static Vector2 RightRead(float h) { float r = h * Mathf.Deg2Rad; return new Vector2(Mathf.Cos(r), -Mathf.Sin(r)); }

    private static void Same(Vector2 expected, Vector2 actual)
    {
        Assert.Equal(FloatBits.ToInt(expected.x), FloatBits.ToInt(actual.x));
        Assert.Equal(FloatBits.ToInt(expected.y), FloatBits.ToInt(actual.y));
    }

    /// <summary>One snap for every heading (StairLayout.SnapHeading): bridges, viaducts and railings too. It wraps into 0..360,
    /// so a bearing west of north snaps to the step a staircase gets, and a placeable heading is judged the short way round.</summary>
    [Fact]
    public void OneSnapWrapsEveryHeadingOntoTheStep()
    {
        Assert.Equal(180f, StairLayout.SnapHeading(-170f));
        Assert.Equal(337.5f, StairLayout.SnapHeading(-22.4f));
        Assert.Equal(0f, StairLayout.SnapHeading(359.9f));
        Assert.True(BridgeLayout.HeadingIsPlaceable(-157.5f));
        Assert.True(BridgeLayout.HeadingIsPlaceable(-179.99f));
        Assert.True(BridgeLayout.HeadingIsPlaceable(359.99f));
        Assert.False(BridgeLayout.HeadingIsPlaceable(-170f));
        Assert.False(BridgeLayout.HeadingIsPlaceable(10f));
        Assert.Equal(new[] { 180f, 157.5f, 202.5f }, BridgeLayout.NearestPlaceableHeadings(-178f));
    }

    [Fact]
    public void EveryStepIsTheSameBitsAsReadAfresh()
    {
        for (int k = 0; k < 16; k++)
        {
            float h = StairLayout.Wrap(k * StairLayout.HeadingStep);
            Same(ForwardRead(h), StairLayout.Forward(h));
            Same(RightRead(h), StairLayout.Right(h));
        }
    }

    [Theory]
    [InlineData(-0f)]
    [InlineData(-22.5f)]
    [InlineData(360f)]
    [InlineData(382.5f)]
    [InlineData(22.500002f)]
    [InlineData(37.1f)]
    [InlineData(359.99997f)]
    [InlineData(float.NaN)]
    public void OffTheStepIsReadAfresh(float h)
    {
        Same(ForwardRead(h), StairLayout.Forward(h));
        Same(RightRead(h), StairLayout.Right(h));
    }
}
