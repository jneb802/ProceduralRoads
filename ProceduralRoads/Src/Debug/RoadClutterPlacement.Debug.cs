using System;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>Dev only: the road_clutter console command's cleanup.</summary>
public static partial class RoadClutterPlacement
{
    /// <summary>
    /// Scoped cleanup of owned clutter ZDOs (<see cref="RoadClutterState.ClutterMarkerHash"/> == 1), optionally
    /// restricted to one <paramref name="packGuid"/> (docs/OWNERS.md).
    /// Never touches bridge/stair pieces (<see cref="StructurePlans.MarkerHash"/>), player builds
    /// (<see cref="PlayerChanges.IsPlayers"/>), or excluded zones (<see cref="NetworkCutoff.Excludes"/>).
    /// </summary>
    public static int ClearClutterPieces(string? packGuid = null)
    {
        if (RoadLifecycleManager.WorkersOwnWorld) return 0;
        if (!RoadLifecycleManager.HoldsTheNetwork || ZDOMan.instance == null || ZNetScene.instance == null)
            return 0;

        bool filterPack = !string.IsNullOrWhiteSpace(packGuid);
        string targetPack = filterPack ? packGuid!.Trim() : "";

        var toDestroy = new List<ZDO>();
        foreach (var kv in ZDOMan.instance.m_objectsByID)
        {
            ZDO zdo = kv.Value;
            if (zdo.GetInt(RoadClutterState.ClutterMarkerHash) != 1) continue;
            if (PlayerChanges.IsPlayers(zdo)) continue;
            Vector2s zone = ZoneSystem.GetZone(zdo.GetPosition());
            if (NetworkCutoff.Excludes(zone)) continue;
            if (filterPack && !string.Equals(zdo.GetString(RoadClutterState.ClutterPackHash, ""), targetPack, StringComparison.Ordinal))
                continue;
            toDestroy.Add(zdo);
        }

        int destroyed = 0;
        for (int i = 0; i < toDestroy.Count; i++)
        {
            StructurePlacement.Destroy(toDestroy[i]);
            destroyed++;
        }

        // Retire matching tracked groups in persisted state so they are not re-emitted.
        List<ClutterGroupPlan> groups = RoadClutterState.SnapshotAllGroups();
        foreach (ClutterGroupPlan g in groups)
        {
            if (filterPack && !string.Equals(g.PackGuid, targetPack, StringComparison.Ordinal))
                continue;
            if (NetworkCutoff.Excludes(g.OwnerZone)) continue;
            RoadClutterState.RetireGroup(g.GroupId);
        }

        return destroyed;
    }
}
