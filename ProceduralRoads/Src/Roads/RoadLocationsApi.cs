using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The versioned location registration and query API shared by companion mods.
/// Registration works on every peer before or after generation; destination reach queries answer on the server.
/// Bind by reflection and check <see cref="ApiVersion"/>: any change to a member's meaning or signature changes the version.
/// </summary>
public static class RoadLocationsApi
{
    /// <summary>1: initial shared road locations contract. Changes on any change of member meaning or signature.</summary>
    public const int ApiVersion = 1;

    private static readonly object s_revisionGate = new();
    private static bool s_revisionInitialized;
    private static int s_lastRegistrationRevision;
    private static int s_lastNetworkVersion;
    private static int s_revision;

    /// <summary>The road network version (<see cref="RoadSpatialGrid.RoadNetworkVersion"/>) currently in hand.</summary>
    public static int NetworkVersion => RoadSpatialGrid.RoadNetworkVersion;

    /// <summary>True when a road network is currently in hand on this peer; location registration methods work even before Ready is true.</summary>
    public static bool Ready => RoadLifecycleManager.HasNetwork;

    /// <summary>Monotonic revision that advances whenever registrations or the loaded road network version change (never collides across counter pairs).</summary>
    public static int Revision
    {
        get
        {
            int reg = RoadNetworkGenerator.LocationRegistrationRevision;
            int net = RoadSpatialGrid.RoadNetworkVersion;
            lock (s_revisionGate)
            {
                if (!s_revisionInitialized)
                {
                    s_revisionInitialized = true;
                    s_lastRegistrationRevision = reg;
                    s_lastNetworkVersion = net;
                    if (reg != 0 || net != 0) s_revision = 1;
                }
                else if (reg != s_lastRegistrationRevision || net != s_lastNetworkVersion)
                {
                    s_lastRegistrationRevision = reg;
                    s_lastNetworkVersion = net;
                    s_revision++;
                }
                return s_revision;
            }
        }
    }

    /// <summary>Registers a custom candidate location name for future road generation (versioned home of <see cref="RoadNetworkGenerator.RegisterLocation"/>).</summary>
    public static bool RegisterLocation(string locationName) => RoadNetworkGenerator.RegisterLocationInternal(locationName);

    /// <summary>Unregisters a custom location name.</summary>
    public static bool UnregisterLocation(string locationName) => RoadNetworkGenerator.UnregisterLocationInternal(locationName);

    /// <summary>Registers a location name as required for road generation (protected past the island destination quota).</summary>
    public static bool RegisterRequiredLocation(string locationName) => RoadNetworkGenerator.RegisterRequiredLocationInternal(locationName);

    /// <summary>Unregisters a required location name.</summary>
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
