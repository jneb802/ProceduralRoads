using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadPitches
{
    /// <summary>Climbs too steep for their rests: the edges between the rests, at the cap, cannot make the climb's height.
    /// A rest is never dropped for height; such a climb refuses its road (<see cref="Landing.TooSteepForRests"/>). Trials count too.</summary>
    public static int ClimbsTooSteepForRests => s_climbsTooSteepForRests;

    /// <summary>Climbs given a last-resort pitch as they were planned (trials and refused roads too).</summary>
    public static int PitchClimbs => s_pitchClimbs;

    /// <summary>Every pitch the world stores (count, metres, longest), for the generation summary.</summary>
    internal static (int count, float metres, float longest) Stored()
    {
        CrossIslandReads.View view = CrossIslandReads.Capture();
        lock (s_stored)
        {
            float metres = 0f, longest = 0f;
            int count = 0;
            foreach (var (island, p, _) in s_stored)
                if (view.SeesAll || view.Sees(island)) { count++; metres += p.Length; longest = Mathf.Max(longest, p.Length); }
            return (count, metres, longest);
        }
    }
}
