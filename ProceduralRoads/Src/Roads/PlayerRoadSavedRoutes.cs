using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The working route up to each stake placed (<see cref="PlayerRoadClientPlanner.AddMark"/>), as it was planned: a stake keeps the
/// road shown when it was placed, and the search goes on from its end. One a stake, in order; null for a start stake standing on
/// a road, which has no route yet. Main thread; a plan is handed its route and never changes it.
/// </summary>
internal static class PlayerRoadSavedRoutes
{
    private static readonly List<List<Vector2>?> s_routes = new();

    /// <summary>A stake was placed at the end of <paramref name="route"/> (null: on a road, no route yet).</summary>
    internal static void Add(IReadOnlyList<Vector2>? route) => s_routes.Add(route == null ? null : new List<Vector2>(route));

    /// <summary>The last stake was taken back.</summary>
    internal static void RemoveLast()
    {
        if (s_routes.Count > 0) s_routes.RemoveAt(s_routes.Count - 1);
    }

    /// <summary>The route through all <paramref name="stakes"/> stakes was planned again.</summary>
    internal static void Replace(int stakes, IReadOnlyList<Vector2> route)
    {
        if (stakes > 0 && stakes == s_routes.Count) s_routes[stakes - 1] = new List<Vector2>(route);
    }

    /// <summary>The route through all <paramref name="stakes"/> stakes; null where none is saved.</summary>
    internal static List<Vector2>? Through(int stakes) => stakes > 0 && stakes == s_routes.Count ? s_routes[stakes - 1] : null;

    internal static void Clear() => s_routes.Clear();
}
