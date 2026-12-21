using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// One StairChain rule, so a shallow dip is crossed level for road staircases as it is for
/// approaches.
/// </summary>
public sealed class StairChainTests
{
    private static StairPiece Stair(StairKit kit, float x, float y, float yaw) =>
        new() { Kind = StairPieceKind.Stair, Prefab = kit.Stair, Position = new Vector3(x, y, 0f), YawDegrees = yaw };

    /// <summary>Two road staircases of one road through a dip 2 m under both tops (34.5 to 32.5, 8 m across): the first
    /// down into it eastward, the second up out of it.</summary>
    private static (StairPlan below, StairPlan up) ShallowValley(StairKit kit)
    {
        var below = new StairPlan { Kit = kit.Name, Reached = true, Reversed = true };
        below.Pieces.AddRange(new[] { Stair(kit, -3f, 33.5f, 90f), Stair(kit, -1f, 32.5f, 90f) });
        var up = new StairPlan { Kit = kit.Name, Reached = true };
        up.Pieces.AddRange(new[] { Stair(kit, 1f, 32.5f, 270f), Stair(kit, 3f, 33.5f, 270f) });
        return (below, up);
    }

    private static float Dip(float x, float z) => 32.5f + 0.5f * Mathf.Min(Mathf.Abs(x), 4f);

    [Fact]
    public void AShallowDipBetweenTwoRoadStaircasesIsCrossedLevel()
    {
        StairKit kit = StairKit.BlackMarble;
        // The chain's one rule, for approaches and road staircases alike.
        Assert.True(StairChain.CrossesLevel(32.5f, 34.5f, 34.5f));
        Assert.True(StairChain.CrossesLevel(30.5f, 37.5f, 35.5f));
        Assert.False(StairChain.CrossesLevel(29.5f, 37.5f, 35.5f));
        Assert.Equal(StairKit.WalkwayCap, StairChain.ValleyDepth);

        var (below, up) = ShallowValley(kit);
        Assert.True(RoadStairRuns.SpanTheValley(below, up, kit, Dip, 32.5f, StairWidth.TwoStairsMetres, FlatRunJoinTests.Relay(Dip, new Vector2(4f, 0f), kit), (_, _) => true,
            out StairPlan spanned, out Vector2 from, level: true));
        // No stair left down into the dip: floors at the tops' height from one top edge to the other.
        Assert.DoesNotContain(below.Pieces, p => p.Kind == StairPieceKind.Stair);
        Assert.DoesNotContain(spanned.Pieces, p => p.Kind == StairPieceKind.Stair);
        var floors = spanned.Pieces.Where(p => p.Kind == StairPieceKind.Landing).ToList();
        Assert.Equal(4 * StairLayout.Lanes(StairWidth.TwoStairsMetres), floors.Count);   // four rows of floors, two lanes each
        Assert.All(floors, f => Assert.Equal(34.5f, f.Position.y + kit.FloorTop, 2));
        Assert.Equal(-4f, from.x, 2);

        // Control: as a deep valley (the span turning least, then lowest) it stays a rise down, a floor and a rise up.
        var (b2, u2) = ShallowValley(kit);
        Assert.True(RoadStairRuns.SpanTheValley(b2, u2, kit, Dip, 32.5f, StairWidth.TwoStairsMetres, FlatRunJoinTests.Relay(Dip, new Vector2(4f, 0f), kit), (_, _) => true,
            out StairPlan s2, out _, level: false));
        Assert.Contains(b2.Pieces, p => p.Kind == StairPieceKind.Stair);
        Assert.Contains(s2.Pieces, p => p.Kind == StairPieceKind.Stair);
    }

    /// <summary>BENCH-R4 Stop 6: when a shallow dip is crossed level at the top of a short pit-exit flight (so all stairs
    /// of the second flight are eliminated by the span), SpanTheValley does not reject the span for turning more than
    /// ValleySpanTurn off the discarded pit-exit flight's heading.</summary>
    [Fact]
    public void AShallowLevelSpanAtTheSecondFlightsTopIgnoresItsDiscardedPitExitHeading()
    {
        StairKit kit = StairKit.BlackMarble;
        // First flight descends east (yaw 90) from 42.5 down to 38.5; second flight climbed north (yaw 180, climbing +z = 0 deg,
        // 90 deg off the east-bound span) out of the 2 m dip from 38.5 to 40.5.
        var below = new StairPlan { Kit = kit.Name, Reached = true, Reversed = true };
        below.Pieces.AddRange(new[]
        {
            Stair(kit, -7f, 41.5f, 90f),
            Stair(kit, -5f, 40.5f, 90f),
            Stair(kit, -3f, 39.5f, 90f),
            Stair(kit, -1f, 38.5f, 90f),
        });
        var up = new StairPlan { Kit = kit.Name, Reached = true };
        up.Pieces.AddRange(new[]
        {
            new StairPiece { Kind = StairPieceKind.Stair, Prefab = kit.Stair, Position = new Vector3(4f, 38.5f, -3f), YawDegrees = 180f },
            new StairPiece { Kind = StairPieceKind.Stair, Prefab = kit.Stair, Position = new Vector3(4f, 39.5f, -1f), YawDegrees = 180f },
        });
        // Dip between x = -4 and x = +4 at y = 38.5, rising to 40.5 at x >= 4 and climbing west of x = -4.
        float Ground(float x, float z) => x < -4f ? 40.5f + (-4f - x) * 0.5f : x >= 4f ? 40.5f : 38.5f;
        Assert.True(RoadStairRuns.SpanTheValley(below, up, kit, Ground, 38.5f, StairWidth.TwoStairsMetres,
            FlatRunJoinTests.Relay(Ground, new Vector2(4f, 0f), kit), (_, _) => true, out StairPlan spanned, out Vector2 from, level: true));
        Assert.DoesNotContain(below.Pieces, p => p.Kind == StairPieceKind.Stair && p.Position.y < 40.4f);
        Assert.DoesNotContain(spanned.Pieces, p => p.Kind == StairPieceKind.Stair);
        Assert.Equal(-4f, from.x, 1);
    }
}
