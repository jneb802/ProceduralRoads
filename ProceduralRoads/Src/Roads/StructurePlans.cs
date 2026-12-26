using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The structure plans of the current network -- the pieces the network
/// builds out of vanilla prefabs, bridges today -- bucketed by zone, and the
/// record of which zones have received their pieces. The one owner of
/// structures: placement, appends, the server bake and the zone report all
/// read from here. Plans are recomputed deterministically from the network
/// and the world seed, but for the structures saved with it (a staircase, a
/// bridge whose first zone was built: BuiltBridges); the spawned-zone set is persisted with
/// the network (see RoadNetworkPersistence; its saved key and the pieces'
/// ZDO marker keep their bridge names, so existing worlds load unchanged), so
/// a zone whose pieces were all destroyed does not get them again on the next
/// load. Pure logic: the game-facing spawning lives in StructurePlacement.
/// </summary>
public static class StructurePlans
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    /// <summary>Every kind of structure the network builds. Each plans its own
    /// pieces; everything after that is shared.</summary>
    public static readonly IReadOnlyList<IStructureSource> Sources = new IStructureSource[] { new BridgeStructures(), new StairStructures() };

    private static readonly object s_planGate = new();
    private static HashSet<StairRun>? s_buildableStaircases;
    private static HashSet<Vector2s>? s_laidWalkZones;
    private static Dictionary<Vector2s, List<StructurePiece>>? s_plansByZone;
    /// <summary>The same pieces, by source and then zone: clear areas are each source's own business.</summary>
    private static Dictionary<IStructureSource, Dictionary<Vector2s, List<StructurePiece>>>? s_plansBySource;
    private static readonly HashSet<Vector2s> s_spawnedZones = new();

    /// <summary>Zones that have received their bridge pieces.</summary>
    public static IReadOnlyCollection<Vector2s> SpawnedZones => s_spawnedZones;

    /// <summary>Forget the plans and the spawned zones: the network is gone.</summary>
    public static void Reset()
    {
        InvalidatePlans();
        ForgetKept();
        s_spawnedZones.Clear();
    }

    /// <summary>Nothing worked out for one plan is taken again by the next: the network was replaced, or its roads were stored
    /// uncounted by a generation (StructureGround.ChangesNear). Any other change leaves what stands away from it
    /// (StairStructures.DressedOnce, BridgeStructures.PlanWork).</summary>
    internal static void ForgetKept()
    {
        StairStructures.ForgetDressings();
        BridgeStructures.ForgetPlans();
    }

    /// <summary>Island <paramref name="tag"/> was shown (CrossIslandReads.Show, a staged island's publish): its structures, which
    /// its worker never let into the plans or the parts' public revision, enter both once. Warm plans merge only island
    /// <paramref name="tag"/>'s structures without invalidating already-cached islands; cold plans stay cold. Main thread.</summary>
    internal static void IslandShown(int tag) => IslandShown(tag, null, null, null);

    /// <inheritdoc cref="IslandShown(int)"/>
    internal static void IslandShown(
        int tag,
        WorldGenerator? plannedWorld,
        IReadOnlyList<StructurePiece>? preSolvedBridges,
        IReadOnlyList<StructurePiece>? preSolvedStairs)
    {
        if (CrossIslandReads.IsHidden(tag)) throw new InvalidOperationException($"island {tag} is still hidden");
        StairKeepOut.PartsChanged(tag);

        WorldGenerator? world = WorldGenerator.instance;
        if (preSolvedBridges != null && preSolvedStairs != null && ReferenceEquals(plannedWorld, world))
        {
            if (TryAppendPlannedPieces(preSolvedBridges, preSolvedStairs))
                return;
        }

        bool warm;
        lock (s_planGate) warm = s_plansByZone != null && s_plansBySource != null;
        if (!warm)
        {
            ForgetBuildableStaircases();
            return;
        }

        List<RoadCrossing> islandCrossings = RoadNetworkGenerator.CrossingsSnapshot().FindAll(c => c.Island == tag);
        islandCrossings.Sort(RoadNetworkGenerator.CompareCrossingsCanonical);
        var islandRuns = new List<StairRun>();
        foreach (StairRun run in StairStructures.Runs)
            if (run.Island == tag) islandRuns.Add(run);
        islandRuns.Sort(StairStructures.CompareCanonical);

        if (!TryAppendStructures(world, islandCrossings, islandRuns))
            InvalidatePlans();
    }

    /// <summary>
    /// Incrementally solves and merges <paramref name="crossings"/> and <paramref name="runs"/> into the warm plan caches
    /// without wiping already-cached structures. Leaves a cold cache cold and returns true; returns false when the caller
    /// should fall back to <see cref="InvalidatePlans"/>.
    /// </summary>
    internal static bool TryAppendStructures(
        WorldGenerator? world,
        IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<StairRun> runs)
    {
        bool warm;
        lock (s_planGate)
        {
            warm = s_plansByZone != null && s_plansBySource != null;
            if (!warm)
            {
                ForgetBuildableStaircases();
                return true;
            }
        }
        if (crossings.Count == 0 && runs.Count == 0)
        {
            ForgetBuildableStaircases();
            return true;
        }
        if (world == null) return false;

        int seed = world.GetSeed();
        List<StructurePiece>? bridgePieces = null;
        if (crossings.Count > 0)
        {
            bridgePieces = new List<StructurePiece>();
            foreach (RoadCrossing crossing in BridgeLayout.DistinctSites(crossings))
                bridgePieces.AddRange(BridgeStructures.PlanCrossing(crossing, world, seed));
        }
        List<StructurePiece>? stairPieces = null;
        if (runs.Count > 0)
        {
            stairPieces = new List<StructurePiece>();
            for (int i = 0; i < runs.Count; i++)
                stairPieces.AddRange(StairStructures.PlanRun(runs[i], world));
        }
        return TryAppendPlannedPieces(bridgePieces, stairPieces);
    }

    /// <summary>
    /// Incrementally merges already-planned bridge and staircase pieces into the warm plan caches without solving on the
    /// main thread. Leaves a cold cache cold and returns true; returns false when the caller should fall back to
    /// <see cref="InvalidatePlans"/>.
    /// </summary>
    internal static bool TryAppendPlannedPieces(
        IReadOnlyList<StructurePiece>? bridgePieces,
        IReadOnlyList<StructurePiece>? stairPieces)
    {
        lock (s_planGate)
        {
            if (s_plansByZone == null || s_plansBySource == null)
            {
                ForgetBuildableStaircases();
                return true;
            }

            IStructureSource? bridgeSource = null;
            IStructureSource? stairSource = null;
            for (int i = 0; i < Sources.Count; i++)
            {
                if (Sources[i] is BridgeStructures || Sources[i].LogTag == "[BRIDGES]") bridgeSource = Sources[i];
                else if (Sources[i] is StairStructures || Sources[i].LogTag == "[STAIRS]") stairSource = Sources[i];
            }

            if (bridgePieces != null && bridgePieces.Count > 0)
            {
                if (bridgeSource == null || !s_plansBySource.TryGetValue(bridgeSource, out var byZone))
                    return false;
                var touchedZones = new HashSet<Vector2s>();
                for (int p = 0; p < bridgePieces.Count; p++)
                    touchedZones.Add(AddPieceToCache(bridgePieces[p], s_plansByZone, byZone));
                Log.LogInfo($"{bridgeSource.LogTag} appended {bridgePieces.Count} pieces across {touchedZones.Count} zones (incremental)");
            }

            if (stairPieces != null && stairPieces.Count > 0)
            {
                if (stairSource == null || !s_plansBySource.TryGetValue(stairSource, out var byZone))
                    return false;
                var touchedZones = new HashSet<Vector2s>();
                for (int p = 0; p < stairPieces.Count; p++)
                    touchedZones.Add(AddPieceToCache(stairPieces[p], s_plansByZone, byZone));
                Log.LogInfo($"{stairSource.LogTag} appended {stairPieces.Count} pieces across {touchedZones.Count} zones (incremental)");
            }

            ForgetBuildableStaircases();
            return true;
        }
    }

    private static Vector2s AddPieceToCache(
        StructurePiece piece,
        Dictionary<Vector2s, List<StructurePiece>> plansByZone,
        Dictionary<Vector2s, List<StructurePiece>> byZone)
    {
        Vector2s zone = ZoneSystem.GetZone(piece.Position);
        if (!plansByZone.TryGetValue(zone, out List<StructurePiece>? list))
        {
            list = new List<StructurePiece>();
            plansByZone[zone] = list;
        }
        list.Add(piece);
        if (!byZone.TryGetValue(zone, out List<StructurePiece>? own))
        {
            own = new List<StructurePiece>();
            byZone[zone] = own;
        }
        own.Add(piece);
        return zone;
    }

    /// <summary>
    /// Incrementally removes a reverted manual road's structure pieces from the warm zone/source plan caches without
    /// triggering a full-world <see cref="InvalidatePlans"/> rebuild. Returns true when handled incrementally (including
    /// when plans are cold or the commit added no structures), or false when the caller should fall back to
    /// <see cref="InvalidatePlans"/>.
    /// </summary>
    internal static bool TryRemoveManualStructures(IReadOnlyList<(Vector2 FromBank, Vector2 ToBank)> removedCrossings,
        IReadOnlyList<StairRun> removedRuns, IReadOnlyList<StructurePieceRef> builtPieces)
    {
        lock (s_planGate)
        {
            if (s_plansByZone == null || s_plansBySource == null)
                return true;
            bool hasStructures = (removedCrossings != null && removedCrossings.Count > 0)
                || (removedRuns != null && removedRuns.Count > 0)
                || (builtPieces != null && builtPieces.Count > 0);
            if (!hasStructures)
                return true;

            bool hasPieces = builtPieces != null && builtPieces.Count > 0;
            bool hasCrossings = removedCrossings != null && removedCrossings.Count > 0;
            bool hasRuns = removedRuns != null && removedRuns.Count > 0;
            if (hasCrossings && !hasPieces)
                return false;

            HashSet<StairRun>? removedRunSet = hasRuns ? new HashSet<StairRun>(removedRuns!) : null;
            float tolSq = RoadNetworkCommitLog.UndoPositionTolerance * RoadNetworkCommitLog.UndoPositionTolerance;

            // The pieces built, by the whole metre they stand in: every planned piece of the world is asked for.
            var builtAt = new Dictionary<(int, int), List<StructurePieceRef>>();
            if (hasPieces)
                foreach (StructurePieceRef t in builtPieces!)
                {
                    var at = (Mathf.FloorToInt(t.Position.x), Mathf.FloorToInt(t.Position.z));
                    if (!builtAt.TryGetValue(at, out List<StructurePieceRef>? there)) builtAt[at] = there = new List<StructurePieceRef>();
                    there.Add(t);
                }

            bool MatchesRemoved(StructurePiece piece)
            {
                if (removedRunSet != null && piece.Staircase != null && removedRunSet.Contains(piece.Staircase))
                    return true;
                // Its append's key names its prefab and position too: the same piece stands where it was built.
                const float reach = RoadNetworkCommitLog.UndoPositionTolerance;
                for (int x = Mathf.FloorToInt(piece.Position.x - reach); x <= Mathf.FloorToInt(piece.Position.x + reach); x++)
                    for (int z = Mathf.FloorToInt(piece.Position.z - reach); z <= Mathf.FloorToInt(piece.Position.z + reach); z++)
                    {
                        if (!builtAt.TryGetValue((x, z), out List<StructurePieceRef>? there)) continue;
                        foreach (StructurePieceRef t in there)
                        {
                            if (!string.Equals(piece.Prefab, t.Prefab, StringComparison.Ordinal)) continue;
                            Vector3 d = piece.Position - t.Position;
                            if (d.x * d.x + d.y * d.y + d.z * d.z <= tolSq) return true;
                        }
                    }
                return false;
            }

            bool removedAny = false;
            var emptyZones = new List<Vector2s>();
            foreach (KeyValuePair<Vector2s, List<StructurePiece>> kv in s_plansByZone)
            {
                int removed = kv.Value.RemoveAll(MatchesRemoved);
                if (removed > 0) removedAny = true;
                if (kv.Value.Count == 0) emptyZones.Add(kv.Key);
            }
            foreach (Vector2s zone in emptyZones) s_plansByZone.Remove(zone);

            foreach (Dictionary<Vector2s, List<StructurePiece>> byZone in s_plansBySource.Values)
            {
                emptyZones.Clear();
                foreach (KeyValuePair<Vector2s, List<StructurePiece>> kv in byZone)
                {
                    if (kv.Value.RemoveAll(MatchesRemoved) > 0) removedAny = true;
                    if (kv.Value.Count == 0) emptyZones.Add(kv.Key);
                }
                foreach (Vector2s zone in emptyZones) byZone.Remove(zone);
            }

            if (removedAny || hasRuns || hasCrossings)
                ForgetBuildableStaircases();
            return true;
        }
    }

    /// <summary>Forget the plans only; they are recomputed on the next use.</summary>
    public static void InvalidatePlans()
    {
        lock (s_planGate)
        {
            s_plansByZone = null;
            s_plansBySource = null;
            ForgetBuildableStaircases();
        }
    }

    /// <summary>Protection changed while the plans stayed the same: rebuild their buildable inventory on its next read.</summary>
    internal static void ForgetBuildableStaircases()
    {
        lock (s_planGate) { s_buildableStaircases = null; s_laidWalkZones = null; }
    }

    /// <summary>All emitted pieces are being destroyed for a full respawn.
    /// Append acknowledgements refer to those same pieces; keeping only the
    /// outstanding remainder would suppress the complete plan on respawn.</summary>
    public static void ForgetSpawned()
    {
        s_spawnedZones.Clear();
        StructureAppendQueue.Reset();
    }

    /// <summary>These zones' emitted pieces are being destroyed for a partial respawn: they and what their appends owe are
    /// forgotten, so each gets its whole plan again.</summary>
    public static void ForgetSpawned(ICollection<Vector2s> zones)
    {
        s_spawnedZones.ExceptWith(zones);
        StructureAppendQueue.Forget(zones);
    }

    public static bool IsSpawned(Vector2s zone) => s_spawnedZones.Contains(zone);

    public static void MarkSpawned(Vector2s zone) => s_spawnedZones.Add(zone);

    /// <summary>Forgets a zone's spawned record when the zone generates fresh after an external zone reset (for example Upgrade World zones_reset).</summary>
    public static bool ForgetSpawned(Vector2s zone) => s_spawnedZones.Remove(zone);

    public static void MarkSpawned(IEnumerable<Vector2s> zones)
    {
        foreach (Vector2s zone in zones)
            s_spawnedZones.Add(zone);
    }

    /// <summary>The marker a spawned bridge piece carries in its ZDO.</summary>
    public static readonly int MarkerHash = "ProceduralRoads_Bridge".GetStableHashCode();

    /// <summary>The key a piece an append put out carries in its ZDO besides <see cref="MarkerHash"/>
    /// (StructureAppendQueue.Key): what the append owes is told from what stands by it.</summary>
    internal static readonly int AppendKeyHash = "ProceduralRoads_AppendPiece".GetStableHashCode();

    /// <summary>
    /// Whether the zone still holds bridge pieces that are staying: markers of
    /// pieces already condemned (<paramref name="condemned"/>) are not counted,
    /// since a destroyed ZDO is only queued for removal. With <paramref name="laidByPlan"/>, only a piece its plan laid
    /// counts (the plan stands, its record lost), not one an append put out (<see cref="AppendKeyHash"/>): an append's pieces
    /// are its own work, not the zone's plan. No side effect: the caller records the zone as built.
    /// </summary>
    public static bool ZoneHasLivePieces(Vector2s zoneID, ICollection<ZDOID>? condemned = null, bool laidByPlan = false)
    {
        if (ZDOMan.instance == null)
            return false;
        var zdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(zoneID, zdos, new HashSet<ZoneSystem.SectorIndex>());
        foreach (ZDO zdo in zdos)
        {
            if (zdo.GetInt(MarkerHash) != 1)
                continue;
            if (condemned != null && condemned.Contains(zdo.m_uid))
                continue;
            if (laidByPlan && zdo.GetString(AppendKeyHash, "").Length > 0)
                continue;
            return true;
        }
        return false;
    }

    /// <summary>Whether the zone's structure is started: recorded as spawned, owed pieces by an append
    /// (<see cref="StructureAppendQueue"/>), or holding live pieces (<see cref="ZoneHasLivePieces"/>). The one owner of the
    /// three facts, for <see cref="StructureSites.KeepFirstBuilt"/> and a manual road's append. The one owner of placing pieces into zones, and whether a zone's structure is started (docs/OWNERS.md).</summary>
    public static bool Started(Vector2s zone, ICollection<ZDOID>? condemned = null) =>
        IsSpawned(zone) || StructureAppendQueue.ForZone(zone) != null || ZoneHasLivePieces(zone, condemned);

    /// <summary>The pieces planned for a zone, or null when it has none.</summary>
    public static List<StructurePiece>? PlanFor(Vector2s zone)
    {
        EnsurePlans();
        return s_plansByZone != null && s_plansByZone.TryGetValue(zone, out List<StructurePiece>? list) ? list : null;
    }

    /// <summary>
    /// The pieces planned for a zone that may be built now, or null when there are none. A bridge or staircase whose body
    /// reaches (<see cref="ZonesOf"/>: any of its pieces' bodies, ends, piers, deck or stairs; debris on the riverbed does not
    /// count) a zone NetworkCutoff leaves as it is is not built at all, in any zone: no half structure appears, and the road
    /// there is left without it. Asked at spawn time, so if those zones stop being excluded the whole structure can be built.
    /// </summary>
    public static List<StructurePiece>? BuildablePlanFor(Vector2s zone) => Buildable(PlanFor(zone));

    /// <summary>
    /// Whether <paramref name="zone"/> has any buildable planned structure pieces without forcing a full-world
    /// <see cref="EnsurePlans"/> rebuild when the plan cache is cold. When warm, reads the cache in O(1); when cold,
    /// checks only existing crossings and staircases whose bounding box can reach <paramref name="zone"/>.
    /// </summary>
    internal static bool HasBuildablePlanIn(Vector2s zone) => BuildablePlansIn(new[] { zone }).Count > 0;

    /// <summary>Those of <paramref name="zones"/> with a buildable plan (<see cref="HasBuildablePlanIn"/>), each structure that can reach any of them planned once.</summary>
    internal static HashSet<Vector2s> BuildablePlansIn(IReadOnlyCollection<Vector2s> zones)
    {
        var planned = new HashSet<Vector2s>();
        if (zones.Count == 0) return planned;
        lock (s_planGate)
        {
            if (s_plansByZone != null)
            {
                foreach (Vector2s zone in zones)
                    if (s_plansByZone.TryGetValue(zone, out List<StructurePiece>? list) && Buildable(list) != null) planned.Add(zone);
                return planned;
            }
        }
        if (WorldGenerator.instance is not WorldGenerator world) return planned;

        bool Reaches(Vector2 a, Vector2 b, float margin)
        {
            Vector2 low = new(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y)), high = new(Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
            float reach = RoadConstants.HalfZoneSize + margin;
            foreach (Vector2s zone in zones)
            {
                Vector3 at = ZoneSystem.GetZonePos(zone);
                if (high.x >= at.x - reach && low.x <= at.x + reach && high.y >= at.z - reach && low.y <= at.z + reach) return true;
            }
            return false;
        }
        const float bridgeMargin = 64f, stairMargin = 32f;
        var crossings = new List<RoadCrossing>();
        foreach (RoadCrossing c in RoadNetworkGenerator.CopyRoadCrossings())
            if (BridgeStructures.HasDeck(c) && Reaches(c.FromBank, c.ToBank, bridgeMargin)) crossings.Add(c);
        var runs = new List<StairRun>();
        foreach (StairRun run in StairStructures.Runs)
            if (Reaches(run.From, run.From, stairMargin) || Reaches(run.To, run.To, stairMargin)
                || run.Pieces.Exists(p => { var at = new Vector2(p.Position.x, p.Position.z); return Reaches(at, at, stairMargin); }))
                runs.Add(run);
        if (crossings.Count == 0 && runs.Count == 0) return planned;

        var asked = new HashSet<Vector2s>(zones);
        void Add(List<StructurePiece> structure)
        {
            foreach (var inZone in structure.GroupBy(p => ZoneSystem.GetZone(p.Position)))
                if (asked.Contains(inZone.Key) && !planned.Contains(inZone.Key) && Buildable(inZone.ToList()) != null) planned.Add(inZone.Key);
        }
        // As the plans of the whole world are made (EnsurePlans).
        BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(world);
        using IDisposable once = StairStructures.DressedOnce();
        try
        {
            foreach (RoadCrossing c in BridgeLayout.DistinctSites(crossings)) Add(BridgeStructures.PlanCrossing(c, world, world.GetSeed()));
            foreach (StairRun run in runs) Add(StairStructures.PlanRun(run, world));
        }
        finally { BiomeBlendedHeight.EndHeights(heights); }
        return planned;
    }

    /// <summary>The pieces of a list that may be built now (see BuildablePlanFor), or null when none may. The one owner of
    /// whether a structure may be built in the zones the network leaves alone (docs/OWNERS.md).</summary>
    internal static List<StructurePiece>? Buildable(List<StructurePiece>? pieces)
    {
        if (pieces == null || NetworkCutoff.ExcludedCount == 0)
            return pieces;
        List<StructurePiece>? buildable = null;
        for (int i = 0; i < pieces.Count; i++)
        {
            HashSet<Vector2s>? zones = pieces[i].StructureZones;
            bool whole = zones == null || !ReachesExcludedZone(zones);
            if (buildable != null) { if (whole) buildable.Add(pieces[i]); }
            else if (!whole) buildable = pieces.GetRange(0, i);
        }
        if (buildable == null)
            return pieces;
        return buildable.Count > 0 ? buildable : null;
    }

    /// <summary>The staircases with at least one piece the current plan may lay, through <see cref="Buildable"/>.
    /// Read every planned zone: a buried flight can have no pieces near its stored walking boxes while the run lays
    /// pieces elsewhere. Empty dressings (refused or waiting) and structures withheld whole contribute no run.</summary>
    internal static HashSet<StairRun> BuildableStaircases()
    {
        lock (s_planGate)
        {
            EnsurePlans();
            if (s_buildableStaircases != null) return s_buildableStaircases;
            var runs = new HashSet<StairRun>();
            if (s_plansByZone == null) return runs;
            foreach (List<StructurePiece> planned in s_plansByZone.Values)
                if (Buildable(planned) is { } pieces)
                    foreach (StructurePiece piece in pieces)
                        if (piece.Staircase is StairRun run) runs.Add(run);
            return s_buildableStaircases = runs;
        }
    }

    /// <summary>
    /// Every zone a structure's pieces stand in by their bodies, not their origins (<see cref="BodyZones"/>): the zones it
    /// is held back by where the network leaves one as it is (<see cref="StructurePiece.StructureZones"/>,
    /// <see cref="BuildablePlanFor"/>), and the zones a road's final check reads its structures by (ManualRoads.ZonesReached).
    /// Debris on the riverbed is not part of a bridge: it never holds one back (<paramref name="debris"/> false), though it is
    /// laid where it lies (true: every zone the structure writes). The one owner of placing pieces into zones (docs/OWNERS.md).
    /// </summary>
    internal static HashSet<Vector2s> ZonesOf(IEnumerable<StructurePiece> structure, bool debris = false)
    {
        var zones = new HashSet<Vector2s>();
        foreach (StructurePiece piece in structure)
            if (debris || piece.Kind != StructurePieceKind.Debris) HeldZones(piece, zones);
        return zones;
    }

    /// <summary>The zones a piece holds its structure back by and is judged against a zone the network keeps by (<see cref="ZonesOf"/>,
    /// NetworkGround.StructureRefusal): its body's (<see cref="BodyZones"/>); a railing's or a parapet's
    /// (StructurePiece.Railing) by the zone it is laid in alone, its body free to clip a zone kept as it is (laid from its own
    /// zone, StructurePlacement), never laid in one. The one rule, for the plan, the final check and the build alike.</summary>
    internal static void HeldZones(StructurePiece piece, ISet<Vector2s> zones)
    {
        if (piece.Railing) zones.Add(ZoneSystem.GetZone(piece.Position));
        else BodyZones(piece, zones);
    }

    /// <summary>The zones one piece's body stands in, into <paramref name="zones"/>: its measured box
    /// (<see cref="BuriedPieces.BoundsOf"/>) turned as it is laid (<see cref="StructurePlacement.Rotation"/>), across x and z; a piece whose bounds
    /// are not measured, by its origin.</summary>
    internal static void BodyZones(StructurePiece piece, ISet<Vector2s> zones)
    {
        if (!BodyBox(piece, out Vector2 low, out Vector2 high))
        {
            zones.Add(ZoneSystem.GetZone(piece.Position));
            return;
        }
        NetworkCutoff.ZonesOver(low, high, zones);
    }

    /// <summary>The ground one piece's body covers, across x and z (<paramref name="low"/> to <paramref name="high"/>): its
    /// measured box (<see cref="BuriedPieces.BoundsOf"/>) turned as it is laid (<see cref="StructurePlacement.Rotation"/>).
    /// False for a piece whose bounds are not measured (its origin stands for it). The one body the zones it is held back by
    /// (<see cref="BodyZones"/>) and the locations it keeps out of (RoadLocationProtection.StructureEnters) read.</summary>
    internal static bool BodyBox(StructurePiece piece, out Vector2 low, out Vector2 high)
    {
        bool known = BodyBounds(piece, out Vector3 min, out Vector3 max);
        low = new Vector2(min.x, min.z);
        high = new Vector2(max.x, max.z);
        return known;
    }

    /// <summary><see cref="BodyBox"/> with its heights: the box round one piece's measured body turned as it is laid, on the
    /// world's axes (<paramref name="low"/> to <paramref name="high"/>); false, its origin for both, for a piece whose bounds
    /// are not measured. The one formula for that box (a tipped piece's body in StairKeepOut reads it too).</summary>
    internal static bool BodyBounds(StructurePiece piece, out Vector3 low, out Vector3 high)
    {
        low = high = piece.Position;
        if (!BuriedPieces.BoundsOf(piece.Prefab, out Vector3 min, out Vector3 max)) return false;
        Quaternion turn = StructurePlacement.Rotation(piece);
        low = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        high = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 at = piece.Position + turn * new Vector3((corner & 1) == 0 ? min.x : max.x, (corner & 2) == 0 ? min.y : max.y,
                (corner & 4) == 0 ? min.z : max.z);
            low = new Vector3(Mathf.Min(low.x, at.x), Mathf.Min(low.y, at.y), Mathf.Min(low.z, at.z));
            high = new Vector3(Mathf.Max(high.x, at.x), Mathf.Max(high.y, at.y), Mathf.Max(high.z, at.z));
        }
        return true;
    }

    /// <summary>A structure held back whole by its bodies' zones (<see cref="ZonesOf"/>): one set shared by its pieces.</summary>
    internal static void HoldWhole(List<StructurePiece> structure)
    {
        HashSet<Vector2s> zones = ZonesOf(structure);
        foreach (StructurePiece piece in structure) piece.StructureZones = zones;
    }

    /// <summary>
    /// The planned pieces of every structure <paramref name="admitted"/> lets be built (NetworkCutoff.Admit): one whose bodies
    /// reach an admitted zone and no zone the network still leaves as it is. It was held back whole until now
    /// (<see cref="BuildablePlanFor"/>), so a zone built meanwhile never got its part of it: the caller owes it whole
    /// (ManualRoads.AppendManualRoad). One that still reaches a zone left as it is stays held back whole.
    /// </summary>
    internal static List<StructurePiece> ReleasedBy(ICollection<Vector2s> admitted)
    {
        var released = new List<StructurePiece>();
        if (admitted.Count == 0) return released;
        EnsurePlans();
        if (s_plansByZone == null) return released;
        foreach (List<StructurePiece> plan in s_plansByZone.Values)
            foreach (StructurePiece piece in plan)
                if (piece.StructureZones is HashSet<Vector2s> zones && zones.Overlaps(admitted) && !ReachesExcludedZone(zones))
                    released.Add(piece);
        return released;
    }

    private static bool ReachesExcludedZone(HashSet<Vector2s> zones)
    {
        foreach (Vector2s zone in zones)
            if (NetworkCutoff.Excludes(zone))
                return true;
        return false;
    }

    public static int PlannedPieceCount(Vector2s zone) => PlanFor(zone)?.Count ?? 0;

    public static int TotalPlannedPieces
    {
        get
        {
            EnsurePlans();
            int total = 0;
            if (s_plansByZone != null)
                foreach (var kv in s_plansByZone)
                    total += kv.Value.Count;
            return total;
        }
    }

    public static int PlannedZoneCount
    {
        get
        {
            EnsurePlans();
            return s_plansByZone?.Count ?? 0;
        }
    }

    /// <summary>The zones the plans put pieces in (a copy).</summary>
    public static List<Vector2s> PlannedZones
    {
        get
        {
            EnsurePlans();
            return s_plansByZone != null ? new List<Vector2s>(s_plansByZone.Keys) : new List<Vector2s>();
        }
    }

    /// <summary>
    /// The planned zones a respawn has to put pieces back into: every zone the
    /// world has already generated and which is not recorded as spawned. Asked
    /// of the world, not of the zones with a Heightmap: a dedicated server keeps
    /// its players' surroundings as ghost zones with none. A zone not generated
    /// yet gets its pieces when it is generated, from the zone-spawn hook.
    /// </summary>
    public static List<Vector2s> ZonesNeedingPieces(Func<Vector2s, bool> isZoneGenerated)
    {
        List<Vector2s> zones = new();
        foreach (Vector2s zone in PlannedZones)
        {
            if (IsSpawned(zone) || !isZoneGenerated(zone))
                continue;
            zones.Add(zone);
        }
        return zones;
    }

    /// <summary>Squares to keep vegetation out of round a zone's planned pieces, from every source
    /// (<see cref="IStructureSource.AddClearAreas"/>: the staircases').</summary>
    public static List<(Vector3 centre, float radius)> ClearAreas(Vector2s zone)
    {
        var areas = new List<(Vector3 centre, float radius)>();
        EnsurePlans();
        if (s_plansBySource == null)
            return areas;
        foreach (IStructureSource source in Sources)
            if (s_plansBySource.TryGetValue(source, out var byZone) && byZone.TryGetValue(zone, out List<StructurePiece>? planned)
                && Buildable(planned) is { } pieces)
                source.AddClearAreas(pieces, areas);
        return areas;
    }

    /// <summary>
    /// The walking surfaces of every source's structures (<see cref="IStructureSource.AddWalksNear"/>: a bridge's buildable
    /// pieces, a staircase's stored walking boxes, laid or buried) in a zone and its eight neighbours: a structure's walk
    /// reaches across a zone's border, and the vegetation of the zone is judged against it wherever it stands (a tree rooted
    /// in one zone, a deck in the next; the farthest any vegetation reaches, VegetationClearing.TreeReach, is under a zone's
    /// size).
    /// </summary>
    public static List<StairSupport.Walk> WalksNear(Vector2s zone)
    {
        var walks = new List<StairSupport.Walk>();
        EnsurePlans();
        if (s_plansBySource == null)
            return walks;
        List<Vector2s> near = NearZones(zone);
        foreach (IStructureSource source in Sources)
        {
            s_plansBySource.TryGetValue(source, out var byZone);
            source.AddWalksNear(near, z => byZone != null && byZone.TryGetValue(z, out List<StructurePiece>? planned) ? Buildable(planned) : null, walks);
        }
        return walks;
    }

    /// <summary>
    /// The walking surfaces of the pieces laid in a zone and its eight neighbours (each source's buildable planned pieces,
    /// <see cref="IStructureSource.AddWalks"/>: a staircase's steps, floors and fillers, a bridge's deck and end steps), each
    /// the laid piece's own footprint and underside: what the road paint keeps grass off (RoadTerrainModifier.ApplyRoadPaint).
    /// A piece standing near a zone's border reaches across it. A buried piece left out is not laid and has none.
    /// </summary>
    public static List<StairSupport.Walk> LaidWalksNear(Vector2s zone)
    {
        var walks = new List<StairSupport.Walk>();
        EnsurePlans();
        if (s_plansBySource == null)
            return walks;
        foreach (IStructureSource source in Sources)
        {
            if (!s_plansBySource.TryGetValue(source, out var byZone)) continue;
            foreach (Vector2s near in NearZones(zone))
                if (byZone.TryGetValue(near, out List<StructurePiece>? planned) && Buildable(planned) is { } pieces)
                    source.AddWalks(pieces, walks);
        }
        return walks;
    }

    /// <summary>
    /// Whether a laid walking piece stands over the zone's ground: one of <see cref="LaidWalksNear"/>'s walks reaches the
    /// zone's square (<see cref="RoadTerrainModifier.WalkReaches"/>), so the zone's terrain write paints under it
    /// (RoadTerrainModifier.OwesWrite), whether road points reach the zone or not: the middle of a long flight crosses
    /// zones no road reaches.
    /// </summary>
    internal static bool HoldsLaidWalks(Vector2s zone) => ZonesWithLaidWalks().Contains(zone);

    /// <summary>Every zone <see cref="HoldsLaidWalks"/> says yes to, made once per plan (and again when what may be built
    /// changes, <see cref="ForgetBuildableStaircases"/>): each laid walk, from the zone its piece is planned in, into those
    /// of the zones round it (<see cref="NearZones"/>, where <see cref="LaidWalksNear"/> reads it from) whose square it
    /// reaches.</summary>
    internal static HashSet<Vector2s> ZonesWithLaidWalks()
    {
        lock (s_planGate)
        {
            EnsurePlans();
            if (s_laidWalkZones != null) return s_laidWalkZones;
            var zones = new HashSet<Vector2s>();
            if (s_plansBySource == null) return zones;
            var walks = new List<StairSupport.Walk>();
            foreach (IStructureSource source in Sources)
            {
                if (!s_plansBySource.TryGetValue(source, out var byZone)) continue;
                foreach (KeyValuePair<Vector2s, List<StructurePiece>> planned in byZone)
                {
                    if (Buildable(planned.Value) is not { } pieces) continue;
                    walks.Clear();
                    source.AddWalks(pieces, walks);
                    if (walks.Count == 0) continue;
                    foreach (Vector2s near in NearZones(planned.Key))
                    {
                        Vector3 zonePos = ZoneSystem.GetZonePos(near);
                        foreach (StairSupport.Walk walk in walks)
                            if (RoadTerrainModifier.WalkReaches(zonePos, walk)) { zones.Add(near); break; }
                    }
                }
            }
            return s_laidWalkZones = zones;
        }
    }

    /// <summary>The neighbourhood generation reads a structure's walk from, also used in reverse to find the zones
    /// whose saved vegetation the bake must judge.</summary>
    private static List<Vector2s> NearZones(Vector2s zone)
    {
        var near = new List<Vector2s>(9);
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                near.Add(new Vector2s(zone.x + dx, zone.y + dy));
        return near;
    }

    /// <summary>The zones generation reads structures' walks in: candidates from planned pieces and stored stair boxes
    /// (buried walks included), in the same neighbourhood as <see cref="WalksNear"/>, kept only when that owner supplies a
    /// walk. Supports alone add no vegetation reach.</summary>
    internal static HashSet<Vector2s> ZonesWithWalks()
    {
        var walkZones = new HashSet<Vector2s>(PlannedZones);
        foreach (StairClearance box in StairStructures.WalkBoxes())
            walkZones.Add(ZoneSystem.GetZone(box.Centre));
        return WithWalks(walkZones);
    }

    /// <summary>The zones generation reads these structures' walks in (<see cref="ZonesWithWalks()"/>, limited to the
    /// structures that changed: a manual road's, or those built once their ground was known): candidates from the zones
    /// their pieces stand in and their staircases' stored walking boxes (those of <paramref name="runs"/> and of any planned
    /// piece's staircase), in the same neighbourhood, kept only when <see cref="WalksNear"/> supplies a walk. Read after the
    /// structures are in the plans: what a zone already cleared without them owes (VegetationClearing.Reached).</summary>
    internal static HashSet<Vector2s> ZonesWithWalks(IEnumerable<StructurePiece> pieces, IEnumerable<StairRun> runs)
    {
        var walkZones = new HashSet<Vector2s>();
        var staircases = new HashSet<StairRun>(runs);
        foreach (StructurePiece piece in pieces)
        {
            walkZones.Add(ZoneSystem.GetZone(piece.Position));
            if (piece.Staircase is StairRun run) staircases.Add(run);
        }
        foreach (StairRun run in staircases)
            foreach (StairClearance box in run.Clearances)
                walkZones.Add(ZoneSystem.GetZone(box.Centre));
        return WithWalks(walkZones);
    }

    /// <summary>The zones round <paramref name="walkZones"/> (<see cref="NearZones"/>, the neighbourhood generation reads a
    /// walk from) whose vegetation <see cref="WalksNear"/> judges against a walk: the one reach of a structure's walk, for the
    /// whole network and for the structures that changed alike.</summary>
    private static HashSet<Vector2s> WithWalks(IEnumerable<Vector2s> walkZones)
    {
        var candidates = new HashSet<Vector2s>();
        foreach (Vector2s zone in walkZones)
            candidates.UnionWith(NearZones(zone));
        // A walk is read in the one zone it stands in (IStructureSource.AddWalksNear), so each zone is asked once for all those
        // round it, and the staircases' boxes are read once for all the zones.
        var walked = new HashSet<Vector2s>();
        foreach (StairClearance box in StairStructures.WalkBoxes()) walked.Add(ZoneSystem.GetZone(box.Centre));
        EnsurePlans();
        var asked = new HashSet<Vector2s>();
        var one = new List<Vector2s>(1);
        var walks = new List<StairSupport.Walk>();
        bool Walked(Vector2s zone)
        {
            if (walked.Contains(zone)) return true;
            if (!asked.Add(zone) || s_plansBySource == null) return false;
            one.Clear(); one.Add(zone); walks.Clear();
            foreach (IStructureSource source in Sources)
            {
                if (source is StairStructures) continue;
                s_plansBySource.TryGetValue(source, out var byZone);
                source.AddWalksNear(one, z => byZone != null && byZone.TryGetValue(z, out List<StructurePiece>? planned) ? Buildable(planned) : null, walks);
            }
            if (walks.Count > 0) walked.Add(zone);
            return walks.Count > 0;
        }
        candidates.RemoveWhere(zone => !NearZones(zone).Exists(Walked));
        return candidates;
    }

    /// <summary>A source's buildable planned pieces (<see cref="BuildablePlanFor"/>) whose origin stands within
    /// <paramref name="reach"/> of a point across the ground.</summary>
    public static List<StructurePiece> BuildableNear(IStructureSource source, Vector3 centre, float reach)
    {
        var near = new List<StructurePiece>();
        EnsurePlans();
        if (s_plansBySource == null || !s_plansBySource.TryGetValue(source, out var byZone))
            return near;
        Vector2s low = ZoneSystem.GetZone(centre - new Vector3(reach, 0f, reach)), high = ZoneSystem.GetZone(centre + new Vector3(reach, 0f, reach));
        var c = new Vector2(centre.x, centre.z);
        for (int x = low.x; x <= high.x; x++)
            for (int y = low.y; y <= high.y; y++)
                if (byZone.TryGetValue(new Vector2s(x, y), out List<StructurePiece>? planned) && Buildable(planned) is { } pieces)
                    foreach (StructurePiece piece in pieces)
                        if (Vector2.Distance(new Vector2(piece.Position.x, piece.Position.z), c) <= reach) near.Add(piece);
        return near;
    }

    /// <summary>Where a walker on any structure needs rock cleared, within reach of a point.</summary>
    public static List<StructureClearance> ClearancesNear(Vector3 centre, float radius)
    {
        var clearances = new List<StructureClearance>();
        foreach (IStructureSource source in Sources)
            source.AddClearances(centre, radius, clearances);
        return clearances;
    }

    /// <summary>Whether any structure of any source needs rock cleared within reach of a point, or a walk on
    /// from a road's end to a Location's entrance (WalkOn.AnyNear): what the rock pass's zone look and the bake's probe ask.</summary>
    public static bool AnyStructureNear(Vector3 centre, float radius) =>
        ClearancesNear(centre, radius).Count > 0 || WalkOn.AnyNear(centre, radius);

    /// <summary>How many times the plans were made (<see cref="EnsurePlans"/>): a load makes them once, not once per location or
    /// zone (they were once made again at every location's ground published, tens of thousands of pieces each time).</summary>
    internal static int Builds;

    /// <summary>The plans made as a preparation's steps, a part of the structures a frame, for a saved network loading
    /// (RoadLifecycleManager.LoadingNetwork: nothing else makes them meanwhile): the plans <see cref="EnsurePlans"/> would make.
    /// Main thread.</summary>
    internal static IEnumerable<bool> PlanSteps(RoadPreparation preparation, WorldGenerator world)
    {
        BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(world);
        try
        {
            using IDisposable once = StairStructures.DressedOnce();
            var bridges = BridgeStructures.PlanWork(world, world.GetSeed());
            foreach (var step in RoadPreparation.Own(RoadParallel.Steps(bridges, preparation, "Planning bridges", "bridges"))) yield return step;
            var staircases = StairStructures.PlanWork(world);
            foreach (var step in RoadPreparation.Own(RoadParallel.Steps(staircases, preparation, "Planning staircases", "staircases"))) yield return step;
            lock (s_planGate) Make(source => (source is BridgeStructures ? bridges.Results : staircases.Results).SelectMany(pieces => pieces));
        }
        finally { BiomeBlendedHeight.EndHeights(heights); }
    }

    private static void EnsurePlans()
    {
        lock (s_planGate)
        {
            if (RoadLifecycleManager.WorkersOwnWorld) throw new InvalidOperationException("Road generation is in progress.");
            // A saved network loading makes them itself, once all they are planned on is read (PlanSteps).
            if (s_plansByZone != null || WorldGenerator.instance == null || RoadLifecycleManager.LoadingNetwork)
                return;
            WorldGenerator world = WorldGenerator.instance;
            BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(world);
            using IDisposable once = StairStructures.DressedOnce();
            try { Make(source => source.Plan(world, world.GetSeed())); }
            finally { BiomeBlendedHeight.EndHeights(heights); }
        }
    }

    /// <summary>The plans made of every source's pieces (<paramref name="piecesOf"/>), under the gate: built whole, then published,
    /// so a source that throws leaves no half-built plan behind for the next caller.</summary>
    private static void Make(Func<IStructureSource, IEnumerable<StructurePiece>> piecesOf)
    {
        Builds++;
        var plansByZone = new Dictionary<Vector2s, List<StructurePiece>>();
        var plansBySource = new Dictionary<IStructureSource, Dictionary<Vector2s, List<StructurePiece>>>();
        foreach (IStructureSource source in Sources)
        {
            var byZone = new Dictionary<Vector2s, List<StructurePiece>>();
            plansBySource[source] = byZone;
            int total = 0;
            foreach (StructurePiece piece in piecesOf(source))
            {
                AddPieceToCache(piece, plansByZone, byZone);
                total++;
            }
            if (total > 0)
                Log.LogInfo($"{source.LogTag} planned {total} pieces across {byZone.Count} zones");
        }
        if (SearchStats.Enabled) Log.LogInfo($"[BRIDGES] site solves: {BridgeStructures.SolveTimes.Summary()}");
        s_plansBySource = plansBySource;
        s_plansByZone = plansByZone;
    }
}
