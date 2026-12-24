using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

public static partial class StructureEnds
{
    /// <summary>The gates' summary lines ([ENDSITE], [S5BACK]).</summary>
    internal static IEnumerable<string> GateSummary()
    {
        yield return FormattableString.Invariant($"[ENDSITE] crossings asked at their gates {SitesAsked}, with no gate at an end {SitesUnmet}, asked again after a road was stored where their landings raise roads {SitesAskedAgain}; gates near {GatesNear}, far {GatesFar}; {SiteTicks * 1.0 / System.Diagnostics.Stopwatch.Frequency:F1} s summed over threads");
        yield return FormattableString.Invariant($"[ENDSITE] far ends asked when a near gate was reached or the ends planned: {FarAsked}");
        yield return FormattableString.Invariant($"[ENDSITE] search: crossings offered from an expanded near gate {RoadPathfinder.GateOffersNow}, waiting for one {RoadPathfinder.GateOffersWaiting}; far gate states pushed {RoadPathfinder.GateLandings}");
        yield return FormattableString.Invariant($"[STAIRGATE] search: crossings offered from a near stair gate {RoadPathfinder.StairGateOffers}, far stair gate states pushed {RoadPathfinder.StairGateLandings}; on returned paths: near {RoadPathfinder.StairGateNearBought}, far {RoadPathfinder.StairGateFarBought}; build: stair-gate ends tried {StairGateEnds}, met flush {StairGateEndsMet} (up {StairGateEndsUp}); staircases off a deck's row laid {RoadStairRuns.RowStairsLaid}, refused {RoadStairRuns.RowStairsRefusedCount}");
        foreach (var kv in RoadStairRuns.RowStairsRefusedBy.OrderByDescending(k => k.Value))
            yield return FormattableString.Invariant($"[STAIRGATE]   {kv.Value} {kv.Key}");
        yield return FormattableString.Invariant($"[S5BACK] planned ends at the build {PlannedEnds}, not met by their plan {PlannedMissed}; backstop uses: planned {BackstopPlanned}, unplanned {BackstopUnplanned}");
        foreach (var kv in BackstopWhy.OrderByDescending(k => k.Value)) yield return FormattableString.Invariant($"[S5BACK]   {kv.Value} {kv.Key}");
    }

    /// <summary>Why an end was not met (roads log, debug only): the road, which end, where, the deck's height and the steps the
    /// bank takes against the most, the height the road arrives at on the path, the ground at the foot and 8, 16 and 24 m out
    /// along the road, what bounds the road's approach (the next crossing, the path's end, a stair step the search bought)
    /// and how far, and how far its ways got and why each failed.</summary>
    static partial void SayUnmet(RoadCrossing c, string which, End end, float cap, Road road, int most, string bounded)
    {
        if (!DevBuild.RoadsLog || t_movingBanks) return;
        var why = new System.Text.StringBuilder();
        if (road.Path != null)
        {
            var (path, at, step, bound, _, isStep, _, earth) = road;
            // The ground walking out along the road from the end's foot.
            string Out(float d)
            {
                float walked = Vector2.Distance(end.Meet, path[at]);
                Vector2 last = path[at];
                if (walked >= d) return FormattableString.Invariant($"{earth(Vector2.Lerp(end.Meet, path[at], d / Mathf.Max(walked, 1e-3f))):F1}");
                for (int i = at + step; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
                {
                    float seg = Vector2.Distance(last, path[i]);
                    if (walked + seg >= d) return FormattableString.Invariant($"{earth(Vector2.Lerp(last, path[i], (d - walked) / Mathf.Max(seg, 1e-3f))):F1}");
                    walked += seg;
                    last = path[i];
                }
                return "-";
            }
            int stairAt = -1;
            float boundMetres = 0f, stairMetres = 0f;
            for (int i = at + step; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step)
            {
                boundMetres += Vector2.Distance(path[i - step], path[i]);
                if (stairAt < 0 && (isStep?.Invoke(path[i - step], path[i]) ?? false)) { stairAt = i; stairMetres = boundMetres; }
            }
            int needs = Mathf.Max(0, StairLayout.WholeStairs(end.Height - t_arrival, StairLayout.RiseRounding.Up));
            why.Append(FormattableString.Invariant(
                $"; deck {end.Height:F2}, steps {end.Steps} needs {needs} most {most}, arrival {t_arrival:F2}, ground at the foot {earth(end.Meet):F1}, 8 m {Out(8f)}, 16 m {Out(16f)}, 24 m {Out(24f)}"));
            why.Append(FormattableString.Invariant($"; bound {bounded} {Math.Abs(bound - at)} points {boundMetres:F0} m out"));
            if (stairAt >= 0) why.Append(FormattableString.Invariant($", a bought stair step {Math.Abs(stairAt - at)} points {stairMetres:F0} m out"));
        }
        why.Append($"; ways failed: under the floor {t_waysUnderFloor}");
        if (t_approachFails != null) foreach (var kv in t_approachFails) why.Append($", approach {kv.Key} {kv.Value}");
        why.Append(FormattableString.Invariant($", land refused {t_landsRefused}, past the cap across {t_landsPastCap}{(t_landsRefused + t_landsPastCap > 0 ? $" (deepest {t_landsDeepest:F1} m)" : "")}{(t_landsStepCut > 0 ? $", the cut under its steps refused {t_landsStepCut}" : "")}"));
        DevBuild.Say(FormattableString.Invariant(
            $"[ENDS] road {RoadLabel ?? "(unlabelled)"}: {which} end of {c} not met at ({end.Edge.x:F1}, {end.Edge.y:F1}) height {end.MeetHeight:F2}: {t_waysOffered} way(s) offered, {t_waysReached} reached from the road, {t_waysLanded} tried to land, none within the {cap:F1} m cap{why}"));
    }
}
