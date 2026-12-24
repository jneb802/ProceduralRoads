using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// For the roads log: which landing of a location with entrances (<see cref="PlacedLocationShape.DoorLandings"/>) its road arrived
/// on, an entrance or its fallback (<see cref="PlacedLocation.Fallback"/>), and why its entrances were not reached. Written as the
/// ways onto landings are planned (<see cref="RoadNetworkGenerator.PlanEntry"/>: its <see cref="Arrival"/>, carried on the entry) and laid, read once an island's destinations are
/// counted: one <c>[ENTRANCE]</c> line per destination with entrances. Decides nothing. Any thread.
/// </summary>
internal static partial class EntranceArrivals
{
    /// <summary>By location: the entrance index its laid way arrived at (-1 its fallback), why its entrances were not reached, and
    /// the rung of the arrival ladder the road that laid it arrived on.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(float, float), (int entrance, string why, string? rung)> s_laid = new();

    /// <summary>By location: why its last way onto a landing was planned onto none of its targets.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(float, float), string> s_failed = new();

    public static void Reset()
    {
        s_laid.Clear();
        s_failed.Clear();
        s_rung.Clear();
    }

    /// <summary>The landing a way onto a placed location's landing was planned onto (<see cref="Target"/>), and why the entrances
    /// tried before it were not reached (<see cref="Before"/>): carried on the way itself, the road's entry
    /// (RoadNetworkGenerator.PlannedRoad.Entries), from where it is planned (RoadNetworkGenerator.PlanEntry) to where it is laid,
    /// generated or manual: the one record the label reads.</summary>
    internal sealed class Arrival
    {
        public readonly PlacedLocationShape Target;
        public readonly string Before;
        public Arrival(PlacedLocationShape target, string before) { Target = target; Before = before; }
    }

    /// <summary>How a target is named in the log: "entrance i", or "fallback".</summary>
    public static string Name(PlacedLocationShape target) =>
        target.Entrance >= 0 ? FormattableString.Invariant($"entrance {target.Entrance}") : target.LevelledArea ? "fallback (levelled area)" : "fallback";

    public static void Failed(PlacedLocation location, string why) => s_failed[RoadNetworkGenerator.LocationKey(location.Centre)] = why;

    /// <summary>Why the last way onto the landing of the location at <paramref name="centre"/> was planned onto none of its
    /// targets (<see cref="Failed"/>), null where none was recorded: what its [ENTRANCE] line prints.</summary>
    internal static string? FailedAt(Vector2 centre) => s_failed.TryGetValue(RoadNetworkGenerator.LocationKey(centre), out string? why) ? why : null;

    /// <summary>By location: the arrival ladder's rung a laid road's end was kept at its ring on (RoadNetworkGenerator.PlanArrival),
    /// for the log (the last laid wins).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(float, float), string> s_rung = new();

    /// <summary>The ring rung recorded at the location at <paramref name="centre"/> is gone: the end kept there was trimmed back to a
    /// junction (RoadNetworkGenerator.TrimSecondWaysIn).</summary>
    internal static void ForgetRing(Vector2 centre) => s_rung.TryRemove(RoadNetworkGenerator.LocationKey(centre), out _);

    /// <summary>A road laid with its end kept at <paramref name="location"/>'s ring on <paramref name="rung"/> (none of its ways onto a
    /// landing laid there). A road planned but not laid records nothing: the log reads what was built.</summary>
    public static void Ring(PlacedLocation location, string rung)
    {
        if (rung != "unreached") s_rung[RoadNetworkGenerator.LocationKey(location.Centre)] = rung;
    }

    /// <summary>A way onto <paramref name="location"/>'s landing laid and reaching it as built (RoadNetworkGenerator.LandedAsBuilt), as
    /// it was planned (<paramref name="arrival"/>, its entry's own record; none for a location without entrances), its road arriving
    /// on <paramref name="rung"/>.</summary>
    public static void Laid(PlacedLocation location, Arrival? arrival, string? rung = null)
    {
        if (arrival == null) return;
        var key = RoadNetworkGenerator.LocationKey(location.Centre);
        // An entrance once laid stays the location's arrival; a fallback is noted only where no entrance was.
        if (arrival.Target.Entrance >= 0 || !s_laid.TryGetValue(key, out var was) || was.entrance < 0)
            s_laid[key] = (arrival.Target.Entrance, arrival.Before, rung);
    }

    /// <summary>The entrance the way laid onto the location at <paramref name="centre"/> arrived at (-1 its fallback), if one was.</summary>
    internal static int? LaidAt(Vector2 centre) => s_laid.TryGetValue(RoadNetworkGenerator.LocationKey(centre), out var laid) ? laid.entrance : null;
}
