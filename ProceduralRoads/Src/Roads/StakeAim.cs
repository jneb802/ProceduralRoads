using UnityEngine;

namespace ProceduralRoads;

/// <summary>Whether a player's look meets a stake or a post: an upright column, as thick and high as it is to look at. Pure.</summary>
internal static class StakeAim
{
    /// <summary>How far along the look from <paramref name="from"/>, <paramref name="way"/> of length one, the column on <paramref name="foot"/> is met, metres; null where it is not.</summary>
    internal static float? Meets(Vector3 from, Vector3 way, Vector3 foot, float thick, float high)
    {
        float flat = way.x * way.x + way.z * way.z;
        if (flat < 1e-6f) return null;
        float dx = foot.x - from.x, dz = foot.z - from.z;
        float nearest = (dx * way.x + dz * way.z) / flat;
        float ox = dx - nearest * way.x, oz = dz - nearest * way.z, inside = thick * thick - (ox * ox + oz * oz);
        if (inside < 0f) return null;
        bool Is(float along) => along > 0f && from.y + along * way.y >= foot.y && from.y + along * way.y <= foot.y + high;
        // Where it enters, or else over its middle, looked at from above.
        float enters = nearest - Mathf.Sqrt(inside / flat);
        return Is(enters) ? enters : Is(nearest) ? nearest : null;
    }
}
