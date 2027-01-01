using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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
    /// <summary>The last index built; the planner reads it only while it is the current inputs' (<see cref="IndexKey"/>).</summary>
    private static RoadClutterIndex? s_index;
    private static IndexKey s_indexedKey;
    /// <summary>The index being built off the main thread, and the inputs it is built for.</summary>
    private static Task<RoadClutterIndex>? s_building;
    private static IndexKey s_buildingKey;
    /// <summary>Counts every drop of the index (<see cref="InvalidateIndex"/>): part of its key, so a dropped index is never read.</summary>
    private static int s_dropped;
    /// <summary>The bids of the current index, kept across zones (<see cref="RoadClutterPlanner.BidBook"/>).</summary>
    private static RoadClutterPlanner.BidBook? s_bids;
    private static int s_revision;

    /// <summary>Zones whose first-generation reservation arrived before the background index finished building.</summary>
    private static readonly Queue<Vector2s> s_deferredZones = new();
    private static readonly HashSet<Vector2s> s_deferredZoneSet = new();
    private const int MaxDeferredZones = 512;
    private const int MaxDeferredZonesPerTick = 4;

    // Session-scoped bounded StructureGround cache shared across consecutive main-thread ReserveForNewZone calls so
    // crossing from zone A -> zone B reuses neighbor ZonePoints and finished vertex heights instead of recomputing
    // 10-20 zone earthwork grids on every road zone crossing. Reset on world unload, index invalidation, a network version
    // change, or after MaxCachedGroundUses planned zones.
    private static Func<Vector2, float>? s_cachedFinishedGround;
    private static WorldGenerator? s_cachedGroundWorld;
    private static int s_cachedGroundNetVer = -1;
    private static int s_cachedGroundUses;
    private const int MaxCachedGroundUses = 256;

    /// <summary>What an index is built from: the network's version, the bridge jobs' revision, the catalog's revision, and
    /// the drops since the session began.</summary>
    private readonly record struct IndexKey(int Network, int BridgeJobs, int Catalog, int Dropped);

    /// <summary>The index's inputs, copied on the main thread (the grid, the registries and the catalog are the game's);
    /// <see cref="Build"/> reads only them, so it runs on any thread.</summary>
    internal sealed class IndexInputs
    {
        public int NetworkVersion { get; init; }
        public int BridgeJobsRevision { get; init; }
        public List<RoadSpatialGrid.LaidRoadRead> LaidRoads { get; init; } = new();
        public List<RoadCrossing> Crossings { get; init; } = new();
        public List<StairRun> Staircases { get; init; } = new();
        public List<ClutterBridgeJobInfo> BridgeJobs { get; init; } = new();
        public bool BuildForks { get; init; }

        public RoadClutterIndex Build() =>
            RoadClutterIndex.Build(NetworkVersion, BridgeJobsRevision, LaidRoads, Crossings, Staircases, BridgeJobs, BuildForks);
    }

#if ROADS_TESTS
    /// <summary>Tests: told the thread each background build runs on.</summary>
    internal static Action<int>? BuildThreadForTests;
#endif

    /// <summary>Builds <paramref name="inputs"/>' index on a worker thread.</summary>
    internal static Task<RoadClutterIndex> BuildInBackground(IndexInputs inputs) => Task.Run(() =>
    {
#if ROADS_TESTS
        BuildThreadForTests?.Invoke(Environment.CurrentManagedThreadId);
#endif
        return inputs.Build();
    });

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

    /// <summary>The server-only clutter index of the current inputs; null when clutter is off or it is not built yet.</summary>
    public static RoadClutterIndex? CurrentIndex
    {
        get
        {
            IndexKey key = CurrentKey();
            lock (s_gate) return s_index != null && s_indexedKey == key ? s_index : null;
        }
    }

    public static RoadClutterConfig EffectiveConfig() => RoadRules.OfNetwork.Clutter;

    /// <summary>Number of zones currently queued waiting for the background clutter index to finish building.</summary>
    internal static int DeferredZoneCount { get { lock (s_gate) return s_deferredZones.Count; } }

    /// <summary>Clears cached index and world state on world unload or full network reset.</summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            s_index = null;
            s_building = null;
            s_bids = null;
            s_dropped++;
            s_deferredZones.Clear();
            s_deferredZoneSet.Clear();
            s_cachedFinishedGround = null;
            s_cachedGroundWorld = null;
            s_cachedGroundNetVer = -1;
            s_cachedGroundUses = 0;
            s_revision++;
        }
        RoadClutterCatalog.ResetWorldResolution();
        RoadClutterState.Reset();
    }

    /// <summary>Drops the index (preserving persisted zone decisions): the next one is built from the inputs as they are then.</summary>
    public static void InvalidateIndex()
    {
        lock (s_gate)
        {
            s_dropped++;
            s_bids = null;
            s_cachedFinishedGround = null;
            s_cachedGroundWorld = null;
            s_cachedGroundNetVer = -1;
            s_cachedGroundUses = 0;
            s_revision++;
        }
    }

    private static Func<Vector2, float> GetOrCreateFinishedGround(WorldGenerator world, RoadRules rules)
    {
        int netVer = RoadSpatialGrid.RoadNetworkVersion;
        if (s_cachedFinishedGround == null
            || !ReferenceEquals(s_cachedGroundWorld, world)
            || s_cachedGroundNetVer != netVer
            || s_cachedGroundUses >= MaxCachedGroundUses)
        {
            s_cachedFinishedGround = StructureGround.At(world, rules);
            s_cachedGroundWorld = world;
            s_cachedGroundNetVer = netVer;
            s_cachedGroundUses = 0;
        }
        s_cachedGroundUses++;
        return s_cachedFinishedGround;
    }

    private static IndexKey CurrentKey()
    {
        lock (s_gate)
            return new IndexKey(RoadSpatialGrid.RoadNetworkVersion, RoadClutterBridgeJobs.LinkRevision, RoadClutterCatalog.RegistryRevision, s_dropped);
    }

    /// <summary>Starts building the clutter index in the background immediately once the network is available,
    /// without waiting for <see cref="RoadLifecycleManager.HoldsTheWorld"/> to clear in <see cref="Tick"/>.</summary>
    internal static void PrewarmIndex(RoadRules rules)
    {
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HoldsTheNetwork || !RoadLifecycleManager.HasNetwork)
            return;
        if (!rules.Clutter.IsActive || !RoadNetworkPersistence.ClutterMayBeAdded)
            return;
        if (CurrentIndex != null)
            return;
        Start(rules);
    }

    /// <summary>Called once a frame (ProceduralRoadsPlugin.Update): publishes a finished background build, drains
    /// deferred zones once the index is ready, and starts a build for the current inputs once the network is settled
    /// (no generation, load or manual road holds the world), so a zone generated after it finds its index built.</summary>
    internal static void Tick()
    {
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HoldsTheNetwork || !RoadLifecycleManager.HasNetwork) return;
        RoadRules rules = RoadRules.OfNetwork;
        if (!rules.Clutter.IsActive || !RoadNetworkPersistence.ClutterMayBeAdded) return;
        Task<RoadClutterIndex>? building;
        lock (s_gate) building = s_building;
        if (building != null)
        {
            if (!building.IsCompleted) return;
            Publish(building);
        }
        if (CurrentIndex != null)
        {
            DrainDeferredZones(rules);
            return;
        }
        if (RoadLifecycleManager.HoldsTheWorld) return;
        Start(rules);
    }

    /// <summary>
    /// Plans up to <paramref name="maxPerTick"/> zones whose reservation was deferred while the background index was
    /// building, and triggers clutter spawning for any of those zones that Valheim has already generated.
    /// </summary>
    internal static int DrainDeferredZones(RoadRules rules, int maxPerTick = MaxDeferredZonesPerTick)
    {
        if (maxPerTick <= 0 || CurrentIndex == null) return 0;
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.WritesTheNetwork) return 0;
        if (!rules.Clutter.IsActive || !RoadNetworkPersistence.ClutterMayBeAdded) return 0;
        if (WorldGenerator.instance == null) return 0;

        int drained = 0;
        while (drained < maxPerTick && CurrentIndex != null)
        {
            Vector2s zoneID;
            lock (s_gate)
            {
                if (s_deferredZones.Count == 0) break;
                zoneID = s_deferredZones.Dequeue();
                s_deferredZoneSet.Remove(zoneID);
            }

            if (RoadClutterState.IsZoneDecided(zoneID) || NetworkCutoff.Excludes(zoneID))
                continue;

            ReserveForNewZone(zoneID, rules);
            if (!RoadClutterState.IsZoneDecided(zoneID))
                continue;

            drained++;
            if (ZoneSystem.instance != null && ZoneSystem.instance.IsZoneGenerated(zoneID))
                RoadClutterPlacement.OnZoneSpawned(zoneID, ZoneSystem.SpawnMode.Ghost, rules);
        }
        return drained;
    }

    /// <summary>Starts the index of the current inputs off the main thread, unless it is being built already.</summary>
    private static void Start(RoadRules rules)
    {
        if (!RoadClutterCatalog.IsWorldResolved)
            RoadClutterCatalog.ResolveForWorld(rules.Clutter);
        IndexKey key = CurrentKey();
        lock (s_gate)
            if (s_building != null && s_buildingKey == key) return;

        IReadOnlyList<ClutterRuleSpec> activeRules = RoadClutterCatalog.ActiveRules;
        bool needForks = false;
        for (int i = 0; i < activeRules.Count && !needForks; i++)
            needForks = activeRules[i].SupportsSlot(ClutterSlotType.Intersection);
        var inputs = new IndexInputs
        {
            NetworkVersion = key.Network,
            BridgeJobsRevision = key.BridgeJobs,
            LaidRoads = RoadSpatialGrid.ReadLaidRoads(),
            Crossings = new List<RoadCrossing>(RoadNetworkGenerator.GetRoadCrossings()),
            Staircases = new List<StairRun>(StairStructures.Runs),
            BridgeJobs = RoadClutterBridgeJobs.UncompletedSnapshot(),
            BuildForks = needForks,
        };
        Task<RoadClutterIndex> task = BuildInBackground(inputs);
        lock (s_gate)
        {
            s_building = task;
            s_buildingKey = key;
        }
    }

    /// <summary>Takes a finished build as the index, where it is still of the current inputs; a build that failed is logged and
    /// built again.</summary>
    private static RoadClutterIndex? Publish(Task<RoadClutterIndex> done)
    {
        IndexKey key;
        lock (s_gate)
        {
            if (!ReferenceEquals(s_building, done)) return null;
            s_building = null;
            key = s_buildingKey;
        }
        if (done.IsFaulted || done.IsCanceled)
        {
            Log.LogError("[CLUTTER] The road clutter index could not be built: " + done.Exception?.GetBaseException().Message);
            return null;
        }
        RoadClutterIndex built = done.Result;
        lock (s_gate)
        {
            s_index = built;
            s_indexedKey = key;
            s_bids = null;
            s_revision++;
        }
        DevBuild.Say($"[CLUTTER] Indexed v{built.NetworkVersion}: {built.Sections.Count} sections, {built.Forks.Count} forks, {built.Thresholds.Count} thresholds ({RoadClutterCatalog.ActiveRules.Count} active rules)");
        return key == CurrentKey() ? built : null;
    }

    /// <summary>
    /// The clutter index of the current inputs (docs/OWNERS.md), the catalog resolved: the one built, else the background
    /// build of these inputs waited for (<see cref="Tick"/> starts it as the network settles), else built now. Never an index
    /// of older inputs. Null when clutter is off.
    /// </summary>
    public static RoadClutterIndex? EnsureIndex(RoadRules rules, WorldGenerator? world = null)
    {
        if (!rules.Clutter.IsActive)
            return null;
        if (!RoadClutterCatalog.IsWorldResolved)
            RoadClutterCatalog.ResolveForWorld(rules.Clutter);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            RoadClutterIndex? current = CurrentIndex;
            if (current != null) return current;
            Start(rules);
            Task<RoadClutterIndex>? building;
            lock (s_gate) building = s_building;
            if (building == null) continue;
            try { building.Wait(); }
            catch (AggregateException) { } // Publish logs a failed build.
            RoadClutterIndex? published = Publish(building);
            if (published != null) return published;
        }
        return CurrentIndex;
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
        if (!RoadNetworkPersistence.ClutterMayBeAdded) return;
        if (NetworkCutoff.Excludes(zoneID)) return;
        if (RoadClutterState.IsZoneDecided(zoneID)) return;
        Vector3 zoneCenter = ZoneSystem.GetZonePos(zoneID);
        if (StagedIslands.ManualRoadRefusalOn(new Vector2(zoneCenter.x, zoneCenter.z)) != null)
            return;

        WorldGenerator? world = WorldGenerator.instance;
        if (world == null) return;

        // Non-blocking: if the index is not ready yet, start building in the background and defer this zone
        // for Tick() / DrainDeferredZones() rather than stalling the main thread during zone generation.
        RoadClutterIndex? index = CurrentIndex;
        if (index == null)
        {
            Start(rules);
            lock (s_gate)
            {
                if (s_deferredZones.Count < MaxDeferredZones && s_deferredZoneSet.Add(zoneID))
                    s_deferredZones.Enqueue(zoneID);
            }
            return;
        }

        // Timed from here: index is ready, so this measures per-zone planning only.
        long started = DevBuild.Began;

        IReadOnlyList<ClutterRuleSpec> activeRules = RoadClutterCatalog.ActiveRules;
        if (activeRules.Count == 0 || !RoadClutterPlanner.ZoneHasNearbyRoad(zoneID, index))
        {
            RoadClutterState.RecordZoneDecision(zoneID, Array.Empty<ClutterGroupPlan>());
            return;
        }

        // Finished ground via the one structure-ground owner, reused across consecutive zones to avoid repeated ZonePoints builds.
        Func<Vector2, float> finishedAt = GetOrCreateFinishedGround(world, rules);
        var ctx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = world.GetSeed(),
            Rules = rules,
            Config = rules.Clutter,
            Index = index,
            ActiveRules = activeRules,
            Crossings = RoadNetworkGenerator.GetRoadCrossings(),
            Staircases = StairStructures.Runs,
            WorldRuleCounts = RoadClutterState.CountActiveGroupsByRule(),
            FinishedGroundAt = (wx, wz) => finishedAt(new Vector2(wx, wz)),
            WorldGroundAt = (wx, wz) => RoadNetworkGenerator.GroundBeforeRoads(wx, wz, world),
            BiomeAt = (x, z) => RoadBiome.At(world, x, z),
            OverlapsLocation = (pt, rad) => RoadLocationProtection.BlocksSegment(pt, pt, rad, default),
            HasNearbyStairPiece = (pt, reach) => StairStructures.PiecesNear(new Vector3(pt.x, 0f, pt.y), reach).Count > 0,
            HasNearbyStructurePiece = HasPlannedStructurePieceNear,
        };
        lock (s_gate)
        {
            if (s_bids == null || !s_bids.Matches(ctx)) s_bids = new RoadClutterPlanner.BidBook(ctx);
            ctx.Bids = s_bids;
        }

        List<ClutterGroupPlan> planned = RoadClutterPlanner.PlanZone(zoneID, ctx);
        RoadClutterState.RecordZoneDecision(zoneID, planned);
        if (DevBuild.Built)
        {
            double elapsedMs = (DevBuild.Began - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (elapsedMs >= 15.0)
                DevBuild.SayTiming($"[CLUTTER] zone {zoneID}: planned {planned.Count} group(s) in {elapsedMs:F1} ms");
        }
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
        try
        {
            return ReconcileGroupsAfterNetworkChange(changedZones);
        }
        finally
        {
            PrewarmIndex(rules);
        }
    }

    private static int ReconcileGroupsAfterNetworkChange(IReadOnlyCollection<Vector2s>? changedZones)
    {
        if (!RoadClutterState.HasAnyGroups) return 0;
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

            // Retire stale non-arch pieces that now conflict with changed roads, stairs, crossings, or planned structures:
            // the planner's own clearances (RoadClutterPlanner.PassesHardExclusions).
            if (!conflict)
            {
                for (int i = 0; i < g.Pieces.Count; i++)
                {
                    ClutterPiecePlan p = g.Pieces[i];
                    if (p.Role == ClutterPieceRole.OverheadSpan) continue;
                    Vector2 p2 = new(p.Position.x, p.Position.z);

                    var near = RoadSpatialGrid.GetRoadPointsNearPosition(p.Position,
                        RoadClutterPlanner.CorridorClearance(RoadConstants.RoadWidth, p.Radius));
                    for (int k = 0; k < near.Count; k++)
                    {
                        if (!near[k].Walked) continue;
                        if (Vector2.Distance(p2, near[k].p) < RoadClutterPlanner.CorridorClearance(near[k].w, p.Radius))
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

                    if (StairStructures.PiecesNear(p.Position, RoadClutterPlanner.StairPad(g.SlotType) + p.Radius).Count > 0)
                    {
                        conflict = true;
                        break;
                    }

                    if (HasPlannedStructurePieceNear(p2, p.Radius + RoadClutterPlanner.StructurePad(g.SlotType)))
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

        return removedPieces;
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
        return removed;
    }
}

/// <summary>
/// Emits reserved clutter batches on zone spawn using <see cref="StructurePlacement"/>'s live/ghost machinery with
/// separate ownership keys (<see cref="RoadClutterState.ClutterMarkerHash"/>), interruption reconciliation,
/// player-build vetoes, and scoped cleanup (docs/OWNERS.md).
/// </summary>
public static partial class RoadClutterPlacement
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
        if (!RoadClutterState.HasAnyGroups) return 0;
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
            DevBuild.Say($"[CLUTTER] zone {zoneID}: spawned {totalSpawned} clutter pieces");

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
    /// Whether a spawned <see cref="Piece"/> is a non-player-built RoadClutter piece whose monster-aggro target flags
    /// and <c>EffectArea.Type.PlayerBase</c> bit should be stripped (docs/OWNERS.md).
    /// Scoped strictly to <see cref="RoadClutterState.ClutterMarkerHash"/> == 1; never matches player-built pieces or
    /// non-clutter pieces (such as structures carrying <see cref="StructurePlans.MarkerHash"/>).
    /// </summary>
    internal static bool ShouldStripClutterMobAggro(ZDO? zdo, bool isPlacedByPlayer) =>
        zdo != null && !isPlacedByPlayer && zdo.GetInt(RoadClutterState.ClutterMarkerHash) == 1;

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
