using System;
using System.IO;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Server-authoritative policy and limits for player-built road extensions (<c>[PlayerRoadExtensions]</c>).
/// On by default (<see cref="Enabled"/> == true); setting <see cref="Enabled"/> to false disables the Hoe Survey Road
/// tool and player road RPCs with zero per-frame cost. World generation, planning, and manual admin commands remain
/// completely independent of this section.
/// The one owner of player road extension configuration and defaults (docs/OWNERS.md).
/// </summary>
public sealed record PlayerRoadSettings
{
    public const int ConfigFormatVersion = 4;

    /// <summary>Shipped defaults: enabled by default with vanilla recipe-based survival costs.</summary>
    public static readonly PlayerRoadSettings Default = new();

    public bool Enabled { get; init; } = true;
    public float MaxExtensionLength { get; init; } = 350f;
    public int MaxGuideMarks { get; init; } = 8;
    public const string RequiredCraftingStationPrefab = "piece_stonecutter";
    public float CostMultiplier { get; init; } = 1.0f;
    public const int DefaultPlayerUndoWindowSeconds = 300;
    public int PlayerUndoWindowSeconds { get; init; } = DefaultPlayerUndoWindowSeconds;
    public bool WeatheredStructures { get; init; } = DefaultWeathered;

    /// <summary>Single-owner numeric bounds shared by <see cref="ProceduralRoadsPlugin.BindPlayerRoadExtensionSettings"/> and <see cref="Sanitized"/>.</summary>
    public const float MinPositiveExtensionLength = 40f;
    public const int MinGuideMarks = 1;
    public const int MaxAllowedGuideMarks = 16;
    public const float MinCostMultiplier = 0f;
    public const float MaxCostMultiplier = 20f;
    public const int MinUndoWindowSeconds = -1;
    public const int MaxUndoWindowSeconds = 86400;

    /// <summary>Default for <see cref="Weathered"/>: false (pristine, full-health player-built bridges and staircases).</summary>
    public const bool DefaultWeathered = false;

    /// <summary>Server-synced settings received on a client; null on host/server or before sync.</summary>
    private static volatile PlayerRoadSettings? s_syncedFromServer;
    /// <summary>Cached sanitized local config copy to avoid per-frame allocations in Update/OnGUI.</summary>
    private static volatile PlayerRoadSettings? s_cachedLocal;
    /// <summary>The same, off: a server's that builds no player's road.</summary>
    private static volatile PlayerRoadSettings? s_off;
    private const int PolicyRecordFormatVersion = 2;

#if ROADS_TESTS
    /// <summary>Unit-test override for <see cref="Current"/>.</summary>
    internal static PlayerRoadSettings? OverrideForTests;
    /// <summary>Unit-test override for <see cref="Weathered"/>.</summary>
    internal static bool? WeatheredOverrideForTests;
#endif

    /// <summary>
    /// Whether bridges and staircases on player-built roads spawn weathered/ruined (default <c>false</c> = pristine).
    /// Separate from <c>[Structures] Weathered</c> so ancient generated roads stay ruined while freshly built player
    /// roads spawn intact at full health.
    /// </summary>
    public static bool Weathered
    {
        get
        {
#if ROADS_TESTS
            if (WeatheredOverrideForTests.HasValue) return WeatheredOverrideForTests.Value;
#endif
            return Current.WeatheredStructures;
        }
    }

    /// <summary>Active sanitized settings on this peer: test override, else cached local config on server/host, else on a client the server's, off
    /// where the server builds no player's road (<see cref="PeerFormat.PlayerRoads"/>).</summary>
    public static PlayerRoadSettings Current
    {
        get
        {
#if ROADS_TESTS
            if (OverrideForTests != null) return OverrideForTests;
#endif
            if (RoadLifecycleManager.HoldsTheNetwork)
                return s_cachedLocal ??= LoadConfig();
            if (s_syncedFromServer is { } synced) return synced;
            PlayerRoadSettings local = s_cachedLocal ??= LoadConfig();
            return PeerFormat.OfTheServer.PlayerRoads ? local : s_off ??= local with { Enabled = false };
        }
    }

    /// <summary>What a road's plan, its price and what refuses it depend on: all but how long a player may undo a road built.</summary>
    internal PlayerRoadSettings OfAPlan => PlayerUndoWindowSeconds == DefaultPlayerUndoWindowSeconds ? this : this with { PlayerUndoWindowSeconds = DefaultPlayerUndoWindowSeconds };

    /// <summary>What a survey was last judged by (<see cref="OfAPlan"/> of <see cref="Current"/>, and <see cref="Weathered"/>): tells it as other
    /// settings are in force, by the host's own config or by what the server sends its guests alike, once they rest: a slider dragged tells
    /// it once, where it is let go.</summary>
    internal sealed class Watch
    {
        internal const float RestSeconds = 0.5f;
        private PlayerRoadSettings? m_read;
        private (PlayerRoadSettings plan, bool weathered)? m_judgedBy;
        private (PlayerRoadSettings plan, bool weathered) m_seen;
        private float m_since;

        /// <summary>Whether others are in force than the survey was judged by, and have been for <see cref="RestSeconds"/>, at
        /// <paramref name="now"/> seconds; it is judged by them from then on.</summary>
        internal bool Changed(float now)
        {
            PlayerRoadSettings current = Current;
            bool weathered = Weathered;
            if (!ReferenceEquals(current, m_read) || weathered != m_seen.weathered)
            {
                m_read = current;
                (PlayerRoadSettings, bool) inForce = (current.OfAPlan, weathered);
                if (m_judgedBy == null || inForce != m_seen) (m_seen, m_since) = (inForce, now);
                m_judgedBy ??= inForce;
            }
            if (m_judgedBy == m_seen || now - m_since < RestSeconds) return false;
            m_judgedBy = m_seen;
            return true;
        }

        /// <summary>Whether others are in force than the survey was judged by, which have yet to rest.</summary>
        internal bool Resting => m_judgedBy is { } by && by != m_seen;

        internal void Forget() => (m_read, m_judgedBy) = (null, null);
    }

    /// <summary>Zero-allocation fast check for whether player road extensions are currently active on this peer.</summary>
    internal static bool IsEnabledFast => Current.Enabled;

    /// <summary>Invalidates the cached local config copy whenever a <c>[PlayerRoadExtensions]</c> config entry changes.</summary>
    internal static void InvalidateConfigCache() => s_cachedLocal = s_off = null;

    /// <summary>Reads the bound <c>[PlayerRoadExtensions]</c> BepInEx config entries, falling back to <see cref="Default"/> when unbound.</summary>
    public static PlayerRoadSettings LoadConfig() => ProceduralRoadsPlugin.ConfiguredPlayerRoadExtensions(Default);

    /// <summary>Applies the server-authoritative settings on a client (called by initial policy sync / snapshot).</summary>
    internal static void SetSyncedFromServer(PlayerRoadSettings? settings) => s_syncedFromServer = settings?.Sanitized();

    /// <summary>Serializes the server's active <see cref="PlayerRoadSettings"/> for <see cref="PlayerRoadSync.PolicySyncRpc"/>.</summary>
    internal static byte[] SerializePolicyRecord()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(PolicyRecordFormatVersion);
        (Current.Sanitized() with { WeatheredStructures = Weathered }).WriteTo(w);
        return ms.ToArray();
    }

    /// <summary>Reads the server's policy record on a client and updates synced settings (ignoring empty payloads so synced settings are never wiped).</summary>
    internal static void ApplyPolicyRecord(byte[]? data)
    {
        if (data == null || data.Length == 0)
            return;
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        int format = r.ReadInt32();
        if (format != PolicyRecordFormatVersion)
            throw new InvalidDataException($"Unknown PlayerRoadPolicy record format {format}");
        PlayerRoadSettings policy = ReadFrom(r);
        if (ms.Position != ms.Length)
            throw new InvalidDataException("Trailing bytes in PlayerRoadPolicy record");
        SetSyncedFromServer(policy);
    }

    /// <summary>Clears any server-synced settings on world unload.</summary>
    internal static void Reset()
    {
        s_syncedFromServer = null;
        s_cachedLocal = s_off = null;
    }

    /// <summary>Returns a sanitized copy with all numeric bounds clamped to safe ranges (zero-allocation when already valid).</summary>
    public PlayerRoadSettings Sanitized()
    {
        float maxLen = float.IsNaN(MaxExtensionLength) || float.IsInfinity(MaxExtensionLength)
            ? Default.MaxExtensionLength
            : (MaxExtensionLength <= 0f ? 0f : Mathf.Max(MaxExtensionLength, MinPositiveExtensionLength));
        int maxMarks = Mathf.Clamp(MaxGuideMarks, MinGuideMarks, MaxAllowedGuideMarks);
        float mult = Mathf.Clamp(float.IsNaN(CostMultiplier) ? Default.CostMultiplier : CostMultiplier, MinCostMultiplier, MaxCostMultiplier);
        int undoWin = Mathf.Clamp(PlayerUndoWindowSeconds, MinUndoWindowSeconds, MaxUndoWindowSeconds);
        if (maxLen == MaxExtensionLength && maxMarks == MaxGuideMarks && mult == CostMultiplier && undoWin == PlayerUndoWindowSeconds)
            return this;
        return this with
        {
            MaxExtensionLength = maxLen,
            MaxGuideMarks = maxMarks,
            CostMultiplier = mult,
            PlayerUndoWindowSeconds = undoWin,
        };
    }

    /// <summary>
    /// Returns a copy for Free Build (<c>NoBuildCost</c>): waives material costs for everyone alike,
    /// matching vanilla Valheim while keeping server length and stake limits consistent between client and server.
    /// </summary>
    internal PlayerRoadSettings ForFreeBuild() => this with { CostMultiplier = 0f };

    public void WriteTo(BinaryWriter writer)
    {
        var s = Sanitized();
        writer.Write(ConfigFormatVersion);
        writer.Write(s.Enabled);
        writer.Write(s.MaxExtensionLength);
        writer.Write(s.MaxGuideMarks);
        writer.Write(s.CostMultiplier);
        writer.Write(s.PlayerUndoWindowSeconds);
        writer.Write(s.WeatheredStructures);
    }

    public static PlayerRoadSettings ReadFrom(BinaryReader reader)
    {
        int format = reader.ReadInt32();
        if (format != ConfigFormatVersion)
            throw new InvalidDataException($"Unknown PlayerRoadSettings format {format}");
        return new PlayerRoadSettings
        {
            Enabled = reader.ReadBoolean(),
            MaxExtensionLength = reader.ReadSingle(),
            MaxGuideMarks = reader.ReadInt32(),
            CostMultiplier = reader.ReadSingle(),
            PlayerUndoWindowSeconds = reader.ReadInt32(),
            WeatheredStructures = reader.ReadBoolean(),
        }.Sanitized();
    }
}
