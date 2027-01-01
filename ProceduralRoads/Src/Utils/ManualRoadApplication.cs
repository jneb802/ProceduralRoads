using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>A road added to the standing network (ManualRoads.Commit: an admin's or a player's) put into the zones loaded here, a
/// little each frame: one zone's terrain and clearing, nearest the player first, and a few of its bridges' and staircases' pieces;
/// every 2 s where no piece could go out, since a zone's owner may not be ready yet. The one owner of how much goes out a frame.
/// A zone not loaded, or that could not be written then, is the bake's and the sweep's (RoadTerrainModifier.SweepUnstamped), as
/// every road's is. Only the server writes; a client holds no network.</summary>
public static class ManualRoadApplication
{
    private const int PiecesAFrame = 16;
    private const double PiecesMs = 4.0;

    /// <summary>A loaded zone's trees, bushes and rocks cleared from its new road (ServerTerrainBake.ClearLoadedZone; the plugin sets it).</summary>
    internal static Action<Vector2s>? ClearZone;

    private static float nextRetry;
    private static readonly Queue<Vector2s> s_zones = new();
    private static readonly HashSet<Vector2s> s_waiting = new();
    private static int s_zonesDone, s_zonesTotal, s_piecesTotal;
    /// <summary>The zones asked since a piece last went out.</summary>
    private static int s_piecesHeld;

    /// <summary>Whether a road added is still going out. Pieces no zone can put out now (a prefab missing, a zone the network may not
    /// write) stay owed and are tried on, but no one waits for them.</summary>
    internal static bool Active => s_zones.Count > 0 || s_piecesTotal > 0;
    /// <summary>The loaded zones written, of those the roads added reach.</summary>
    internal static (int Applied, int Total) Terrain => (s_zonesDone, s_zonesTotal);
    /// <summary>The pieces out, of those owed since the roads were added.</summary>
    internal static (int Applied, int Total, bool Active) Pieces =>
        (Math.Max(0, s_piecesTotal - StructureAppendQueue.TotalPendingPieces()), s_piecesTotal, s_piecesTotal > 0);

    /// <summary>A road joined the network, reaching <paramref name="zones"/>: it goes out from the next frame on. Main thread.</summary>
    internal static void Joined(ICollection<Vector2s> zones)
    {
        if (s_zones.Count == 0) s_zonesDone = s_zonesTotal = 0;
        Vector3 from = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
        var loaded = new List<(Vector2s zone, float distance)>();
        foreach (Heightmap hm in Heightmap.GetAllHeightmaps())
        {
            if (hm == null) continue;
            Vector2s zone = ZoneSystem.GetZone(hm.transform.position);
            if (!zones.Contains(zone) || !s_waiting.Add(zone)) continue;
            float dx = hm.transform.position.x - from.x, dz = hm.transform.position.z - from.z;
            loaded.Add((zone, dx * dx + dz * dz));
        }
        loaded.Sort((a, b) => a.distance.CompareTo(b.distance));
        foreach (var (zone, _) in loaded) s_zones.Enqueue(zone);
        s_zonesTotal += loaded.Count;
        int owed = StructureAppendQueue.TotalPendingPieces();
        if (owed > 0) s_piecesTotal = Math.Max(s_piecesTotal, owed);
        nextRetry = 0f;
        s_piecesHeld = 0;
    }

    /// <summary>Writes additions to every currently loaded zone immediately (used by staged island publish and the developer stair gallery),
    /// and optionally spawns loaded structures under <paramref name="spawnStructures"/>.</summary>
    internal static void ApplyLoadedZonesNow(RoadRules? spawnStructures = null)
    {
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        if (spawnStructures != null)
            StructurePlacement.SpawnInLoadedZones(spawnStructures);
    }

    internal static void Reset()
    {
        s_zones.Clear(); s_waiting.Clear();
        s_zonesDone = s_zonesTotal = s_piecesTotal = s_piecesHeld = 0;
        nextRetry = 0f;
    }

    /// <summary>A frame's share of what is still to go out. Main thread.</summary>
    internal static void Tick()
    {
        if (RoadLifecycleManager.IsGenerating || RoadLifecycleManager.LoadingNetwork || !RoadLifecycleManager.HoldsTheNetwork) return;
        WriteAZone();
        PutPiecesOut();
    }

    private static void WriteAZone()
    {
        if (s_zones.Count == 0) return;
        Vector2s zone = s_zones.Dequeue();
        s_waiting.Remove(zone);
        s_zonesDone++;
        RoadTerrainModifier.ApplyAdditionsTo(zone, TerrainComp.FindTerrainCompiler(ZoneSystem.GetZonePos(zone)));
        ClearZone?.Invoke(zone);
    }

    private static void PutPiecesOut()
    {
        int owed = StructureAppendQueue.TotalPendingPieces();
        if (owed == 0) s_piecesTotal = 0;
        if (StructureAppendQueue.Count == 0 || Time.realtimeSinceStartup < nextRetry) return;
        nextRetry = Time.realtimeSinceStartup + 2f;
        try
        {
            StructurePlacement.ApplyPendingAppends(PiecesAFrame, PiecesMs);
            // On to the next frame while pieces go out; a retry only where none could.
            if (StructureAppendQueue.TotalPendingPieces() < owed) { nextRetry = 0f; s_piecesHeld = 0; return; }
        }
        catch (Exception ex) { ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"Manual road application remains pending: {ex.Message}"); }
        // One zone a call: each has been asked, and put none out.
        if (++s_piecesHeld >= StructureAppendQueue.Count) s_piecesTotal = 0;
    }

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.Update))]
    private static class EachFrame
    {
        private static void Postfix() => Tick();
    }

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.Start))]
    private static class ResetOnStart
    {
        private static void Postfix() => Reset();
    }
}
