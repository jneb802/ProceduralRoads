using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadNetworkGenerator
{
    static partial void SayUnconnected(List<(string name, Vector3 position, float radius)> selected, RoadRules rules)
    {
        if (!DevBuild.RoadsLog) return;
        LogUnconnected(selected, rules);
        EntranceArrivals.Log(selected, rules);
    }

    static partial void SayGeneration(GenerationWork work, RoadRules rules, TimeSpan elapsed)
    {
        LogTerrainMemoCounters();
        int unconnected = m_destinationsSelected - m_destinationsConnected;
        DevBuild.Say($"  {m_carriedToEdge} road end(s) carried on from a location's ring to its edge, level with it (a location with no flat nor landing).");
        DevBuild.Say($"  {m_reachedOffLevel} destination(s) reached off level: no road could arrive level with them, so on the fallback a road ending off their level reaches them (outside the Mountains).");
        DevBuild.Say($"  {m_behindRidge} destination(s) left unserved behind a ridge: on the fallback the network in their reach ends behind ground over {RidgeRise(rules):F0} m above it and the location.");
        if (m_destinationsNotPlaced > 0)
            DevBuild.Say($"  {m_destinationsNotPlaced} destination(s) given no road: their landing turns with them and they were not placed before their roads.");
        DevBuild.Say($"{m_replacementsTried} replacement destination(s) tried for the unreached, {m_replacementsReached} reached.");
        if (unconnected > 0)
            // Attempts, not destinations: a location is offered several candidate
            // connections and every one of them can fail before it is given up
            // on, so these are larger than the number left unconnected.
            DevBuild.Say($"  {unconnected} destination(s) left unconnected after every candidate was tried: " +
                        $"{m_roadsWithNoRoute} attempt(s) found no route, " +
                        $"{m_roadsRefusedForGrade} could not be built (grade, turn room, footprint or water).");
        if (DevBuild.Timings)
        {
            List<RoadSpatialGrid.Junction> junctions;
            lock (RoadSpatialGrid.RecordGate) junctions = new List<RoadSpatialGrid.Junction>(RoadSpatialGrid.Junctions);
            if (junctions.Count > 0)
                // Where a road took another's height: the largest fills are where to look for
                // ridges (at 896,4416 a junction created a large earthwork ridge that looked bad).
                // Each stretch's pull and fill are its own extremes, each at its own point.
                DevBuild.SayTiming($"  Junctions (step {work.Rules.JunctionStep:0.##} m): {junctions.Count} stretch(es) held to a road already laid; " +
                    FormattableString.Invariant($"pulled over 2 m {junctions.Count(j => FloatBits.Abs(j.Pull) > 2f)}, over 4 m {junctions.Count(j => FloatBits.Abs(j.Pull) > 4f)}; ") +
                    FormattableString.Invariant($"fill over 2 m {junctions.Count(j => j.Fill > 2f)}, over 4 m {junctions.Count(j => j.Fill > 4f)}; ") +
                    "pulled over 2 m by location: " + string.Join(", ", junctions.Where(j => FloatBits.Abs(j.Pull) > 2f).GroupBy(j => j.Where).Select(g => $"{g.Key} {g.Count()}")) + "; " +
                    "most fill (and the stretch's greatest pull from the road's own profile): " +
                    string.Join(", ", junctions.Where(j => !float.IsNaN(j.Fill)).OrderByDescending(j => j.Fill).Take(12)
                        .Select(j => FormattableString.Invariant($"({j.FillAt.x:F0}, {j.FillAt.y:F0}) {j.Fill:+0.0;-0.0} m, pulled {j.Pull:+0.0;-0.0} at ({j.PullAt.x:F0}, {j.PullAt.y:F0})"))));
        }
        if (!m_refusalReasons.IsEmpty)
            DevBuild.Say("  Roads refused when built, by rule: " + string.Join("; ",
                System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderByDescending(m_refusalReasons, kv => kv.Value), kv => $"{kv.Value} {kv.Key}")));
        GenerationScratch.FlushAllCounters();
        if (work.Rules.EarthworkCapped)
        {
            DevBuild.Say($"  Earthwork cap {work.Rules.EarthworkCap:F0} m: {m_earthworkReroutes} road(s) re-routed round deep cuts or fills, {m_earthworkUnavoided} refused as still past it, {m_earthworkFinished} as finished (landed, levelled for a staircase or carried on) past it; {m_pullReroutes} re-routed round a stretch held over {HoldPullLimit:F0} m off its profile to a road already laid; {m_ridgeReroutes} re-routed off a trench or ridge, {m_ridgeStairs} onto stairs");
            DevBuild.Say($"  Earthwork measured across the road's width: {System.Threading.Interlocked.Read(ref s_earthworkCalls)} call(s), {System.Threading.Interlocked.Read(ref s_earthworkPoints)} point(s), {System.Threading.Interlocked.Read(ref s_earthworkFits)} writer's vertex fit(s), {System.Threading.Interlocked.Read(ref s_earthworkReads)} ground read(s), {System.Threading.Interlocked.Read(ref s_earthworkReads) - System.Threading.Interlocked.Read(ref s_earthworkKnown)} of them from the ground (the rest the 1 m lattice's, RoadStairRuns.GroundAtVertex)");
        }
        if (work.Rules.BridgeEndsToWater)
            DevBuild.Say($"  Bridge ends walked in off land above the deck: {m_offLandEnds}; deck line through the ground ({RoadCrossingDetector.DeckLineStep:0} m samples, candidates included): {RoadCrossingDetector.DeckLineWalkedIn} bridge(s) ended at the first dry ground, {RoadCrossingDetector.DeckLineRefused} refused, {RoadCrossingDetector.DeckLineSpanDropped} ford span(s) laid as another style");
        if (work.Rules.Shallows)
        {
            int sr = 0, sw = 0, ss = 0;
            lock (m_recordGate)
                foreach (var c in m_roadCrossings)
                    if (c.Shallow) { if (c.Style == FordStyle.Raise) sr++; else if (c.Style == FordStyle.Wade) sw++; else ss++; }
            DevBuild.Say($"  Shallow-water fords (pools the road walks): {sr} raised, {sw} waded, {ss} spanned");
        }
        if (work.Rules.CorridorOn)
            DevBuild.Say($"  Corridor snap (a road alongside another merges onto it, within {work.Rules.CorridorSnap:F0} m): {m_corridorSnapped} waypoint(s) moved, {m_chainsShared} chain(s) of crossings shared, candidates included; second roads at a location already served, duplicates of its way in: {m_sameSideDropped} on the same side and {m_joiningDropped} joining it straight away dropped (their other end reached too), {m_sameSideFromItsRoad} on the same side searched again from its road instead (their other end not reached), {m_sameSideFromItsRoadRefused} refused so; kept at its ring meeting the road serving it: {m_ringKeptDropped} dropped, {m_ringKeptFromItsRoad} searched again from that road, {m_ringKeptFromItsRoadRefused} refused so; kept at its ring meeting it farther: {m_ringFartherFromItsRoad} searched again from that road, {m_ringFartherKept} refused so and kept their own way in");
        if (!RoadSpatialGrid.BendFallbacks.IsEmpty)
            DevBuild.Say("  Bend rounding refused with full arcs (plans, trials included): " + string.Join(", ",
                System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderBy(RoadSpatialGrid.BendFallbacks, kv => kv.Key.Item1.ToString() + kv.Key.Item2),
                    kv => $"{(kv.Key.Item1 == RoadSpatialGrid.BendStage.Least ? "least arcs" : "corners kept")} after '{kv.Key.Item2}' {kv.Value}")));
        if (RoadSwitchbacks.JunctionRadius(work.Rules) > 0f)
            DevBuild.Say($"  Junction fillets (a road's end carried onto the road it joins, its inside corners filled to a {RoadSwitchbacks.JunctionRadius(work.Rules):F0} m curve): {m_junctionFills} junction(s)");
        // A staged run's network is whole only once its queue is empty: the survey is said then (StagedIslands.Tick).
        if (!StagedIslands.Holds) LogStairEnds(rules);
        DevBuild.Say($"  Staircase start pads (the road levelled where a staircase starts at its end, RoadEndRing.PadUnder): {RoadStairRuns.PadsAtFeet} at feet, {RoadStairRuns.PadsAtTops} at tops; not laid: "
            + (RoadStairRuns.PadsRefused.IsEmpty ? "none" : string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderBy(RoadStairRuns.PadsRefused, kv => kv.Key, StringComparer.Ordinal), kv => $"{kv.Key} {kv.Value}")))
            + $"; roads refused for a start pad dug away by its own staircase's cuts (RoadEndRing.DugAway): {PadsDugAwayRefused}");
        DevBuild.Say($"  [FINISHED] roads refused on the finished ground (FinishedRefusal): {FinishedGradeRefused} past the grade cap, {FinishedWalkRefused} a step no one walks up, {FinishedEndRefused} a structure end of their own not walked onto, {FinishedSpoilsRefused} spoiling a road or a structure end laid before them; {FinishedLaidAlreadyFailing} laid stretch(es) or end(s) already past the rules without the road (not judged); {FordEdgeRetried} waded shallow ford treatment(s) refused at a commit, {FordEdgeBuilt} road(s) then built, {FordEdgeSearchedRound} waded river ford(s) searched round");
        DevBuild.Say($"  Staircase end floors carried over by the road to the landing row next to the stair (RoadStairRuns.CarryRoadOntoStairs): {RoadStairRuns.FeetCarriedOnto} feet, {RoadStairRuns.TopsCarriedOnto} tops; ends (every lay tried) with 1/2/3/4+ floor rows {string.Join("/", RoadStairRuns.EndsByFloorRows)}, tried {RoadStairRuns.EndsTried}, carried {RoadStairRuns.EndsCarried} (one landing row kept); {RoadStairRuns.RoadOntoCalls} road(s) tried onto an end, {RoadStairRuns.RoadOntoUnplanned} refused before planning, {RoadStairRuns.CarriesReused} end(s) decided again from this generation's cache; kept (every lay tried): "
            + (RoadStairRuns.EndFloorsKept.IsEmpty ? "none" : string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderBy(RoadStairRuns.EndFloorsKept, kv => kv.Key, StringComparer.Ordinal), kv => $"{kv.Key} {kv.Value}"))));
        DevBuild.Say(FormattableString.Invariant($"  One road (RoadRide): {RoadRide.RiddenMetres:F0} m of planned road riding the network left to the road laid there, {RoadRide.CrossingsRidden} crossing(s) left to the road that built them, {RoadRide.CaughtAtCommit} ridden stretch(es) caught at the commit"));
        LogDoors();
        LogReverseLeg();
        DevBuild.Say($"  Cross-island reads (an island worker's reads that passed over a road point, ride line, staircase, crossing or viaduct another island committed; islands build as separate networks): {CrossIslandReads.Describe()}");
        DevBuild.Say($"  Structure ends met by earthwork (their landing filled over ground under the road's floor, StructureEnds.MeetEnds): {m_endEarthworks}; left from their landing pad off their line: {m_endPads}; on a landing shared with the next structure: {m_endShared}; where the road's last point stands, off their line: {m_endStands}; steps laid at them: {m_endSteps}; ends with none, one, more: {m_endFlat}/{m_endOneStep}/{m_endMoreSteps}; structures with both ends stepped, both flush, one of each (StructureEnds.Pair): {m_pairsStepped}/{m_pairsFlush}/{m_pairsOneSided}; ends met by steps up from their deck: {m_endUp}");
        DevBuild.Say($"  Staircase feet kept on the shorter flight, their road's landing raised to them (StairLayout.StairsDownTo): {RoadStairRuns.FootLandingsRaised}; roads laid again with the stair added (RoadNetworkGenerator.WithStairsAdded): planning {m_stairsAddedPlanning} ({m_stairsAddedPlanningSaved} then planned), commit {m_stairsAddedCommit} ({m_stairsAddedCommitSaved} then built)");
        DevBuild.Say($"  Roads laid again with a foot's unburied sunk step dropped (RoadNetworkGenerator.WithSunkFeetDropped): {m_sunkFeetDropped} ({m_sunkFeetDroppedSaved} then passed)");
        DevBuild.Say($"  Staircase feet carried to a crossing's end (RoadStairRuns.EndUnderFoot): {RoadStairRuns.FeetLoweredToEnds}; of them met on a stair sunk into the road under the foot (StairLayout.FootToRoad): {RoadStairRuns.FeetSunkAtEnds}, sunk stairs laid for it: {RoadStairRuns.SunkStairsLaid}");
        DevBuild.Say($"  Staircase tops met at a crest (RoadStairRuns.JoinCrest, StairLayout.JoinTops, each try): {RoadStairRuns.TopJoinsSnapped} joined by a snapped run, {RoadStairRuns.TopJoinsClipped} by a clip ({RoadStairRuns.TopJoinsAsTheyStand} as they stand, {RoadStairRuns.TopJoinsClipSunk} on a stair sunk into the top floor under it), {RoadStairRuns.TopJoinsRefused} refused; ridge meets laid back to back (searched down from the first's top): {RoadStairRuns.RidgesSnapped}");
        DevBuild.Say($"  [GEOM4M] Staircase ends met on their ring by an outer lane (RoadEndRing.LaneAside), each lay kept: {RoadStairRuns.LaneStarts} set off, {RoadStairRuns.LaneArrivals} arrived; staircases with a small-piece join (StairLayout.JoinTops, StairKit.HalfFloor): {RoadStairRuns.SmallPieceJoins}, small pieces laid: {RoadStairRuns.SmallPieces}");
        foreach (string line in StructureEnds.GateSummary()) DevBuild.Say(line);
        if (DevBuild.RoadsLog) LogUnderpasses();
        DevBuild.Say($"[ENDCUT] ways refused for their flight in a trench (StructureEnds.StepsCutFits), at the search and the build: {StructureEnds.StepsCutTrenchRefused}; ways refused for a step on a stored road (StructureEnds.StepsOnARoad) {StructureEnds.StepsOnARoadRefused}; flush ways refused for their landing on a ridge (StructureEnds.FlushEarthFits) {StructureEnds.FlushRidgeRefused}, in a trench {StructureEnds.FlushTrenchRefused}");
        DevBuild.Say($"[STAIRRIDGE] staircase rows not fitted for the ridge their walk builds (StairLayout.RidgeOnItsWalk, RoadRidges.OnAWalk) {StairLayout.RidgeRows}, for its trench {StairLayout.TrenchRows}");
        DevBuild.Say($"[ENDPRICE] at the build, each time a crossing's ends are met: ends low the up way with no step up landing (flush without the low price) {StructureEnds.LowUpRepriced}, met another way for it {StructureEnds.LowUpRepricedMoved}; ends low the down way with no step down landing {StructureEnds.LowDownRepriced}, met another way for it {StructureEnds.LowDownRepricedMoved}; pairs whose ends' own cheapest ways go down and up {StructureEnds.PairOpposite}, met another way as a pair {StructureEnds.PairOppositeMoved}; roads the planner refused at a pair's choice planned again with its next combinations {StructureEnds.PairRetried} ({StructureEnds.PairRetryPlans} plans), planned so {StructureEnds.PairRetryPlanned}; roads refused at their commit for an end not walked onto, laid again with its pair's next combinations {StructureEnds.PairRetriedFinished}, built so {StructureEnds.PairRetryFinishedBuilt}");
        DevBuild.Say($"[ENDFIXED] ways judged to a fixed point {StructureEnds.FixedJudged}, refused at the search {StructureEnds.FixedRefusedSite} and at the build {StructureEnds.FixedRefusedBuild} (past the earthwork cap); stretches the planner refused on its own, left to the build {StructureEnds.FixedPlannerRefused}");
        DevBuild.Say($"[VEND] short deck flights laid with their roads: {m_deckFlights} ({m_bridgeDeckFlights} off bridge decks)");
        DevBuild.Say($"[STAIRS] staircases onto placed Locations' landings: refused for their ends {EntryStairsEndsRefused}, refused as laid but passed with their road's end held to the foot's walk {EntryFeetHeld}");
        DevBuild.Say($"[STAIRS] support shortfalls this generation (StairSupport): {StairSupport.Unheld} walking pieces unheld, {StairSupport.ShortWalls} wall cells stopped short, {StairSupport.Fell} support pieces left out (the game's support rule would break them), {StairSupport.Weak} walking pieces held under the margin");
        DevBuild.Say(FormattableString.Invariant($"[VEND] short ends met by a flight up or down: priced in the search (StructureEnds.Priced) {StructureEnds.PricedAsked}, afresh {StructureEnds.PricedFresh}, refused afresh: not reached {StructureEnds.PricedNotReached}, off the deck {StructureEnds.PricedOffTheDeck}, in water, a location, kept ground or the deck's model {StructureEnds.PricedBlocked}, cut past the cap {StructureEnds.PricedOverCap}, climbing past the most {StructureEnds.PricedPastMost}; tried at commit (StructureEnds.ShortFlight) {StructureEnds.ShortFlightsSearched}, laid {StructureEnds.ShortFlightsLaid}, not reached {StructureEnds.ShortFlightsNotReached}, off the deck {StructureEnds.ShortFlightsOffTheDeck}, in water, a location or kept ground {StructureEnds.ShortFlightsBlocked}, cut past the cap {StructureEnds.ShortFlightsOverCap}, climbing past the most {StructureEnds.ShortFlightsPastMost}; at commit where the search's price said otherwise: priced but refused laid {StructureEnds.PricedRefusedAtCommit}, refused priced but laid {StructureEnds.RefusedPricedLaid}; lays {StructureEnds.ShortFlightTicks * 1.0 / System.Diagnostics.Stopwatch.Frequency:F1} s summed over threads"));
        if (DevBuild.RoadsLog) DevBuild.Say($"[STAIRS] staircase searches: {StairLayout.SearchCost()}");
        if (DevBuild.RoadsLog)
        {
            // Search counters (log only): every layout search by who asked, kept or not, and the retries' counts.
            foreach (string line in StairLayout.SearchTally(StairStructures.Runs)) DevBuild.Say(line);
            DevBuild.Say($"[STAIRS] search tally relays: PadsKeptRelaid {RoadStairRuns.PadsKeptRelaid}, PlainAfterPad {RoadStairRuns.PlainAfterPad}, TrenchRefused {RoadStairRuns.TrenchRefused}, KitsRelaid {RoadStairRuns.KitsRelaid}, RidgeTopsRoaded {RoadStairRuns.RidgeTopsRoaded}, FeetFacedFreely {RoadStairRuns.FeetFacedFreely}, MergesFreeSkipped {RoadStairRuns.MergesFreeSkipped}, ShapedOverCap {RoadStairRuns.ShapedOverCap}, LoneShortFlightsRefused {RoadStairRuns.LoneShortFlightsRefused}");
        }
        if (DevBuild.RoadsLog && RoadStairRuns.FoundAmongBodies is var (amongPlans, amongRows, amongLocations))
            DevBuild.Say($"[STAIRS] layouts handed out again among other bodies, the same where their searches read them: {amongPlans} road staircases, {amongRows} laid on from a row, {amongLocations} approach legs");
        if (DevBuild.RoadsLog)
            DevBuild.Say($"  Crossing ends: searched again round a crossing with an end no way of meeting reaches {m_crossingsUnmetSearchedRound} ({m_gridFallbacks} of them on a knight's heading, the site searched again on the grid's headings), refused with one past those searches {m_bridgeEndsUnmet}; viaducts: {m_viaductsLaid} Mistlands viaduct(s) laid over dry valleys (DvergrViaduct), searched again without one the built road did not allow {m_viaductsRefusedAtEnds}; bridges and spans the built road does not allow (road under the deck): searched again without one {m_builtSearchedRound}; crossings the built road does not allow, refused with one past those searches {m_builtRefused}; bridges and spans in a location their road does not go to: searched again without one {m_inLocationSearchedRound}, refused with one past those searches {m_inLocationRefused}; bridges and spans no kit stands in: searched again without one {m_noKitSearchedRound}, refused with one past those searches {m_noKitRefused}; the ground under another road's bridge or staircase: first planned changing it {m_keptClearSearched}, refused for it {m_keptClearRefused}, refused for writing ground not known under it {m_unknownGroundRefused}");
        if (DevBuild.RoadsLog)
        {
            // The kits' shares outside the Mistlands, counted over the sites: each the kit it has, or the one its first build
            // would choose among the kits installed now (BridgeStructures.KitFor).
            int rail = 0, braced = 0, stone = 0;
            List<RoadCrossing> sites;
            lock (m_recordGate) sites = BridgeLayout.DistinctSites(m_roadCrossings);
            foreach (RoadCrossing c in sites)
            {
                BridgeStructures.Kit? kit = BridgeStructures.KitFor(c, GenerationWorld, rules);
                if (kit == BridgeStructures.Kit.WoodRail) rail++;
                else if (kit == BridgeStructures.Kit.WoodBraced) braced++;
                else if (kit == BridgeStructures.Kit.Stone) stone++;
            }
            DevBuild.Say($"  Bridge kits outside the Mistlands (as first built with the kits installed now): {rail} WoodRail, {braced} WoodBraced, {stone} Stone");
        }
        DevBuild.Say($"  Seams between pieces (road, raised ford, wade) shaped as one line (plans, trials included): {m_seamsRounded} seam(s) in {m_seamGroupsRounded} group(s) rounded, {m_seamGroupsLeft} group(s) left as they met");
        if (work.Rules.Sway > 0f)
        {
            DevBuild.Say($"  Sway before crossings (searched roads through standing water, candidates included): {m_shapedFirst} shaped first, {m_shapedFirstFellBack} where the plain line was kept");
            DevBuild.Say($"  Sway (planned pieces, candidates included): kept {RoadSpatialGrid.SwayKept} ({RoadSpatialGrid.SwayKeptHeld} with it held round the stretches at fault, {RoadSpatialGrid.SwayKeptRoundCorner} with it held round a corner kept clear of a location), dropped as refused {RoadSpatialGrid.SwayRefused}, dropped for more earth {RoadSpatialGrid.SwayMoreEarth}; not swayed: plain refused too {RoadSpatialGrid.SwayPlainRefusedToo}, too short to sway {RoadSpatialGrid.SwayTooShort}, resampled with nothing to sway {RoadSpatialGrid.SwayNothingSwayed}, dropped by keep-clear {RoadSpatialGrid.SwayDroppedByKeepClear}; full sway to {RoadWiggle.Flat:P0} ground grade, {RoadWiggle.SlopeFloor:P0} of it at the {RoadGrade.Configured:P0} cap, meander fades out at {RoadPathfinder.MeanderFlat:P0}");
            DevBuild.Say($"  Sway on slopes (kept plans, over {RoadWiggle.Flat:P0} grade and more than 1 m off the plain line): {RoadSpatialGrid.SlopeSwayPlans} plan(s), metres by grade band 12-20%: {RoadSpatialGrid.SlopeSwayMillimetres[0] / 1000}, 20-28%: {RoadSpatialGrid.SlopeSwayMillimetres[1] / 1000}, over 28%: {RoadSpatialGrid.SlopeSwayMillimetres[2] / 1000}");
        }
        if (work.Rules.Pitches)
        {
            DevBuild.Say($"  Climbs too steep for their rests under the grade cap (refused, trials too): {RoadPitches.ClimbsTooSteepForRests}");
            var (pitchCount, pitchMetres, pitchLongest) = RoadPitches.Stored();
            DevBuild.Say(FormattableString.Invariant(
                $"  Last-resort pitches: {pitchCount} stored, {pitchMetres:F1} m (budget {work.Rules.PitchBudget:F0} m), longest {pitchLongest:F1} m; climbs planned with one (trials too) {RoadPitches.PitchClimbs}; destinations tried again {m_lastResortDestinations}, reached {m_lastResortReached}; viaduct ends tried again {m_viaductEndsTriedAgain}, planned {m_viaductEndsPlanned}"));
        }
        if (m_componentStitchAttempts > 0)
            DevBuild.Say($"  Component stitches: {m_componentsStitched} stitched of {m_componentStitchAttempts} candidate pair(s)");
        if (work.Rules.JunctionLanding > 0f)
            DevBuild.Say($"  Location ends on a level landing (held at the location's ground, RoadPitches.ApplyJunctionLanding): {RoadSpatialGrid.LocationLandingsStored}");
        if (DevBuild.Timings)
        {
            DevBuild.SayTiming($"  Crossing reads: {CrossingReads}");
            DevBuild.SaySearches(null);
        }
        if (DevBuild.RoadsLog) LogStairs();
        DevBuild.Say("  Staircases refused across their road: " + RoadStairRuns.AcrossCounts());
        LogSqueeze();
        LogGenerationStats(m_roadsGeneratedCount, elapsed);
    }

    /// <summary>With <see cref="DevBuild.RoadsLog"/>: every destination the network does not reach, and how its last road attempt failed.</summary>
    private static void LogUnconnected(List<(string name, Vector3 position, float radius)> selected, RoadRules rules)
    {
        foreach (var d in selected)
        {
            if (Reached(d.position, d.radius, rules, d.name)) continue;
            var key = LocationKey(new Vector2(d.position.x, d.position.z));
            string last = UnreachedWhy(d.position);
            string stairs = m_stairsFailed.TryGetValue(key, out string? st) ? $"; stairs tried: {st}" : "; stairs not tried";
            if (PlacedLocations.TryGetReady(new Vector2(d.position.x, d.position.z), out PlacedLocation placed))
                stairs += NearestToLanding(placed);
            DevBuild.Say(FormattableString.Invariant($"  unconnected: {d.name} at ({d.position.x:F0}, {d.position.z:F0}): {last}{stairs}"));
        }
    }

    /// <summary>The summary's staircase lines, with <see cref="DevBuild.RoadsLog"/>.</summary>
    internal static void LogStairs()
    {
        static string ByCount(IEnumerable<KeyValuePair<string, int>> tally) =>
            string.Join("; ", tally.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value} {kv.Key}"));
        DevBuild.Say($"  Staircases: {m_stairRuns} laid on roads; {m_stretchRetries} search(es) again with a staircase's stretch closed, " +
                    $"{m_stretchRetriesKept} of them built with stairs; " +
                    $"{m_tightTurnStairs} search(es) again with stairs open at switchback turns too close to fit, {m_tightTurnStairsBuilt} of them built with stairs; " +
                    $"{m_notLevelEnds} road(s) refused for an end not level with its location ({ReachRise:F1} m) and no approach staircase onto it; " +
                    $"{m_closeEnds} end(s) kept close to their location, within {ReachRise:F1} m of its level or short of its landing, with no approach staircase; " +
                    $"{RoadStairRuns.FeetStartedLower} started further back down their road; {RoadStairRuns.KitsRelaid} stretch(es) laid again in the kit their staircase stood in; " +
                    $"{RoadStairRuns.RidgeTopsRoaded} lay(s) again with a ridge crossed by road over its top; " +
                    $"{RoadStairRuns.RidgesToFeet} start(s) onto a location's landing refused over a ridge or trench to the foot; " +
                    $"{RoadStairRuns.ApproachesNotFacingIn} approach(es) laid not facing into their location ({RoadStairRuns.ApproachFacingReruns} searched again not facing in); " +
                    $"{RoadStairRuns.AimsBuried} aim(s) whose first stair facing in was buried, {RoadStairRuns.LaidBesideTheirAim} approach(es) laid beside such an aim along the lip; " +
                    $"{RoadStairRuns.Crests} top(s) crested onto a lip; {m_humpsLevelled} crest pair(s) planned as road across their hump (built or not); {m_loneFlightsAsRoad} lone short flight(s) planned as road on earthwork (built or not); {m_stairRoadsUnlaid} road(s) searched as a plain road after closing stretches to stairs" +
                    (m_stairFallbacks.IsEmpty ? "" : ": " + ByCount(m_stairFallbacks)));
        if (!m_locationApproaches.IsEmpty)
            DevBuild.Say("  Location approach staircases, by road end at a location: " + ByCount(m_locationApproaches));
        if (!RoadStairRuns.Rejections.IsEmpty)
            DevBuild.Say("  Staircase layouts, by what became of them: " + ByCount(RoadStairRuns.Rejections));
        // Log only (count first): the tops a mirror of the foot's first-flight rule would change (StairLayout.TopLastFlightCount).
        foreach (string line in StairLayout.TopLastFlightCount(StairStructures.Runs)) DevBuild.Say("  " + line);
        if (!RoadStairRuns.LayFailures.IsEmpty)
            DevBuild.Say("  Roads that gave up their stairs, by the staircase that stopped them: " + ByCount(RoadStairRuns.LayFailures));
    }

    /// <summary>What the terrain memo did over a whole generation: how often a
    /// fact was already held, how often the world had to be asked, and how
    /// often a slot was evicted by a different position. Evictions are the
    /// figure that says the memo is too small for the way it is being asked,
    /// which a hit rate on its own does not.</summary>
    private static void LogTerrainMemoCounters()
    {
        if (m_threadPathfinders != null)
            foreach (var finder in m_threadPathfinders.Values) finder?.FoldTerrainMemoCounters();
        long hits = RoadTerrainSamples.TotalHits, misses = RoadTerrainSamples.TotalMisses;
        long asked = hits + misses;
        if (asked == 0) return;
        DevBuild.Say($"Terrain memo: {asked} fact(s) asked, {hits} held ({100.0 * hits / asked:F1}%), " +
                     $"{misses} read from the world ({RoadTerrainSamples.TotalTerrainCalls} generator call(s)), " +
                     $"{RoadTerrainSamples.TotalReplacements} slot(s) evicted.");
        if (!DevBuild.Timings) return;
        // Info, beside the search times it is part of: in game the generator's share
        // of a search (its river cache takes a write lock on every miss) can only be
        // read here; offline it is a dump lookup and says nothing.
        double seconds = RoadTerrainSamples.TotalTerrainTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        long calls = RoadTerrainSamples.TotalTerrainCalls;
        DevBuild.SayTiming(FormattableString.Invariant($"  World generator behind the search memo: {seconds:F0} s summed over threads, ") +
                    FormattableString.Invariant($"{calls} call(s), {(calls > 0 ? seconds * 1e6 / calls : 0):F1} us each"));
    }

    /// <summary>Where the squeeze between a location and the water refused the
    /// search: one Info line, then one Debug line per location, named from the
    /// location list, busiest first.</summary>
    private static void LogSqueeze()
    {
        var hits = RoadPathfinder.SqueezeHits.ToArray();
        int steps = 0, landings = 0;
        foreach (var kv in hits) { steps += kv.Value.steps; landings += kv.Value.landings; }
        DevBuild.Say($"  Squeeze between a location and the water: refused {steps} search step(s) and {landings} crossing landing(s) beside {hits.Length} location(s)");
        int fills = 0;
        foreach (var kv in RoadPathfinder.ShoreFillCells) fills += kv.Value;
        DevBuild.Say($"  Shallows built out beside a location: the search went through {fills} cell(s) beside {RoadPathfinder.ShoreFillCells.Count} location(s)");
        var locations = ZoneSystem.instance != null ? ZoneSystem.instance.GetLocationList() : null;
        foreach (var kv in System.Linq.Enumerable.OrderByDescending(hits, h => h.Value.steps + h.Value.landings))
        {
            var c = new Vector2(kv.Key.x, kv.Key.z);
            string? name = "?";
            if (locations != null)
                foreach (var loc in locations)
                    if (Vector2.Distance(new Vector2(loc.m_position.x, loc.m_position.z), c) < 1.5f) { name = loc.m_location.m_prefab.name ?? ""; break; }
            DevBuild.Say($"Squeeze: {name} at ({kv.Key.x},{kv.Key.z}): {kv.Value.steps} step(s), {kv.Value.landings} landing(s) refused");
        }
    }

    /// <summary>Every staircase end of the network as generated, read on its finished ground (StairEnds.AuditAll): the counts,
    /// and a line for each end with no way off it or not verified. The one invariant every gate reads ("ends: N ok, M miss,
    /// K gap"; beside it "U not verified", a foot whose road is not known, StairEnds.OntoItsRoad); and
    /// beside it the network's twin ways into locations ("twins: N"). The tests and the offline tools read it; in the game nobody
    /// does and it would hold the frame for seconds, so there it is surveyed only with <see cref="DevBuild.RoadsLog"/> (road_stairs_ends
    /// reads the ends when asked).</summary>
    internal static void LogStairEnds(RoadRules rules)
    {
#if !ROADS_TESTS
        if (!DevBuild.RoadsLog) return;
#endif
        var world = GenerationWorld;
        var (lines, ok, miss, gap, unverified, unfinished) = StairEnds.AuditAll(run => StairEnds.GroundOf(world, rules), rules);
        DevBuild.Say($"  Staircase ends (StairEnds, on the finished ground): ends: {ok} ok, {miss} miss, {gap} gap, {unverified} not verified, {unfinished} unfinished; approaches laid with a bare top, no layout with a way off it: {RoadStairRuns.BareTopsKept}; merges' free layout not laid, both held ones out of budget: {RoadStairRuns.MergesFreeSkipped}");
        foreach (var (verdict, line) in lines)
            if (verdict != StairEnds.Verdict.Ok || line.Contains(" UNFINISHED: ")) DevBuild.Say("  " + line);
        // Beside it, the ways into locations (LocationWaysIn.Twins, the rule's own test over the whole network): no location has two
        // ways in arriving the same way ("twins: N", each named with its location and both ways' ends).
        var twins = LocationWaysIn.Twins();
        DevBuild.Say($"  Ways into locations (LocationWaysIn, the whole network): twins: {twins.Count}");
        foreach (var twin in twins) DevBuild.Say("  " + twin.line);
    }

    /// <summary>
    /// The roads under decks in the network as generated (log only): for each laid deck (every kit), the stored road points
    /// under it (StructureEnds.BuiltRoadNear) the one rule lets pass (BridgeStructures.PassUnder), with the deck's height over the road; one line a deck with road under it, and the totals by
    /// kit, beside the road points the build refused under a deck (BuiltRefusal, UnderALaidDeck).
    /// </summary>
    private static void LogUnderpasses()
    {
        List<LaidDeck> decks;
        lock (m_laidDecks) decks = new(m_laidDecks);
        int viaducts = 0, stones = 0, woods = 0;
        foreach (LaidDeck d in decks)
        {
            if (d.Under == null) continue;
            int points = 0;
            float least = float.PositiveInfinity, most = float.NegativeInfinity;
            foreach (var (p, h, w) in StructureEnds.BuiltRoadNear(d.Centre, d.Reach, null))
            {
                if (BridgeStructures.PassUnder(p, h, w, d.Under, out _) != BridgeStructures.Under.Under) continue;
                points++;
                least = Mathf.Min(least, d.Deck - h);
                most = Mathf.Max(most, d.Deck - h);
            }
            if (points == 0) continue;
            if (d.Under.Kit == BridgeStructures.Kit.DvergrViaduct) viaducts++; else if (d.Under.Kit == BridgeStructures.Kit.Stone) stones++; else woods++;
            RoadCrossing c = d.Crossing;
            Log.LogInfo(FormattableString.Invariant(
                $"[UNDERPASS] {d.Under.Kit} deck ({c.FromBank.x:F1}, {c.FromBank.y:F1}) -> ({c.ToBank.x:F1}, {c.ToBank.y:F1}), deck {d.Deck:F2}: {points} road point(s) under it, deck {least:F1}-{most:F1} m over the road"));
        }
        Log.LogInfo($"[UNDERPASS] decks with road under them: viaducts {viaducts}, stone bridges {stones}, wooden kits {woods}; road points refused under a deck at the build {m_underDeckRefused}");
    }

    private static void LogGenerationStats(int roadsGenerated, TimeSpan elapsed)
    {
        DevBuild.Say("=== Road Generation Summary ===");
        DevBuild.Say($"  Roads generated: {roadsGenerated}");
        DevBuild.Say($"  Stored road-point records: {RoadSpatialGrid.StoredPointRecords}");
        DevBuild.Say($"  Committed planned-path length: {RoadSpatialGrid.Statistics.LengthText()}");
        DevBuild.Say($"  Grid cells with roads: {RoadSpatialGrid.GridCellsWithRoads}");

        if (roadsGenerated > 0)
        {
            DevBuild.Say($"  Avg stored records/road: {RoadSpatialGrid.StoredPointRecords / (float)roadsGenerated:F0}");
            DevBuild.Say($"  Avg committed length/road: {RoadSpatialGrid.Statistics.LengthText(divisor:roadsGenerated)}");
        }

        DevBuild.Say($"  Generation time: {elapsed.TotalSeconds:F2}s");
        foreach (string cacheLine in GenerationCaches.Report()) DevBuild.Say(cacheLine);
        DevBuild.Say($"  Road width: {RoadConstants.RoadWidth}m");
        DevBuild.Say($"  Max grade: {RoadGrade.Configured.ToString("P0")}");
        DevBuild.Say($"  Destinations dropped: {m_roadsWithNoRoute} with no route, {m_roadsRefusedForGrade} refused when the profile was planned (grade, turn room, footprint or water)");
        DevBuild.Say($"  Steepest road built: {RoadGrade.SteepestPlanned:P1}");
        DevBuild.Say("===============================");
    }

    private static void LogDoors()
    {
        if (!DevBuild.RoadsLog) return;
        DevBuild.Say($"  Door catalogue: {m_doorLocations} location(s), {m_doorCount} door(s), {m_doorlessLocations} with none; " +
                    $"level arrival asked: {m_levelDoorLocations} with a level door, {m_unlevelLocations} with none; " +
                    $"roads searched to doors {m_doorRoads}, found {m_doorRoadsFound}; searched to a doorless location's centre {m_doorFallbacks}; " +
                    $"searched again to the doors left after a refusal {m_doorRetries}, built {m_doorRetriesBuilt}");
    }

    private static void LogReverseLeg()
    {
        if (!DevBuild.RoadsLog) return;
        int totalBuilt = m_reverseTierBuilt[1] + m_reverseTierBuilt[2] + m_reverseTierBuilt[3] + m_reverseTierBuilt[4] + m_reverseTierBuilt[5];
        DevBuild.Say(FormattableString.Invariant(
            $"  Reverse leg joins (entries: {totalBuilt + m_reverseTierFailed}): built {totalBuilt} [T1-door {m_reverseTierTried[1]}/{m_reverseTierBuilt[1]}, T2-near {m_reverseTierTried[2]}/{m_reverseTierBuilt[2]}, T3-landing {m_reverseTierTried[3]}/{m_reverseTierBuilt[3]}, T4-ring {m_reverseTierTried[4]}/{m_reverseTierBuilt[4]}, T5-forward {m_reverseTierTried[5]}/{m_reverseTierBuilt[5]}]; failed {m_reverseTierFailed}"));
    }

    internal static CrossingReadCounts CrossingReads => new(
        (s_noKitReads, s_noKitReadsAsStored), (s_builtReads, s_builtReadsAsStored), (s_inLocationReads, s_inLocationReadsAsStored), s_noKitBanWritten);

    /// <summary>For an unreached placed location's line: how near the network comes to its landing.</summary>
    private static string NearestToLanding(PlacedLocation placedLocation)
    {
        Vector2 landing = placedLocation.Shape.Landing;
        float road = RoadSpatialGrid.IsInitialized && RoadSpatialGrid.TryGetRoadWithin(landing, 200f, out Vector2 r) ? Vector2.Distance(r, landing) : float.PositiveInfinity;
        float stair = float.PositiveInfinity;
        foreach (StructurePiece p in StairStructures.PiecesNear(new Vector3(landing.x, 0f, landing.y), 200f))
            if (p.Kind != StructurePieceKind.StairSupport) stair = Mathf.Min(stair, Vector2.Distance(new Vector2(p.Position.x, p.Position.z), landing));
        return FormattableString.Invariant($"; placed first, its landing ({landing.x:F1}, {landing.y:F1}): nearest road {road:F1} m, nearest stair piece {stair:F1} m");
    }

    /// <summary>How the last road attempt to an unreached destination failed, as the log says it.</summary>
    internal static string UnreachedWhy(Vector3 position)
    {
        var key = LocationKey(new Vector2(position.x, position.z));
        if (PlacedLocations.NotPlacedWhy(new Vector2(position.x, position.z)) is string why) return $"given no road ({why})";
        return m_builtTo.ContainsKey(key)
            ? "a road was built to it but stops short" + (m_lastFailure.TryGetValue(key, out string? f0) ? $" (a refused attempt: {f0})" : "")
            : m_lastFailure.TryGetValue(key, out string? f) ? f : "never attempted";
    }

    // With a digest of what it held (its starts not laid out again, its landings with starts spent): two builds of an island, one
    // resumed from its checkpoint, publish the same digest when they spent the same budget.
    static partial void SayEntryStairs(int tag)
    {
        using var stream = new System.IO.MemoryStream();
        using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) WriteEntryStairs(w, tag);
        DevBuild.Say(FormattableString.Invariant($"Staged island {tag}: {m_entryStairsFailed.StagedCount(tag)} entrance staircase start(s) not laid out again, {m_entryStairsTried.StagedCount(tag)} landing(s) with starts spent (entrance memo {CheckpointCodec.Fnv(stream.ToArray(), (int)stream.Length):x16})"));
    }

    internal sealed partial class CrossingGround
    {
        /// <summary>Each crossing's mounds, as <see cref="SayTheMounds"/> says them.</summary>
        private readonly List<(RoadCrossing c, bool viaduct, List<StructureGround.Mound> mounds)> m_mounded = new();

        partial void KeepTheMounds(RoadCrossing c, bool viaduct, List<StructureGround.Mound> mounds, WorldGenerator world, bool say)
        {
            m_mounded.Add((c, viaduct, mounds));
            if (say) DevBuild.Say(MoundLine(c, viaduct, mounds, world));
        }

        partial void SayTheMounds(WorldGenerator world)
        {
            foreach (var (c, viaduct, mounds) in m_mounded) DevBuild.Say(MoundLine(c, viaduct, mounds, world));
        }
    }

    /// <summary>One <c>[MOUND]</c> line for a crossing whose road stores mounds under its structure (<see cref="GroundOf(List{RoadCrossing}, RoadRules, bool)"/>):
    /// where, the kit, and each mound's raise over the lowest natural ground under it, and whether it stands in water. It
    /// decides nothing.</summary>
    private static string MoundLine(RoadCrossing c, bool viaduct, List<StructureGround.Mound> mounds, WorldGenerator world)
    {
        var raises = new List<string>();
        foreach (StructureGround.Mound m in mounds)
        {
            float low = float.PositiveInfinity;
            foreach (Vector2 p in m.Points) low = Mathf.Min(low, NaturalGround.ForDiagnostics(p.x, p.y, world));
            raises.Add(FormattableString.Invariant($"{m.Top - low:F2}{(RoadWater.Wet(low) ? " in water" : "")}"));
        }
        return FormattableString.Invariant($"[MOUND] {(viaduct ? "viaduct" : "stone bridge")} ({c.Center.x:F1}, {c.Center.y:F1}) from ({c.FromBank.x:F1}, {c.FromBank.y:F1}) to ({c.ToBank.x:F1}, {c.ToBank.y:F1}): {mounds.Count} mound(s) raised {string.Join(", ", raises)} m");
    }}
