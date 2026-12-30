using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>The faces of ropes along their middle lines, seen from outside, with a picture that repeats along them. Pure.</summary>
internal sealed class RopeTube
{
    /// <summary>How a rope's picture lies on it: how often it repeats to a metre, the band of it that goes round, and whether the rope runs along its width.</summary>
    internal readonly record struct Picture(float PerMetre, float Low, float High, bool AlongU);

    internal readonly List<Vector3> Points = new(), Normals = new();
    internal readonly List<Vector2> Uv = new();
    internal readonly List<int> Faces = new();

    /// <summary>Adds a rope <paramref name="radius"/> thick from its middle along <paramref name="middle"/>, with <paramref name="sides"/> sides. With
    /// <paramref name="snow"/> it is lit so that snow lies on it in a narrow strip (<see cref="SnowTurn"/>); such a rope runs nowhere upright.</summary>
    internal void Add(IReadOnlyList<Vector3> middle, float radius, int sides, Picture picture, bool snow = false)
    {
        int last = middle.Count - 1, first = Points.Count, ring = sides + 1; // The last corner again: the picture ends there.
        Vector3 x = default;
        float along = 0f;
        for (int s = 0; s <= last; s++)
        {
            if (s > 0) along += Vector3.Distance(middle[s - 1], middle[s]);
            Vector3 way = Unit(middle[Math.Min(s + 1, last)] - middle[Math.Max(s - 1, 0)]);
            // Carried on from ring to ring, square to the way: the rope does not twist.
            if (s == 0 || snow) x = Vector3.Cross(Mathf.Abs(way.y) > 0.92f ? new Vector3(0f, 0f, 1f) : Vector3.up, way);
            x = Unit(x - way * Dot(x, way));
            Vector3 y = Vector3.Cross(way, x);
            for (int k = 0; k <= sides; k++)
            {
                float share = k / (float)sides, angle = share * Mathf.PI * 2f;
                Vector3 outward = x * Mathf.Cos(angle) + y * Mathf.Sin(angle);
                Points.Add(middle[s] + outward * radius);
                float off = snow ? SnowTurn(angle - Mathf.PI / 2f) + Mathf.PI / 2f : angle;
                Normals.Add(snow ? x * Mathf.Cos(off) + y * Mathf.Sin(off) : outward);
                // Across the band and back, so that no seam shows.
                float across = Mathf.Lerp(picture.Low, picture.High, share <= 0.5f ? share * 2f : (1f - share) * 2f);
                Uv.Add(picture.AlongU ? new Vector2(along * picture.PerMetre, across) : new Vector2(across, along * picture.PerMetre));
            }
        }
        for (int s = 0; s < last; s++)
            for (int k = 0; k < sides; k++)
            {
                int a = first + s * ring + k, b = a + ring;
                Faces.AddRange(new[] { a, b + 1, b, a, a + 1, b + 1 });
            }
    }

    /// <summary>Adds <paramref name="other"/>'s ropes, turned <paramref name="yaw"/> degrees about its origin's upright and moved to <paramref name="at"/>.</summary>
    internal void Add(RopeTube other, Vector3 at, float yaw)
    {
        int first = Points.Count;
        float cos = Mathf.Cos(yaw * Mathf.Deg2Rad), sin = Mathf.Sin(yaw * Mathf.Deg2Rad);
        Vector3 Turn(Vector3 v) => new(v.x * cos + v.z * sin, v.y, v.z * cos - v.x * sin);
        for (int i = 0; i < other.Points.Count; i++)
        {
            Points.Add(at + Turn(other.Points[i]));
            Normals.Add(Turn(other.Normals[i]));
        }
        Uv.AddRange(other.Uv);
        foreach (int corner in other.Faces) Faces.Add(first + corner);
    }

    /// <summary>Which way a rope's side <paramref name="angle"/> from its top looks, for the light: the game lays snow on what looks up, which on a round
    /// rope is nearly all that is seen of it from above. Its sides look out level a little sooner than they do.</summary>
    internal static float SnowTurn(float angle)
    {
        const float half = Mathf.PI / 4f, level = Mathf.PI / 2f;
        while (angle > Mathf.PI) angle -= 2f * Mathf.PI;
        float from = Mathf.Abs(angle), to = from <= half ? from / half * (level * 1.03f)
            : from <= level ? Mathf.Lerp(level * 1.03f, level * 1.17f, (from - half) / half)
            : Mathf.Lerp(level * 1.17f, Mathf.PI, (from - level) / level);
        return angle < 0f ? -to : to;
    }

    internal static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

    private static Vector3 Unit(Vector3 v)
    {
        float length = Mathf.Sqrt(Dot(v, v));
        return length > 1e-6f ? v * (1f / length) : new Vector3(1f, 0f, 0f);
    }
}
