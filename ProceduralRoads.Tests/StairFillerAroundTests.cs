using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// StairFiller.Around hands the search the one shared answer for a wedge: asked again for the same wedge on a thread (the
/// last answer kept there), for another wedge between, or for -0 against 0 (one key to the dictionary), the same pieces.
/// </summary>
public sealed class StairFillerAroundTests
{
    [Fact]
    public void TheSameWedgeIsTheSameAnswerHoweverItIsAskedAgain()
    {
        FillerPiece[] first = StairFiller.Around(45f, 2, StairWidth.TwoStairs.Metres, false, StairKit.Stone.Fillers);
        Assert.Same(first, StairFiller.Around(45f, 2, StairWidth.TwoStairs.Metres, false, StairKit.Stone.Fillers));
        FillerPiece[] other = StairFiller.Around(90f, -1, StairWidth.TwoStairs.Metres, true, StairKit.Stone.Fillers);
        Assert.NotSame(first, other);
        Assert.Same(first, StairFiller.Around(45f, 2, StairWidth.TwoStairs.Metres, false, StairKit.Stone.Fillers));
        Assert.Same(other, StairFiller.Around(90f, -1, StairWidth.TwoStairs.Metres, true, StairKit.Stone.Fillers));
        FillerPiece[] zero = StairFiller.Around(0f, 1, StairWidth.TwoStairs.Metres, false, StairKit.Stone.Fillers);
        Assert.Same(zero, StairFiller.Around(-0f, 1, StairWidth.TwoStairs.Metres, false, StairKit.Stone.Fillers));
        Assert.Same(first, StairFiller.Around(45f, 2, StairWidth.TwoStairs.Metres, false, null));
    }
}
