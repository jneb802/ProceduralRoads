using UnityEngine;

namespace ProceduralRoads;

/// <summary>The rock pass's and the carve's box queries (RoadRockProbe, RoadRockCarve), one per road point and strip, answered in
/// one buffer they share. Main thread.</summary>
internal static class RockOverlap
{
    private const int FirstSize = 256;
    private static Collider[] s_found = new Collider[FirstSize];
    private static int s_highWater;

    /// <summary>The colliders in a box on <paramref name="layers"/>, triggers left out: how many, the first of
    /// <paramref name="found"/>, which the next query overwrites.</summary>
    internal static int Box(Vector3 centre, Vector3 half, Quaternion turn, int layers, out Collider[] found)
    {
        int count = Physics.OverlapBoxNonAlloc(centre, half, s_found, turn, layers, QueryTriggerInteraction.Ignore);
        // A full buffer may have dropped some: ask again with more room.
        while (count == s_found.Length)
        {
            s_found = new Collider[2 * s_found.Length];
            s_highWater = 0;
            count = Physics.OverlapBoxNonAlloc(centre, half, s_found, turn, layers, QueryTriggerInteraction.Ignore);
        }
        if (count > s_highWater) s_highWater = count;
        found = s_found;
        return count;
    }

    /// <summary>Drops retained <see cref="Collider"/> references between passes and shrinks back after a spike.</summary>
    internal static void ClearRefs()
    {
        if (s_found.Length > FirstSize * 4)
        {
            s_found = new Collider[FirstSize];
            s_highWater = 0;
            return;
        }
        if (s_highWater > 0)
        {
            System.Array.Clear(s_found, 0, s_highWater);
            s_highWater = 0;
        }
    }

    /// <summary>The world unloads: its colliders are let go of.</summary>
    internal static void Release() { s_found = new Collider[FirstSize]; s_highWater = 0; }
}
