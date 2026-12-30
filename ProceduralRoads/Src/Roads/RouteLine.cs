using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The rope along a surveyed route as it hangs from post to post (RouteMarks draws it by <see cref="Span"/>). Pure.
/// </summary>
internal static class RouteLine
{
    /// <summary>A post of the rope: where the rope is tied to it, the post's own thickness there, the dot it stands at, whether the
    /// route does not run on to it from the one before, and how much over <see cref="At"/> the rope comes to it and leaves it.</summary>
    internal readonly record struct Post(Vector3 At, float Radius, float Dot, bool Apart, float In = 0f, float Out = 0f);

    /// <summary>How deep the rope hangs through between two posts, metres, and its own thickness from its middle.</summary>
    internal const float Sag = 0.16f, RopeRadius = 0.06f;
    /// <summary>Farther than from peg to peg, as across a bridge, it hangs deeper: by this share of the way, and never down to the deck, metres.</summary>
    private const float SagOfFar = 0.02f, DeepestSag = 0.8f;

    /// <summary>How deep the rope hangs through between posts so many metres apart.</summary>
    internal static float SagOver(float across) => Mathf.Clamp(across * SagOfFar, Sag, DeepestSag);

    /// <summary>How deep a rope that hangs through by <paramref name="sag"/> hangs a share <paramref name="t"/> of the way between two posts.</summary>
    internal static float Hang(float t, float sag = Sag) => 4f * t * (1f - t) * sag;

    /// <summary>The middle of the rope as it hangs from <paramref name="a"/> to <paramref name="b"/>, in so many pieces.</summary>
    internal static List<Vector3> Hanging(Vector3 a, Vector3 b, int pieces)
    {
        var middle = new List<Vector3>(pieces + 1);
        float sag = SagOver(Vector3.Distance(a, b));
        for (int s = 0; s <= pieces; s++) middle.Add(Vector3.Lerp(a, b, s / (float)pieces) - Upright(b - a) * Hang(s / (float)pieces, sag));
        return middle;
    }

    /// <summary>The rope between two posts: from the one's side that faces the other, on the turns of rope about it, to the other's; null
    /// where they stand too near each other for any.</summary>
    internal static (Vector3 from, Vector3 to)? Span(Post a, Post b)
    {
        Vector3 way = b.At - a.At;
        float across = Mathf.Sqrt(way.x * way.x + way.z * way.z);
        float from = RopeWrap.Round(a.Radius, RopeRadius), to = RopeWrap.Round(b.Radius, RopeRadius);
        if (across <= from + to + 0.02f) return null;
        // Level out from the posts, which stand upright.
        var level = new Vector3(way.x / across, 0f, way.z / across);
        return (a.At + Vector3.up * a.Out + level * from, b.At + Vector3.up * b.In - level * to);
    }

    /// <summary>A place on the rope as it hangs from <paramref name="a"/> to <paramref name="b"/> in so many <paramref name="pieces"/>, <paramref name="off"/>
    /// metres from the turns about the one or the other, and which way the rope runs there; null where none hangs or it is too short for one at each end. On a short
    /// one it is nearer to them, down to <paramref name="least"/>.</summary>
    internal static (Vector3 at, Vector3 way)? Beside(Post a, Post b, bool atSecond, float off, float least, int pieces)
    {
        if (Span(a, b) is not var (from, to)) return null;
        off = Mathf.Min(off, Vector3.Distance(from, to) / 3f);
        if (off < least) return null;
        List<Vector3> rope = Hanging(from, to, pieces);
        int step = atSecond ? -1 : 1;
        for (int i = atSecond ? pieces : 0; ; i += step)
        {
            float length = Vector3.Distance(rope[i], rope[i + step]);
            if (off <= length) return (Vector3.Lerp(rope[i], rope[i + step], off / length), (rope[i + step] - rope[i]) * step);
            off -= length;
        }
    }

    /// <summary>A place on the rope as it hangs from <paramref name="a"/> to <paramref name="b"/> in so many <paramref name="pieces"/>, a <paramref name="share"/> of the way, and which way it runs there; null where none hangs.</summary>
    internal static (Vector3 at, Vector3 way)? Along(Post a, Post b, float share, int pieces)
    {
        if (Span(a, b) is not var (from, to)) return null;
        List<Vector3> rope = Hanging(from, to, pieces);
        int piece = Mathf.Clamp((int)(share * pieces), 0, pieces - 1);
        return (Vector3.Lerp(rope[piece], rope[piece + 1], share * pieces - piece), rope[piece + 1] - rope[piece]);
    }

    /// <summary>Up, square to <paramref name="way"/>.</summary>
    private static Vector3 Upright(Vector3 way) => Unit(Vector3.Cross(way, Aside(way)));
    private static Vector3 Aside(Vector3 way) => Unit(new Vector3(way.z, 0f, -way.x));
    private static Vector3 Unit(Vector3 v)
    {
        float length = Vector3.Distance(v, default);
        return length > 1e-5f ? v * (1f / length) : new Vector3(1f, 0f, 0f);
    }
}
