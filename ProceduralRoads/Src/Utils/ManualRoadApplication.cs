using System;
using HarmonyLib;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Structure pieces appended to the network (a manual road's bridges and staircases) reach the zones the
/// server has loaded: a few each frame, and every 2 s where none could go out, since a zone's owner may not be ready yet. An appended road's
/// terrain is written into the loaded zones by its command at once, through each compiler's own write
/// (RoadTerrainModifier.ApplyAdditionsToLoadedZones), and a zone it could not write then is the sweep's
/// (RoadTerrainModifier.SweepUnstamped), as every road's is. Only the server writes; a client
/// holds no network.</summary>
public static class ManualRoadApplication
{
    private static float nextRetry;

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.Update))]
    private static class RetryLocalApplication
    {
        private static void Postfix()
        {
            if (RoadLifecycleManager.IsGenerating || RoadLifecycleManager.LoadingNetwork || !RoadLifecycleManager.HoldsTheNetwork) return;
            if (StructureAppendQueue.Count == 0 || Time.realtimeSinceStartup < nextRetry) return;
            int owed = StructureAppendQueue.TotalPendingPieces();
            nextRetry = Time.realtimeSinceStartup + 2f;
            try
            {
                StructurePlacement.ApplyPendingAppends(16, maxBudgetMs: 4.0);
                // On to the next frame while pieces go out; a retry only where none could.
                if (StructureAppendQueue.TotalPendingPieces() < owed) nextRetry = 0f;
            }
            catch (Exception ex) { ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"Manual road application remains pending: {ex.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.Start))]
    private static class ResetOnStart
    {
        private static void Postfix() => nextRetry = 0;
    }
}
