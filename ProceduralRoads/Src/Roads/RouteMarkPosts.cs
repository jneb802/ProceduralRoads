using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// How high a route's markers stand: over what the route will have there and over the ground there is now, whichever is higher, their posts
/// down to that ground. None but a survey stake stands within a rock, through which the route goes: one stands where it goes in and one where it comes out. Pure: the
/// ground is asked, near a height, and whether a foot is in a rock.
/// </summary>
internal static class RouteMarkPosts
{
    /// <summary>The longest way down to the ground a post is lengthened over, and the deepest water one stands in, metres: past either there is none.</summary>
    internal const float LongestFoot = 6f, DeepestWater = 1f;
    /// <summary>The rope hangs at least this high over the ground, metres; where it would not, another post holds it up, no nearer to one than <see cref="Nearest"/>, nor to a bridge's end than
    /// <see cref="RouteMarkPlaces.OffBridge"/>.</summary>
    private const float Clear = 0.9f, Nearest = 0.5f;
    private const float Step = 0.4f;
    /// <summary>The route is looked at this often for the rocks it goes through, metres; where a post stands this near outside one already, that one marks it.</summary>
    private const float LookForRock = 0.5f, MarksRock = 1.5f;

    /// <summary>One marker: where it stands, on the route or on ground over it; the ground there; the route's dot, in between by share; the
    /// survey stake it is, or -1; and whether the route does not run on to it from the one before.</summary>
    internal readonly record struct Standing(Vector3 At, float Ground, float Dot, int Stake, bool Apart)
    {
        /// <summary>How far its post goes down under <see cref="At"/>.</summary>
        internal float Foot => Mathf.Max(0f, At.y - Ground);
    }

    /// <summary>Where a marker at <paramref name="dot"/> stands, <paramref name="ground"/> there now: on it, or on the deck or steps to be built over it.</summary>
    internal static Vector3 Base(PreviewDot dot, float ground)
    {
        Vector3 p = dot.Position;
        return new Vector3(p.x, dot.Stand == PreviewDotStand.Ground ? ground : Mathf.Max(ground, p.y - PlayerRoadClientPlanner.PreviewDotHoverHeight), p.z);
    }

    /// <summary>Whether a post would go down too far, or into the water. Where one <paramref name="belongs"/> (<see cref="RouteMarkPlaces.Fixed"/>) there is one all the same:
    /// a bridge ends there, or a staircase turns.</summary>
    private static bool LeftOut(bool belongs, float at, float ground) =>
        !belongs && (at - ground > LongestFoot || ground < RoadWater.Surface - DeepestWater);

    /// <summary>The marker <paramref name="along"/> the route at <paramref name="dot"/>; none within a rock, nor where it is <see cref="LeftOut"/>.</summary>
    private static Standing? Own(PreviewDot dot, float along, bool belongs, Func<Vector3, float> ground, Func<Vector3, bool> rock)
    {
        float g = ground(dot.Position);
        Vector3 at = Base(dot, g);
        return LeftOut(belongs, at.y, g) || rock(at) ? null : new Standing(at, g, along, -1, false);
    }

    /// <summary>Where the route goes into a rock and where it comes out of one, just outside it, in order.</summary>
    private static List<Standing> RocksEdges(IReadOnlyList<PreviewDot> dots, Func<Vector3, float> ground, Func<Vector3, bool> rock)
    {
        var edges = new List<Standing>();
        // Asked from below any ground first: only where there is a rock does the ground matter.
        bool In(PreviewDot dot) => rock(dot.Position - Vector3.up * LongestFoot) && rock(Base(dot, ground(dot.Position)));
        for (int i = 0; i < dots.Count; i++)
        {
            if (i == 0 || dots[i].Apart) continue;
            PreviewDot a = dots[i - 1], b = dots[i];
            int steps = Math.Max(1, Mathf.CeilToInt(Vector3.Distance(a.Position, b.Position) / LookForRock));
            PreviewDot At(int s) => (s < steps ? a : b) with { Position = Vector3.Lerp(a.Position, b.Position, s / (float)steps) };
            bool within = In(a);
            for (int s = 1; s <= steps; s++)
            {
                bool was = within;
                within = In(At(s));
                int outside = within ? s - 1 : s;
                if (was != within && Own(At(outside), i - 1 + outside / (float)steps, false, ground, rock) is Standing edge) edges.Add(edge);
            }
        }
        return edges;
    }

    /// <summary>The route's posts in order: at its <paramref name="places"/>, the survey stakes as they stand, and at the edges of the rocks it goes through where none of those is
    /// near outside.</summary>
    private static List<Standing> Along(IReadOnlyList<PreviewDot> dots, List<(int dot, int stake)> places, IReadOnlyList<Vector3> stakes, Func<Vector3, float> ground, Func<Vector3, bool> rock)
    {
        var posts = new List<Standing>();
        foreach (var (i, stake) in places)
            if (stake >= 0) posts.Add(new Standing(stakes[stake], stakes[stake].y, i, stake, false));
            else if (Own(dots[i], i, RouteMarkPlaces.Fixed(dots, i), ground, rock) is Standing own) posts.Add(own);
        // The rope ends at its stakes.
        float from = places.Count > 0 && places[0].stake >= 0 ? places[0].dot : 0f, to = places.Count > 0 && places[places.Count - 1].stake >= 0 ? places[places.Count - 1].dot : dots.Count;
        foreach (Standing edge in RocksEdges(dots, ground, rock))
            if (edge.Dot > from && edge.Dot < to && !posts.Exists(p => Vector3.Distance(p.At, edge.At) < MarksRock && !(p.Stake >= 0 && rock(p.At)))) posts.Add(edge);
        posts.Sort((a, b) => a.Dot.CompareTo(b.Dot));
        return posts;
    }

    /// <summary>The posts of a rope tied <paramref name="tie"/> over them (<see cref="RouteMarkPlaces.Tied"/>): those along the route (<see cref="Along"/>)
    /// and one more wherever the ground between two rises to the rope.</summary>
    internal static List<Standing> OfRope(IReadOnlyList<PreviewDot> dots, List<(int dot, int stake)> places, IReadOnlyList<Vector3> stakes, float tie, Func<Vector3, float> ground, Func<Vector3, bool> rock)
    {
        var posts = new List<Standing>();
        foreach (Standing at in Along(dots, places, stakes, ground, rock))
        {
            Standing post = at;
            if (posts.Count > 0)
            {
                Standing before = posts[posts.Count - 1];
                post = post with { Apart = !RouteMarkPlaces.Joined(dots, Mathf.CeilToInt(before.Dot), Mathf.FloorToInt(post.Dot)) };
                if (!post.Apart) HoldUp(posts, before, post, tie, ground, rock, Clears(before), Clears(post));
            }
            posts.Add(post);
        }
        return posts;

        float Clears(Standing post) => post.Stake < 0 && RouteMarkPlaces.EndsBridge(dots, Mathf.RoundToInt(post.Dot)) ? RouteMarkPlaces.OffBridge : Nearest;
    }

    /// <summary>Adds the posts that hold the rope from <paramref name="a"/> to <paramref name="b"/> over the ground, in order, none nearer to the one
    /// than <paramref name="offA"/> and to the other than <paramref name="offB"/>.</summary>
    private static void HoldUp(List<Standing> posts, Standing a, Standing b, float tie, Func<Vector3, float> ground, Func<Vector3, bool> rock, float offA, float offB)
    {
        float across = Vector2.Distance(new(a.At.x, a.At.z), new(b.At.x, b.At.z));
        float most = 0f, high = 0f;
        Vector3 there = default;
        float share = 0f;
        int steps = Mathf.CeilToInt(across / Step);
        for (int s = 1; s < steps; s++)
        {
            float t = s / (float)steps;
            if (t * across < offA || (1f - t) * across < offB) continue;
            Vector3 p = Vector3.Lerp(a.At, b.At, t);
            float g = ground(p), over = g + Clear - (p.y + tie - RouteLine.Hang(t, RouteLine.SagOver(across)));
            if (over > most && !rock(new Vector3(p.x, g, p.z))) (most, high, there, share) = (over, g, p, t);
        }
        if (most <= 0f) return;
        var post = new Standing(new Vector3(there.x, high, there.z), high, Mathf.Lerp(a.Dot, b.Dot, share), -1, false);
        HoldUp(posts, a, post, tie, ground, rock, offA, Nearest);
        posts.Add(post);
        HoldUp(posts, post, b, tie, ground, rock, Nearest, offB);
    }

}
