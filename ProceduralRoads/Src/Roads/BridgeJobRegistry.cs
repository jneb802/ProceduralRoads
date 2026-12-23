using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Lifecycle state of a bridge job.</summary>
public enum BridgeJobStatus
{
    Open = 0,
    Claimed = 1,
    Completed = 2,
    Restored = 3,
}

/// <summary>
/// One bridge job persisted in <c>ProceduralRoads_BridgeJobs</c> and synced read-only to modded clients.
/// </summary>
public sealed class BridgeJobRecord
{
    public string JobId { get; }
    public Vector3 Center { get; }
    public Vector3 FromBank { get; }
    public Vector3 ToBank { get; }
    public float SpanMeters { get; }
    public float DeckHeight { get; }
    public float WaterLevel { get; }
    public int Biome { get; }
    public string CrossingType { get; }
    public string Kit { get; }
    public int Priority { get; }
    public int IslandId { get; }
    public BridgeJobRuinTier RuinTier { get; }
    public bool LeaveAbutments { get; }
    public BridgeJobStatus Status { get; }
    public string OwnerModGuid { get; }
    public string AssigneeId { get; }
    public double ChangedWorldTime { get; }
    /// <summary>True when a <see cref="BridgeJobStatus.Completed"/> job was completed with player-built pieces in its span (vs API/console completion before zone generation).</summary>
    public bool CompletedByPlayerPieces { get; }

    public Vector2 FromBank2D => new(FromBank.x, FromBank.z);
    public Vector2 ToBank2D => new(ToBank.x, ToBank.z);
    public Vector2 Center2D => new(Center.x, Center.z);
    public bool IsUncompleted => Status == BridgeJobStatus.Open || Status == BridgeJobStatus.Claimed;

    public BridgeJobRecord(
        string jobId,
        Vector3 center,
        Vector3 fromBank,
        Vector3 toBank,
        float spanMeters,
        float deckHeight,
        float waterLevel,
        int biome,
        string crossingType,
        string kit,
        int priority,
        int islandId,
        BridgeJobRuinTier ruinTier,
        bool leaveAbutments,
        BridgeJobStatus status,
        string ownerModGuid,
        string assigneeId,
        double changedWorldTime,
        bool completedByPlayerPieces = false)
    {
        JobId = jobId ?? "";
        Center = center;
        FromBank = fromBank;
        ToBank = toBank;
        SpanMeters = spanMeters;
        DeckHeight = deckHeight;
        WaterLevel = waterLevel;
        Biome = biome;
        CrossingType = crossingType ?? BridgeJobSelector.TypeRiverBridge;
        Kit = kit ?? "";
        Priority = priority;
        IslandId = islandId;
        RuinTier = ruinTier;
        LeaveAbutments = leaveAbutments;
        Status = status;
        OwnerModGuid = ownerModGuid ?? "";
        AssigneeId = assigneeId ?? "";
        ChangedWorldTime = changedWorldTime;
        CompletedByPlayerPieces = completedByPlayerPieces;
    }

    public BridgeJobRecord WithStatus(BridgeJobStatus status, string ownerModGuid, string assigneeId, double worldTime,
        bool completedByPlayerPieces = false) =>
        new(JobId, Center, FromBank, ToBank, SpanMeters, DeckHeight, WaterLevel, Biome, CrossingType, Kit, Priority,
            IslandId, RuinTier, LeaveAbutments, status, ownerModGuid, assigneeId, worldTime,
            status == BridgeJobStatus.Completed && completedByPlayerPieces);

    public BridgeJobRecord WithUpdatedGeometry(RoadCrossing crossing, float deckHeight) =>
        new(
            JobId,
            new Vector3(crossing.Center.x, deckHeight, crossing.Center.y),
            new Vector3(crossing.FromBank.x, crossing.FromEnd is StructureEnds.End fe ? fe.Height : deckHeight, crossing.FromBank.y),
            new Vector3(crossing.ToBank.x, crossing.ToEnd is StructureEnds.End te ? te.Height : deckHeight, crossing.ToBank.y),
            crossing.Width,
            deckHeight,
            crossing.WaterLevel,
            Biome,
            BridgeJobSelector.CrossingTypeOf(crossing),
            BridgeStructures.Chosen(crossing.Kit) ? crossing.Kit!.Value.ToString() : Kit,
            Priority,
            IslandId,
            RuinTier,
            LeaveAbutments,
            Status,
            OwnerModGuid,
            AssigneeId,
            ChangedWorldTime,
            CompletedByPlayerPieces);

    public bool MatchesCrossing(RoadCrossing crossing, float radius = BridgeLayout.SameSiteRadius) =>
        RoadCrossing.SameBanks(crossing, FromBank2D, ToBank2D, radius);

    public bool MatchesEnds(Vector2 fromBank, Vector2 toBank, float radius = BridgeLayout.SameSiteRadius) =>
        RoadCrossing.SameBanks(FromBank2D, ToBank2D, fromBank, toBank, radius);

    public static int CompareCanonical(BridgeJobRecord a, BridgeJobRecord b)
    {
        (Vector2 a0, Vector2 a1) = BridgeJobSelector.CanonicalPair(a.FromBank2D, a.ToBank2D);
        (Vector2 b0, Vector2 b1) = BridgeJobSelector.CanonicalPair(b.FromBank2D, b.ToBank2D);
        int c = a0.x.CompareTo(b0.x); if (c != 0) return c;
        c = a0.y.CompareTo(b0.y); if (c != 0) return c;
        c = a1.x.CompareTo(b1.x); if (c != 0) return c;
        c = a1.y.CompareTo(b1.y); if (c != 0) return c;
        return string.CompareOrdinal(a.JobId, b.JobId);
    }
}

/// <summary>
/// Server-authoritative registry of bridge jobs and their read-only client copy, with versioned binary persistence
/// (<c>ProceduralRoads_BridgeJobs</c>) and topology link gating.
/// The one owner of bridge job state and whether a crossing links in the road topology (docs/OWNERS.md).
/// </summary>
public static class BridgeJobRegistry
{
    internal const string RecordName = "ProceduralRoads_BridgeJobs";
    internal const int FormatVersion = 1;
    private const int Magic = 0x314A4250; // "PBJ1"
    private const int MaxSavedJobs = 100_000;
    private const int MaxStringLength = 512;

    private static readonly object s_gate = new();
    private static readonly List<BridgeJobRecord> s_records = new();
    private static readonly Dictionary<string, int> s_indexById = new(StringComparer.Ordinal);
    private static bool s_enabled;
    private static bool s_hasRegistry;
    private static int s_revision;
    private static int s_linkRevision;
    private static int s_uncompletedCount;
    private static string? s_lastUpdatedJobId;
    private static volatile bool s_hasActiveJobs;
    private static volatile HashSet<Vector2s>? s_corridorZones;
    private static volatile Dictionary<Vector2s, BridgeJobRecord[]>? s_jobsByZone;
    private static volatile Dictionary<string, Vector2s[]>? s_zonesByJob;
    private static volatile BridgeJobRecord[] s_recordsArray = Array.Empty<BridgeJobRecord>();

    /// <summary>Lock-free check of whether bridge jobs are active and at least one job is registered.</summary>
    internal static bool HasActiveJobs => s_hasActiveJobs;

    /// <summary>Lock-free immutable snapshot of all zones intersecting any active job corridor (null when none).</summary>
    internal static HashSet<Vector2s>? CorridorZonesSnapshot => s_corridorZones;

    /// <summary>Lock-free lookup of registered jobs whose corridor touches <paramref name="zone"/>, or null.</summary>
    internal static BridgeJobRecord[]? JobsInZone(Vector2s zone)
    {
        Dictionary<Vector2s, BridgeJobRecord[]>? byZone = s_jobsByZone;
        return byZone != null && byZone.TryGetValue(zone, out BridgeJobRecord[]? jobs) ? jobs : null;
    }

    /// <summary>Returns cached corridor zones for <paramref name="job"/> without per-tick HashSet allocations.</summary>
    internal static Vector2s[] GetCorridorZones(BridgeJobRecord job)
    {
        Dictionary<string, Vector2s[]>? map = s_zonesByJob;
        if (map != null && map.TryGetValue(job.JobId, out Vector2s[]? cached))
            return cached;
        HashSet<Vector2s> computed = BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D);
        var arr = new Vector2s[computed.Count];
        computed.CopyTo(arr);
        return arr;
    }

    /// <summary>Lock-free immutable snapshot array of all current records in canonical world order.</summary>
    internal static BridgeJobRecord[] SnapshotArray() => s_recordsArray;

    private static void RebuildSpatialCachesLocked()
    {
        if (!s_enabled || !s_hasRegistry || s_records.Count == 0)
        {
            s_recordsArray = s_records.Count == 0 ? Array.Empty<BridgeJobRecord>() : s_records.ToArray();
            s_corridorZones = null;
            s_jobsByZone = null;
            s_zonesByJob = null;
            s_hasActiveJobs = false;
            return;
        }

        BridgeJobRecord[] arr = s_records.ToArray();
        var allZones = new HashSet<Vector2s>();
        var zonesByJob = new Dictionary<string, Vector2s[]>(arr.Length, StringComparer.Ordinal);
        var listsByZone = new Dictionary<Vector2s, List<BridgeJobRecord>>();
        for (int i = 0; i < arr.Length; i++)
        {
            BridgeJobRecord rec = arr[i];
            HashSet<Vector2s> zones = BridgeJobEvaluator.CorridorZones(rec.FromBank2D, rec.ToBank2D);
            var zoneArr = new Vector2s[zones.Count];
            int idx = 0;
            foreach (Vector2s z in zones)
            {
                zoneArr[idx++] = z;
                allZones.Add(z);
                if (!listsByZone.TryGetValue(z, out List<BridgeJobRecord>? list))
                    listsByZone[z] = list = new List<BridgeJobRecord>(1);
                list.Add(rec);
            }
            zonesByJob[rec.JobId] = zoneArr;
        }

        var byZone = new Dictionary<Vector2s, BridgeJobRecord[]>(listsByZone.Count);
        foreach (var kv in listsByZone)
            byZone[kv.Key] = kv.Value.ToArray();

        s_recordsArray = arr;
        s_zonesByJob = zonesByJob;
        s_jobsByZone = byZone;
        s_corridorZones = allZones;
        s_hasActiveJobs = true;
    }

    /// <summary>Whether bridge jobs are enabled for the network currently in hand on this peer.</summary>
    public static bool Enabled { get { lock (s_gate) return s_enabled; } }

    /// <summary>Whether a network with bridge jobs enabled is in hand on this peer (false when jobs are off).</summary>
    public static bool Ready { get { lock (s_gate) return s_enabled && s_hasRegistry; } }

    /// <summary>Changes whenever any bridge job answer changes (load, generation, staged publish, status change, client sync).</summary>
    public static int Revision { get { lock (s_gate) return s_revision; } }

    /// <summary>
    /// Changes whenever the set of uncompleted (<c>open</c>/<c>claimed</c>) bridge jobs changes, so
    /// <see cref="RoadTopologyService"/> knows when to rebuild and re-push the topology graph.
    /// </summary>
    public static int LinkRevision { get { lock (s_gate) return s_linkRevision; } }

    /// <summary>Total number of jobs currently tracked (all statuses).</summary>
    public static int Count { get { lock (s_gate) return s_records.Count; } }

    /// <summary>Whether any open or claimed bridge job currently exists.</summary>
    public static bool HasUncompletedJobs { get { lock (s_gate) return s_uncompletedCount > 0; } }

    /// <summary>
    /// Raised on the server when the registry changes: <c>(fullSnapshot, changedJobId)</c>.
    /// <see cref="RoadTopologyService"/> uses this to push a single-record update or full copy to synced clients.
    /// </summary>
    internal static event Action<bool, string?>? Changed;

    /// <summary>Canonical lowercase status token for the public API.</summary>
    public static string StatusToken(BridgeJobStatus status) => status switch
    {
        BridgeJobStatus.Open => "open",
        BridgeJobStatus.Claimed => "claimed",
        BridgeJobStatus.Completed => "completed",
        BridgeJobStatus.Restored => "restored",
        _ => "open",
    };

    /// <summary>Parses a lowercase (or case-insensitive) status token.</summary>
    public static bool TryParseStatus(string? token, out BridgeJobStatus status)
    {
        status = BridgeJobStatus.Open;
        if (string.IsNullOrEmpty(token)) return false;
        switch (token!.Trim().ToLowerInvariant())
        {
            case "open": status = BridgeJobStatus.Open; return true;
            case "claimed": status = BridgeJobStatus.Claimed; return true;
            case "completed": status = BridgeJobStatus.Completed; return true;
            case "restored": status = BridgeJobStatus.Restored; return true;
            default: return false;
        }
    }

    /// <summary>Clears the registry on world unload or reset.</summary>
    public static void Reset()
    {
        BridgeJobMonitor.Reset();
        bool hadAny;
        bool hadLinks;
        lock (s_gate)
        {
            hadAny = s_hasRegistry || s_enabled || s_records.Count > 0;
            hadLinks = s_uncompletedCount > 0;
            s_records.Clear();
            s_indexById.Clear();
            s_enabled = false;
            s_hasRegistry = false;
            s_uncompletedCount = 0;
            s_lastUpdatedJobId = null;
            RebuildSpatialCachesLocked();
            if (hadAny) s_revision++;
            if (hadLinks) s_linkRevision++;
        }
        if (hadAny) RaiseChanged(fullSnapshot: true, null);
    }

    /// <summary>Returns a thread-safe snapshot of all records in canonical world order.</summary>
    public static List<BridgeJobRecord> Snapshot()
    {
        lock (s_gate) return new List<BridgeJobRecord>(s_records);
    }

    /// <summary>Returns a thread-safe snapshot of all open or claimed records.</summary>
    public static List<BridgeJobRecord> UncompletedSnapshot()
    {
        lock (s_gate)
        {
            if (s_uncompletedCount == 0) return new List<BridgeJobRecord>();
            var list = new List<BridgeJobRecord>(s_uncompletedCount);
            foreach (BridgeJobRecord r in s_records)
                if (r.IsUncompleted) list.Add(r);
            return list;
        }
    }

    /// <summary>Returns a thread-safe snapshot of all completed or restored records.</summary>
    public static List<BridgeJobRecord> CompletedOrRestoredSnapshot()
    {
        lock (s_gate)
        {
            int completed = s_records.Count - s_uncompletedCount;
            if (completed <= 0) return new List<BridgeJobRecord>();
            var list = new List<BridgeJobRecord>(completed);
            foreach (BridgeJobRecord r in s_records)
                if (!r.IsUncompleted) list.Add(r);
            return list;
        }
    }

    /// <summary>Returns all job ids in canonical world order (empty when not ready).</summary>
    public static IList<string> GetJobIds()
    {
        lock (s_gate)
        {
            if (!s_enabled || !s_hasRegistry || s_records.Count == 0)
                return Array.Empty<string>();
            var ids = new string[s_records.Count];
            for (int i = 0; i < s_records.Count; i++)
                ids[i] = s_records[i].JobId;
            return ids;
        }
    }

    /// <summary>Looks up a job by its stable id.</summary>
    public static bool TryGet(string? jobId, out BridgeJobRecord? record)
    {
        record = null;
        if (string.IsNullOrEmpty(jobId)) return false;
        lock (s_gate)
        {
            if (!s_indexById.TryGetValue(jobId!, out int idx)) return false;
            record = s_records[idx];
            return true;
        }
    }

    /// <summary>Finds the bridge job record matching <paramref name="crossing"/> by bank endpoints, or null.</summary>
    public static BridgeJobRecord? FindForCrossing(RoadCrossing? crossing, float radius = BridgeLayout.SameSiteRadius)
    {
        if (crossing == null) return null;
        lock (s_gate)
        {
            if (s_records.Count == 0) return null;
            for (int i = 0; i < s_records.Count; i++)
                if (s_records[i].MatchesCrossing(crossing, radius))
                    return s_records[i];
            return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="crossing"/> is omitted from the road topology graph because it has an uncompleted
    /// (<c>open</c> or <c>claimed</c>) bridge job. The one owner of linking a crossing in the topology (docs/OWNERS.md).
    /// </summary>
    public static bool BlocksTopologyLink(RoadCrossing? crossing)
    {
        if (crossing == null) return false;
        return BlocksTopologyEnds(crossing.FromBank, crossing.ToBank);
    }

    internal static bool BlocksTopologyEnds(Vector2 fromBank, Vector2 toBank)
    {
        lock (s_gate)
        {
            if (s_uncompletedCount == 0) return false;
            for (int i = 0; i < s_records.Count; i++)
            {
                BridgeJobRecord rec = s_records[i];
                if (rec.IsUncompleted && rec.MatchesEnds(fromBank, toBank, BridgeLayout.SameSiteRadius))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Replaces the registry with the given records and enabled state (server-side after generation or reconciliation).
    /// </summary>
    public static void SetAll(IReadOnlyList<BridgeJobRecord> records, bool enabled, bool bumpLinkRevision = true)
    {
        var sorted = new List<BridgeJobRecord>(records);
        sorted.Sort(BridgeJobRecord.CompareCanonical);
        lock (s_gate)
        {
            s_records.Clear();
            s_indexById.Clear();
            int uncompleted = 0;
            for (int i = 0; i < sorted.Count; i++)
            {
                s_records.Add(sorted[i]);
                s_indexById[sorted[i].JobId] = i;
                if (sorted[i].IsUncompleted) uncompleted++;
            }
            s_enabled = enabled;
            s_hasRegistry = true;
            s_uncompletedCount = uncompleted;
            s_lastUpdatedJobId = null;
            RebuildSpatialCachesLocked();
            s_revision++;
            if (bumpLinkRevision) s_linkRevision++;
        }
        BridgeJobMonitor.Reset();
        RaiseChanged(fullSnapshot: true, null);
    }

    /// <summary>
    /// Reconciles earlier bridge jobs against a newly generated network's crossings:
    /// <list type="bullet">
    /// <item>Keeps <c>completed</c> and <c>restored</c> jobs whose crossing still exists (even when jobs are turned off,
    /// so player bridges are never overwritten).</item>
    /// <item>Keeps jobs in <see cref="NetworkCutoff.Excludes"/> zones whose crossing still exists.</item>
    /// <item>Preserves existing job IDs across minor bank endpoint shifts when matched by bank endpoints.</item>
    /// <item>Retires jobs whose crossing is absent from the network.</item>
    /// </list>
    /// </summary>
    public static List<BridgeJobRecord> Reconcile(
        IReadOnlyList<BridgeJobRecord>? previousRecords,
        IReadOnlyList<BridgeJobRecord> newlySelected,
        IReadOnlyList<RoadCrossing> currentCrossings,
        WorldGenerator? world,
        RoadRules rules,
        bool enabled,
        Func<Vector2s, bool>? isZoneExcluded = null)
    {
        List<RoadCrossing> distinct = BridgeLayout.DistinctSites(currentCrossings);
        Func<Vector2s, bool> zoneExcluded = isZoneExcluded ?? NetworkCutoff.Excludes;
        var kept = new List<BridgeJobRecord>();
        var matchedCrossings = new HashSet<RoadCrossing>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);

        if (previousRecords != null)
        {
            foreach (BridgeJobRecord prev in previousRecords)
            {
                RoadCrossing? match = FindMatchingCrossing(distinct, prev);
                if (match == null) continue; // Crossing gone: retire job.

                bool excludedZone = zoneExcluded(ZoneSystem.GetZone(prev.FromBank))
                    || zoneExcluded(ZoneSystem.GetZone(prev.ToBank))
                    || zoneExcluded(ZoneSystem.GetZone(prev.Center));
                bool mustKeep = prev.Status == BridgeJobStatus.Completed
                    || prev.Status == BridgeJobStatus.Restored
                    || excludedZone;
                if (!mustKeep) continue;

                float deckHeight = world != null
                    ? BridgeStructures.DeckHeight(match, world, rules)
                    : prev.DeckHeight;
                kept.Add(prev.WithUpdatedGeometry(match, deckHeight));
                matchedCrossings.Add(match);
                usedIds.Add(prev.JobId);
            }
        }

        if (enabled)
        {
            foreach (BridgeJobRecord candidate in newlySelected)
            {
                RoadCrossing? match = FindMatchingCrossing(distinct, candidate);
                if (match != null && matchedCrossings.Contains(match))
                    continue; // Already covered by a kept completed/restored/excluded record.

                BridgeJobRecord finalRecord = candidate;
                // Preserve previous job id (and claim metadata) if an earlier open/claimed job matched these banks.
                if (previousRecords != null && match != null)
                {
                    foreach (BridgeJobRecord prev in previousRecords)
                    {
                        if (!prev.IsUncompleted || usedIds.Contains(prev.JobId)) continue;
                        if (prev.MatchesCrossing(match, RoadCrossing.SharedBankRadius))
                        {
                            finalRecord = new BridgeJobRecord(
                                prev.JobId, candidate.Center, candidate.FromBank, candidate.ToBank,
                                candidate.SpanMeters, candidate.DeckHeight, candidate.WaterLevel,
                                candidate.Biome, candidate.CrossingType, candidate.Kit, candidate.Priority,
                                candidate.IslandId, candidate.RuinTier, candidate.LeaveAbutments,
                                prev.Status, prev.OwnerModGuid, prev.AssigneeId, prev.ChangedWorldTime);
                            break;
                        }
                    }
                }

                if (usedIds.Add(finalRecord.JobId))
                {
                    kept.Add(finalRecord);
                    if (match != null) matchedCrossings.Add(match);
                }
            }
        }

        kept.Sort(BridgeJobRecord.CompareCanonical);
        return kept;
    }

    private static RoadCrossing? FindMatchingCrossing(List<RoadCrossing> crossings, BridgeJobRecord record)
    {
        RoadCrossing? best = null;
        float bestDist = float.PositiveInfinity;
        for (int i = 0; i < crossings.Count; i++)
        {
            RoadCrossing c = crossings[i];
            if (!record.MatchesCrossing(c, RoadCrossing.SharedBankRadius)) continue;
            float d = Vector2.Distance(c.Center, record.Center2D);
            if (d < bestDist) { bestDist = d; best = c; }
        }
        return best;
    }

    private static (HashSet<RoadCrossing>? portOnlyLinks, HashSet<RoadCrossing>? requiredOnlyLinks) AnalyzeLinkImportanceOnGrid(
        IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<(string name, Vector2 position, float radius)> locations,
        RoadRules rules,
        Vector2? spawnPosition = null)
    {
        if (crossings.Count == 0 || locations.Count == 0)
            return (null, null);

        var sourcePoints = new List<RoadTopology.SourcePoint>();
        foreach (RoadSpatialGrid.RoadPoint p in RoadSpatialGrid.SnapshotAllRoadPoints())
            if (!p.cutOnly) sourcePoints.Add(new RoadTopology.SourcePoint(p.p, p.h, p.w, p.IsRoad));
        if (sourcePoints.Count == 0)
            return (null, null);

        var stairLinks = new List<RoadTopology.SourceLink>();
        foreach (StairRun run in StairStructures.Runs)
            stairLinks.Add(RoadNetworkGenerator.TopologyLink(run));

        return BridgeJobSelector.AnalyzeLinkImportance(sourcePoints, crossings, stairLinks, locations, rules, spawnPosition: spawnPosition);
    }

    /// <summary>
    /// Post-generation entry called by <see cref="RoadNetworkGenerator.CompleteGeneration"/> after all roads,
    /// stairs and crossings are finalized and canonically sorted.
    /// </summary>
    internal static void SelectAndReconcile(
        WorldGenerator world,
        RoadRules rules,
        IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadNetworkGenerator.IslandWork> islands,
        IReadOnlyList<BridgeJobRecord>? previousRecords)
    {
        BridgeJobConfig config = rules.BridgeJobs;
        int seed = world.GetSeed();
        int starterIslandId = -1;
        Vector2? spawnPos = null;
        for (int i = 0; i < islands.Count; i++)
        {
            if (islands[i].Spawn is Vector3 sp)
            {
                starterIslandId = islands[i].Island.Id;
                spawnPos = new Vector2(sp.x, sp.z);
                break;
            }
        }

        int IslandOf(RoadCrossing c)
        {
            for (int i = 0; i < islands.Count; i++)
                if (islands[i].Island.ContainsPoint(c.Center.x, c.Center.y))
                    return islands[i].Island.Id;
            return c.Island;
        }

        double worldTime = CurrentWorldTime();
        List<BridgeJobRecord> selected;
        if (config.Enabled)
        {
            var locations = new List<(string name, Vector2 position, float radius)>();
            for (int i = 0; i < islands.Count; i++)
            {
                foreach (var loc in islands[i].Locations)
                    locations.Add((loc.name, new Vector2(loc.position.x, loc.position.z), loc.radius));
            }
            var (portOnlyLinks, requiredOnlyLinks) = AnalyzeLinkImportanceOnGrid(crossings, locations, rules, spawnPos);

            selected = BridgeJobSelector.Select(
                crossings,
                seed,
                config,
                world,
                rules,
                islandOf: IslandOf,
                starterIslandId: starterIslandId,
                isImportantLink: requiredOnlyLinks != null ? c => requiredOnlyLinks.Contains(c) : null,
                worldTime: worldTime,
                isPortOnlyLink: portOnlyLinks != null ? c => portOnlyLinks.Contains(c) : null);
        }
        else
        {
            selected = new List<BridgeJobRecord>();
        }

        List<BridgeJobRecord> reconciled = Reconcile(previousRecords, selected, crossings, world, rules, config.Enabled);
        SetAll(reconciled, enabled: config.Enabled, bumpLinkRevision: true);
        if (config.Enabled || reconciled.Count > 0)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                $"[BRIDGEJOBS] Registry finalized (enabled={config.Enabled}): {reconciled.Count} job(s), " +
                $"{s_uncompletedCount} open/claimed.");
        }
    }

    /// <summary>
    /// Staged island publication entry called by <see cref="RoadNetworkGenerator.PublishStagedIsland"/>:
    /// runs the same port-only and required-location link-importance analysis as <see cref="SelectAndReconcile"/>
    /// so staged islands receive identical bridge jobs to full-world generation.
    /// </summary>
    internal static int PublishStagedIslandJobs(
        WorldGenerator world,
        RoadRules rules,
        RoadNetworkGenerator.IslandWork islandWork,
        IReadOnlyList<RoadCrossing> islandCrossings)
    {
        BridgeJobConfig config = rules.BridgeJobs;
        if (!config.Enabled) return 0;

        var locations = new List<(string name, Vector2 position, float radius)>(islandWork.Locations.Count);
        foreach (var loc in islandWork.Locations)
            locations.Add((loc.name, new Vector2(loc.position.x, loc.position.z), loc.radius));

        Vector2? spawnPos = islandWork.Spawn is Vector3 sp ? new Vector2(sp.x, sp.z) : null;
        var (portOnlyLinks, requiredOnlyLinks) = AnalyzeLinkImportanceOnGrid(islandCrossings, locations, rules, spawnPos);
        int added = PublishIslandJobs(
            islandId: islandWork.Island.Id,
            isStarterIsland: islandWork.Spawn.HasValue,
            islandCrossings: islandCrossings,
            worldSeed: world.GetSeed(),
            config: config,
            world: world,
            rules: rules,
            isImportantLink: requiredOnlyLinks != null ? c => requiredOnlyLinks.Contains(c) : null,
            isPortOnlyLink: portOnlyLinks != null ? c => portOnlyLinks.Contains(c) : null);

        if (added > 0)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                $"[BRIDGEJOBS] Staged island {islandWork.Island.Id}: added {added} bridge job(s) ({Count} total, {s_uncompletedCount} open/claimed).");
        }
        return added;
    }

    /// <summary>
    /// Staged generation helper: scores only a newly published island and appends its chosen jobs deterministically,
    /// bumping Revision and LinkRevision when any record is added.
    /// </summary>
    public static int PublishIslandJobs(
        int islandId,
        bool isStarterIsland,
        IEnumerable<RoadCrossing> islandCrossings,
        int worldSeed,
        BridgeJobConfig config,
        WorldGenerator? world,
        RoadRules rules,
        Func<RoadCrossing, Heightmap.Biome>? biomeOf = null,
        Func<RoadCrossing, bool>? isImportantLink = null,
        Func<Vector2s, bool>? isZoneExcluded = null,
        Func<RoadCrossing, bool>? isAlreadyBuilt = null,
        Func<RoadCrossing, bool>? isPortOnlyLink = null)
    {
        if (!config.Enabled) return 0;
        List<BridgeJobRecord> chosen = BridgeJobSelector.SelectForIsland(
            islandId, isStarterIsland, islandCrossings, worldSeed, config, world, rules,
            biomeOf, isImportantLink, isZoneExcluded, isAlreadyBuilt, CurrentWorldTime(), isPortOnlyLink);
        if (chosen.Count == 0)
        {
            lock (s_gate)
            {
                s_enabled = true;
                s_hasRegistry = true;
                RebuildSpatialCachesLocked();
            }
            return 0;
        }

        int added = 0;
        lock (s_gate)
        {
            s_enabled = true;
            s_hasRegistry = true;
            foreach (BridgeJobRecord rec in chosen)
            {
                if (s_indexById.ContainsKey(rec.JobId)) continue;
                s_records.Add(rec);
                if (rec.IsUncompleted) s_uncompletedCount++;
                added++;
            }
            if (added > 0)
            {
                s_records.Sort(BridgeJobRecord.CompareCanonical);
                s_indexById.Clear();
                for (int i = 0; i < s_records.Count; i++)
                    s_indexById[s_records[i].JobId] = i;
                s_revision++;
                s_linkRevision++;
            }
            RebuildSpatialCachesLocked();
        }
        if (added > 0)
            RaiseChanged(fullSnapshot: true, null);
        return added;
    }

    // --------------------------------------------------------- Server-authoritative lifecycle mutations

    internal static bool TryClaim(string? jobId, string? ownerModGuid, string? assigneeId, out string reason, bool requireServer = true)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }
        if (string.IsNullOrWhiteSpace(ownerModGuid)) { reason = "ownerModGuid is required"; return false; }
        if (string.IsNullOrWhiteSpace(assigneeId)) { reason = "assigneeId is required"; return false; }

        string owner = ownerModGuid!.Trim();
        string assignee = assigneeId!.Trim();
        bool mutated = false;
        lock (s_gate)
        {
            if (!s_indexById.TryGetValue(jobId!, out int idx))
            {
                reason = $"unknown bridge job '{jobId}'";
                return false;
            }
            BridgeJobRecord current = s_records[idx];
            if (current.Status == BridgeJobStatus.Claimed)
            {
                if (string.Equals(current.OwnerModGuid, owner, StringComparison.Ordinal)
                    && string.Equals(current.AssigneeId, assignee, StringComparison.Ordinal))
                    return true; // Idempotent for the same owner and assignee.
                reason = $"bridge job '{jobId}' is already claimed by '{current.AssigneeId}' ({current.OwnerModGuid})";
                return false;
            }
            if (current.Status != BridgeJobStatus.Open)
            {
                reason = $"bridge job '{jobId}' is already {StatusToken(current.Status)}";
                return false;
            }
            s_records[idx] = current.WithStatus(BridgeJobStatus.Claimed, owner, assignee, CurrentWorldTime());
            s_lastUpdatedJobId = jobId;
            s_revision++;
            RebuildSpatialCachesLocked();
            mutated = true;
        }

        if (mutated)
        {
            PersistIfPossible();
            RaiseChanged(fullSnapshot: false, jobId);
        }
        return true;
    }

    internal static bool TryAbandon(string? jobId, string? ownerModGuid, out string reason, bool requireServer = true)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }

        string owner = ownerModGuid?.Trim() ?? "";
        lock (s_gate)
        {
            if (!s_indexById.TryGetValue(jobId!, out int idx))
            {
                reason = $"unknown bridge job '{jobId}'";
                return false;
            }
            BridgeJobRecord current = s_records[idx];
            if (current.Status != BridgeJobStatus.Claimed)
            {
                reason = $"bridge job '{jobId}' cannot be abandoned from status '{StatusToken(current.Status)}'";
                return false;
            }
            if (current.OwnerModGuid.Length > 0 && owner.Length > 0
                && !string.Equals(current.OwnerModGuid, owner, StringComparison.Ordinal))
            {
                reason = $"bridge job '{jobId}' is owned by '{current.OwnerModGuid}', not '{owner}'";
                return false;
            }
            s_records[idx] = current.WithStatus(BridgeJobStatus.Open, "", "", CurrentWorldTime());
            s_lastUpdatedJobId = jobId;
            s_revision++;
            RebuildSpatialCachesLocked();
        }

        PersistIfPossible();
        RaiseChanged(fullSnapshot: false, jobId);
        return true;
    }

    internal static bool TryComplete(string? jobId, string? ownerModGuid, string? completedById, out string reason,
        bool requireServer = true, bool? completedByPlayerPieces = null)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }

        string owner = ownerModGuid?.Trim() ?? "";
        string completer = completedById?.Trim() ?? "";
        BridgeJobRecord? snapshotForCheck;
        lock (s_gate)
        {
            if (!s_indexById.TryGetValue(jobId!, out int idxCheck))
            {
                reason = $"unknown bridge job '{jobId}'";
                return false;
            }
            snapshotForCheck = s_records[idxCheck];
        }
        bool byPlayerPieces = completedByPlayerPieces ?? BridgeJobEvaluator.HasPlayerPiecesInSpan(snapshotForCheck);

        lock (s_gate)
        {
            if (!s_indexById.TryGetValue(jobId!, out int idx))
            {
                reason = $"unknown bridge job '{jobId}'";
                return false;
            }
            BridgeJobRecord current = s_records[idx];
            if (!current.IsUncompleted)
            {
                reason = $"bridge job '{jobId}' is already {StatusToken(current.Status)}";
                return false;
            }
            if (current.Status == BridgeJobStatus.Claimed && current.OwnerModGuid.Length > 0 && owner.Length > 0
                && !string.Equals(current.OwnerModGuid, owner, StringComparison.Ordinal))
            {
                reason = $"bridge job '{jobId}' is claimed by '{current.OwnerModGuid}', not '{owner}'";
                return false;
            }
            s_records[idx] = current.WithStatus(BridgeJobStatus.Completed,
                owner.Length > 0 ? owner : current.OwnerModGuid,
                completer.Length > 0 ? completer : current.AssigneeId,
                CurrentWorldTime(),
                completedByPlayerPieces: byPlayerPieces);
            s_uncompletedCount = Math.Max(0, s_uncompletedCount - 1);
            s_lastUpdatedJobId = jobId;
            s_revision++;
            s_linkRevision++;
            RebuildSpatialCachesLocked();
        }

        BridgeJobMonitor.NotifyJobStatusChanged(jobId!);
        StructurePlans.InvalidatePlans();
        PersistIfPossible();
        RaiseChanged(fullSnapshot: false, jobId);
        return true;
    }

    internal static bool TryMarkRestored(string? jobId, string? ownerModGuid, out string reason, bool requireServer = true)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }

        string owner = ownerModGuid?.Trim() ?? "";
        lock (s_gate)
        {
            if (!s_indexById.TryGetValue(jobId!, out int idx))
            {
                reason = $"unknown bridge job '{jobId}'";
                return false;
            }
            BridgeJobRecord current = s_records[idx];
            if (!current.IsUncompleted)
            {
                reason = $"bridge job '{jobId}' is already {StatusToken(current.Status)}";
                return false;
            }
            s_records[idx] = current.WithStatus(BridgeJobStatus.Restored,
                owner.Length > 0 ? owner : current.OwnerModGuid,
                current.AssigneeId,
                CurrentWorldTime());
            s_uncompletedCount = Math.Max(0, s_uncompletedCount - 1);
            s_lastUpdatedJobId = jobId;
            s_revision++;
            s_linkRevision++;
            RebuildSpatialCachesLocked();
        }

        BridgeJobMonitor.NotifyJobStatusChanged(jobId!);
        StructurePlans.InvalidatePlans();
        PersistIfPossible();
        RaiseChanged(fullSnapshot: false, jobId);
        return true;
    }

    /// <summary>
    /// Reopens a <see cref="BridgeJobStatus.Completed"/> or <see cref="BridgeJobStatus.Restored"/> job back to
    /// <see cref="BridgeJobStatus.Open"/> (e.g. after <c>zones_reset</c> or bridge destruction while loaded).
    /// Bumps <see cref="LinkRevision"/> so <see cref="RoadTopologyService"/> drops the crossing link and pushes updates,
    /// invalidates structure plans so the ruin can be laid again, and persists immediately. Server/host only.
    /// </summary>
    internal static bool TryReopen(string? jobId, string? reasonNote, out string reason, bool requireServer = true)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }

        BridgeJobStatus previousStatus;
        lock (s_gate)
        {
            if (!s_indexById.TryGetValue(jobId!, out int idx))
            {
                reason = $"unknown bridge job '{jobId}'";
                return false;
            }
            BridgeJobRecord current = s_records[idx];
            if (current.IsUncompleted)
            {
                reason = $"bridge job '{jobId}' is already {StatusToken(current.Status)}";
                return false;
            }
            previousStatus = current.Status;
            s_records[idx] = current.WithStatus(BridgeJobStatus.Open, "", "", CurrentWorldTime());
            s_uncompletedCount++;
            s_lastUpdatedJobId = jobId;
            s_revision++;
            s_linkRevision++;
            RebuildSpatialCachesLocked();
        }

        BridgeJobMonitor.NotifyJobStatusChanged(jobId!);
        StructurePlans.InvalidatePlans();
        PersistIfPossible();
        RaiseChanged(fullSnapshot: false, jobId);
        string note = string.IsNullOrWhiteSpace(reasonNote) ? "re-check failed" : reasonNote!.Trim();
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"[BRIDGEJOBS] Reopened bridge job '{jobId}' ({StatusToken(previousStatus)} -> open): {note}");
        return true;
    }

    // --------------------------------------------------------- Persistence (ProceduralRoads_BridgeJobs)

    /// <summary>Serializes the entire registry in versioned binary format (<c>PBJ1</c>).</summary>
    public static byte[] Serialize()
    {
        lock (s_gate)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(FormatVersion);
                w.Write(s_enabled);
                w.Write(s_records.Count);
                for (int i = 0; i < s_records.Count; i++)
                    WriteRecord(w, s_records[i]);
            }
            return ms.ToArray();
        }
    }

    /// <summary>Loads the registry from <c>ProceduralRoads_BridgeJobs</c> bytes. Null/empty loads cleanly as disabled with 0 jobs.</summary>
    public static void Load(byte[]? data)
    {
        if (data == null || data.Length == 0)
        {
            Reset();
            return;
        }

        (bool enabled, List<BridgeJobRecord> loaded) = Deserialize(data);
        SetAll(loaded, enabled: enabled, bumpLinkRevision: true);
    }

    /// <summary>Decodes a full registry payload without mutating static state.</summary>
    public static (bool enabled, List<BridgeJobRecord> records) Deserialize(byte[] data)
    {
        if (data == null || data.Length == 0)
            return (false, new List<BridgeJobRecord>());

        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);
        int magic = r.ReadInt32();
        if (magic != Magic)
            throw new InvalidDataException($"unknown bridge jobs magic 0x{magic:x8}");
        int format = r.ReadInt32();
        if (format != FormatVersion)
            throw new InvalidDataException($"unknown bridge jobs format {format}");
        bool enabled = r.ReadBoolean();
        int count = r.ReadInt32();
        if (count < 0 || count > MaxSavedJobs)
            throw new InvalidDataException($"invalid bridge jobs count {count}");

        var records = new List<BridgeJobRecord>(count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            BridgeJobRecord rec = ReadRecord(r);
            if (!seen.Add(rec.JobId))
                throw new InvalidDataException($"duplicate bridge job id '{rec.JobId}'");
            records.Add(rec);
        }
        if (ms.Position != ms.Length)
            throw new InvalidDataException("bridge jobs record runs past its end");
        return (enabled, records);
    }

    /// <summary>Serializes one record for incremental client sync after a status transition.</summary>
    internal static byte[] SerializeSingle(BridgeJobRecord record)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(FormatVersion);
            WriteRecord(w, record);
        }
        return ms.ToArray();
    }

    /// <summary>Deserializes one record from <see cref="SerializeSingle"/>.</summary>
    internal static BridgeJobRecord DeserializeSingle(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);
        int magic = r.ReadInt32();
        if (magic != Magic)
            throw new InvalidDataException($"unknown bridge job update magic 0x{magic:x8}");
        int format = r.ReadInt32();
        if (format != FormatVersion)
            throw new InvalidDataException($"unknown bridge job update format {format}");
        BridgeJobRecord rec = ReadRecord(r);
        if (ms.Position != ms.Length)
            throw new InvalidDataException("bridge job update runs past its end");
        return rec;
    }

    /// <summary>Client: installs a full snapshot received from the server.</summary>
    internal static bool ApplyClientSnapshot(byte[] data)
    {
        try
        {
            (bool enabled, List<BridgeJobRecord> loaded) = Deserialize(data);
            SetAll(loaded, enabled: enabled, bumpLinkRevision: true);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("[BRIDGEJOBS] Ignored malformed client snapshot: " + e.Message);
            return false;
        }
    }

    /// <summary>Client: applies a single-record status update received from the server.</summary>
    internal static bool ApplyClientUpdate(byte[] data)
    {
        try
        {
            BridgeJobRecord updated = DeserializeSingle(data);
            bool linkChanged;
            lock (s_gate)
            {
                if (!s_indexById.TryGetValue(updated.JobId, out int idx))
                {
                    s_records.Add(updated);
                    s_records.Sort(BridgeJobRecord.CompareCanonical);
                    s_indexById.Clear();
                    int uncompleted = 0;
                    for (int i = 0; i < s_records.Count; i++)
                    {
                        s_indexById[s_records[i].JobId] = i;
                        if (s_records[i].IsUncompleted) uncompleted++;
                    }
                    linkChanged = uncompleted != s_uncompletedCount;
                    s_uncompletedCount = uncompleted;
                }
                else
                {
                    bool wasUncompleted = s_records[idx].IsUncompleted;
                    s_records[idx] = updated;
                    linkChanged = wasUncompleted != updated.IsUncompleted;
                    if (wasUncompleted && !updated.IsUncompleted) s_uncompletedCount = Math.Max(0, s_uncompletedCount - 1);
                    else if (!wasUncompleted && updated.IsUncompleted) s_uncompletedCount++;
                }
                s_hasRegistry = true;
                s_revision++;
                if (linkChanged) s_linkRevision++;
                RebuildSpatialCachesLocked();
            }
            RaiseChanged(fullSnapshot: false, updated.JobId);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("[BRIDGEJOBS] Ignored malformed client update: " + e.Message);
            return false;
        }
    }

    private static void WriteRecord(BinaryWriter w, BridgeJobRecord rec)
    {
        w.Write(rec.JobId);
        WriteVec3(w, rec.Center);
        WriteVec3(w, rec.FromBank);
        WriteVec3(w, rec.ToBank);
        w.Write(rec.SpanMeters);
        w.Write(rec.DeckHeight);
        w.Write(rec.WaterLevel);
        w.Write(rec.Biome);
        w.Write(rec.CrossingType);
        w.Write(rec.Kit);
        w.Write(rec.Priority);
        w.Write(rec.IslandId);
        w.Write((byte)rec.RuinTier);
        w.Write(rec.LeaveAbutments);
        w.Write((byte)rec.Status);
        w.Write(rec.OwnerModGuid);
        w.Write(rec.AssigneeId);
        w.Write(rec.ChangedWorldTime);
        w.Write(rec.CompletedByPlayerPieces);
    }

    private static BridgeJobRecord ReadRecord(BinaryReader r)
    {
        string jobId = ReadBoundedString(r, "jobId");
        if (jobId.Length == 0) throw new InvalidDataException("empty bridge job id");
        Vector3 center = ReadFiniteVec3(r, "center");
        Vector3 fromBank = ReadFiniteVec3(r, "fromBank");
        Vector3 toBank = ReadFiniteVec3(r, "toBank");
        float span = ReadFiniteFloat(r, "spanMeters");
        if (span <= 0f) throw new InvalidDataException($"non-positive span {span}");
        float deckHeight = ReadFiniteFloat(r, "deckHeight");
        float waterLevel = ReadFiniteFloat(r, "waterLevel");
        int biome = r.ReadInt32();
        string crossingType = ReadBoundedString(r, "crossingType");
        string kit = ReadBoundedString(r, "kit");
        int priority = r.ReadInt32();
        int islandId = r.ReadInt32();
        byte tierRaw = r.ReadByte();
        if (!Enum.IsDefined(typeof(BridgeJobRuinTier), (int)tierRaw))
            throw new InvalidDataException($"unknown ruin tier {tierRaw}");
        bool leaveAbutments = r.ReadBoolean();
        byte statusRaw = r.ReadByte();
        if (!Enum.IsDefined(typeof(BridgeJobStatus), (int)statusRaw))
            throw new InvalidDataException($"unknown job status {statusRaw}");
        string ownerModGuid = ReadBoundedString(r, "ownerModGuid");
        string assigneeId = ReadBoundedString(r, "assigneeId");
        double changedTime = r.ReadDouble();
        if (double.IsNaN(changedTime) || double.IsInfinity(changedTime))
            throw new InvalidDataException($"non-finite changedWorldTime {changedTime}");
        bool completedByPlayerPieces = r.ReadBoolean();

        return new BridgeJobRecord(
            jobId, center, fromBank, toBank, span, deckHeight, waterLevel, biome,
            crossingType, kit, priority, islandId, (BridgeJobRuinTier)tierRaw, leaveAbutments,
            (BridgeJobStatus)statusRaw, ownerModGuid, assigneeId, changedTime, completedByPlayerPieces);
    }

    private static void WriteVec3(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }

    private static Vector3 ReadFiniteVec3(BinaryReader r, string name) =>
        new(ReadFiniteFloat(r, name + ".x"), ReadFiniteFloat(r, name + ".y"), ReadFiniteFloat(r, name + ".z"));

    private static float ReadFiniteFloat(BinaryReader r, string name)
    {
        float f = r.ReadSingle();
        if (float.IsNaN(f) || float.IsInfinity(f))
            throw new InvalidDataException($"non-finite {name}");
        return f;
    }

    private static string ReadBoundedString(BinaryReader r, string name)
    {
        string s = r.ReadString();
        if (s.Length > MaxStringLength)
            throw new InvalidDataException($"{name} exceeds max length {MaxStringLength}");
        return s;
    }

#if ROADS_TESTS
    internal static Func<double>? WorldTimeOverride { get; set; }
#endif

    internal static double CurrentWorldTime()
    {
#if ROADS_TESTS
        if (WorldTimeOverride != null) return WorldTimeOverride();
        return 0.0;
#else
        return ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0.0;
#endif
    }

    private static void PersistIfPossible()
    {
        if (RoadLifecycleManager.WritesTheNetwork)
            RoadNetworkPersistence.SaveBridgeJobs();
    }

    private static void RaiseChanged(bool fullSnapshot, string? jobId)
    {
        Action<bool, string?>? handlers = Changed;
        if (handlers != null)
        {
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<bool, string?>)d)(fullSnapshot, jobId); }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError("[BRIDGEJOBS] Change listener failed: " + e);
                }
            }
        }
        RoadBridgeJobsApi.NotifyJobsChanged();
    }
}
