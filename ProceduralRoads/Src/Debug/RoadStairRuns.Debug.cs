using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadStairRuns
{
    /// <summary>The counts of <see cref="RoadFeetAcross"/> and the rest, and of <see cref="RingEnds"/>, for the generation's
    /// summary.</summary>
    internal static string AcrossCounts() => FormattableString.Invariant(
        $"road staircases {RoadFeetAcross} at the foot ({MergedFeetAcross} merged), {RoadTopsAcross} at the top; approach starts {ApproachStartsAcross} ({ApproachLayoutsAcross} layouts); location checks {LocationChecksAcross}; ends laid off their road by 22.5 degree step 0..8: {string.Join("/", RingEnds)} ({RingEndsThrough} on a through road)");

    /// <summary>The roads log: layouts this generation handed out again among other bodies, the same where
    /// their searches read them (road staircases, laid on from a row, approach legs). Measuring only.</summary>
    internal static (int plans, int rows, int locations) FoundAmongBodies => s_plans.FoundAmongBodies;
}
