using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>How a player road extension attaches to the existing island road network.</summary>
public enum PlayerRoadMode : byte
{
    /// <summary>First mark snaps within <see cref="PlayerRoadPolicy.AnchorSnapRadius"/> of an existing road and spurs outward.</summary>
    OutwardFromRoad = 0,
    /// <summary>Player starts at destination/base (with optional guide marks) and connects back to the nearest existing road on the island.</summary>
    AutoConnectToRoad = 1,
}

/// <summary>Snapshot of the survey stakes and (when built from one) Road Yard state captured on road commit so undoing the road restores them.</summary>
public sealed record PlayerRoadUndoSnapshot(
    IReadOnlyList<Vector2> GuideMarks,
    bool HasYard,
    float YardX,
    float YardZ,
    float YardYaw,
    long YardCreatorUid,
    string YardCartMaterials,
    byte[] YardReqBytes,
    byte[] YardDotsBytes);

/// <summary>Audit and quota record of a committed player-built road extension.</summary>
public sealed record PlayerExtensionRecord(
    string ExtensionId,
    string CreatorId,
    string IslandKey,
    float StartX,
    float StartZ,
    float EndX,
    float EndZ,
    float LengthMeters,
    int BridgeCount,
    int StairCount,
    long CreatedUnixUtc,
    int CommitId = 0,
    bool Reverted = false,
    string PaidMaterials = "",
    PlayerRoadUndoSnapshot? UndoSnapshot = null);

/// <summary>Who placed Road Supplies, where they stand, and the server's authoritative verified route bytes (<see cref="RouteBytes"/>):
/// never read from untrusted yard ZDO fields during build or validation.</summary>
public sealed record PlayerRoadYardRecord(string Token, string CreatorId, long CreatorUid, float X, float Z, byte[]? RouteBytes = null);

/// <summary>
/// Authoritative ledger of committed player road extensions: tracks per-player meters, per-island meters,
/// per-player build cooldowns, and additive binary save/load alongside the world's road metadata ZDO.
/// Zero impact on existing save records when empty or when player extensions are disabled.
/// The one owner of player extension quota &amp; audit persistence (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadLedger
{
    public const int PersistenceFormatVersion = 5;
    internal const int MaxUndoReqBytes = 65_536;
    internal const int MaxUndoDotsBytes = 262_144;
    /// <summary>The longest player id kept: whoever reads a record refuses a longer one with all the rest.</summary>
    internal const int MaxCreatorLength = 256;
    private const int MaxPersistedRecords = 100_000;

    private static readonly object s_gate = new();
    private static readonly List<PlayerExtensionRecord> s_records = new();
    private static readonly Dictionary<string, PlayerExtensionRecord> s_byId = new(StringComparer.Ordinal);
    /// <summary>The Construction Yards that stand, by <see cref="PlayerRoadYardRecord.Token"/>.</summary>
    private static readonly Dictionary<string, PlayerRoadYardRecord> s_yards = new(StringComparer.Ordinal);
    private static int s_nextOrdinal = 1;
    private static int s_revision;

    /// <summary>Monotonically increasing revision incremented whenever the ledger changes or loads.</summary>
    public static int Revision { get { lock (s_gate) return s_revision; } }

    /// <summary>Number of committed player extensions recorded in this world.</summary>
    public static int Count { get { lock (s_gate) return s_records.Count; } }

    /// <summary>Clears all recorded player extensions (world unload / full network reset).</summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            s_records.Clear();
            s_byId.Clear();
            s_yards.Clear();
            s_nextOrdinal = 1;
            s_revision++;
        }
    }

    /// <summary>Previews the next extension ID without mutating the ledger (labels commits ahead of recording).</summary>
    internal static string PeekNextExtensionId()
    {
        lock (s_gate)
        {
            int next = s_nextOrdinal;
            string id;
            do
            {
                id = string.Format(CultureInfo.InvariantCulture, "ext-{0}", next++);
            } while (s_byId.ContainsKey(id));
            return id;
        }
    }

    /// <summary>A player id as it is kept: nobody's name for none, and none over <see cref="MaxCreatorLength"/>.</summary>
    internal static string KeptCreator(string? creatorId, string none = "unknown")
    {
        string id = string.IsNullOrWhiteSpace(creatorId) ? none : creatorId!.Trim();
        return id.Length <= MaxCreatorLength ? id : id.Substring(0, MaxCreatorLength);
    }

    /// <summary>Whether there is anything to save.</summary>
    internal static bool HoldsAnything { get { lock (s_gate) return s_records.Count + s_yards.Count > 0; } }

    /// <summary>Records a yard a player placed together with its verified route bytes; returns the token stamped on <see cref="RoadSupplies.TokenHash"/>.</summary>
    internal static string AddYard(string creatorId, long creatorUid, Vector3 at, byte[]? routeBytes = null)
    {
        string token = Guid.NewGuid().ToString("N");
        byte[] copy = routeBytes is { Length: > 0 } ? (byte[])routeBytes.Clone() : Array.Empty<byte>();
        lock (s_gate) s_yards[token] = new PlayerRoadYardRecord(token, KeptCreator(creatorId), creatorUid, at.x, at.z, copy);
        return token;
    }

    internal static bool PositionMatches(PlayerRoadYardRecord yard, Vector3 at) =>
        Mathf.Abs(yard.X - at.x) < 1f && Mathf.Abs(yard.Z - at.z) < 1f;

    /// <summary>Who placed the yard that carries <paramref name="token"/> and stands at <paramref name="at"/>; null where the server knows none there.</summary>
    internal static PlayerRoadYardRecord? YardOf(string token, Vector3 at)
    {
        lock (s_gate)
            return s_yards.TryGetValue(token, out PlayerRoadYardRecord? yard) && PositionMatches(yard, at) ? yard : null;
    }

    /// <summary>Updates the server-authoritative verified route bytes on the standing yard matching both <paramref name="token"/> and <paramref name="at"/>.</summary>
    internal static bool UpdateYardRoute(string token, Vector3 at, byte[] routeBytes)
    {
        byte[] copy = routeBytes is { Length: > 0 } ? (byte[])routeBytes.Clone() : Array.Empty<byte>();
        lock (s_gate)
        {
            if (!s_yards.TryGetValue(token, out PlayerRoadYardRecord? yard) || !PositionMatches(yard, at))
                return false;
            s_yards[token] = yard with { RouteBytes = copy };
            return true;
        }
    }

    /// <summary>The yard a player has standing, one at most.</summary>
    internal static PlayerRoadYardRecord? YardOfPlayer(string creatorId, long creatorUid)
    {
        lock (s_gate)
            foreach (PlayerRoadYardRecord yard in s_yards.Values)
                if (creatorUid != 0L && yard.CreatorUid == creatorUid || string.Equals(yard.CreatorId, KeptCreator(creatorId), StringComparison.Ordinal)) return yard;
        return null;
    }

    /// <summary>Forgets a yard record only when BOTH <paramref name="token"/> and <paramref name="at"/> match.</summary>
    internal static bool ForgetYard(string token, Vector3 at)
    {
        lock (s_gate)
        {
            if (!s_yards.TryGetValue(token, out PlayerRoadYardRecord? yard) || !PositionMatches(yard, at))
                return false;
            return s_yards.Remove(token);
        }
    }

    internal static void ForgetYard(string token) { lock (s_gate) s_yards.Remove(token); }

    internal static List<PlayerRoadYardRecord> Yards() { lock (s_gate) return s_yards.Values.ToList(); }

    /// <summary>Records a newly committed player road extension and returns its assigned record.</summary>
    public static PlayerExtensionRecord RecordCommit(
        string creatorId,
        string islandKey,
        Vector2 start,
        Vector2 end,
        float lengthMeters,
        int bridgeCount,
        int stairCount,
        long createdUnixUtc,
        int commitId = 0,
        string paidMaterials = "",
        PlayerRoadUndoSnapshot? undoSnapshot = null)
    {
        string safeCreator = KeptCreator(creatorId);
        string safeIsland = string.IsNullOrWhiteSpace(islandKey) ? "island:0" : islandKey.Trim();
        string safePaid = string.IsNullOrWhiteSpace(paidMaterials) ? string.Empty : paidMaterials.Trim();
        PlayerRoadUndoSnapshot? safeUndo = SanitizeUndoSnapshot(undoSnapshot);
        lock (s_gate)
        {
            string id;
            do
            {
                id = string.Format(CultureInfo.InvariantCulture, "ext-{0}", s_nextOrdinal++);
            } while (s_byId.ContainsKey(id));

            var rec = new PlayerExtensionRecord(
                id,
                safeCreator,
                safeIsland,
                start.x,
                start.y,
                end.x,
                end.y,
                Mathf.Max(0f, lengthMeters),
                Math.Max(0, bridgeCount),
                Math.Max(0, stairCount),
                createdUnixUtc,
                Math.Max(0, commitId),
                Reverted: false,
                PaidMaterials: safePaid,
                UndoSnapshot: safeUndo);
            s_records.Add(rec);
            s_byId[rec.ExtensionId] = rec;
            s_revision++;
            return rec;
        }
    }

    private static PlayerRoadUndoSnapshot? SanitizeUndoSnapshot(PlayerRoadUndoSnapshot? snap)
    {
        if (snap == null || !snap.HasYard) return snap;
        byte[] reqBytes = snap.YardReqBytes is { Length: > 0 and <= MaxUndoReqBytes } ? snap.YardReqBytes : Array.Empty<byte>();
        byte[] dotsBytes = snap.YardDotsBytes is { Length: > 0 and <= MaxUndoDotsBytes } ? snap.YardDotsBytes : Array.Empty<byte>();
        if (ReferenceEquals(reqBytes, snap.YardReqBytes) && ReferenceEquals(dotsBytes, snap.YardDotsBytes))
            return snap;
        return snap with { YardReqBytes = reqBytes, YardDotsBytes = dotsBytes };
    }

    /// <summary>Marks any player extension record linked to <paramref name="commitId"/> as reverted.</summary>
    public static bool MarkReverted(int commitId)
    {
        if (commitId <= 0) return false;
        lock (s_gate)
        {
            bool changed = false;
            for (int i = 0; i < s_records.Count; i++)
            {
                if (s_records[i].CommitId == commitId && !s_records[i].Reverted)
                {
                    PlayerExtensionRecord cur = s_records[i];
                    var updated = new PlayerExtensionRecord(
                        cur.ExtensionId,
                        cur.CreatorId,
                        cur.IslandKey,
                        cur.StartX,
                        cur.StartZ,
                        cur.EndX,
                        cur.EndZ,
                        cur.LengthMeters,
                        cur.BridgeCount,
                        cur.StairCount,
                        cur.CreatedUnixUtc,
                        cur.CommitId,
                        Reverted: true,
                        PaidMaterials: cur.PaidMaterials);
                    s_records[i] = updated;
                    s_byId[updated.ExtensionId] = updated;
                    changed = true;
                }
            }
            if (changed) s_revision++;
            return changed;
        }
    }

    /// <summary>
    /// Evaluates whether <paramref name="creatorId"/> may self-undo their single most recently built road
    /// within <paramref name="windowSeconds"/> (<c>-1</c> = disabled, <c>0</c> = unlimited time, <c>&gt; 0</c> = grace window in seconds).
    /// Enforces single-latest-only semantics so players cannot chain-undo older history.
    /// </summary>
    public static bool TryGetEligibleSelfUndo(
        string creatorId,
        long nowUnixUtc,
        int windowSeconds,
        out PlayerExtensionRecord record,
        out string refusal)
    {
        record = null!;
        refusal = string.Empty;
        if (windowSeconds < 0)
        {
            refusal = "Player road undo is disabled on this server.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(creatorId))
        {
            refusal = "No recent road is eligible to undo.";
            return false;
        }
        string safeCreator = creatorId.Trim();
        lock (s_gate)
        {
            for (int i = s_records.Count - 1; i >= 0; i--)
            {
                PlayerExtensionRecord latest = s_records[i];
                if (!string.Equals(latest.CreatorId, safeCreator, StringComparison.Ordinal))
                    continue;
                if (latest.Reverted)
                {
                    refusal = "No recent road is eligible to undo.";
                    return false;
                }
                if (latest.CommitId <= 0)
                {
                    refusal = "Your last road cannot be undone.";
                    return false;
                }
                if (windowSeconds > 0 && (nowUnixUtc - latest.CreatedUnixUtc) > windowSeconds)
                {
                    refusal = "Undo window expired for your last road.";
                    return false;
                }
                record = latest;
                return true;
            }
        }
        refusal = "No recent road is eligible to undo.";
        return false;
    }

    /// <summary>Returns the creation Unix timestamp of <paramref name="creatorId"/>'s latest eligible self-undoable road, or 0 if none.</summary>
    public static long LatestEligibleSelfUndoUnixUtc(string creatorId, long nowUnixUtc, int windowSeconds) =>
        TryGetEligibleSelfUndo(creatorId, nowUnixUtc, windowSeconds, out PlayerExtensionRecord rec, out _) ? rec.CreatedUnixUtc : 0L;

    /// <summary>Looks up a player extension record by its linked <see cref="NetworkDeltaCommit.CommitId"/>.</summary>
    public static bool TryGetByCommitId(int commitId, out PlayerExtensionRecord record)
    {
        if (commitId <= 0)
        {
            record = null!;
            return false;
        }
        lock (s_gate)
        {
            for (int i = s_records.Count - 1; i >= 0; i--)
            {
                if (s_records[i].CommitId == commitId)
                {
                    record = s_records[i];
                    return true;
                }
            }
            record = null!;
            return false;
        }
    }

    public static string[] GetAllIds()
    {
        lock (s_gate)
        {
            var ids = new string[s_records.Count];
            for (int i = 0; i < s_records.Count; i++) ids[i] = s_records[i].ExtensionId;
            return ids;
        }
    }

    public static bool TryGet(string extensionId, out PlayerExtensionRecord record)
    {
        if (string.IsNullOrWhiteSpace(extensionId))
        {
            record = null!;
            return false;
        }
        lock (s_gate) return s_byId.TryGetValue(extensionId, out record!);
    }

    /// <summary>Returns a deterministic island key for quota accounting.</summary>
    public static string IslandKeyOf(Island? island)
    {
        if (island == null) return "island:none";
        return string.Format(CultureInfo.InvariantCulture, "island:{0}:{1:F0},{2:F0}",
            island.Id, Mathf.Round(island.Center.x / 16f) * 16f, Mathf.Round(island.Center.y / 16f) * 16f);
    }

    /// <summary>Additive binary serialization of all player extension records (empty byte[] if none).</summary>
    public static byte[] Serialize()
    {
        lock (s_gate)
        {
            if (!HoldsAnything) return Array.Empty<byte>();
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(PersistenceFormatVersion);
            w.Write(s_nextOrdinal);
            w.Write(s_records.Count);
            for (int i = 0; i < s_records.Count; i++)
            {
                PlayerExtensionRecord r = s_records[i];
                w.Write(r.ExtensionId);
                w.Write(r.CreatorId);
                w.Write(r.IslandKey);
                w.Write(r.StartX);
                w.Write(r.StartZ);
                w.Write(r.EndX);
                w.Write(r.EndZ);
                w.Write(r.LengthMeters);
                w.Write(r.BridgeCount);
                w.Write(r.StairCount);
                w.Write(r.CreatedUnixUtc);
                w.Write(r.CommitId);
                w.Write(r.Reverted);
                w.Write(r.PaidMaterials ?? string.Empty);
                PlayerRoadUndoSnapshot? snap = !r.Reverted ? r.UndoSnapshot : null;
                w.Write(snap != null);
                if (snap != null)
                {
                    int markCount = Math.Min(snap.GuideMarks?.Count ?? 0, PlayerRoadCommitRequest.MaxGuideMarksPayload);
                    w.Write(markCount);
                    for (int m = 0; m < markCount; m++)
                    {
                        w.Write(snap.GuideMarks![m].x);
                        w.Write(snap.GuideMarks[m].y);
                    }
                    w.Write(snap.HasYard);
                    if (snap.HasYard)
                    {
                        w.Write(snap.YardX);
                        w.Write(snap.YardZ);
                        w.Write(snap.YardYaw);
                        w.Write(snap.YardCreatorUid);
                        w.Write(snap.YardCartMaterials ?? string.Empty);
                        byte[] reqBytes = snap.YardReqBytes is { Length: > 0 and <= MaxUndoReqBytes } ? snap.YardReqBytes : Array.Empty<byte>();
                        w.Write(reqBytes.Length);
                        w.Write(reqBytes);
                        byte[] dotsBytes = snap.YardDotsBytes is { Length: > 0 and <= MaxUndoDotsBytes } ? snap.YardDotsBytes : Array.Empty<byte>();
                        w.Write(dotsBytes.Length);
                        w.Write(dotsBytes);
                    }
                }
            }
            w.Write(s_yards.Count);
            foreach (PlayerRoadYardRecord yard in s_yards.Values)
            {
                w.Write(yard.Token);
                w.Write(yard.CreatorId);
                w.Write(yard.CreatorUid);
                w.Write(yard.X);
                w.Write(yard.Z);
                byte[] routeBytes = yard.RouteBytes ?? Array.Empty<byte>();
                w.Write(routeBytes.Length);
                if (routeBytes.Length > 0) w.Write(routeBytes);
            }
            return ms.ToArray();
        }
    }

    /// <summary>Deserializes additive player extension records; null or empty clears the ledger cleanly.</summary>
    public static void Load(byte[]? data)
    {
        if (data == null || data.Length == 0)
        {
            Reset();
            return;
        }
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        int format = r.ReadInt32();
        if (format != PersistenceFormatVersion)
            throw new InvalidDataException($"Unknown player road extensions record format {format}");
        int nextOrdinal = r.ReadInt32();
        int count = r.ReadInt32();
        if (count < 0 || count > MaxPersistedRecords)
            throw new InvalidDataException($"Invalid player road extensions count {count}");
        var loaded = new List<PlayerExtensionRecord>(count);
        for (int i = 0; i < count; i++)
        {
            string extId = r.ReadString();
            string creator = r.ReadString();
            string island = r.ReadString();
            float sx = r.ReadSingle();
            float sz = r.ReadSingle();
            float ex = r.ReadSingle();
            float ez = r.ReadSingle();
            float len = r.ReadSingle();
            int bridges = r.ReadInt32();
            int stairs = r.ReadInt32();
            long created = r.ReadInt64();
            int commitId = r.ReadInt32();
            bool reverted = r.ReadBoolean();
            string paidMaterials = r.ReadString();
            PlayerRoadUndoSnapshot? undoSnap = null;
            if (r.ReadBoolean())
            {
                int markCount = r.ReadInt32();
                if (markCount < 0 || markCount > PlayerRoadCommitRequest.MaxGuideMarksPayload)
                    throw new InvalidDataException($"Invalid undo guide mark count {markCount}");
                var marks = new List<Vector2>(markCount);
                for (int m = 0; m < markCount; m++)
                    marks.Add(new Vector2(r.ReadSingle(), r.ReadSingle()));
                bool hasYard = r.ReadBoolean();
                float yardX = 0f, yardZ = 0f, yardYaw = 0f;
                long yardCreatorUid = 0L;
                string yardCartMaterials = string.Empty;
                byte[] yardReqBytes = Array.Empty<byte>();
                byte[] yardDotsBytes = Array.Empty<byte>();
                if (hasYard)
                {
                    yardX = r.ReadSingle();
                    yardZ = r.ReadSingle();
                    yardYaw = r.ReadSingle();
                    yardCreatorUid = r.ReadInt64();
                    yardCartMaterials = r.ReadString();
                    int reqLen = r.ReadInt32();
                    if (reqLen < 0 || reqLen > MaxUndoReqBytes)
                        throw new InvalidDataException($"Invalid undo yard request bytes length {reqLen}");
                    yardReqBytes = reqLen > 0 ? r.ReadBytes(reqLen) : Array.Empty<byte>();
                    if (yardReqBytes.Length != reqLen)
                        throw new InvalidDataException("Truncated undo yard request bytes");
                    int dotsLen = r.ReadInt32();
                    if (dotsLen < 0 || dotsLen > MaxUndoDotsBytes)
                        throw new InvalidDataException($"Invalid undo yard dots bytes length {dotsLen}");
                    yardDotsBytes = dotsLen > 0 ? r.ReadBytes(dotsLen) : Array.Empty<byte>();
                    if (yardDotsBytes.Length != dotsLen)
                        throw new InvalidDataException("Truncated undo yard dots bytes");
                }
                undoSnap = new PlayerRoadUndoSnapshot(marks, hasYard, yardX, yardZ, yardYaw, yardCreatorUid, yardCartMaterials, yardReqBytes, yardDotsBytes);
            }
            if (string.IsNullOrWhiteSpace(extId) || float.IsNaN(len) || float.IsInfinity(len) || len < 0f || bridges < 0 || stairs < 0 || commitId < 0)
                throw new InvalidDataException($"Corrupt player road extension record at index {i}");
            loaded.Add(new PlayerExtensionRecord(extId, creator, island, sx, sz, ex, ez, len, bridges, stairs, created, commitId, reverted, paidMaterials, undoSnap));
        }
        int yardCount = r.ReadInt32();
        if (yardCount < 0 || yardCount > MaxPersistedRecords) throw new InvalidDataException($"Invalid Road Yard count {yardCount}");
        var yards = new List<PlayerRoadYardRecord>(yardCount);
        for (int i = 0; i < yardCount; i++)
        {
            string yToken = r.ReadString();
            string yCreator = r.ReadString();
            long yUid = r.ReadInt64();
            float yX = r.ReadSingle();
            float yZ = r.ReadSingle();
            int routeLen = r.ReadInt32();
            if (routeLen < 0 || routeLen > MaxUndoReqBytes)
                throw new InvalidDataException($"Invalid yard route bytes length {routeLen}");
            byte[] yRoute = routeLen > 0 ? r.ReadBytes(routeLen) : Array.Empty<byte>();
            if (yRoute.Length != routeLen)
                throw new InvalidDataException("Truncated yard route bytes");
            yards.Add(new PlayerRoadYardRecord(yToken, yCreator, yUid, yX, yZ, yRoute));
        }
        if (ms.Position != ms.Length)
            throw new InvalidDataException("Trailing bytes in player road extensions record");

        lock (s_gate)
        {
            s_records.Clear();
            s_byId.Clear();
            s_yards.Clear();
            foreach (PlayerRoadYardRecord yard in yards) s_yards[yard.Token] = yard;
            foreach (var rec in loaded)
            {
                s_records.Add(rec);
                s_byId[rec.ExtensionId] = rec;
            }
            s_nextOrdinal = Math.Max(1, Math.Max(nextOrdinal, loaded.Count + 1));
            s_revision++;
        }
    }
}

/// <summary>
/// Pure-logic policy evaluator enforcing the strict no-isolated-roads invariant, staged-island exclusion,
/// length/chain-depth/guide-mark/bridge/stair caps, and per-player/per-island quotas &amp; cooldowns.
/// The one owner of player road extension admission rules (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadPolicy
{
    /// <summary>Maximum distance (metres) from an existing road to snap the anchor in OutwardFromRoad mode.</summary>
    public const float AnchorSnapRadius = 8f;

    /// <summary>Wider proximity radius used when judging whether an empty plan ended close to an already-connected road.</summary>
    internal const float NearRoadRetryRadius = AnchorSnapRadius + 6f;

    /// <summary>Single owner of the road-network proximity check used by player road planning and verification.</summary>
    internal static bool HasRoadWithin(Vector2 p, float reach) =>
        RoadSpatialGrid.TryGetRoadHeightWithin(p, reach, out _);

    /// <summary>True when <paramref name="p"/> lies within <see cref="AnchorSnapRadius"/> of the existing road network.</summary>
    internal static bool IsOnRoad(Vector2 p) => HasRoadWithin(p, AnchorSnapRadius);

    /// <summary>Extra clearance buffer (metres) added outside foreign PrivateArea ward radii.</summary>
    public const float ForeignWardBuffer = 8f;

    /// <summary>How far from the middle line of the road built what is left in its yard is dropped, or further: past its edge.</summary>
    public const float LeftoversFromRoad = RoadConstants.RoadWidth * 0.5f + 2f;

    /// <summary>Where what is left in a yard at <paramref name="yard"/> is dropped as its road along <paramref name="line"/> is built: there, or straight aside of
    /// the road where the yard stands on it.</summary>
    internal static Vector2 BesideRoad(Vector2 yard, IReadOnlyList<Vector2> line)
    {
        float least = float.PositiveInfinity;
        Vector2 on = yard, along = new(0f, 1f);
        for (int i = 1; i < line.Count; i++)
        {
            Vector2 near = Geometry2D.NearestOnSegment(yard, line[i - 1], line[i]);
            float away = Vector2.Distance(near, yard);
            if (away >= least || line[i] == line[i - 1]) continue;
            (least, on, along) = (away, near, line[i] - line[i - 1]);
        }
        if (least >= LeftoversFromRoad) return yard;
        Vector2 aside = least > 0.05f ? yard - on : new Vector2(along.y, -along.x);
        return on + aside * (LeftoversFromRoad / aside.magnitude);
    }

    /// <summary>
    /// Resolves the road island at <paramref name="pt"/>, falling back to adjacent coastal cells within 24 m
    /// so narrow shorelines and rocky headlands whose nearest 8 m island-grid cell landed in water still resolve
    /// to their island cleanly.
    /// </summary>
    internal static Island? FindIslandNear(RoadRules rules, Vector2 pt)
    {
        Island? exact = ManualRoads.IslandAt(rules, new Vector3(pt.x, 0f, pt.y));
        if (exact != null) return exact;
        float[] radii = { 8f, 16f, 24f };
        for (int r = 0; r < radii.Length; r++)
        {
            float d = radii[r];
            for (int k = 0; k < 8; k++)
            {
                double ang = k * (Math.PI * 0.25);
                Island? hit = ManualRoads.IslandAt(rules, new Vector3(pt.x + (float)Math.Cos(ang) * d, 0f, pt.y + (float)Math.Sin(ang) * d));
                if (hit != null) return hit;
            }
        }
        return null;
    }

    /// <summary><see cref="FindIslandNear"/> without holding a frame: false while the world's islands are still being found beside the game
    /// (ManualRoads.FindIslandsAhead), which it has begun.</summary>
    internal static bool TryFindIslandNear(RoadRules rules, Vector2 pt, out Island? island)
    {
        island = null;
        if (!ManualRoads.IslandsKnown(rules)) { ManualRoads.FindIslandsAhead(rules); return false; }
        island = FindIslandNear(rules, pt);
        return true;
    }

    /// <summary>
    /// True if <paramref name="pt"/> lies in <paramref name="island"/> or within a 2-cell coastal margin of it
    /// (allowing dry coastal docks and narrow peninsulas right along the shoreline).
    /// </summary>
    internal static bool ContainsPointWithCoastMargin(Island? island, Vector2 pt)
    {
        if (island == null) return true;
        if (island.ContainsPoint(pt.x, pt.y)) return true;
        float step = Math.Max(4f, island.CellSize);
        for (int ring = 1; ring <= 2; ring++)
        {
            float d = step * ring;
            for (int k = 0; k < 8; k++)
            {
                double ang = k * (Math.PI * 0.25);
                if (island.ContainsPoint(pt.x + (float)Math.Cos(ang) * d, pt.y + (float)Math.Sin(ang) * d))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Maximum cross-island bridging reach (metres) from an unroaded shore to a road on another island:
    /// <see cref="RoadConstants.MaxBridgeSpan"/> plus a 48 m bank margin.
    /// </summary>
    internal static float CrossIslandBridgeReach() =>
        RoadConstants.MaxBridgeSpan + 48f;

    /// <summary>
    /// True when the world has a road network on <paramref name="island"/> (including its 2-cell coast margin),
    /// or — when <paramref name="island"/> has no roads of its own — another island's road lies within
    /// <see cref="CrossIslandBridgeReach"/> (covering narrow bridgeable straits while still refusing
    /// unroaded islands separated by open ocean). When <paramref name="island"/> is null, falls back to the
    /// extension reach around <paramref name="pt"/>.
    /// </summary>
    internal static bool HasReachableNetworkNear(RoadRules rules, Island? island, Vector2 pt, PlayerRoadSettings settings)
    {
        if (!RoadLifecycleManager.HasNetwork || RoadSpatialGrid.StoredPointRecords == 0)
            return false;
        PlayerRoadSettings s = settings.Sanitized();
        if (island != null)
        {
            if (RoadSpatialGrid.AnyRoadTarget(p => ContainsPointWithCoastMargin(island, p)))
                return true;
            float bridgeReach = CrossIslandBridgeReach();
            float bridgeReachSq = bridgeReach * bridgeReach;
            return RoadSpatialGrid.AnyRoadTarget(p => (p - pt).sqrMagnitude <= bridgeReachSq);
        }
        float reach = (s.MaxExtensionLength > 0f ? s.MaxExtensionLength : 1500f) + 64f;
        float reachSq = reach * reach;
        return RoadSpatialGrid.AnyRoadTarget(p => (p - pt).sqrMagnitude <= reachSq);
    }

    /// <summary>
    /// Validates pre-planning admission: enabled flag, staged island, island has existing road network
    /// (strict no-isolated-roads invariant), guide mark count, and anchor snap for OutwardFromRoad mode.
    /// </summary>
    public static RoadExtensionRefusal? CheckPreconditions(
        PlayerRoadSettings settings,
        PlayerRoadMode mode,
        Vector2 anchorPoint,
        IReadOnlyList<Vector2> guideMarks,
        bool islandHasNetwork,
        bool islandIsStaging,
        Func<Vector2, float, bool> hasRoadWithin)
    {
        if (!settings.Enabled)
            return RoadExtensionMessages.Disabled();

        if (!RoadConstants.InWorld(anchorPoint))
            return RoadExtensionMessages.OutOfWorld();

        if (islandIsStaging)
            return RoadExtensionMessages.IslandStaging(anchorPoint);

        // Strict no-isolated-roads invariant: never seed roads on an island that has no network.
        if (!islandHasNetwork)
            return RoadExtensionMessages.NoNetworkOnIsland(anchorPoint);

        if (guideMarks.Count > settings.MaxGuideMarks)
            return RoadExtensionMessages.TooManyGuideMarks(settings.MaxGuideMarks);

        for (int i = 0; i < guideMarks.Count; i++)
            if (!RoadConstants.InWorld(guideMarks[i]))
                return RoadExtensionMessages.OutOfWorld();

        if (mode == PlayerRoadMode.OutwardFromRoad && !hasRoadWithin(anchorPoint, AnchorSnapRadius))
            return RoadExtensionMessages.TooFarFromRoadAnchor(AnchorSnapRadius, anchorPoint, anchorPoint);

        return null;
    }

    /// <summary>
    /// Validates a planned or verified road route against server policy caps:
    /// non-isolation attachment (at least one end within <see cref="AnchorSnapRadius"/> of existing island road),
    /// <see cref="PlayerRoadSettings.MaxExtensionLength"/>, and bridge span limits.
    /// </summary>
    public static RoadExtensionRefusal? CheckPlannedRoute(
        PlayerRoadSettings settings,
        IReadOnlyList<Vector2> polyline,
        float plannedLengthMeters,
        IReadOnlyList<float> bridgeSpansMeters,
        Func<Vector2, float, bool> hasRoadWithin,
        Vector2 referencePoint)
    {
        if (!settings.Enabled)
            return RoadExtensionMessages.Disabled();

        if (polyline.Count < 2 || plannedLengthMeters <= 0.1f || float.IsNaN(plannedLengthMeters) || float.IsInfinity(plannedLengthMeters))
            return RoadExtensionMessages.InvalidPath();

        // Strict no-isolated-roads invariant: at least one endpoint of the road MUST attach to the existing network.
        Vector2 first = polyline[0];
        Vector2 last = polyline[polyline.Count - 1];
        if (!hasRoadWithin(first, AnchorSnapRadius) && !hasRoadWithin(last, AnchorSnapRadius))
            return RoadExtensionMessages.CannotConnectToNetwork(settings.MaxExtensionLength, referencePoint, last);

        if (settings.MaxExtensionLength > 0f && plannedLengthMeters > settings.MaxExtensionLength)
            return RoadExtensionMessages.ExceedsMaxLength(plannedLengthMeters, settings.MaxExtensionLength, last);

        // Bridge rules (world generator's MaxBridgeSpan cap always applies).
        for (int i = 0; i < bridgeSpansMeters.Count; i++)
        {
            if (bridgeSpansMeters[i] > RoadConstants.MaxBridgeSpan)
                return RoadExtensionMessages.WaterOrBridgeLimit(bridgeSpansMeters[i], RoadConstants.MaxBridgeSpan, referencePoint, last);
        }

        return null;
    }

    /// <summary>How much longer than the road's own limit a sent path may be: it is the road before it is shaped, bends and all.</summary>
    internal const float CoarseLengthShare = 1.35f;

    /// <summary>Hard upper bound (metres) on coarse-path bounding extent even when <see cref="PlayerRoadSettings.MaxExtensionLength"/> is 0 (Free Build), preventing giant main-thread zone scans.</summary>
    public const float MaxBoundedRequestExtentMeters = 2000f;

    /// <summary>Maximum step distance (metres) permitted between consecutive client CoarsePath points, but for a structure's.</summary>
    public const float MaxCoarseStepMeters = 36f;

    /// <summary>
    /// The path a client sends for its road, judged as it stands, in constant time a point: how many points, in the world, how far it
    /// spreads and runs, no step longer than a structure's. Asked by the survey before a road is shown as one to build, and by the server
    /// before it looks at any zone.
    /// </summary>
    internal static RoadExtensionRefusal? CheckCoarsePath(PlayerRoadSettings settings, Vector2 anchor, IReadOnlyList<Vector2>? path)
    {
        if (path == null || path.Count < 2 || path.Count > PlayerRoadCommitRequest.MaxCoarsePathPoints)
            return RoadExtensionMessages.InvalidPath();
        float limit = settings.MaxExtensionLength;
        RoadExtensionRefusal TooLong(float metres, Vector2 at) =>
            limit > 0f ? RoadExtensionMessages.ExceedsMaxLength(metres, limit, at) : RoadExtensionMessages.InvalidPath();
        float maxLength = limit > 0f ? limit * CoarseLengthShare : MaxBoundedRequestExtentMeters * 1.5f;
        float maxExtent = limit > 0f ? Math.Min(RoadConstants.WorldRadius * 2f, limit * 1.5f + 64f) : MaxBoundedRequestExtentMeters;
        float maxStep = Math.Max(MaxCoarseStepMeters, RoadConstants.MaxBridgeSpan + 24f);
        Vector2 low = anchor, high = anchor;
        float length = 0f;
        for (int i = 0; i < path.Count; i++)
        {
            Vector2 p = path[i];
            if (!ManualRoadDraft.IsFinite(p.x) || !ManualRoadDraft.IsFinite(p.y) || !RoadConstants.InWorld(p))
                return RoadExtensionMessages.OutOfWorld();
            low = new Vector2(Mathf.Min(low.x, p.x), Mathf.Min(low.y, p.y));
            high = new Vector2(Mathf.Max(high.x, p.x), Mathf.Max(high.y, p.y));
            float extent = Mathf.Max(high.x - low.x, high.y - low.y);
            if (extent > maxExtent) return TooLong(extent, p);
            if (i == 0) continue;
            float step = Vector2.Distance(path[i - 1], p);
            if (step > maxStep) return RoadExtensionMessages.PathVerificationFailed(anchor, p);
            length += step;
            if (length > maxLength) return TooLong(length, p);
        }
        return null;
    }

    /// <summary>
    /// The server's check that a road is paid for: it is free, Free Build (<c>NoBuildCost</c>) is on, or it is built from a
    /// Construction Yard that holds its price.
    /// </summary>
    public static RoadExtensionRefusal? CheckPaidFor(PlayerRoadCostBreakdown cost, bool isFreeBuild, bool isFundedYard) =>
        isFundedYard || cost.IsFree || isFreeBuild ? null : RoadExtensionMessages.NeedsConstructionYard();
}

/// <summary>
/// Server-side transport-authenticated peer identity bound strictly to an incoming <see cref="ZRpc"/> connection
/// (never trusting spoofable routed-RPC sender parameters or unverified client character ZDOs).
/// </summary>
public readonly record struct PlayerRoadPeerIdentity(
    long PeerUid,
    string PlayerId,
    long CreatorUid,
    string SocketHostName,
    bool IsAdmin)
{
    /// <summary>Single owner of the check that a character ZDO belongs to <paramref name="peerUid"/> (created by or currently owned by that peer).</summary>
    internal static bool IsOwnCharacterZdo(long peerUid, long characterZdoUserId, long characterZdoOwner) =>
        characterZdoUserId == peerUid || characterZdoOwner == peerUid;

    /// <summary>
    /// Validates peer authentication and character ZDO ownership before authorizing any privileged server action
    /// (instant build, ward/own-zone checks, yard ownership, or admin <c>road_undo</c>).
    /// </summary>
    public static bool TryAuthenticate(
        bool isValidatedPeer,
        long peerUid,
        string? socketHostName,
        bool hasCharacterZdo,
        long characterZdoUserId,
        long characterZdoOwner,
        long characterPlayerId,
        bool isServerAdmin,
        out PlayerRoadPeerIdentity identity)
    {
        identity = default;
        if (!isValidatedPeer || peerUid == 0L)
            return false;

        string safeHost = (socketHostName ?? string.Empty).Trim();
        long verifiedCreatorUid = 0L;
        if (hasCharacterZdo && characterPlayerId != 0L && IsOwnCharacterZdo(peerUid, characterZdoUserId, characterZdoOwner))
            verifiedCreatorUid = characterPlayerId;

        string playerId = PlayerRoadLedger.KeptCreator(safeHost, "peer:" + peerUid);
        bool verifiedAdmin = isServerAdmin && !string.IsNullOrEmpty(safeHost);
        identity = new PlayerRoadPeerIdentity(peerUid, playerId, verifiedCreatorUid, safeHost, verifiedAdmin);
        return true;
    }
}

/// <summary>Whether a Construction Yard's chest holds its road's price.</summary>
public static class PlayerRoadYardLedger
{
    /// <summary>True when every positive required item is met by <paramref name="totals"/>.</summary>
    public static bool IsFullyFunded(IDictionary<string, int> required, IDictionary<string, int> totals)
    {
        foreach (var kv in required)
        {
            if (kv.Value <= 0) continue;
            if (!totals.TryGetValue(kv.Key, out int have) || have < kv.Value)
                return false;
        }
        return true;
    }
}
