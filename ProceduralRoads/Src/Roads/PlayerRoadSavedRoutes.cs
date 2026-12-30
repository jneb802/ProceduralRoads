using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>A road found by a search, as its points and the steps between them it climbs on stairs.</summary>
internal sealed class PlayerRoadRoute
{
    internal readonly List<Vector2> Points;
    internal readonly List<(Vector2 from, Vector2 to)> Stairs;
    /// <summary>Where the road really ends: near the stake or the aim it was planned to, not always on it.</summary>
    internal Vector2 End => Points[Points.Count - 1];
    internal PlayerRoadRoute(IReadOnlyList<Vector2> points, IReadOnlyList<(Vector2 from, Vector2 to)>? stairs = null)
    {
        Points = new List<Vector2>(points);
        Stairs = stairs == null ? new() : new(stairs);
    }
}

/// <summary>
/// The working route up to each stake placed (<see cref="PlayerRoadClientPlanner.AddMark"/>), as it was planned: a stake keeps the
/// road shown when it was placed, and the search goes on from its end. One a stake, in order; null for a start stake standing on
/// a road, which has no route yet. A stake removed takes those after it with it, and the road is the one of the stake before again. And the working
/// roads found from each number of stakes, as the player walked: aimed again near where one goes it is shown at once, and the road to a place further off goes on from it. Main thread; a plan is handed its route and never changes it.
/// </summary>
internal static class PlayerRoadSavedRoutes
{
    private static readonly List<PlayerRoadRoute?> s_routes = new();
    /// <summary>The plan of each of those routes alone, with what it shows and costs, or why it is refused, once it was made; null before.</summary>
    private static readonly List<(PlayerRoadClientPlanner.ClientPlanOutcome plan, bool freeBuild)?> s_plans = new();
    /// <summary>The roads found past so many of the stakes, from the network to where the player aimed, oldest first; the plan null once other settings are in force.
    /// Those of fewer stakes than there are wait for a stake to be removed.</summary>
    private static readonly List<(int stakes, PlayerRoadRoute route, Vector2 aim, PlayerRoadClientPlanner.ClientPlanOutcome? plan, bool freeBuild)> s_found = new();
    /// <summary>The most kept of them, and how near each other two were aimed for the later to take the earlier's place.</summary>
    internal const int MostFound = 32;
    internal const float SameAimMeters = 1f;

    /// <summary>A stake was placed at the end of <paramref name="route"/> (null: on a road, no route yet).</summary>
    internal static void Add(PlayerRoadRoute? route)
    {
        s_routes.Add(route);
        s_plans.Add(null);
    }

    /// <summary>The stake numbered <paramref name="stake"/> from 0 was removed with all after it: the routes up to those before it stay.</summary>
    internal static void RemoveFrom(int stake)
    {
        if (stake < 0 || stake >= s_routes.Count) return;
        s_found.RemoveAll(known => known.stakes > stake);
        s_routes.RemoveRange(stake, s_routes.Count - stake);
        s_plans.RemoveRange(stake, s_plans.Count - stake);
    }

    /// <summary>The route through all <paramref name="stakes"/> stakes was planned alone, as <paramref name="plan"/>, one
    /// refused once every way was tried.</summary>
    internal static void Planned(int stakes, PlayerRoadClientPlanner.ClientPlanOutcome plan, bool freeBuild)
    {
        if (stakes <= 0 || stakes != s_routes.Count) return;
        if (plan.Success) s_routes[stakes - 1] = new PlayerRoadRoute(plan.CoarsePath, plan.StairSteps);
        s_plans[stakes - 1] = (plan, freeBuild);
    }

    /// <summary>The plan of the route through all <paramref name="stakes"/> stakes alone, as it stands on the network of
    /// <paramref name="version"/>; null where none is kept for it.</summary>
    internal static PlayerRoadClientPlanner.ClientPlanOutcome? PlanThrough(int stakes, int version, bool freeBuild) =>
        stakes > 0 && stakes == s_plans.Count && s_plans[stakes - 1] is var (plan, free) && free == freeBuild && plan.NetworkVersion == version ? plan : null;

    /// <summary>The route through all <paramref name="stakes"/> stakes; null where none is saved.</summary>
    internal static PlayerRoadRoute? Through(int stakes) => stakes > 0 && stakes == s_routes.Count ? s_routes[stakes - 1] : null;

    /// <summary>A working road was found to where the player aims, as <paramref name="plan"/>. With no room for it the one furthest from there goes.</summary>
    internal static void Found(PlayerRoadClientPlanner.ClientPlanOutcome plan, bool freeBuild)
    {
        Vector2 aim = plan.PlannedMarks[plan.PlannedMarks.Count - 1];
        s_found.RemoveAll(known => known.stakes == s_routes.Count && Vector2.Distance(known.aim, aim) < SameAimMeters);
        if (s_found.Count >= MostFound)
        {
            int furthest = 0;
            for (int i = 1; i < s_found.Count; i++)
                if (Vector2.Distance(s_found[i].aim, aim) > Vector2.Distance(s_found[furthest].aim, aim)) furthest = i;
            s_found.RemoveAt(furthest);
        }
        s_found.Add((s_routes.Count, new PlayerRoadRoute(plan.CoarsePath, plan.StairSteps), aim, plan, freeBuild));
    }

    /// <summary>The plan of the road found to nearest <paramref name="aim"/>, within <paramref name="reach"/> of it, as it stands on the network of
    /// <paramref name="version"/>; null where none is kept.</summary>
    internal static PlayerRoadClientPlanner.ClientPlanOutcome? FoundTo(Vector2 aim, float reach, int version, bool freeBuild)
    {
        PlayerRoadClientPlanner.ClientPlanOutcome? nearest = null;
        foreach (var (stakes, _, to, plan, free) in s_found)
        {
            float away = Vector2.Distance(to, aim);
            if (stakes != s_routes.Count || away >= reach || plan == null || free != freeBuild || plan.NetworkVersion != version) continue;
            (nearest, reach) = (plan, away);
        }
        return nearest;
    }

    /// <summary>The road found that comes nearest <paramref name="aim"/>, up to there, for the road to go on from; null where none
    /// comes nearer than the last stake (or the network, with no stakes). Its end is <paramref name="room"/> off the aim or more.</summary>
    internal static PlayerRoadRoute? Toward(Vector2 aim, int stakes, float room)
    {
        int first = Math.Max(0, (Through(stakes)?.Points.Count ?? 1) - 1);
        PlayerRoadRoute? nearest = null;
        int end = 0;
        float least = float.MaxValue;
        for (int r = s_found.Count - 1; r >= 0; r--)
            for (int i = s_found[r].stakes == stakes ? first : int.MaxValue; i < s_found[r].route.Points.Count; i++)
            {
                float away = Vector2.Distance(s_found[r].route.Points[i], aim);
                if (away < room || away >= least) continue;
                (nearest, end, least) = (s_found[r].route, i, away);
            }
        return nearest == null || end == first ? null : new PlayerRoadRoute(nearest.Points.GetRange(0, end + 1), nearest.Stairs);
    }

    /// <summary>Other settings are in force: the plans are judged again by them; the routes stay.</summary>
    internal static void ForgetPlans()
    {
        for (int i = 0; i < s_plans.Count; i++) s_plans[i] = null;
        for (int i = 0; i < s_found.Count; i++) s_found[i] = s_found[i] with { plan = null };
    }

    /// <summary>The roads changed: a road found before may no longer do.</summary>
    internal static void ForgetFound() => s_found.Clear();

    internal static void Clear()
    {
        s_routes.Clear();
        s_plans.Clear();
        s_found.Clear();
    }
}
