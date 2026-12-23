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
    string PaidMaterials = "");

/// <summary>
/// Authoritative ledger of committed player road extensions: tracks per-player meters, per-island meters,
/// per-player build cooldowns, and additive binary save/load alongside the world's road metadata ZDO.
/// Zero impact on existing save records when empty or when player extensions are disabled.
/// The one owner of player extension quota &amp; audit persistence (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadLedger
{
    public const int PersistenceFormatVersion = 2;
    private const int MaxPersistedRecords = 100_000;

    private static readonly object s_gate = new();
    private static readonly List<PlayerExtensionRecord> s_records = new();
    private static readonly Dictionary<string, PlayerExtensionRecord> s_byId = new(StringComparer.Ordinal);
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
        string paidMaterials = "")
    {
        string safeCreator = string.IsNullOrWhiteSpace(creatorId) ? "unknown" : creatorId.Trim();
        string safeIsland = string.IsNullOrWhiteSpace(islandKey) ? "island:0" : islandKey.Trim();
        string safePaid = string.IsNullOrWhiteSpace(paidMaterials) ? string.Empty : paidMaterials.Trim();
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
                PaidMaterials: safePaid);
            s_records.Add(rec);
            s_byId[rec.ExtensionId] = rec;
            s_revision++;
            return rec;
        }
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

    /// <summary>Total cumulative active (non-reverted) metres built by <paramref name="playerId"/>.</summary>
    public static float PlayerMetersUsed(string playerId)
    {
        if (string.IsNullOrWhiteSpace(playerId)) return 0f;
        lock (s_gate)
        {
            float sum = 0f;
            for (int i = 0; i < s_records.Count; i++)
                if (!s_records[i].Reverted && string.Equals(s_records[i].CreatorId, playerId, StringComparison.Ordinal))
                    sum += s_records[i].LengthMeters;
            return sum;
        }
    }

    /// <summary>Total cumulative active (non-reverted) metres built by players on <paramref name="islandKey"/>.</summary>
    public static float IslandMetersUsed(string islandKey)
    {
        if (string.IsNullOrWhiteSpace(islandKey)) return 0f;
        lock (s_gate)
        {
            float sum = 0f;
            for (int i = 0; i < s_records.Count; i++)
                if (!s_records[i].Reverted && string.Equals(s_records[i].IslandKey, islandKey, StringComparison.Ordinal))
                    sum += s_records[i].LengthMeters;
            return sum;
        }
    }

    /// <summary>Remaining cooldown seconds for <paramref name="playerId"/> at <paramref name="nowUnixUtc"/>.</summary>
    public static int CooldownRemainingSeconds(string playerId, int cooldownSeconds, long nowUnixUtc)
    {
        if (cooldownSeconds <= 0 || string.IsNullOrWhiteSpace(playerId)) return 0;
        long latest = 0;
        lock (s_gate)
        {
            for (int i = 0; i < s_records.Count; i++)
                if (string.Equals(s_records[i].CreatorId, playerId, StringComparison.Ordinal) && s_records[i].CreatedUnixUtc > latest)
                    latest = s_records[i].CreatedUnixUtc;
        }
        if (latest <= 0) return 0;
        long elapsed = nowUnixUtc - latest;
        if (elapsed < 0) return cooldownSeconds;
        long left = cooldownSeconds - elapsed;
        return left > 0 ? (int)Math.Min(int.MaxValue, left) : 0;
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
            if (s_records.Count == 0) return Array.Empty<byte>();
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
            if (string.IsNullOrWhiteSpace(extId) || float.IsNaN(len) || float.IsInfinity(len) || len < 0f || bridges < 0 || stairs < 0 || commitId < 0)
                throw new InvalidDataException($"Corrupt player road extension record at index {i}");
            loaded.Add(new PlayerExtensionRecord(extId, creator, island, sx, sz, ex, ez, len, bridges, stairs, created, commitId, reverted, paidMaterials));
        }
        if (ms.Position != ms.Length)
            throw new InvalidDataException("Trailing bytes in player road extensions record");

        lock (s_gate)
        {
            s_records.Clear();
            s_byId.Clear();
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

    /// <summary>Extra clearance buffer (metres) added outside foreign PrivateArea ward radii.</summary>
    public const float ForeignWardBuffer = 8f;

    /// <summary>Maximum distance (metres) to pull materials from unlocked/permitted nearby chests or carts.</summary>
    public const float NearbyContainerReach = 15f;

    /// <summary>Maximum horizontal distance (metres) from a planned road (measured from the yard's outer edge) at which a player may place a Construction Yard.</summary>
    public const float MaxYardDistanceFromRoad = 4f;

    /// <summary>Maximum ground slope (rise/run, ~23°) permitted across a Construction Yard footprint so yards sit on buildable terrain.</summary>
    public const float MaxYardSlope = 0.42f;

    /// <summary>
    /// Samples ground height at <paramref name="center"/> and 8 perimeter points at <paramref name="yardRadius"/>
    /// (via <see cref="RoadNetworkGenerator.GroundBeforeRoads"/>) and returns true when the steepest slope across the
    /// yard footprint is within <see cref="MaxYardSlope"/>.
    /// </summary>
    public static bool IsYardGroundSlopeAcceptable(Vector2 center, float yardRadius, WorldGenerator? world, out float maxSlope)
    {
        maxSlope = 0f;
        if (world == null) return true;
        float r = Mathf.Max(1.5f, yardRadius);
        float hCenter = RoadNetworkGenerator.GroundBeforeRoads(center.x, center.y, world);
        float[] ring = new float[8];
        for (int i = 0; i < 8; i++)
        {
            double ang = i * (Math.PI * 0.25);
            float sx = center.x + (float)Math.Cos(ang) * r;
            float sz = center.y + (float)Math.Sin(ang) * r;
            float h = RoadNetworkGenerator.GroundBeforeRoads(sx, sz, world);
            ring[i] = h;
            float radialSlope = Mathf.Abs(h - hCenter) / r;
            if (radialSlope > maxSlope) maxSlope = radialSlope;
        }
        for (int i = 0; i < 4; i++)
        {
            float acrossSlope = Mathf.Abs(ring[i] - ring[i + 4]) / (2f * r);
            if (acrossSlope > maxSlope) maxSlope = acrossSlope;
        }
        return maxSlope <= MaxYardSlope;
    }

    /// <summary>
    /// Validates a player-chosen Construction Yard location: inside the world, on dry land, within <see cref="MaxYardSlope"/>
    /// when a yard radius is given, and with its outer edge within <see cref="MaxYardDistanceFromRoad"/> of at least one
    /// segment or vertex of <paramref name="routePoints"/>.
    /// </summary>
    public static bool IsValidYardPlacement(
        Vector2 yardPos,
        IReadOnlyList<Vector2> routePoints,
        WorldGenerator? world,
        out float nearestDistMeters,
        float yardRadius = 0f)
    {
        nearestDistMeters = float.PositiveInfinity;
        if (!ManualRoadDraft.IsFinite(yardPos.x) || !ManualRoadDraft.IsFinite(yardPos.y) || !RoadConstants.InWorld(yardPos))
            return false;
        if (routePoints == null || routePoints.Count == 0)
            return false;

        float bestSq = float.PositiveInfinity;
        if (routePoints.Count == 1)
        {
            Vector2 p = routePoints[0];
            if (ManualRoadDraft.IsFinite(p.x) && ManualRoadDraft.IsFinite(p.y))
                bestSq = (yardPos - p).sqrMagnitude;
        }
        else
        {
            for (int i = 1; i < routePoints.Count; i++)
            {
                Vector2 a = routePoints[i - 1];
                Vector2 b = routePoints[i];
                if (!ManualRoadDraft.IsFinite(a.x) || !ManualRoadDraft.IsFinite(a.y)
                    || !ManualRoadDraft.IsFinite(b.x) || !ManualRoadDraft.IsFinite(b.y))
                    continue;
                Vector2 ab = b - a;
                float lenSq = ab.sqrMagnitude;
                float t = lenSq < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(yardPos - a, ab) / lenSq);
                Vector2 nearest = a + ab * t;
                float dSq = (yardPos - nearest).sqrMagnitude;
                if (dSq < bestSq) bestSq = dSq;
            }
        }

        if (float.IsPositiveInfinity(bestSq))
            return false;

        nearestDistMeters = Mathf.Sqrt(bestSq);
        if (world != null && !RoadWater.Walked(world, yardPos))
            return false;
        if (world != null && yardRadius > 0f && !IsYardGroundSlopeAcceptable(yardPos, yardRadius, world, out _))
            return false;
        float maxCenterDist = MaxYardDistanceFromRoad + Mathf.Max(0f, yardRadius);
        return nearestDistMeters <= maxCenterDist;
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
    internal static float CrossIslandBridgeReach(PlayerRoadSettings settings) =>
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
            if (RoadSpatialGrid.RoadTargets(p => ContainsPointWithCoastMargin(island, p)).Count > 0)
                return true;
            float bridgeReach = CrossIslandBridgeReach(s);
            float bridgeReachSq = bridgeReach * bridgeReach;
            return RoadSpatialGrid.RoadTargets(p => (p - pt).sqrMagnitude <= bridgeReachSq).Count > 0;
        }
        float reach = (s.MaxExtensionLength > 0f ? s.MaxExtensionLength : 1500f) + 64f;
        float reachSq = reach * reach;
        return RoadSpatialGrid.RoadTargets(p => (p - pt).sqrMagnitude <= reachSq).Count > 0;
    }

    /// <summary>
    /// Validates pre-planning admission: enabled flag, staged island, island has existing road network
    /// (strict no-isolated-roads invariant), guide mark count, anchor snap for OutwardFromRoad mode, and cooldown.
    /// </summary>
    public static RoadExtensionRefusal? CheckPreconditions(
        PlayerRoadSettings settings,
        PlayerRoadMode mode,
        Vector2 anchorPoint,
        IReadOnlyList<Vector2> guideMarks,
        bool islandHasNetwork,
        bool islandIsStaging,
        Func<Vector2, float, bool> hasRoadWithin,
        string playerId,
        long nowUnixUtc)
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

        int cooldownLeft = PlayerRoadLedger.CooldownRemainingSeconds(playerId, settings.CooldownSeconds, nowUnixUtc);
        if (cooldownLeft > 0)
            return RoadExtensionMessages.CooldownActive(cooldownLeft);

        return null;
    }

    /// <summary>
    /// Validates a planned or verified road route against all server policy caps:
    /// non-isolation attachment (at least one end within <see cref="AnchorSnapRadius"/> of existing island road),
    /// <see cref="PlayerRoadSettings.MaxExtensionLength"/>, <see cref="PlayerRoadSettings.MaxChainDepthFromGenerated"/>,
    /// bridge/stair allowances, and per-player / per-island meter quotas.
    /// </summary>
    public static RoadExtensionRefusal? CheckPlannedRoute(
        PlayerRoadSettings settings,
        IReadOnlyList<Vector2> polyline,
        float plannedLengthMeters,
        IReadOnlyList<float> bridgeSpansMeters,
        int stairCount,
        Func<Vector2, float, bool> hasRoadWithin,
        Func<Vector2, float?> distanceToGeneratedRoad,
        string playerId,
        string islandKey,
        Vector2 referencePoint,
        long nowUnixUtc)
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

        // Chain-depth anti-spam: prevent infinite daisy-chaining far away from original generated roads.
        if (settings.MaxChainDepthFromGenerated > 0f)
        {
            float worstDist = 0f;
            Vector2 worstPoint = last;
            for (int i = 0; i < polyline.Count; i++)
            {
                float? d = distanceToGeneratedRoad(polyline[i]);
                if (d.HasValue && d.Value > worstDist)
                {
                    worstDist = d.Value;
                    worstPoint = polyline[i];
                }
            }
            if (worstDist > settings.MaxChainDepthFromGenerated)
                return RoadExtensionMessages.ExceedsChainDepth(worstDist, settings.MaxChainDepthFromGenerated, referencePoint, worstPoint);
        }

        // Bridge rules (world generator's MaxBridgeSpan cap always applies).
        for (int i = 0; i < bridgeSpansMeters.Count; i++)
        {
            if (bridgeSpansMeters[i] > RoadConstants.MaxBridgeSpan)
                return RoadExtensionMessages.WaterOrBridgeLimit(bridgeSpansMeters[i], RoadConstants.MaxBridgeSpan, referencePoint, last);
        }

        // Cooldown check
        int cooldownLeft = PlayerRoadLedger.CooldownRemainingSeconds(playerId, settings.CooldownSeconds, nowUnixUtc);
        if (cooldownLeft > 0)
            return RoadExtensionMessages.CooldownActive(cooldownLeft);

        // Per-player quota
        if (settings.MaxMetersPerPlayer > 0f)
        {
            float used = PlayerRoadLedger.PlayerMetersUsed(playerId);
            if (used + plannedLengthMeters > settings.MaxMetersPerPlayer)
                return RoadExtensionMessages.QuotaPlayerExceeded(used, settings.MaxMetersPerPlayer, plannedLengthMeters);
        }

        // Per-island quota
        if (settings.MaxMetersPerIsland > 0f)
        {
            float islandUsed = PlayerRoadLedger.IslandMetersUsed(islandKey);
            if (islandUsed + plannedLengthMeters > settings.MaxMetersPerIsland)
                return RoadExtensionMessages.QuotaIslandExceeded(islandUsed, settings.MaxMetersPerIsland, plannedLengthMeters);
        }

        return null;
    }

    /// <summary>Computes polyline length in metres.</summary>
    public static float PolylineLength(IReadOnlyList<Vector2> points)
    {
        float total = 0f;
        for (int i = 1; i < points.Count; i++)
            total += Vector2.Distance(points[i - 1], points[i]);
        return total;
    }

    /// <summary>
    /// Derives the authoritative charged <see cref="PlayerRoadLedger.IslandKeyOf"/> from verified built route geometry
    /// rather than the client-submitted anchor. Measures built land length per island across <paramref name="paths"/>
    /// (so a dry route on island B cannot be charged to island A, and a real bridge spanning two islands charges the
    /// island holding the majority of built land length, breaking ties deterministically by lower island ID).
    /// Fast-paths without full island detection when <paramref name="knownIsland"/> already contains every built land path.
    /// </summary>
    internal static string ResolveRouteIslandKey(
        RoadRules rules,
        IReadOnlyList<RoadSpatialGrid.PlannedPath> paths,
        Vector2 fallbackPoint,
        Island? knownIsland = null,
        Func<Vector2, Island?>? islandResolver = null)
    {
        if (knownIsland != null && paths != null && paths.Count > 0)
        {
            bool allOnKnown = true;
            for (int p = 0; p < paths.Count; p++)
            {
                RoadSpatialGrid.PlannedPath path = paths[p];
                if (path.Points.Count == 0) continue;
                int midIdx = path.Points.Count / 2;
                if (!ContainsPointWithCoastMargin(knownIsland, path.Points[midIdx])
                    || !ContainsPointWithCoastMargin(knownIsland, path.Points[0])
                    || !ContainsPointWithCoastMargin(knownIsland, path.Points[path.Points.Count - 1]))
                {
                    allOnKnown = false;
                    break;
                }
            }
            if (allOnKnown)
                return PlayerRoadLedger.IslandKeyOf(knownIsland);
        }

        Func<Vector2, Island?> resolve = islandResolver ?? (pt => WorldGenerator.instance != null ? FindIslandNear(rules, pt) : null);
        var lengthByIsland = new Dictionary<string, (Island island, float meters)>(StringComparer.Ordinal);
        if (paths != null)
        {
            for (int p = 0; p < paths.Count; p++)
            {
                RoadSpatialGrid.PlannedPath path = paths[p];
                if (path.Points.Count == 0) continue;
                int midIdx = path.Points.Count / 2;
                Island? isl = resolve(path.Points[midIdx])
                    ?? resolve(path.Points[0])
                    ?? resolve(path.Points[path.Points.Count - 1]);
                if (isl == null) continue;
                string key = PlayerRoadLedger.IslandKeyOf(isl);
                float len = path.TotalLength > 0f ? path.TotalLength : PolylineLength(path.Points);
                if (lengthByIsland.TryGetValue(key, out var cur))
                    lengthByIsland[key] = (cur.island, cur.meters + len);
                else
                    lengthByIsland[key] = (isl, len);
            }
        }
        if (lengthByIsland.Count == 0)
            return PlayerRoadLedger.IslandKeyOf(knownIsland ?? resolve(fallbackPoint));

        string bestKey = string.Empty;
        Island? bestIsland = null;
        float bestMeters = -1f;
        foreach (var kv in lengthByIsland)
        {
            if (kv.Value.meters > bestMeters + 0.01f
                || (Mathf.Abs(kv.Value.meters - bestMeters) <= 0.01f && bestIsland != null && kv.Value.island.Id < bestIsland.Id))
            {
                bestKey = kv.Key;
                bestIsland = kv.Value.island;
                bestMeters = kv.Value.meters;
            }
        }
        return bestKey;
    }

    /// <summary>
    /// The server's check that a road is paid for: it is free, Free Build (<c>NoBuildCost</c>) is on, or it is built from a
    /// Construction Yard that holds its price.
    /// </summary>
    public static RoadExtensionRefusal? CheckPaidFor(PlayerRoadCostBreakdown cost, bool isFreeBuild, bool isFundedYard) =>
        isFundedYard || cost.IsFree || isFreeBuild ? null : RoadExtensionMessages.NeedsConstructionYard();

    /// <summary>Computes remaining player &amp; island quotas and cooldown for UI/API.</summary>
    public static void GetUsage(
        PlayerRoadSettings settings,
        string playerId,
        string islandKey,
        long nowUnixUtc,
        out float usedPlayerMeters,
        out float remainingPlayerMeters,
        out float usedIslandMeters,
        out float remainingIslandMeters,
        out int cooldownRemainingSeconds)
    {
        usedPlayerMeters = PlayerRoadLedger.PlayerMetersUsed(playerId);
        remainingPlayerMeters = settings.MaxMetersPerPlayer > 0f
            ? Mathf.Max(0f, settings.MaxMetersPerPlayer - usedPlayerMeters)
            : float.PositiveInfinity;
        usedIslandMeters = PlayerRoadLedger.IslandMetersUsed(islandKey);
        remainingIslandMeters = settings.MaxMetersPerIsland > 0f
            ? Mathf.Max(0f, settings.MaxMetersPerIsland - usedIslandMeters)
            : float.PositiveInfinity;
        cooldownRemainingSeconds = PlayerRoadLedger.CooldownRemainingSeconds(playerId, settings.CooldownSeconds, nowUnixUtc);
    }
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
        if (hasCharacterZdo && characterPlayerId != 0L)
        {
            // Accept character's player ID only when the ZDO is owned by or created on this authenticated peer.
            if (characterZdoUserId == peerUid || characterZdoOwner == peerUid)
                verifiedCreatorUid = characterPlayerId;
        }

        string playerId = !string.IsNullOrEmpty(safeHost) ? safeHost : "peer:" + peerUid;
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
