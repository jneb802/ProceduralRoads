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
    public const int ConfigFormatVersion = 2;

    /// <summary>Shipped defaults: enabled by default with vanilla recipe-based survival costs.</summary>
    public static readonly PlayerRoadSettings Default = new();

    public bool Enabled { get; init; } = true;
    public float MaxExtensionLength { get; init; } = 350f;
    public float MaxChainDepthFromGenerated { get; init; } = 0f;
    public int MaxGuideMarks { get; init; } = 8;
    public float MaxMetersPerPlayer { get; init; } = 0f;
    public float MaxMetersPerIsland { get; init; } = 0f;
    public int CooldownSeconds { get; init; } = 0;
    public const string RequiredCraftingStationPrefab = "piece_stonecutter";
    public bool RequireCraftingStation { get; init; } = true;
    public float CostMultiplier { get; init; } = 1.0f;
    /// <summary>Default lifetime (seconds) of an unbuilt Construction Yard before it expires and stacks deposited materials into real vanilla piles nearby (86400 = 24 hours; 0 = never expire).</summary>
    public const int DefaultConstructionYardExpirySeconds = 86400;
    public int ConstructionYardExpirySeconds { get; init; } = DefaultConstructionYardExpirySeconds;
    public const int DefaultPlayerUndoWindowSeconds = 300;
    public int PlayerUndoWindowSeconds { get; init; } = DefaultPlayerUndoWindowSeconds;

    /// <summary>Default for <see cref="Weathered"/>: false (pristine, full-health player-built bridges and staircases).</summary>
    public const bool DefaultWeathered = false;

    /// <summary>Server-synced settings received on a client; null on host/server or before sync.</summary>
    private static volatile PlayerRoadSettings? s_syncedFromServer;
    /// <summary>Cached sanitized local config copy to avoid per-frame allocations in Update/OnGUI.</summary>
    private static volatile PlayerRoadSettings? s_cachedLocal;
    /// <summary>Server-synced <see cref="Weathered"/> flag (0 = unset, 1 = false, 2 = true).</summary>
    private static int s_syncedWeathered;
    /// <summary>Network sync record name for initial server policy + weathered delivery via <see cref="RoadNetworkSync.AddRecord"/>.</summary>
    internal const string PolicySyncRecordName = "PlayerRoadPolicy";
    private const int PolicyRecordFormatVersion = 1;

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
            bool configured = ProceduralRoadsPlugin.PlayerRoadWeathered != null
                ? ProceduralRoadsPlugin.PlayerRoadWeathered.Value
                : DefaultWeathered;
            if (RoadLifecycleManager.HoldsTheNetwork)
                return configured;
            int synced = System.Threading.Volatile.Read(ref s_syncedWeathered);
            return synced == 0 ? configured : synced == 2;
        }
    }

    /// <summary>Active sanitized settings on this peer: test override, else cached local config on server/host, else server-synced copy on client.</summary>
    public static PlayerRoadSettings Current
    {
        get
        {
#if ROADS_TESTS
            if (OverrideForTests != null) return OverrideForTests;
#endif
            if (RoadLifecycleManager.HoldsTheNetwork)
                return s_cachedLocal ??= LoadConfig();
            return s_syncedFromServer ?? (s_cachedLocal ??= LoadConfig());
        }
    }

    /// <summary>Zero-allocation fast check for whether player road extensions are currently active on this peer.</summary>
    internal static bool IsEnabledFast => Current.Enabled;

    /// <summary>Invalidates the cached local config copy whenever a <c>[PlayerRoadExtensions]</c> config entry changes.</summary>
    internal static void InvalidateConfigCache() => s_cachedLocal = null;

    /// <summary>Reads the bound <c>[PlayerRoadExtensions]</c> BepInEx config entries, falling back to <see cref="Default"/> when unbound.</summary>
    public static PlayerRoadSettings LoadConfig() => ProceduralRoadsPlugin.ConfiguredPlayerRoadExtensions(Default);

    /// <summary>Applies the server-authoritative settings on a client (called by initial policy sync / snapshot).</summary>
    internal static void SetSyncedFromServer(PlayerRoadSettings? settings) => s_syncedFromServer = settings?.Sanitized();

    /// <summary>Applies the server-authoritative <see cref="Weathered"/> setting on a client.</summary>
    internal static void SetSyncedWeathered(bool? weathered) =>
        System.Threading.Volatile.Write(ref s_syncedWeathered, weathered.HasValue ? (weathered.Value ? 2 : 1) : 0);

    /// <summary>Serializes the server's active <see cref="PlayerRoadSettings"/> and <see cref="Weathered"/> flag for <see cref="RoadNetworkSync.AddRecord"/>.</summary>
    internal static byte[] SerializePolicyRecord()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(PolicyRecordFormatVersion);
        Current.Sanitized().WriteTo(w);
        w.Write(Weathered);
        return ms.ToArray();
    }

    /// <summary>Reads the server's initial policy record on a client and updates both synced settings and <see cref="Weathered"/>.</summary>
    internal static void ApplyPolicyRecord(byte[]? data)
    {
        if (data == null || data.Length == 0)
        {
            SetSyncedFromServer(null);
            SetSyncedWeathered(null);
            return;
        }
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        int format = r.ReadInt32();
        if (format != PolicyRecordFormatVersion)
            throw new InvalidDataException($"Unknown PlayerRoadPolicy record format {format}");
        PlayerRoadSettings policy = ReadFrom(r);
        bool weathered = r.ReadBoolean();
        if (ms.Position != ms.Length)
            throw new InvalidDataException("Trailing bytes in PlayerRoadPolicy record");
        SetSyncedFromServer(policy);
        SetSyncedWeathered(weathered);
    }

    /// <summary>Clears any server-synced settings on world unload.</summary>
    internal static void Reset()
    {
        s_syncedFromServer = null;
        s_cachedLocal = null;
        System.Threading.Volatile.Write(ref s_syncedWeathered, 0);
    }

    /// <summary>Returns a sanitized copy with all numeric bounds clamped to safe ranges.</summary>
    public PlayerRoadSettings Sanitized() => this with
    {
        MaxExtensionLength = float.IsNaN(MaxExtensionLength) || float.IsInfinity(MaxExtensionLength)
            ? Default.MaxExtensionLength
            : (MaxExtensionLength <= 0f ? 0f : Mathf.Max(MaxExtensionLength, 40f)),
        MaxChainDepthFromGenerated = Mathf.Clamp(float.IsNaN(MaxChainDepthFromGenerated) ? Default.MaxChainDepthFromGenerated : MaxChainDepthFromGenerated, 0f, 5000f),
        MaxGuideMarks = Mathf.Clamp(MaxGuideMarks, 1, 16),
        MaxMetersPerPlayer = Mathf.Clamp(float.IsNaN(MaxMetersPerPlayer) ? Default.MaxMetersPerPlayer : MaxMetersPerPlayer, 0f, 100000f),
        MaxMetersPerIsland = Mathf.Clamp(float.IsNaN(MaxMetersPerIsland) ? Default.MaxMetersPerIsland : MaxMetersPerIsland, 0f, 100000f),
        CooldownSeconds = Mathf.Clamp(CooldownSeconds, 0, 86400),
        CostMultiplier = Mathf.Clamp(float.IsNaN(CostMultiplier) ? Default.CostMultiplier : CostMultiplier, 0f, 20f),
        ConstructionYardExpirySeconds = Mathf.Clamp(ConstructionYardExpirySeconds, 0, 2592000),
        PlayerUndoWindowSeconds = Mathf.Clamp(PlayerUndoWindowSeconds, -1, 86400),
    };

    /// <summary>
    /// Returns a copy with per-extension length, chain-depth, cooldown, and per-player / per-island meter quotas
    /// waived for local host / single-player / server-admin Free Build mode (0 = unlimited).
    /// </summary>
    internal PlayerRoadSettings ForFreeBuild() => this with
    {
        MaxExtensionLength = 0f, MaxChainDepthFromGenerated = 0f, MaxMetersPerPlayer = 0f, MaxMetersPerIsland = 0f,
        CooldownSeconds = 0, RequireCraftingStation = false, CostMultiplier = 0f,
    };

    /// <summary>
    /// Returns a copy for non-admin remote clients when the server's <c>NoBuildCost</c> world modifier is active:
    /// waives material cost and crafting station checks while preserving server length, chain-depth,
    /// cooldown, and quota safety caps.
    /// </summary>
    internal PlayerRoadSettings ForRemoteFreeBuild() => this with { RequireCraftingStation = false, CostMultiplier = 0f };

    public void WriteTo(BinaryWriter writer)
    {
        var s = Sanitized();
        writer.Write(ConfigFormatVersion);
        writer.Write(s.Enabled);
        writer.Write(s.MaxExtensionLength);
        writer.Write(s.MaxChainDepthFromGenerated);
        writer.Write(s.MaxGuideMarks);
        writer.Write(s.MaxMetersPerPlayer);
        writer.Write(s.MaxMetersPerIsland);
        writer.Write(s.CooldownSeconds);
        writer.Write(s.RequireCraftingStation);
        writer.Write(s.CostMultiplier);
        writer.Write(s.ConstructionYardExpirySeconds);
        writer.Write(s.PlayerUndoWindowSeconds);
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
            MaxChainDepthFromGenerated = reader.ReadSingle(),
            MaxGuideMarks = reader.ReadInt32(),
            MaxMetersPerPlayer = reader.ReadSingle(),
            MaxMetersPerIsland = reader.ReadSingle(),
            CooldownSeconds = reader.ReadInt32(),
            RequireCraftingStation = reader.ReadBoolean(),
            CostMultiplier = reader.ReadSingle(),
            ConstructionYardExpirySeconds = reader.ReadInt32(),
            PlayerUndoWindowSeconds = reader.ReadInt32(),
        }.Sanitized();
    }
}
