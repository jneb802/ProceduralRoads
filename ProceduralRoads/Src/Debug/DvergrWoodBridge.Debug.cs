using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class DvergrWoodBridge
{
    /// <summary>One line for road_bridge_repairs and road_crossings.</summary>
    public static string Describe(RoadCrossing crossing, WorldGenerator world) =>
        System.FormattableString.Invariant(
            $"{(IsSpanFord(crossing) ? "ford span, " : "")}deck {BridgeLayout.WoodDeckHeight(crossing, world):F1} m, {BentAlongs(BridgeLayout.BuiltLength(crossing.Width)).Length} bents over {BridgeLayout.BuiltLength(crossing.Width):F0} m{(BridgeLayout.IsFreeSpan(crossing, world) ? ", free span" : "")}");
}
