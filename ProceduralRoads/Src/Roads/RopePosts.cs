using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The posts of a route's rope as the player can look at and use them, each as a stake (<see cref="SurveyStake"/>). A road has up to thousands: only those the player
/// could reach are looked for, and they are found by where they stand, whatever the road's length. The rope is <see cref="RouteMarks"/>'.
/// </summary>
internal static class RopePosts
{
    /// <summary>How near the player a post can be used, metres: more than the game lets a player reach.</summary>
    private const float Near = 9f;
    private const float High = RouteMarks.PegHeight + 0.3f;

    private static readonly Dictionary<(int, int), List<(Vector3 at, int dot)>> s_posts = new();
    private static readonly List<SurveyStake> s_near = new();

    /// <summary>The rope is laid anew.</summary>
    internal static void Clear() => s_posts.Clear();

    /// <summary>A post of the rope, at the route's <paramref name="dot"/>.</summary>
    internal static void Add(Vector3 at, int dot)
    {
        (int, int) cell = Cell(at);
        if (!s_posts.TryGetValue(cell, out var here)) s_posts[cell] = here = new List<(Vector3, int)>();
        here.Add((at, dot));
    }

    private static (int x, int z) Cell(Vector3 at) => (Mathf.FloorToInt(at.x / Near), Mathf.FloorToInt(at.z / Near));

    /// <summary>Has the posts near <paramref name="player"/> be looked at and used, under <paramref name="root"/>: those of a yard's road, or of the staked part of the one
    /// surveyed; none where the road does not speak. <paramref name="thick"/>: how thick a post is from its middle.</summary>
    internal static void Show(Transform root, IReadOnlyList<PreviewDot> dots, Vector3 player, bool speaks, bool ofYard, float thick)
    {
        int used = 0;
        if (speaks && s_posts.Count > 0)
        {
            var (x, z) = Cell(player);
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!s_posts.TryGetValue((x + dx, z + dz), out var here)) continue;
                    foreach (var (at, dot) in here)
                    {
                        if (dot >= dots.Count || dots[dot].IsLiveTail || (at - player).sqrMagnitude > Near * Near) continue;
                        if (used == s_near.Count) s_near.Add(Made(root, thick));
                        SurveyStake post = s_near[used++];
                        if (post.transform.position != at) post.transform.position = at;
                        post.Is(SurveyStake.RopePost, ofYard, used: true);
                    }
                }
        }
        for (int i = used; i < s_near.Count; i++) s_near[i].Is(SurveyStake.RopePost, ofYard, used: false);
    }

    private static SurveyStake Made(Transform root, float thick)
    {
        var post = new GameObject("RopePostUse");
        post.transform.SetParent(root, false);
        return SurveyStake.AddTo(post, thick, High);
    }

    /// <summary>The rope's objects are gone, and these with them.</summary>
    internal static void Forget()
    {
        s_posts.Clear();
        s_near.Clear();
    }
}
