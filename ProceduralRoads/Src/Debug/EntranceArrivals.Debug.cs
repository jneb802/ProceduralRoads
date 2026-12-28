using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

internal static partial class EntranceArrivals
{
    /// <summary>
    /// The one verdict both log lines of a destination print (<see cref="Log"/>): reached on a laid way onto an entrance's landing or
    /// its fallback landing (its rung that road's), else at its ring (the rung a laid road was kept there on), else unreached; read
    /// from what was laid and from whether the network reaches it (RoadNetworkGenerator.Reached), never from a road only planned.
    /// </summary>
    internal static string ArrivalRung(Vector2 centre, bool reached, bool laid, (int entrance, string why, string? rung) way)
    {
        if (!reached) return "unreached";
        if (laid && way.rung != null) return way.rung;
        return s_rung.TryGetValue(RoadNetworkGenerator.LocationKey(centre), out string? ring) ? ring : "ring";
    }

    /// <summary>One line per destination of <paramref name="selected"/> with entrances: reached at an entrance, at its fallback, not
    /// placed first (its entrances not aimed for), or unreached.</summary>
    public static void Log(List<(string name, Vector3 position, float radius)> selected, RoadRules rules)
    {
        foreach (var d in selected)
        {
            var centre = new Vector2(d.position.x, d.position.z);
            bool ready = PlacedLocations.TryGetReady(centre, out PlacedLocation placed);
            string? prefab = ready ? placed.Record.Prefab : LocationPrefabLevelling.PrefabAt(centre);
            // One [ARRIVAL] line per destination: the rung its road arrived on (placed first), else whether it is reached; the same
            // verdict the [ENTRANCE] line prints (ArrivalRung, from what was laid).
            bool reached = RoadNetworkGenerator.Reached(d.position, d.radius, rules, d.name);
            var key = RoadNetworkGenerator.LocationKey(centre);
            bool wasLaid = s_laid.TryGetValue(key, out var laid);
            string rungAt = !ready ? (reached ? "notplaced-reached" : "notplaced-unreached") : ArrivalRung(centre, reached, wasLaid, laid);
            Say(FormattableString.Invariant($"[ARRIVAL] {rungAt} {prefab ?? d.name} at ({centre.x:F1}, {centre.y:F1})"));
            if (!PlacedLocationShape.HasDoor(prefab)) continue;
            string at = FormattableString.Invariant($"at ({centre.x:F1}, {centre.y:F1})");
            if (!ready || placed.Entrances.Count == 0)
            {
                Say(FormattableString.Invariant($"[ENTRANCE] not placed {prefab} {at}: {(reached ? "reached" : "unreached")} as a location not placed first"));
                continue;
            }
            PlacedLocationShape? near = RoadNetworkGenerator.ReachedTarget(placed);
            int entrance = wasLaid && laid.entrance >= 0 ? laid.entrance : near is { Entrance: >= 0 } n ? n.Entrance : -1;
            if (reached && entrance >= 0)
            {
                Vector2 landing = placed.Entrances[entrance].Landing;
                string how = wasLaid && laid.entrance == entrance ? "its way onto the landing laid" : "network at its landing";
                Say(FormattableString.Invariant($"[ENTRANCE] reached {prefab} entrance {entrance} {at}: landing ({landing.x:F1}, {landing.y:F1}) at {placed.Ground(landing.x, landing.y):F2}, {how}{(wasLaid && laid.entrance == entrance && laid.why != "" ? "; refused before it: " + laid.why : "")}"));
                continue;
            }
            string why = wasLaid && laid.why != "" ? laid.why : s_failed.TryGetValue(key, out string? failed) ? failed : "no way onto an entrance planned";
            if (reached)
            {
                string onto = near != null && near.Entrance < 0 && placed.Fallback != null
                    ? FormattableString.Invariant($"its fallback landing ({near.Landing.x:F1}, {near.Landing.y:F1})")
                    : PlacedLocations.Landed(centre) ? "its fallback landing" : "its ring";
                Say(FormattableString.Invariant($"[ENTRANCE] fallback {prefab} {at}: reached at {onto}; {why}"));
            }
            else Say(FormattableString.Invariant($"[ENTRANCE] unreached {prefab} {at}: {why}"));
        }
    }

    private static void Say(string line) => ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(line);
}
