using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Shallow water beside a location is land the road builds, not a reason to squeeze the road
/// out. The squeeze (<see cref="RoadPathfinder.SqueezeCorridor"/>, 12 m) still refuses road between a
/// location's footprint and water nearer than that, unchanged; only what counts as water there changes:
/// water no more than <see cref="FillDepth"/> under the ground a road may stand on is buildable, and
/// the road raises it as it passes (<see cref="Reach"/>); a river channel never is. One owner for the
/// search's test and the terrain writer's fill, so the land the search assumed beside a location is the land laid. The search asks it
/// beside all its line is led round, the writer beside what stands there alone.
/// Pure over the world and the footprint index: any thread.
/// </summary>
public static class RoadShoreFill
{
    /// <summary>How far under the ground a road may stand on water beside a location is still land the road builds, as set
    /// (RoadRules.ShoreFillDepth, the network's record, RoadRules.OfNetwork: the search and the writer read the one value); 0 is off.</summary>
    internal static float FillDepth => RoadRules.OfNetwork.ShoreFillDepth;

    /// <summary>Water beside a Location at <paramref name="q"/>: a river's whole course, wet or dry (RoadWater.InCourse), else ground the
    /// search would not walk (<see cref="RoadWater.Walked"/>). The same for every road, whatever its rules: the terrain writer asks it of a
    /// laid road's points (<see cref="Reach"/>), which do not say whose they are.</summary>
    internal static bool Wet(WorldGenerator world, Vector2 q, bool wade = true) => InCourse(world, q) || !RoadWater.Walked(world, q, RoadRules.Default, wade);

    private static bool InCourse(WorldGenerator world, Vector2 q) => RoadWater.InCourse(RoadWater.RiverAt(world, q));

    /// <summary>Water at <paramref name="q"/> a road standing at <paramref name="roadGround"/> cannot build out: a
    /// river, or ground more than <see cref="FillDepth"/> under the floor, or a fill past the earthwork cap.</summary>
    internal static bool Unbuildable(WorldGenerator world, Vector2 q, float roadGround, RoadRules rules, bool wade = true)
    {
        if (InCourse(world, q)) return true;
        float h = RoadWater.Ground(world, q), floor = RoadWater.Floor(world, q, wade);
        if (h >= floor) return false;
        if (h < floor - FillDepth) return true;
        return roadGround - h > rules.EarthworkLimit;
    }

    /// <summary>
    /// Whether <paramref name="p"/> lies between a location's footprint and water less than the squeeze corridor apart
    /// (<paramref name="buildable"/>: only water the road cannot build out counts); <paramref name="gap"/>, how far
    /// it is from the footprint's edge (infinity where no footprint is that near). Inside a footprint it is not:
    /// the search's own ends reach their centres there, and every other footprint is refused anyway. <paramref name="places"/>: of
    /// the footprints that stand there alone (RoadLocationProtection.ContainsPlace), as the writer reads it; else of all the road's line is led round.
    /// </summary>
    internal static bool Squeezed(WorldGenerator world, Vector2 p, bool buildable, out float gap, RoadRules rules, bool wade = true, bool places = false)
    {
        gap = float.PositiveInfinity;
        float corridor = RoadPathfinder.SqueezeCorridor;
        if (corridor <= 0f) return false;
        gap = places ? RoadLocationProtection.PlaceEdgeDistance(p, corridor) : RoadLocationProtection.EdgeDistance(p, corridor);
        if (gap < 0f || gap >= corridor) return false;
        float reach = corridor - gap, here = RoadWater.Ground(world, p);
        for (int i = 0; i < 8; i++)
        {
            float a = i * Mathf.PI / 4f;
            var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            for (int radius = 0; radius < 2; radius++)
            {
                float r = radius == 0 ? reach * 0.5f : reach;
                Vector2 q = p + dir * r;
                if (buildable && FillDepth > 0f ? Unbuildable(world, q, here, rules, wade) : Wet(world, q, wade)) return true;
            }
        }
        return false;
    }

    /// <summary>Whether the search goes through <paramref name="p"/> only because the shallows beside it are built
    /// out: squeezed by water, not by water a road cannot build out. Beside what stands there, as the writer reads it.</summary>
    internal static bool LetThrough(WorldGenerator world, Vector2 p, out float gap, RoadRules rules) =>
        Squeezed(world, p, buildable: false, out gap, rules, places: true) && !Squeezed(world, p, buildable: true, out _, rules, places: true);

    /// <summary>
    /// How much wider a road point's side slope is (on top of its blend margin) where the search let it through on
    /// built-out shallows (<see cref="LetThrough"/>): out to the squeeze corridor past the location's edge, at most the
    /// fill spread's widest (<see cref="RoadEarthworkNoise.FillSpreadMax"/>; a road's centre keeps the location clearance
    /// off a footprint, so that reaches the corridor). 0 elsewhere. Read by the fill-spread owner
    /// (<see cref="RoadTerrainModifier.FillExtras"/>), so the zone gather's reach is unchanged. The search's test, but beside what
    /// stands there alone: a point the search let through beside a location gets it, one beside a spot its line was only led round does not.
    /// </summary>
    internal static float Reach(WorldGenerator world, Vector2 p, float width, RoadRules rules)
    {
        if (FillDepth <= 0f || !LetThrough(world, p, out float gap, rules)) return 0f;
        return Mathf.Clamp(RoadPathfinder.SqueezeCorridor - gap - width * 0.5f, 0f, RoadEarthworkNoise.FillSpreadMax);
    }
}
