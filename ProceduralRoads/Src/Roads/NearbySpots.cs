using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Where to look for a road near a spot that none goes to: a few places about it, near ones first, each a quick search. The first few a road
/// goes to are marked with a green light.</summary>
internal static class NearbySpots
{
    /// <summary>How far from the spot, each in turn: the farther only where no road goes to a nearer one.</summary>
    internal static readonly float[] Away = { 6f, 12f };
    private const int About = 8;
    /// <summary>The most marked: enough to choose from, and no search beyond them.</summary>
    internal const int Most = 3;
    /// <summary>How long the player's aim rests at the spot before any is looked for.</summary>
    internal const float AfterSeconds = 2f;
    /// <summary>They stay marked while the player aims within this of the spot, to go to one.</summary>
    internal const float KeptWithin = 24f;
    /// <summary>A beam nearer the player than this would fill their view.</summary>
    internal const float ShownFrom = 3f;

    /// <summary>The places <paramref name="away"/> metres about <paramref name="spot"/>, those nearest <paramref name="viewer"/> first.</summary>
    internal static List<Vector2> Around(Vector2 spot, float away, Vector2 viewer)
    {
        var places = new List<Vector2>(About);
        for (int i = 0; i < About; i++)
        {
            float turn = i * 2f * Mathf.PI / About;
            places.Add(spot + new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)) * away);
        }
        places.Sort((a, b) => (a - viewer).sqrMagnitude.CompareTo((b - viewer).sqrMagnitude));
        return places;
    }

    /// <summary>Whether another place near by may do where a road was refused so: the ground, or a road, bars this one.</summary>
    internal static bool MayHelp(RoadExtensionRefusalCode refused) =>
        refused is RoadExtensionRefusalCode.TooSteep or RoadExtensionRefusalCode.EarthworkTooDeep or RoadExtensionRefusalCode.AnotherRoadInTheWay;
}
