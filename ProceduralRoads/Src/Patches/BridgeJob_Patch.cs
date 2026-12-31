using HarmonyLib;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The server's hooks on the game's objects in a bridge job's corridor, wherever a player builds or demolishes: the game's
/// ZDO manager makes every object on the server as its data arrives (from the placing client, or the host's own), and
/// removes every object on the server as the destroying peer's removal is routed to everybody
/// (<c>ZDOMan.HandleDestroyedZDO</c>), whether or not the server has the object's GameObject loaded. Each tells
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
}
