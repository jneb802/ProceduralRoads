using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadSpatialGrid
{
    /// <summary>How many roads are recorded as laid (<see cref="RecordLaid"/>): read by the offline gate (its routes and ridge
    /// judge, by reflection), never by the mod.</summary>
    internal static int LaidCount
    {
        get { CrossIslandReads.View view = CrossIslandReads.Capture(); lock (m_recordGate) return SeenLaid(view).Count; }
    }

    /// <summary>Laid road <paramref name="road"/> of those this thread sees: its label and its pieces' points in travel order
    /// (the offline gate's routes).</summary>
    internal static (string? label, IReadOnlyList<Vector2[]> pieces) LaidRoadAt(int road)
    {
        CrossIslandReads.View view = CrossIslandReads.Capture();
        lock (m_recordGate)
        {
            int r = SeenLaid(view)[road];
            return (s_laid[r].Label, s_laid[r].Pieces);
        }
    }

    /// <summary>Road ends held at a location's ground stored with a level landing this generation (<see cref="LocationEnds"/>).</summary>
    public static int LocationLandingsStored => s_locationLandingsStored;

    static partial void CountSlopeSway(IList<Vector2> swayed, IList<Vector2> plain, System.Func<Vector2, float> ground)
    {
        if (plain.Count < 2 || swayed.Count < 3) return;
        var metres = new float[3];
        for (int i = 1; i < swayed.Count - 1; i++)
        {
            float run = Vector2.Distance(swayed[i - 1], swayed[i + 1]);
            if (run < 1f) continue;
            float grade = FloatBits.Abs(ground(swayed[i + 1]) - ground(swayed[i - 1])) / run;
            if (grade <= RoadWiggle.Flat) continue;
            float best = float.MaxValue;
            for (int j = 1; j < plain.Count; j++)
            {
                Vector2 a = plain[j - 1], ab = plain[j] - a;
                float l2 = ab.sqrMagnitude;
                float t = l2 > 0f ? Mathf.Clamp01(Vector2.Dot(swayed[i] - a, ab) / l2) : 0f;
                best = Mathf.Min(best, Vector2.Distance(swayed[i], a + ab * t));
            }
            if (best <= 1f) continue;
            metres[grade < 0.20f ? 0 : grade < 0.28f ? 1 : 2] += run * 0.5f;
        }
        if (metres[0] + metres[1] + metres[2] <= 0f) return;
        DevBuild.Count(ref SlopeSwayPlans);
        for (int b = 0; b < 3; b++) DevBuild.Count(ref SlopeSwayMillimetres[b], (long)(metres[b] * 1000f));
    }
}
