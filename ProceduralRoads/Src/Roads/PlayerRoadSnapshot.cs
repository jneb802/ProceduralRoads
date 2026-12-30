using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Anonymous protected POI keep-out circle sent to clients (no prefab name or landmark type ever included).</summary>
public readonly record struct AnonymousPoiCircle(float X, float Z, float ClearanceRadius)
{
    /// <summary>The ground a road keeps off for a Location of this <paramref name="footprint"/>.</summary>
    internal static AnonymousPoiCircle Of(RoadLocationProtection.Footprint footprint) =>
        new(footprint.Centre.x, footprint.Centre.y, footprint.Radius + RoadLocationProtection.Clearance(RoadConstants.RoadWidth));

    /// <summary>Whether <paramref name="point"/> is on that ground, or within <paramref name="wider"/> of it.</summary>
    internal bool Holds(Vector2 point, float wider = 0f) => (point - new Vector2(X, Z)).sqrMagnitude <= (ClearanceRadius + wider) * (ClearanceRadius + wider);
}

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
    public const int FormatVersion = 3;

    /// <summary>Extra spatial padding (metres) around <see cref="PlayerRoadSettings.MaxExtensionLength"/> for the snapshot box.</summary>
    public const float SnapshotPaddingMeters = 128f;

    /// <summary>Minimum interval (seconds) between snapshot requests from the same peer.</summary>
    public const double MinRequestIntervalSeconds = 2.0;

    private const int MaxCircles = 2048;
    private const int MaxSpans = 2048;
    private const int MaxZones = 2048;

    public int RequestId { get; internal set; }
    public int NetworkVersion { get; init; }
    public string IslandKey { get; init; } = string.Empty;
    public bool IslandHasNetwork { get; init; }
    public bool IslandIsStaging { get; init; }
    public Vector2 Center { get; init; }
    public float Radius { get; init; }
    /// <summary>The settings it was made with. Those in force are <see cref="PlayerRoadSettings.Current"/>, asked everywhere else; a survey
    /// plans by a snapshot only while the two are the same (<see cref="Holds"/>).</summary>
    public PlayerRoadSettings Policy { get; init; } = PlayerRoadSettings.Default;

    public List<AnonymousPoiCircle> AnonymousPoiCircles { get; init; } = new();
    public List<SnapshotSpan> ExistingCrossings { get; init; } = new();
    public List<SnapshotSpan> ExistingStairRuns { get; init; } = new();
    public List<SnapshotSpan> ExistingWalkOns { get; init; } = new();
    /// <summary>The roads' ends that are loose (RoadSpatialGrid.LooseEndsNear): a client knows neither the structures nor the locations that go on from one.</summary>
    public List<Vector2> LooseEnds { get; init; } = new();
    /// <summary>Where the player's own yard stands; null for none. Far from it their game does not know of it by itself.</summary>
    public Vector2? OwnYard { get; internal set; }
    public List<Vector2s> ForeignProtectedZones { get; init; } = new();
    /// <summary>Zones left untouched by the road network for pre-network terrain edits (not another player's buildings or wards).</summary>
    public List<Vector2s> ProtectedTerrainZones { get; init; } = new();
    /// <summary>The wards that keep a road out; replaced whole, never added to, as a plan may be reading it (PlayerRoadSync.WithLoadedWards).</summary>
    public List<AnonymousWardCircle> ForeignWardCircles { get; internal set; } = new();
    private List<AnonymousWardCircle>? m_serverWardCircles;
    /// <summary>Client unscaled time (<c>Time.unscaledTime</c>) when this snapshot was received, for freshness checks on new surveys.</summary>
    internal float ReceivedAtUnscaled { get; set; }

    internal bool HasAnyWards => ForeignWardCircles.Count > 0 || (m_serverWardCircles != null && m_serverWardCircles.Count > 0);

    /// <summary>
    /// Replaces <see cref="ForeignWardCircles"/> atomically from the server-delivered baseline (dropping server wards in
    /// currently loaded zones) plus <paramref name="loadedForeignWards"/>, so newly loaded foreign wards take effect
    /// immediately and destroyed/disabled/permitted wards in loaded zones do not linger in a cached snapshot.
    /// Main thread only; never mutates the existing list in place because background planning threads may be reading it.
    /// </summary>
    internal void ApplyLoadedWards(Func<Vector2s, bool> isZoneLoaded, IReadOnlyList<AnonymousWardCircle> loadedForeignWards)
    {
        m_serverWardCircles ??= new List<AnonymousWardCircle>(ForeignWardCircles);
        var merged = new List<AnonymousWardCircle>(m_serverWardCircles.Count + loadedForeignWards.Count);
        for (int i = 0; i < m_serverWardCircles.Count; i++)
        {
            AnonymousWardCircle w = m_serverWardCircles[i];
            if (!isZoneLoaded(ZoneSystem.GetZone(new Vector3(w.X, 0f, w.Z))))
                merged.Add(w);
        }
        for (int i = 0; i < loadedForeignWards.Count; i++)
        {
            AnonymousWardCircle w = loadedForeignWards[i];
            bool dup = false;
            for (int j = 0; j < merged.Count; j++)
            {
                float dx = merged[j].X - w.X, dz = merged[j].Z - w.Z;
                if (dx * dx + dz * dz < 0.25f) { dup = true; break; }
            }
            if (!dup) merged.Add(w);
        }
        List<AnonymousWardCircle> current = ForeignWardCircles;
        if (merged.Count == current.Count)
        {
            bool same = true;
            for (int i = 0; i < merged.Count; i++)
                if (merged[i] != current[i]) { same = false; break; }
            if (same) return;
        }
        ForeignWardCircles = merged;
    }

    /// <summary>Maximum allowed snapshot radius for <paramref name="settings"/>: strictly <c>min(MaxExtensionLength, MaxBoundedRequestExtentMeters) + 128 m</c> (or <c>1000 + 128 m</c> when unlimited).</summary>
    public static float MaxAllowedRadius(PlayerRoadSettings settings)
    {
        float maxLen = settings.Sanitized().MaxExtensionLength;
        float capped = maxLen > 0f ? Mathf.Min(maxLen, PlayerRoadPolicy.MaxBoundedRequestExtentMeters) : 1000f;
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

    /// <summary>Whether it holds for the network of <paramref name="networkVersion"/> under the settings in force: its limits, what is left under
    /// them and how far it reaches go by those it was made with.</summary>
    internal bool Holds(int networkVersion) => NetworkVersion == networkVersion && Policy.OfAPlan == PlayerRoadSettings.Current.Sanitized().OfAPlan;

    /// <summary>Checks whether <paramref name="point"/> is blocked by an anonymous POI circle, foreign ward, or foreign protected zone.</summary>
    public bool BlocksPoint(Vector2 point, out RoadExtensionRefusalCode reason, out Vector2? hitPoint)
    {
        for (int i = 0; i < AnonymousPoiCircles.Count; i++)
        {
            if (AnonymousPoiCircles[i].Holds(point))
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
        for (int i = 0; i < ProtectedTerrainZones.Count; i++)
        {
            if (ProtectedTerrainZones[i] == zone)
            {
                reason = RoadExtensionRefusalCode.ProtectedZone;
                hitPoint = point;
                return true;
            }
        }
        reason = RoadExtensionRefusalCode.None;
        hitPoint = null;
        return false;
    }

    /// <summary>
    /// Like <see cref="BlocksPoint"/>, plus checks whether <paramref name="point"/> falls inside the
    /// <paramref name="zoneMargin"/> halo around any <see cref="ForeignProtectedZones"/> entry (matching
    /// <see cref="NetworkCutoff.AvoidWhilePlanning"/> so blocked marks fail in 0 ms without spawning A* workers).
    /// </summary>
    public bool BlocksPointWithMargin(Vector2 point, float zoneMargin, out RoadExtensionRefusalCode reason, out Vector2? hitPoint)
    {
        if (BlocksPoint(point, out reason, out hitPoint)) return true;
        if (zoneMargin > 0f && (ForeignProtectedZones.Count > 0 || ProtectedTerrainZones.Count > 0))
        {
            float halfPlusMargin = RoadConstants.HalfZoneSize + zoneMargin;
            for (int i = 0; i < ForeignProtectedZones.Count; i++)
            {
                Vector3 zp = ZoneSystem.GetZonePos(ForeignProtectedZones[i]);
                if (Mathf.Abs(point.x - zp.x) <= halfPlusMargin && Mathf.Abs(point.y - zp.z) <= halfPlusMargin)
                {
                    reason = RoadExtensionRefusalCode.ForeignBuildOrWard;
                    hitPoint = point;
                    return true;
                }
            }
            for (int i = 0; i < ProtectedTerrainZones.Count; i++)
            {
                Vector3 zp = ZoneSystem.GetZonePos(ProtectedTerrainZones[i]);
                if (Mathf.Abs(point.x - zp.x) <= halfPlusMargin && Mathf.Abs(point.y - zp.z) <= halfPlusMargin)
                {
                    reason = RoadExtensionRefusalCode.ProtectedZone;
                    hitPoint = point;
                    return true;
                }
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
            Vector2 nearest = Geometry2D.NearestOnSegment(c, a, b);
            if ((c - nearest).sqrMagnitude <= poi.ClearanceRadius * poi.ClearanceRadius)
            {
                reason = RoadExtensionRefusalCode.ProtectedLandmark;
                hitPoint = nearest;
                return true;
            }
        }
        if (HitsWard(a, b, ForeignWardCircles, out Vector2 warded))
        {
            reason = RoadExtensionRefusalCode.ForeignBuildOrWard;
            hitPoint = warded;
            return true;
        }
        reason = RoadExtensionRefusalCode.None;
        hitPoint = null;
        return false;
    }

    /// <summary>Whether the segment <paramref name="a"/>-<paramref name="b"/> comes within one of <paramref name="wards"/>, and where first.</summary>
    internal static bool HitsWard(Vector2 a, Vector2 b, IReadOnlyList<AnonymousWardCircle> wards, out Vector2 hit)
    {
        for (int i = 0; i < wards.Count; i++)
        {
            Vector2 c = new(wards[i].X, wards[i].Z);
            hit = Geometry2D.NearestOnSegment(c, a, b);
            if ((c - hit).sqrMagnitude <= wards[i].Radius * wards[i].Radius) return true;
        }
        hit = default;
        return false;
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
        IEnumerable<RoadLocationProtection.Footprint> footprints,
        IEnumerable<RoadCrossing> crossings,
        IEnumerable<StairRun> stairRuns,
        IEnumerable<SnapshotSpan> walkOns,
        IEnumerable<Vector2s> foreignZones,
        IEnumerable<AnonymousWardCircle> foreignWards,
        IEnumerable<Vector2s>? protectedTerrainZones = null)
    {
        PlayerRoadSettings clean = settings.Sanitized();
        float radius = ClampRadius(requestedRadius, clean);

        bool InBox(float x, float z, float pad) =>
            Mathf.Abs(x - center.x) <= radius + pad && Mathf.Abs(z - center.y) <= radius + pad;

        var pois = new List<AnonymousPoiCircle>();
        foreach (RoadLocationProtection.Footprint fp in footprints)
        {
            if (pois.Count >= MaxCircles) break;
            AnonymousPoiCircle poi = AnonymousPoiCircle.Of(fp);
            if (InBox(poi.X, poi.Z, poi.ClearanceRadius)) pois.Add(poi);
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

        var pZones = new List<Vector2s>();
        if (protectedTerrainZones != null)
        {
            foreach (Vector2s z in protectedTerrainZones)
            {
                if (pZones.Count >= MaxZones) break;
                Vector3 zPos = ZoneSystem.GetZonePos(z);
                if (InBox(zPos.x, zPos.z, 64f)) pZones.Add(z);
            }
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
            AnonymousPoiCircles = pois,
            ExistingCrossings = crossList,
            ExistingStairRuns = stairList,
            ExistingWalkOns = walkList,
            LooseEnds = RoadSpatialGrid.LooseEndsNear(center, radius, MaxSpans),
            ForeignProtectedZones = fZones,
            ProtectedTerrainZones = pZones,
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

        w.Write(AnonymousPoiCircles.Count);
        for (int i = 0; i < AnonymousPoiCircles.Count; i++)
        {
            var c = AnonymousPoiCircles[i];
            w.Write(c.X); w.Write(c.Z); w.Write(c.ClearanceRadius);
        }

        WriteSpans(w, ExistingCrossings);
        WriteSpans(w, ExistingStairRuns);
        WriteSpans(w, ExistingWalkOns);
        w.Write(LooseEnds.Count);
        foreach (Vector2 end in LooseEnds) { w.Write(end.x); w.Write(end.y); }
        WriteZones(w, ForeignProtectedZones);

        w.Write(ForeignWardCircles.Count);
        for (int i = 0; i < ForeignWardCircles.Count; i++)
        {
            var ward = ForeignWardCircles[i];
            w.Write(ward.X); w.Write(ward.Z); w.Write(ward.Radius);
        }
        w.Write(OwnYard.HasValue);
        if (OwnYard is Vector2 yard) { w.Write(yard.x); w.Write(yard.y); }
        WriteZones(w, ProtectedTerrainZones);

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

        int poiCount = ReadCount(r, MaxCircles, "POI circles");
        var pois = new List<AnonymousPoiCircle>(poiCount);
        for (int i = 0; i < poiCount; i++)
            pois.Add(new AnonymousPoiCircle(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));

        var crossings = ReadSpans(r);
        var stairs = ReadSpans(r);
        var walkOns = ReadSpans(r);
        int endCount = ReadCount(r, MaxSpans, "loose ends");
        var looseEnds = new List<Vector2>(endCount);
        for (int i = 0; i < endCount; i++) looseEnds.Add(new Vector2(r.ReadSingle(), r.ReadSingle()));
        var foreignZones = ReadZones(r);

        int wardCount = ReadCount(r, MaxCircles, "ward circles");
        var wards = new List<AnonymousWardCircle>(wardCount);
        for (int i = 0; i < wardCount; i++)
            wards.Add(new AnonymousWardCircle(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));

        Vector2? ownYard = r.ReadBoolean() ? new Vector2(r.ReadSingle(), r.ReadSingle()) : null;
        var protectedTerrainZones = ReadZones(r);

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
            AnonymousPoiCircles = pois,
            ExistingCrossings = crossings,
            ExistingStairRuns = stairs,
            ExistingWalkOns = walkOns,
            LooseEnds = looseEnds,
            OwnYard = ownYard,
            ForeignProtectedZones = foreignZones,
            ProtectedTerrainZones = protectedTerrainZones,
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

/// <summary>A client's request to the server and its answer: asked again while none came, as a server that is asked too often, or stops in the
/// middle, answers nothing.</summary>
internal sealed class AskedAgain
{
    internal const float AfterSeconds = 3f;
    private Action? m_ask, m_next;
    private float m_askedAt;

    /// <summary>Asks now; where an answer is still awaited, once this comes and the wait is over, the last one asked for alone.</summary>
    internal void Ask(Action ask, float now)
    {
        if (m_ask != null) { m_next = ask; return; }
        (m_ask, m_next, m_askedAt) = (ask, null, now);
        ask();
    }
    internal void Answered() => m_ask = null;
    internal bool Awaits => m_ask != null;
    /// <summary>What was asked for is no longer wanted.</summary>
    internal void Forget() => m_ask = m_next = null;
    /// <summary>Called each frame.</summary>
    internal void Tick(float now)
    {
        if ((m_next ?? m_ask) is not { } ask || now - m_askedAt < AfterSeconds) return;
        m_ask = m_next = null;
        Ask(ask, now);
    }
}

/// <summary>Per-peer token-bucket rate limiter for anti-spoiler snapshot and road commit requests.</summary>
public sealed class SnapshotRateLimiter
{
    private readonly double _minIntervalSeconds;
    private readonly int _burstCapacity;
    private readonly Dictionary<long, (double tokens, double lastTimeSeconds)> _bucketsByPeer = new();

    public SnapshotRateLimiter(
        double minIntervalSeconds = PlayerRoadSnapshot.MinRequestIntervalSeconds,
        int burstCapacity = 1)
    {
        _minIntervalSeconds = Math.Max(0.1, minIntervalSeconds);
        _burstCapacity = Math.Max(1, burstCapacity);
    }

    public bool TryAllow(long peerId, double nowSeconds)
    {
        double tokens;
        if (_bucketsByPeer.TryGetValue(peerId, out var state))
        {
            double elapsed = Math.Max(0.0, nowSeconds - state.lastTimeSeconds);
            tokens = Math.Min(_burstCapacity, state.tokens + elapsed / _minIntervalSeconds);
        }
        else
        {
            tokens = _burstCapacity;
        }

        if (tokens < 1.0)
            return false;

        _bucketsByPeer[peerId] = (tokens - 1.0, nowSeconds);
        return true;
    }

    public void RemovePeer(long peerId) => _bucketsByPeer.Remove(peerId);
    public void Clear() => _bucketsByPeer.Clear();
}
