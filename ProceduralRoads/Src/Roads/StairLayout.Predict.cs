using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class StairLayout
{
    // A shaped search (Resolve) prices a buried row's digging at its
    // least (the burial's share of ShapePrice, no face) when the row is made, and reads its face and its turn's wedge (ShapedFace,
    // WedgeBuried, WedgeFace: the same checks, unchanged) only when it comes off the queue, where a row they refuse is dropped and
    // one they price is queued again at its full price. The price only rises, so the pieces come off in the order the eager
    // search takes them and the layout is the same; most rows made are never taken off.

    /// <summary>The digging <paramref name="n"/>'s row and wedge were priced at their least for, read now: false if
    /// the shaping owner refuses it, else its cost and score raised by the rest of the price.</summary>
    private static bool Resolve(Node n, Route route, Func<float, float, float> ground, float width)
    {
        Node from = n.Parent!;
        float rise = n.Height - from.Height, rowPrice = 0f, wedgePrice = 0f;
        if ((n.Pending & 1) != 0)
        {
            float face = ShapedFace(n.Start, Forward(n.Heading), Right(n.Heading), width, from.Height, rise, ground, n.Buried, route.ShapedLimit);
            if (face < 0f) return false;
            rowPrice = ShapePrice(n.Buried, face);
        }
        if ((n.Pending & 2) != 0)
        {
            FillerPiece[] around = StairFiller.Around(n.WedgeFrom, n.WedgeSteps, width, n.WedgeOffFloor, route.Kit.Fillers);
            float ignore = route.MaxBuried + CutBelowSurface <= route.ShapedLimit ? route.MaxBuried : 0f;
            float wedgeCut = WedgeBuried(n.Pivot, from.Height, around, ground, route.ShapedLimit, ignore);
            if (wedgeCut + CutBelowSurface > route.ShapedLimit) return false;
            if (wedgeCut > route.MaxBuried)
            {
                float wedgeFace = WedgeFace(n.Pivot, from.Height, around, ground, route.ShapedLimit);
                if (wedgeFace < 0f) return false;
                wedgePrice = ShapePrice(wedgeCut, wedgeFace);
                n.WedgeShaped = true;
            }
        }
        n.Pending = 0;
        n.Cost = n.CostBase + (rowPrice + wedgePrice) * HugShapeShare(n.Start);
        n.Score = n.Cost + RowHeuristic() * Remaining(n, route);
        return true;
    }

    /// <summary>The heuristic's weight on a row's score (Expand's; a relaxed search, at any width, takes RetryHeuristic).</summary>
    private static float RowHeuristic() =>
        StairLayout.Relaxing ? RetryHeuristic : HeuristicWeight;
}
