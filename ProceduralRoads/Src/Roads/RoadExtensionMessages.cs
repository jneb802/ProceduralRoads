using System;
using System.Globalization;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Structured cause of a player road extension refusal.</summary>
public enum RoadExtensionRefusalCode
{
    None = 0,
    Disabled,
    NetworkNotReady,
    NoNetworkOnIsland,
    IslandStaging,
    TooFarFromRoadAnchor,
    CannotConnectToNetwork,
    AlreadyConnected,
    ExceedsMaxLength,
    ExceedsChainDepth,
    TooManyGuideMarks,
    TooSteep,
    EarthworkTooDeep,
    WaterOrBridgeLimit,
    ForeignBuildOrWard,
    OwnBuildConfirmation,
    ProtectedLandmark,
    QuotaPlayerExceeded,
    QuotaIslandExceeded,
    CooldownActive,
    InsufficientMaterials,
    CraftingStationRequired,
    NetworkChanged,
    ServerBusy,
    PathVerificationFailed,
    AuthorizerRefused,
    UnderWater,
    OutOfWorld,
    SearchBudgetExceeded,
    InvalidPath,
}

/// <summary>
/// A translated, player-facing refusal for a player road extension: carries a plain-English message
/// (never raw world coordinates or internal diagnostics), optional compass direction and rounded distance
/// from the player/reference point, and the world position for the 3D red X beacon.
/// </summary>
public sealed record RoadExtensionRefusal(
    RoadExtensionRefusalCode Code,
    string Message,
    Vector2? RefusalPoint = null,
    float DistanceMeters = 0f,
    string CompassDirection = "");

/// <summary>
/// Single owner translating every internal planner, policy, staged-island, ward, POI, and cost refusal
/// into plain-English player text with compass direction and rounded distance (docs/OWNERS.md).
/// Never exposes raw (x, z) coordinates or internal prefab names to players.
/// </summary>
public static class RoadExtensionMessages
{
    private static readonly string[] CompassPoints = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

    /// <summary>
    /// Computes the rounded horizontal distance (nearest 5 m when >= 15 m, nearest 1 m when closer)
    /// and 8-point compass direction from <paramref name="from"/> toward <paramref name="to"/>.
    /// In Valheim, +Z (Vector2.y) is North and +X (Vector2.x) is East.
    /// </summary>
    public static void CompassFrom(Vector2 from, Vector2 to, out float roundedDistance, out string direction)
    {
        Vector2 delta = to - from;
        float dist = delta.magnitude;
        if (dist < 1f)
        {
            roundedDistance = 0f;
            direction = string.Empty;
            return;
        }
        roundedDistance = dist >= 15f ? Mathf.Round(dist / 5f) * 5f : Mathf.Round(dist);
        // atan2(east, north): 0 = North (+y), +90 deg = East (+x), 180 = South (-y), -90 = West (-x).
        float angleDeg = Mathf.Atan2(delta.x, delta.y) * Mathf.Rad2Deg;
        if (angleDeg < 0f) angleDeg += 360f;
        int sector = Mathf.FloorToInt((angleDeg + 22.5f) / 45f) & 7;
        direction = CompassPoints[sector];
    }

    private static string WherePhrase(Vector2 referencePoint, Vector2? at, out float roundedDistance, out string direction)
    {
        if (!at.HasValue)
        {
            roundedDistance = 0f;
            direction = string.Empty;
            return string.Empty;
        }
        CompassFrom(referencePoint, at.Value, out roundedDistance, out direction);
        if (roundedDistance <= 0f || string.IsNullOrEmpty(direction))
            return "right here";
        return string.Format(CultureInfo.InvariantCulture, "{0:F0} m {1}", roundedDistance, direction);
    }

    public static RoadExtensionRefusal Disabled() =>
        new(RoadExtensionRefusalCode.Disabled,
            "Building roads is disabled on this server.");

    public static RoadExtensionRefusal NetworkNotReady() =>
        new(RoadExtensionRefusalCode.NetworkNotReady,
            "The roads of this world are not ready yet. Try again in a moment.");

    public static RoadExtensionRefusal NoNetworkOnIsland(Vector2? at = null) =>
        new(RoadExtensionRefusalCode.NoNetworkOnIsland,
            "This island has no roads. A new road must start from an old one.",
            at);

    public static RoadExtensionRefusal IslandStaging(Vector2? at = null) =>
        new(RoadExtensionRefusalCode.IslandStaging,
            "Roads on this island are still being generated in the background. Try again once this island finishes.",
            at);

    public static RoadExtensionRefusal TooFarFromRoadAnchor(float snapRadiusMeters, Vector2 referencePoint, Vector2? at = null) =>
        new(RoadExtensionRefusalCode.TooFarFromRoadAnchor,
            string.Format(CultureInfo.InvariantCulture,
                "Start mark must be within {0:F0} m of an existing road, or switch to Auto-Connect mode to connect from your base.",
                snapRadiusMeters),
            at);

    public static RoadExtensionRefusal CannotConnectToNetwork(float maxLengthMeters, Vector2 referencePoint, Vector2? at = null)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string suffix = string.IsNullOrEmpty(where) ? string.Empty : $" (blocked {where}, red beam)";
        string msg = maxLengthMeters > 0f
            ? string.Format(CultureInfo.InvariantCulture,
                "No path to a road within {0:F0} m{1}. Start closer to a road.",
                maxLengthMeters, suffix)
            : $"No path to a road{suffix}. Start closer to one.";
        return new(RoadExtensionRefusalCode.CannotConnectToNetwork, msg, at, dist, dir);
    }

    public static RoadExtensionRefusal AlreadyConnected(Vector2? at = null) =>
        new(RoadExtensionRefusalCode.AlreadyConnected,
            "A road already runs here.",
            at);

    public static RoadExtensionRefusal ExceedsMaxLength(float plannedMeters, float maxMeters, Vector2? at = null) =>
        new(RoadExtensionRefusalCode.ExceedsMaxLength,
            string.Format(CultureInfo.InvariantCulture,
                "This road is {0:F0} m long, and the longest allowed is {1:F0} m. Build it in parts.",
                plannedMeters, maxMeters),
            at);

    public static RoadExtensionRefusal ExceedsChainDepth(float distanceFromGenerated, float maxChainDepth, Vector2 referencePoint, Vector2? at = null)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string hint = string.IsNullOrEmpty(where) ? string.Empty : $" ({where})";
        return new(RoadExtensionRefusalCode.ExceedsChainDepth,
            string.Format(CultureInfo.InvariantCulture,
                "Too far from the old roads ({0:F0} m, at most {1:F0} m){2}.",
                distanceFromGenerated, maxChainDepth, hint),
            at, dist, dir);
    }

    /// <summary>Said where the next stake would stand too close to the last one.</summary>
    public static string StakesTooClose(float leastMeters) =>
        string.Format(CultureInfo.InvariantCulture, "Too close to your last stake. Keep them {0:F0} m apart.", leastMeters);

    public static RoadExtensionRefusal TooManyGuideMarks(int maxMarks) =>
        new(RoadExtensionRefusalCode.TooManyGuideMarks,
            string.Format(CultureInfo.InvariantCulture,
                "A road takes at most {0} survey stakes. Build this one, or undo a stake.",
                maxMarks));

    public static RoadExtensionRefusal TooSteep(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where} (red beam)";
        return new(RoadExtensionRefusalCode.TooSteep,
            $"The slope is too steep {loc}.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal EarthworkTooDeep(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where} (red beam)";
        return new(RoadExtensionRefusalCode.EarthworkTooDeep,
            $"The land is too rough to shape {loc}.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal WaterOrBridgeLimit(float spanMeters, float maxSpanMeters, Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? string.Empty : $" {where} (red beam)";
        if (spanMeters > 0f && maxSpanMeters > 0f)
        {
            return new(RoadExtensionRefusalCode.WaterOrBridgeLimit,
                string.Format(CultureInfo.InvariantCulture,
                    "The water{0} is too wide to bridge ({1:F0} m, at most {2:F0} m). Go around it, or cross where it is narrower.",
                    loc, spanMeters, maxSpanMeters),
                at, dist, dir);
        }
        return new(RoadExtensionRefusalCode.WaterOrBridgeLimit,
            $"No bridge will stand over the water{loc}. Go around it, or cross where it is narrower.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal ForeignBuildOrWard(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where} (red beam)";
        return new(RoadExtensionRefusalCode.ForeignBuildOrWard,
            $"Another player's buildings or ward stand in the way {loc}. Go around them.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal OwnBuildConfirmation(Vector2 referencePoint, Vector2? at, bool useConstructionYard = false)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "nearby" : where;
        string action = useConstructionYard
            ? "Move a stake, or place the Construction Yard again to confirm."
            : "Move a stake or confirm again to pave nearby.";
        return new(RoadExtensionRefusalCode.OwnBuildConfirmation,
            $"The road runs close to your own buildings {loc}. {action}",
            at, dist, dir);
    }

    public static RoadExtensionRefusal ProtectedLandmark(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "nearby" : $"{where} (red beam)";
        return new(RoadExtensionRefusalCode.ProtectedLandmark,
            $"Too close to sacred ground {loc}. Keep the road clear of it.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal QuotaPlayerExceeded(float usedMeters, float capMeters, float neededMeters) =>
        new(RoadExtensionRefusalCode.QuotaPlayerExceeded,
            string.Format(CultureInfo.InvariantCulture,
                "You have built {0:F0} of the {1:F0} m of road allowed you. This road needs {2:F0} m.",
                usedMeters, capMeters, neededMeters));

    public static RoadExtensionRefusal QuotaIslandExceeded(float usedMeters, float capMeters, float neededMeters) =>
        new(RoadExtensionRefusalCode.QuotaIslandExceeded,
            string.Format(CultureInfo.InvariantCulture,
                "Players have built {0:F0} of the {1:F0} m of road allowed on this island. This road needs {2:F0} m.",
                usedMeters, capMeters, neededMeters));

    public static RoadExtensionRefusal CooldownActive(int remainingSeconds)
    {
        string timeText = remainingSeconds >= 90
            ? string.Format(CultureInfo.InvariantCulture, "{0:F0} min", Math.Ceiling(remainingSeconds / 60.0))
            : string.Format(CultureInfo.InvariantCulture, "{0} s", Math.Max(1, remainingSeconds));
        return new(RoadExtensionRefusalCode.CooldownActive,
            $"Your builders need rest. They can start the next road in {timeText}.");
    }

    public static RoadExtensionRefusal InsufficientMaterials(string missingSummary) =>
        new(RoadExtensionRefusalCode.InsufficientMaterials,
            $"Missing materials: {missingSummary}. Add them to the Construction Yard.");

    public static RoadExtensionRefusal NeedsConstructionYard() =>
        new(RoadExtensionRefusalCode.InsufficientMaterials,
            "Place a Construction Yard by the planned road, and build the road from it.");

    public static RoadExtensionRefusal CraftingStationRequired() =>
        new(RoadExtensionRefusalCode.CraftingStationRequired,
            $"Requires a nearby {FormatStationName(PlayerRoadSettings.RequiredCraftingStationPrefab)} to survey and build player roads.");

    public static RoadExtensionRefusal NetworkChanged() =>
        new(RoadExtensionRefusalCode.NetworkChanged,
            "The roads have changed. Scouting the path again...");

    public static RoadExtensionRefusal ServerBusy() =>
        new(RoadExtensionRefusalCode.ServerBusy,
            "Another road is being built right now. Try again in a moment.");

    public static RoadExtensionRefusal PathVerificationFailed(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? string.Empty : $" {where} (red beam)";
        return new(RoadExtensionRefusalCode.PathVerificationFailed,
            $"This road cannot be built as planned{loc}. Move a stake and try again.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal AuthorizerRefused(string reason, Vector2? at = null) =>
        new(RoadExtensionRefusalCode.AuthorizerRefused,
            string.IsNullOrWhiteSpace(reason) ? "You are not permitted to build a road here." : reason.Trim(),
            at);

    /// <summary>Why no road stands at <paramref name="at"/>, ground the search does not walk (RoadWater.Walked): dry land in a
    /// river's course, or ground at the water.</summary>
    internal static RoadExtensionRefusal NotWalked(WorldGenerator world, Vector2 referencePoint, Vector2 at)
    {
        if (!RoadWater.IsRiver(world, at) || RoadWater.Ground(world, at) < RoadWater.ShallowLine) return UnderWater(referencePoint, at);
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? string.Empty : $" {where}";
        return new(RoadExtensionRefusalCode.UnderWater,
            $"The ground{loc} lies in a river's course. Move away from the river.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal UnderWater(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? string.Empty : $" {where}";
        return new(RoadExtensionRefusalCode.UnderWater,
            $"The ground{loc} lies too close to the water. Go higher up.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal OutOfWorld() =>
        new(RoadExtensionRefusalCode.OutOfWorld,
            "Too close to the edge of the world.");

    public static RoadExtensionRefusal SearchBudgetExceeded(Vector2 referencePoint, Vector2? at = null)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? string.Empty : $" near {where}";
        return new(RoadExtensionRefusalCode.SearchBudgetExceeded,
            $"No path found{loc}. Place a stake on easier ground on the way.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal InvalidPath() =>
        new(RoadExtensionRefusalCode.InvalidPath,
            "This route does not hold together. Move a stake and try again.");

    /// <summary>
    /// Translates any raw internal planner refusal string (from <see cref="RoadSpatialGrid.LastRefusal"/>,
    /// <see cref="RoadNetworkGenerator"/>, or <see cref="ManualRoads"/>) into a plain-English
    /// <see cref="RoadExtensionRefusal"/> with compass direction and rounded distance, never leaking coordinates.
    /// </summary>
    public static RoadExtensionRefusal TranslatePlannerRefusal(
        string? rawReason,
        Vector2? refusalPoint,
        Vector2 referencePoint,
        float maxBridgeSpan = RoadConstants.MaxBridgeSpan,
        bool ranOutOfBudget = false)
    {
        if (ranOutOfBudget)
            return SearchBudgetExceeded(referencePoint, refusalPoint);

        string lower = (rawReason ?? string.Empty).ToLowerInvariant();
        if (lower.Contains("could not be read"))
            return AuthorizerRefused(rawReason!.Trim());
        if (lower.Contains("changed while") || lower.Contains("network moved"))
            return NetworkChanged();
        if (lower.Contains("staged") || lower.Contains("background road generation"))
            return IslandStaging(refusalPoint);
        if (lower.Contains("no road network"))
            return NoNetworkOnIsland(refusalPoint);
        if (lower.Contains("location") || lower.Contains("poi") || lower.Contains("footprint") || lower.Contains("landmark"))
            return ProtectedLandmark(referencePoint, refusalPoint);
        if (lower.Contains("ward") || lower.Contains("player") || lower.Contains("protected zone") || lower.Contains("changed zone"))
            return ForeignBuildOrWard(referencePoint, refusalPoint);
        if (lower.Contains("bridge") || lower.Contains("water") || lower.Contains("river") || lower.Contains("ford")
            || lower.Contains("wet") || lower.Contains("viaduct") || lower.Contains("crossing") || lower.Contains("channel")
            || lower.Contains("pier") || lower.Contains("deck") || lower.Contains("kit") || lower.Contains("span"))
            return WaterOrBridgeLimit(0f, maxBridgeSpan, referencePoint, refusalPoint);
        if (lower.Contains("earthwork") || lower.Contains("deep cut") || lower.Contains("deep fill") || lower.Contains("cut too")
            || lower.Contains("fill too") || lower.Contains("trench") || lower.Contains("ridge") || lower.Contains("batter"))
            return EarthworkTooDeep(referencePoint, refusalPoint);
        if (lower.Contains("grade") || lower.Contains("steep") || lower.Contains("stair") || lower.Contains("switchback") || lower.Contains("turn") || lower.Contains("pitch") || lower.Contains("climb") || lower.Contains("landing"))
            return TooSteep(referencePoint, refusalPoint);
        if (lower.Contains("edge of the world") || lower.Contains("outside the world"))
            return OutOfWorld();

        return PathVerificationFailed(referencePoint, refusalPoint);
    }

    private static string FormatStationName(string prefabName)
    {
        if (string.IsNullOrWhiteSpace(prefabName)) return "crafting station";
        string cleaned = prefabName.Trim();
        if (cleaned.StartsWith("piece_", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned.Substring("piece_".Length);
        cleaned = cleaned.Replace('_', ' ');
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(cleaned.ToLowerInvariant());
    }
}
