using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The starts a way onto a placed Location's landing is tried from along its road (RoadNetworkGenerator.EntryStarts): the cut-backs,
/// then where the road enters the landing's reach (RoadNetworkGenerator.ReachEntryBack, RoadNetworkGenerator.PlacedLocationReach)
/// where that lies further back than the last cut-back.
/// </summary>
public class ReachEntryStartTests
{
    /// <summary>A straight stretch along x, its points a metre apart, from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static RoadSpatialGrid.PlannedPath Stretch(float from, float to)
    {
        int n = Mathf.RoundToInt(Mathf.Abs(to - from)) + 1;
        float step = (to - from) / (n - 1);
        var points = Enumerable.Range(0, n).Select(i => new Vector2(from + step * i, 0f)).ToList();
        return new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => 0f), points.ConvertAll(_ => default(RoadPointDebugInfo)),
            RoadConstants.RoadWidth, 0f, false);
    }

    [Fact]
    public void ARoadThatEntersTheReachFarBackIsTriedFromThereAfterItsCutBacks()
    {
        // The road ends 20 m from the landing at the origin, coming in along x from 150 m out: it enters the reach at the reach.
        RoadSpatialGrid.PlannedPath piece = Stretch(150f, 20f);
        float back = RoadNetworkGenerator.ReachEntryBack(piece, false, new Vector2(0f, 0f));
        Assert.Equal(RoadNetworkGenerator.PlacedLocationReach - 20f, back, 3);

        float[] starts = RoadNetworkGenerator.EntryStarts(false, new List<RoadSpatialGrid.PlannedPath> { piece }, new Vector2(0f, 0f));
        Assert.Equal(RoadNetworkGenerator.EntryCutBacks.Append(back), starts);
    }

    [Fact]
    public void ARoadAtItsStartIsWalkedFromItsStart()
    {
        RoadSpatialGrid.PlannedPath piece = Stretch(20f, 150f);
        Assert.Equal(RoadNetworkGenerator.PlacedLocationReach - 20f, RoadNetworkGenerator.ReachEntryBack(piece, true, new Vector2(0f, 0f)), 3);
    }

    [Fact]
    public void AReachEntryNoFurtherBackThanTheLastCutBackAddsNoStart()
    {
        // Ending 50 m out, the road enters the reach 14 m back: within the cut-backs.
        RoadSpatialGrid.PlannedPath piece = Stretch(150f, 50f);
        float[] starts = RoadNetworkGenerator.EntryStarts(false, new List<RoadSpatialGrid.PlannedPath> { piece }, new Vector2(0f, 0f));
        Assert.Equal(RoadNetworkGenerator.EntryCutBacks, starts);
    }
}
