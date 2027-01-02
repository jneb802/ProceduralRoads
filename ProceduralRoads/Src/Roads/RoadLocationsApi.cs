using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The versioned location registration and query API shared by companion mods.
/// Registration works on every peer before or after generation; destination reach queries answer on the server.
/// Thread rule: <see cref="NetworkVersion"/>, <see cref="Ready"/> and <see cref="Revision"/> answer on any thread; every other
/// member is main thread only and throws <see cref="InvalidOperationException"/> when called off it.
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

    /// <summary>The record <see cref="RoadRules.FromConfig"/> built for the queries, and what it was built from: the .cfg's
    /// version (<see cref="ProceduralRoadsPlugin.GenerationSettingsVersion"/>), the entries bound, and the ambient record.
    /// Main thread only.</summary>
    private static RoadRules? s_configured;
    private static int s_configuredVersion;
    private static object? s_configuredEntries;
    private static RoadRules? s_configuredAmbient;

    /// <summary>The road network version (<see cref="RoadSpatialGrid.RoadNetworkVersion"/>) currently in hand. Any thread.</summary>
    public static int NetworkVersion => RoadSpatialGrid.RoadNetworkVersion;

    /// <summary>True when a road network is currently in hand on this peer; location registration methods work even before Ready is true. Any thread.</summary>
    public static bool Ready => RoadLifecycleManager.HasNetwork;

    /// <summary>Monotonic revision that advances whenever registrations or the loaded road network version change (never collides across counter pairs). Any thread.</summary>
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

    /// <summary>Registers a custom candidate location name for future road generation (versioned home of <see cref="RoadNetworkGenerator.RegisterLocation"/>).
    /// False for an empty name. Main thread only.</summary>
    public static bool RegisterLocation(string locationName)
    {
        RequireMainThread(nameof(RegisterLocation));
        return RoadNetworkGenerator.RegisterLocationInternal(locationName);
    }

    /// <summary>Unregisters a custom location name: false when it is not registered. Main thread only.</summary>
    public static bool UnregisterLocation(string locationName)
    {
        RequireMainThread(nameof(UnregisterLocation));
        return RoadNetworkGenerator.UnregisterLocationInternal(locationName);
    }

    /// <summary>Registers a location name as required for road generation (protected past the island destination quota; a
    /// required name is a custom destination too). False for an empty name. Main thread only.</summary>
    public static bool RegisterRequiredLocation(string locationName)
    {
        RequireMainThread(nameof(RegisterRequiredLocation));
        return RoadNetworkGenerator.RegisterRequiredLocationInternal(locationName);
    }

    /// <summary>Unregisters a required location name, undoing exactly what <see cref="RegisterRequiredLocation"/> did (a name
    /// also registered with <see cref="RegisterLocation"/> stays a custom destination): false when it is not registered as
    /// required. Main thread only.</summary>
    public static bool UnregisterRequiredLocation(string locationName)
    {
        RequireMainThread(nameof(UnregisterRequiredLocation));
        return RoadNetworkGenerator.UnregisterRequiredLocationInternal(locationName);
    }

    /// <summary>Returns all currently registered and configured (custom + required) location names in sorted order. Main thread only.</summary>
    public static IList<string> GetRegisteredLocations()
    {
        RequireMainThread(nameof(GetRegisteredLocations));
        IReadOnlyCollection<string> names = RoadNetworkGenerator.GetRegisteredLocations();
        var list = new List<string>(names);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>
    /// Whether roads may target <paramref name="locationName"/> under the effective rules:
    /// checks <c>NeverADestination</c> first (even custom/required cannot override it), then built-in priorities and custom/required lists.
    /// Main thread only.
    /// </summary>
    public static bool IsRoadLocation(string locationName)
    {
        RequireMainThread(nameof(IsRoadLocation));
        if (string.IsNullOrWhiteSpace(locationName)) return false;
        return RoadNetworkGenerator.IsRoadLocation(locationName.Trim(), EffectiveRules());
    }

    /// <summary>Whether <paramref name="locationName"/> is a mod-registered or config-listed custom/required location. Main thread only.</summary>
    public static bool IsCustomLocation(string locationName)
    {
        RequireMainThread(nameof(IsCustomLocation));
        if (string.IsNullOrWhiteSpace(locationName)) return false;
        return RoadNetworkGenerator.IsCustomLocation(locationName.Trim(), EffectiveRules());
    }

    /// <summary>Whether <paramref name="locationName"/> is required (boss altar, configured <c>RequiredLocations</c>, or mod-registered
    /// via <see cref="RegisterRequiredLocation"/>). Main thread only.</summary>
    public static bool IsRequiredLocation(string locationName)
    {
        RequireMainThread(nameof(IsRequiredLocation));
        if (string.IsNullOrWhiteSpace(locationName)) return false;
        return RoadNetworkGenerator.IsRequiredLocation(locationName.Trim(), EffectiveRules());
    }

    /// <summary>
    /// Server-side query: whether the current road network reached the location instance at <paramref name="center"/>
    /// with exterior radius <paramref name="exteriorRadius"/> (uses the one <see cref="RoadNetworkGenerator.Reached"/> owner).
    /// Main thread only.
    /// </summary>
    public static bool IsLocationReached(string locationName, Vector3 center, float exteriorRadius)
    {
        RequireMainThread(nameof(IsLocationReached));
        if (!RoadLifecycleManager.HoldsTheNetwork || !RoadLifecycleManager.HasNetwork) return false;
        if (exteriorRadius < 0f) return false;
        return RoadNetworkGenerator.Reached(center, exteriorRadius, EffectiveRules(), string.IsNullOrWhiteSpace(locationName) ? null : locationName.Trim());
    }

    private static void RequireMainThread(string member)
    {
        if (!AnyThreadLog.OnMainThread)
            throw new InvalidOperationException($"RoadLocationsApi.{member} is main thread only");
    }

    /// <summary>The rules the queries read: a running search's, else the .cfg's (<see cref="RoadRules.FromConfig"/>), built once
    /// and again only when the .cfg changes (<see cref="ProceduralRoadsPlugin.GenerationSettingsVersion"/>), its entries are bound
    /// again, or the ambient record changes. Main thread.</summary>
    private static RoadRules EffectiveRules()
    {
        if (RoadNetworkGenerator.SearchRules is RoadRules search) return search;
        int version = ProceduralRoadsPlugin.GenerationSettingsVersion;
        object? entries = ProceduralRoadsPlugin.CustomLocations;
        RoadRules ambient = RoadRules.Ambient;
        if (s_configured == null || version != s_configuredVersion || !ReferenceEquals(entries, s_configuredEntries)
            || !ReferenceEquals(ambient, s_configuredAmbient))
        {
            s_configured = RoadRules.FromConfig();
            s_configuredVersion = version;
            s_configuredEntries = entries;
            s_configuredAmbient = ambient;
        }
        return s_configured;
    }
}
