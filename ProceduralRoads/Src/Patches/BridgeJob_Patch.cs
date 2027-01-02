using HarmonyLib;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The server's hooks on the game's objects in a bridge job's corridor, wherever a player builds or demolishes: the game's
/// ZDO manager makes every object on the server as its data arrives (from the placing client, or the host's own), and
/// removes every object on the server as the destroying peer's removal is routed to everybody
/// (<c>ZDOMan.HandleDestroyedZDO</c>), whether or not the server has the object's GameObject loaded; and the server applies a
/// zone's terrain to its loaded heightmap whenever that terrain changes (<c>TerrainComp.ApplyToHeightmap</c>: a player
/// raising or digging ground, on the server or on the client owning the zone, or the saved terrain loading). Each tells
/// <see cref="BridgeJobMonitor"/>; one zone lookup and nothing else outside every corridor or when no job exists.
/// </summary>
public static class BridgeJob_Patch
{
    [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.CreateNewZDO), typeof(ZDOID), typeof(Vector3), typeof(int))]
    public static class ZDOMan_CreateNewZDO_Patch
    {
        [HarmonyPostfix]
        public static void Postfix(Vector3 position)
        {
            if (!BridgeJobRegistry.HasActiveJobs || !RoadLifecycleManager.WritesTheNetwork) return;
            BridgeJobMonitor.NotifyPieceChange(position);
        }
    }

    [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.HandleDestroyedZDO))]
    public static class ZDOMan_HandleDestroyedZDO_Patch
    {
        /// <summary>Before the game drops the object: its position and its data are still there.</summary>
        [HarmonyPrefix]
        public static void Prefix(ZDOMan __instance, ZDOID uid)
        {
            if (!BridgeJobRegistry.HasActiveJobs || !RoadLifecycleManager.WritesTheNetwork) return;
            if (__instance.GetZDO(uid) is ZDO zdo)
                BridgeJobMonitor.NotifyZdoDestroyed(zdo);
        }
    }

    [HarmonyPatch(typeof(TerrainComp), nameof(TerrainComp.ApplyToHeightmap))]
    public static class TerrainComp_ApplyToHeightmap_Patch
    {
        /// <summary>After the zone's terrain (raised, dug or loaded from the save) is applied to its heightmap.</summary>
        [HarmonyPostfix]
        public static void Postfix(Heightmap hm)
        {
            if (!BridgeJobRegistry.HasActiveJobs || !RoadLifecycleManager.WritesTheNetwork || hm == null) return;
            BridgeJobMonitor.NotifyGroundChange(hm.transform.position);
        }
    }
}
