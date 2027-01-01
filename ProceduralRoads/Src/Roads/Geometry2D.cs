using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Plane geometry every class asks the same way: a point's distance to a segment, the angle between two headings, the 2D cross
/// product and a grid cell's dictionary key. None is a rule; each was written alike in several classes and is written here once.
/// A heading's wrap into [0, 360) stays <see cref="StairLayout.Wrap"/>.
/// </summary>
internal static class Geometry2D
{
    /// <summary>The distance from <paramref name="p"/> to the segment <paramref name="a"/>-<paramref name="b"/> (to <paramref name="a"/>
    /// where the segment is shorter than a millimetre).</summary>
    internal static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b) => Vector2.Distance(p, NearestOnSegment(p, a, b));

    /// <summary>The point of the segment <paramref name="a"/>-<paramref name="b"/> nearest <paramref name="p"/> (<see cref="DistanceToSegment"/>).</summary>
    internal static Vector2 NearestOnSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = ab.sqrMagnitude < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return a + ab * t;
    }

    /// <summary>Whether <see cref="DistanceToSegment"/>(<paramref name="p"/>, <paramref name="a"/>, <paramref name="b"/>) is
    /// at most <paramref name="reach"/>, avoiding <see cref="Mathf.Sqrt"/> away from the boundary (<paramref name="reachSq"/> =
    /// <paramref name="reach"/>²).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static bool WithinSegment(Vector2 p, Vector2 a, Vector2 b, float reach, float reachSq)
    {
        float abx = b.x - a.x, aby = b.y - a.y;
        float lenSq = abx * abx + aby * aby;
        float dx, dy;
        if (lenSq < 1e-6f)
        {
            dx = p.x - a.x; dy = p.y - a.y;
        }
        else
        {
            float t = ((p.x - a.x) * abx + (p.y - a.y) * aby) / lenSq;
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            dx = p.x - (a.x + abx * t); dy = p.y - (a.y + aby * t);
        }
        float dSq = dx * dx + dy * dy;
        if (dSq <= reachSq - 1e-3f) return true;
        if (dSq > reachSq + 1e-3f) return false;
        return DistanceToSegment(p, a, b) <= reach;
    }

    /// <summary>How far apart two headings are, in degrees: 0 to 180, either way round.</summary>
    internal static float YawApart(float a, float b) => FloatBits.Abs(StairLayout.Wrap(a - b + 180f) - 180f);

    /// <summary>The 2D cross product (the z of the 3D one): positive where <paramref name="v"/> turns left of <paramref name="u"/>.</summary>
    internal static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;

    /// <summary>One grid cell's dictionary key: its x in the high 32 bits, its z in the low.</summary>
    internal static long CellKey(int x, int z) => ((long)x << 32) | (uint)z;
}
