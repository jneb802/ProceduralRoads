using UnityEngine;

namespace ProceduralRoads;

/// <summary>Finds nearby ground for a location whose authored centre lies in water.</summary>
public static class RoadEndpoint
{
    /// <summary>How far from its centre a location of exterior <paramref name="radius"/> is given ground (<see cref="FindGround"/>).</summary>
    internal static float Reach(float radius) => Mathf.Max(0, radius) + RoadPathfinder.CellSize * 2;

    /// <param name="natural">Judge the natural ground, not the ground placed locations leave (<see cref="RoadWater.Ground(WorldGenerator, Vector2)"/>):
    /// for the choice of destinations, made before the location footprint index is built over frames. Asking for it there
    /// read every location prefab of the world in one frame, 114 s with a mod's locations.</param>
    public static Vector2 FindGround(WorldGenerator world, Vector2 center, float radius, bool natural = false)
    {
        if (IsGround(world, center, natural)) return center;
        float reach = Reach(radius);
        for (float ring = RoadPathfinder.CellSize; ring <= reach; ring += RoadPathfinder.CellSize)
        {
            // One sample per path cell of arc, so the ring is searched at the
            // same density it will be pathfound at. Scaling by the radius alone
            // left 40 m gaps at the outer rings of a large exterior radius.
            int samples = Mathf.Max(12, Mathf.CeilToInt(2 * Mathf.PI * ring / RoadPathfinder.CellSize));
            for (int i = 0; i < samples; i++)
            {
                float angle = i * Mathf.PI * 2 / samples;
                var point = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * ring;
                if (IsGround(world, point, natural)) return point;
            }
        }
        // Keep the original destination when no nearby ground exists. A failed
        // search must remain visible, not become a road to some unrelated location.
        return center;
    }

    private static bool IsGround(WorldGenerator world, Vector2 point, bool natural)
    {
        if (!RoadWater.OnLand(world, point, natural ? NaturalGround.ForLevelling(point.x, point.y, world) : null))
            return false;
        return !RoadWater.InCourse(RoadWater.RiverAt(world, point));
    }
}
