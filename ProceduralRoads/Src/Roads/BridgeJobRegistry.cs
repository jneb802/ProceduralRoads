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
            IslandId, LeaveAbutments, status, ownerModGuid, assigneeId, worldTime,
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
/// <para>The record also holds the network's bridge-job settings (<see cref="Config"/>, the snapshot its generation took).
/// "Disabled" (<see cref="BridgeJobConfig.Enabled"/> false) means no jobs are selected; every record kept (a completed or
/// restored player bridge, a job in a zone the network leaves as it is) keeps its protection: its corridor caches,
/// <see cref="HasActiveJobs"/>, <see cref="Ready"/> (so the monitor keeps checking it) and <see cref="GetJobIds"/> answer for it
/// whatever the setting.</para>
/// <para>Ownership: a lifecycle mutation names a non-empty owner mod and is refused on a job another owner claimed; only the
/// server's own path (<c>admin</c>: the console's admin commands) passes that check. Automatic completion names Procedural
/// Roads as its owner and so completes only jobs no other mod claimed.</para>
/// </summary>
public static class BridgeJobRegistry
{
    internal const string RecordName = "ProceduralRoads_BridgeJobs";
    internal const int FormatVersion = 1;
    private const int Magic = 0x314A4250; // "PBJ1"
    private const int MaxSavedJobs = 100_000;
    /// <summary>The longest text a record holds (job id, owner, assignee, type, kit): refused past it when given
    /// (<see cref="TryClaim"/> and the other mutations) and when read (<see cref="ReadRecord"/>).</summary>
    internal const int MaxStringLength = 512;

    private static readonly object s_gate = new();
    private static readonly List<BridgeJobRecord> s_records = new();
    private static readonly Dictionary<string, int> s_indexById = new(StringComparer.Ordinal);
    private static BridgeJobConfig s_config = BridgeJobConfig.Default;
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

    /// <summary>Lock-free check of whether at least one job is registered, whatever <see cref="Enabled"/> says (a kept record keeps its corridor).</summary>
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
        if (!s_hasRegistry || s_records.Count == 0)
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

    /// <summary>Whether the network currently in hand on this peer selects bridge jobs (<see cref="Config"/>).</summary>
    public static bool Enabled { get { lock (s_gate) return s_config.Enabled; } }

    /// <summary>The network's bridge-job settings: the snapshot its generation took, saved and sent with its records
    /// (<see cref="Serialize"/>); <see cref="BridgeJobConfig.Default"/> with none.</summary>
    internal static BridgeJobConfig Config { get { lock (s_gate) return s_config; } }

    /// <summary>Whether a network in hand on this peer has bridge jobs enabled or keeps any bridge job record (a completed or
    /// restored bridge stays protected and answered for when the setting is off).</summary>
    public static bool Ready { get { lock (s_gate) return s_hasRegistry && (s_config.Enabled || s_records.Count > 0); } }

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
    /// The server's modded clients are sent the changed registry from it (<see cref="SendWithTheNetwork"/>).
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
            hadAny = s_hasRegistry || s_config.Enabled || s_records.Count > 0;
            hadLinks = s_uncompletedCount > 0;
            s_records.Clear();
            s_indexById.Clear();
            s_config = BridgeJobConfig.Default;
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

    /// <summary>Returns all job ids in canonical world order, every record kept whatever <see cref="Enabled"/> says (empty with none).</summary>
    public static IList<string> GetJobIds()
    {
        lock (s_gate)
        {
            if (!s_hasRegistry || s_records.Count == 0)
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
    /// Whether <paramref name="crossing"/> is omitted from the road topology graph because its bridge job
    /// (<see cref="FindForCrossing"/>) is uncompleted (<c>open</c> or <c>claimed</c>). The one owner of linking a crossing in the
    /// topology (docs/OWNERS.md): RoadTopologyService.CollectCrossingLinks asks it for every crossing.
    /// </summary>
    public static bool BlocksTopologyLink(RoadCrossing? crossing) => BlocksTopologyLink(crossing, out _);

    /// <summary><see cref="BlocksTopologyLink(RoadCrossing?)"/>, with the crossing's bridge job (null where it has none): its link
    /// is the job's toggleable link in the topology.</summary>
    internal static bool BlocksTopologyLink(RoadCrossing? crossing, out BridgeJobRecord? job)
    {
        job = FindForCrossing(crossing);
        return job != null && job.IsUncompleted;
    }

    /// <summary>
    /// Replaces the registry with the given records and the network's bridge-job settings <paramref name="config"/>
    /// (after generation or reconciliation, a load, a client's snapshot).
    /// </summary>
    public static void SetAll(IReadOnlyList<BridgeJobRecord> records, BridgeJobConfig config, bool bumpLinkRevision = true) =>
        Install(records, config, bumpLinkRevision, resetMonitor: true);

    /// <summary>The whole registry from <paramref name="records"/>, in canonical order, with <paramref name="config"/>; the monitor
    /// forgets what it verified when <paramref name="resetMonitor"/> (a staged island's publish keeps the other islands' state).</summary>
    private static void Install(IReadOnlyList<BridgeJobRecord> records, BridgeJobConfig config, bool bumpLinkRevision, bool resetMonitor)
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
            s_config = config;
            s_hasRegistry = true;
            s_uncompletedCount = uncompleted;
            s_lastUpdatedJobId = null;
            RebuildSpatialCachesLocked();
            s_revision++;
            if (bumpLinkRevision) s_linkRevision++;
        }
        if (resetMonitor) BridgeJobMonitor.Reset();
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
                                candidate.IslandId, candidate.LeaveAbutments,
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

    /// <summary>Where a crossing site or a record stands among a run's <paramref name="islands"/>: the first island holding its
    /// centre, else one holding a bank, else the island its worker's tag names (<paramref name="tag"/>: <see cref="RoadCrossing.Island"/>,
    /// the run's island number, 1-based; 0 for a record); -1 off them all (another run's island, kept as it is).</summary>
    private static int IslandIndexAt(IReadOnlyList<RoadNetworkGenerator.IslandWork> islands, Vector2 center, Vector2 fromBank,
        Vector2 toBank, int tag)
    {
        for (int i = 0; i < islands.Count; i++)
            if (islands[i].Island.ContainsPoint(center.x, center.y)) return i;
        for (int i = 0; i < islands.Count; i++)
            if (islands[i].Island.ContainsPoint(fromBank.x, fromBank.y) || islands[i].Island.ContainsPoint(toBank.x, toBank.y)) return i;
        return tag >= 1 && tag <= islands.Count ? tag - 1 : -1;
    }

    /// <summary>
    /// The one reconciliation of bridge jobs over some of a run's <paramref name="islands"/> (those <paramref name="inScope"/>):
    /// each is selected once, with its own crossings and within its own cap (<see cref="BridgeJobSelector.Select"/>, under
    /// <paramref name="rules"/>' <see cref="RoadRules.BridgeJobs"/>), and its earlier records reconciled (<see cref="Reconcile"/>).
    /// Every other record is kept exactly as it is: one on an island of the run out of scope (a staged island still hidden), and
    /// one on no island of the run whose crossing is still in <paramref name="crossings"/> (another island's, kept by
    /// road_regen_islands); one on no island of the run whose crossing is gone is retired. <paramref name="scoped"/>: how many
    /// earlier records and selected jobs the scope held. Pure over its inputs and the road grid (link importance).
    /// </summary>
    private static List<BridgeJobRecord> ReconcileIslands(
        WorldGenerator? world,
        int worldSeed,
        RoadRules rules,
        IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadNetworkGenerator.IslandWork> islands,
        Func<int, bool> inScope,
        IReadOnlyList<BridgeJobRecord>? previousRecords,
        out int scoped)
    {
        BridgeJobConfig config = rules.BridgeJobs;
        var scopedCrossings = new List<RoadCrossing>();
        var islandOfCrossing = new Dictionary<RoadCrossing, int>();
        foreach (RoadCrossing c in crossings)
        {
            int idx = IslandIndexAt(islands, c.Center, c.FromBank, c.ToBank, c.Island);
            if (idx < 0 || !inScope(idx)) continue;
            scopedCrossings.Add(c);
            islandOfCrossing[c] = idx;
        }

        var kept = new List<BridgeJobRecord>();
        var scopedPrevious = new List<BridgeJobRecord>();
        List<RoadCrossing>? distinctAll = null;
        if (previousRecords != null)
        {
            foreach (BridgeJobRecord rec in previousRecords)
            {
                int idx = IslandIndexAt(islands, rec.Center2D, rec.FromBank2D, rec.ToBank2D, 0);
                if (idx >= 0)
                {
                    (inScope(idx) ? scopedPrevious : kept).Add(rec);
                    continue;
                }
                distinctAll ??= BridgeLayout.DistinctSites(crossings);
                if (FindMatchingCrossing(distinctAll, rec) != null) kept.Add(rec);
            }
        }

        var selected = new List<BridgeJobRecord>();
        if (config.Enabled && scopedCrossings.Count > 0)
        {
            int starter = -1;
            Vector2? spawnPos = null;
            var locations = new List<(string name, Vector2 position, float radius)>();
            for (int i = 0; i < islands.Count; i++)
            {
                if (!inScope(i)) continue;
                if (starter < 0 && islands[i].Spawn is Vector3 sp)
                {
                    starter = i;
                    spawnPos = new Vector2(sp.x, sp.z);
                }
                foreach (var loc in islands[i].Locations)
                    locations.Add((loc.name, new Vector2(loc.position.x, loc.position.z), loc.radius));
            }
            var (portOnlyLinks, requiredOnlyLinks) = AnalyzeLinkImportanceOnGrid(scopedCrossings, locations, rules, spawnPos);
            selected = BridgeJobSelector.Select(
                scopedCrossings,
                worldSeed,
                config,
                world,
                rules,
                islandOf: c => islandOfCrossing.TryGetValue(c, out int i) ? islands[i].Island.Id : c.Island,
                starterIslandId: starter >= 0 ? islands[starter].Island.Id : -1,
                isImportantLink: requiredOnlyLinks != null ? c => requiredOnlyLinks.Contains(c) : null,
                worldTime: CurrentWorldTime(),
                isPortOnlyLink: portOnlyLinks != null ? c => portOnlyLinks.Contains(c) : null);
        }

        scoped = scopedPrevious.Count + selected.Count;
        List<BridgeJobRecord> reconciled = Reconcile(scopedPrevious, selected, scopedCrossings, world, rules, config.Enabled);
        var keptIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (BridgeJobRecord rec in kept) keptIds.Add(rec.JobId);
        foreach (BridgeJobRecord rec in reconciled)
            if (keptIds.Add(rec.JobId)) kept.Add(rec);
        kept.Sort(BridgeJobRecord.CompareCanonical);
        return kept;
    }

    /// <summary>
    /// Post-generation entry called by <see cref="RoadNetworkGenerator.CompleteGeneration"/> after all roads, stairs and
    /// crossings are finalized and canonically sorted, with the crossings its main thread sees
    /// (<see cref="RoadNetworkGenerator.CrossingsSnapshot"/>): the run's islands are reconciled (<see cref="ReconcileIslands"/>)
    /// but those <paramref name="isIslandPending"/> names (a staged first load's islands still hidden, each reconciled once as it
    /// is published: <see cref="PublishStagedIslandJobs"/>); every other island's records are kept as they are. The registry
    /// takes <paramref name="rules"/>' bridge-job settings as the network's.
    /// </summary>
    internal static void SelectAndReconcile(
        WorldGenerator world,
        RoadRules rules,
        IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadNetworkGenerator.IslandWork> islands,
        IReadOnlyList<BridgeJobRecord>? previousRecords,
        Func<int, bool>? isIslandPending = null)
    {
        Func<int, bool> inScope = isIslandPending == null ? _ => true : i => !isIslandPending(i);
        List<BridgeJobRecord> records = ReconcileIslands(world, world.GetSeed(), rules, crossings, islands, inScope, previousRecords, out _);
        SetAll(records, rules.BridgeJobs, bumpLinkRevision: true);
        if (rules.BridgeJobs.Enabled || records.Count > 0)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                $"[BRIDGEJOBS] Registry finalized (enabled={rules.BridgeJobs.Enabled}): {records.Count} job(s), " +
                $"{UncompletedCount()} open/claimed.");
        }
    }

    /// <summary>
    /// Staged island publication entry called by <see cref="RoadNetworkGenerator.PublishStagedIsland"/>: island
    /// <paramref name="islandIndex"/> of the run's <paramref name="islands"/> is reconciled once, as it is shown, with its own
    /// crossings among <paramref name="crossings"/> (<see cref="ReconcileIslands"/>, the same selection a full-world generation
    /// makes for it); every other island's records stay as they are. Returns how many jobs the island holds.
    /// </summary>
    internal static int PublishStagedIslandJobs(
        WorldGenerator? world,
        int worldSeed,
        RoadRules rules,
        IReadOnlyList<RoadNetworkGenerator.IslandWork> islands,
        int islandIndex,
        IReadOnlyList<RoadCrossing> crossings)
    {
        if (!rules.BridgeJobs.Enabled && Count == 0) return 0;
        List<BridgeJobRecord> previous = Snapshot();
        List<BridgeJobRecord> records = ReconcileIslands(world, worldSeed, rules, crossings, islands, i => i == islandIndex,
            previous, out int scoped);
        if (scoped == 0) return 0;
        Install(records, rules.BridgeJobs, bumpLinkRevision: true, resetMonitor: false);
        int onIsland = 0;
        foreach (BridgeJobRecord rec in records)
            if (IslandIndexAt(islands, rec.Center2D, rec.FromBank2D, rec.ToBank2D, 0) == islandIndex) onIsland++;
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"[BRIDGEJOBS] Staged island {islands[islandIndex].Island.Id}: {onIsland} bridge job(s) ({records.Count} total, " +
            $"{UncompletedCount()} open/claimed).");
        return onIsland;
    }

    private static int UncompletedCount() { lock (s_gate) return s_uncompletedCount; }

    // --------------------------------------------------------- Server-authoritative lifecycle mutations

    /// <summary>A text field given to a mutation, trimmed: refused when <paramref name="required"/> and empty, or when longer than
    /// <see cref="MaxStringLength"/> (a record must read back: <see cref="ReadBoundedString"/>).</summary>
    private static bool ValidText(string? value, string name, bool required, out string trimmed, out string reason)
    {
        trimmed = value?.Trim() ?? "";
        reason = "";
        if (required && trimmed.Length == 0) { reason = $"{name} is required"; return false; }
        if (trimmed.Length > MaxStringLength) { reason = $"{name} is longer than {MaxStringLength} characters"; return false; }
        return true;
    }

    /// <summary>The one ownership rule of the lifecycle mutations: <paramref name="owner"/> (non-empty unless <paramref name="admin"/>)
    /// may change <paramref name="current"/> unless another owner loaded in this game claimed it (<see cref="HeldByLoadedClaimer"/>);
    /// the server's own path (<paramref name="admin"/>: console admin commands) changes any job. Null when allowed, else why not.
    /// Under the gate.</summary>
    private static string? OwnershipRefusalLocked(BridgeJobRecord current, string owner, bool admin)
    {
        if (admin) return null;
        if (owner.Length == 0) return "ownerModGuid is required";
        if (HeldByLoadedClaimer(current) && current.OwnerModGuid.Length > 0
            && !string.Equals(current.OwnerModGuid, owner, StringComparison.Ordinal))
            return $"bridge job '{current.JobId}' is claimed by '{current.OwnerModGuid}', not '{owner}'";
        return null;
    }

    /// <summary>
    /// Whether <paramref name="ownerModGuid"/> may change job <paramref name="jobId"/> (<see cref="OwnershipRefusalLocked"/>),
    /// asked before work that the change follows (a restore lays pieces before it marks the job restored).
    /// </summary>
    internal static bool MayChange(string? jobId, string? ownerModGuid, bool admin, out string reason)
    {
        if (!ValidText(ownerModGuid, "ownerModGuid", required: !admin, out string owner, out reason)) return false;
        lock (s_gate)
        {
            if (string.IsNullOrEmpty(jobId) || !s_indexById.TryGetValue(jobId!, out int idx))
            {
                reason = $"unknown bridge job '{jobId}'";
                return false;
            }
            string? refusal = OwnershipRefusalLocked(s_records[idx], owner, admin);
            reason = refusal ?? "";
            return refusal == null;
        }
    }

    internal static bool TryClaim(string? jobId, string? ownerModGuid, string? assigneeId, out string reason, bool requireServer = true)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }
        if (!ValidText(ownerModGuid, "ownerModGuid", required: true, out string owner, out reason)) return false;
        if (!ValidText(assigneeId, "assigneeId", required: true, out string assignee, out reason)) return false;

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

    /// <summary>claimed -&gt; open by its owner (<see cref="OwnershipRefusalLocked"/>), or by the server's own path (<paramref name="admin"/>).</summary>
    internal static bool TryAbandon(string? jobId, string? ownerModGuid, out string reason, bool requireServer = true, bool admin = false)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }
        if (!ValidText(ownerModGuid, "ownerModGuid", required: !admin, out string owner, out reason)) return false;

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
            if (OwnershipRefusalLocked(current, owner, admin) is string refusal)
            {
                reason = refusal;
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

    /// <summary>open|claimed -&gt; completed by a non-empty owner, refused on a job another owner claimed
    /// (<see cref="OwnershipRefusalLocked"/>); the server's own path (<paramref name="admin"/>: road_bridge_jobs complete)
    /// completes any. An empty owner or completer keeps the claimer's.</summary>
    internal static bool TryComplete(string? jobId, string? ownerModGuid, string? completedById, out string reason,
        bool requireServer = true, bool? completedByPlayerPieces = null, bool admin = false)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }
        if (!ValidText(ownerModGuid, "ownerModGuid", required: !admin, out string owner, out reason)) return false;
        if (!ValidText(completedById, "completedById", required: false, out string completer, out reason)) return false;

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
            if (OwnershipRefusalLocked(current, owner, admin) is string refusal)
            {
                reason = refusal;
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

    /// <summary>open|claimed -&gt; restored, under the same ownership rule as <see cref="TryComplete"/>.</summary>
    internal static bool TryMarkRestored(string? jobId, string? ownerModGuid, out string reason, bool requireServer = true, bool admin = false)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job mutations are server-only";
            return false;
        }
        if (string.IsNullOrWhiteSpace(jobId)) { reason = "jobId is required"; return false; }
        if (!ValidText(ownerModGuid, "ownerModGuid", required: !admin, out string owner, out reason)) return false;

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
            if (OwnershipRefusalLocked(current, owner, admin) is string refusal)
            {
                reason = refusal;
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

    /// <summary>Serializes the entire registry in versioned binary format (<c>PBJ1</c>): the network's bridge-job settings
    /// (<see cref="Config"/>), then the records.</summary>
    public static byte[] Serialize()
    {
        lock (s_gate)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(FormatVersion);
                WriteConfig(w, s_config);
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

        (BridgeJobConfig config, List<BridgeJobRecord> loaded) = Deserialize(data);
        SetAll(loaded, config, bumpLinkRevision: true);
    }

    /// <summary>Decodes a full registry payload without mutating static state.</summary>
    public static (BridgeJobConfig config, List<BridgeJobRecord> records) Deserialize(byte[] data)
    {
        if (data == null || data.Length == 0)
            return (BridgeJobConfig.Default, new List<BridgeJobRecord>());

        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);
        int magic = r.ReadInt32();
        if (magic != Magic)
            throw new InvalidDataException($"unknown bridge jobs magic 0x{magic:x8}");
        int format = r.ReadInt32();
        if (format != FormatVersion)
            throw new InvalidDataException($"unknown bridge jobs format {format}");
        BridgeJobConfig config = ReadConfig(r);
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
        return (config, records);
    }

    /// <summary>The network's bridge-job settings as the record holds them, every member of <see cref="BridgeJobConfig"/> in a fixed order.</summary>
    private static void WriteConfig(BinaryWriter w, BridgeJobConfig c)
    {
        w.Write(c.Enabled);
        w.Write(c.TargetShare);
        w.Write(c.MaxPerIsland);
        w.Write(c.MinSpacingMeters);
        w.Write(c.MinSpanMeters);
        w.Write(c.MaxSpanMeters);
        w.Write(c.StarterIslandCap);
        w.Write(c.LeaveAbutments);
        w.Write(c.AllowViaducts);
        w.Write(c.IncludeShallowPools);
        w.Write((byte)c.CutPortLinks);
    }

    /// <summary>Reads <see cref="WriteConfig"/>'s settings: a non-finite or negative number or an unknown policy throws.</summary>
    private static BridgeJobConfig ReadConfig(BinaryReader r)
    {
        float NonNegative(string name)
        {
            float f = ReadFiniteFloat(r, name);
            if (f < 0f) throw new InvalidDataException($"negative bridge job setting {name}");
            return f;
        }
        int Count(string name)
        {
            int n = r.ReadInt32();
            if (n < 0) throw new InvalidDataException($"negative bridge job setting {name}");
            return n;
        }
        bool enabled = r.ReadBoolean();
        float targetShare = NonNegative("TargetShare");
        int maxPerIsland = Count("MaxPerIsland");
        float minSpacing = NonNegative("MinSpacingMeters");
        float minSpan = NonNegative("MinSpanMeters");
        float maxSpan = NonNegative("MaxSpanMeters");
        int starterCap = Count("StarterIslandCap");
        bool leaveAbutments = r.ReadBoolean();
        bool allowViaducts = r.ReadBoolean();
        bool includeShallowPools = r.ReadBoolean();

        byte policy = r.ReadByte();
        if (!Enum.IsDefined(typeof(BridgeJobPortLinkPolicy), (int)policy))
            throw new InvalidDataException($"unknown port link policy {policy}");
        return BridgeJobConfig.Default with
        {
            Enabled = enabled,
            TargetShare = targetShare,
            MaxPerIsland = maxPerIsland,
            MinSpacingMeters = minSpacing,
            MinSpanMeters = minSpan,
            MaxSpanMeters = maxSpan,
            StarterIslandCap = starterCap,
            LeaveAbutments = leaveAbutments,
            AllowViaducts = allowViaducts,
            IncludeShallowPools = includeShallowPools,
            CutPortLinks = (BridgeJobPortLinkPolicy)policy,
        };
    }

    // --------------------------------------------------------- The client copy (rides RoadNetworkSync)

    private static bool s_sendsWithTheNetwork;

    /// <summary>
    /// Sends the registry to modded clients with the road network, in the same package (RoadNetworkSync.AddRecord), to the peers
    /// whose build reads it (PeerFormat.GetsChanges), and once more after each change of it between networks
    /// (RoadNetworkSync.RecordChanged, from <see cref="Changed"/>): never an RPC of its own. Once, before the game starts.
    /// </summary>
    internal static void SendWithTheNetwork()
    {
        RoadNetworkSync.AddRecord(RecordName, to => to.GetsChanges, WriteForClients, ApplyClientCopy);
        if (s_sendsWithTheNetwork) return;
        s_sendsWithTheNetwork = true;
        Changed += (_, _) => RoadNetworkSync.RecordChanged(RecordName);
    }

    /// <summary>The server: the registry as a client is sent it (<see cref="Serialize"/>), or null where this network has none.</summary>
    private static byte[]? WriteForClients()
    {
        lock (s_gate)
            if (!s_hasRegistry) return null;
        return Serialize();
    }

    /// <summary>A client: the server's registry, with each network taken and after each change of it; null (none sent, or the
    /// network gone) leaves this client none.</summary>
    private static void ApplyClientCopy(byte[]? bytes)
    {
        if (bytes == null || !ApplyClientSnapshot(bytes)) Reset();
    }

    /// <summary>Client: installs a full copy received from the server.</summary>
    internal static bool ApplyClientSnapshot(byte[] data)
    {
        try
        {
            (BridgeJobConfig config, List<BridgeJobRecord> loaded) = Deserialize(data);
            SetAll(loaded, config, bumpLinkRevision: true);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("[BRIDGEJOBS] Ignored malformed client snapshot: " + e.Message);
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
            crossingType, kit, priority, islandId, leaveAbutments,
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

    /// <summary>Whether <paramref name="job"/> is claimed by a mod loaded in this game, which completes it. A job claimed by a
    /// mod no longer loaded has no one to complete it, so it completes as an open job does.</summary>
    internal static bool HeldByLoadedClaimer(BridgeJobRecord job) =>
        job.Status == BridgeJobStatus.Claimed && IsModLoaded(job.OwnerModGuid);

#if ROADS_TESTS
    internal static Func<double>? WorldTimeOverride { get; set; }
    internal static Func<string, bool>? IsModLoadedForTests { get; set; }
    private static bool IsModLoaded(string guid) => IsModLoadedForTests?.Invoke(guid) ?? true;
#else
    private static bool IsModLoaded(string guid) => BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(guid);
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

    /// <summary>One cut-off port or required location in <see cref="BuildCutoffReport"/>.</summary>
    internal readonly struct CutOffLocationDetail
    {
        public readonly string Name;
        public readonly Vector3 Position;
        public readonly bool IsPort;
        public readonly IList<string> BlockingJobIds;

        public CutOffLocationDetail(string name, Vector3 position, bool isPort, IList<string> blockingJobIds)
        {
            Name = name;
            Position = position;
            IsPort = isPort;
            BlockingJobIds = blockingJobIds;
        }
    }

    /// <summary>Per-island road-component cutoff summary produced by <see cref="BuildCutoffReport"/>.</summary>
    internal sealed class IslandCutoffSummary
    {
        public int TotalPoints;
        public int MainComponentPoints;
        public int MainComponent;
        public int TotalJobs;
        public int OpenJobs;
        public int PortsReached;
        public int PortsCutOff;
        public int RequiredReached;
        public int RequiredCutOff;
        public readonly List<CutOffLocationDetail> CutOffDetails = new();
    }

    /// <summary>World-wide per-island cutoff report showing ports and required locations separated from each island's largest road component by open bridge jobs.</summary>
    internal sealed class CutoffReport
    {
        public BridgeJobPortLinkPolicy Policy;
        public int TotalJobs;
        public int OpenJobs;
        public int TotalPortsReached;
        public int TotalPortsCutOff;
        public int TotalRequiredReached;
        public int TotalRequiredCutOff;
        public readonly List<IslandCutoffSummary> Islands = new();

        public List<string> FormatLines()
        {
            var lines = new List<string>(Islands.Count * 2 + 2)
            {
                $"BridgeJobs cutoff report (policy={Policy}): {Islands.Count} island(s) with jobs/targets, " +
                $"{TotalPortsCutOff}/{TotalPortsReached} port(s) cut off, " +
                $"{TotalRequiredCutOff}/{TotalRequiredReached} required location(s) cut off, " +
                $"{OpenJobs}/{TotalJobs} open job(s)."
            };
            for (int i = 0; i < Islands.Count; i++)
            {
                IslandCutoffSummary isl = Islands[i];
                lines.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "  Island #{0} ({1} pts, main={2}): jobs={3}/{4} open, portsCutOff={5}/{6}, requiredCutOff={7}/{8}",
                    i + 1, isl.TotalPoints, isl.MainComponentPoints, isl.OpenJobs, isl.TotalJobs,
                    isl.PortsCutOff, isl.PortsReached, isl.RequiredCutOff, isl.RequiredReached));
                for (int j = 0; j < isl.CutOffDetails.Count; j++)
                {
                    CutOffLocationDetail d = isl.CutOffDetails[j];
                    string tag = d.IsPort ? "PORT" : "REQ";
                    string blockers = d.BlockingJobIds.Count > 0 ? string.Join(", ", d.BlockingJobIds) : "(disconnected)";
                    lines.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "    - [{0}] {1} ({2:F0},{3:F0}) blocked by: {4}",
                        tag, d.Name, d.Position.x, d.Position.z, blockers));
                }
            }
            if (Islands.Count == 0)
                lines.Add("  (no islands with bridge jobs, ports, or required locations on the current topology)");
            return lines;
        }
    }

    /// <summary>
    /// Computes per-island counts of ports and required locations cut off from each island's largest active road
    /// component by uncompleted bridge jobs (pure over a supplied <see cref="RoadTopology"/>, job list, and locations).
    /// </summary>
    internal static CutoffReport BuildCutoffReport(
        RoadTopology topology,
        IReadOnlyList<BridgeJobRecord> jobs,
        IEnumerable<(string name, Vector3 position, float radius)> locations,
        RoadRules rules)
    {
        var report = new CutoffReport { Policy = rules.BridgeJobs.CutPortLinks, TotalJobs = jobs.Count };
        int compCount = topology.Components;
        if (compCount <= 0) return report;

        List<int> sizes = topology.ComponentSizes();
        int[] parent = new int[compCount];
        for (int i = 0; i < compCount; i++) parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra != rb) parent[rb] = ra;
        }

        float searchRadius = Mathf.Max(topology.Reach, RoadRide.Reach);
        float fallbackRadius = searchRadius + 2f;
        var uncompleted = new List<BridgeJobRecord>();
        for (int i = 0; i < jobs.Count; i++)
        {
            BridgeJobRecord job = jobs[i];
            if (!job.IsUncompleted) continue;
            uncompleted.Add(job);
            int cA = topology.ComponentNear(job.FromBank2D, searchRadius);
            if (cA < 0) cA = topology.ComponentNear(job.FromBank2D, fallbackRadius);
            int cB = topology.ComponentNear(job.ToBank2D, searchRadius);
            if (cB < 0) cB = topology.ComponentNear(job.ToBank2D, fallbackRadius);
            if (cA >= 0 && cB >= 0) Union(cA, cB);
        }
        report.OpenJobs = uncompleted.Count;

        // Group active components into full-island networks (as if all bridges stood) and pick each island's largest active component.
        var byRoot = new Dictionary<int, IslandCutoffSummary>();
        for (int c = 0; c < compCount; c++)
        {
            int r = Find(c);
            if (!byRoot.TryGetValue(r, out IslandCutoffSummary? summary))
            {
                summary = new IslandCutoffSummary { MainComponent = c, MainComponentPoints = sizes[c] };
                byRoot[r] = summary;
            }
            summary.TotalPoints += sizes[c];
            if (sizes[c] > summary.MainComponentPoints || (sizes[c] == summary.MainComponentPoints && c < summary.MainComponent))
            {
                summary.MainComponentPoints = sizes[c];
                summary.MainComponent = c;
            }
        }

        // Assign jobs to their full-island group.
        for (int i = 0; i < jobs.Count; i++)
        {
            BridgeJobRecord job = jobs[i];
            int c = topology.ComponentNear(job.FromBank2D, searchRadius);
            if (c < 0) c = topology.ComponentNear(job.ToBank2D, searchRadius);
            if (c < 0) c = topology.ComponentNear(job.FromBank2D, fallbackRadius);
            if (c < 0) c = topology.ComponentNear(job.ToBank2D, fallbackRadius);
            if (c < 0) continue;
            IslandCutoffSummary summary = byRoot[Find(c)];
            summary.TotalJobs++;
            if (job.IsUncompleted) summary.OpenJobs++;
        }

        // Classify reached ports & required locations against each island's largest active road component.
        foreach (var (name, position, radius) in locations)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            bool isPort = LocationRules.IsPortLocation(name);
            bool isRequired = !isPort && RoadNetworkGenerator.IsRequiredLocation(name, rules);
            if (!isPort && !isRequired) continue;

            int locComp = -1;
            if (topology.TryGetLocationAccess(position, out string route, out _, out _, out _)
                && topology.TryGetComponent(route, out int accessComp))
            {
                locComp = accessComp;
            }
            else
            {
                float r = Mathf.Max(searchRadius, radius + 6f);
                locComp = topology.ComponentNear(new Vector2(position.x, position.z), r);
            }
            if (locComp < 0) continue;

            IslandCutoffSummary summary = byRoot[Find(locComp)];
            if (isPort)
            {
                summary.PortsReached++;
                report.TotalPortsReached++;
            }
            else
            {
                summary.RequiredReached++;
                report.TotalRequiredReached++;
            }

            if (locComp != summary.MainComponent)
            {
                RoadBridgeJobsApi.TryGetBlockingJobsOn(
                    topology, uncompleted,
                    topology.RouteName(locComp),
                    topology.RouteName(summary.MainComponent),
                    out IList<string> blocking);
                if (blocking.Count > 0)
                {
                    if (isPort)
                    {
                        summary.PortsCutOff++;
                        report.TotalPortsCutOff++;
                    }
                    else
                    {
                        summary.RequiredCutOff++;
                        report.TotalRequiredCutOff++;
                    }
                    summary.CutOffDetails.Add(new CutOffLocationDetail(name, position, isPort, blocking));
                }
            }
        }

        foreach (IslandCutoffSummary summary in byRoot.Values)
        {
            if (summary.TotalJobs > 0 || summary.PortsReached > 0 || summary.RequiredReached > 0)
                report.Islands.Add(summary);
        }
        report.Islands.Sort((a, b) =>
        {
            int cmp = b.TotalPoints.CompareTo(a.TotalPoints);
            return cmp != 0 ? cmp : a.MainComponent.CompareTo(b.MainComponent);
        });
        return report;
    }

    /// <summary>Builds <see cref="CutoffReport"/> against the live loaded topology, job registry, and ZoneSystem locations.</summary>
    internal static CutoffReport? BuildLiveCutoffReport(RoadRules rules)
    {
        RoadTopology? topology = RoadTopologyService.Current;
        if (topology == null || topology.PointCount == 0) return null;

        var locations = new List<(string name, Vector3 position, float radius)>();
        ZoneSystem? zs = ZoneSystem.instance;
        if (zs != null)
        {
            foreach (ZoneSystem.LocationInstance inst in zs.GetLocationList())
            {
                if (inst.m_location == null || string.IsNullOrEmpty(inst.m_location.m_prefabName)) continue;
                locations.Add((inst.m_location.m_prefabName, inst.m_position, inst.m_location.m_exteriorRadius));
            }
        }
        return BuildCutoffReport(topology, Snapshot(), locations, rules);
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
