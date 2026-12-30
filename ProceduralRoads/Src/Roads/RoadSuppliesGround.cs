using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The ground a Construction Yard is checked against and stands on, as it is now, with what players dug, raised and levelled in it: the game's terrain where it is loaded,
/// else, as on a dedicated server, the ground the world is made with and what the zone's saved terrain changes of it, its roads among that; by a road
/// that terrain does not have yet, the ground as the writer will leave it (<see cref="StructureGround.At"/>). The client that shows the yard and the server that
/// places it so read the same ground, and neither has to be told it by the other.
/// </summary>
internal static class RoadSuppliesGround
{
    /// <summary>The game's terrain at (<paramref name="x"/>, <paramref name="z"/>); false where none is loaded.</summary>
    internal static bool IsLive(float x, float z, out float height)
    {
        height = 0f;
        return ZoneSystem.instance != null && NaturalGround.Live(new Vector3(x, 0f, z), out height);
    }

    /// <summary>The unloaded ground height at (<paramref name="x"/>, <paramref name="z"/>): saved terrain changes + unwritten road finished ground + natural ground.</summary>
    internal static float Unloaded(float x, float z,
        Dictionary<Vector2s, (WrittenGround.Vertex[]? changes, bool roads)>? saved = null,
        Func<Vector2, float>? finished = null)
    {
        if (WorldGenerator.instance is not { } world) return 0f;
        var at = new Vector3(x, 0f, z);
        Vector2s zone = ZoneSystem.GetZone(at);
        (WrittenGround.Vertex[]? changes, bool roads) its;
        if (saved == null || !saved.TryGetValue(zone, out its))
        {
            List<ZDO> compilers = RoadTerrainModifier.SavedTerrainCompilers(zone);
            its = compilers.Count == 0 ? (null, false)
                : (WrittenGround.Saved(compilers[0]), RoadTerrainModifier.CarriesCurrentRoads(zone, compilers[0].GetInt(RoadTerrainModifier.AppliedVersionHash)));
            if (saved != null) saved[zone] = its;
        }
        if (!its.roads && RoadSpatialGrid.TryGetRoadHeightWithin(new Vector2(x, z), RoadConstants.RoadWidth, out _))
        {
            float written = (finished ?? StructureGround.At(world, RoadRules.OfNetwork))(new Vector2(x, z));
            if (!float.IsNaN(written)) return written;
        }
        float ground = RoadNetworkGenerator.GroundBeforeRoads(x, z, world);
        return its.changes == null ? ground : ground + WrittenGround.ChangeAt(its.changes, at - ZoneSystem.GetZonePos(zone));
    }

    /// <summary>The ground now, for one look at it: a zone's saved terrain is read once for all its places.</summary>
    internal static Func<float, float, float> Now()
    {
        var saved = new Dictionary<Vector2s, (WrittenGround.Vertex[]? changes, bool roads)>();
        Func<Vector2, float>? finished = null;
        return (x, z) =>
        {
            if (IsLive(x, z, out float live)) return live;
            if (WorldGenerator.instance is not { } world) return 0f;
            return Unloaded(x, z, saved, finished ??= StructureGround.At(world, RoadRules.OfNetwork));
        };
    }

    /// <summary>The height of the ground now at <paramref name="at"/> alone.</summary>
    internal static float At(Vector2 at) => Now()(at.x, at.y);
}
