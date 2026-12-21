using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The walk judge's verdict on each road generation asks its final check of (RoadNetworkGenerator.RefusedFirst, which then lets
/// the real check run), read as that check reads it and no more: its staircases' start pads as its commit would lay them
/// (RoadNetworkGenerator.AtEnds) and the step between them and its stretches (RoadNetworkGenerator.WalkStep), so a test can show
/// the step a refused road stood on: the pad's height, the road's height beside it and how far apart. It asks nothing else of the
/// road: the whole final check asked a second time changed what generation searched next.
/// </summary>
internal static class PadStepWatch
{
    /// <summary>A step the walk judge found between a start pad (its point <see cref="At"/>) and the road beside it.</summary>
    internal readonly record struct PadStep(Vector2 At, float Pad, float Road, float Apart);

    /// <summary>Every step the walk judge finds on a start pad while <paramref name="run"/> runs.</summary>
    internal static List<PadStep> During(Action run)
    {
        var seen = new List<PadStep>();
        Func<RoadNetworkGenerator.PlannedRoad, RoadNetworkGenerator.Refusal?>? before = RoadNetworkGenerator.RefusedFirst;
        RoadNetworkGenerator.RefusedFirst = road =>
        {
            // Its own staircases (RoadNetworkGenerator.OwnStairs) and the stretches the judge walks (RoadRefusal: its pieces, its
            // carried ends and its ways onto landings, in travel order).
            var own = road.Stairs.Where(st => !st.Existing).ToList();
            foreach (var entry in road.Entries) if (entry.stairs != null) own.Add(entry.stairs);
            if (own.Count == 0) return null;
            var extras = new List<RoadSpatialGrid.PlannedPath>(road.Carried);
            foreach (var entry in road.Entries) if (entry.road != null) extras.Add(entry.road);
            List<RoadSpatialGrid.PlannedPath> pads = RoadNetworkGenerator.AtEnds(road.Plans, road.Crossings, own, road.Landing, whole: true, TestRecord.Current).Pads;
            List<RoadSpatialGrid.PlannedPath> walked = RoadNetworkGenerator.InTravelOrder(road.Plans, extras);
            if (RoadNetworkGenerator.WalkStep(walked, out Vector2 at, pads) == null) return null;
            // The pad's point the judge names, and the road's point beside it the walk rule fails it against.
            foreach (RoadSpatialGrid.PlannedPath pad in pads)
                for (int i = 0; i < Mathf.Min(pad.Points.Count, pad.Heights.Count); i++)
                {
                    if (pad.Points[i] != at) continue;
                    foreach (RoadSpatialGrid.PlannedPath piece in walked)
                        for (int k = 0; k < Mathf.Min(piece.Points.Count, piece.Heights.Count); k++)
                        {
                            float apart = Vector2.Distance(pad.Points[i], piece.Points[k]);
                            float rise = Mathf.Abs(pad.Heights[i] - piece.Heights[k]);
                            if (apart <= RoadNetworkGenerator.WalkStepReach && !RoadNetworkGenerator.PiecesMeet(rise, apart))
                            {
                                lock (seen) seen.Add(new PadStep(at, pad.Heights[i], piece.Heights[k], apart));
                                return null;
                            }
                        }
                }
            return null;
        };
        try { run(); }
        finally { RoadNetworkGenerator.RefusedFirst = before; }
        return seen;
    }

    /// <summary>That <paramref name="steps"/> hold a start pad standing more than the walk rule allows off the road beside it
    /// (RoadNetworkGenerator.PiecesMeet: neither within the cap over the gap nor within a step).</summary>
    internal static void AssertAPadStep(List<PadStep> steps) =>
        Assert.Contains(steps, s => s.Apart <= RoadNetworkGenerator.WalkStepReach && !RoadNetworkGenerator.PiecesMeet(Mathf.Abs(s.Pad - s.Road), s.Apart));
}
