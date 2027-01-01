using System;
using System.Globalization;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Structured planner/generator refusal kind carried from the refusal source into <see cref="RoadExtensionMessages.TranslatePlannerRefusal"/> without parsing English text.</summary>
public enum PlannerRefusalKind
{
    Unknown = 0,
    TooSteep,
    EarthworkTooDeep,
    FillsARiver,
    WaterOrBridgeLimit,
    AnotherRoadInTheWay,
    ProtectedLandmark,
    ProtectedZone,
    ForeignBuildOrWard,
    OutOfWorld,
    NetworkChanged,
    IslandStaging,
    NoNetworkOnIsland,
    ServerBusy,
    NetworkNotReady,
    AuthorizerRefused,
}

/// <summary>Typed refusal thrown by <see cref="ManualRoads"/> so callers inspect <see cref="Kind"/> directly instead of parsing English exception text.</summary>
internal sealed class RoadRefusalException : InvalidOperationException
{
    internal PlannerRefusalKind Kind { get; }
    internal RoadRefusalException(PlannerRefusalKind kind, string message) : base(message) => Kind = kind;
}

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
    TooManyGuideMarks,
    TooSteep,
    EarthworkTooDeep,
    WaterOrBridgeLimit,
    ForeignBuildOrWard,
    OwnBuildConfirmation,
    ProtectedLandmark,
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
    AnotherRoadInTheWay,
    /// <summary>The Construction Yard's place, not the road.</summary>
    YardNotPlaced,
    /// <summary>Ground the road network leaves untouched (pre-network terrain edits or excluded zones, not another player's build/ward).</summary>
    ProtectedZone,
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
    string CompassDirection = "")
{
    /// <summary>What heads it on the survey's panel, where it says more than its code (<see cref="RoadExtensionMessages.Headline"/>).</summary>
    internal string Title { get; init; } = "";

    /// <summary>The message under that headline, where the whole one would say it again.</summary>
    internal string Under { get; init; } = "";
}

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

    internal static string WherePhrase(Vector2 referencePoint, Vector2? at, out float roundedDistance, out string direction, out bool isRightHere, bool capAtBeam = true)
    {
        isRightHere = false;
        if (!at.HasValue)
        {
            roundedDistance = 0f;
            direction = string.Empty;
            return string.Empty;
        }
        CompassFrom(referencePoint, at.Value, out roundedDistance, out direction);
        if (roundedDistance <= 0f || string.IsNullOrEmpty(direction))
        {
            isRightHere = true;
            return "right here";
        }
        if (capAtBeam && roundedDistance > RefusalBeam.ShownTo) return "partway here";
        return string.Format(CultureInfo.InvariantCulture, "{0:F0} m {1}", roundedDistance, direction);
    }

    private static string WherePhrase(Vector2 referencePoint, Vector2? at, out float roundedDistance, out string direction) =>
        WherePhrase(referencePoint, at, out roundedDistance, out direction, out _, capAtBeam: true);

    /// <summary>The beam at the spot, spoken of only where one stands (<see cref="RefusalBeam"/>).</summary>
    private static string BeamPhrase(float distance) => RefusalBeam.Marks(distance) ? ", at the red light" : string.Empty;

    /// <summary>Where the spot is as a sentence of its own, under a headline that says what is there: <paramref name="thing"/>, "The slope is", tells it again.
    /// None without a spot.</summary>
    private static string Spot(string thing, string where, float? beamAt) =>
        where.Length == 0 ? "" : $"{thing} {where}{(beamAt is { } away ? BeamPhrase(away) : "")}. ";

    /// <summary>The longest headline the survey's panel holds, in characters.</summary>
    internal const int HeadlineAtMost = 26;

    private const string Barred = "The way is barred", ByTheRiver = "Too close to the river";

    /// <summary>What heads a refusal on the survey's panel, over what is <see cref="Said"/> of it.</summary>
    internal static string Headline(RoadExtensionRefusal? refusal) => refusal is { Title.Length: > 0 } ? refusal.Title : refusal?.Code switch
    {
        RoadExtensionRefusalCode.ExceedsMaxLength => "Road too long",
        RoadExtensionRefusalCode.CannotConnectToNetwork or RoadExtensionRefusalCode.TooFarFromRoadAnchor => "No way to a road",
        RoadExtensionRefusalCode.NoNetworkOnIsland => "No roads on this island",
        RoadExtensionRefusalCode.TooSteep => "Too steep",
        RoadExtensionRefusalCode.EarthworkTooDeep => "Ground too rough",
        RoadExtensionRefusalCode.WaterOrBridgeLimit => "No place for a bridge",
        RoadExtensionRefusalCode.UnderWater => "Under water",
        RoadExtensionRefusalCode.ForeignBuildOrWard => "Someone else's land",
        RoadExtensionRefusalCode.ProtectedZone => "Untouched ground",
        RoadExtensionRefusalCode.OwnBuildConfirmation => "Close to your buildings",
        RoadExtensionRefusalCode.ProtectedLandmark => "Sacred ground",
        RoadExtensionRefusalCode.AnotherRoadInTheWay => "Another road in the way",
        RoadExtensionRefusalCode.YardNotPlaced => "No place for road supplies",
        RoadExtensionRefusalCode.AlreadyConnected => "Already a road here",
        RoadExtensionRefusalCode.TooManyGuideMarks => "Too many stakes",
        RoadExtensionRefusalCode.CraftingStationRequired => NoStationNear(PlayerRoadSettings.RequiredCraftingStationPrefab),
        _ => Barred,
    };

    /// <summary>With the station's own name, where that is short enough.</summary>
    internal static string NoStationNear(string prefab)
    {
        string named = $"No {FormatStationName(prefab)} nearby";
        return named.Length <= HeadlineAtMost ? named : "No workplace nearby";
    }

    /// <summary>Whether a road is refused for another reason than itself: it stands as staked, to be built later or from another stake.</summary>
    internal static bool IsNotOfTheRoad(RoadExtensionRefusalCode code) => code is RoadExtensionRefusalCode.YardNotPlaced
        or RoadExtensionRefusalCode.CraftingStationRequired or RoadExtensionRefusalCode.ServerBusy or RoadExtensionRefusalCode.NetworkNotReady
        or RoadExtensionRefusalCode.IslandStaging;

    internal const string YardOnOthersLand = "A ward or another player's buildings are too close for Road Supplies.";
    internal const string YardOnProtectedLand = "This ground is left as it was, so Road Supplies cannot stand here.";
    internal const string YardBlockedByWard = "A ward prevents using these Road Supplies.";
    internal const string RoadNoLongerBuildable = "This road can no longer be built.";
    internal static string YardInvalidNotice(string reason) =>
        $"{RoadNoLongerBuildable} {reason} Tear down Road Supplies with a Hoe or Hammer to recover your materials.";

    /// <summary>The road may do, and its Construction Yard was not placed: <paramref name="why"/>.</summary>
    internal static RoadExtensionRefusal YardNotPlaced(string why) => new(RoadExtensionRefusalCode.YardNotPlaced, why);

    public static RoadExtensionRefusal Disabled() =>
        new(RoadExtensionRefusalCode.Disabled,
            "Building roads is disabled on this server.");

    public static RoadExtensionRefusal NetworkNotReady() =>
        new(RoadExtensionRefusalCode.NetworkNotReady,
            "The roads of this world are not ready yet. Try again in a moment.");

    public static RoadExtensionRefusal NoNetworkOnIsland(Vector2? at = null) =>
        new(RoadExtensionRefusalCode.NoNetworkOnIsland,
            "This island has no roads. A new road must start from an old one.",
            at) { Under = "A new road must start from an old one." };

    public static RoadExtensionRefusal IslandStaging(Vector2? at = null) =>
        new(RoadExtensionRefusalCode.IslandStaging,
            "Roads on this island are still being generated in the background. Try again once this island finishes.",
            at);

    public static RoadExtensionRefusal TooFarFromRoadAnchor(float snapRadiusMeters, Vector2 referencePoint, Vector2? at = null) =>
        new(RoadExtensionRefusalCode.TooFarFromRoadAnchor,
            string.Format(CultureInfo.InvariantCulture,
                "Start mark must be within {0:F0} m of an existing road.",
                snapRadiusMeters),
            at);

    public static RoadExtensionRefusal CannotConnectToNetwork(float maxLengthMeters, Vector2 referencePoint, Vector2? at = null)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string suffix = string.IsNullOrEmpty(where) ? string.Empty : $" (blocked {where}{BeamPhrase(dist)})";
        string msg = maxLengthMeters > 0f
            ? string.Format(CultureInfo.InvariantCulture,
                "No path to a road within {0:F0} m{1}. Start closer to a road.",
                maxLengthMeters, suffix)
            : $"No path to a road{suffix}. Start closer to one.";
        string under = maxLengthMeters > 0f
            ? string.Format(CultureInfo.InvariantCulture, "There is none within {0:F0} m{1}. Start closer to a road.", maxLengthMeters, suffix)
            : suffix.Length > 0 ? $"The way is blocked {where}{BeamPhrase(dist)}. Start closer to a road." : "Start closer to a road.";
        return new(RoadExtensionRefusalCode.CannotConnectToNetwork, msg, at, dist, dir) { Under = under };
    }

    public static RoadExtensionRefusal AlreadyConnected(Vector2? at = null) =>
        new(RoadExtensionRefusalCode.AlreadyConnected,
            "A road already runs here.",
            at) { Under = "Lead the new road farther away from it." };

    public static RoadExtensionRefusal ExceedsMaxLength(float plannedMeters, float maxMeters, Vector2? at = null) =>
        new(RoadExtensionRefusalCode.ExceedsMaxLength,
            string.Format(CultureInfo.InvariantCulture,
                "This road is {0:F0} m long, and the longest allowed is {1:F0} m. Build it in parts.",
                plannedMeters, maxMeters),
            at)
        {
            Under = string.Format(CultureInfo.InvariantCulture, "It would be {0:F0} m, and the longest allowed is {1:F0} m. Build it in parts.", plannedMeters, maxMeters),
        };

    /// <summary>Said where a road found later took the place of the one shown (PlayerRoadCost.IsBetter): what it saves, and
    /// what a shorter one takes to build where that is more.</summary>
    internal static string BetterWay(PlayerRoadCostBreakdown cost, float meters, PlayerRoadCostBreakdown shownCost, float shownMeters) =>
        meters <= shownMeters - PlayerRoadCost.AsLongMeters
            ? string.Format(CultureInfo.InvariantCulture, "A shorter way was found: {0:F0} m instead of {1:F0} m.", meters, shownMeters)
                + (cost.Effort > shownCost.Effort && !cost.IsFree && !shownCost.IsFree ? $" It takes {cost.FormatSummary()} instead of {shownCost.FormatSummary()}." : "")
        : cost.Effort < shownCost.Effort && !cost.IsFree && !shownCost.IsFree ? $"A cheaper way was found: {cost.FormatSummary()} instead of {shownCost.FormatSummary()}."
        : "An easier way was found.";

    /// <summary>Said while a refused road's way is still looked for: the headline, and what the player may do. <paramref name="closer"/>: every
    /// way was tried and is tried again on the finer grid (PlayerRoadClientPlanner.CloserCell).</summary>
    internal static (string Title, string Hint) LookingOn(bool closer) => closer
        ? ("Looking closer...", "No way was found yet. A closer look at the ground can take a minute. Wait, or try another spot.")
        : ("Seeking another way...", "Wait a moment, or try another spot.");

    /// <summary>What the survey says of a refusal, <paramref name="headed"/> under its <see cref="Headline"/> and saying nothing
    /// of that again: its message, and one line more at most, where the message leaves something to say. A spot past
    /// where the player sees (<see cref="RefusalBeam.ShownTo"/>): what to do first. Else, with <paramref name="everyWayTried"/>, that none is left to
    /// wait for, where it is what lies on the way that bars it.</summary>
    internal static string Said(RoadExtensionRefusal refusal, bool everyWayTried, bool headed)
    {
        string message = headed && refusal.Under.Length > 0 ? refusal.Under : refusal.Message;
        RoadExtensionRefusalCode by = refusal.Code;
        bool saysFirst = by is RoadExtensionRefusalCode.CannotConnectToNetwork or RoadExtensionRefusalCode.SearchBudgetExceeded
            or RoadExtensionRefusalCode.OwnBuildConfirmation;
        if (refusal.DistanceMeters > RefusalBeam.ShownTo && !saysFirst)
            return message + "\nPlace a survey stake nearer a road first, and go on from there.";
        bool onTheWay = by is RoadExtensionRefusalCode.CannotConnectToNetwork or RoadExtensionRefusalCode.SearchBudgetExceeded
            or RoadExtensionRefusalCode.TooSteep or RoadExtensionRefusalCode.EarthworkTooDeep or RoadExtensionRefusalCode.WaterOrBridgeLimit
            or RoadExtensionRefusalCode.ForeignBuildOrWard or RoadExtensionRefusalCode.ProtectedZone or RoadExtensionRefusalCode.ProtectedLandmark
            or RoadExtensionRefusalCode.AnotherRoadInTheWay or RoadExtensionRefusalCode.PathVerificationFailed;
        return everyWayTried && onTheWay ? message + "\nEvery way to here was tried." : message;
    }

    /// <summary>Said of the places near a refused spot that a road goes to (<see cref="NearbySpots"/>).</summary>
    internal static string Nearby(int found) => found switch { 0 => string.Empty, 1 => "A road can reach the green light.", _ => "A road can reach the green lights." };

    /// <summary>Said where the next stake would stand too close to the last one.</summary>
    public static string StakesTooClose(float leastMeters) =>
        "Too close to your last stake. " + StakesApart(leastMeters);

    /// <summary>The same under its headline.</summary>
    internal static string StakesApart(float leastMeters) => string.Format(CultureInfo.InvariantCulture, "Keep the stakes {0:F0} m apart.", leastMeters);

    internal const string StakesTooCloseHeadline = "Too close to last stake";

    public static RoadExtensionRefusal TooManyGuideMarks(int maxMarks) =>
        new(RoadExtensionRefusalCode.TooManyGuideMarks,
            string.Format(CultureInfo.InvariantCulture,
                "A road takes at most {0} survey stakes. Build this one, or remove a stake.",
                maxMarks))
        {
            Under = string.Format(CultureInfo.InvariantCulture, "A road takes at most {0}. Build this one, or remove a stake.", maxMarks),
        };

    public static RoadExtensionRefusal TooSteep(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where}{BeamPhrase(dist)}";
        return new(RoadExtensionRefusalCode.TooSteep,
            $"The slope is too steep {loc}. Lead the road around it.",
            at, dist, dir) { Under = where.Length == 0 ? "Lead the road around the slope." : Spot("The slope is", where, dist) + "Lead the road around it." };
    }

    public static RoadExtensionRefusal EarthworkTooDeep(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where}{BeamPhrase(dist)}";
        return new(RoadExtensionRefusalCode.EarthworkTooDeep,
            $"The land is too rough to shape {loc}. Lead the road around it.",
            at, dist, dir) { Under = where.Length == 0 ? "Lead the road over smoother ground." : Spot("The rough ground is", where, dist) + "Lead the road around it." };
    }

    public static RoadExtensionRefusal WaterOrBridgeLimit(float spanMeters, float maxSpanMeters, Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? string.Empty : $" {where}{BeamPhrase(dist)}";
        if (spanMeters > 0f && maxSpanMeters > 0f)
        {
            return new(RoadExtensionRefusalCode.WaterOrBridgeLimit,
                string.Format(CultureInfo.InvariantCulture,
                    "The water{0} is too wide to bridge ({1:F0} m, at most {2:F0} m). Go around it, or cross where it is narrower.",
                    loc, spanMeters, maxSpanMeters),
                at, dist, dir)
            {
                Title = "Water too wide",
                Under = Spot("The water is", where, dist) + string.Format(CultureInfo.InvariantCulture,
                    "It is {0:F0} m across, and {1:F0} m is the most. Go around it, or cross where it is narrower.", spanMeters, maxSpanMeters),
            };
        }
        return new(RoadExtensionRefusalCode.WaterOrBridgeLimit,
            $"No bridge will stand over the water{loc}. Go around it, or cross where it is narrower.",
            at, dist, dir) { Under = Spot("The water is", where, dist) + "Go around the water, or cross where it is narrower." };
    }

    private static RoadExtensionRefusal FillsARiver(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where}{BeamPhrase(dist)}";
        return new(RoadExtensionRefusalCode.EarthworkTooDeep,
            $"The road would fill the river {loc}. Keep it farther from the water.",
            at, dist, dir) { Title = ByTheRiver };
    }

    /// <summary>What a path is refused with where a snapshot blocks it (PlayerRoadSnapshot.BlocksSegment, BlocksPoint).</summary>
    internal static RoadExtensionRefusal Blocked(RoadExtensionRefusalCode by, Vector2 reference, Vector2? hit) => by switch
    {
        RoadExtensionRefusalCode.ProtectedLandmark => ProtectedLandmark(reference, hit),
        RoadExtensionRefusalCode.ProtectedZone => ProtectedZone(reference, hit),
        _ => ForeignBuildOrWard(reference, hit),
    };

    public static RoadExtensionRefusal ProtectedZone(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where}{BeamPhrase(dist)}";
        return new(RoadExtensionRefusalCode.ProtectedZone,
            $"This ground is left as it was {loc}. Lead the road around it.",
            at, dist, dir)
        {
            Under = where.Length == 0
                ? "This land is left as it was. Lead the road around it."
                : Spot("That land is", where, dist) + "Lead the road around it.",
        };
    }

    public static RoadExtensionRefusal ForeignBuildOrWard(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where}{BeamPhrase(dist)}";
        return new(RoadExtensionRefusalCode.ForeignBuildOrWard,
            $"A ward or another player's buildings stand in the way {loc}. Go around them.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal OwnBuildConfirmation(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "nearby" : where;
        const string action = "Lead the road another way, or press again to go on.";
        return new(RoadExtensionRefusalCode.OwnBuildConfirmation,
            $"The road runs close to your own buildings {loc}. {action}",
            at, dist, dir) { Under = Spot("They are", where, null) + action };
    }

    public static RoadExtensionRefusal ProtectedLandmark(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "nearby" : $"{where}{BeamPhrase(dist)}";
        return new(RoadExtensionRefusalCode.ProtectedLandmark,
            $"Too close to sacred ground {loc}. Keep the road clear of it.",
            at, dist, dir) { Under = Spot("It is", where, dist) + "Keep the road clear of it." };
    }

    /// <summary>A road that would cross, spoil or stand on a road, bridge or staircase laid before it.</summary>
    public static RoadExtensionRefusal AnotherRoadInTheWay(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? "along this route" : $"{where}{BeamPhrase(dist)}";
        return new(RoadExtensionRefusalCode.AnotherRoadInTheWay,
            $"Another road is in the way {loc}. Lead this one around it, or start it from there.",
            at, dist, dir) { Under = Spot("That road is", where, dist) + "Lead this one around it, or start it from there." };
    }

    public static RoadExtensionRefusal InsufficientMaterials(string missingSummary) =>
        new(RoadExtensionRefusalCode.InsufficientMaterials,
            $"Missing materials: {missingSummary}. Add them to Road Supplies.");

    public static RoadExtensionRefusal NeedsConstructionYard() =>
        new(RoadExtensionRefusalCode.InsufficientMaterials,
            "Set up Road Supplies at the last survey stake, then build the road from the crane.");

    public static RoadExtensionRefusal CraftingStationRequired() =>
        new(RoadExtensionRefusalCode.CraftingStationRequired,
            $"Requires a nearby {FormatStationName(PlayerRoadSettings.RequiredCraftingStationPrefab)} to set up Road Supplies.")
        {
            Under = "Build near a Stonecutter.",
        };

    public static RoadExtensionRefusal NetworkChanged() =>
        new(RoadExtensionRefusalCode.NetworkChanged,
            "The roads have changed. Scouting the path again...");

    public static RoadExtensionRefusal ServerBusy() =>
        new(RoadExtensionRefusalCode.ServerBusy,
            "Another road is being built right now. Try again in a moment.");

    public static RoadExtensionRefusal TooManyRequests() =>
        new(RoadExtensionRefusalCode.ServerBusy,
            "Too many road requests at once. Wait a moment and try again.")
        {
            Title = "Too many requests",
        };

    /// <summary>Building failed for a fault of the mod's own, which the log tells: the road may do, and stands as staked.</summary>
    public static RoadExtensionRefusal BuildingFailed() =>
        new(RoadExtensionRefusalCode.ServerBusy,
            "The road was not built because of a fault. Your plan is kept, and the game's log says more.") { Title = "Something went wrong" };

    public static RoadExtensionRefusal PathVerificationFailed(Vector2 referencePoint, Vector2? at)
    {
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? string.Empty : $" {where}{BeamPhrase(dist)}";
        return new(RoadExtensionRefusalCode.PathVerificationFailed,
            $"This road cannot be built as planned{loc}. Try another spot.",
            at, dist, dir);
    }

    public static RoadExtensionRefusal AuthorizerRefused(string reason, Vector2? at = null) =>
        new(RoadExtensionRefusalCode.AuthorizerRefused,
            string.IsNullOrWhiteSpace(reason) ? "You are not permitted to build a road here." : reason.Trim(),
            at);

    /// <summary>Why no road stands at <paramref name="at"/>, ground the search does not walk (RoadWater.Walked): ground in a
    /// river's course too low for a road (RoadWater.River), or ground at the water.</summary>
    internal static RoadExtensionRefusal NotWalked(WorldGenerator world, Vector2 referencePoint, Vector2 at)
    {
        if (!RoadWater.InCourse(RoadWater.RiverAt(world, at)) || RoadWater.Ground(world, at) < RoadWater.ShallowLine) return UnderWater(referencePoint, at);
        string where = WherePhrase(referencePoint, at, out float dist, out string dir);
        string loc = string.IsNullOrEmpty(where) ? string.Empty : $" {where}";
        return new(RoadExtensionRefusalCode.UnderWater,
            $"The ground{loc} is too low beside the river. Step onto higher ground.",
            at, dist, dir) { Title = ByTheRiver };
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
            "Too close to the edge of the world. Build farther in.");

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
            "This route does not hold together. Try another spot.");

    /// <summary>
    /// Translates a typed <see cref="PlannerRefusalKind"/> (from <see cref="RoadNetworkGenerator.Refusal.Kind"/>,
    /// <see cref="RoadSpatialGrid.LastRefusalKind"/>, or <see cref="RoadRefusalException.Kind"/>) into a plain-English
    /// <see cref="RoadExtensionRefusal"/> with compass direction and rounded distance, never leaking coordinates.
    /// </summary>
    public static RoadExtensionRefusal TranslatePlannerRefusal(
        PlannerRefusalKind kind,
        Vector2? refusalPoint,
        Vector2 referencePoint,
        float maxBridgeSpan = RoadConstants.MaxBridgeSpan,
        bool ranOutOfBudget = false,
        string? rawDetail = null)
    {
        if (ranOutOfBudget)
            return SearchBudgetExceeded(referencePoint, refusalPoint);

        return kind switch
        {
            PlannerRefusalKind.AuthorizerRefused => AuthorizerRefused(string.IsNullOrWhiteSpace(rawDetail) ? "The road cannot be built here." : rawDetail!.Trim(), refusalPoint),
            PlannerRefusalKind.NetworkChanged => NetworkChanged(),
            PlannerRefusalKind.IslandStaging => IslandStaging(refusalPoint),
            PlannerRefusalKind.NoNetworkOnIsland => NoNetworkOnIsland(refusalPoint),
            PlannerRefusalKind.ServerBusy => ServerBusy(),
            PlannerRefusalKind.NetworkNotReady => NetworkNotReady(),
            PlannerRefusalKind.AnotherRoadInTheWay => AnotherRoadInTheWay(referencePoint, refusalPoint),
            PlannerRefusalKind.FillsARiver => FillsARiver(referencePoint, refusalPoint),
            PlannerRefusalKind.ProtectedLandmark => ProtectedLandmark(referencePoint, refusalPoint),
            PlannerRefusalKind.ProtectedZone => ProtectedZone(referencePoint, refusalPoint),
            PlannerRefusalKind.ForeignBuildOrWard => ForeignBuildOrWard(referencePoint, refusalPoint),
            PlannerRefusalKind.WaterOrBridgeLimit => WaterOrBridgeLimit(0f, maxBridgeSpan, referencePoint, refusalPoint),
            PlannerRefusalKind.EarthworkTooDeep => EarthworkTooDeep(referencePoint, refusalPoint),
            PlannerRefusalKind.TooSteep => TooSteep(referencePoint, refusalPoint),
            PlannerRefusalKind.OutOfWorld => OutOfWorld(),
            _ => PathVerificationFailed(referencePoint, refusalPoint),
        };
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
