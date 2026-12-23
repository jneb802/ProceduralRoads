using HarmonyLib;

namespace ProceduralRoads;

/// <summary>
/// Lightweight server-side piece hooks that notify <see cref="BridgeJobMonitor"/> when a piece is placed or
/// destroyed inside a bridge job's corridor (zero work when outside every corridor or when bridge jobs are off).
/// Dedicated-server remote builds are additionally covered by <see cref="BridgeJobMonitor.Tick"/>.
/// </summary>
public static class BridgeJob_Patch
{
    [HarmonyPatch(typeof(Piece), nameof(Piece.OnPlaced))]
    public static class Piece_OnPlaced_Patch
    {
        [HarmonyPostfix]
        public static void Postfix(Piece __instance)
        {
            if (!BridgeJobRegistry.HasActiveJobs || !RoadLifecycleManager.WritesTheNetwork
                || ZNetScene.instance == null || ZNet.instance == null || __instance == null)
                return;
            BridgeJobMonitor.NotifyPieceChange(__instance.transform.position);
        }
    }

    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.OnDestroy))]
    public static class WearNTear_OnDestroy_Patch
    {
        [HarmonyPostfix]
        public static void Postfix(WearNTear __instance)
        {
            if (!BridgeJobRegistry.HasActiveJobs || !RoadLifecycleManager.WritesTheNetwork
                || ZNetScene.instance == null || ZNet.instance == null || __instance == null)
                return;
            BridgeJobMonitor.NotifyPieceChange(__instance.transform.position);
        }
    }
}
