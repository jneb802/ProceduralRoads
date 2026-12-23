using System;
using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Server-side lifecycle manager for RoadClutter: lazy per-revision index building, first-generation zone reservation
/// (called from <see cref="RoadClearAreaManager.ForGeneration"/> before vegetation placement), and post-change
/// reconciliation (docs/OWNERS.md).
/// </summary>
public static class RoadClutterManager
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    private static readonly object s_gate = new();
    private static RoadClutterIndex? s_index;
    private static int s_indexedNetworkVersion = -1;
    private static int s_indexedBridgeJobsLinkRevision = -1;
    private static int s_indexedCatalogRevision = -1;
    private static int s_indexedTopologyRevision = -1;
    private static int s_revision;

    /// <summary>Whether clutter is active and ready on this server/host.</summary>
    public static bool Ready
    {
        get
        {
            if (!RoadLifecycleManager.HoldsTheNetwork || !RoadLifecycleManager.HasNetwork) return false;
            RoadClutterConfig cfg = EffectiveConfig();
            return cfg.IsActive;
        }
    }

    /// <summary>Changes whenever pack registry, index, or persisted clutter state changes.</summary>
    public static int Revision => unchecked(s_revision + RoadClutterCatalog.RegistryRevision + RoadClutterState.Revision);

    /// <summary>Current server-only clutter index (null when off or not yet built).</summary>
    public static RoadClutterIndex? CurrentIndex { get { lock (s_gate) return s_index; } }

    public static RoadClutterConfig EffectiveConfig() => RoadRules.OfNetwork.Clutter;

    /// <summary>Clears cached index and world state on world unload or full network reset.</summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            s_index = null;
            s_indexedNetworkVersion = -1;
            s_indexedBridgeJobsLinkRevision = -1;
            s_indexedCatalogRevision = -1;
            s_indexedTopologyRevision = -1;
            s_revision++;
        }
        RoadClutterCatalog.ResetWorldResolution();
        RoadClutterState.Reset();
    }

    /// <summary>Invalidates only the cached index (preserving persisted zone decisions).</summary>
    public static void InvalidateIndex()
    {
        lock (s_gate)
        {
            s_index = null;
            s_indexedNetworkVersion = -1;
            s_indexedBridgeJobsLinkRevision = -1;
            s_indexedTopologyRevision = -1;
            s_revision++;
        }
    }

    /// <summary>
    /// Ensures the clutter catalog is resolved and the per-revision road index is up to date.
    /// Skips indexing completely when clutter is off.
    /// </summary>
    public static RoadClutterIndex? EnsureIndex(RoadRules rules, WorldGenerator? world = null)
    {
        if (!rules.Clutter.IsActive)
        {
            lock (s_gate)
            {
                s_index = null;
            }
            return null;
        }

        RoadClutterBridgeJobs.EnsureSubscribed();
        int netVer = RoadSpatialGrid.RoadNetworkVersion;
        int bjRev = RoadClutterBridgeJobs.LinkRevision;
        int topoRev = RoadTopologyService.Revision;

        if (!RoadClutterCatalog.IsWorldResolved)
            RoadClutterCatalog.ResolveForWorld(rules.Clutter);

        int catRev = RoadClutterCatalog.RegistryRevision;

        lock (s_gate)
        {
            if (s_index != null
                && s_indexedNetworkVersion == netVer
                && s_indexedBridgeJobsLinkRevision == bjRev
                && s_indexedCatalogRevision == catRev
                && s_indexedTopologyRevision == topoRev)
                return s_index;
        }

        IReadOnlyList<ClutterRuleSpec> activeRules = RoadClutterCatalog.ActiveRules;
        bool needDistanceGraph = false;
        for (int i = 0; i < activeRules.Count; i++)
        {
            ClutterRuleSpec r = activeRules[i];
            if (r.SupportsSlot(ClutterSlotType.Intersection) || r.SupportsSlot(ClutterSlotType.Approach)
                || !string.IsNullOrEmpty(r.RequiresTarget) || r.Affinity != null)
            {
                needDistanceGraph = true;
                break;
            }
        }

        List<RoadSpatialGrid.LaidRoadRead> laidRoads = RoadSpatialGrid.ReadLaidRoads();
        IReadOnlyList<RoadCrossing> crossings = RoadNetworkGenerator.GetRoadCrossings();
        IReadOnlyList<StairRun> staircases = StairStructures.Runs;
        List<ClutterBridgeJobInfo> jobs = RoadClutterBridgeJobs.UncompletedSnapshot();
        List<RoadClutterIndex.LocationInput> locations = CollectReachedLocations(rules);
        IReadOnlyList<RoadTopology.ToggleableLink>? topologyLinks = RoadTopologyService.Current?.ToggleableLinks;

        RoadClutterIndex built = RoadClutterIndex.Build(
            netVer, bjRev, laidRoads, crossings, staircases, jobs, locations, needDistanceGraph, topologyLinks, topoRev);

        lock (s_gate)
        {
            s_index = built;
            s_indexedNetworkVersion = netVer;
            s_indexedBridgeJobsLinkRevision = bjRev;
            s_indexedCatalogRevision = catRev;
            s_indexedTopologyRevision = topoRev;
            s_revision++;
        }

        Log.LogDebug($"[CLUTTER] Indexed v{netVer}: {built.Sections.Count} sections, {built.Forks.Count} forks, {built.Destinations.Count} destinations, {built.Thresholds.Count} thresholds ({activeRules.Count} active rules)");
        return built;
    }

    /// <summary>
    /// First-generation reservation entry point called from <see cref="RoadClearAreaManager.ForGeneration"/>
    /// BEFORE <see cref="RoadClearAreaManager.AddRoadAreas"/> (docs/OWNERS.md).
    /// Only reserves clutter for a newly generated, non-excluded zone when clutter is active and roads exist.
    /// Never runs for already-decided zones, islands still waiting in the staged queue, or server bakes.
    /// </summary>
    public static void ReserveForNewZone(Vector2s zoneID, RoadRules rules)
    {
        if (!rules.Clutter.IsActive) return;
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.WritesTheNetwork) return;
        if (NetworkCutoff.Excludes(zoneID)) return;
        if (RoadClutterState.IsZoneDecided(zoneID)) return;
        Vector3 zoneCenter = ZoneSystem.GetZonePos(zoneID);
        if (StagedIslands.ManualRoadRefusalOn(new Vector2(zoneCenter.x, zoneCenter.z)) != null)
            return;

        WorldGenerator? world = WorldGenerator.instance;
        if (world == null) return;

        RoadClutterIndex? index = EnsureIndex(rules, world);
        if (index == null) return;

        IReadOnlyList<ClutterRuleSpec> activeRules = RoadClutterCatalog.ActiveRules;
        if (activeRules.Count == 0)
        {
            RoadClutterState.RecordZoneDecision(zoneID, Array.Empty<ClutterGroupPlan>());
            return;
        }

        // Finished ground via the one structure-ground owner (exact heightmap triangle mesh over FinishedGround).
        Func<Vector2, float> finishedAt = StructureGround.At(world, rules);
        float reservationReach = RoadClutterPlanner.ComputeMaxReservationReach(activeRules, rules.Clutter);
        int reservationZoneRadius = Mathf.Max(2, Mathf.CeilToInt(reservationReach / RoadConstants.ZoneSize) + 1);

        var ctx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = world.GetSeed(),
            Rules = rules,
            Config = rules.Clutter,
            Index = index,
            ActiveRules = activeRules,
            Crossings = RoadNetworkGenerator.GetRoadCrossings(),
            Staircases = StairStructures.Runs,
            UncompletedBridgeJobs = RoadClutterBridgeJobs.UncompletedSnapshot(),
            ExistingReservations = RoadClutterState.GetReservationsNearZone(zoneID, reservationZoneRadius),
            FinishedGroundAt = (wx, wz) => finishedAt(new Vector2(wx, wz)),
            BiomeAt = (x, z) => RoadBiome.At(world, x, z),
            OverlapsLocation = (pt, rad) => RoadLocationProtection.BlocksSegment(pt, pt, rad, default),
            HasNearbyStairPiece = (pt, reach) => StairStructures.PiecesNear(new Vector3(pt.x, 0f, pt.y), reach).Count > 0,
            HasNearbyStructurePiece = HasPlannedStructurePieceNear,
        };

        List<ClutterGroupPlan> planned = RoadClutterPlanner.PlanZone(zoneID, ctx);
        RoadClutterState.RecordZoneDecision(zoneID, planned);
    }

    internal static bool HasPlannedStructurePieceNear(Vector2 point, float reach)
    {
        float reachSq = reach * reach;
        Vector2s centerZone = ZoneSystem.GetZone(new Vector3(point.x, 0f, point.y));
        Vector3 zonePos = ZoneSystem.GetZonePos(centerZone);
        int minDx = (point.x - reach < zonePos.x - RoadConstants.HalfZoneSize) ? -1 : 0;
        int maxDx = (point.x + reach > zonePos.x + RoadConstants.HalfZoneSize) ? 1 : 0;
        int minDz = (point.y - reach < zonePos.z - RoadConstants.HalfZoneSize) ? -1 : 0;
        int maxDz = (point.y + reach > zonePos.z + RoadConstants.HalfZoneSize) ? 1 : 0;

        for (int dz = minDz; dz <= maxDz; dz++)
            for (int dx = minDx; dx <= maxDx; dx++)
            {
                List<StructurePiece>? plan = StructurePlans.PlanFor(new Vector2s(centerZone.x + dx, centerZone.y + dz));
                if (plan == null) continue;
                for (int i = 0; i < plan.Count; i++)
                {
                    Vector3 sp = plan[i].Position;
                    float ox = point.x - sp.x, oz = point.y - sp.z;
                    if (ox * ox + oz * oz < reachSq)
                        return true;
                }
            }
        return false;
    }

    /// <summary>
    /// Reconciles owned clutter after a road network change or regeneration:
    /// invalidates stale indexes, removes owned clutter ZDOs that now conflict with changed roads, stairs, crossings,
    /// planned structures, or closed bridge jobs, and leaves unrelated islands, player builds, and excluded zones intact.
    /// When <paramref name="changedZones"/> is supplied, scopes group checks to those zones (plus a 1-zone border halo).
    /// </summary>
    public static int ReconcileAfterNetworkChange(RoadRules rules, IReadOnlyCollection<Vector2s>? changedZones = null)
    {
        InvalidateIndex();
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HoldsTheNetwork) return 0;

        List<ClutterGroupPlan> groups;
        if (changedZones != null)
        {
            if (changedZones.Count == 0) return 0;
            var inspectZones = new HashSet<Vector2s>();
            foreach (Vector2s z in changedZones)
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                        inspectZones.Add(new Vector2s(z.x + dx, z.y + dz));
            groups = new List<ClutterGroupPlan>();
            foreach (Vector2s z in inspectZones)
                groups.AddRange(RoadClutterState.GetGroupsInZone(z));
        }
        else
        {
            groups = RoadClutterState.SnapshotAllGroups();
        }
        if (groups.Count == 0) return 0;

        int removedPieces = 0;
        float roadCorridor = RoadConstants.RoadWidth * 0.5f + RoadClutterPlanner.CorridorSafetyMarginMeters;
        IReadOnlyList<RoadCrossing> crossings = RoadNetworkGenerator.GetRoadCrossings();
        foreach (ClutterGroupPlan g in groups)
        {
            if (g.Retired || NetworkCutoff.Excludes(g.OwnerZone)) continue;

            bool conflict = false;
            // Retire temporary BridgeJob clutter once its bridge job is no longer open/claimed.
            if (g.SlotType == ClutterSlotType.BridgeJob && !string.IsNullOrEmpty(g.BridgeJobId))
            {
                if (!RoadClutterBridgeJobs.IsJobUncompleted(g.BridgeJobId))
                    conflict = true;
            }

            // Retire stale non-arch pieces that now conflict with changed roads, stairs, crossings, or planned structures.
            if (!conflict)
            {
                for (int i = 0; i < g.Pieces.Count; i++)
                {
                    ClutterPiecePlan p = g.Pieces[i];
                    if (p.Role == ClutterPieceRole.OverheadSpan) continue;
                    Vector2 p2 = new(p.Position.x, p.Position.z);

                    var near = RoadSpatialGrid.GetRoadPointsNearPosition(p.Position, roadCorridor + p.Radius);
                    for (int k = 0; k < near.Count; k++)
                    {
                        if (!near[k].Walked) continue;
                        float dist = Vector2.Distance(p2, near[k].p);
                        if (dist < near[k].w * 0.5f + RoadClutterPlanner.CorridorSafetyMarginMeters + p.Radius * 0.5f)
                        {
                            conflict = true;
                            break;
                        }
                    }
                    if (conflict) break;

                    if (RoadClutterPlanner.OverlapsCrossingEnvelope(p2, p.Radius, g.SlotType, crossings))
                    {
                        conflict = true;
                        break;
                    }

                    float stairPad = g.SlotType == ClutterSlotType.BridgeEntry ? 1.5f : 3.5f;
                    if (StairStructures.PiecesNear(p.Position, stairPad + p.Radius).Count > 0)
                    {
                        conflict = true;
                        break;
                    }

                    float structPad = g.SlotType == ClutterSlotType.BridgeEntry ? 1.25f : 2.5f;
                    if (HasPlannedStructurePieceNear(p2, p.Radius + structPad))
                    {
                        conflict = true;
                        break;
                    }
                }
            }

            if (conflict)
            {
                removedPieces += RoadClutterPlacement.ClearGroupPieces(g.GroupId, g.OwnerZone);
                RoadClutterState.RetireGroup(g.GroupId);
            }
        }

        if (removedPieces > 0)
            RoadNetworkPersistence.SaveClutter();

        return removedPieces;
    }

    /// <summary>Maximum distance (metres) from a reverted road point within which roadside clutter is considered anchored to it.</summary>
    internal const float RevertedFootprintRadiusMeters = 12f;

    /// <summary>
    /// Cleans up procedural clutter ZDOs and clutter state belonging to a <see cref="RoadNetworkCommitLog.TryRevertCommit"/>
    /// revert, while strictly preserving player-built objects (<see cref="PlayerChanges.IsPlayers"/>), surviving clutter on
    /// remaining roads in the same zone, and excluded zones (<see cref="NetworkCutoff.Excludes"/>). Invalidates and (when
    /// indexed and active) refreshes <see cref="CurrentIndex"/> cleanly (docs/OWNERS.md).
    /// </summary>
    internal static int OnCommitReverted(
        IReadOnlyCollection<Vector2s> revertedZones,
        IReadOnlyList<CellPointEntry> removedCellPoints,
        RoadRules rules)
    {
        bool hadIndex;
        lock (s_gate) hadIndex = s_index != null;
        InvalidateIndex();

        if (!RoadLifecycleManager.HoldsTheNetwork) return 0;

        var searchZones = new HashSet<Vector2s>();
        if (revertedZones != null)
            foreach (Vector2s z in revertedZones) searchZones.Add(z);

        var revertedWalkedPoints = new List<Vector2>();
        if (removedCellPoints != null)
        {
            for (int i = 0; i < removedCellPoints.Count; i++)
            {
                RoadSpatialGrid.RoadPoint rp = removedCellPoints[i].Point;
                searchZones.Add(ZoneSystem.GetZone(new Vector3(rp.p.x, rp.h, rp.p.y)));
                if (rp.Walked)
                    revertedWalkedPoints.Add(rp.p);
            }
        }

        var affectedGroupIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (Vector2s zone in searchZones)
        {
            if (NetworkCutoff.Excludes(zone)) continue;
            List<ClutterGroupPlan> groups = RoadClutterState.GetGroupsInZone(zone);
            for (int i = 0; i < groups.Count; i++)
            {
                ClutterGroupPlan g = groups[i];
                if (!g.Retired && IsGroupAffectedByRevert(g, revertedWalkedPoints))
                    affectedGroupIds.Add(g.GroupId);
            }
        }

        int destroyedZdos = RoadClutterPlacement.UndoClutterForRevertedZones(searchZones, affectedGroupIds, revertedWalkedPoints);

        int removedGroups = 0;
        bool stateTouched = false;
        foreach (Vector2s zone in searchZones)
        {
            if (NetworkCutoff.Excludes(zone)) continue;
            bool wasDecided = RoadClutterState.IsZoneDecided(zone);
            int removed = RoadClutterState.InvalidateRevertedZone(zone, affectedGroupIds);
            removedGroups += removed;
            if (removed > 0 || (wasDecided && !RoadClutterState.IsZoneDecided(zone)))
                stateTouched = true;
        }

        if (destroyedZdos > 0 || stateTouched)
            RoadNetworkPersistence.SaveClutter();

        if (rules.Clutter.IsActive && hadIndex)
            EnsureIndex(rules, WorldGenerator.instance);

        if (destroyedZdos > 0 || removedGroups > 0)
            Log.LogInfo($"[CLUTTER] road undo: destroyed {destroyedZdos} clutter ZDO(s), invalidated {removedGroups} clutter group(s) across {searchZones.Count} zone(s)");

        return destroyedZdos;
    }

    internal static bool IsGroupAffectedByRevert(ClutterGroupPlan group, IReadOnlyList<Vector2> revertedWalkedPoints)
    {
        if (revertedWalkedPoints == null || revertedWalkedPoints.Count == 0)
            return false;

        float distReverted = NearestPointDistance2D(new Vector2(group.Anchor.x, group.Anchor.z), revertedWalkedPoints);
        for (int i = 0; i < group.Pieces.Count; i++)
        {
            Vector3 pp = group.Pieces[i].Position;
            float pd = NearestPointDistance2D(new Vector2(pp.x, pp.z), revertedWalkedPoints);
            if (pd < distReverted) distReverted = pd;
        }

        if (distReverted > RevertedFootprintRadiusMeters)
            return false;

        float distSurviving = NearestSurvivingWalkedRoadDistance(group.Anchor, RevertedFootprintRadiusMeters);
        if (distSurviving > RevertedFootprintRadiusMeters)
            return true;

        // Junction signs and over-road arches adjacent to the reverted branch are invalidated even when the main road survives.
        if (group.SlotType == ClutterSlotType.Intersection
            || group.Category == ClutterCategory.Sign
            || group.Category == ClutterCategory.Arch)
            return true;

        return distReverted <= distSurviving + 1f;
    }

    internal static float NearestSurvivingWalkedRoadDistance(Vector3 position, float searchRadius)
    {
        List<RoadSpatialGrid.RoadPoint> near = RoadSpatialGrid.GetRoadPointsNearPosition(position, searchRadius);
        Vector2 p2 = new(position.x, position.z);
        float bestSq = float.PositiveInfinity;
        for (int i = 0; i < near.Count; i++)
        {
            if (!near[i].Walked) continue;
            float dSq = (near[i].p - p2).sqrMagnitude;
            if (dSq < bestSq) bestSq = dSq;
        }
        return float.IsPositiveInfinity(bestSq) ? float.PositiveInfinity : Mathf.Sqrt(bestSq);
    }

    internal static float NearestPointDistance2D(Vector2 pos, IReadOnlyList<Vector2> points)
    {
        float bestSq = float.PositiveInfinity;
        for (int i = 0; i < points.Count; i++)
        {
            float dSq = (points[i] - pos).sqrMagnitude;
            if (dSq < bestSq) bestSq = dSq;
        }
        return float.IsPositiveInfinity(bestSq) ? float.PositiveInfinity : Mathf.Sqrt(bestSq);
    }

    /// <summary>Retires temporary clutter tied to a specific BridgeJob when that job completes or is restored.</summary>
    public static int RetireBridgeJobClutter(string jobId)
    {
        if (string.IsNullOrEmpty(jobId)) return 0;
        int removed = 0;
        List<ClutterGroupPlan> groups = RoadClutterState.SnapshotAllGroups();
        foreach (ClutterGroupPlan g in groups)
        {
            if (g.Retired || !string.Equals(g.BridgeJobId, jobId, StringComparison.Ordinal))
                continue;
            removed += RoadClutterPlacement.ClearGroupPieces(g.GroupId, g.OwnerZone);
            RoadClutterState.RetireGroup(g.GroupId);
        }
        if (removed > 0) RoadNetworkPersistence.SaveClutter();
        return removed;
    }

    private static List<RoadClutterIndex.LocationInput> CollectReachedLocations(RoadRules rules)
    {
        var result = new List<RoadClutterIndex.LocationInput>();
        if (ZoneSystem.instance == null || ZoneSystem.instance.m_locationInstances == null)
            return result;

        foreach (ZoneSystem.LocationInstance inst in ZoneSystem.instance.m_locationInstances.Values)
        {
            if (inst.m_location == null) continue;
            string name = inst.m_location.m_prefabName ?? "";
            if (string.IsNullOrEmpty(name)) continue;
            if (!RoadNetworkGenerator.IsRoadLocation(name, rules)) continue;
            bool reached = RoadNetworkGenerator.Reached(inst.m_position, inst.m_location.m_exteriorRadius, rules, name);
            if (!reached) continue;
            bool required = RoadNetworkGenerator.IsRequiredLocation(name, rules);
            string group = ReadLocationGroup(inst.m_location);
            bool isPort = LocationRules.IsPortLocation(name, group);
            result.Add(new RoadClutterIndex.LocationInput(name, group, inst.m_position, inst.m_location.m_exteriorRadius, required, reached: true, isPort: isPort));
        }
        return result;
    }

    private static readonly System.Reflection.FieldInfo? s_zoneLocationGroupField =
        typeof(ZoneSystem.ZoneLocation).GetField("m_group", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);

    private static string ReadLocationGroup(ZoneSystem.ZoneLocation location)
    {
        if (s_zoneLocationGroupField == null) return "";
        return s_zoneLocationGroupField.GetValue(location) as string ?? "";
    }
}

/// <summary>
/// Emits reserved clutter batches on zone spawn using <see cref="StructurePlacement"/>'s live/ghost machinery with
/// separate ownership keys (<see cref="RoadClutterState.ClutterMarkerHash"/>), interruption reconciliation,
/// player-build vetoes, and scoped cleanup (docs/OWNERS.md).
/// </summary>
public static class RoadClutterPlacement
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    /// <summary>
    /// Called from <see cref="StructurePlacement.OnZoneSpawned"/> as a separate clutter batch so a road-only zone
    /// without a bridge plan still spawns its reserved clutter cleanly (docs/OWNERS.md).
    /// Finishes pending/interrupted groups; on fresh zone generation (<see cref="ZoneSystem.SpawnMode.Full"/> or
    /// <see cref="ZoneSystem.SpawnMode.Ghost"/>, such as after an Upgrade World <c>zones_reset</c>) when the zone has
    /// no live clutter ZDOs of its groups and no player pieces, resets completed non-retired groups once so they
    /// re-emit. Normal <see cref="ZoneSystem.SpawnMode.Client"/> reloads after player destruction never refill a group.
    /// </summary>
    public static int OnZoneSpawned(Vector2s zoneID, ZoneSystem.SpawnMode mode, RoadRules rules)
    {
        if (RoadLifecycleManager.WorkersOwnWorld) return 0;
        if (!RoadLifecycleManager.HoldsTheNetwork || ZNetScene.instance == null || ZDOMan.instance == null)
            return 0;
        if (NetworkCutoff.Excludes(zoneID))
            return 0;

        List<ClutterGroupPlan> groups = RoadClutterState.GetGroupsInZone(zoneID);
        if (groups.Count == 0) return 0;

        bool ghost = mode == ZoneSystem.SpawnMode.Ghost;
        bool regenerating = mode == ZoneSystem.SpawnMode.Full || mode == ZoneSystem.SpawnMode.Ghost;
        bool hasPending = false;
        bool hasCompleted = false;
        for (int i = 0; i < groups.Count; i++)
        {
            ClutterGroupPlan g = groups[i];
            if (g.Retired) continue;
            if (g.Completed) hasCompleted = true;
            else hasPending = true;
        }
        // Skip ZDO scanning completely on normal zone reloads when nothing is pending.
        if (!hasPending && !(regenerating && hasCompleted))
            return 0;

        int totalSpawned = 0;

        // Gather existing ZDOs in this zone once for interruption reconciliation, zone-reset check, and live player-piece veto.
        var zoneZdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(zoneID, zoneZdos, new HashSet<ZoneSystem.SectorIndex>());

        var existingClutterPieceKeys = new HashSet<string>(StringComparer.Ordinal);
        var existingClutterGroupIds = new HashSet<string>(StringComparer.Ordinal);
        var playerPiecePositions = new List<Vector2>();
        for (int i = 0; i < zoneZdos.Count; i++)
        {
            ZDO zdo = zoneZdos[i];
            if (PlayerChanges.IsPlayers(zdo))
            {
                Vector3 pp = zdo.GetPosition();
                playerPiecePositions.Add(new Vector2(pp.x, pp.z));
                continue;
            }
            if (zdo.GetInt(RoadClutterState.ClutterMarkerHash) == 1)
            {
                string key = zdo.GetString(RoadClutterState.ClutterPieceHash, "");
                if (key.Length > 0) existingClutterPieceKeys.Add(key);
                string gid = zdo.GetString(RoadClutterState.ClutterGroupHash, "");
                if (gid.Length > 0) existingClutterGroupIds.Add(gid);
            }
        }

        // Upgrade World zones_reset regeneration: Valheim calls SpawnZone with Full/Ghost only when the zone is not
        // in m_generatedZones (first generation or fresh regeneration after a zone reset, never normal Client reload).
        // If this decided zone has no live clutter ZDOs of its groups and no player pieces, re-emit completed groups once.
        if (regenerating
            && RoadClutterState.IsZoneDecided(zoneID)
            && playerPiecePositions.Count == 0
            && !AnyGroupHasLiveZdo(groups, existingClutterGroupIds)
            && hasCompleted)
        {
            if (RoadClutterState.ResetZoneForRegeneration(zoneID) > 0)
            {
                groups = RoadClutterState.GetGroupsInZone(zoneID);
                hasPending = true;
                Log.LogInfo($"[CLUTTER] zone {zoneID}: re-emitting clutter groups after zone reset");
            }
        }

        if (!hasPending)
            return 0;

        // Extend player-piece veto into neighboring zones in the 3x3 halo when any pending piece is near the zone border.
        GatherBorderNeighborPlayerPieces(zoneID, groups, playerPiecePositions);

        for (int i = 0; i < groups.Count; i++)
        {
            ClutterGroupPlan group = groups[i];
            if (group.Completed || group.Retired) continue;

            // Live veto 1: player-placed objects near any piece of this group (including cross-border neighbors).
            if (ConflictsWithPlayerPieces(group, playerPiecePositions))
            {
                ClearGroupPieces(group.GroupId, zoneID);
                RoadClutterState.RetireGroup(group.GroupId);
                continue;
            }

            // Live veto 2: preflight all prefabs in the pending group before emitting.
            bool missingPrefab = false;
            for (int p = 0; p < group.Pieces.Count; p++)
            {
                if (ZNetScene.instance.GetPrefab(group.Pieces[p].Prefab) == null)
                {
                    missingPrefab = true;
                    break;
                }
            }
            if (missingPrefab)
            {
                ClearGroupPieces(group.GroupId, zoneID);
                RoadClutterState.RetireGroup(group.GroupId);
                continue;
            }

            // Reconcile any pieces already emitted before an interruption by ClutterPieceHash, then emit the rest.
            bool groupFailed = false;
            for (int p = 0; p < group.Pieces.Count; p++)
            {
                ClutterPiecePlan piece = group.Pieces[p];
                if (existingClutterPieceKeys.Contains(piece.PieceKey))
                    continue;

                if (StructurePlacement.SpawnClutterPiece(group, piece, ghost))
                {
                    existingClutterPieceKeys.Add(piece.PieceKey);
                    totalSpawned++;
                }
                else
                {
                    groupFailed = true;
                    break;
                }
            }

            if (groupFailed)
            {
                // Unsafe/failed completion: remove only this unfinished group and retire the slot.
                ClearGroupPieces(group.GroupId, zoneID);
                RoadClutterState.RetireGroup(group.GroupId);
            }
            else
            {
                RoadClutterState.MarkGroupCompleted(group.GroupId);
            }
        }

        // State changes mark RoadClutterState.Dirty and flush at world save (RoadNetworkPersistence.WriteStructureRecords).
        if (totalSpawned > 0)
            Log.LogDebug($"[CLUTTER] zone {zoneID}: spawned {totalSpawned} clutter pieces");

        return totalSpawned;
    }

    private static void GatherBorderNeighborPlayerPieces(Vector2s zoneID, List<ClutterGroupPlan> groups, List<Vector2> playerPiecePositions)
    {
        Vector3 zoneCenter = ZoneSystem.GetZonePos(zoneID);
        bool needNegX = false, needPosX = false, needNegZ = false, needPosZ = false;
        for (int i = 0; i < groups.Count; i++)
        {
            ClutterGroupPlan g = groups[i];
            if (g.Completed || g.Retired) continue;
            for (int p = 0; p < g.Pieces.Count; p++)
            {
                ClutterPiecePlan piece = g.Pieces[p];
                float clear = piece.Radius + 1.5f;
                if (piece.Position.x - clear < zoneCenter.x - RoadConstants.HalfZoneSize) needNegX = true;
                if (piece.Position.x + clear > zoneCenter.x + RoadConstants.HalfZoneSize) needPosX = true;
                if (piece.Position.z - clear < zoneCenter.z - RoadConstants.HalfZoneSize) needNegZ = true;
                if (piece.Position.z + clear > zoneCenter.z + RoadConstants.HalfZoneSize) needPosZ = true;
            }
        }
        if (!needNegX && !needPosX && !needNegZ && !needPosZ) return;

        int minDx = needNegX ? -1 : 0;
        int maxDx = needPosX ? 1 : 0;
        int minDz = needNegZ ? -1 : 0;
        int maxDz = needPosZ ? 1 : 0;
        var neighborZdos = new List<ZDO>();
        for (int dz = minDz; dz <= maxDz; dz++)
            for (int dx = minDx; dx <= maxDx; dx++)
            {
                if (dx == 0 && dz == 0) continue;
                neighborZdos.Clear();
                ZDOMan.instance!.FindObjects(new Vector2s(zoneID.x + dx, zoneID.y + dz), neighborZdos, new HashSet<ZoneSystem.SectorIndex>());
                for (int k = 0; k < neighborZdos.Count; k++)
                {
                    if (!PlayerChanges.IsPlayers(neighborZdos[k])) continue;
                    Vector3 pp = neighborZdos[k].GetPosition();
                    playerPiecePositions.Add(new Vector2(pp.x, pp.z));
                }
            }
    }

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
        bool anyRetired = false;
        foreach (ClutterGroupPlan g in groups)
        {
            if (filterPack && !string.Equals(g.PackGuid, targetPack, StringComparison.Ordinal))
                continue;
            if (NetworkCutoff.Excludes(g.OwnerZone)) continue;
            if (RoadClutterState.RetireGroup(g.GroupId))
                anyRetired = true;
        }
        if (anyRetired || destroyed > 0)
            RoadNetworkPersistence.SaveClutter();

        return destroyed;
    }

    /// <summary>
    /// Pure ZDO filter for road-revert clutter undo: returns true ONLY for mod-owned procedural clutter ZDOs
    /// (<see cref="RoadClutterState.ClutterMarkerHash"/> == 1) belonging to <paramref name="affectedGroupIds"/> or orphaned
    /// on the reverted road footprint. Strictly returns false for every player-built piece (<see cref="PlayerChanges.IsPlayers"/>)
    /// and every non-clutter ZDO (bridges, stairs, vanilla props).
    /// </summary>
    internal static bool ShouldUndoClutterZdo(
        ZDO zdo,
        HashSet<string> affectedGroupIds,
        IReadOnlyList<Vector2> revertedWalkedPoints)
    {
        if (zdo == null) return false;
        if (PlayerChanges.IsPlayers(zdo)) return false;
        if (zdo.GetInt(RoadClutterState.ClutterMarkerHash) != 1) return false;

        string gid = zdo.GetString(RoadClutterState.ClutterGroupHash, "");
        if (gid.Length > 0 && affectedGroupIds.Contains(gid))
            return true;

        // Surviving tracked group in the same zone stays intact.
        if (gid.Length > 0 && RoadClutterState.HasActiveGroup(gid))
            return false;

        if (revertedWalkedPoints == null || revertedWalkedPoints.Count == 0)
            return false;

        Vector3 pos = zdo.GetPosition();
        float distReverted = RoadClutterManager.NearestPointDistance2D(new Vector2(pos.x, pos.z), revertedWalkedPoints);
        if (distReverted > RoadClutterManager.RevertedFootprintRadiusMeters)
            return false;

        float distSurviving = RoadClutterManager.NearestSurvivingWalkedRoadDistance(pos, RoadClutterManager.RevertedFootprintRadiusMeters);
        if (distSurviving > RoadClutterManager.RevertedFootprintRadiusMeters)
            return true;

        return distReverted <= distSurviving + 1f;
    }

    /// <summary>
    /// Destroys ONLY procedural clutter ZDOs belonging to a reverted road commit across <paramref name="searchZones"/>
    /// while strictly preserving player-built pieces (<see cref="PlayerChanges.IsPlayers"/>) and excluded zones
    /// (<see cref="NetworkCutoff.Excludes"/>).
    /// </summary>
    internal static int UndoClutterForRevertedZones(
        IReadOnlyCollection<Vector2s> searchZones,
        HashSet<string> affectedGroupIds,
        IReadOnlyList<Vector2> revertedWalkedPoints)
    {
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HoldsTheNetwork
            || ZDOMan.instance == null || ZNetScene.instance == null)
            return 0;

        var toDestroy = new List<ZDO>();
        var seenIds = new HashSet<ZDOID>();
        var zoneZdos = new List<ZDO>();
        foreach (Vector2s zone in searchZones)
        {
            if (NetworkCutoff.Excludes(zone)) continue;
            zoneZdos.Clear();
            ZDOMan.instance.FindObjects(zone, zoneZdos, new HashSet<ZoneSystem.SectorIndex>());
            for (int i = 0; i < zoneZdos.Count; i++)
            {
                ZDO zdo = zoneZdos[i];
                if (ShouldUndoClutterZdo(zdo, affectedGroupIds, revertedWalkedPoints) && seenIds.Add(zdo.m_uid))
                    toDestroy.Add(zdo);
            }
        }

        for (int i = 0; i < toDestroy.Count; i++)
            StructurePlacement.Destroy(toDestroy[i]);

        return toDestroy.Count;
    }

    /// <summary>Destroys owned clutter ZDOs belonging to a single group in <paramref name="zone"/>.</summary>
    internal static int ClearGroupPieces(string groupId, Vector2s zone)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || ZDOMan.instance == null || ZNetScene.instance == null)
            return 0;
        if (NetworkCutoff.Excludes(zone)) return 0;

        var zdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
        int destroyed = 0;
        for (int i = 0; i < zdos.Count; i++)
        {
            ZDO zdo = zdos[i];
            if (zdo.GetInt(RoadClutterState.ClutterMarkerHash) != 1 || PlayerChanges.IsPlayers(zdo))
                continue;
            if (!string.Equals(zdo.GetString(RoadClutterState.ClutterGroupHash, ""), groupId, StringComparison.Ordinal))
                continue;
            StructurePlacement.Destroy(zdo);
            destroyed++;
        }
        return destroyed;
    }

    private static bool AnyGroupHasLiveZdo(List<ClutterGroupPlan> groups, HashSet<string> existingClutterGroupIds)
    {
        if (existingClutterGroupIds.Count == 0) return false;
        for (int i = 0; i < groups.Count; i++)
            if (existingClutterGroupIds.Contains(groups[i].GroupId))
                return true;
        return false;
    }

    private static bool ConflictsWithPlayerPieces(ClutterGroupPlan group, List<Vector2> playerPositions)
    {
        if (playerPositions.Count == 0) return false;
        for (int p = 0; p < group.Pieces.Count; p++)
        {
            ClutterPiecePlan piece = group.Pieces[p];
            float clear = piece.Radius + 1.5f;
            float clearSq = clear * clear;
            Vector2 pos = new(piece.Position.x, piece.Position.z);
            for (int j = 0; j < playerPositions.Count; j++)
                if ((playerPositions[j] - pos).sqrMagnitude < clearSq)
                    return true;
        }
        return false;
    }
}
