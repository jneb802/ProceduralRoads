using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The shape of a strip of worn cloth tied about a post: once round it, a small knot at its side, and two short torn tails that hang straight down from
/// the knot in a calm, and stream out the way the wind blows, fluttering, in a storm. The post stands upright in the origin, the knot is on the side of x.
/// Coarse, as the game's banners are. A smaller one is tied on a rope (<see cref="OnRope"/>). Pure.
/// </summary>
internal sealed class RibbonCloth
{
    /// <summary>How wide the strip is about the post, metres, and how long the longer tail.</summary>
    internal const float Width = 0.15f, TailLength = 0.48f;
    private const int Sides = 10, KnotSides = 6, TailSteps = 8, Teeth = 4;
    /// <summary>How far off the post the knot's middle is, and how thick it is from there.</summary>
    private const float KnotOff = 0.045f, KnotRadius = 0.062f;
    /// <summary>The picture's repeats a metre.</summary>
    private const float Picture = 4f;

    internal readonly List<Vector3> Points = new();
    internal readonly List<Vector2> Uv = new();
    /// <summary>Its faces, the same whatever the wind.</summary>
    internal readonly List<int> Faces = new();
    /// <summary>The points before this one do not move with the wind.</summary>
    internal readonly int Still;

    /// <summary>How near the middle of the post the tails come, of what is over its wood.</summary>
    private const float Over = 0.05f;

    private readonly float m_post;
    /// <summary>What the tails go round: the post or rope it is tied on, and another post beside that; each by a point of its middle, the way it runs, and how near they come.</summary>
    private (Vector3 at, Vector3 way, float near) m_on, m_beside;

    /// <summary>The top of the rope's knot about the post under the ribbon, whose tails lie over it.</summary>
    private readonly float m_knot;

    /// <summary>The cloth about a post <paramref name="post"/> thick from its middle, in a calm. <paramref name="ropeKnot"/>: how high the middle of a rope's knot is about it from here, for none far below.</summary>
    internal RibbonCloth(float post, float ropeKnot = -100f)
    {
        m_post = post;
        m_knot = ropeKnot + RopeWrap.Reach(RouteLine.RopeRadius, RopeWrap.OnStake);
        m_on = (default, Vector3.up, post + Over);
        // About the post: three points across, the middle one standing off, and lower on the side away from the knot.
        for (int s = 0; s <= Sides; s++)
        {
            float angle = s * Mathf.PI * 2f / Sides, near = 0.5f + 0.5f * Mathf.Cos(angle);
            float half = Width * Mathf.Lerp(0.5f, 0.3f, near * near * near) * Worn(s % Sides, 0), low = -0.035f * (1f - near), crease = 0.012f * Mathf.Sin(s * 2.4f);
            for (int across = 0; across < 3; across++)
            {
                // A straight side between two points must clear the round post.
                float out_ = post / Mathf.Cos(Mathf.PI / Sides) + (across == 1 ? 0.026f + crease : 0.008f);
                Add(new Vector3(Mathf.Cos(angle) * out_, low + half * (1 - across) + (across == 1 ? crease : 0f), Mathf.Sin(angle) * out_), angle * post, half * (1 - across));
            }
            if (s > 0) for (int across = 0; across < 2; across++) Quad((s - 1) * 3 + across, s * 3 + across, 1);
        }
        // The knot: a lump, wider than high.
        int knot = Points.Count;
        for (int ring = 0; ring < 4; ring++)
            for (int k = 0; k <= KnotSides; k++)
            {
                float up = ring / 3f * Mathf.PI, about = k * Mathf.PI * 2f / KnotSides + ring * 0.3f, thick = KnotRadius * (0.35f + 0.65f * Mathf.Sin(up));
                Add(new Vector3(post + KnotOff + Mathf.Cos(about) * thick * 0.8f, Mathf.Cos(up) * KnotRadius * 0.95f, Mathf.Sin(about) * thick), k * 0.06f, ring * 0.05f);
                if (ring > 0 && k > 0) Quad(knot + (ring - 1) * (KnotSides + 1) + k - 1, knot + (ring - 1) * (KnotSides + 1) + k, KnotSides + 1);
            }
        Still = Points.Count;
        for (int tail = 0; tail < 2; tail++) Tail(tail, default, 0f, first: true);
    }

    /// <summary>How large a ribbon on a rope is, of one on a stake.</summary>
    internal const float OnRopeSize = 0.9f;

    /// <summary>The cloth of the ribbons on a rope <paramref name="rope"/> thick from its middle (<see cref="AddTo"/>).</summary>
    internal static RibbonCloth OnRope(float rope) => new(rope / OnRopeSize);

    /// <summary>One ribbon on a rope: where, which way the rope runs there, the middle of the post beside it and how thick that is, coil and all; its points are those from <paramref name="First"/> on.</summary>
    internal readonly record struct Tied(Vector3 At, Vector3 Way, Vector3 Post, float Thick, int First);

    /// <summary>Adds this cloth, tied on a rope as <paramref name="tied"/> says, to a shape of several, its picture the <paramref name="band"/>th of
    /// <paramref name="bands"/> that lie one over the other. Its tails hang as in a calm.</summary>
    internal void AddTo(List<Vector3> points, List<Vector2> uv, List<int> faces, Tied tied, int band, int bands)
    {
        Vector3 along = Vector3.Normalize(tied.Way), aside = Vector3.Normalize(Vector3.Cross(along, Vector3.up)), up = Vector3.Cross(aside, along);
        for (int i = 0; i < Points.Count; i++)
            points.Add(i < Still ? tied.At + (aside * Points[i].x + along * Points[i].y + up * Points[i].z) * OnRopeSize : default);
        Stir(points, tied, default, 0f);
        float low = float.MaxValue, high = float.MinValue;
        foreach (Vector2 p in Uv) (low, high) = (Mathf.Min(low, p.y), Mathf.Max(high, p.y));
        // Clear of the next band, which would show at the edge.
        foreach (Vector2 p in Uv) uv.Add(new Vector2(p.x, (band + Mathf.Lerp(0.1f, 0.9f, (p.y - low) / (high - low))) / bands));
        foreach (int corner in Faces) faces.Add(tied.First + corner);
    }

    /// <summary>The tails of one ribbon on a rope, among <paramref name="points"/>, in a wind as <see cref="Stir(Vector3,float)"/> has it.</summary>
    internal void Stir(List<Vector3> points, Tied tied, Vector3 wind, float waved)
    {
        // The tails hang from the rope whatever its slope: upright, aside of it, and against the way it runs.
        Vector3 along = Vector3.Normalize(tied.Way), aside = Vector3.Normalize(Vector3.Cross(along, Vector3.up)), against = Vector3.Cross(aside, Vector3.up);
        Vector3 In(Vector3 v) => new(Dot(v, aside), v.y, Dot(v, against));
        m_on = (default, In(along), m_post + Over);
        m_beside = (In(tied.Post - tied.At) * (1f / OnRopeSize), Vector3.up, tied.Thick / OnRopeSize);
        Stir(In(wind), waved);
        for (int i = Still; i < Points.Count; i++)
            points[tied.First + i] = tied.At + (aside * Points[i].x + Vector3.up * Points[i].y + against * Points[i].z) * OnRopeSize;
    }

    /// <summary>The tails in a wind that blows <paramref name="wind"/> as long as it is strong (1 the strongest), so far through their waves
    /// (<see cref="Pace"/>).</summary>
    internal void Stir(Vector3 wind, float waved)
    {
        Points.RemoveRange(Still, Points.Count - Still);
        for (int tail = 0; tail < 2; tail++) Tail(tail, wind, waved, first: false);
    }

    /// <summary>How fast the waves go down the tails in a wind so strong, radians a second: summed over time by the caller, so that they do not leap as the wind turns stronger.</summary>
    internal static float Pace(float force) => 2f + 18f * force;

    private void Tail(int which, Vector3 wind, float waved, bool first)
    {
        float length = which == 0 ? TailLength : TailLength * 0.84f, side = which == 0 ? 1f : -1f;
        float force = Mathf.Clamp01(Mathf.Sqrt(wind.x * wind.x + wind.z * wind.z));
        // The wind pulls by its square: next to nothing in a breeze, six times the cloth's own weight in the worst storm.
        float pull = 6f * force * force, streams = pull / (1f + pull), hangs = 1f - streams, flutter = 0.075f * Mathf.Max(0f, force - 0.1f) / 0.9f;
        // Down the wind, out from the knot where there is none; and square to that, the way the cloth waves.
        Vector3 lee = Vector3.Normalize(new Vector3(wind.x + 0.02f, 0f, wind.z)), square = new(-lee.z, 0f, lee.x);
        Vector3 flat = Vector3.Normalize(lee + square * (side * 0.5f * hangs));
        Vector3 at = new(m_post + KnotOff + KnotRadius * 0.4f, -KnotRadius * 0.3f, side * 0.02f), last = at;
        int from = Points.Count;
        for (int s = 0; s <= TailSteps; s++)
        {
            float t = s / (float)TailSteps;
            // Out from the knot and down by its weight, the tails a little apart; or along the wind, one over the other.
            Vector3 way = lee * (streams * (0.35f + 0.65f * t)) + new Vector3(0.35f * (1f - t) * hangs, side * 0.09f * streams - hangs, side * 0.2f * hangs) + square * (side * 0.05f * streams);
            way = Vector3.Normalize(way);
            if (s > 0) (last, at) = (at, RoundWhatIsThere(at + way * (length / TailSteps)));
            // Across: flat to the wind where it hangs, upright where it streams.
            Vector3 across = flat * hangs + Vector3.up * streams;
            across = Vector3.Normalize(across - way * Dot(across, way));
            float wave = Mathf.Sin(waved - t * 5f + which * 1.9f) * flutter * t, half = Mathf.Lerp(0.022f, which == 0 ? 0.088f : 0.075f, Mathf.Sqrt(t));
            for (int k = 0; k <= Teeth; k++)
            {
                float share = k / (float)Teeth * 2f - 1f, fold = (k & 1) == 0 ? 0f : 0.016f * t;
                if (k is 0 or Teeth) share *= Worn(s, 1 + which * 2 + k / Teeth);
                Vector3 p = at + across * (half * share) + square * (wave + fold);
                // The end is torn: teeth of unlike lengths.
                if (s == TailSteps) p += (at - last) * (Torn(which, k) * 1.4f);
                p = RoundWhatIsThere(p);
                if (first) Add(p, half * share, t * length); else Points.Add(p);
            }
            if (first && s > 0) for (int k = 0; k < Teeth; k++) Quad(from + (s - 1) * (Teeth + 1) + k, from + (s - 1) * (Teeth + 1) + k + 1, Teeth + 1);
        }
    }

    /// <summary>A place on a tail, or the nearest to it that is not in what the ribbon is tied on or beside.</summary>
    private Vector3 RoundWhatIsThere(Vector3 p)
    {
        var on = p.y < m_knot ? m_on with { near = m_post + 2f * RouteLine.RopeRadius + 0.01f } : m_on;
        // Off the one it may be in the other again, where a rope is steep.
        for (int i = 0; i < 4; i++) p = Round(Round(p, on), m_beside);
        return p;
    }

    private static Vector3 Round(Vector3 p, (Vector3 at, Vector3 way, float near) what)
    {
        Vector3 off = p - what.at;
        off -= what.way * Dot(off, what.way);
        float far = Vector3.Distance(off, default);
        return far >= what.near || far < 1e-4f ? p : p + off * (what.near / far - 1f);
    }

    private static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

    /// <summary>How wide the cloth still is at a step along it, of what it was: an edge is worn unevenly.</summary>
    private static float Worn(int step, int edge) => 0.8f + 0.3f * Chance(step, 50 + edge);

    /// <summary>How much longer or shorter the end is at tooth <paramref name="k"/>, to a step's length.</summary>
    private static float Torn(int which, int k) => ((which * 3 + k) % 5) switch { 0 => 0.55f, 1 => -0.55f, 2 => 0.25f, 3 => -0.3f, _ => 0.7f };

    private void Add(Vector3 p, float along, float across)
    {
        Points.Add(p);
        Uv.Add(new Vector2(along * Picture, across * Picture));
    }

    /// <summary>The face from points <paramref name="a"/> and <paramref name="b"/> to those <paramref name="next"/> after them.</summary>
    private void Quad(int a, int b, int next) => Faces.AddRange(new[] { a, b, a + next, b, b + next, a + next });

    /// <summary>How bright the cloth is at a point of its picture of <paramref name="size"/> by <paramref name="size"/>, one colour to a point: warp and weft, worn spots and stains.</summary>
    internal static float Weave(int x, int y, int size)
    {
        float thread = ((x + y) & 1) == 0 ? 0.05f : -0.05f;
        return Mathf.Clamp01(0.74f + thread + 0.22f * (Chance(y * size + x, 40) - 0.5f) + 0.2f * (Chance(y / 4 * size + x / 4, 41) - 0.5f)
            + 0.4f * (Chance(y / 8 * size + x / 8, 42) - 0.5f));
    }

    /// <summary>A number from 0 to 1 that is thread <paramref name="index"/>'s own, another for each <paramref name="salt"/>.</summary>
    private static float Chance(int index, int salt)
    {
        uint x = unchecked((uint)(index + 1) * 0x9E3779B9u ^ (uint)(salt + 17) * 0x85EBCA6Bu);
        x ^= x >> 16;
        x = unchecked(x * 0x7FEB352Du);
        x ^= x >> 15;
        x = unchecked(x * 0x846CA68Bu);
        x ^= x >> 16;
        return (x & 0x00FFFFFFu) / 16777215f;
    }
}
