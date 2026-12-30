using HarmonyLib;

namespace ProceduralRoads;

/// <summary>
/// Harmony patches for ZDOMan to handle road data persistence.
/// </summary>
public static class ZDOMan_Patch
{
    [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.PrepareSave))]
    public static class ZDOMan_PrepareSave_Patch
    {
        [HarmonyPrefix]
        public static void Prefix()
        {
            // Must run BEFORE PrepareSave clones ZDO data, otherwise our changes won't be saved
            RoadLifecycleManager.OnPrepareSave();
        }
    }

    [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.RPC_ZDOData))]
    public static class ZDOMan_RPC_ZDOData_Patch
    {
        [HarmonyPostfix]
        public static void Postfix(ZDOMan __instance, ZRpc rpc)
        {
            if (!RoadLifecycleManager.HoldsTheNetwork) return;
            // Valheim's RPC_ZDOData resurrects an in-flight ZDO that is already in m_deadZDOs and only queues
            // DestroyZDO(zdo) for the next ZDOMan.Update(). Flush immediately so dead ZDOs never linger in m_objectsByID.
            if (ZRoutedRpc.instance != null && __instance.m_destroySendList.Count > 0)
                __instance.SendDestroyed();
        }
    }
}
