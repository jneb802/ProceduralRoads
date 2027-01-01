using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A staircase's two road ends, its foot and its top, priced by one function off the road's travel
/// (StairLayout.OffRoadPrice: StairLayout.FootOffRoadWeight a heading step), and the count-only reading of the top's last flight
/// (StairLayout.TopLastFlightCount: a mirror of the foot's first-flight rule, StairLayout.FirstFlightStairs, logged, deciding
/// nothing).
/// </summary>
public sealed class StairRoadEndPriceTests
{
    /// <summary>One price for a foot and a top: the weight a heading step off the road's travel, either way round and across
    /// north; nothing where no travel is given.</summary>
    [Fact]
    public void AFootAndATopArePricedOffTheRoadByOneFunction()
    {
        Assert.Equal(0f, StairLayout.OffRoadPrice(90f, null));
        Assert.Equal(0f, StairLayout.OffRoadPrice(90f, 90f));
        Assert.Equal(2f * StairLayout.FootOffRoadWeight, StairLayout.OffRoadPrice(45f, 0f));
        Assert.Equal(2f * StairLayout.FootOffRoadWeight, StairLayout.OffRoadPrice(315f, 0f));
        Assert.Equal(8f * StairLayout.FootOffRoadWeight, StairLayout.OffRoadPrice(180f, 0f));
        Assert.Equal(StairLayout.FootOffRoadWeight, StairLayout.OffRoadPrice(10f, 337.5f));
    }

    /// <summary>A 4 m staircase of stair rows (two lanes each) climbing north, one a rise above the other; from row <paramref name="turn"/> on they
    /// climb south (a switchback).</summary>
    private static StairRun Run(int rows, int turn)
    {
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, 10f), Width = StairWidth.TwoStairsMetres };
        for (int i = 0; i < rows; i++)
        {
            float heading = i < turn ? 0f : 180f;
            foreach (float lane in new[] { -1f, 1f }) run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "stone_stair", Position = new Vector3(lane, i, i < turn ? 2f * i : 2f * (2 * turn - i)), YawDegrees = StairLayout.Wrap(heading + 180f) });
        }
        return run;
    }

    /// <summary>Counted: a staircase turning back fewer than StairLayout.FirstFlightStairs stair rows under its top; not counted: one
    /// turning back further down, or none. The foot is read the same way.</summary>
    [Fact]
    public void TheTopsLastFlightIsCountedOnly()
    {
        int rows = 12;
        string Summary(params StairRun[] runs) => StairLayout.TopLastFlightCount(runs).First();
        Assert.StartsWith("[STAIRS] last flight (count only): 1 of 1 staircases turn back within 5 stair rows of their top; by the same reading 0 within 5 of their foot",
            Summary(Run(rows, rows - 2)));
        Assert.StartsWith("[STAIRS] last flight (count only): 0 of 2 staircases turn back within 5 stair rows of their top; by the same reading 0 within 5 of their foot",
            Summary(Run(rows, 6), Run(rows, rows)));
        Assert.StartsWith("[STAIRS] last flight (count only): 0 of 1 staircases turn back within 5 stair rows of their top; by the same reading 1 within 5 of their foot",
            Summary(Run(rows, 2)));
    }
}
