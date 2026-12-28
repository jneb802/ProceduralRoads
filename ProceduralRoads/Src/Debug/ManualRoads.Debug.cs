using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

public static partial class ManualRoads
{
    /// <summary>An append to the network (<paramref name="append"/>: RoadNetworkGenerator.AppendManualRoad) made with the guard held
    /// (<see cref="Busy"/>), and the network published to the clients once it ends, whether it was laid or refused. Asks
    /// <see cref="Admits"/> first. What a command that appends outside a manual road's plan (the stair gallery) calls.</summary>
    internal static List<Vector2s> AppendHeld(Func<List<Vector2s>> append)
    {
        Admit();
        // An append outside a manual road's plan (the stair gallery) has no island or reach to ask: none while a staged queue holds.
        if (StagedIslands.Refusal is string queued) throw new InvalidOperationException(queued);
        return Held(append);
    }
}
