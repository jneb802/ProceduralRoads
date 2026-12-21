using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The versioned location registration and query API shared by companion mods (MWL, RoadClutter, BridgeJobs;
/// BridgeJobs plan §1 &amp; RoadClutter plan §5). Registration works on every peer; destination reach queries answer
/// on the server.
/// Bind by reflection and check <see cref="ApiVersion"/>: any change to a member's meaning or signature changes the version.
/// </summary>
public static class RoadLocationsApi
{
    /// <summary>1: initial shared road locations contract. Changes on any change of member meaning or signature.</summary>
    public const int ApiVersion = 1;

    /// <summary>The road network version (<see cref="RoadSpatialGrid.RoadNetworkVersion"/>) currently in hand.</summary>
    public static int NetworkVersion => RoadSpatialGrid.RoadNetworkVersion;

    /// <summary>Whether a road network is currently in hand on this peer.</summary>
    public static bool Ready => RoadLifecycleManager.HasNetwork;

    /// <summary>Changes whenever registrations or the loaded road network change.</summary>
    public static int Revision => unchecked(RoadNetworkGenerator.LocationRegistrationRevision + RoadSpatialGrid.RoadNetworkVersion);

    /// <summary>Registers a custom candidate location name for future road generation (versioned home of <see cref="RoadNetworkGenerator.RegisterLocation"/>).</summary>
    public static bool RegisterLocation(string locationName) => RoadNetworkGenerator.RegisterLocationInternal(locationName);

    /// <summary>Unregisters a previously registered custom location name.</summary>
    public static bool UnregisterLocation(string locationName) => RoadNetworkGenerator.UnregisterLocationInternal(locationName);

    /// <summary>Registers a location name as required for road generation (protected past the island destination quota).</summary>
    public static bool RegisterRequiredLocation(string locationName) => RoadNetworkGenerator.RegisterRequiredLocationInternal(locationName);

    /// <summary>Unregisters a previously registered required location name.</summary>
    public static bool UnregisterRequiredLocation(string locationName) => RoadNetworkGenerator.UnregisterRequiredLocationInternal(locationName);

    /// <summary>Returns all currently registered and configured (custom + required) location names in sorted order.</summary>
    public static IList<string> GetRegisteredLocations()
    {
        IReadOnlyCollection<string> names = RoadNetworkGenerator.GetRegisteredLocations();
        var list = new List<string>(names);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>
    /// Whether roads may target <paramref name="locationName"/> under the effective rules:
    /// checks <c>NeverADestination</c> first (even custom/required cannot override it), then built-in priorities and custom/required lists.
    /// </summary>
    public static bool IsRoadLocation(string locationName)
    {
        if (string.IsNullOrWhiteSpace(locationName)) return false;
        return RoadNetworkGenerator.IsRoadLocation(locationName.Trim(), EffectiveRules());
    }

    /// <summary>Whether <paramref name="locationName"/> is a mod-registered or config-listed custom/required location.</summary>
    public static bool IsCustomLocation(string locationName)
    {
        if (string.IsNullOrWhiteSpace(locationName)) return false;
        return RoadNetworkGenerator.IsCustomLocation(locationName.Trim(), EffectiveRules());
    }

    /// <summary>Whether <paramref name="locationName"/> is required (boss altar, configured <c>RequiredLocations</c>, or mod-registered via <see cref="RegisterRequiredLocation"/>).</summary>
    public static bool IsRequiredLocation(string locationName)
    {
        if (string.IsNullOrWhiteSpace(locationName)) return false;
        return RoadNetworkGenerator.IsRequiredLocation(locationName.Trim(), EffectiveRules());
    }

    /// <summary>
    /// Server-side query: whether the current road network reached the location instance at <paramref name="center"/>
    /// with exterior radius <paramref name="exteriorRadius"/> (uses the one <see cref="RoadNetworkGenerator.Reached"/> owner).
    /// </summary>
    public static bool IsLocationReached(string locationName, Vector3 center, float exteriorRadius)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || !RoadLifecycleManager.HasNetwork) return false;
        if (exteriorRadius < 0f) return false;
        return RoadNetworkGenerator.Reached(center, exteriorRadius, EffectiveRules(), string.IsNullOrWhiteSpace(locationName) ? null : locationName.Trim());
    }

    private static RoadRules EffectiveRules() => RoadNetworkGenerator.SearchRules ?? RoadRules.FromConfig();
}
