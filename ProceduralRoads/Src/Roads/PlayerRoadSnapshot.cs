using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Anonymous protected POI keep-out circle sent to clients (no prefab name or landmark type ever included).</summary>
public readonly record struct AnonymousPoiCircle(float X, float Z, float ClearanceRadius);

/// <summary>Anonymous foreign ward keep-out circle (ward radius + buffer, no owner identity included).</summary>
public readonly record struct AnonymousWardCircle(float X, float Z, float Radius);

/// <summary>Compact footprint span of an existing crossing, staircase, or walk-on corridor inside the snapshot box.</summary>
public readonly record struct SnapshotSpan(float FromX, float FromZ, float ToX, float ToZ, float Width);

/// <summary>
/// Compact, anti-spoiler, bounding-box planning snapshot sent from server to client (<c>ProceduralRoads.Extend.Snapshot1</c>).
/// Strictly bounded to <c>MaxExtensionLength + SnapshotPaddingMeters</c> around the player's anchor.
/// Never includes POI prefab names, boss/trader identifiers, or foreign base inventories/ZDO details.
/// The one owner of anti-spoiler planning snapshots (docs/OWNERS.md).
/// </summary>
public sealed class PlayerRoadSnapshot
{
    public const int FormatVersion = 1;

    /// <summary>Extra spatial padding (metres) around <see cref="PlayerRoadSettings.MaxExtensionLength"/> for the snapshot box.</summary>
    public const float SnapshotPaddingMeters = 128f;

    /// <summary>Minimum interval (seconds) between snapshot requests from the same peer.</summary>
    public const double MinRequestIntervalSeconds = 2.0;

    private const int MaxCircles = 2048;
    private const int MaxSpans = 2048;
    private const int MaxZones = 2048;

    public int RequestId { get; init; }
    public int NetworkVersion { get; init; }
    public string IslandKey { get; init; } = string.Empty;
    public bool IslandHasNetwork { get; init; }
    public bool IslandIsStaging { get; init; }
    public Vector2 Center { get; init; }
    public float Radius { get; init; }
    public PlayerRoadSettings Policy { get; init; } = PlayerRoadSettings.Default;
    public float RemainingPlayerMeters { get; init; }
    public float RemainingIslandMeters { get; init; }
    public int CooldownSecondsRemaining { get; init; }

    public List<AnonymousPoiCircle> AnonymousPoiCircles { get; init; } = new();
    public List<SnapshotSpan> ExistingCrossings { get; init; } = new();
    public List<SnapshotSpan> ExistingStairRuns { get; init; } = new();
    public List<SnapshotSpan> ExistingWalkOns { get; init; } = new();
    public List<Vector2s> ForeignProtectedZones { get; init; } = new();
    public List<AnonymousWardCircle> ForeignWardCircles { get; init; } = new();

    /// <summary>Maximum allowed snapshot radius for <paramref name="settings"/>: strictly <c>min(MaxExtensionLength, 2000 m) + 128 m</c> (or <c>1000 + 128 m</c> when unlimited).</summary>
    public static float MaxAllowedRadius(PlayerRoadSettings settings)
    {
        float maxLen = settings.Sanitized().MaxExtensionLength;
        float capped = maxLen > 0f ? Mathf.Min(maxLen, 2000f) : 1000f;
        return capped + SnapshotPaddingMeters;
    }

    /// <summary>Clamps a client-requested radius to the server's strict anti-spoiler box limit.</summary>
    public static float ClampRadius(float requestedRadius, PlayerRoadSettings settings)
    {
        float max = MaxAllowedRadius(settings);
        if (float.IsNaN(requestedRadius) || float.IsInfinity(requestedRadius) || requestedRadius <= 0f)
            return max;
        return Mathf.Clamp(requestedRadius, 64f, max);
    }

    /// <summary>Clamps a client-requested snapshot center to within <see cref="MaxAllowedRadius"/> of the peer's server-verified position.</summary>
    public static Vector2 ClampCenterToPlayer(Vector2 requestedCenter, Vector2 playerPos, PlayerRoadSettings settings)
    {
        if (!ManualRoadDraft.IsFinite(requestedCenter.x) || !ManualRoadDraft.IsFinite(requestedCenter.y))
            return playerPos;
        float maxOffset = MaxAllowedRadius(settings);
        Vector2 delta = requestedCenter - playerPos;
        float dist = delta.magnitude;
        if (dist <= maxOffset || dist < 0.001f)
            return requestedCenter;
        return playerPos + delta * (maxOffset / dist);
    }

    /// <summary>Whether <paramref name="point"/> falls within this snapshot's covered box.</summary>
    public bool Covers(Vector2 point, float margin = 0f) =>
        Mathf.Abs(point.x - Center.x) <= Radius - margin && Mathf.Abs(point.y - Center.y) <= Radius - margin;

    /// <summary>Checks whether <paramref name="point"/> is blocked by an anonymous POI circle, foreign ward, or foreign protected zone.</summary>
    public bool BlocksPoint(Vector2 point, out RoadExtensionRefusalCode reason, out Vector2? hitPoint)
    {
        for (int i = 0; i < AnonymousPoiCircles.Count; i++)
        {
            AnonymousPoiCircle poi = AnonymousPoiCircles[i];
            float dx = point.x - poi.X;
            float dz = point.y - poi.Z;
            if (dx * dx + dz * dz <= poi.ClearanceRadius * poi.ClearanceRadius)
            {
                reason = RoadExtensionRefusalCode.ProtectedLandmark;
                hitPoint = point;
                return true;
            }
        }
        for (int i = 0; i < ForeignWardCircles.Count; i++)
        {
            AnonymousWardCircle ward = ForeignWardCircles[i];
            float dx = point.x - ward.X;
            float dz = point.y - ward.Z;
            if (dx * dx + dz * dz <= ward.Radius * ward.Radius)
            {
                reason = RoadExtensionRefusalCode.ForeignBuildOrWard;
                hitPoint = point;
                return true;
            }
        }
        Vector2s zone = ZoneSystem.GetZone(new Vector3(point.x, 0f, point.y));
        for (int i = 0; i < ForeignProtectedZones.Count; i++)
        {
            if (ForeignProtectedZones[i] == zone)
            {
                reason = RoadExtensionRefusalCode.ForeignBuildOrWard;
                hitPoint = point;
                return true;
            }
        }
        reason = RoadExtensionRefusalCode.None;
        hitPoint = null;
        return false;
    }

    /// <summary>Checks whether a segment <paramref name="a"/> to <paramref name="b"/> clips any anonymous POI circle or foreign ward.</summary>
    public bool BlocksSegment(Vector2 a, Vector2 b, out RoadExtensionRefusalCode reason, out Vector2? hitPoint)
    {
        for (int i = 0; i < AnonymousPoiCircles.Count; i++)
        {
            AnonymousPoiCircle poi = AnonymousPoiCircles[i];
            Vector2 c = new(poi.X, poi.Z);
            if (DistancePointToSegmentSq(c, a, b, out Vector2 nearest) <= poi.ClearanceRadius * poi.ClearanceRadius)
            {
                reason = RoadExtensionRefusalCode.ProtectedLandmark;
                hitPoint = nearest;
                return true;
            }
        }
        for (int i = 0; i < ForeignWardCircles.Count; i++)
        {
            AnonymousWardCircle ward = ForeignWardCircles[i];
            Vector2 c = new(ward.X, ward.Z);
            if (DistancePointToSegmentSq(c, a, b, out Vector2 nearest) <= ward.Radius * ward.Radius)
            {
                reason = RoadExtensionRefusalCode.ForeignBuildOrWard;
                hitPoint = nearest;
                return true;
            }
        }
        reason = RoadExtensionRefusalCode.None;
        hitPoint = null;
        return false;
    }

    private static float DistancePointToSegmentSq(Vector2 p, Vector2 a, Vector2 b, out Vector2 nearest)
    {
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        float t = lenSq < 0.0001f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
        nearest = a + ab * t;
        return (p - nearest).sqrMagnitude;
    }

    /// <summary>
    /// Builds a strictly bounded, anonymous snapshot from server data inside <paramref name="center"/> ± <paramref name="requestedRadius"/>.
    /// Pure-logic builder usable both on the live server and in unit tests.
    /// </summary>
    public static PlayerRoadSnapshot Build(
        PlayerRoadSettings settings,
        int networkVersion,
        string islandKey,
        bool islandHasNetwork,
        bool islandIsStaging,
        Vector2 center,
        float requestedRadius,
        string playerId,
        long nowUnixUtc,
        IEnumerable<RoadLocationProtection.Footprint> footprints,
        IEnumerable<RoadCrossing> crossings,
        IEnumerable<StairRun> stairRuns,
        IEnumerable<SnapshotSpan> walkOns,
        IEnumerable<Vector2s> foreignZones,
        IEnumerable<AnonymousWardCircle> foreignWards,
        bool freeBuild = false)
    {
        PlayerRoadSettings clean = settings.Sanitized();
        float radius = ClampRadius(requestedRadius, freeBuild ? clean.ForFreeBuild() : clean);
        float clearance = RoadLocationProtection.Clearance(RoadConstants.RoadWidth);

        PlayerRoadPolicy.GetUsage(clean, playerId, islandKey, nowUnixUtc,
            out _, out float remPlayer, out _, out float remIsland, out int cooldown);

        bool InBox(float x, float z, float pad) =>
            Mathf.Abs(x - center.x) <= radius + pad && Mathf.Abs(z - center.y) <= radius + pad;

        var pois = new List<AnonymousPoiCircle>();
        foreach (RoadLocationProtection.Footprint fp in footprints)
        {
            if (pois.Count >= MaxCircles) break;
            float r = fp.Radius + clearance;
            if (InBox(fp.Centre.x, fp.Centre.y, r))
                pois.Add(new AnonymousPoiCircle(fp.Centre.x, fp.Centre.y, r));
        }

        var crossList = new List<SnapshotSpan>();
        foreach (RoadCrossing c in crossings)
        {
            if (crossList.Count >= MaxSpans) break;
            if (c.Invalid) continue;
            if (InBox(c.FromBank.x, c.FromBank.y, 16f) || InBox(c.ToBank.x, c.ToBank.y, 16f))
                crossList.Add(new SnapshotSpan(c.FromBank.x, c.FromBank.y, c.ToBank.x, c.ToBank.y, c.Width));
        }

        var stairList = new List<SnapshotSpan>();
        foreach (StairRun run in stairRuns)
        {
            if (stairList.Count >= MaxSpans) break;
            if (InBox(run.From.x, run.From.y, 16f) || InBox(run.To.x, run.To.y, 16f))
                stairList.Add(new SnapshotSpan(run.From.x, run.From.y, run.To.x, run.To.y, run.Width));
        }

        var walkList = new List<SnapshotSpan>();
        foreach (SnapshotSpan w in walkOns)
        {
            if (walkList.Count >= MaxSpans) break;
            if (InBox(w.FromX, w.FromZ, 16f) || InBox(w.ToX, w.ToZ, 16f))
                walkList.Add(w);
        }

        var fZones = new List<Vector2s>();
        foreach (Vector2s z in foreignZones)
        {
            if (fZones.Count >= MaxZones) break;
            Vector3 zPos = ZoneSystem.GetZonePos(z);
            if (InBox(zPos.x, zPos.z, 64f)) fZones.Add(z);
        }

        var fWards = new List<AnonymousWardCircle>();
        foreach (AnonymousWardCircle ward in foreignWards)
        {
            if (fWards.Count >= MaxCircles) break;
            if (InBox(ward.X, ward.Z, ward.Radius)) fWards.Add(ward);
        }

        return new PlayerRoadSnapshot
        {
            NetworkVersion = networkVersion,
            IslandKey = islandKey,
            IslandHasNetwork = islandHasNetwork,
            IslandIsStaging = islandIsStaging,
            Center = center,
            Radius = radius,
            Policy = clean,
            RemainingPlayerMeters = float.IsPositiveInfinity(remPlayer) ? -1f : remPlayer,
            RemainingIslandMeters = float.IsPositiveInfinity(remIsland) ? -1f : remIsland,
            CooldownSecondsRemaining = cooldown,
            AnonymousPoiCircles = pois,
            ExistingCrossings = crossList,
            ExistingStairRuns = stairList,
            ExistingWalkOns = walkList,
            ForeignProtectedZones = fZones,
            ForeignWardCircles = fWards,
        };
    }

    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(FormatVersion);
        w.Write(RequestId);
        w.Write(NetworkVersion);
        w.Write(IslandKey ?? string.Empty);
        w.Write(IslandHasNetwork);
        w.Write(IslandIsStaging);
        w.Write(Center.x);
        w.Write(Center.y);
        w.Write(Radius);
        Policy.WriteTo(w);
        w.Write(RemainingPlayerMeters);
        w.Write(RemainingIslandMeters);
        w.Write(CooldownSecondsRemaining);

        w.Write(AnonymousPoiCircles.Count);
        for (int i = 0; i < AnonymousPoiCircles.Count; i++)
        {
            var c = AnonymousPoiCircles[i];
            w.Write(c.X); w.Write(c.Z); w.Write(c.ClearanceRadius);
        }

        WriteSpans(w, ExistingCrossings);
        WriteSpans(w, ExistingStairRuns);
        WriteSpans(w, ExistingWalkOns);
        WriteZones(w, ForeignProtectedZones);

        w.Write(ForeignWardCircles.Count);
        for (int i = 0; i < ForeignWardCircles.Count; i++)
        {
            var ward = ForeignWardCircles[i];
            w.Write(ward.X); w.Write(ward.Z); w.Write(ward.Radius);
        }

        return ms.ToArray();
    }

    public static PlayerRoadSnapshot Deserialize(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        int format = r.ReadInt32();
        if (format != FormatVersion)
            throw new InvalidDataException($"Unknown PlayerRoadSnapshot format {format}");

        int requestId = r.ReadInt32();
        int netVer = r.ReadInt32();
        string islandKey = r.ReadString();
        bool hasNet = r.ReadBoolean();
        bool staging = r.ReadBoolean();
        Vector2 center = new(r.ReadSingle(), r.ReadSingle());
        float radius = r.ReadSingle();
        PlayerRoadSettings policy = PlayerRoadSettings.ReadFrom(r);
        float remPlayer = r.ReadSingle();
        float remIsland = r.ReadSingle();
        int cooldown = r.ReadInt32();

        int poiCount = ReadCount(r, MaxCircles, "POI circles");
        var pois = new List<AnonymousPoiCircle>(poiCount);
        for (int i = 0; i < poiCount; i++)
            pois.Add(new AnonymousPoiCircle(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));

        var crossings = ReadSpans(r);
        var stairs = ReadSpans(r);
        var walkOns = ReadSpans(r);
        var foreignZones = ReadZones(r);

        int wardCount = ReadCount(r, MaxCircles, "ward circles");
        var wards = new List<AnonymousWardCircle>(wardCount);
        for (int i = 0; i < wardCount; i++)
            wards.Add(new AnonymousWardCircle(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));

        if (ms.Position != ms.Length)
            throw new InvalidDataException("Trailing bytes in PlayerRoadSnapshot");

        return new PlayerRoadSnapshot
        {
            RequestId = requestId,
            NetworkVersion = netVer,
            IslandKey = islandKey,
            IslandHasNetwork = hasNet,
            IslandIsStaging = staging,
            Center = center,
            Radius = radius,
            Policy = policy,
            RemainingPlayerMeters = remPlayer,
            RemainingIslandMeters = remIsland,
            CooldownSecondsRemaining = cooldown,
            AnonymousPoiCircles = pois,
            ExistingCrossings = crossings,
            ExistingStairRuns = stairs,
            ExistingWalkOns = walkOns,
            ForeignProtectedZones = foreignZones,
            ForeignWardCircles = wards,
        };
    }

    private static int ReadCount(BinaryReader r, int max, string what)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > max) throw new InvalidDataException($"Invalid {what} count {n}");
        return n;
    }

    private static void WriteSpans(BinaryWriter w, List<SnapshotSpan> spans)
    {
        w.Write(spans.Count);
        for (int i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            w.Write(s.FromX); w.Write(s.FromZ); w.Write(s.ToX); w.Write(s.ToZ); w.Write(s.Width);
        }
    }

    private static List<SnapshotSpan> ReadSpans(BinaryReader r)
    {
        int n = ReadCount(r, MaxSpans, "spans");
        var list = new List<SnapshotSpan>(n);
        for (int i = 0; i < n; i++)
            list.Add(new SnapshotSpan(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        return list;
    }

    private static void WriteZones(BinaryWriter w, List<Vector2s> zones)
    {
        w.Write(zones.Count);
        for (int i = 0; i < zones.Count; i++)
        {
            w.Write((int)zones[i].x);
            w.Write((int)zones[i].y);
        }
    }

    private static List<Vector2s> ReadZones(BinaryReader r)
    {
        int n = ReadCount(r, MaxZones, "zones");
        var list = new List<Vector2s>(n);
        for (int i = 0; i < n; i++)
            list.Add(new Vector2s((short)r.ReadInt32(), (short)r.ReadInt32()));
        return list;
    }
}

/// <summary>Per-peer rate limiter for anti-spoiler snapshot requests.</summary>
public sealed class SnapshotRateLimiter
{
    private readonly double _minIntervalSeconds;
    private readonly Dictionary<long, double> _lastRequestByPeer = new();

    public SnapshotRateLimiter(double minIntervalSeconds = PlayerRoadSnapshot.MinRequestIntervalSeconds)
    {
        _minIntervalSeconds = Math.Max(0.1, minIntervalSeconds);
    }

    public bool TryAllow(long peerId, double nowSeconds)
    {
        if (_lastRequestByPeer.TryGetValue(peerId, out double last) && nowSeconds - last < _minIntervalSeconds)
            return false;
        _lastRequestByPeer[peerId] = nowSeconds;
        return true;
    }

    public void RemovePeer(long peerId) => _lastRequestByPeer.Remove(peerId);
    public void Clear() => _lastRequestByPeer.Clear();
}
