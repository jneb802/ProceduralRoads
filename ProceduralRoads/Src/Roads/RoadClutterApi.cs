using System;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>
/// The versioned, reflection-safe Road Clutter &amp; Content Pack API for companion mods and content authors.
/// In v1, built-in and JSON packs use the audited inert vanilla prefab allowlist for full peer compatibility.
/// Exposes only reflection-safe flat scalar types and <see cref="IList{T}"/> with zero overloaded public method names.
/// Bind by reflection and check <see cref="ApiVersion"/>: any change to a member's meaning or signature changes the version.
/// </summary>
public static class RoadClutterApi
{
    /// <summary>1: initial road clutter content pack and diagnostics contract. Changes on any change of member meaning or signature.</summary>
    public const int ApiVersion = 1;

    /// <summary>The road network version (<see cref="RoadSpatialGrid.RoadNetworkVersion"/>) currently in hand.</summary>
    public static int NetworkVersion => RoadSpatialGrid.RoadNetworkVersion;

    /// <summary>Whether clutter is active and ready on this server/host (false when off or on clients).</summary>
    public static bool Ready => RoadClutterManager.Ready;

    /// <summary>Changes whenever pack registrations, active resolution, index, or clutter state change.</summary>
    public static int Revision => RoadClutterManager.Revision;

    /// <summary>
    /// Validates and registers a JSON road clutter pack under <paramref name="packGuid"/>.
    /// Returns false with an actionable <paramref name="reason"/> on schema/validation failure or duplicate ID.
    /// Register during plugin initialization; prefabs are resolved and frozen when the world's scene is ready.
    /// </summary>
    public static bool RegisterPack(string packGuid, string json, out string reason) =>
        RoadClutterCatalog.RegisterPackJson(packGuid, json, out reason, source: "api");

    /// <summary>Unregisters a registered pack. Takes effect on next world load or replan.</summary>
    public static bool UnregisterPack(string packGuid, out string reason) =>
        RoadClutterCatalog.UnregisterPack(packGuid, out reason);

    /// <summary>Returns all registered pack GUIDs in deterministic sorted order.</summary>
    public static IList<string> GetPackIds() => RoadClutterCatalog.GetPackIds();

    /// <summary>
    /// Returns validation and prefab-resolution status for <paramref name="packGuid"/>: active rule count, skipped rule count,
    /// and an actionable summary reason.
    /// </summary>
    public static bool TryGetPackStatus(string packGuid, out int rules, out int skipped, out string reason) =>
        RoadClutterCatalog.TryGetPackStatus(packGuid, out rules, out skipped, out reason);

    /// <summary>Returns server-side clutter statistics for diagnostics.</summary>
    public static bool TryGetStats(
        out bool enabled,
        out string density,
        out int packCount,
        out int activeRules,
        out int decidedZones,
        out int placedGroups,
        out int placedPieces)
    {
        RoadClutterConfig cfg = RoadClutterManager.EffectiveConfig();
        enabled = cfg.IsActive;
        density = cfg.EffectiveDensity.ToString();
        packCount = RoadClutterCatalog.GetPackIds().Count;
        activeRules = RoadClutterCatalog.ActiveRules.Count;
        decidedZones = RoadClutterState.DecidedZoneCount;
        placedGroups = RoadClutterState.TotalGroupCount;
        placedPieces = RoadClutterState.TotalPieceCount;
        return true;
    }

    /// <summary>Returns decided state and group/piece counts for one zone.</summary>
    public static bool TryGetZoneStats(int zoneX, int zoneZ, out bool decided, out int groupCount, out int pieceCount)
    {
        var zone = new Vector2s(zoneX, zoneZ);
        decided = RoadClutterState.IsZoneDecided(zone);
        List<ClutterGroupPlan> groups = RoadClutterState.GetGroupsInZone(zone);
        groupCount = groups.Count;
        int pieces = 0;
        for (int i = 0; i < groups.Count; i++)
            pieces += groups[i].Pieces.Count;
        pieceCount = pieces;
        return decided;
    }

    /// <summary>
    /// Server-only scoped cleanup of owned clutter pieces for <paramref name="packGuid"/> (empty/null clears all packs).
    /// Never removes bridge/stair pieces, player builds, or pieces in excluded zones.
    /// </summary>
    public static bool TryClearPackClutter(string packGuid, out int destroyed, out string reason)
    {
        destroyed = 0;
        if (!RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "clutter cleanup is server-only";
            return false;
        }
        if (RoadLifecycleManager.WorkersOwnWorld)
        {
            reason = "cannot clear clutter while road generation is running";
            return false;
        }
        destroyed = RoadClutterPlacement.ClearClutterPieces(packGuid);
        reason = "";
        return true;
    }
}
