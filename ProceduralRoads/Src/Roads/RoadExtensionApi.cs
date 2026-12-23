using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Public flat-scalar, reflection-safe API for player road extensions (v1).
/// Follows ProceduralRoads' cross-mod boundary contract: zero custom public types, zero overloaded public method names,
/// <see cref="Delegate.CreateDelegate(Type, System.Reflection.MethodInfo)"/>-safe, and answers on server and synced clients.
/// The one owner of the external player road extension contract (docs/OWNERS.md).
/// </summary>
public static class RoadExtensionApi
{
    public const int ApiVersion = 1;

    private static readonly object s_hookGate = new();
    private static readonly Dictionary<string, Func<string, float, float, float, float, float, int, int, string?>> s_authorizers =
        new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Func<string, float, float, float, float, float, int, int, string>> s_costProviders =
        new(StringComparer.Ordinal);

    /// <summary>Whether player road extensions are enabled by server configuration.</summary>
    public static bool Enabled => PlayerRoadSettings.Current.Enabled;

    /// <summary>Current road network content version.</summary>
    public static int NetworkVersion => RoadSpatialGrid.RoadNetworkVersion;

    /// <summary>Whether the road network is loaded on this peer and not regenerating (check <see cref="Enabled"/> separately; usage and ledger queries are server-authoritative).</summary>
    public static bool Ready => RoadLifecycleManager.HasNetwork && !RoadNetworkGenerator.IsGenerating;

    /// <summary>Monotonically increasing revision of committed player road extensions (server-authoritative).</summary>
    public static int Revision => PlayerRoadLedger.Revision;

    /// <summary>Reads the active server-authoritative policy limits as flat scalars.</summary>
    public static bool TryGetLimits(
        out float maxExtensionLength,
        out float maxChainDepthFromGenerated,
        out int maxGuideMarks,
        out float maxMetersPerPlayer,
        out float maxMetersPerIsland,
        out int cooldownSeconds,
        out float costMultiplier)
    {
        PlayerRoadSettings s = PlayerRoadSettings.Current.Sanitized();
        maxExtensionLength = s.MaxExtensionLength;
        maxChainDepthFromGenerated = s.MaxChainDepthFromGenerated;
        maxGuideMarks = s.MaxGuideMarks;
        maxMetersPerPlayer = s.MaxMetersPerPlayer;
        maxMetersPerIsland = s.MaxMetersPerIsland;
        cooldownSeconds = s.CooldownSeconds;
        costMultiplier = s.CostMultiplier;
        return s.Enabled;
    }

    /// <summary>Reads a player's cumulative usage, remaining meters, island usage/remaining, and cooldown at (x, z).</summary>
    public static bool TryGetPlayerUsage(
        string playerId,
        float x,
        float z,
        out float usedPlayerMeters,
        out float remainingPlayerMeters,
        out float usedIslandMeters,
        out float remainingIslandMeters,
        out int cooldownSecondsRemaining)
    {
        PlayerRoadSettings s = PlayerRoadSettings.Current.Sanitized();
        string islandKey = ResolveIslandKey(x, z);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        PlayerRoadPolicy.GetUsage(s, playerId ?? string.Empty, islandKey, now,
            out usedPlayerMeters, out remainingPlayerMeters, out usedIslandMeters, out remainingIslandMeters,
            out cooldownSecondsRemaining);
        if (float.IsPositiveInfinity(remainingPlayerMeters)) remainingPlayerMeters = -1f;
        if (float.IsPositiveInfinity(remainingIslandMeters)) remainingIslandMeters = -1f;
        return s.Enabled;
    }

    /// <summary>
    /// Registers a server-side pluggable authorizer callback for player road commits.
    /// Invoked on the server's verification worker thread; must be thread-safe. Exceptions fail closed and refuse the commit.
    /// Signature: <c>(playerId, startX, startZ, endX, endZ, lengthM, bridgeCount, stairCount) =&gt; null if allowed, else refusal message</c>.
    /// </summary>
    public static bool RegisterAuthorizer(
        string modGuid,
        Func<string, float, float, float, float, float, int, int, string?> authorizer)
    {
        if (string.IsNullOrWhiteSpace(modGuid) || authorizer == null) return false;
        lock (s_hookGate)
        {
            s_authorizers[modGuid.Trim()] = authorizer;
            return true;
        }
    }

    /// <summary>Unregisters an authorizer callback registered under <paramref name="modGuid"/>.</summary>
    public static bool UnregisterAuthorizer(string modGuid)
    {
        if (string.IsNullOrWhiteSpace(modGuid)) return false;
        lock (s_hookGate) return s_authorizers.Remove(modGuid.Trim());
    }

    /// <summary>
    /// Registers a server-side extra material cost provider callback.
    /// Invoked on the server's verification worker thread; must be thread-safe.
    /// Signature: <c>(playerId, startX, startZ, endX, endZ, lengthM, bridgeCount, stairCount) =&gt; "PrefabName:Count,..."</c>.
    /// </summary>
    public static bool RegisterExtraCostProvider(
        string modGuid,
        Func<string, float, float, float, float, float, int, int, string> costProvider)
    {
        if (string.IsNullOrWhiteSpace(modGuid) || costProvider == null) return false;
        lock (s_hookGate)
        {
            s_costProviders[modGuid.Trim()] = costProvider;
            return true;
        }
    }

    /// <summary>Unregisters an extra cost provider callback registered under <paramref name="modGuid"/>.</summary>
    public static bool UnregisterExtraCostProvider(string modGuid)
    {
        if (string.IsNullOrWhiteSpace(modGuid)) return false;
        lock (s_hookGate) return s_costProviders.Remove(modGuid.Trim());
    }

    /// <summary>Returns all committed player road extension IDs in creation order (server-authoritative).</summary>
    public static IList<string> GetExtensionIds() => PlayerRoadLedger.GetAllIds();

    /// <summary>Reads flat metadata of a committed player road extension by its ID.</summary>
    public static bool TryGetExtension(
        string extensionId,
        out string creatorId,
        out float startX,
        out float startZ,
        out float endX,
        out float endZ,
        out float lengthM,
        out int bridgeCount,
        out int stairCount,
        out long createdUnixUtc)
    {
        if (PlayerRoadLedger.TryGet(extensionId, out PlayerExtensionRecord rec))
        {
            creatorId = rec.CreatorId;
            startX = rec.StartX;
            startZ = rec.StartZ;
            endX = rec.EndX;
            endZ = rec.EndZ;
            lengthM = rec.LengthMeters;
            bridgeCount = rec.BridgeCount;
            stairCount = rec.StairCount;
            createdUnixUtc = rec.CreatedUnixUtc;
            return true;
        }
        creatorId = string.Empty;
        startX = startZ = endX = endZ = lengthM = 0f;
        bridgeCount = stairCount = 0;
        createdUnixUtc = 0L;
        return false;
    }

    /// <summary>Evaluates all registered authorizers on the server; returns the first refusal message, or null if all allow.</summary>
    internal static string? EvaluateAuthorizers(
        string playerId, Vector2 start, Vector2 end, float lengthM, int bridgeCount, int stairCount)
    {
        KeyValuePair<string, Func<string, float, float, float, float, float, int, int, string?>>[] hooks;
        lock (s_hookGate)
        {
            if (s_authorizers.Count == 0) return null;
            hooks = new KeyValuePair<string, Func<string, float, float, float, float, float, int, int, string?>>[s_authorizers.Count];
            int idx = 0;
            foreach (var kv in s_authorizers) hooks[idx++] = kv;
        }
        for (int i = 0; i < hooks.Length; i++)
        {
            try
            {
                string? refused = hooks[i].Value(playerId, start.x, start.y, end.x, end.y, lengthM, bridgeCount, stairCount);
                if (!string.IsNullOrWhiteSpace(refused)) return refused;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[RoadExtensionApi] Authorizer '{hooks[i].Key}' failed (failing closed): {ex.Message}");
                return "Road extension refused because an authorization check failed.";
            }
        }
        return null;
    }

    /// <summary>Collects flat extra cost strings from all registered providers.</summary>
    internal static List<string> EvaluateExtraCostProviders(
        string playerId, Vector2 start, Vector2 end, float lengthM, int bridgeCount, int stairCount)
    {
        KeyValuePair<string, Func<string, float, float, float, float, float, int, int, string>>[] hooks;
        lock (s_hookGate)
        {
            if (s_costProviders.Count == 0) return new List<string>();
            hooks = new KeyValuePair<string, Func<string, float, float, float, float, float, int, int, string>>[s_costProviders.Count];
            int idx = 0;
            foreach (var kv in s_costProviders) hooks[idx++] = kv;
        }
        var results = new List<string>(hooks.Length);
        for (int i = 0; i < hooks.Length; i++)
        {
            try
            {
                string spec = hooks[i].Value(playerId, start.x, start.y, end.x, end.y, lengthM, bridgeCount, stairCount);
                if (!string.IsNullOrWhiteSpace(spec)) results.Add(spec);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[RoadExtensionApi] ExtraCostProvider '{hooks[i].Key}' failed: {ex.Message}");
            }
        }
        return results;
    }

#if ROADS_TESTS
    internal static void ClearHooksForTests()
    {
        lock (s_hookGate)
        {
            s_authorizers.Clear();
            s_costProviders.Clear();
        }
    }
#endif

    private static string ResolveIslandKey(float x, float z)
    {
        if (WorldGenerator.instance == null) return "island:none";
        try
        {
            Island? island = PlayerRoadPolicy.FindIslandNear(RoadRules.OfNetwork, new Vector2(x, z));
            return PlayerRoadLedger.IslandKeyOf(island);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"[RoadExtensionApi] Could not resolve island at ({x:F0},{z:F0}): {ex.Message}");
            return "island:none";
        }
    }
}
