using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadRide
{
    /// <summary>Ridden stretches the commit path caught and left out (none, unless a route reached it without
    /// <see cref="Own"/>); counted per generation.</summary>
    public static int CaughtAtCommit => m_caught;

    public static int CrossingsRidden => m_crossingsRidden;

    /// <summary>Metres of planned road left out as riding the network, and crossings left to the road that built them.</summary>
    public static float RiddenMetres => m_riddenCentimetres / 100f;
}
