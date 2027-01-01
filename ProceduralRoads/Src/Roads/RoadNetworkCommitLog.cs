using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>What kind of network change a <see cref="NetworkDeltaCommit"/> represents.</summary>
public enum CommitKind : byte
{
    ManualRoad = 1,
    StagedIsland = 2,
    Revert = 3,
}

/// <summary>One stored road-point record and the 4 m grid cell it lives in.</summary>
public readonly struct CellPointEntry
{
    public readonly Vector2i Cell;
    public readonly RoadSpatialGrid.RoadPoint Point;
    public CellPointEntry(Vector2i cell, RoadSpatialGrid.RoadPoint point)
    { Cell = cell; Point = point; }
}

/// <summary>
/// Explicit before/after height and addition ordinal for an existing road point mutated in place by
/// <see cref="RoadSpatialGrid.SetRoadHeights"/> / an append's raise: live delta clients replace the old height cleanly
/// (zero duplicate heights) and <see cref="RoadNetworkCommitLog.TryRevertCommit"/> restores exact <see cref="OldHeight"/>
/// and <see cref="OldAddition"/>.
/// </summary>
public readonly struct RaisedPointEntry
{
    public readonly Vector2i Cell;
    public readonly Vector2 Position;
    public readonly float OldHeight;
    public readonly int OldAddition;
    public readonly float NewHeight;
    public readonly int NewAddition;
    public readonly float Width;
    public readonly bool Walked;
    public RaisedPointEntry(Vector2i cell, Vector2 position, float oldHeight, int oldAddition, float newHeight, int newAddition,
        float width = RoadConstants.RoadWidth, bool walked = true)
    {
        Cell = cell; Position = position;
        OldHeight = oldHeight; OldAddition = oldAddition;
        NewHeight = newHeight; NewAddition = newAddition;
        Width = width; Walked = walked;
    }
}

/// <summary>Minimal identity of a procedural structure piece belonging to a commit, used for safe ZDO undo.</summary>
public readonly struct StructurePieceRef
{
    public readonly string Prefab;
    public readonly Vector3 Position;
    public readonly string AppendKey;
    public StructurePieceRef(string prefab, Vector3 position, string appendKey = "")
    { Prefab = prefab ?? ""; Position = position; AppendKey = appendKey ?? ""; }

    /// <summary>Whether a piece, built or still to be built, is this one: by the key it was queued with, else by its prefab and place
    /// (<see cref="RoadNetworkCommitLog.UndoPositionTolerance"/>).</summary>
    internal bool Is(int prefab, Vector3 at, string appendKey, float tolerance = RoadNetworkCommitLog.UndoPositionTolerance)
    {
        if (AppendKey.Length > 0 && AppendKey == appendKey) return true;
        Vector3 d = at - Position;
        return Prefab.Length > 0 && Prefab.GetStableHashCode() == prefab && d.x * d.x + d.y * d.y + d.z * d.z <= tolerance * tolerance;
    }
}

/// <summary>
/// Snapshot of a single vegetation ZDO removed or turned by a logged manual road commit, used to restore it on
/// <see cref="RoadNetworkCommitLog.TryRevertCommit"/> when the spot is clear of player builds and surviving roads.
/// Stores <see cref="ZDOID"/> components as scalar <c>long</c>/<c>uint</c> fields so binary persistence is identical
/// across runtime and test builds.
/// </summary>
public readonly struct ClearedVegetationEntry
{
    public readonly int PrefabHash;
    public readonly Vector3 Position;
    public readonly Quaternion Rotation;
    public readonly Vector3 Scale;
    public readonly bool WasTurnedLog;
    public readonly Quaternion PreviousRotation;
    public readonly long OriginalZdoUserId;
    public readonly uint OriginalZdoId;

    public ZDOID OriginalZdo => new(OriginalZdoUserId, OriginalZdoId);

    public ClearedVegetationEntry(int prefabHash, Vector3 position, Quaternion rotation, Vector3 scale,
        bool wasTurnedLog, Quaternion previousRotation, long originalZdoUserId, uint originalZdoId)
    {
        PrefabHash = prefabHash;
        Position = position;
        Rotation = rotation;
        Scale = scale;
        WasTurnedLog = wasTurnedLog;
        PreviousRotation = previousRotation;
        OriginalZdoUserId = originalZdoUserId;
        OriginalZdoId = originalZdoId;
    }

    public ClearedVegetationEntry(int prefabHash, Vector3 position, Quaternion rotation, Vector3 scale,
        bool wasTurnedLog, Quaternion previousRotation, ZDOID originalZdoId)
        : this(prefabHash, position, rotation, scale, wasTurnedLog, previousRotation, originalZdoId.UserID, originalZdoId.ID)
    { }
}

/// <summary>How a natural rock was mutated when cleared or carved for a logged manual road commit.</summary>
public enum RockUndoKind : byte
{
    RemovedWhole = 0,
    SwappedToFractured = 1,
    CarvedMineRock5 = 2,
}

/// <summary>
/// Snapshot of a natural rock removed whole, swapped from intact <c>Destructible</c> to fractured <c>MineRock5</c>,
/// or carved in place on an existing <c>MineRock5</c>, used to restore it safely on
/// <see cref="RoadNetworkCommitLog.TryRevertCommit"/>.
/// </summary>
public readonly struct CarvedRockEntry
{
    public readonly RockUndoKind Kind;
    public readonly int OriginalPrefabHash;
    public readonly Vector3 Position;
    public readonly Quaternion Rotation;
    public readonly Vector3 Scale;
    public readonly long TargetZdoUserId;
    public readonly uint TargetZdoId;
    public readonly string PreviousHealthData;
    public readonly bool HasPostCarveHealth;
    public readonly string PostCarveHealthData;

    public ZDOID TargetZdo => new(TargetZdoUserId, TargetZdoId);

    public CarvedRockEntry(RockUndoKind kind, int originalPrefabHash, Vector3 position, Quaternion rotation, Vector3 scale,
        long targetZdoUserId, uint targetZdoId, string previousHealthData = "",
        bool hasPostCarveHealth = false, string postCarveHealthData = "")
    {
        Kind = kind;
        OriginalPrefabHash = originalPrefabHash;
        Position = position;
        Rotation = rotation;
        Scale = scale;
        TargetZdoUserId = targetZdoUserId;
        TargetZdoId = targetZdoId;
        PreviousHealthData = previousHealthData ?? "";
        HasPostCarveHealth = hasPostCarveHealth;
        PostCarveHealthData = postCarveHealthData ?? "";
    }

    public CarvedRockEntry(RockUndoKind kind, int originalPrefabHash, Vector3 position, Quaternion rotation, Vector3 scale,
        ZDOID targetZdoId, string previousHealthData = "",
        bool hasPostCarveHealth = false, string postCarveHealthData = "")
        : this(kind, originalPrefabHash, position, rotation, scale, targetZdoId.UserID, targetZdoId.ID,
            previousHealthData, hasPostCarveHealth, postCarveHealthData)
    { }
}

/// <summary>Commit record for every append, staged island publish, or revert on the road network.</summary>
public sealed class NetworkDeltaCommit
{
    public int CommitId { get; init; }
    public int ParentVersion { get; init; }
    public int PostVersion { get; init; }
    public int AdditionIndex { get; init; }
    public CommitKind Kind { get; init; }
    public string Label { get; init; } = "";
    public string CreatorId { get; init; } = "";
    public long TimestampUnix { get; init; }
    public int RevertedCommitId { get; init; }
    /// <summary>A forced revert: what players had done on the road's ground, by zone, that goes with it; null for one not forced.</summary>
    internal IReadOnlyDictionary<Vector2s, RoadTerrainModifier.Goes>? With { get; init; }
    /// <summary>A revert's points that level ground inside a location (<see cref="RoadTerrainModifier.InLocations"/>).</summary>
    internal List<Vector2> InLocations { get; init; } = new();
    public bool IsReverted { get; internal set; }
    internal bool PayloadPruned { get; set; }
    public float AddedLength { get; init; }
    public List<CellPointEntry> AddedCellPoints { get; init; } = new();
    public List<RaisedPointEntry> RaisedPoints { get; init; } = new();
    public List<CellPointEntry> RemovedCellPoints { get; init; } = new();
    public List<(Vector2 Point, string Label)> AddedStartPoints { get; init; } = new();
    public List<(Vector2 Point, string Label)> RemovedStartPoints { get; init; } = new();
    public List<(Vector2 FromBank, Vector2 ToBank)> AddedCrossingEnds { get; init; } = new();
    public List<(Vector2 From, Vector2 To)> AddedStairRunEnds { get; init; } = new();
    public List<StructurePieceRef> BuiltPieces { get; init; } = new();
    public HashSet<Vector2s> ReachedZones { get; init; } = new();
    internal List<RoadPitches.Pitch> AddedPitches { get; init; } = new();
    public List<Vector2> AddedLandedLocations { get; init; } = new();
    public List<(Vector2 Location, Vector2 From)> AddedWalkOns { get; init; } = new();
    internal RoadNetworkGenerator.ManualUndo? UndoSessionState { get; set; }
    public List<ClearedVegetationEntry> ClearedVegetation { get; init; } = new();
    public List<CarvedRockEntry> CarvedRocks { get; init; } = new();
}

/// <summary>Summary returned when <see cref="RoadNetworkCommitLog.TryRevertCommit"/> succeeds.</summary>
public readonly struct RevertResult
{
    public readonly int TargetCommitId;
    public readonly int RevertCommitId;
    public readonly int ParentVersion;
    public readonly int PostVersion;
    public readonly int RemovedPoints;
    public readonly int RestoredHeights;
    public readonly int DestroyedZdos;
    public readonly int RestoredVegetation;
    public readonly int RestoredRocks;
    public readonly int ZonesUpdated;
    /// <summary>Its pieces, plants, rocks and ground are still to go or be put back, over the frames to come: the counts are of all there is
    /// to do, not of what was done.</summary>
    public readonly bool Owed;
    /// <summary>What of the road could not be put back (the log says why), though it is torn up; empty where all was.</summary>
    public readonly string Unfinished;
    public readonly string TargetLabel;
    /// <summary>Spots of the ground it had changed that players had dug, raised or painted since, put back with it (forced) or why it stands
    /// (refused), and the first.</summary>
    public readonly int Earthworks;
    public readonly Vector2 EarthworksAt;
    /// <summary>Players' pieces that stand on it or on ground it had raised or lowered, which goes from under them (forced) or why it stands
    /// (refused), and the first.</summary>
    public readonly int Pieces;
    public readonly Vector2 PiecesAt;

    /// <summary>One refused for what players did on it since.</summary>
    internal RevertResult(NetworkDeltaCommit target, int earthworks, Vector2 earthworksAt, int pieces, Vector2 piecesAt)
        : this(target.CommitId, 0, 0, 0, 0, 0, 0, 0, target.Label, 0, 0, earthworks, earthworksAt, pieces, piecesAt) { }

    public RevertResult(int targetCommitId, int revertCommitId, int parentVersion, int postVersion,
        int removedPoints, int restoredHeights, int destroyedZdos, int zonesUpdated, string targetLabel,
        int restoredVegetation = 0, int restoredRocks = 0, int earthworks = 0, Vector2 earthworksAt = default, int pieces = 0, Vector2 piecesAt = default,
        bool owed = false, string unfinished = "")
    {
        Owed = owed; Unfinished = unfinished;
        Pieces = pieces; PiecesAt = piecesAt;
        Earthworks = earthworks; EarthworksAt = earthworksAt;
        TargetCommitId = targetCommitId; RevertCommitId = revertCommitId;
        ParentVersion = parentVersion; PostVersion = postVersion;
        RemovedPoints = removedPoints; RestoredHeights = restoredHeights;
        DestroyedZdos = destroyedZdos; ZonesUpdated = zonesUpdated;
        RestoredVegetation = restoredVegetation; RestoredRocks = restoredRocks;
        TargetLabel = targetLabel;
    }
}

/// <summary>Result entry returned by <see cref="RoadNetworkCommitLog.QueryCommits"/>.</summary>
public readonly struct CommitQueryMatch
{
    public readonly NetworkDeltaCommit Commit;
    public readonly PlayerExtensionRecord? Extension;
    public readonly Vector2 Start;
    public readonly Vector2 End;
    public readonly float? DistanceMeters;

    public CommitQueryMatch(NetworkDeltaCommit commit, PlayerExtensionRecord? extension, Vector2 start, Vector2 end, float? distanceMeters)
    {
        Commit = commit;
        Extension = extension;
        Start = start;
        End = end;
        DistanceMeters = distanceMeters;
    }
}

/// <summary>
/// The single owner of the road network's commit chain, live delta encoding, additive persistence
/// (<c>ProceduralRoads_CommitLog</c>), and safe commit-based road + ZDO + terrain + vegetation/rock undo (docs/OWNERS.md).
/// </summary>
public static class RoadNetworkCommitLog
{
    /// <summary>Maximum commits kept in memory for fast live and reconnect delta sync.</summary>
    public const int MaxInMemoryCommits = 128;

    /// <summary>Maximum manual/revert commits persisted in the additive <c>ProceduralRoads_CommitLog</c> ZDO key.</summary>
    public const int MaxPersistedCommits = 64;

    /// <summary>Maximum staged-island commits whose full point payload is retained in memory before pruning.</summary>
    public const int MaxStagedIslandPayloads = 4;

    /// <summary>The layout number of persisted <c>ProceduralRoads_CommitLog</c> records.</summary>
    internal const int PersistFormat = 4;

    /// <summary>Default search radius (metres) for <c>road_undo list near</c>.</summary>
    public const float DefaultNearRadius = 150f;

    /// <summary>Binary format version for wire delta records sent over <see cref="RoadNetworkSync"/>.</summary>
    internal const int WireDeltaFormat = 2;

    /// <summary>Maximum procedural structure ZDO removals executed per frame during paced undo rollout.</summary>
    internal const int MaxUndoZdosPerFrame = 16;

    /// <summary>Maximum loaded terrain zones reverted per frame during paced undo rollout.</summary>
    internal const int MaxUndoTerrainZonesPerFrame = 1;

    /// <summary>Maximum vegetation and rock restorations executed per frame during paced undo rollout.</summary>
    internal const int MaxUndoRestoresPerFrame = 12;

    /// <summary>Per-frame wall-clock budget (ms) for paced undo rollout work in <see cref="TickUndoRollout"/>.</summary>
    internal const double UndoFrameBudgetMs = 3.5;

    /// <summary>Position match radius (metres) when matching procedural structure ZDOs to a reverted commit's pieces.</summary>
    public const float UndoPositionTolerance = 0.25f;

    /// <summary>Maximum cleared vegetation snapshots recorded per manual road commit.</summary>
    public const int MaxUndoVegetationPerCommit = 1024;

    /// <summary>Maximum carved or removed rock snapshots recorded per manual road commit.</summary>
    public const int MaxUndoRocksPerCommit = 256;

    /// <summary>Minimum horizontal distance (metres) from any player-built piece required to restore cleared vegetation.</summary>
    public const float VegetationRestorePlayerGuardRadius = 2.5f;

    /// <summary>Minimum horizontal distance (metres) from any player-built piece required to restore a carved or removed rock.</summary>
    public const float RockRestorePlayerGuardRadius = 3.5f;

    /// <summary>Extra clearance margin (metres) added to half road width when guarding restoration against surviving roads.</summary>
    public const float UndoRoadClearanceMargin = 1.5f;

    /// <summary>Default horizontal search radius (metres) when attaching a cleared vegetation object to its owning manual commit.</summary>
    public static float DefaultVegetationAttachRadius => VegetationClearing.TreeReach + RoadConstants.RoadWidth * 0.5f;

    /// <summary>Default horizontal search radius (metres) when attaching a carved/removed rock to its owning manual commit.</summary>
    public const float DefaultRockAttachRadius = 12f;

    private const int MaxHealthDataLength = 65536;

    private static readonly object s_gate = new();
    private static readonly List<NetworkDeltaCommit> s_commits = new();
    /// <summary>The explored zones roads were built through (<see cref="Opened"/>), until each is left alone again (<see cref="CloseOpened"/>),
    /// whether or not the road that opened it is still in the history.</summary>
    private static readonly HashSet<Vector2s> s_opened = new();
    private static int s_nextCommitId = 1;
    private sealed class ActiveManualIndex
    {
        public readonly HashSet<int> Additions;
        public readonly List<(int Addition, List<StructurePieceRef> Pieces)> Pieces;
        public ActiveManualIndex(HashSet<int> additions, List<(int, List<StructurePieceRef>)> pieces)
        {
            Additions = additions;
            Pieces = pieces;
        }
    }

    private static volatile bool s_hasActiveCommits;
    private static volatile HashSet<Vector2s>? s_activeManualZones;
    private static volatile ActiveManualIndex? s_activeManualIndex;
    private static volatile bool s_commitLogDirty;

    /// <summary>Enabled by the plugin runtime so live undo teardown runs frame-paced via <see cref="TickUndoRollout"/>;
    /// false by default in headless tests without a Unity Update loop.</summary>
    internal static bool PacedUndoEnabled;

    private sealed class PendingUndoRestoreBatch
    {
        public readonly List<CarvedRockEntry> Rocks;
        public readonly List<ClearedVegetationEntry> Vegetation;
        public readonly HashSet<ZDOID> CondemnedStructures;
        public readonly Dictionary<Vector2s, List<Vector3>> PlayerPositionsByZone = new();
        public int RockIndex;
        public int VegIndex;
        /// <summary>How many of each were put back so far.</summary>
        public int RestoredRocks, RestoredVegetation;
        public PendingUndoRestoreBatch(List<CarvedRockEntry> rocks, List<ClearedVegetationEntry> vegetation, HashSet<ZDOID> condemnedStructures)
        {
            Rocks = rocks; Vegetation = vegetation; CondemnedStructures = condemnedStructures;
        }
        public bool Done => RockIndex >= Rocks.Count && VegIndex >= Vegetation.Count;
    }

    private static readonly Queue<PendingUndoRestoreBatch> s_pendingUndoRestores = new();

    /// <summary>Whether frame-paced undo teardown still has structure ZDOs, loaded terrain, or veg/rock restores queued.</summary>
    internal static bool HasPendingUndoRollout =>
        StructurePlacement.PendingUndoZdoCount > 0 || s_pendingUndoRestores.Count > 0;

    /// <summary>How many commits are currently held in the in-memory ring buffer.</summary>
    public static int Count { get { lock (s_gate) return s_commits.Count; } }

    /// <summary>
    /// Fast lock-free guard indicating whether any active (non-reverted) <see cref="CommitKind.ManualRoad"/> commit
    /// exists in the log. False during base world generation so vegetation/rock clearing pays zero overhead.
    /// </summary>
    public static bool HasActiveCommits => s_hasActiveCommits;

    /// <summary>True when commit log state (commits, lazy veg/rock snapshots, or pending terrain reverts) changed since the last save or load.</summary>
    public static bool CommitLogDirty => s_commitLogDirty;

    /// <summary>Marks the commit log dirty so the next save persists updated snapshots or pending terrain reverts.</summary>
    internal static void MarkDirty() => s_commitLogDirty = true;

    /// <summary>Clears <see cref="CommitLogDirty"/> after <see cref="Serialize"/> has been written to the metadata ZDO.</summary>
    internal static void ClearDirty() => s_commitLogDirty = false;

    private static void RefreshHasActiveCommitsLocked()
    {
        HashSet<Vector2s>? zones = null;
        HashSet<int>? additions = null;
        List<(int, List<StructurePieceRef>)>? pieces = null;
        for (int i = 0; i < s_commits.Count; i++)
        {
            NetworkDeltaCommit c = s_commits[i];
            if (c.Kind != CommitKind.ManualRoad || c.IsReverted || c.AdditionIndex <= 0) continue;
            zones ??= new HashSet<Vector2s>();
            additions ??= new HashSet<int>();
            pieces ??= new List<(int, List<StructurePieceRef>)>();
            additions.Add(c.AdditionIndex);
            if (c.BuiltPieces.Count > 0)
                pieces.Add((c.AdditionIndex, c.BuiltPieces));
            void AddWithHalo(Vector2s z)
            {
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        zones!.Add(new Vector2s((short)(z.x + dx), (short)(z.y + dy)));
            }
            foreach (Vector2s z in c.ReachedZones) AddWithHalo(z);
            for (int j = 0; j < c.AddedCellPoints.Count; j++)
            {
                Vector2 p = c.AddedCellPoints[j].Point.p;
                AddWithHalo(new Vector2s((short)RoadConstants.ZoneIndex(p.x), (short)RoadConstants.ZoneIndex(p.y)));
            }
            for (int j = 0; j < c.BuiltPieces.Count; j++)
                AddWithHalo(ZoneSystem.GetZone(c.BuiltPieces[j].Position));
        }
        s_activeManualZones = zones;
        s_activeManualIndex = additions != null ? new ActiveManualIndex(additions, pieces!) : null;
        s_hasActiveCommits = zones != null;
    }

    private static bool IsInActiveManualZone(Vector2 pos, float searchRadius)
    {
        HashSet<Vector2s>? activeZones = s_activeManualZones;
        if (activeZones == null) return false;
        if (searchRadius > RoadConstants.ZoneSize) return true;
        var zone = new Vector2s((short)RoadConstants.ZoneIndex(pos.x), (short)RoadConstants.ZoneIndex(pos.y));
        return activeZones.Contains(zone);
    }

    /// <summary>Clears the in-memory commit log and any pending paced undo rollout (called on world unload, network reset, or unreadable load).</summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            s_commits.Clear();
            s_opened.Clear();
            s_nextCommitId = 1;
            s_hasActiveCommits = false;
            s_activeManualZones = null;
            s_activeManualIndex = null;
            s_commitLogDirty = true; // what is saved is another history's
        }
        s_pendingUndoRestores.Clear();
        StructurePlacement.ResetPendingUndoZdos();
    }

    /// <summary>Snapshot of all commits currently in the ring buffer, oldest first.</summary>
    public static List<NetworkDeltaCommit> GetCommits()
    {
        lock (s_gate) return new List<NetworkDeltaCommit>(s_commits);
    }

    /// <summary>Looks up a commit by its monotonic <see cref="NetworkDeltaCommit.CommitId"/>, or null if not in the log.</summary>
    public static NetworkDeltaCommit? GetCommit(int commitId)
    {
        lock (s_gate)
        {
            for (int i = s_commits.Count - 1; i >= 0; i--)
                if (s_commits[i].CommitId == commitId) return s_commits[i];
            return null;
        }
    }

    /// <summary>The most recent non-reverted <see cref="CommitKind.ManualRoad"/> commit, or null when none exists.</summary>
    public static NetworkDeltaCommit? LatestRevertibleManualCommit()
    {
        lock (s_gate)
        {
            for (int i = s_commits.Count - 1; i >= 0; i--)
                if (s_commits[i].Kind == CommitKind.ManualRoad && !s_commits[i].IsReverted)
                    return s_commits[i];
            return null;
        }
    }

    /// <summary>
    /// Records an already-committed delta in the ring buffer, assigning the next monotonic
    /// <see cref="NetworkDeltaCommit.CommitId"/> when <paramref name="commit"/> has <c>CommitId &lt;= 0</c>.
    /// </summary>
    internal static NetworkDeltaCommit Record(NetworkDeltaCommit commit)
    {
        if (commit == null) throw new ArgumentNullException(nameof(commit));
        lock (s_gate)
        {
            int id = commit.CommitId > 0 ? commit.CommitId : s_nextCommitId++;
            if (id >= s_nextCommitId) s_nextCommitId = id + 1;
            NetworkDeltaCommit stored = commit.CommitId == id ? commit : Numbered(commit, id, commit.RevertedCommitId, commit.Label);
            s_commits.Add(stored);
            KeepNeeded(s_commits, MaxInMemoryCommits, notTheLast: true);
            if (stored.Kind == CommitKind.StagedIsland)
                EnforceStagedIslandPayloadCapLocked();
            RefreshHasActiveCommitsLocked();
            if (stored.Kind == CommitKind.ManualRoad || stored.Kind == CommitKind.Revert)
                s_commitLogDirty = true;
            return stored;
        }
    }

    /// <summary>The history cut to <paramref name="most"/> entries. The oldest goes first, but an undone road and its undo before any other, and an island's before a
    /// road that stands: those are what road_undo reads. <paramref name="notTheLast"/>: never the one just made, that the peers are still to be sent. The ground an undone road still owes is kept apart
    /// (<see cref="RoadTerrainModifier.ExportPendingTerrainReverts"/>), and a peer the history no longer leads from is sent the network whole.</summary>
    private static void KeepNeeded(List<NetworkDeltaCommit> commits, int most, bool notTheLast = false)
    {
        while (commits.Count > most)
        {
            int among = notTheLast ? commits.Count - 1 : commits.Count;
            int goes = commits.FindIndex(0, among, c => c.IsReverted || c.Kind == CommitKind.Revert);
            if (goes < 0) goes = commits.FindIndex(0, among, c => c.Kind == CommitKind.StagedIsland);
            commits.RemoveAt(Math.Max(0, goes));
        }
    }

    /// <summary><paramref name="commit"/> as commit <paramref name="id"/>, the rest of it as it is.</summary>
    private static NetworkDeltaCommit Numbered(NetworkDeltaCommit commit, int id, int revertedId, string label) => new()
    {
        CommitId = id,
        ParentVersion = commit.ParentVersion,
        PostVersion = commit.PostVersion,
        AdditionIndex = commit.AdditionIndex,
        Kind = commit.Kind,
        Label = label,
        CreatorId = commit.CreatorId ?? "",
        TimestampUnix = commit.TimestampUnix != 0 ? commit.TimestampUnix : DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        RevertedCommitId = revertedId,
        With = commit.With,
        InLocations = commit.InLocations,
        IsReverted = commit.IsReverted,
        AddedLength = commit.AddedLength,
        AddedCellPoints = commit.AddedCellPoints,
        RaisedPoints = commit.RaisedPoints,
        RemovedCellPoints = commit.RemovedCellPoints,
        AddedStartPoints = commit.AddedStartPoints,
        RemovedStartPoints = commit.RemovedStartPoints,
        AddedCrossingEnds = commit.AddedCrossingEnds,
        AddedStairRunEnds = commit.AddedStairRunEnds,
        BuiltPieces = commit.BuiltPieces,
        ReachedZones = commit.ReachedZones,
        AddedPitches = commit.AddedPitches,
        AddedLandedLocations = commit.AddedLandedLocations,
        AddedWalkOns = commit.AddedWalkOns,
        UndoSessionState = commit.UndoSessionState,
        ClearedVegetation = commit.ClearedVegetation,
        CarvedRocks = commit.CarvedRocks,
    };

    /// <summary>Drops point-copy payloads on older <see cref="CommitKind.StagedIsland"/> commits once more than
    /// <see cref="MaxStagedIslandPayloads"/> are retained or once no live peer trails their <see cref="NetworkDeltaCommit.PostVersion"/>.</summary>
    internal static void PruneStagedIslandPayloads(ICollection<int>? livePeerVersions = null)
    {
        lock (s_gate)
        {
            if (livePeerVersions != null)
            {
                // Find the earliest commit index still needed by any live peer whose version matches an ancestor commit.
                int earliestNeededIdx = s_commits.Count;
                if (livePeerVersions.Count > 0)
                {
                    foreach (int peerVer in livePeerVersions)
                    {
                        if (peerVer == 0 || peerVer == RoadSpatialGrid.RoadNetworkVersion) continue;
                        for (int i = s_commits.Count - 1; i >= 0; i--)
                        {
                            if (s_commits[i].ParentVersion == peerVer)
                            {
                                if (i < earliestNeededIdx) earliestNeededIdx = i;
                                break;
                            }
                        }
                    }
                }
                for (int i = 0; i < earliestNeededIdx; i++)
                {
                    NetworkDeltaCommit c = s_commits[i];
                    if (c.Kind == CommitKind.StagedIsland && !c.PayloadPruned && c.AddedCellPoints.Count > 0)
                    {
                        c.AddedCellPoints.Clear();
                        c.AddedCellPoints.TrimExcess();
                        c.PayloadPruned = true;
                    }
                }
            }
            EnforceStagedIslandPayloadCapLocked();
        }
    }

    private static void EnforceStagedIslandPayloadCapLocked()
    {
        int retained = 0;
        for (int i = s_commits.Count - 1; i >= 0; i--)
        {
            NetworkDeltaCommit c = s_commits[i];
            if (c.Kind != CommitKind.StagedIsland || c.PayloadPruned || c.AddedCellPoints.Count == 0) continue;
            retained++;
            if (retained > MaxStagedIslandPayloads)
            {
                c.AddedCellPoints.Clear();
                c.AddedCellPoints.TrimExcess();
                c.PayloadPruned = true;
            }
        }
    }

    /// <summary>
    /// Finds a contiguous chain of commits moving from <paramref name="fromVersion"/> to <paramref name="toVersion"/>.
    /// Returns false when no complete chain exists in the ring buffer (the caller sends a full snapshot).
    /// </summary>
    public static bool TryGetDeltaChain(int fromVersion, int toVersion, out List<NetworkDeltaCommit> chain)
    {
        chain = new List<NetworkDeltaCommit>();
        if (fromVersion == 0 || toVersion == 0 || fromVersion == toVersion) return false;
        lock (s_gate)
        {
            // Walk backward from toVersion to fromVersion so a linear tail is found in O(tail).
            int cursor = toVersion;
            var reversed = new List<NetworkDeltaCommit>();
            int guard = s_commits.Count;
            while (cursor != fromVersion && guard-- > 0)
            {
                NetworkDeltaCommit? step = null;
                for (int i = s_commits.Count - 1; i >= 0; i--)
                    if (s_commits[i].PostVersion == cursor) { step = s_commits[i]; break; }
                if (step == null || step.PayloadPruned) return false;
                reversed.Add(step);
                cursor = step.ParentVersion;
            }
            if (cursor != fromVersion || reversed.Count == 0) return false;
            reversed.Reverse();
            chain = reversed;
            return true;
        }
    }

    /// <summary>Why a road a later one joins is not torn up, for whoever asked. An admin is told which road that is as well
    /// (<see cref="LaterRoadOn"/>).</summary>
    internal const string LaterRoadText = "Another road built later joins this one, so this one can't be torn up. Tear up the later one first.";

    /// <summary>The road built later that keeps the road of commit <paramref name="commitId"/> from being torn up
    /// (<see cref="FindDependentCommit"/>); null where none does.</summary>
    internal static NetworkDeltaCommit? LaterRoadOn(int commitId)
    {
        lock (s_gate)
            return s_commits.Find(c => c.CommitId == commitId) is { Kind: CommitKind.ManualRoad, IsReverted: false } target ? FindDependentCommit(target, s_commits) : null;
    }

    /// <summary>Why a road is not torn up where players changed the ground it had changed (<see cref="RevertResult.Earthworks"/>), for
    /// whoever asked. An admin is told where as well, and may force it.</summary>
    internal const string EarthworksText = "The ground along this road has been dug or raised since it was built, so it can't be torn up. Ask an admin.";

    /// <summary>Why a road is not torn up where players built on it or on ground it raised or lowered (<see cref="RevertResult.Pieces"/>), for
    /// whoever asked. An admin is told where as well, and may force it.</summary>
    internal const string BuiltOnText = "Players have built on this road or on ground it raised or lowered, so it can't be torn up. Ask an admin.";

    /// <summary>What players did on the ground of the road of commit <paramref name="commitId"/> since, by zone
    /// (<see cref="RoadTerrainModifier.GoesWith"/>); empty where there is nothing, or no such road stands.</summary>
    private static Dictionary<Vector2s, RoadTerrainModifier.Goes> GoesWith(int commitId) =>
        GetCommit(commitId) is { Kind: CommitKind.ManualRoad, IsReverted: false } road
            ? RoadTerrainModifier.GoesWith(road.ReachedZones, road.AdditionIndex, road.AddedCellPoints, road.RaisedPoints, road.BuiltPieces) : new();

#if ROADS_TESTS
    /// <summary>Spots of the ground that road changed that players changed since, and the first.</summary>
    internal static int EarthworksOn(int commitId, out Vector2 at) => Earthworks(GoesWith(commitId), out at);
#endif

    private static int Earthworks(IReadOnlyDictionary<Vector2s, RoadTerrainModifier.Goes> goes, out Vector2 at)
    {
        at = default;
        int found = 0;
        foreach (var zone in goes)
            foreach (int vertex in zone.Value.Worked.Keys)
                if (found++ == 0) at = RoadTerrainModifier.WorkedAt(zone.Key, vertex);
        return found;
    }

    private static int Pieces(IReadOnlyDictionary<Vector2s, RoadTerrainModifier.Goes> goes, out Vector2 at)
    {
        // One by a zone's border stands on the ground of both.
        var pieces = new List<Vector3>();
        foreach (var zone in goes)
            foreach (Vector3 piece in zone.Value.Pieces) if (!pieces.Contains(piece)) pieces.Add(piece);
        at = pieces.Count > 0 ? new Vector2(pieces[0].x, pieces[0].z) : default;
        return pieces.Count;
    }

    /// <summary>The network's additions past <paramref name="carried"/> that a write of <paramref name="zone"/> lays there
    /// (<paramref name="points"/>, or their structures) and that can be torn up again: what the write remembers the ground for.
    /// A client does not know of every road what it was, and takes one it does not know for such a road.</summary>
    internal static List<int> TearableSince(int carried, Vector2s zone, List<RoadSpatialGrid.RoadPoint> points)
    {
        var tearable = new List<int>();
        bool all = RoadLifecycleManager.HoldsTheNetwork;
        if (carried >= RoadSpatialGrid.AppendCount || all && !s_hasActiveCommits) return tearable;
        var laid = new HashSet<int>();
        foreach (RoadSpatialGrid.RoadPoint p in points) if (p.addition > 0 && p.addition > carried) laid.Add(p.addition);
        lock (s_gate)
            foreach (NetworkDeltaCommit c in s_commits)
            {
                bool here = laid.Remove(c.AdditionIndex) || c.AdditionIndex > carried && c.ReachedZones.Contains(zone);
                if (here && c.Kind == CommitKind.ManualRoad && !c.IsReverted) tearable.Add(c.AdditionIndex);
            }
        if (!all) tearable.AddRange(laid);
        return tearable;
    }

    /// <summary>A road was built through these explored zones, left alone until then (NetworkCutoff.Admit).</summary>
    internal static void Opened(IReadOnlyCollection<Vector2s> zones)
    {
        if (zones.Count == 0) return;
        lock (s_gate) { s_opened.UnionWith(zones); s_commitLogDirty = true; }
    }

    /// <summary>Of <paramref name="zones"/>, the explored ones a road had opened (<see cref="Opened"/>) are left alone again (NetworkCutoff.Readmit),
    /// so no road levels what a player shaped there: each once the ground of the roads undone there is put back, and only while no road
    /// that stands, the network's own included, is gathered there and no structure built stands in it. Where the network's road runs, the
    /// zone stays open and that road whole. What was written meanwhile beside it (NetworkCutoff.SeamWeight) stays.</summary>
    internal static void CloseOpened(IReadOnlyCollection<Vector2s> zones)
    {
        var closing = new HashSet<Vector2s>(zones);
        lock (s_gate)
        {
            closing.IntersectWith(s_opened);
            if (closing.Count == 0) return;
            foreach (NetworkDeltaCommit c in s_commits)
                if (c.Kind == CommitKind.ManualRoad && !c.IsReverted) closing.ExceptWith(c.ReachedZones);
        }
        closing.RemoveWhere(zone => RoadTerrainModifier.HasPendingTerrainRevert(zone) || RoadSpatialGrid.GetRoadPointsInZone(zone).Count > 0);
        closing = StructurePlans.WithoutBuilt(closing);
        if (closing.Count == 0) return;
        NetworkCutoff.Readmit(closing);
        lock (s_gate) { s_opened.ExceptWith(closing); s_commitLogDirty = true; }
    }

    /// <summary>
    /// Pure dependency guard for <see cref="TryRevertCommit"/>: uses 64 m grid cells as a candidate filter and returns
    /// the earliest later non-reverted commit that actually depends on <paramref name="target"/> — via raised points
    /// touching <paramref name="target"/>'s addition or raised points, road points joining/overlapping
    /// <paramref name="target"/>'s road footprint (within combined half-widths plus <see cref="RoadConstants.RoadWidth"/>),
    /// or shared crossings, stair runs, or built structure pieces. Independent parallel roads in the same 64 m cell
    /// return null so they may be reverted in any order.
    /// </summary>
    public static NetworkDeltaCommit? FindDependentCommit(NetworkDeltaCommit target, IReadOnlyList<NetworkDeltaCommit> allCommits)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        var targetPointsByCell = new Dictionary<Vector2i, List<(Vector2 Pos, float HalfWidth)>>();
        foreach (CellPointEntry e in target.AddedCellPoints)
        {
            if (!targetPointsByCell.TryGetValue(e.Cell, out var list))
                targetPointsByCell[e.Cell] = list = new List<(Vector2, float)>();
            list.Add((e.Point.p, e.Point.w * 0.5f));
        }

        var targetRaisedByCell = new Dictionary<Vector2i, List<Vector2>>();
        foreach (RaisedPointEntry r in target.RaisedPoints)
        {
            if (!targetRaisedByCell.TryGetValue(r.Cell, out var list))
                targetRaisedByCell[r.Cell] = list = new List<Vector2>();
            list.Add(r.Position);
        }

        float crossingR2 = BridgeLayout.SameSiteRadius * BridgeLayout.SameSiteRadius;
        float stairR2 = BuiltStairs.SameRunReach * BuiltStairs.SameRunReach;
        float pieceR2 = UndoPositionTolerance * UndoPositionTolerance;

        for (int i = 0; i < allCommits.Count; i++)
        {
            NetworkDeltaCommit later = allCommits[i];
            if (later.CommitId <= target.CommitId || later.IsReverted || later.Kind == CommitKind.Revert) continue;

            // 1. Raised points: depends if it raised a point owned by target, or raised the exact same coordinate target raised.
            foreach (RaisedPointEntry r in later.RaisedPoints)
            {
                if (r.OldAddition == target.AdditionIndex) return later;
                if (targetRaisedByCell.TryGetValue(r.Cell, out var raisedList))
                {
                    for (int j = 0; j < raisedList.Count; j++)
                        if ((raisedList[j] - r.Position).sqrMagnitude <= 1e-4f)
                            return later;
                }
            }

            // 2. Road join / footprint overlap: use cell + 1-cell border neighborhood as candidate filter,
            //    then verify actual distance <= halfWidthA + halfWidthB + RoadWidth (handles cross-seam joins too).
            if (targetPointsByCell.Count > 0)
            {
                foreach (CellPointEntry e in later.AddedCellPoints)
                {
                    float laterHalf = e.Point.w * 0.5f;
                    Vector2 lp = e.Point.p;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (!targetPointsByCell.TryGetValue(new Vector2i(e.Cell.x + dx, e.Cell.y + dz), out var candidates))
                                continue;
                            for (int j = 0; j < candidates.Count; j++)
                            {
                                float reach = candidates[j].HalfWidth + laterHalf + RoadConstants.RoadWidth;
                                if ((candidates[j].Pos - lp).sqrMagnitude <= reach * reach)
                                    return later;
                            }
                        }
                    }
                }
            }

            // 3. Shared crossings, stair runs, or structure pieces.
            if (target.AddedCrossingEnds.Count > 0 && later.AddedCrossingEnds.Count > 0)
            {
                foreach (var (tf, tt) in target.AddedCrossingEnds)
                    foreach (var (lf, lt) in later.AddedCrossingEnds)
                        if (((tf - lf).sqrMagnitude <= crossingR2 && (tt - lt).sqrMagnitude <= crossingR2)
                            || ((tf - lt).sqrMagnitude <= crossingR2 && (tt - lf).sqrMagnitude <= crossingR2))
                            return later;
            }
            if (target.AddedStairRunEnds.Count > 0 && later.AddedStairRunEnds.Count > 0)
            {
                foreach (var (tf, tt) in target.AddedStairRunEnds)
                    foreach (var (lf, lt) in later.AddedStairRunEnds)
                        if ((tf - lf).sqrMagnitude <= stairR2 && (tt - lt).sqrMagnitude <= stairR2)
                            return later;
            }
            if (target.BuiltPieces.Count > 0 && later.BuiltPieces.Count > 0)
            {
                foreach (StructurePieceRef tp in target.BuiltPieces)
                    foreach (StructurePieceRef lp in later.BuiltPieces)
                    {
                        if (!string.Equals(tp.Prefab, lp.Prefab, StringComparison.Ordinal)) continue;
                        Vector3 d = tp.Position - lp.Position;
                        if (d.x * d.x + d.y * d.y + d.z * d.z <= pieceR2)
                            return later;
                    }
            }
        }
        return null;
    }

    /// <summary>Whether the road of commit <paramref name="commitId"/> may be torn up as far as it, the roads since and players' work say
    /// (<see cref="TryRevertCommit"/>); not whether now (ManualRoads.NotNow). <paramref name="goes"/>: what players did on its ground.</summary>
    internal static bool MayRevert(int commitId, bool force, out NetworkDeltaCommit? target, out Dictionary<Vector2s, RoadTerrainModifier.Goes> goes, out RevertResult result, out string error)
    {
        target = null; goes = new(); result = default; error = "";
        if (ManualRoads.NoChanges is string never)
        {
            error = never;
            return false;
        }
        NetworkDeltaCommit? dependent;
        lock (s_gate)
        {
            for (int i = s_commits.Count - 1; i >= 0; i--)
                if (s_commits[i].CommitId == commitId) { target = s_commits[i]; break; }
            if (target == null)
            {
                error = $"Commit #{commitId} was not found in the commit log.";
                return false;
            }
            if (target.Kind != CommitKind.ManualRoad)
            {
                error = $"Only manual road commits can be reverted (commit #{commitId} is {target.Kind}).";
                return false;
            }
            if (target.IsReverted)
            {
                error = $"Commit #{commitId} ({target.Label}) has already been reverted.";
                return false;
            }
            dependent = FindDependentCommit(target, s_commits);
        }

        if (StagedIslands.ManualRoadRefusalReaching(target.ReachedZones) is string stagedReaching)
        {
            error = stagedReaching;
            return false;
        }

        if (dependent != null)
        {
            error = LaterRoadText;
            return false;
        }
        goes = GoesWith(commitId);
        int earthworks = Earthworks(goes, out Vector2 earthworksAt), pieces = Pieces(goes, out Vector2 piecesAt);
        result = new RevertResult(target, earthworks, earthworksAt, pieces, piecesAt);
        if (pieces + earthworks > 0 && !force)
        {
            error = pieces > 0 ? BuiltOnText : EarthworksText;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Safe commit-based undo of manual road commit <paramref name="commitId"/>:
    /// refuses if any later non-reverted commit depends on it, or, without <paramref name="force"/>, if players changed the ground
    /// it had changed or built on it (<see cref="GoesWith"/>), which <paramref name="result"/> then tells of; otherwise atomically removes its road points, restores any
    /// raised points to their exact prior height and addition ordinal, puts back all manual-road metadata through
    /// <see cref="RoadNetworkGenerator.ManualUndo.PutBack(NetworkDeltaCommit, Action{string, Action})"/>, emits a monotonic forward
    /// <see cref="CommitKind.Revert"/> commit (never recycling an old <see cref="RoadSpatialGrid.RoadNetworkVersion"/>),
    /// destroys matching procedural structure ZDOs while strictly preserving player-built pieces (<see cref="PlayerChanges.IsPlayers"/>),
    /// and restores/re-bakes terrain and captured vegetation/rocks in affected zones (frame-paced via
    /// <see cref="TickUndoRollout"/> when <see cref="PacedUndoEnabled"/> is true and the scene is live, or synchronous in
    /// headless mode).
    /// </summary>
    public static bool TryRevertCommit(int commitId, RoadRules rules, out RevertResult result, out string error, bool force = false) =>
        TryRevertCommit(commitId, rules, out result, out error, force, given: null);

    /// <inheritdoc cref="TryRevertCommit(int, RoadRules, out RevertResult, out string, bool)"/>
    /// <param name="given">For a forced one that waited: what players had done on its ground when it was given (<see cref="MayRevert"/>), which alone goes with
    /// the road, as they left it then; null for one given now.</param>
    internal static bool TryRevertCommit(int commitId, RoadRules rules, out RevertResult result, out string error, bool force, IReadOnlyDictionary<Vector2s, RoadTerrainModifier.Goes>? given)
    {
        // As a manual road's commit: no island may be building on what this changes.
        if (ManualRoads.NotNow is string busy)
        {
            (result, error) = (default, busy);
            return false;
        }
        if (!MayRevert(commitId, force, out NetworkDeltaCommit? found, out Dictionary<Vector2s, RoadTerrainModifier.Goes> now, out result, out error)) return false;
        NetworkDeltaCommit target = found!;
        IReadOnlyDictionary<Vector2s, RoadTerrainModifier.Goes> goes = given ?? now;
        int earthworks = Earthworks(goes, out Vector2 earthworksAt), pieces = Pieces(goes, out Vector2 piecesAt);
        List<Vector2> inLocations = RoadTerrainModifier.InLocations(target.AddedCellPoints);
        var startPoints = new List<(Vector2, string)>(target.AddedStartPoints);

        // 1. Atomically revert road grid points & raises, emitting a monotonic forward RoadNetworkVersion.
        if (!RoadSpatialGrid.CommitRevert(target.AddedCellPoints, target.RaisedPoints, target.AdditionIndex,
                target.AddedLength, target.ReachedZones, out RoadSpatialGrid.RevertGridResult gridResult, out string gridError))
        {
            error = gridError;
            return false;
        }

        // From here the road is gone from the network, and the undo stands: it is recorded and saved, and what cannot be put back is said, the rest going on.
        var unfinished = new List<string>();
        void Step(string what, Action step)
        {
            try { step(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                unfinished.Add(what);
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[UNDO] commit #{commitId}: its {what} could not be put back: {e}");
            }
        }

        // 2. Mark target as reverted and emit monotonic forward Revert commit: in that order, as a full history drops undone roads first.
        lock (s_gate) target.IsReverted = true;
        var revertCommit = Record(new NetworkDeltaCommit
        {
            ParentVersion = gridResult.ParentVersion,
            PostVersion = gridResult.PostVersion,
            AdditionIndex = gridResult.AdditionIndex,
            Kind = CommitKind.Revert,
            Label = RevertLabel(target.CommitId) + target.Label,
            CreatorId = target.CreatorId ?? "",
            TimestampUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            RevertedCommitId = target.CommitId,
            With = force ? goes : null,
            InLocations = inLocations,
            AddedLength = -target.AddedLength,
            RemovedCellPoints = gridResult.RemovedPoints,
            RaisedPoints = gridResult.RestoredRaises,
            RemovedStartPoints = startPoints,
            ReachedZones = new HashSet<Vector2s>(target.ReachedZones),
        });
        PlayerRoadLedger.MarkReverted(target.CommitId);
        RoadNetworkGenerator.MarkNetworkDirty();

        // 3. Put back every manual-road metadata record through the one owner (ManualUndo.PutBack), and advance vegetation clearing.
        RoadNetworkGenerator.ManualUndo.PutBack(target, Step);
        lock (s_gate) target.UndoSessionState = null;
        Step("vegetation clearing", () => VegetationClearing.AppendPublished(gridResult.ParentVersion));

        // 4. What stands of it goes, its terrain is put back, then its rocks and vegetation (skipping spots players built on, or
        //    surviving roads and structures stand on): over the next frames (TickUndoRollout), or by the same steps now.
        var condemnedStructures = new HashSet<ZDOID>();
        int destroyedZdos = 0, zones = 0;
        PendingUndoRestoreBatch? restores = null;
        Step("bridge and staircase pieces", () => destroyedZdos = StructurePlacement.UndoStructureZdos(target.BuiltPieces, target.ReachedZones, condemnedStructures));
        Step("ground", () => zones = RoadTerrainModifier.RecordRevertedZones(target.ReachedZones, target.AdditionIndex, revertCommit.With, target.AddedCellPoints, gridResult.RestoredRaises, revertCommit.InLocations));
        Step("plants and rocks", () => restores = EnqueueUndoRestoreBatch(target, condemnedStructures));
        bool owed = PacedUndoEnabled && ZNetScene.instance != null && ZDOMan.instance != null;
        if (!owed)
        {
            Step("loaded ground", () => zones = RoadTerrainModifier.ApplyRevertedZonesToLoaded());
            Step("pieces, plants and rocks in the world", FinishUndoRollout);
        }
        else if (ShouldDrainUndoZdosImmediately())
        {
            // Headless dedicated servers hold no Unity piece instances; draining unloaded ZDOs synchronously
            // avoids stranding undone bridge/stair ZDOs across multiple server ticks while keeping listen-host
            // GameObject teardown frame-paced.
            Step("bridge and staircase pieces", DrainUndoZdosNow);
        }
        Step("explored land", () => CloseOpened(target.ReachedZones));

        ManualRoads.ForgetSearch();
        result = new RevertResult(target.CommitId, revertCommit.CommitId, gridResult.ParentVersion, gridResult.PostVersion,
            gridResult.RemovedPoints.Count, gridResult.RestoredRaises.Count, destroyedZdos, zones, target.Label,
            (owed ? restores?.Vegetation.Count : restores?.RestoredVegetation) ?? 0, (owed ? restores?.Rocks.Count : restores?.RestoredRocks) ?? 0,
            earthworks, earthworksAt, pieces, piecesAt, owed, string.Join(", ", unfinished));
        return true;
    }

    /// <summary>
    /// Frame-paced world-side undo teardown owner (called once per frame from <c>ProceduralRoadsPlugin.Update</c> on both
    /// host/server and clients): drains at most <see cref="MaxUndoZdosPerFrame"/> structure ZDO removals, reverts at most
    /// <see cref="MaxUndoTerrainZonesPerFrame"/> loaded terrain zone, and restores at most
    /// <see cref="MaxUndoRestoresPerFrame"/> rocks/vegetation within <see cref="UndoFrameBudgetMs"/> ms.
    /// </summary>
    internal static int TickUndoRollout()
    {
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HasNetwork) return 0;
        bool hasZdos = RoadLifecycleManager.HoldsTheNetwork && StructurePlacement.PendingUndoZdoCount > 0;
        bool hasTerrain = RoadTerrainModifier.PendingTerrainRevertZones().Count > 0;
        bool hasRestores = RoadLifecycleManager.HoldsTheNetwork && s_pendingUndoRestores.Count > 0;
        if (!hasZdos && !hasTerrain && !hasRestores) return 0;

        var budget = System.Diagnostics.Stopwatch.StartNew();
        int workDone = 0;

        // 1. Host/server: drain structure ZDO teardown (<= MaxUndoZdosPerFrame).
        if (hasZdos)
            workDone += StructurePlacement.DrainPendingUndoZdos(MaxUndoZdosPerFrame, budget, UndoFrameBudgetMs);

        // 2. Host/server AND clients: revert at most 1 loaded terrain zone per frame.
        if (hasTerrain && (workDone == 0 || budget.Elapsed.TotalMilliseconds < UndoFrameBudgetMs))
            workDone += RoadTerrainModifier.ApplyRevertedZonesToLoaded(MaxUndoTerrainZonesPerFrame);

        // 3. Host/server: restore rocks first, then vegetation (<= MaxUndoRestoresPerFrame within budget).
        if (hasRestores)
            workDone += DrainPendingUndoRestores(MaxUndoRestoresPerFrame, budget, UndoFrameBudgetMs, workDone);
        return workDone;
    }

    /// <summary>
    /// What a road torn up still owes the world done at once, before a world save copies the world: its pieces gone and its
    /// rocks and vegetation back, as the network saved with them has no such road. The queues are held in memory only: a
    /// world left part way through would keep the rest of the pieces, belonging to no road. The game drops a destroyed
    /// object's data on its next update, so that is asked for here. Terrain still to be put back is saved with the commit log.
    /// </summary>
    /// <summary>True when <see cref="TryRevertCommit"/> should drain structure undo ZDOs immediately instead of frame-pacing them
    /// (headless dedicated servers have no loaded Unity GameObjects, so ZDO removal is a ~0.002 ms dictionary erase).</summary>
    internal static bool ShouldDrainUndoZdosImmediately() =>
#if !ROADS_TESTS
        ZNet.instance != null && ZNet.instance.IsDedicated();
#else
        s_drainUndoZdosImmediatelyForTests;
#endif

#if ROADS_TESTS
    internal static bool s_drainUndoZdosImmediatelyForTests;
#endif

    private static void DrainUndoZdosNow()
    {
        StructurePlacement.DrainPendingUndoZdos(int.MaxValue);
#if !ROADS_TESTS // the tests' ZDOMan has no such call: its queue is read instead
        ZDOMan.instance?.SendDestroyed();
#endif
    }

    internal static void FinishUndoRollout()
    {
        if (!HasPendingUndoRollout) return;
        DrainUndoZdosNow();
        DrainPendingUndoRestores(int.MaxValue, null, double.PositiveInfinity, 0);
    }

    /// <summary>Restores at most <paramref name="maxCount"/> rocks, then vegetation, within the budget (at least one when
    /// nothing else was done this frame). How many were looked at.</summary>
    private static int DrainPendingUndoRestores(int maxCount, System.Diagnostics.Stopwatch? budget, double budgetMs, int workDone)
    {
        int restoredThisFrame = 0;
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HoldsTheNetwork) return 0;
        if (ZDOMan.instance != null && ZNetScene.instance != null)
        {
            while (restoredThisFrame < maxCount && s_pendingUndoRestores.Count > 0)
            {
                if (budget != null && workDone > 0 && budget.Elapsed.TotalMilliseconds >= budgetMs) break;
                PendingUndoRestoreBatch batch = s_pendingUndoRestores.Peek();
                if (batch.RockIndex < batch.Rocks.Count)
                {
                    CarvedRockEntry entry = batch.Rocks[batch.RockIndex++];
                    Vector2s zone = ZoneSystem.GetZone(entry.Position);
                    if (!batch.PlayerPositionsByZone.TryGetValue(zone, out var players))
                        batch.PlayerPositionsByZone[zone] = players = PlayerChanges.PiecesNear(zone);
                    if (ShouldRestoreRock(entry.Position, players, HasSurvivingRoadAt(entry.Position),
                            HasSurvivingStructureAt(entry.Position, RockRestorePlayerGuardRadius, batch.CondemnedStructures))
                        && RestoreRockEntry(entry))
                        batch.RestoredRocks++;
                    restoredThisFrame++;
                    workDone++;
                }
                else if (batch.VegIndex < batch.Vegetation.Count)
                {
                    ClearedVegetationEntry entry = batch.Vegetation[batch.VegIndex++];
                    Vector2s zone = ZoneSystem.GetZone(entry.Position);
                    if (!batch.PlayerPositionsByZone.TryGetValue(zone, out var players))
                        batch.PlayerPositionsByZone[zone] = players = PlayerChanges.PiecesNear(zone);
                    if (ShouldRestoreVegetation(entry.Position, players, HasSurvivingRoadAt(entry.Position),
                            HasSurvivingStructureAt(entry.Position, VegetationRestorePlayerGuardRadius, batch.CondemnedStructures))
                        && RestoreVegetationEntry(entry))
                        batch.RestoredVegetation++;
                    restoredThisFrame++;
                    workDone++;
                }
                if (batch.Done) s_pendingUndoRestores.Dequeue();
            }
        }
        return restoredThisFrame;
    }

    private static PendingUndoRestoreBatch? EnqueueUndoRestoreBatch(NetworkDeltaCommit target, HashSet<ZDOID> condemnedStructures)
    {
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HoldsTheNetwork
            || ZDOMan.instance == null || ZNetScene.instance == null)
            return null;
        List<CarvedRockEntry> rocks;
        List<ClearedVegetationEntry> vegetation;
        lock (s_gate)
        {
            rocks = target.CarvedRocks.Count > 0 ? new List<CarvedRockEntry>(target.CarvedRocks) : new List<CarvedRockEntry>(0);
            vegetation = target.ClearedVegetation.Count > 0 ? new List<ClearedVegetationEntry>(target.ClearedVegetation) : new List<ClearedVegetationEntry>(0);
        }
        if (rocks.Count == 0 && vegetation.Count == 0) return null;
        var batch = new PendingUndoRestoreBatch(rocks, vegetation, condemnedStructures);
        s_pendingUndoRestores.Enqueue(batch);
        return batch;
    }

    // ---- Lazy post-commit vegetation & rock snapshot attachment + safe restore ----

    /// <summary>
    /// Resolves which active (non-reverted) <see cref="CommitKind.ManualRoad"/> commit's addition ordinal owns a
    /// cleared vegetation or carved rock at <paramref name="pos"/> within <paramref name="searchRadius"/>.
    /// Returns false when no active manual commit covers <paramref name="pos"/>, or when an older base road
    /// (<c>addition == 0</c>) or non-manual road already covers <paramref name="pos"/> (either directly within its
    /// half-width or at least as close as the nearest active manual commit).
    /// </summary>
    public static bool TryFindCommitAdditionAt(Vector2 pos, float searchRadius, out int additionIndex)
    {
        additionIndex = 0;
        if (!s_hasActiveCommits || searchRadius <= 0f || !RoadConstants.InWorld(pos))
            return false;
        if (!IsInActiveManualZone(pos, searchRadius))
            return false;

        ActiveManualIndex? index = s_activeManualIndex;
        if (index == null || index.Additions.Count == 0) return false;
        HashSet<int> activeManualAdditions = index.Additions;
        List<(int addition, List<StructurePieceRef> pieces)> activePieces = index.Pieces;

        float bestNonManualDistSq = float.PositiveInfinity;
        bool coveredByNonManualWidth = false;
        float bestManualDistSq = float.PositiveInfinity;
        int bestManualAddition = 0;

        List<RoadSpatialGrid.RoadPoint> near = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(pos.x, 0f, pos.y), searchRadius);
        for (int i = 0; i < near.Count; i++)
        {
            RoadSpatialGrid.RoadPoint rp = near[i];
            if (!rp.Walked) continue;
            float dx = rp.p.x - pos.x, dy = rp.p.y - pos.y;
            float dSq = dx * dx + dy * dy;
            if (rp.addition > 0 && activeManualAdditions.Contains(rp.addition))
            {
                if (dSq < bestManualDistSq || (dSq == bestManualDistSq && (bestManualAddition == 0 || rp.addition < bestManualAddition)))
                {
                    bestManualDistSq = dSq;
                    bestManualAddition = rp.addition;
                }
            }
            else
            {
                if (dSq < bestNonManualDistSq) bestNonManualDistSq = dSq;
                float halfW = rp.w * 0.5f;
                if (dSq <= halfW * halfW) coveredByNonManualWidth = true;
            }
        }

        // Also check built structure pieces of active manual commits (e.g., bridge deck or staircase with no walked road point under it).
        float searchRadiusSq = searchRadius * searchRadius;
        for (int i = 0; i < activePieces.Count; i++)
        {
            var (addition, pieces) = activePieces[i];
            for (int j = 0; j < pieces.Count; j++)
            {
                Vector3 p = pieces[j].Position;
                float dx = p.x - pos.x, dy = p.z - pos.y;
                float dSq = dx * dx + dy * dy;
                if (dSq <= searchRadiusSq && (dSq < bestManualDistSq || (dSq == bestManualDistSq && (bestManualAddition == 0 || addition < bestManualAddition))))
                {
                    bestManualDistSq = dSq;
                    bestManualAddition = addition;
                }
            }
        }

        if (bestManualAddition <= 0) return false;
        if (coveredByNonManualWidth || bestNonManualDistSq <= bestManualDistSq) return false;

        additionIndex = bestManualAddition;
        return true;
    }

    /// <summary>
    /// Snapshot-before-mutate hook for cleared or turned vegetation: resolves the owning active manual commit at
    /// <paramref name="position"/> (skipping base worldgen <c>addition == 0</c>), deduplicates and caps at
    /// <see cref="MaxUndoVegetationPerCommit"/>, attaches the snapshot, and sets <see cref="CommitLogDirty"/>.
    /// </summary>
    public static bool RecordClearedVegetation(int prefabHash, Vector3 position, Quaternion rotation, Vector3 scale,
        bool wasTurnedLog, Quaternion previousRotation, ZDOID originalZdoId, float searchRadius = -1f)
    {
        if (!s_hasActiveCommits) return false;
        float radius = searchRadius > 0f ? searchRadius : DefaultVegetationAttachRadius;
        var pos2D = new Vector2(position.x, position.z);
        if (!IsInActiveManualZone(pos2D, radius)) return false;
        if (!TryFindCommitAdditionAt(pos2D, radius, out int additionIndex))
            return false;
        return AttachClearedVegetation(additionIndex, new ClearedVegetationEntry(
            prefabHash, position, rotation, SanitizeScale(scale), wasTurnedLog, previousRotation, originalZdoId));
    }

    /// <summary>Attaches a <see cref="ClearedVegetationEntry"/> directly onto the active manual commit with <paramref name="additionIndex"/>.</summary>
    internal static bool AttachClearedVegetation(int additionIndex, ClearedVegetationEntry entry)
    {
        if (additionIndex <= 0) return false;
        float dedupeSq = UndoPositionTolerance * UndoPositionTolerance;
        lock (s_gate)
        {
            NetworkDeltaCommit? commit = FindActiveManualCommitByAdditionLocked(additionIndex);
            if (commit == null || commit.ClearedVegetation.Count >= MaxUndoVegetationPerCommit)
                return false;
            bool hasId = entry.OriginalZdoUserId != 0L || entry.OriginalZdoId != 0u;
            for (int i = 0; i < commit.ClearedVegetation.Count; i++)
            {
                ClearedVegetationEntry existing = commit.ClearedVegetation[i];
                if (hasId && existing.OriginalZdoUserId == entry.OriginalZdoUserId && existing.OriginalZdoId == entry.OriginalZdoId)
                    return false;
                if (existing.PrefabHash == entry.PrefabHash)
                {
                    Vector3 d = existing.Position - entry.Position;
                    if (d.x * d.x + d.y * d.y + d.z * d.z <= dedupeSq)
                        return false;
                }
            }
            commit.ClearedVegetation.Add(entry);
            s_commitLogDirty = true;
            return true;
        }
    }

    /// <summary>
    /// Snapshot-before-mutate hook for removed, swapped, or carved rocks: resolves the owning active manual commit at
    /// <paramref name="position"/> (skipping base worldgen <c>addition == 0</c>), deduplicates (preserving the first
    /// pre-carve snapshot), caps at <see cref="MaxUndoRocksPerCommit"/>, attaches the snapshot, and sets
    /// <see cref="CommitLogDirty"/>.
    /// </summary>
    public static bool RecordCarvedRock(RockUndoKind kind, int originalPrefabHash, Vector3 position, Quaternion rotation,
        Vector3 scale, ZDOID targetZdoId, string previousHealthData = "", float searchRadius = DefaultRockAttachRadius)
    {
        if (!s_hasActiveCommits) return false;
        float radius = searchRadius > 0f ? searchRadius : DefaultRockAttachRadius;
        var pos2D = new Vector2(position.x, position.z);
        if (!IsInActiveManualZone(pos2D, radius)) return false;
        if (!TryFindCommitAdditionAt(pos2D, radius, out int additionIndex))
            return false;
        bool hasPostCarveHealth = false;
        string postCarveHealth = "";
        if ((kind == RockUndoKind.SwappedToFractured || kind == RockUndoKind.CarvedMineRock5)
            && !targetZdoId.IsNone() && ZDOMan.instance != null && ZDOMan.instance.GetZDO(targetZdoId) is ZDO liveZdo)
        {
            hasPostCarveHealth = true;
            postCarveHealth = liveZdo.GetString(ZDOVars.s_health, "");
        }
        return AttachCarvedRock(additionIndex, new CarvedRockEntry(
            kind, originalPrefabHash, position, rotation, SanitizeScale(scale), targetZdoId,
            previousHealthData, hasPostCarveHealth, postCarveHealth));
    }

    /// <summary>Attaches a <see cref="CarvedRockEntry"/> directly onto the active manual commit with <paramref name="additionIndex"/>.
    /// Upgrades a previously <see cref="RockUndoKind.SwappedToFractured"/> or <see cref="RockUndoKind.CarvedMineRock5"/> entry to
    /// <see cref="RockUndoKind.RemovedWhole"/> if a later pass removes the rock completely.</summary>
    internal static bool AttachCarvedRock(int additionIndex, CarvedRockEntry entry)
    {
        if (additionIndex <= 0) return false;
        float dedupeSq = UndoPositionTolerance * UndoPositionTolerance;
        lock (s_gate)
        {
            NetworkDeltaCommit? commit = FindActiveManualCommitByAdditionLocked(additionIndex);
            if (commit == null) return false;
            bool hasId = entry.TargetZdoUserId != 0L || entry.TargetZdoId != 0u;
            for (int i = 0; i < commit.CarvedRocks.Count; i++)
            {
                CarvedRockEntry existing = commit.CarvedRocks[i];
                bool sameZdo = hasId && existing.TargetZdoUserId == entry.TargetZdoUserId && existing.TargetZdoId == entry.TargetZdoId;
                Vector3 d = existing.Position - entry.Position;
                bool sameSpot = d.x * d.x + d.y * d.y + d.z * d.z <= dedupeSq;
                if (sameZdo || (sameSpot && (existing.OriginalPrefabHash == entry.OriginalPrefabHash
                    || (existing.Kind == RockUndoKind.SwappedToFractured && entry.Kind == RockUndoKind.RemovedWhole))))
                {
                    if (entry.Kind == RockUndoKind.RemovedWhole
                        && (existing.Kind == RockUndoKind.SwappedToFractured || existing.Kind == RockUndoKind.CarvedMineRock5))
                    {
                        string preservedHealth = existing.Kind == RockUndoKind.CarvedMineRock5 ? existing.PreviousHealthData : "";
                        commit.CarvedRocks[i] = new CarvedRockEntry(
                            RockUndoKind.RemovedWhole, existing.OriginalPrefabHash, existing.Position, existing.Rotation, existing.Scale,
                            existing.TargetZdoUserId, existing.TargetZdoId, preservedHealth);
                        s_commitLogDirty = true;
                        return true;
                    }
                    return false;
                }
            }
            if (commit.CarvedRocks.Count >= MaxUndoRocksPerCommit)
                return false;
            commit.CarvedRocks.Add(entry);
            s_commitLogDirty = true;
            return true;
        }
    }

    private static NetworkDeltaCommit? FindActiveManualCommitByAdditionLocked(int additionIndex)
    {
        for (int i = s_commits.Count - 1; i >= 0; i--)
        {
            NetworkDeltaCommit c = s_commits[i];
            if (c.Kind == CommitKind.ManualRoad && !c.IsReverted && c.AdditionIndex == additionIndex)
                return c;
        }
        return null;
    }

    private static Vector3 SanitizeScale(Vector3 scale)
    {
        if (!ManualRoadDraft.IsFinite(scale.x) || !ManualRoadDraft.IsFinite(scale.y) || !ManualRoadDraft.IsFinite(scale.z)
            || scale.x <= 0f || scale.y <= 0f || scale.z <= 0f)
            return Vector3.one;
        return scale;
    }

    /// <summary>
    /// Pure restore guard for cleared vegetation: returns false if any player-built object is within
    /// <see cref="VegetationRestorePlayerGuardRadius"/> (2.5 m) horizontally or if any surviving road or structure
    /// still occupies <paramref name="position"/>.
    /// </summary>
    public static bool ShouldRestoreVegetation(Vector3 position, IReadOnlyList<Vector3> playerPositions,
        bool survivingRoadAtPosition, bool survivingStructureAtPosition) =>
        ShouldRestoreAt(position, playerPositions, VegetationRestorePlayerGuardRadius, survivingRoadAtPosition, survivingStructureAtPosition);

    /// <summary>
    /// Pure restore guard for carved or removed rocks: returns false if any player-built object is within
    /// <see cref="RockRestorePlayerGuardRadius"/> (3.5 m) horizontally or if any surviving road or structure still
    /// occupies <paramref name="position"/>.
    /// </summary>
    public static bool ShouldRestoreRock(Vector3 position, IReadOnlyList<Vector3> playerPositions,
        bool survivingRoadAtPosition, bool survivingStructureAtPosition) =>
        ShouldRestoreAt(position, playerPositions, RockRestorePlayerGuardRadius, survivingRoadAtPosition, survivingStructureAtPosition);

    private static bool ShouldRestoreAt(Vector3 position, IReadOnlyList<Vector3>? playerPositions,
        float playerGuardRadius, bool survivingRoadAtPosition, bool survivingStructureAtPosition)
    {
        if (survivingRoadAtPosition || survivingStructureAtPosition) return false;
        if (playerPositions != null)
        {
            float guardSq = playerGuardRadius * playerGuardRadius;
            for (int i = 0; i < playerPositions.Count; i++)
            {
                Vector3 p = playerPositions[i];
                float dx = p.x - position.x, dz = p.z - position.z;
                if (dx * dx + dz * dz <= guardSq) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// World-state restore guard for cleared vegetation at <paramref name="position"/>: checks
    /// <see cref="PlayerChanges.IsPlayers"/> within <see cref="VegetationRestorePlayerGuardRadius"/>, surviving roads
    /// within <c>RoadWidth * 0.5f + UndoRoadClearanceMargin</c>, and surviving structures.
    /// </summary>
    public static bool ShouldRestoreVegetation(Vector3 position, ICollection<ZDOID>? ignoredStructureZdos = null)
    {
        var players = PlayerChanges.PiecesNear(ZoneSystem.GetZone(position));
        return ShouldRestoreVegetation(position, players,
            HasSurvivingRoadAt(position),
            HasSurvivingStructureAt(position, VegetationRestorePlayerGuardRadius, ignoredStructureZdos));
    }

    /// <summary>
    /// World-state restore guard for carved or removed rocks at <paramref name="position"/>: checks
    /// <see cref="PlayerChanges.IsPlayers"/> within <see cref="RockRestorePlayerGuardRadius"/>, surviving roads within
    /// <c>RoadWidth * 0.5f + UndoRoadClearanceMargin</c>, and surviving structures.
    /// </summary>
    public static bool ShouldRestoreRock(Vector3 position, ICollection<ZDOID>? ignoredStructureZdos = null)
    {
        var players = PlayerChanges.PiecesNear(ZoneSystem.GetZone(position));
        return ShouldRestoreRock(position, players,
            HasSurvivingRoadAt(position),
            HasSurvivingStructureAt(position, RockRestorePlayerGuardRadius, ignoredStructureZdos));
    }

    private static bool HasSurvivingRoadAt(Vector3 position)
    {
        float roadReach = RoadConstants.RoadWidth * 0.5f + UndoRoadClearanceMargin;
        return RoadSpatialGrid.TryGetRoadWithin(new Vector2(position.x, position.z), roadReach, out _);
    }

    private static bool HasSurvivingStructureAt(Vector3 position, float guardRadius, ICollection<ZDOID>? ignoredStructureZdos)
    {
        Vector2s zone = ZoneSystem.GetZone(position);
        var pos2D = new Vector2(position.x, position.z);
        float guardSq = guardRadius * guardRadius;

        var walks = StructurePlans.WalksNear(zone);
        if (walks.Count > 0 && VegetationClearing.OnWalk(walks, pos2D, null))
            return true;

        var plan = StructurePlans.TryGetCachedPlanFor(zone);
        if (plan != null)
        {
            for (int i = 0; i < plan.Count; i++)
            {
                Vector3 p = plan[i].Position;
                float dx = p.x - position.x, dz = p.z - position.z;
                if (dx * dx + dz * dz <= guardSq) return true;
            }
        }

        if (ZDOMan.instance != null)
        {
            var zdos = new List<ZDO>();
            ZDOMan.instance.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
            for (int i = 0; i < zdos.Count; i++)
            {
                ZDO zdo = zdos[i];
                if (zdo.GetInt(StructurePlans.MarkerHash) != 1) continue;
                if (ignoredStructureZdos != null && ignoredStructureZdos.Contains(zdo.m_uid)) continue;
                Vector3 p = zdo.GetPosition();
                float dx = p.x - position.x, dz = p.z - position.z;
                if (dx * dx + dz * dz <= guardSq) return true;
            }
        }
        return false;
    }

    private static bool RestoreVegetationEntry(ClearedVegetationEntry entry)
    {
        if (entry.WasTurnedLog)
        {
            if (entry.OriginalZdo.IsNone()) return false;
            ZDO? zdo = ZDOMan.instance.GetZDO(entry.OriginalZdo);
            if (zdo == null || PlayerChanges.IsPlayers(zdo)) return false;
            ZNetView? instance = ZNetScene.instance.FindInstance(zdo);
            if (instance != null)
            {
                instance.ClaimOwnership();
                instance.transform.rotation = entry.PreviousRotation;
            }
            else
            {
                zdo.SetOwner(ZDOMan.GetSessionID());
            }
            zdo.SetRotation(entry.PreviousRotation);
            return true;
        }

        GameObject? prefab = ZNetScene.instance.GetPrefab(entry.PrefabHash);
        if (prefab == null) return false;
        return InstantiateRestoredPrefab(prefab, entry.Position, entry.Rotation, entry.Scale);
    }

    private static bool RestoreRockEntry(CarvedRockEntry entry)
    {
        switch (entry.Kind)
        {
            case RockUndoKind.RemovedWhole:
            {
                GameObject? prefab = ZNetScene.instance.GetPrefab(entry.OriginalPrefabHash);
                if (prefab == null) return false;
                return InstantiateRestoredPrefab(prefab, entry.Position, entry.Rotation, entry.Scale, entry.PreviousHealthData);
            }
            case RockUndoKind.SwappedToFractured:
            {
                if (entry.TargetZdo.IsNone()) return false;
                ZDO? fractured = ZDOMan.instance.GetZDO(entry.TargetZdo);
                if (fractured == null || PlayerChanges.IsPlayers(fractured)) return false;
                if (entry.HasPostCarveHealth && !string.Equals(fractured.GetString(ZDOVars.s_health, ""), entry.PostCarveHealthData, StringComparison.Ordinal))
                    return false;
                GameObject? originalPrefab = ZNetScene.instance.GetPrefab(entry.OriginalPrefabHash);
                if (originalPrefab == null) return false;
                StructurePlacement.Destroy(fractured);
                return InstantiateRestoredPrefab(originalPrefab, entry.Position, entry.Rotation, entry.Scale);
            }
            case RockUndoKind.CarvedMineRock5:
            {
                if (entry.TargetZdo.IsNone()) return false;
                ZDO? zdo = ZDOMan.instance.GetZDO(entry.TargetZdo);
                if (zdo == null || PlayerChanges.IsPlayers(zdo)) return false;
                if (entry.HasPostCarveHealth && !string.Equals(zdo.GetString(ZDOVars.s_health, ""), entry.PostCarveHealthData, StringComparison.Ordinal))
                    return false;
                ZNetView? instance = ZNetScene.instance.FindInstance(zdo);
                if (instance != null) instance.ClaimOwnership();
                else zdo.SetOwner(ZDOMan.GetSessionID());
                if (string.IsNullOrEmpty(entry.PreviousHealthData))
                    zdo.RemoveString(ZDOVars.s_health);
                else
                    zdo.Set(ZDOVars.s_health, entry.PreviousHealthData);
                if (instance != null)
                    RefreshLiveMineRock5(instance, entry.PreviousHealthData);
                return true;
            }
            default:
                return false;
        }
    }

    private static bool IsZoneLoaded(Vector2s zone)
    {
        var maps = Heightmap.GetAllHeightmaps();
        if (maps == null) return false;
        for (int i = 0; i < maps.Count; i++)
        {
            Heightmap hm = maps[i];
            if (hm != null && !hm.IsDistantLod && ZoneSystem.GetZone(hm.transform.position) == zone)
                return true;
        }
        return false;
    }

    private static bool IsUnitScale(Vector3 scale)
    {
        const float eps = 1e-4f;
        return FloatBits.Abs(scale.x - 1f) <= eps && FloatBits.Abs(scale.y - 1f) <= eps && FloatBits.Abs(scale.z - 1f) <= eps;
    }

    private static bool InstantiateRestoredPrefab(GameObject prefab, Vector3 position, Quaternion rotation, Vector3 scale,
        string? previousHealthData = null)
    {
        bool ghost = !IsZoneLoaded(ZoneSystem.GetZone(position));
        if (ghost) ZNetView.StartGhostInit();
        GameObject? go = null;
        try
        {
            go = UnityEngine.Object.Instantiate(prefab, position, rotation);
            if (go == null) return false;
            ZNetView? nview = go.GetComponent<ZNetView>();
            ZDO? zdo = nview != null ? nview.GetZDO() : null;
            if (!IsUnitScale(scale))
            {
                go.transform.localScale = scale;
                if (zdo != null) zdo.Set(ZDOVars.s_scaleHash, scale);
            }
            if (!string.IsNullOrEmpty(previousHealthData) && zdo != null)
            {
                zdo.Set(ZDOVars.s_health, previousHealthData!);
                if (!ghost && nview != null) RefreshLiveMineRock5(nview, previousHealthData!);
            }
            return true;
        }
        finally
        {
            if (ghost)
            {
                if (go != null) UnityEngine.Object.Destroy(go);
                ZNetView.FinishGhostInit();
            }
        }
    }

    private static void RefreshLiveMineRock5(ZNetView instance, string previousHealthData)
    {
        MineRock5? mr5 = instance.GetComponent<MineRock5>();
        if (mr5 == null) return;
        bool hasRpc = ZRoutedRpc.instance != null;
        if (string.IsNullOrEmpty(previousHealthData))
        {
            if (mr5.m_hitAreas != null)
            {
                for (int i = 0; i < mr5.m_hitAreas.Count; i++)
                {
                    if (mr5.m_hitAreas[i].m_health != mr5.m_health)
                    {
                        mr5.m_hitAreas[i].m_health = mr5.m_health;
                        if (hasRpc) instance.InvokeRPC(ZNetView.Everybody, "RPC_SetAreaHealth", i, mr5.m_health);
                    }
                }
            }
            mr5.LoadHealth();
            mr5.UpdateMesh();
        }
        else
        {
            mr5.LoadHealth();
            if (hasRpc && mr5.m_hitAreas != null)
            {
                for (int i = 0; i < mr5.m_hitAreas.Count; i++)
                    instance.InvokeRPC(ZNetView.Everybody, "RPC_SetAreaHealth", i, mr5.m_hitAreas[i].m_health);
            }
            mr5.UpdateMesh();
        }
    }

    /// <summary>
    /// Client-side atomic application of a delta chain received from <see cref="RoadNetworkSync"/>: applies added points,
    /// raised points, removed points, start-point updates, and verifies <see cref="RoadSpatialGrid.RoadNetworkVersion"/>
    /// matches <paramref name="expectedVersion"/>. On any mismatch the grid is untouched and false is returned so the client
    /// requests a full snapshot.
    /// </summary>
    internal static bool TryApplyClientDeltaChain(IReadOnlyList<NetworkDeltaCommit> chain, int expectedVersion, out string? error)
    {
        error = null;
        if (chain == null || chain.Count == 0) { error = "empty delta chain"; return false; }
        if (!RoadSpatialGrid.TryApplyDeltaChain(chain, expectedVersion, out error)) return false;
        RoadNetworkGenerator.ApplyClientStartPointDeltas(chain);
        RoadClearAreaManager.ClearCache();
        return true;
    }

    /// <summary>The change from <paramref name="from"/> to <paramref name="to"/> as a peer that holds the first is sent it; null where it is not one addition, or where the
    /// delta does not give that peer the second (roads that meet in a location's yard or structures end to end are joined by a build
    /// alone), or it cannot be made, so it is sent whole. Any thread.</summary>
    internal static byte[]? TopologyDelta(RoadTopology from, RoadTopology to)
    {
        if (from.Hash == to.Hash) return null;
        try
        {
            NetworkDeltaCommit commit;
            lock (s_gate)
            {
                if (!TryGetDeltaChain(from.NetworkVersion, to.NetworkVersion, out List<NetworkDeltaCommit> chain) || chain.Count != 1 || chain[0].Kind == CommitKind.Revert) return null;
                // Its points copied: an island's are dropped once every peer has them. The rest of a commit stays as it was made.
                commit = new NetworkDeltaCommit
                {
                    AddedCellPoints = new List<CellPointEntry>(chain[0].AddedCellPoints), RaisedPoints = chain[0].RaisedPoints,
                    AddedCrossingEnds = chain[0].AddedCrossingEnds, AddedStairRunEnds = chain[0].AddedStairRunEnds,
                };
            }
            var links = new List<RoadTopology.SourceLink>();
            foreach (var (a, b) in commit.AddedCrossingEnds) links.Add((a, b));
            foreach (var (a, b) in commit.AddedStairRunEnds) links.Add((a, b));
            byte[] sent = BuildTopologyDelta(from.Hash, to, commit, links).Serialize();
            return RoadTopology.GeometryDelta.Deserialize(sent) is { } read && from.TryApplyGeometryDelta(read) != null ? sent : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"The change of the road topology could not be made, so it is sent whole: {e}");
            return null;
        }
    }

    /// <summary>Builds a <see cref="RoadTopology.GeometryDelta"/> from a commit and the resulting server topology.</summary>
    internal static RoadTopology.GeometryDelta BuildTopologyDelta(long parentHash, RoadTopology nextTopology,
        NetworkDeltaCommit commit, IReadOnlyList<RoadTopology.SourceLink> addedLinks)
    {
        var addedPoints = new List<RoadTopology.SourcePoint>();
        var seenAdded = new HashSet<(int x, int z, int h, int w, bool walked)>();
        foreach (CellPointEntry e in commit.AddedCellPoints)
        {
            if (e.Point.cutOnly) continue;
            var key = (Mathf.RoundToInt(e.Point.p.x * 100f), Mathf.RoundToInt(e.Point.p.y * 100f),
                Mathf.RoundToInt(e.Point.h * 100f), Mathf.RoundToInt(e.Point.w * 100f), e.Point.IsRoad);
            if (seenAdded.Add(key))
                addedPoints.Add(new RoadTopology.SourcePoint(e.Point.p, e.Point.h, e.Point.w, e.Point.IsRoad));
        }

        var raisedPoints = new List<RoadTopology.RaisedPointDelta>();
        var seenRaised = new HashSet<(int x, int z, int oldH, int newH, int w, bool walked)>();
        foreach (RaisedPointEntry r in commit.RaisedPoints)
        {
            var key = (Mathf.RoundToInt(r.Position.x * 100f), Mathf.RoundToInt(r.Position.y * 100f),
                Mathf.RoundToInt(r.OldHeight * 100f), Mathf.RoundToInt(r.NewHeight * 100f),
                Mathf.RoundToInt(r.Width * 100f), r.Walked);
            if (seenRaised.Add(key))
                raisedPoints.Add(new RoadTopology.RaisedPointDelta(r.Position, r.OldHeight, r.NewHeight, r.Width, r.Walked));
        }

        return new RoadTopology.GeometryDelta
        {
            ParentHash = parentHash,
            ExpectedHash = nextTopology.Hash,
            NewNetworkVersion = nextTopology.NetworkVersion,
            AddedPoints = addedPoints,
            RaisedPoints = raisedPoints,
            AddedLinks = new List<RoadTopology.SourceLink>(addedLinks),
            ReplaceAccesses = true,
            Accesses = nextTopology.ExportAccessDeltas(),
        };
    }

    // ---- Wire delta codec (RoadNetworkSync DeltaKind) ----

    internal static void WriteWireDelta(BinaryWriter w, NetworkDeltaCommit c)
    {
        w.Write(WireDeltaFormat);
        w.Write(c.CommitId);
        w.Write(c.ParentVersion);
        w.Write(c.PostVersion);
        w.Write(c.AdditionIndex);
        w.Write((byte)c.Kind);
        w.Write(c.With != null);
        if (c.With != null)
        {
            w.Write(c.With.Count);
            foreach (var zone in c.With) { w.Write((int)zone.Key.x); w.Write((int)zone.Key.y); WriteGoes(w, zone.Value); }
        }
        w.Write(c.InLocations.Count);
        foreach (Vector2 p in c.InLocations) { w.Write(p.x); w.Write(p.y); }
        w.Write(c.AddedLength);
        WriteCellPoints(w, c.AddedCellPoints);
        WriteRaisedPoints(w, c.RaisedPoints);
        WriteCellPoints(w, c.RemovedCellPoints);
        WriteStartPoints(w, c.AddedStartPoints);
        WriteStartPoints(w, c.RemovedStartPoints);
        WriteZones(w, c.ReachedZones);
    }

    internal static NetworkDeltaCommit ReadWireDelta(BinaryReader r)
    {
        int format = r.ReadInt32();
        if (format != WireDeltaFormat) throw new InvalidDataException($"Unknown wire delta format {format}.");
        int commitId = r.ReadInt32();
        int parentVersion = r.ReadInt32();
        int postVersion = r.ReadInt32();
        int additionIndex = r.ReadInt32();
        CommitKind kind = (CommitKind)r.ReadByte();
        if (!Enum.IsDefined(typeof(CommitKind), kind)) throw new InvalidDataException($"Invalid commit kind {(byte)kind}.");
        var with = r.ReadBoolean() ? new Dictionary<Vector2s, RoadTerrainModifier.Goes>() : null;
        if (with != null)
        {
            int zones = r.ReadInt32();
            RoadSpatialGrid.CheckCount(r, zones, sizeof(int) * 4, "zones with what goes with a road torn up");
            for (int i = 0; i < zones; i++) with[new Vector2s((short)r.ReadInt32(), (short)r.ReadInt32())] = ReadGoes(r);
        }
        var inLocations = new List<Vector2>();
        int inside = r.ReadInt32();
        RoadSpatialGrid.CheckCount(r, inside, sizeof(float) * 2, "points inside a location");
        for (int i = 0; i < inside; i++) inLocations.Add(new Vector2(r.ReadSingle(), r.ReadSingle()));
        float addedLength = r.ReadSingle();
        if (!ManualRoadDraft.IsFinite(addedLength)) throw new InvalidDataException("Non-finite commit length.");
        var added = ReadCellPoints(r, received: true);
        var raised = ReadRaisedPoints(r);
        var removed = ReadCellPoints(r, received: true);
        var addedStarts = ReadStartPoints(r);
        var removedStarts = ReadStartPoints(r);
        var reached = ReadZones(r);
        return new NetworkDeltaCommit
        {
            CommitId = commitId,
            ParentVersion = parentVersion,
            PostVersion = postVersion,
            AdditionIndex = additionIndex,
            Kind = kind,
            With = with,
            InLocations = inLocations,
            AddedLength = addedLength,
            AddedCellPoints = added,
            RaisedPoints = raised,
            RemovedCellPoints = removed,
            AddedStartPoints = addedStarts,
            RemovedStartPoints = removedStarts,
            ReachedZones = reached,
        };
    }

    // ---- Additive ZDO persistence codec (ProceduralRoads_CommitLog) ----

    /// <summary>Serializes the persisted manual &amp; revert commit history (capped at <see cref="MaxPersistedCommits"/>).</summary>
    public static byte[] Serialize()
    {
        List<(NetworkDeltaCommit Commit, List<ClearedVegetationEntry> Vegetation, List<CarvedRockEntry> Rocks)> persisted;
        List<Vector2s> opened;
        int nextId;
        lock (s_gate)
        {
            nextId = s_nextCommitId;
            opened = new List<Vector2s>(s_opened);
            var filtered = new List<NetworkDeltaCommit>();
            for (int i = 0; i < s_commits.Count; i++)
                if (s_commits[i].Kind == CommitKind.ManualRoad || s_commits[i].Kind == CommitKind.Revert)
                    filtered.Add(s_commits[i]);
            KeepNeeded(filtered, MaxPersistedCommits);
            persisted = new List<(NetworkDeltaCommit, List<ClearedVegetationEntry>, List<CarvedRockEntry>)>(filtered.Count);
            for (int i = 0; i < filtered.Count; i++)
            {
                NetworkDeltaCommit c = filtered[i];
                persisted.Add((c, new List<ClearedVegetationEntry>(c.ClearedVegetation), new List<CarvedRockEntry>(c.CarvedRocks)));
            }
        }
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(PersistFormat);
            w.Write(nextId);
            w.Write(persisted.Count);
            foreach (var (c, vegSnapshot, rockSnapshot) in persisted)
            {
                w.Write(c.CommitId);
                w.Write(c.ParentVersion);
                w.Write(c.PostVersion);
                w.Write(c.AdditionIndex);
                w.Write((byte)c.Kind);
                w.Write(c.Label ?? "");
                w.Write(PlayerRoadLedger.KeptCreator(c.CreatorId, ""));
                w.Write(c.TimestampUnix);
                w.Write(c.RevertedCommitId);
                w.Write(c.IsReverted);
                w.Write(c.AddedLength);
                WriteCellPoints(w, c.AddedCellPoints);
                WriteRaisedPoints(w, c.RaisedPoints);
                WriteCellPoints(w, c.RemovedCellPoints);
                WriteStartPoints(w, c.AddedStartPoints);
                WriteStartPoints(w, c.RemovedStartPoints);
                w.Write(c.AddedCrossingEnds.Count);
                foreach (var (from, to) in c.AddedCrossingEnds) { w.Write(from.x); w.Write(from.y); w.Write(to.x); w.Write(to.y); }
                w.Write(c.AddedStairRunEnds.Count);
                foreach (var (from, to) in c.AddedStairRunEnds) { w.Write(from.x); w.Write(from.y); w.Write(to.x); w.Write(to.y); }
                w.Write(c.BuiltPieces.Count);
                foreach (StructurePieceRef p in c.BuiltPieces)
                {
                    w.Write(p.Prefab); w.Write(p.Position.x); w.Write(p.Position.y); w.Write(p.Position.z); w.Write(p.AppendKey);
                }
                WriteZones(w, c.ReachedZones);
                w.Write(c.AddedPitches.Count);
                foreach (RoadPitches.Pitch p in c.AddedPitches)
                {
                    w.Write(p.Length); w.Write(p.Steepest); w.Write(p.Points.Count);
                    foreach (Vector2 pt in p.Points) { w.Write(pt.x); w.Write(pt.y); }
                }
                w.Write(c.AddedLandedLocations.Count);
                for (int j = 0; j < c.AddedLandedLocations.Count; j++) { w.Write(c.AddedLandedLocations[j].x); w.Write(c.AddedLandedLocations[j].y); }
                w.Write(c.AddedWalkOns.Count);
                for (int j = 0; j < c.AddedWalkOns.Count; j++)
                {
                    w.Write(c.AddedWalkOns[j].Location.x); w.Write(c.AddedWalkOns[j].Location.y);
                    w.Write(c.AddedWalkOns[j].From.x); w.Write(c.AddedWalkOns[j].From.y);
                }
                WriteClearedVegetation(w, vegSnapshot);
                WriteCarvedRocks(w, rockSnapshot);
            }
            WritePendingTerrainReverts(w, RoadTerrainModifier.ExportPendingTerrainReverts());
            WriteZones(w, opened);
        }
        return ms.ToArray();
    }

    private static string RevertLabel(int commitId) => $"Revert #{commitId}: ";

    /// <summary>A commit log as read (<see cref="Read"/>): the next commit's id, its commits, oldest first, the ground still to
    /// be put back in zones not loaded since their road was torn up, and the explored zones roads opened.</summary>
    private sealed class SavedLog
    {
        internal int NextId = 1;
        internal List<NetworkDeltaCommit> Commits = new();
        internal List<(Vector2s Zone, List<RoadTerrainModifier.TornUp> Roads)> Reverts = new();
        internal HashSet<Vector2s> Opened = new();
    }

    /// <summary>Loads persisted commit log bytes (empty/null resets cleanly; throws for what this build cannot read, with nothing changed).</summary>
    public static void Load(byte[]? data) => Use(data == null || data.Length == 0 ? new SavedLog() : Read(data));

    /// <summary>
    /// The saved log used, or a new history begun where this build cannot read it: the roads, their pieces and their ground stand
    /// without the log, so it stands in the way of nothing. A log that cannot be read is set aside, for a build that reads it, and
    /// one set aside earlier (<paramref name="aside"/>) that this build does read is taken back: the roads it tells of can be torn
    /// up again, before those of the log begun since. Returns what is to be kept aside from now on; null for nothing.
    /// The network is read first (<see cref="StillIn"/>).
    /// </summary>
    internal static byte[]? LoadOrBegin(byte[]? saved, byte[]? aside)
    {
        bool changed = false;
        SavedLog? log = TryRead(saved, out string? unread);
        SavedLog? earlier = aside is { Length: > 0 } ? TryRead(aside, out _) : null;
        byte[]? keep = earlier == null && aside is { Length: > 0 } ? aside : null;
        if (unread != null && (keep == null || FormatOf(saved!) > PersistFormat)) keep = saved;
        if (log != null && !log.Commits.TrueForAll(StillIn))
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("[LOAD] The saved road history is of another road network: a new one is begun.");
            log = new SavedLog();
            changed = true;
        }
        if (earlier != null && !earlier.Commits.TrueForAll(StillIn))
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("[LOAD] The road history kept aside is of another road network: it is dropped.");
            earlier = null;
        }
        if (unread != null && earlier == null)
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[LOAD] This world's road history could not be read ({unread}), so a new one is begun. Every road stands as it is and new ones can be added, " +
                "but roads added before now can no longer be undone. The old history is kept aside, for a version of Procedural Roads that reads it.");
        else if (earlier != null)
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"[LOAD] The road history kept aside is taken back: {earlier.Commits.Count} entries.");
        Use(earlier == null ? log ?? new SavedLog() : log == null ? earlier : Joined(earlier, log));
        // Once in use, which begins clean: the next save writes over what is saved now.
        if (changed || unread != null || earlier != null || (aside?.Length ?? 0) != (keep?.Length ?? 0)) MarkDirty();
        return keep;
    }

    /// <summary>The format a record says it is of; 0 for one too short to say.</summary>
    private static int FormatOf(byte[] data) => data.Length >= sizeof(int) ? BitConverter.ToInt32(data, 0) : 0;

    private static SavedLog? TryRead(byte[]? data, out string? unread)
    {
        unread = null;
        if (data == null || data.Length == 0) return new SavedLog();
        try { return Read(data); }
        catch (Exception e) when (e is not OutOfMemoryException) { unread = e.Message; return null; }
    }

    /// <summary>Whether a commit read is one of the network's: it has the addition the commit made, with its version before it, or, where a
    /// build that knows no undo added a road since one, elsewhere among the network's versions (RoadSpatialGrid.ReadParents).</summary>
    private static bool StillIn(NetworkDeltaCommit commit) => commit.AdditionIndex >= 1 && commit.AdditionIndex <= RoadSpatialGrid.AppendCount
        && (RoadSpatialGrid.VersionBefore(commit.AdditionIndex) == commit.ParentVersion || RoadSpatialGrid.AppendsCarriedBy(commit.ParentVersion) >= 0);

    /// <summary>Two logs of one network as one: <paramref name="later"/>, begun without <paramref name="earlier"/>, numbered on after it.</summary>
    private static SavedLog Joined(SavedLog earlier, SavedLog later)
    {
        int on = earlier.NextId - 1;
        var joined = new SavedLog { NextId = later.NextId + on, Commits = new List<NetworkDeltaCommit>(earlier.Commits) };
        foreach (NetworkDeltaCommit c in later.Commits)
        {
            string was = RevertLabel(c.RevertedCommitId);
            joined.Commits.Add(Numbered(c, c.CommitId + on, c.RevertedCommitId > 0 ? c.RevertedCommitId + on : 0,
                c.Kind == CommitKind.Revert && c.Label.StartsWith(was, StringComparison.Ordinal) ? RevertLabel(c.RevertedCommitId + on) + c.Label.Substring(was.Length) : c.Label));
        }
        var reverts = new Dictionary<Vector2s, List<RoadTerrainModifier.TornUp>>();
        foreach (var log in new[] { earlier, later })
            foreach (var (zone, roads) in log.Reverts)
                if (reverts.TryGetValue(zone, out var there)) there.AddRange(roads);
                else reverts[zone] = new List<RoadTerrainModifier.TornUp>(roads);
        foreach (var kv in reverts) joined.Reverts.Add((kv.Key, kv.Value));
        joined.Opened.UnionWith(earlier.Opened);
        joined.Opened.UnionWith(later.Opened);
        return joined;
    }

    private static void Use(SavedLog log)
    {
        Reset();
        lock (s_gate)
        {
            s_commits.AddRange(log.Commits);
            s_opened.UnionWith(log.Opened);
            s_nextCommitId = log.NextId;
            RefreshHasActiveCommitsLocked();
            s_commitLogDirty = false;
        }
        RoadTerrainModifier.RestorePendingTerrainReverts(log.Reverts);
    }

    private static SavedLog Read(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms, Encoding.UTF8);
        int format = r.ReadInt32();
        if (format != PersistFormat)
            throw new InvalidDataException($"Unknown commit log format {format} (expected {PersistFormat}).");
        int nextId = r.ReadInt32();
        if (nextId < 1) throw new InvalidDataException($"Invalid commit log next id {nextId}.");
        int count = r.ReadInt32();
        if (count < 0 || count > MaxPersistedCommits) throw new InvalidDataException($"Commit log count {count} out of range.");
        RoadSpatialGrid.CheckCount(r, count, sizeof(int) * 5 + sizeof(byte) + sizeof(long) + sizeof(bool) + sizeof(float), "commit log entries");

        var loaded = new List<NetworkDeltaCommit>(count);
        int maxId = 0;
        for (int i = 0; i < count; i++)
        {
            int id = r.ReadInt32();
            int parentVersion = r.ReadInt32();
            int postVersion = r.ReadInt32();
            int additionIndex = r.ReadInt32();
            CommitKind kind = (CommitKind)r.ReadByte();
            if (id < 1 || additionIndex < 0 || !Enum.IsDefined(typeof(CommitKind), kind))
                throw new InvalidDataException($"Invalid commit header for commit {id}.");
            string label = r.ReadString();
            if (label.Length > 1000) throw new InvalidDataException("Commit label too long.");
            string creatorId = r.ReadString();
            if (creatorId.Length > PlayerRoadLedger.MaxCreatorLength) throw new InvalidDataException("Commit creator id too long.");
            long ts = r.ReadInt64();
            int revertedId = r.ReadInt32();
            bool isReverted = r.ReadBoolean();
            float addedLength = r.ReadSingle();
            if (!ManualRoadDraft.IsFinite(addedLength)) throw new InvalidDataException("Non-finite commit length.");
            var added = ReadCellPoints(r, received: false);
            var raised = ReadRaisedPoints(r);
            var removed = ReadCellPoints(r, received: false);
            var addedStarts = ReadStartPoints(r);
            var removedStarts = ReadStartPoints(r);

            int crossingCount = r.ReadInt32();
            RoadSpatialGrid.CheckCount(r, crossingCount, sizeof(float) * 4, "crossing ends");
            var crossings = new List<(Vector2, Vector2)>(crossingCount);
            for (int j = 0; j < crossingCount; j++)
            {
                var a = new Vector2(r.ReadSingle(), r.ReadSingle());
                var b = new Vector2(r.ReadSingle(), r.ReadSingle());
                if (!RoadConstants.InWorld(a) || !RoadConstants.InWorld(b)) throw new InvalidDataException("Crossing end outside world.");
                crossings.Add((a, b));
            }

            int stairCount = r.ReadInt32();
            RoadSpatialGrid.CheckCount(r, stairCount, sizeof(float) * 4, "stair run ends");
            var stairs = new List<(Vector2, Vector2)>(stairCount);
            for (int j = 0; j < stairCount; j++)
            {
                var a = new Vector2(r.ReadSingle(), r.ReadSingle());
                var b = new Vector2(r.ReadSingle(), r.ReadSingle());
                if (!RoadConstants.InWorld(a) || !RoadConstants.InWorld(b)) throw new InvalidDataException("Stair end outside world.");
                stairs.Add((a, b));
            }

            int pieceCount = r.ReadInt32();
            RoadSpatialGrid.CheckCount(r, pieceCount, sizeof(float) * 3 + 2, "structure pieces");
            var pieces = new List<StructurePieceRef>(pieceCount);
            for (int j = 0; j < pieceCount; j++)
            {
                string prefab = r.ReadString();
                var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                string appendKey = r.ReadString();
                if (prefab.Length > RoadNetworkPersistence.MaxSavedPrefabName || !RoadConstants.InWorld(new Vector2(pos.x, pos.z)) || !ManualRoadDraft.IsFinite(pos.y))
                    throw new InvalidDataException("Invalid commit structure piece.");
                pieces.Add(new StructurePieceRef(prefab, pos, appendKey));
            }

            var zones = ReadZones(r);

            int pitchCount = r.ReadInt32();
            RoadSpatialGrid.CheckCount(r, pitchCount, sizeof(float) * 2 + sizeof(int), "commit pitches");
            var pitches = new List<RoadPitches.Pitch>(pitchCount);
            for (int j = 0; j < pitchCount; j++)
            {
                float len = r.ReadSingle(), steep = r.ReadSingle();
                int ptCount = r.ReadInt32();
                if (!ManualRoadDraft.IsFinite(len) || !ManualRoadDraft.IsFinite(steep) || ptCount < 1)
                    throw new InvalidDataException("Invalid commit pitch.");
                RoadSpatialGrid.CheckCount(r, ptCount, sizeof(float) * 2, "pitch points");
                var pts = new List<Vector2>(ptCount);
                for (int k = 0; k < ptCount; k++) pts.Add(new Vector2(r.ReadSingle(), r.ReadSingle()));
                pitches.Add(new RoadPitches.Pitch(pts, len, steep));
            }

            int landedCount = r.ReadInt32();
            RoadSpatialGrid.CheckCount(r, landedCount, sizeof(float) * 2, "landed locations");
            var landedLocations = new List<Vector2>(landedCount);
            for (int j = 0; j < landedCount; j++)
            {
                var pt = new Vector2(r.ReadSingle(), r.ReadSingle());
                if (!RoadConstants.InWorld(pt)) throw new InvalidDataException("Landed location outside world.");
                landedLocations.Add(pt);
            }

            int walkOnCount = r.ReadInt32();
            RoadSpatialGrid.CheckCount(r, walkOnCount, sizeof(float) * 4, "walk-on corridors");
            var walkOns = new List<(Vector2 Location, Vector2 From)>(walkOnCount);
            for (int j = 0; j < walkOnCount; j++)
            {
                var loc = new Vector2(r.ReadSingle(), r.ReadSingle());
                var from = new Vector2(r.ReadSingle(), r.ReadSingle());
                if (!RoadConstants.InWorld(loc) || !RoadConstants.InWorld(from)) throw new InvalidDataException("Walk-on corridor outside world.");
                walkOns.Add((loc, from));
            }

            var clearedVegetation = ReadClearedVegetation(r);
            var carvedRocks = ReadCarvedRocks(r);

            if (id > maxId) maxId = id;
            loaded.Add(new NetworkDeltaCommit
            {
                CommitId = id, ParentVersion = parentVersion, PostVersion = postVersion, AdditionIndex = additionIndex,
                Kind = kind, Label = label, CreatorId = creatorId, TimestampUnix = ts, RevertedCommitId = revertedId, IsReverted = isReverted,
                AddedLength = addedLength, AddedCellPoints = added, RaisedPoints = raised, RemovedCellPoints = removed,
                AddedStartPoints = addedStarts, RemovedStartPoints = removedStarts, AddedCrossingEnds = crossings,
                AddedStairRunEnds = stairs, BuiltPieces = pieces, ReachedZones = zones, AddedPitches = pitches,
                AddedLandedLocations = landedLocations, AddedWalkOns = walkOns,
                ClearedVegetation = clearedVegetation, CarvedRocks = carvedRocks,
            });
        }
        var pendingReverts = ReadPendingTerrainReverts(r);
        var opened = ReadZones(r);
        if (ms.Position != ms.Length) throw new InvalidDataException("Trailing bytes in commit log record.");

        return new SavedLog { NextId = Math.Max(nextId, maxId + 1), Commits = loaded, Reverts = pendingReverts, Opened = opened };
    }

    /// <summary>The ground still to be put back where roads were torn up, for a client sent the network whole.</summary>
    internal static byte[] SerializeTornUp(List<(Vector2s Zone, List<RoadTerrainModifier.TornUp> Roads)> entries)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8)) WritePendingTerrainReverts(w, entries);
        return ms.ToArray();
    }

    internal static List<(Vector2s Zone, List<RoadTerrainModifier.TornUp> Roads)> ReadTornUp(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms, Encoding.UTF8);
        var entries = ReadPendingTerrainReverts(r);
        if (ms.Position != ms.Length) throw new InvalidDataException("Trailing bytes in the ground owed to roads torn up.");
        return entries;
    }

    private static void WriteGoes(BinaryWriter w, RoadTerrainModifier.Goes goes)
    {
        w.Write(goes.Worked.Count);
        foreach (var at in goes.Worked)
        {
            w.Write((ushort)at.Key);
            w.Write((byte)WrittenGround.Flags(at.Value));
            WrittenGround.WriteVertex(w, at.Value);
        }
        w.Write(goes.Pieces.Count);
        foreach (Vector3 p in goes.Pieces) { w.Write(p.x); w.Write(p.y); w.Write(p.z); }
    }

    private static RoadTerrainModifier.Goes ReadGoes(BinaryReader r)
    {
        var goes = new RoadTerrainModifier.Goes();
        int worked = r.ReadInt32();
        RoadSpatialGrid.CheckCount(r, worked, sizeof(ushort) + 1, "vertices players worked");
        for (int i = 0; i < worked; i++) { int vertex = r.ReadUInt16(); goes.Worked[vertex] = WrittenGround.ReadVertex(r, r.ReadByte()); }
        int pieces = r.ReadInt32();
        RoadSpatialGrid.CheckCount(r, pieces, sizeof(float) * 3, "players' pieces");
        for (int i = 0; i < pieces; i++) goes.Pieces.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        return goes;
    }

    private static void WritePendingTerrainReverts(BinaryWriter w, List<(Vector2s Zone, List<RoadTerrainModifier.TornUp> Roads)> entries)
    {
        w.Write(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var (zone, roads) = entries[i];
            w.Write((int)zone.x);
            w.Write((int)zone.y);
            w.Write(roads.Count);
            foreach (RoadTerrainModifier.TornUp road in roads)
            {
                w.Write(road.Addition);
                w.Write(road.With != null);
                if (road.With != null) WriteGoes(w, road.With);
                w.Write(road.Points.Count);
                foreach (RoadSpatialGrid.RoadPoint rp in road.Points)
                {
                    w.Write(rp.p.x); w.Write(rp.p.y); w.Write(rp.w); w.Write(rp.h); w.Write(rp.cutOnly); w.Write(rp.intoLocation);
                }
            }
        }
    }

    private static List<(Vector2s Zone, List<RoadTerrainModifier.TornUp> Roads)> ReadPendingTerrainReverts(BinaryReader r)
    {
        int zoneCount = r.ReadInt32();
        if (zoneCount < 0 || zoneCount > RoadNetworkPersistence.MaxSavedZones)
            throw new InvalidDataException($"Pending terrain revert zone count {zoneCount} out of range.");
        RoadSpatialGrid.CheckCount(r, zoneCount, sizeof(int) * 3, "pending terrain revert zones");
        var result = new List<(Vector2s, List<RoadTerrainModifier.TornUp>)>(zoneCount);
        for (int i = 0; i < zoneCount; i++)
        {
            int zx = r.ReadInt32(), zy = r.ReadInt32();
            if (Math.Abs((long)zx) > 500 || Math.Abs((long)zy) > 500)
                throw new InvalidDataException("Pending terrain revert zone out of range.");
            int roadCount = r.ReadInt32();
            RoadSpatialGrid.CheckCount(r, roadCount, sizeof(int) * 2 + 1, "roads torn up in a zone");
            var roads = new List<RoadTerrainModifier.TornUp>(roadCount);
            for (int k = 0; k < roadCount; k++)
            {
                int addition = r.ReadInt32();
                RoadTerrainModifier.Goes? with = r.ReadBoolean() ? ReadGoes(r) : null;
                if (addition < 1) throw new InvalidDataException($"Invalid road torn up {addition}.");
                int ptCount = r.ReadInt32();
                RoadSpatialGrid.CheckCount(r, ptCount, sizeof(float) * 4 + 2, "pending terrain revert points");
                var pts = new List<RoadSpatialGrid.RoadPoint>(ptCount);
                for (int j = 0; j < ptCount; j++)
                {
                    float px = r.ReadSingle(), py = r.ReadSingle(), width = r.ReadSingle(), h = r.ReadSingle();
                    if (!ManualRoadDraft.IsFinite(px) || !ManualRoadDraft.IsFinite(py) || !ManualRoadDraft.IsFinite(width) || width <= 0f
                        || !ManualRoadDraft.IsFinite(h) || !RoadConstants.InWorld(new Vector2(px, py)))
                        throw new InvalidDataException("Invalid pending terrain revert point.");
                    pts.Add(new RoadSpatialGrid.RoadPoint(new Vector2(px, py), width, h, cutOnly: r.ReadBoolean(), intoLocation: r.ReadBoolean()));
                }
                roads.Add(new RoadTerrainModifier.TornUp(addition, pts, with));
            }
            result.Add((new Vector2s((short)zx, (short)zy), roads));
        }
        return result;
    }

    private static void WriteClearedVegetation(BinaryWriter w, List<ClearedVegetationEntry> entries)
    {
        w.Write(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            ClearedVegetationEntry e = entries[i];
            w.Write(e.PrefabHash);
            w.Write(e.Position.x); w.Write(e.Position.y); w.Write(e.Position.z);
            w.Write(e.Rotation.x); w.Write(e.Rotation.y); w.Write(e.Rotation.z); w.Write(e.Rotation.w);
            w.Write(e.Scale.x); w.Write(e.Scale.y); w.Write(e.Scale.z);
            w.Write(e.WasTurnedLog);
            w.Write(e.PreviousRotation.x); w.Write(e.PreviousRotation.y); w.Write(e.PreviousRotation.z); w.Write(e.PreviousRotation.w);
            w.Write(e.OriginalZdoUserId);
            w.Write(e.OriginalZdoId);
        }
    }

    private static List<ClearedVegetationEntry> ReadClearedVegetation(BinaryReader r)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > MaxUndoVegetationPerCommit)
            throw new InvalidDataException($"Cleared vegetation count {count} out of range.");
        RoadSpatialGrid.CheckCount(r, count, sizeof(int) + sizeof(float) * 14 + sizeof(bool) + sizeof(long) + sizeof(uint),
            "cleared vegetation entries");
        var list = new List<ClearedVegetationEntry>(count);
        for (int i = 0; i < count; i++)
        {
            int prefabHash = r.ReadInt32();
            var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var scale = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            bool wasTurned = r.ReadBoolean();
            var prevRot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            long userId = r.ReadInt64();
            uint id = r.ReadUInt32();
            if (!RoadConstants.InWorld(new Vector2(pos.x, pos.z)) || !ManualRoadDraft.IsFinite(pos.y)
                || !IsFiniteQuaternion(rot) || !IsFiniteQuaternion(prevRot) || !IsValidScale(scale))
                throw new InvalidDataException("Invalid cleared vegetation entry in commit log.");
            list.Add(new ClearedVegetationEntry(prefabHash, pos, rot, scale, wasTurned, prevRot, userId, id));
        }
        return list;
    }

    private static void WriteCarvedRocks(BinaryWriter w, List<CarvedRockEntry> entries)
    {
        w.Write(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            CarvedRockEntry e = entries[i];
            w.Write((byte)e.Kind);
            w.Write(e.OriginalPrefabHash);
            w.Write(e.Position.x); w.Write(e.Position.y); w.Write(e.Position.z);
            w.Write(e.Rotation.x); w.Write(e.Rotation.y); w.Write(e.Rotation.z); w.Write(e.Rotation.w);
            w.Write(e.Scale.x); w.Write(e.Scale.y); w.Write(e.Scale.z);
            w.Write(e.TargetZdoUserId);
            w.Write(e.TargetZdoId);
            w.Write(e.PreviousHealthData ?? "");
            w.Write(e.HasPostCarveHealth);
            w.Write(e.PostCarveHealthData ?? "");
        }
    }

    private static List<CarvedRockEntry> ReadCarvedRocks(BinaryReader r)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > MaxUndoRocksPerCommit)
            throw new InvalidDataException($"Carved rock count {count} out of range.");
        RoadSpatialGrid.CheckCount(r, count, sizeof(byte) + sizeof(int) + sizeof(float) * 10 + sizeof(long) + sizeof(uint) + sizeof(bool) + 2,
            "carved rock entries");
        var list = new List<CarvedRockEntry>(count);
        for (int i = 0; i < count; i++)
        {
            RockUndoKind kind = (RockUndoKind)r.ReadByte();
            int prefabHash = r.ReadInt32();
            var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var scale = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            long userId = r.ReadInt64();
            uint id = r.ReadUInt32();
            string prevHealth = r.ReadString();
            bool hasPostHealth = r.ReadBoolean();
            string postHealth = r.ReadString();
            if (!Enum.IsDefined(typeof(RockUndoKind), kind)
                || !RoadConstants.InWorld(new Vector2(pos.x, pos.z)) || !ManualRoadDraft.IsFinite(pos.y)
                || !IsFiniteQuaternion(rot) || !IsValidScale(scale)
                || prevHealth.Length > MaxHealthDataLength || postHealth.Length > MaxHealthDataLength)
                throw new InvalidDataException("Invalid carved rock entry in commit log.");
            list.Add(new CarvedRockEntry(kind, prefabHash, pos, rot, scale, userId, id, prevHealth, hasPostHealth, postHealth));
        }
        return list;
    }

    private static bool IsFiniteQuaternion(Quaternion q) =>
        ManualRoadDraft.IsFinite(q.x) && ManualRoadDraft.IsFinite(q.y)
        && ManualRoadDraft.IsFinite(q.z) && ManualRoadDraft.IsFinite(q.w);

    private static bool IsValidScale(Vector3 s) =>
        ManualRoadDraft.IsFinite(s.x) && ManualRoadDraft.IsFinite(s.y) && ManualRoadDraft.IsFinite(s.z)
        && s.x > 0f && s.y > 0f && s.z > 0f;

    // ---- Shared binary helpers ----

    private static void WriteZones(BinaryWriter w, IReadOnlyCollection<Vector2s> zones)
    {
        w.Write(zones.Count);
        foreach (Vector2s z in zones) { w.Write((int)z.x); w.Write((int)z.y); }
    }

    private static HashSet<Vector2s> ReadZones(BinaryReader r)
    {
        int count = r.ReadInt32();
        RoadSpatialGrid.CheckCount(r, count, sizeof(int) * 2, "reached zones");
        var zones = new HashSet<Vector2s>();
        for (int i = 0; i < count; i++)
        {
            int zx = r.ReadInt32(), zy = r.ReadInt32();
            if (Math.Abs((long)zx) > 500 || Math.Abs((long)zy) > 500) throw new InvalidDataException("Zone out of range.");
            zones.Add(new Vector2s((short)zx, (short)zy));
        }
        return zones;
    }

    private static void WriteCellPoints(BinaryWriter w, List<CellPointEntry> entries)
    {
        w.Write(entries.Count);
        foreach (CellPointEntry e in entries)
        {
            w.Write(e.Cell.x); w.Write(e.Cell.y);
            RoadSpatialGrid.RoadPoint rp = e.Point;
            w.Write(rp.p.x); w.Write(rp.p.y); w.Write(rp.w); w.Write(rp.h);
            w.Write(rp.paintOnly); w.Write(rp.cutOnly); w.Write(rp.intoLocation); w.Write(rp.unpainted); w.Write(rp.mound);
            if (rp.intoLocation) { w.Write(rp.savedLocation.x); w.Write(rp.savedLocation.y); }
            w.Write(rp.addition);
        }
    }

    private static List<CellPointEntry> ReadCellPoints(BinaryReader r, bool received)
    {
        int count = r.ReadInt32();
        RoadSpatialGrid.CheckCount(r, count, sizeof(int) * 3 + sizeof(float) * 4 + sizeof(bool) * 5, "cell point entries");
        var list = new List<CellPointEntry>(count);
        for (int i = 0; i < count; i++)
        {
            int cx = r.ReadInt32(), cy = r.ReadInt32();
            float px = r.ReadSingle(), py = r.ReadSingle(), w = r.ReadSingle(), h = r.ReadSingle();
            bool paintOnly = r.ReadBoolean(), cutOnly = r.ReadBoolean(), intoLocation = r.ReadBoolean(), unpainted = r.ReadBoolean(), mound = r.ReadBoolean();
            Vector2? location = null;
            Vector2 savedLocation = default;
            if (intoLocation)
            {
                float sx = r.ReadSingle(), sy = r.ReadSingle();
                savedLocation = new Vector2(sx, sy);
                Vector2 bound = RoadSpatialGrid.RoadPoint.NoLocation;
                if (!received && !(float.IsNaN(sx) && float.IsNaN(sy)))
                    bound = LocationPrefabLevelling.LocationOf(savedLocation, out _) ? savedLocation : RoadSpatialGrid.RoadPoint.NoLocation;
                location = bound;
            }
            int addition = r.ReadInt32();
            if (!ManualRoadDraft.IsFinite(px) || !ManualRoadDraft.IsFinite(py) || !ManualRoadDraft.IsFinite(w) || w <= 0 ||
                !ManualRoadDraft.IsFinite(h) || addition < 0 || !RoadConstants.InWorld(new Vector2(px, py)))
                throw new InvalidDataException("Invalid road point in commit delta.");
            var rp = new RoadSpatialGrid.RoadPoint(new Vector2(px, py), w, h, paintOnly, addition, cutOnly, intoLocation, unpainted, location, mound)
            { savedLocation = savedLocation };
            list.Add(new CellPointEntry(new Vector2i(cx, cy), rp));
        }
        return list;
    }

    private static void WriteRaisedPoints(BinaryWriter w, List<RaisedPointEntry> entries)
    {
        w.Write(entries.Count);
        foreach (RaisedPointEntry e in entries)
        {
            w.Write(e.Cell.x); w.Write(e.Cell.y);
            w.Write(e.Position.x); w.Write(e.Position.y);
            w.Write(e.OldHeight); w.Write(e.OldAddition);
            w.Write(e.NewHeight); w.Write(e.NewAddition);
            w.Write(e.Width); w.Write(e.Walked);
        }
    }

    private static List<RaisedPointEntry> ReadRaisedPoints(BinaryReader r)
    {
        int count = r.ReadInt32();
        RoadSpatialGrid.CheckCount(r, count, sizeof(int) * 4 + sizeof(float) * 5 + sizeof(bool), "raised point entries");
        var list = new List<RaisedPointEntry>(count);
        for (int i = 0; i < count; i++)
        {
            var cell = new Vector2i(r.ReadInt32(), r.ReadInt32());
            var pos = new Vector2(r.ReadSingle(), r.ReadSingle());
            float oldH = r.ReadSingle(); int oldAdd = r.ReadInt32();
            float newH = r.ReadSingle(); int newAdd = r.ReadInt32();
            float width = r.ReadSingle(); bool walked = r.ReadBoolean();
            if (!RoadConstants.InWorld(pos) || !ManualRoadDraft.IsFinite(oldH) || !ManualRoadDraft.IsFinite(newH)
                || !ManualRoadDraft.IsFinite(width) || width <= 0f || oldAdd < 0 || newAdd < 0)
                throw new InvalidDataException("Invalid raised point in commit delta.");
            list.Add(new RaisedPointEntry(cell, pos, oldH, oldAdd, newH, newAdd, width, walked));
        }
        return list;
    }

    private static void WriteStartPoints(BinaryWriter w, List<(Vector2 Point, string Label)> entries)
    {
        w.Write(entries.Count);
        foreach (var (pt, label) in entries)
        {
            w.Write(pt.x); w.Write(pt.y); w.Write(label ?? "");
        }
    }

    private static List<(Vector2 Point, string Label)> ReadStartPoints(BinaryReader r)
    {
        int count = r.ReadInt32();
        RoadSpatialGrid.CheckCount(r, count, sizeof(float) * 2 + 1, "start point entries");
        var list = new List<(Vector2, string)>(count);
        for (int i = 0; i < count; i++)
        {
            var pos = new Vector2(r.ReadSingle(), r.ReadSingle());
            string label = r.ReadString();
            if (!RoadConstants.InWorld(pos) || label.Length > 1000) throw new InvalidDataException("Invalid start point in commit delta.");
            list.Add((pos, label));
        }
        return list;
    }

    /// <summary>
    /// Queries manual road commits with optional case-insensitive <paramref name="userFilter"/> (substring match against
    /// <see cref="NetworkDeltaCommit.CreatorId"/>, <see cref="NetworkDeltaCommit.Label"/>, or linked extension record)
    /// and optional spatial filter (<paramref name="nearPoint"/> within <paramref name="nearRadius"/> metres).
    /// Sorts nearest-first when <paramref name="nearPoint"/> is given, otherwise newest-first.
    /// </summary>
    public static List<CommitQueryMatch> QueryCommits(
        string? userFilter = null,
        Vector2? nearPoint = null,
        float nearRadius = DefaultNearRadius,
        bool includeReverted = true)
    {
        var matches = new List<CommitQueryMatch>();
        string? filter = string.IsNullOrWhiteSpace(userFilter) ? null : userFilter!.Trim();
        float radius = nearRadius > 0f ? nearRadius : DefaultNearRadius;
        float radiusSq = radius * radius;

        List<(NetworkDeltaCommit Commit, bool IsReverted)> snapshot;
        lock (s_gate)
        {
            snapshot = new List<(NetworkDeltaCommit, bool)>(s_commits.Count);
            for (int i = s_commits.Count - 1; i >= 0; i--)
                snapshot.Add((s_commits[i], s_commits[i].IsReverted));
        }

        for (int i = 0; i < snapshot.Count; i++)
        {
            var (c, isReverted) = snapshot[i];
            if (c.Kind != CommitKind.ManualRoad) continue;
            if (!includeReverted && isReverted) continue;

            PlayerExtensionRecord? ext = PlayerRoadLedger.TryGetByCommitId(c.CommitId, out PlayerExtensionRecord foundExt) ? foundExt : null;
            string creator = !string.IsNullOrEmpty(c.CreatorId) ? c.CreatorId : (ext?.CreatorId ?? "");

            if (filter != null)
            {
                bool hit = creator.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                    || (c.Label != null && c.Label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    || (ext != null && ext.ExtensionId.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
                if (!hit) continue;
            }

            Vector2 start, end;
            if (ext != null)
            {
                start = new Vector2(ext.StartX, ext.StartZ);
                end = new Vector2(ext.EndX, ext.EndZ);
            }
            else
            {
                start = c.AddedStartPoints.Count > 0
                    ? c.AddedStartPoints[0].Point
                    : (c.AddedCellPoints.Count > 0 ? c.AddedCellPoints[0].Point.p : default);
                end = c.AddedCellPoints.Count > 0 ? c.AddedCellPoints[c.AddedCellPoints.Count - 1].Point.p : start;
            }

            float? dist = null;
            if (nearPoint.HasValue)
            {
                Vector2 q = nearPoint.Value;
                float bestSq = Math.Min((start - q).sqrMagnitude, (end - q).sqrMagnitude);
                for (int k = 0; k < c.AddedCellPoints.Count; k++)
                {
                    float dSq = (c.AddedCellPoints[k].Point.p - q).sqrMagnitude;
                    if (dSq < bestSq) bestSq = dSq;
                }
                if (bestSq > radiusSq) continue;
                dist = Mathf.Sqrt(bestSq);
            }

            matches.Add(new CommitQueryMatch(c, ext, start, end, dist));
        }

        if (nearPoint.HasValue)
        {
            matches.Sort((a, b) =>
            {
                int cmp = (a.DistanceMeters ?? float.MaxValue).CompareTo(b.DistanceMeters ?? float.MaxValue);
                return cmp != 0 ? cmp : b.Commit.CommitId.CompareTo(a.Commit.CommitId);
            });
        }
        else
        {
            matches.Sort((a, b) => b.Commit.CommitId.CompareTo(a.Commit.CommitId));
        }
        return matches;
    }

    /// <summary>The standing manual roads of the one creator <paramref name="creatorFilter"/> names (<see cref="TryRevertByCreator"/>), the newest first.</summary>
    internal static bool TryFindByCreator(string creatorFilter, out List<NetworkDeltaCommit> targets, out string message)
    {
        targets = new List<NetworkDeltaCommit>();
        message = "";
        if (string.IsNullOrWhiteSpace(creatorFilter))
        {
            message = "Specify a user/creator ID to revert (road_undo user <creatorId>).";
            return false;
        }
        string needle = creatorFilter.Trim();
        var commits = GetCommits();
        var exact = new List<NetworkDeltaCommit>();
        var partial = new List<NetworkDeltaCommit>();
        var partialCreators = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = commits.Count - 1; i >= 0; i--)
        {
            NetworkDeltaCommit c = commits[i];
            if (c.Kind != CommitKind.ManualRoad || c.IsReverted) continue;
            string creator = !string.IsNullOrEmpty(c.CreatorId)
                ? c.CreatorId
                : (PlayerRoadLedger.TryGetByCommitId(c.CommitId, out PlayerExtensionRecord ext) ? ext.CreatorId : "");
            if (string.IsNullOrEmpty(creator)) continue;
            if (string.Equals(creator, needle, StringComparison.OrdinalIgnoreCase))
                exact.Add(c);
            else if (creator.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                partial.Add(c);
                partialCreators.Add(creator);
            }
        }

        if (exact.Count > 0)
        {
            targets = exact;
        }
        else if (partial.Count > 0)
        {
            if (partialCreators.Count > 1)
            {
                message = $"Ambiguous user filter '{needle}' matches multiple creators: {string.Join(", ", partialCreators)}. Use a more specific ID.";
                return false;
            }
            targets = partial;
        }
        else
        {
            message = $"No active manual road commits found for user '{needle}'.";
            return false;
        }

        // Ensure strict LIFO order (newest CommitId first).
        targets.Sort((a, b) => b.CommitId.CompareTo(a.CommitId));
        return true;
    }

    /// <summary>
    /// Reverts all non-reverted manual road commits by <paramref name="creatorFilter"/> in LIFO order (newest first).
    /// Matches exact case-insensitive <see cref="NetworkDeltaCommit.CreatorId"/> first, falling back to an unambiguous
    /// case-insensitive substring match. Stops cleanly and reports if a newer commit by another player depends on one.
    /// Returns true when at least one commit reverts.
    /// </summary>
    public static bool TryRevertByCreator(
        string creatorFilter,
        RoadRules rules,
        out List<RevertResult> reverted,
        out string message)
    {
        reverted = new List<RevertResult>();
        if (!TryFindByCreator(creatorFilter, out List<NetworkDeltaCommit> targets, out message)) return false;
        string needle = creatorFilter.Trim();

        string? stoppedError = null;
        int stoppedId = 0;
        for (int i = 0; i < targets.Count; i++)
        {
            if (TryRevertCommit(targets[i].CommitId, rules, out RevertResult step, out string err))
            {
                reverted.Add(step);
            }
            else
            {
                stoppedId = targets[i].CommitId;
                stoppedError = LaterRoadOn(stoppedId) is { } later ? $"{err} It is {later.Label}: road_undo {later.CommitId}." : err;
                break;
            }
        }

        if (reverted.Count == 0)
        {
            message = stoppedError ?? $"No active manual road commits could be reverted for user '{needle}'.";
            return false;
        }

        int totalPoints = 0, totalZdos = 0, totalVeg = 0, totalRocks = 0;
        var unfinished = new List<string>();
        var ids = new List<string>(reverted.Count);
        for (int i = 0; i < reverted.Count; i++)
        {
            totalPoints += reverted[i].RemovedPoints;
            totalZdos += reverted[i].DestroyedZdos;
            totalVeg += reverted[i].RestoredVegetation;
            totalRocks += reverted[i].RestoredRocks;
            if (reverted[i].Unfinished.Length > 0) unfinished.Add($"#{reverted[i].TargetCommitId}: {reverted[i].Unfinished}");
            ids.Add("#" + reverted[i].TargetCommitId.ToString(CultureInfo.InvariantCulture));
        }

        string doneSummary = string.Format(CultureInfo.InvariantCulture,
            reverted[0].Owed
                ? "Reverted {0} commit(s) for '{1}' ({2}): {3} point record(s) removed. Over the next moments {4} procedural piece(s) go, and up to {5} plant(s) and {6} rock(s) come back."
                : "Reverted {0} commit(s) for '{1}' ({2}): {3} point record(s), {4} procedural piece(s) removed, {5} vegetation restored, {6} rock(s) restored.",
            reverted.Count, needle, string.Join(", ", ids), totalPoints, totalZdos, totalVeg, totalRocks);
        if (unfinished.Count > 0) doneSummary += $" Of these could not be put back (see the log): {string.Join("; ", unfinished)}.";
        message = stoppedError != null
            ? $"{doneSummary} Stopped before #{stoppedId}: {stoppedError}"
            : doneSummary;
        return true;
    }

    /// <summary>Formats a human-readable list of manual commits for <c>road_undo list</c>.</summary>
    public static List<string> FormatCommitList() => FormatCommitList(null, null, DefaultNearRadius);

    /// <summary>Formats a filtered human-readable list of manual commits for <c>road_undo list [user] [near]</c>.</summary>
    public static List<string> FormatCommitList(string? userFilter, Vector2? nearPoint, float nearRadius = DefaultNearRadius)
    {
        List<CommitQueryMatch> matches = QueryCommits(userFilter, nearPoint, nearRadius, includeReverted: true);
        var lines = new List<string>();
        if (matches.Count == 0)
        {
            lines.Add(string.IsNullOrWhiteSpace(userFilter) && !nearPoint.HasValue
                ? "No manual road commits recorded."
                : "No matching manual road commits found.");
            return lines;
        }

        string order = nearPoint.HasValue ? "nearest first" : "newest first";
        lines.Add($"Manual road commits ({matches.Count}, {order}):");
        for (int i = 0; i < matches.Count; i++)
        {
            CommitQueryMatch m = matches[i];
            NetworkDeltaCommit c = m.Commit;
            string label;
            if (m.Extension != null && !string.IsNullOrEmpty(c.Label)
                && !string.Equals(c.Label, m.Extension.ExtensionId, StringComparison.Ordinal))
                label = $"{c.Label}/{m.Extension.ExtensionId}";
            else if (!string.IsNullOrEmpty(c.Label))
                label = c.Label;
            else if (m.Extension != null)
                label = m.Extension.ExtensionId;
            else
                label = $"commit-{c.CommitId}";

            string creator = !string.IsNullOrEmpty(c.CreatorId)
                ? c.CreatorId
                : (m.Extension != null && !string.IsNullOrEmpty(m.Extension.CreatorId) ? m.Extension.CreatorId : "host");
            int bridges = m.Extension?.BridgeCount ?? c.AddedCrossingEnds.Count;
            int stairs = m.Extension?.StairCount ?? c.AddedStairRunEnds.Count;

            string line = string.Format(CultureInfo.InvariantCulture,
                "  #{0} | {1} | by {2} | {3:F0} m ({4}b {5}s) | ({6:F0},{7:F0})->({8:F0},{9:F0})",
                c.CommitId, label, creator, c.AddedLength, bridges, stairs,
                m.Start.x, m.Start.y, m.End.x, m.End.y);
            if (m.DistanceMeters.HasValue)
                line += string.Format(CultureInfo.InvariantCulture, " | {0:F0} m away", m.DistanceMeters.Value);
            if (c.IsReverted || (m.Extension?.Reverted == true))
                line += " | [REVERTED]";
            lines.Add(line);
        }
        return lines;
    }
}
