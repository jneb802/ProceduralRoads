using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>A road's end at a placed location: where the staircase onto its landing sets off
/// (<see cref="RoadStairRuns.PlanPlacedLocationApproach"/>).</summary>
public sealed class LocationApproachRequest
{
    /// <summary>How much of a road's end is kept in <see cref="RoadTail"/> to keep the staircase off it: about 40 m at the 8 m cell.</summary>
    public const int TailPoints = 6;

    public Vector2 RoadEnd;
    public float RoadHeight;
    /// <summary>The heading the road arrives at its end on, read from the road as planned where it is
    /// (<see cref="RoadStairRuns.ArrivingTravel"/>).</summary>
    public float Arriving;
    /// <summary>The location's centre.</summary>
    public Vector2 Centre;
    /// <summary>The road's last stretch, ending at <see cref="RoadEnd"/>: the staircase must keep off it.</summary>
    public List<Vector2> RoadTail = new();
    /// <summary>How far from the road's end the landing may be: the one reach (<see cref="RoadNetworkGenerator.PlacedLocationReach"/>).</summary>
    public float Reach = RoadNetworkGenerator.PlacedLocationReach;
    /// <summary>The stair layout's search allowance per landing and start tried: a road staircase's, as a way onto a landing
    /// is built with the roads (<see cref="RoadNetworkGenerator.EntryTotalExpansions"/>).</summary>
    public int TotalExpansions = RoadNetworkGenerator.EntryTotalExpansions, Stall = RoadNetworkGenerator.EntryStall;
    /// <summary>Most steps one leg of the layout searches: a road staircase's leg.</summary>
    public int Leg = RoadStairRuns.GenerationExpansions;
}

/// <summary>
/// The staircase from a road's end onto a placed location's landing (one owner): aimed where the landing joins the slope, then at
/// the landings, led round the location's rock to its front, kept out of its pit and off its boulders, meeting the road's end on its
/// ring (<see cref="RoadEndRing"/>) and never across it, and finished over the ledge it arrives at.
/// </summary>
public static partial class RoadStairRuns
{
    /// <summary>A staircase climbing to the ledge in front of a cave may finish this far from its aim, along the ledge's lip:
    /// how far onto the ledge is the lip's (<see cref="PastTheLip"/>). 4.5 m reached the frost cave at 1408,-5888 turned 180
    /// but not turned 157.5; 6 m reaches both, on their dumped ground.</summary>
    public const float LedgeReach = 6f;

    /// <summary>How much further from the landing an approach's top may end once finished over its ledge (climbed on, crested,
    /// a floor out): within LedgeReach alone, a crest onto the shelf at Hildir_cave -3520,-4608 is refused and the top stops a
    /// metre under it. The flat and the location's rock still bound it.</summary>
    public const float FinishReach = 2f * StairLayout.PieceRun;

    /// <summary>An approach refused for a walked piece on its own road past the joining step (<see cref="OverRoad"/>).</summary>
    internal const string OnItsRoad = "on its road";

    /// <summary>How many aims an approach tries.</summary>
    public const int AimTries = 5;

    /// <summary>A staircase onto a placed location's landing: its cuts off the ground the terrain writer leaves to a location
    /// (RoadLocationProtection.KeepsGround: the ground under its pieces, or its whole footprint where they were not read), where it keeps it whole
    /// (RoadLocationProtection.CutFloor: over a kept rock a cut is kept, and the writer holds it at the rock's real top).</summary>
    internal static List<Vector3> CutsOutsideFootprints(StairPlan plan) =>
        plan.Cuts.FindAll(c => !float.IsPositiveInfinity(RoadLocationProtection.CutFloor(new Vector2(c.x, c.z))));

    /// <summary>Search steps the last approach laid out on this thread spent, every layout together (log, tests).</summary>
    [ThreadStatic] internal static int LastApproachSteps;

    /// <summary>
    /// The staircase for a road end at a location once the location is placed: turned to <paramref name="yaw"/>, its root at
    /// <paramref name="root"/>, over <paramref name="ground"/>, the ground the
    /// game made (any thread: pure). A location that turns to face downhill faces
    /// its mouth that way, with the floor dug behind it. The road must arrive from the front; the staircase ends
    /// facing into the location, first at the floor's front edge (down to it from a
    /// road above), then, failing that, on the rim in front of the floor, the
    /// crest of the ground out to the edge of the floor's smoothing (up to it
    /// from a road below, which cannot climb over the rim and down again). Its
    /// shape is checked here; what it runs into is checked by the caller
    /// (<see cref="LocationConflict"/>).
    /// Laid in the kit the line from the road's end to the first aim guesses, it is built in the kit its own pieces stand
    /// in (<see cref="StairKit.ForPlan"/>): laid again in <paramref name="laidIn"/>, that kit, where it differs, and kept as
    /// first laid where none is laid so.
    /// </summary>
    internal static RoadStairSpan? PlanPlacedLocationApproach(LocationApproachRequest request, float yaw, IReadOnlyList<LevelOp> ops,
        LayoutGround ground, Func<float, float, Heightmap.Biome> biome, int seed, out string why, RoadRules rules, float rockRadius = 0f,
        Func<Vector2, float, bool>? inFootprint = null, IReadOnlyList<LocationRock>? rocks = null, bool keepSmallRocks = false, float root = float.NaN,
        StairContinuation? onStairs = null, bool joinedAims = true, PlacedLocationShape? placed = null, StairKit? laidIn = null,
        bool faceInto = true)
    {
        // Every top has a way off it (StairEnds): searched first with a layout whose top no finish fits refused, so the next
        // aim, start or facing is tried; only where none is laid so is it laid without that refusal, its top a bare stair, and counted.
        // The first pass's counts are held (ApproachCount) and kept only where its result is: laid again, the second pass
        // searches the same aims and counts them itself.
        t_bareRefused = false;
        // What holds up each piece its legs try, chosen once for the approach, both its passes, shared by its arrival's every start (StretchAnswers.ForAnApproach).
        StretchAnswers? answers = StretchAnswers.ForAnApproach();
        using StretchAnswers.Done answersDone = StretchAnswers.WhenDone(answers);
        int[]? outer = t_held;
        var held = new int[ApproachCounts];
        t_held = held;
        RoadStairSpan? span;
        try
        {
            span = Approach(request, yaw, ops, ground, biome, seed, out why, rockRadius, inFootprint, rocks, keepSmallRocks, root,
                onStairs, joinedAims, placed, laidIn, faceInto, refuseBare: true, answers, rules);
        }
        finally { t_held = outer; }
        if (span != null || !t_bareRefused)
        {
            for (int c = 0; c < ApproachCounts; c++)
                if (held[c] == 0) continue;
                else if (outer != null) outer[c] += held[c];
                else System.Threading.Interlocked.Add(ref Counter((ApproachCount)c), held[c]);
            return span;
        }
        int spent = LastApproachSteps;
        string refused = why;
        span = Approach(request, yaw, ops, ground, biome, seed, out why, rockRadius, inFootprint, rocks, keepSmallRocks, root,
            onStairs, joinedAims, placed, laidIn, faceInto, refuseBare: false, answers, rules);
        LastApproachSteps += spent;
        if (span != null)
        {
            System.Threading.Interlocked.Increment(ref BareTopsKept);
            if (RoadNetworkGenerator.RoadsLog)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                $"[STAIRS] approach to {request.Centre}: laid with an end no finish fits (a bare top, or a foot on its Location the end reader reads unfinished), no layout with a way off it ({refused})"));
        }
        return span;
    }

    /// <summary>Approaches laid with a bare stair at their top this generation, no layout with a finish fitting found
    /// (<see cref="PlanPlacedLocationApproach"/>).</summary>
    public static int BareTopsKept;

    /// <summary>Whether this thread's approach search refused a layout for its bare top (<see cref="NoWayOffItsTop"/>).</summary>
    [ThreadStatic] private static bool t_bareRefused;

    /// <summary>The generation's counters an approach's search adds to (<see cref="Count"/>).</summary>
    private enum ApproachCount { FeetFacedFreely, AimsBuried, ApproachLayoutsAcross, LaidBesideTheirAim, ApproachFacingReruns, ApproachesNotFacingIn, ApproachStartsAcross, ClimbedOn, TopFloors, Crests }

    private const int ApproachCounts = (int)ApproachCount.Crests + 1;

    /// <summary>This thread's counts held for the pass under way (<see cref="PlanPlacedLocationApproach"/>'s first), or null:
    /// counted at once.</summary>
    [ThreadStatic] private static int[]? t_held;

    /// <summary>One more of <paramref name="c"/>: held for the pass under way where one is (<see cref="t_held"/>), else
    /// added to the generation's counter.</summary>
    private static void Count(ApproachCount c)
    {
        if (t_held is int[] held) { held[(int)c]++; return; }
        System.Threading.Interlocked.Increment(ref Counter(c));
    }

    private static ref int Counter(ApproachCount c)
    {
        switch (c)
        {
            case ApproachCount.FeetFacedFreely: return ref FeetFacedFreely;
            case ApproachCount.AimsBuried: return ref AimsBuried;
            case ApproachCount.ApproachLayoutsAcross: return ref ApproachLayoutsAcross;
            case ApproachCount.LaidBesideTheirAim: return ref LaidBesideTheirAim;
            case ApproachCount.ApproachFacingReruns: return ref ApproachFacingReruns;
            case ApproachCount.ApproachesNotFacingIn: return ref ApproachesNotFacingIn;
            case ApproachCount.ApproachStartsAcross: return ref ApproachStartsAcross;
            case ApproachCount.ClimbedOn: return ref ClimbedOn;
            case ApproachCount.TopFloors: return ref TopFloors;
            default: return ref Crests;
        }
    }

    private static RoadStairSpan? Approach(LocationApproachRequest request, float yaw, IReadOnlyList<LevelOp> ops,
        LayoutGround planning, Func<float, float, Heightmap.Biome> biome, int seed, out string why, float rockRadius,
        Func<Vector2, float, bool>? inFootprint, IReadOnlyList<LocationRock>? rocks, bool keepSmallRocks, float root,
        StairContinuation? onStairs, bool joinedAims, PlacedLocationShape? placed, StairKit? laidIn, bool faceInto, bool refuseBare, StretchAnswers? answers, RoadRules rules,
        bool keepForecourt = true)
    {
        why = "";
        Func<float, float, float> ground = planning.Read;
        // A placed location's shape stands for its flat: one landed on the level ground its smoothing leaves has none
        // (PlacedLocationShape.OnLevelGround).
        LevelOp? found = Flat(ops) ?? (placed != null ? PlacedLocationShape.DoorFlat : null);
        if (found == null) { why = "no flat ground"; return null; }
        Vector2 roadEnd = request.RoadEnd;
        // onStairs: the road ends on the top row of a staircase (TopAt), which stands at its own
        // height; the approach carries on from that row, off its snap edge, as the same staircase.
        if (onStairs == null && FloatBits.Abs(ground(roadEnd.x, roadEnd.y) - request.RoadHeight) > LocationFootTolerance) { why = "road end off the ground"; return null; }
        // The location's rock: no piece within its exterior radius but in the cone in front of
        // its floor. A road arriving behind or beside it is led round, outside that, to the
        // front (a road wraps around to the front). Nor on its own boulders, which reach past
        // that radius (the rock around a frost cave is part of its prefab): a piece keeps its half width clear of each.
        // The entrance: the floor and the ground its smoothing drops into it. The staircase lands
        // on the wide flat landing in front, never down in it (the stairs should land on the wide
        // flat landing in front of the cave, not touch right up to its entrance).
        // A placed location's shape is built once, with its door (PlacedLocations.PrepareOne); the road onto the landing aims at the same spot.
        PlacedLocationShape shape = placed ?? PlacedLocationShape.Of(request.Centre, yaw, found.Value, rockRadius, rocks, ground, keepSmallRocks, root);
        Vector2 front = shape.Front;
        float pit = shape.Pit;
        // Laid again not facing into the location (faceInto false, ApproachesNotFacingIn): its end held as the location is turned.
        float inward = StairLayout.Wrap(yaw + 180f);
        // margin: the search keeps each piece's centre this much further off, so a turn's fillers
        // (laid after it, up to about a metre and a half from a piece's centre) stay clear too.
        // What its layouts keep to: the location's rock and pit, the landing past its lip, and (when a flat landing extends
        // outside the door forecourt) the door forecourt setback (ApproachBounds).
        var aims = new List<(string name, Vector2 target)>();
        bool hasForecourtRim = false;
        if (joinedAims && shape.Door != null)
            aims.AddRange(shape.EntranceAims(ground, roadEnd, PlacedLocationShape.LevelGroundClearance, AimTries, keepForecourt, out hasForecourtRim));
        float doorSetback = keepForecourt && hasForecourtRim ? PlacedLocationShape.StairDoorSetback : 0f;
        var bounds = new ApproachBounds(shape, planning, doorSetback);
        // The level ground beside the mouth, as the road aims at (ideally the road or stairs come up to be level); the
        // point in front of the pit where none is found.
        var landing = bounds.Landing;
        // The ground and landing as read before an approach's lip cuts (a layout whose top lands on its lip
        // cuts is finished and judged on the ground they leave, ground and landing standing for it until the next aim).
        Func<float, float, float> natural = ground;
        PlacedLocationShape.LandingRegion naturalLanding = landing;
        // Aimed first where the landing's level ground joins the slope, then at the landings themselves, overhanging
        // ones last (PlacedLocationShape.Aims); joinedAims false (tests) aims at the level landings in front of the mouth only.
        if (joinedAims && shape.Door == null) aims.AddRange(shape.Aims(ground, roadEnd, PlacedLocationShape.LevelGroundClearance, AimTries, landing));
        else if (!joinedAims) foreach (var (at, _) in landing.Landings) aims.Add(("level landing", landing.AtLip(at)));
        // An entrance with no end clear on its landing (only under its rock, inside its mouth: PlacedLocationShape.Ends) is
        // refused, never aimed at its door; a Location without one at its landing is aimed at as any other.
        if (aims.Count == 0 && shape.Door != null) { why = NoEndClear; return null; }
        if (aims.Count == 0) aims.Add(("landing", shape.Landing));
        StairKit kit = laidIn ?? StairKit.ForLine(new List<Vector2> { roadEnd, aims[0].target }, biome);
        // The ring at the road's end (RoadEndRing): every layout from the road's end sets off from it, or arrives on it going
        // down from the road; none where the road ends on a staircase's top row and the approach carries on from it.
        var back = new List<Vector2>(request.RoadTail);
        back.Reverse();
        RoadEndRing? ring = onStairs.HasValue ? null : new RoadEndRing(roadEnd, request.Arriving, request.RoadHeight, RoadGoesOnPast(roadEnd, back));
        var tried = new List<string>();
        // Some aim searched for a layout held to face into the location: only then is the approach laid again not facing in. An
        // aim refused before any search (AimRefused, no walkable ground to it) is refused the same way not facing in.
        bool searched = false;
        // Whether held to face into the location made any difference: some layout's search turned something away for it
        // (StairPlan.HeldToFace), or some layout was reached and refused (laid again not facing in, its end is held as the
        // location is turned, and it may end elsewhere). Where neither, every layout searched again not facing in would be
        // searched as it was, and not reached again: it is not searched again (an approach to no landing searched every aim
        // twice for nothing).
        bool facingBore = false;
        // The steps every layout of the approach spent, every landing and start together (LastApproachSteps).
        int spent = 0;
        // Held to face into the location, the approach searches within one allowance it shares with its layout laid again not
        // facing in (FacingStalls): every layout of the facing pass together, whatever each could spend alone. A shelf's
        // approach that could face in from no landing searched each landing a second time over for nothing (Hildir_cave
        // -2304,1536: 99772 steps held to face in, then 5785 laid not facing in).
        bool facingPass = faceInto && laidIn == null;
        int facingAllowance = facingPass ? FacingStalls * request.Stall : int.MaxValue;
        int Leg() => request.Leg;
        int Total() => facingPass ? Math.Min(request.TotalExpansions, Math.Max(0, facingAllowance - spent)) : request.TotalExpansions;
        StairPlan Spent(StairPlan laid) { spent += laid.Expansions; facingBore |= laid.HeldToFace > 0; return laid; }
        // From a staircase's top row: carried on off its snap edge first, then, where no piece fits
        // that way (a steep face straight on from the row buried every heading: MountainCave02
        // -2560,1536), set off from the row's end
        // any way, at its height, with no sunk foot under the row.
        var starts = onStairs.HasValue ? new StairContinuation?[] { onStairs, null } : new StairContinuation?[] { null };
        // Each aim, and after one whose layout held to face in was refused for burial at it (BuriedAtItsAim), the points
        // beside it along the lip (BesideOnTheLip): never beside one of those, nor laid not facing in.
        foreach (var (from, queue) in starts.Select(f => (f, aims.ConvertAll(x => (x.name, x.target, beside: false)))))
        {
        // When not held to face in (unbounded facingAllowance, fixed aim list), pre-offer aims 1..N-1 straight legs on spare
        // workers (LayoutsAhead) so multi-aim approaches run in parallel while still selecting the exact lowest-index success.
        bool offeredAhead = false;
        if (!facingPass && laidIn == null && queue.Count > 1)
        {
            List<LocationLay>? aheadLays = null;
            bool sunk = !onStairs.HasValue;
            int legBudget = Leg(), totalBudget = request.TotalExpansions;
            int restFloors = StairLayout.RestFloorsOf(rules);
            for (int pa = 1; pa < queue.Count; pa++)
            {
                Vector2 pt = queue[pa].target;
                float pApron = natural(pt.x, pt.y);
                if (AimRefused(roadEnd, request.RoadHeight, pt, pApron, roadRefused: true, request.Reach) != "") continue;
                bool pArea = pApron > request.RoadHeight;
                bool pRaised = pArea && (pit <= 0f || shape.Door != null) && naturalLanding.Cells.Count > 0;
                List<Vector2>? pAround = shape.Behind(roadEnd, pt, PlacedLocationShape.Walker.Stairs(FillerReach))
                    ? Around(roadEnd, shape.Centre, front, shape.LeadRoundRing(PlacedLocationShape.Walker.Stairs(FillerReach))) : null;
                List<Vector2>? pCorridor = pAround == null ? null : new List<Vector2>(pAround) { pt };
                var pTurn = pAround == null ? Turn(roadEnd, pt, natural, out _) : null;
                if (pTurn is { crest: true } pRidge && Vector2.Distance(pt, FlatsFrom(roadEnd, pt, natural)) >= Vector2.Distance(pt, pRidge.at))
                    pTurn = null;
                if (pTurn.HasValue) continue;
                Vector2 pTo = pt;
                if (pAround == null)
                {
                    pTo = FlatsFrom(roadEnd, pt, natural);
                    if (Vector2.Distance(roadEnd, pTo) < CrestFromEnd) continue;
                }
                bool pFlats = pTo != pt;
                float? pEndHeld = pFlats ? null : inward;
                float? pFacing = from.HasValue || natural(pTo.x, pTo.y) < natural(roadEnd.x, roadEnd.y) ? null : request.Arriving;
                StairKeepOut? pKeepOut = StairKeepOut.ForRoadStairs(bounds.Ground.World, out _, pCorridor, Width, roadEnd, pTo, rules);
                (aheadLays ??= new List<LocationLay>()).Add(new LocationLay(
                    roadEnd, pTo, bounds, kit, Width, legBudget, pAround == null ? null : request.Arriving, pEndHeld, pCorridor,
                    totalBudget, request.Stall, pApron < request.RoadHeight && !pFlats ? TopLandings : 0, sunk,
                    StairCover.ApproachSearch, pArea || pFlats ? LedgeReach : null, true, pRaised, from, pFacing, ring, null,
                    GroundGeneration, StairLayout.UnpricedLedge, rules.EndGuardReach, pKeepOut, null, restFloors));
            }
            if (aheadLays != null) { LayoutsAhead.OfferLocation(aheadLays); offeredAhead = true; }
        }
        try
        {
        for (int a = 0; a < queue.Count; a++)
        {
            var (name, target, besideAnAim) = queue[a];
            (ground, landing) = (natural, naturalLanding);
            if (spent >= facingAllowance) { tried.Add(FormattableString.Invariant($"{name}: the facing allowance spent ({facingAllowance} steps)")); break; }
            bool sunk = !onStairs.HasValue;
            float apron = ground(target.x, target.y);
            // What its last flight faces as it comes onto the landing: the doorway for a HasDoor location, else its centre.
            Vector2 into = shape.Door ?? IntoTheLocation(shape);
            string aim = $"{name} ({target.x:F1}, {apron:F1}, {target.y:F1}){(onStairs.HasValue && !from.HasValue ? " from the row's end" : "")}";
            why = AimRefused(roadEnd, request.RoadHeight, target, apron, roadRefused: true, request.Reach);
            if (why != "") { tried.Add($"{aim}: {why}"); continue; }
            // A landing at the top is for a road to meet: only where the top is the road's end.
            // At the location's end the walker steps off onto its ground, and a floor carried on
            // past the aim ran into the rim.
            // Climbing to the ledge, it may finish anywhere along its lip (PastTheLip): whole-metre steps from the
            // road's height met no one point of a real ledge (frost cave at 1408,-5888:
            // within 2.3 m of the rim at 0.58 m off its height, refused). Only a climb: laid
            // down from a road above, the layout starts at the ledge.
            // Protect every connected flat landing apron (including sunk-pit caves, whose ConnectedLanding excludes the pit)
            // from stair trenches cut deeper than StepUp below the landing surface.
            bool area = apron > request.RoadHeight;
            bool raisedArrival = area && (pit <= 0f || shape.Door != null) && landing.Cells.Count > 0;
            StairKeepOut? KeepOutFor(Vector2 a, Vector2 b, IReadOnlyList<Vector2>? line, StairKeepOut? extra)
            {
                StairKeepOut? worldKeepOut = StairKeepOut.ForRoadStairs(bounds.Ground.World, out _, line, Width, a, b, rules);
                if (extra == null) return worldKeepOut;
                return worldKeepOut == null ? extra : StairKeepOut.Union(new[] { worldKeepOut, extra });
            }
            // One leg of the approach, laid through the generation's layouts (FromLocation): every piece kept to the location's bounds
            // (ApproachBounds.Kept), its top's exit edge within the lip, finishing on the landing where it climbs onto it
            // (toLanding: ApproachBounds.OnLanding), and over a raised landing kept off its surface (ApproachBounds.RaisedSurface).
            StairPlan Laid(Vector2 a, Vector2 b, float? arriving, float? leaving, IReadOnlyList<Vector2>? line, int tops, bool sunkFoot,
                float? arriveWithin = null, bool toLanding = true, StairContinuation? off = null, float? facing = null,
                RoadEndRing? atRing = null, Vector2? facingInto = null, StairKeepOut? extraKeepOut = null) =>
                // Search counters (log only): the facing pass (A2) or the pass laid not facing in.
                (StairLayout.SearchTier = facingPass ? "A-facing" : "A-notfacing") == null ? null! : Spent(FromLocation(new LocationLay(a, b, bounds, kit, Width, Leg(), arriving, leaving, line, Total(), request.Stall, tops, sunkFoot,
                    StairCover.ApproachSearch, arriveWithin, toLanding, raisedArrival, off, facing, atRing, facingInto,
                    GroundGeneration, StairLayout.UnpricedLedge, rules.EndGuardReach, KeepOutFor(a, b, line, extraKeepOut), facingInto.HasValue ? IntoTheEntrance(shape) : null, StairLayout.RestFloorsOf(rules)), answers));
            // Led round the rock from behind (PlacedLocationShape.Behind, its straight line to this aim judged for a staircase): on its
            // lead-round ring, which only leads: what a piece may not stand on is the bounds' to refuse.
            List<Vector2>? around = shape.Behind(roadEnd, target, PlacedLocationShape.Walker.Stairs(FillerReach))
                ? Around(roadEnd, shape.Centre, front, shape.LeadRoundRing(PlacedLocationShape.Walker.Stairs(FillerReach))) : null;
            List<Vector2>? corridor = around == null ? null : new List<Vector2>(around) { target };
            // A ridge between: up from the road's end to its crest, then a second staircase
            // up from the landing to meet the first head-on on top (the ridge before the frost cave at 3968,3584). A valley
            // the other way: down from the road's end to its floor, then on up from there.
            Vector2? walkway = null;
            var turn = around == null ? Turn(roadEnd, target, ground, out walkway) : null;
            // A crest the walk to the landing reaches without stairs (FlatsFrom) is ground the landing is walked onto from: a
            // staircase up onto it has made it, and none is laid on over it down onto the landing. Laid by the straight layout,
            // which ends there (in game: a mountain cave's way in climbed its face onto the Location's levelled ground, 1.8 m
            // over the entrance's landing 13 m in, and a second short staircase was laid from the landing up to meet it).
            if (turn is { crest: true } ridge && Vector2.Distance(target, FlatsFrom(roadEnd, target, ground)) >= Vector2.Distance(target, ridge.at))
                turn = null;
            StairPlan plan;
            Vector2 goal = target;
            // Laid by the straight layout (the last branch below) though a crest stands between: then finished as that layout is.
            bool straight = false;
            if (turn.HasValue && turn.Value.crest)
            {
                StairLayout.SearchCause = "A4-crest";
                StairPlan up = Laid(roadEnd, turn.Value.at, request.Arriving, null, null, 0, sunk, toLanding: false, off: from, atRing: ring);
                plan = up;
                if (up.Reached)
                {
                    Vector2 top = new Vector2(up.End.x, up.End.z);
                    var onto = new Vector3(target.x, apron, target.y);
                    StairPlan down = Laid(top, target, up.EndHeading, faceInto ? null : inward, null, 0, true, facingInto: faceInto ? into : null);
                    // Held to face the location at the landing and to meet the first head-on, the
                    // second fitted nowhere beside the location's rock (5632,5312 and
                    // -9088,-512: no piece fits down from the crest): then as it falls.
                    // So too where it was laid over the first (Join).
                    plan = Join(up, down, onto);
                    if (!plan.Reached)
                    {
                        StairPlan fell = Laid(top, target, null, null, null, 0, true);
                        plan = Join(up, fell, onto);
                        // As it falls the second need not meet the first head-on: both may climb past where they pass to two tops
                        // side by side, up one and back down the other, the crest's ground over both exits (in game: two flights in
                        // line over a spur, each turned at its top toward the crest point; a one-stair climb off a road's end, the
                        // second come back down beside it). The straight layout first where it reaches the landing (straight is
                        // preferred), else the two joined where they pass (the crest's owner,
                        // JoinedWhereTheyPass: both ends kept); laid as it fell only where its legs do not carry on the same way
                        // outside the ridge (LegsCarryOnTheSameWay: refused, the next aim or start tried). Only a way that would be
                        // laid so is asked: one refused as it falls stays refused.
                        if (plan.Reached && Refused(plan) == "")
                        {
                            float buried = Mathf.Max(StairCover.ApproachSearch, Cover(plan, ground));
                            string instead;
                            if (Straight(out Vector2 straightGoal) is StairPlan direct && Refused(direct) == "")
                                (plan, goal, straight, instead) = (direct, straightGoal, true, "laid straight to the landing");
                            else if (JoinedWhereTheyPass(up, fell, onto, kit, ground, p => Refused(p) == "" && Cover(p, ground) <= buried) is StairPlan passed)
                                (plan, instead) = (passed, "its two legs joined where they pass");
                            else if (LegsCarryOnTheSameWay(roadEnd, top, new Vector2(fell.End.x, fell.End.z), target))
                            {
                                plan.Reached = false;
                                plan.Reason = BesideItselfTheSameWay;
                                instead = "refused: " + BesideItselfTheSameWay;
                            }
                            else instead = "laid as it falls, its legs not carrying on the same way off the ridge";
                            if (RoadNetworkGenerator.RoadsLog)
                                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                                    $"[STAIRS] crest at ({top.x:F1}, {up.End.y:F2}, {top.y:F1}) to {request.Centre}: the second leg not met head-on; {instead}"));
                        }
                    }
                }
            }
            else if (turn.HasValue)
            {
                // Laid down from the road (climbing from the valley floor, the plan reversed),
                // its foot exactly on the floor; the second up off a floor shared there, as the road chain's staircases meet in
                // a valley (UpOffASharedFloor, the one owner of a valley meet): set off
                // the floor's far edge or either side of it, facing in where it can, else as it climbs.
                Vector2 floor = turn.Value.at;
                StairLayout.SearchCause = "A5-valley";
                StairPlan down = Laid(roadEnd, floor, request.Arriving, null, null, TopLandings, false, toLanding: false, off: from, atRing: ring);
                plan = down;
                if (down.Reached)
                {
                    var onto = new Vector3(target.x, apron, target.y);
                    StairPlan? up = null, lastUp = null;
                    // Its foot: the low edge of its first walked piece and its walking surface there: a pad's back edge where it
                    // sets off on a floor (the edge UpOffASharedFloor turns the shared floor off, as off a chain's foot floor),
                    // else its first stair's low edge. Read at a sunk step's foot or the floor it was aimed at, the shared floor
                    // was laid over the pad (a 10 m gully 8 m wide: every way up refused as laid over the first).
                    if (down.Reversed && down.Pieces.Skip(down.SunkPieces).FirstOrDefault(p => p.Walked) is StairPiece first)
                    {
                        Vector2 at = new Vector2(first.Position.x, first.Position.z)
                            + StairLayout.Forward(first.YawDegrees) * ((first.Kind == StairPieceKind.Landing ? -1f : 1f) * StairLayout.PieceRun / 2f);
                        var bottom = new Vector3(at.x, first.Position.y + (first.Kind == StairPieceKind.Landing ? kit.FloorTop : 0f), at.y);
                        Vector2 foot = new Vector2(bottom.x, bottom.z);
                        // When the descending leg ends on a floor, UpOffASharedFloor turns the shared floor off it on its
                        // outside corner (StairLayout.FloorOff), intentionally overlapping those two level floor rows at the joint.
                        (Vector2 at, float y, float reach)? floorTurn = first.Kind == StairPieceKind.Landing
                            ? (foot, first.Position.y, Width) : null;
                        // Keep the climb out of the valley clear of the descending leg's footprint during search (matching Join's OverlapsItself check)
                        // so the second leg routes around the first rather than walking back over it and failing after search.
                        StairKeepOut? firstLegKeepOut = KeepOutOfLeg(down);
                        bool Joins(StairPlan second) => Join(down, second, onto, floorTurn) is { Reached: true } joined && Refused(joined) == "";
                        up = UpOffASharedFloor(down, foot, bottom.y, Width, ground,
                                off => Laid(off.Edge, target, off.Heading, faceInto ? null : inward, null, 0, false, arriveWithin: LedgeReach, off: off,
                                    facingInto: faceInto ? into : null, extraKeepOut: firstLegKeepOut), Joins, out _, out _, out _, out lastUp)
                            ?? UpOffASharedFloor(down, foot, bottom.y, Width, ground,
                                off => Laid(off.Edge, target, off.Heading, null, null, 0, false, arriveWithin: LedgeReach, off: off,
                                    extraKeepOut: firstLegKeepOut), Joins,
                                out _, out _, out _, out lastUp);
                        plan = up != null ? Join(down, up, onto, floorTurn)
                            : Join(down, lastUp ?? new StairPlan { Kit = down.Kit, Reached = false, Reason = "no floor shared at the valley's bottom" }, onto, floorTurn);
                    }
                    else
                    {
                        plan = Join(down, new StairPlan { Kit = down.Kit, Reached = false, Reason = "no floor shared at the valley's bottom" }, onto);
                    }
                    if (up == null && plan.Reached) { plan.Reached = false; plan.Reason = "up out of the valley: off no shared floor"; }
                }
            }
            else
            {
                if (Straight(out goal) is not StairPlan direct) { tried.Add($"{aim}: walkable ground to it from the road's end"); continue; }
                plan = direct;
                straight = true;
            }
            // The straight layout: ends where it reaches ground a player walks to the landing on anyway, not at the
            // landing (a staircase that turned on the flat before a frost cave can just stop where it hits the flats, not at the
            // entrance), and sets
            // off any way from the road's end: held to the road's heading, staircases whose
            // landing lay behind it turned back on a platform where they met the road (a 180ish turn onto a weird 4x4 platform). Behind the location, led round it,
            // it keeps both. Null where the ground to the landing is walkable from the road's end already.
            StairPlan? Straight(out Vector2 to)
            {
                to = target;
                if (around == null)
                {
                    to = FlatsFrom(roadEnd, target, ground);
                    if (Vector2.Distance(roadEnd, to) < CrestFromEnd) return null;
                }
                Vector2 end = to;
                bool flats = end != target;
                // Set off facing the way the road arrives (StairLayout.FacingSteps); freely only where that does not reach.
                float? endHeld = faceInto || flats ? null : inward;
                Vector2? intoHeld = faceInto ? into : null;
                StairLayout.SearchCause = "A-straight";
                StairPlan laid = Laid(roadEnd, end, around == null ? null : request.Arriving, endHeld, corridor,
                    apron < request.RoadHeight && !flats ? TopLandings : 0, sunk, arriveWithin: area || flats ? LedgeReach : null, off: from,
                    facing: from.HasValue || ground(end.x, end.y) < ground(roadEnd.x, roadEnd.y) ? null : request.Arriving,
                    atRing: ring, facingInto: intoHeld);
                if (!laid.Reached && around == null && !from.HasValue)
                {
                    Count(ApproachCount.FeetFacedFreely);
                    string faced = laid.Reason ?? "";
                    StairLayout.SearchCause = "A6-free";
                    laid = Laid(roadEnd, end, null, endHeld, corridor, apron < request.RoadHeight && !flats ? TopLandings : 0, sunk,
                        arriveWithin: area || flats ? LedgeReach : null, off: from, atRing: ring, facingInto: intoHeld);
                    if (RoadNetworkGenerator.RoadsLog)
                        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                            $"[STAIRS] approach to {request.Centre} from ({roadEnd.x:F1}, {roadEnd.y:F1}), road arriving {request.Arriving:F0}: no layout facing it ({faced}); laid any way: {(laid.Reached ? "reached" : "not reached")}, setting off {laid.StartHeading:F1}"));
                }
                return laid;
            }
            string Refused(StairPlan laid, bool finished = false)
            {
                // Earthwork is made outside every footprint, as for a road's staircase; inside one the
                // terrain writer leaves the ground alone, so only there must the plan need none. Its
                // foot, at the road's end outside the footprint, would be laid as floors flush with or
                // under the snow, and the staircase would seem not to reach the road. Read as the search reads
                // each piece (Cover: every walked piece's whole surface, its edges included), not at its cut rows.
                float coverInside = Cover(laid, ground, inFootprint);
                var walk = raisedArrival ? RaisedLandingWalk(laid, landing) : (clear: true, arrival: false);
                string refused = !laid.Reached ? "not reached"
                    : coverInside > StairCover.ApproachRefusal ? "needs earthwork in the footprint"
                    : !walk.clear ? "clips the raised landing"
                    : PastTheLip(laid, landing.Depth) ? "too far onto the flat"
                    // Set off back along its road's end, on it (OverRoad): the next landing or start is tried instead.
                    : onStairs == null && request.RoadTail.Count >= 2
                      && OverRoad(laid, request.RoadTail, request.RoadTail.Count - 1, request.RoadTail.Count - 1, ground,
                          world: RoadNetworkGenerator.GenerationWorld, rules: rules) ? OnItsRoad
                    // Into the ring at its road's end (RoadEndRing): never laid, the next landing or start is tried.
                    : ring is RoadEndRing r && r.Intrudes(laid, RoadEndRing.MetAtTop(laid)) ? AcrossItsRoad
                    : faceInto && sunk && !from.HasValue && SetsOffOnAPad(laid) ? HeldOnAPad
                    // Arriving as another way into the location does (LocationWaysIn, read in LocationConflict too): the next aim or
                    // start is tried, rather than the same way in laid twice from every start.
                    : laid.Reached && DuplicatesAWayIn(laid, request.Centre, rules) ? BesideAnApproach
                    : "";
                // The search keeps each piece's centre allowed; a turn's fillers and a top's finish come after it. Refused with
                // what it hit (InItsRock: the shape's own reading, a built piece, a boulder, or only the radius).
                if (refused == "") refused = InItsRock(laid, shape);
                // When keeping the door forecourt clear, no staircase finish may extend into the doorstep zone inside the setback.
                if (refused == "" && doorSetback > 0f && shape.Door is Vector2 forecourtDoor && laid.Reached
                    && Vector2.Distance(TopOf(laid), forecourtDoor) < doorSetback - StairLayout.PieceRun)
                    refused = "too near the location's door";
                // Its top out from under the Location's rock (PlacedLocationShape.UnderItsRock, as a road's end is held): one that
                // can end only inside a cave, past its mouth, is refused, never carried on further onto the landing.
                if (refused == "" && laid.Reached && shape.UnderItsRock(TopOf(laid), Width * 0.5f, ground))
                    refused = UnderTheRock;
                // Finished, its top has reached the landing as the network reaches it (the one "landing reached" owner,
                // PlacedLocationShape.TopArrives: Arrives' LandingReach and ReachRise from the landing's level ground, the walk onto
                // it where it climbs onto it), or the
                // next aim is tried; its way off is the finish's and the final check's (TopFinished, NoWayOff). The one owner
                // judges what an approach's top must meet: the reach from the point it aims at, the walk onto a raised landing, a top held facing in level with a
                // landing.
                if (refused == "" && finished && !shape.TopArrives(TopOf(laid), TopHeightOf(laid), laid.End.y, target, landing, raisedArrival ? walk.arrival : null, faceInto, out string? notArrived))
                    refused = $"{DoesNotReachTheLanding} ({notArrived})";
                return refused;
            }
            searched = true;
            why = Refused(plan);
            // Laid straight from the road's end (no crest or valley between, whose second staircase is laid again as it
            // falls where it does not face in).
            if (why != "" && faceInto && !besideAnAim && turn == null && BuriedAtItsAim(plan))
            {
                if (laidIn == null) Count(ApproachCount.AimsBuried);
                int at = a + 1;
                foreach (var (along, point) in BesideOnTheLip(landing, target))
                    if (!queue.Exists(q => Vector2.Distance(q.target, point) < LipStep / 2f))
                        queue.Insert(at++, (FormattableString.Invariant($"{name} {along:+0.0;-0.0} m along the lip"), point, true));
            }
            if (why != "")
            {
                facingBore |= plan.Reached;
                if (why == AcrossItsRoad) Count(ApproachCount.ApproachLayoutsAcross);
                tried.Add($"{aim}: {why}{(plan.Reached ? "" : $" ({plan.Reason})")}");
                continue;
            }
            if (walkway is Vector2 dip)
            {
                // Over the dip at its lower end's height: its lowest floors.
                float run = plan.Pieces.Where(p => p.Kind == StairPieceKind.Landing).Select(p => p.Position.y + kit.FloorTop).DefaultIfEmpty(apron).Min();
                var (most, length) = StairChain.Walkway(plan, run, kit, ground);
                StairChain.LogWalkway(dip, kit, most, length, laid: true);
            }
            // Climbing onto the ledge, its top is where a player walks on from the location's
            // ground: stairs on down to that ground where it stands over it (not into the
            // entrance pit, nor into the location's rock: then it stays as it was).
            bool topAtLocation = turn.HasValue && !straight ? !turn.Value.crest : !plan.Reversed;
            if (topAtLocation)
            {
                // Aimed where the landing meets the slope, it ends where it first steps onto the landing level: nothing past.
                StairPlan whole = plan.Copy(deepPieces: true);
                var misfits = new List<string>();
                bool climbedOn = false;
                int stairsLaid = 0;
                bool Fits(StairPlan p)
                {
                    string m = Refused(p, finished: true);
                    if (m != "") { misfits.Add(m); StairLayout.Trace?.Add("refusal: " + m); }
                    return m == "";
                }
                (StairLayout.TopFinish finish, bool bare) TopAtTheLip(List<Vector3>? lipCuts)
                {
                    misfits.Clear();
                    if (RoadNetworkGenerator.RoadsLog) LipTrace = new List<string>();
                    var lipFills = lipCuts != null ? new List<Vector3>() : null;
                    bool cutAtLip = StopAtTheLip(plan, landing, Width, kit, lipCuts, new TopArrival(ground, rules, p => Refused(p, finished: true) == ""), lipFills);
                    // Its top landing on its lip cuts, those cuts are the plan's and every reading after is on
                    // the ground the plan's cuts and fills leave (CutsOutsideFootprints + LipFills, floored under its own walks),
                    // matching what the terrain writer stores.
                    if (lipCuts is { Count: > 0 })
                    {
                        plan.Cuts.AddRange(lipCuts);
                        plan.LipCuts = new List<Vector3>(lipCuts);
                        plan.LipFills = lipFills is { Count: > 0 } ? new List<Vector3>(lipFills) : null;
                        ground = AfterWork(CutsOutsideFootprints(plan), plan.LipFills, natural, RoadEndRing.WalksOf(plan));
                        landing = naturalLanding.Over(ground);
                    }
                    string lipRefused = cutAtLip ? Refused(plan) : "";
                    if (cutAtLip && lipRefused != "") { plan.Restore(whole); (ground, landing) = (natural, naturalLanding); }
                    if (LipTrace is { } lipLines)
                    {
                        LipTrace = null;
                        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                            $"[STAIRS] lip at approach to {request.Centre}: {(cutAtLip ? lipRefused == "" ? lipCuts is { Count: > 0 } ? $"cut at the lip, on its lip cuts ({lipCuts.Count} points)" : LastStopTrimmedFloors ? "ended on the first floor that arrives" : "cut at the lip" : "cut refused (" + lipRefused + "), restored" : "not cut")}; rows {string.Join(" | ", lipLines)}"));
                    }
                    // Logged at the top they were read at: the finish may move the top (a stair climbed on and kept), and printed
                    // at the moved top, a short top read 0.37 m under the ground past it read as if the ground were a metre higher (Hildir's
                    // shelf at -2880,-5440).
                    Vector3 readAt = plan.End;
                    var (lipLeft, lipRight) = RoadNetworkGenerator.RoadsLog
                        ? StairEnds.Drops(new Vector2(readAt.x, readAt.z), StairLayout.Forward(plan.EndHeading), readAt.y, Width, ground) : (0f, 0f);
#if ROADS_TESTS
                    BeforeTopFinish?.Invoke(plan.Copy(deepPieces: true), Fits, ground);
#endif
                    int stairsBefore = plan.Stairs;
                    var finished = FinishApproachTop(plan, ground, Fits, refuseBare, rules, plan.LipCuts != null ? natural : null);
                    climbedOn = plan.Stairs > stairsBefore;
                    stairsLaid = Mathf.Max(0, plan.Stairs - stairsBefore);
                    if (RoadNetworkGenerator.RoadsLog)
                        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                            $"[STAIRS] approach to {request.Centre}: top at ({readAt.x:F1}, {readAt.y:F2}, {readAt.z:F1}), drop {lipLeft:+0.00;-0.00}/{lipRight:+0.00;-0.00}, finished {finished.finish}{(plan.End.x != readAt.x || plan.End.y != readAt.y || plan.End.z != readAt.z ? $" (top now at ({plan.End.x:F1}, {plan.End.y:F2}, {plan.End.z:F1}))" : "")}{(misfits.Count > 0 ? "; refused: " + string.Join(", ", misfits) : "")}{(finished.finish == StairLayout.TopFinish.None && StairLayout.LastStepBack is string stepBack ? "; step back: " + stepBack : "")}{(finished.bare ? "; " + NoWayOffItsTop + ", the next tried" : "")}"));
                    return finished;
                }
                // Landing earthwork is allowed but dearer: finished with no cut first. Only where that lays rows on (a stair climbed on,
                // a crest's stairs back down), leaves no way off, or ends high (its walk over the Location's arrival height by more than a
                // step: EndsHigh) is lip work tried: stopped at the lowest row whose floor lands on its lip cuts (the smallest blend,
                // LipCuts, at or under the landing's level: EndsLowAt), kept only finished with that floor off it (no stair climbed on
                // first). It ends the top where the top with no cut had no way off or ended high: an approach's top at its Location
                // ends low, a floor at or under the arrival's ground with that ground cut down to it, never a row climbed past it and a
                // stair back down, nor floors over it. Else, where it had a way off, only priced under the rows laid with no cut by the
                // one price of a way at an end (StructureEnds.Price: each step laid against the cuts' volume, StructureEnds.CutVolumeOf,
                // over the walk's width as earthwork under the way). Else laid with no cut.
                var (finish, bare) = TopAtTheLip(null);
                int rowsLaid = Mathf.CeilToInt(stairsLaid / (float)Mathf.Max(1, Mathf.RoundToInt(Width / StairLayout.PieceRun)));
                float? arrival = RoadNetworkGenerator.ArrivalHeight(request.Centre, 0f, roadEnd);
                bool high = EndsHigh(plan, arrival);
                if (bare || rowsLaid > 0 || finish == StairLayout.TopFinish.None || high)
                {
                    var (uncutFinish, uncutBare) = (finish, bare);
                    StairPlan uncut = plan.Copy(deepPieces: true);
                    var uncutMisfits = new List<string>(misfits);
                    bool uncutClimbed = climbedOn;
                    plan.Restore(whole);
                    (ground, landing) = (natural, naturalLanding);
                    var worked = new List<Vector3>();
                    (finish, bare) = TopAtTheLip(worked);
                    bool served = worked.Count > 0 && ground != natural && !bare && !climbedOn && finish == StairLayout.TopFinish.TopFloor;
                    float volume = served ? StructureEnds.CutVolumeOf(worked, p => natural(p.x, p.y)) : 0f;
                    float cutPrice = StructureEnds.Price(0, volume / Width, 0f, false, 0f), rowsPrice = StructureEnds.Price(rowsLaid, 0f, 0f, false, 0f);
                    bool lower = served && high && HighestWalk(plan) < HighestWalk(uncut) - 1e-3f;
                    bool cut = served && (uncutBare || uncutFinish == StairLayout.TopFinish.None || lower || cutPrice < rowsPrice);
                    if (RoadNetworkGenerator.RoadsLog && served)
                        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                            $"[STAIRS] lip price at approach to {request.Centre}: cuts {volume:F1} m3 ({cutPrice:F2}) against {rowsLaid} row(s) laid with no cut, finished {uncutFinish}{(uncutBare ? ", no way off" : "")}{(high ? FormattableString.Invariant($", ending high (walk {HighestWalk(uncut):F2} over arrival {arrival:F2})") : "")} ({rowsPrice:F2}): {(cut ? "cut" : "not cut")}, top {plan.End.y:F2}"));
                    if (!cut)
                    {
                        // Back to the top as finished with no cut.
                        plan.Restore(uncut);
                        (ground, landing) = (natural, naturalLanding);
                        (finish, bare, climbedOn) = (uncutFinish, uncutBare, uncutClimbed);
                        misfits.Clear();
                        misfits.AddRange(uncutMisfits);
                    }
                }
                if (bare) { t_bareRefused = true; facingBore = true; tried.Add($"{aim}: {NoWayOffItsTop}{(misfits.Count > 0 ? " (" + string.Join(", ", misfits.Distinct()) + ")" : "")}"); continue; }
            }
            else
            {
                // Coming down onto the landing, its foot is where a player walks off onto the Location's ground: finished onto it
                // by the one foot owner, as a foot with no road past it is (FinishLocationFoot: StairLayout.FinishFoot), and
                // accepted only by the end reader (RoadStairRuns.FootFinished), the mirror of a top: the layout proposes its foot's
                // height, never accepts it. On the first pass a foot no finish fits and the end reader reads unfinished is refused,
                // so the next aim, start or facing is tried; the second pass lays it without that refusal, for the road's final check to judge.
                plan.LocationMeet = FinishLocationFoot(plan, ground, p => Refused(p) == "", out bool footFinished, rules);
                if (refuseBare && !footFinished) { t_bareRefused = true; facingBore = true; tried.Add($"{aim}: {NoWayOffItsFoot}"); continue; }
            }
            why = Refused(plan, finished: topAtLocation);
            if (why != "") { facingBore = true; tried.Add($"{aim}: {why}"); continue; }
            if (offeredAhead) { LayoutsAhead.DropLocation(); offeredAhead = false; }
            if (laidIn == null && StairKit.ForPlan(plan, biome) is var stood && stood != kit
                && Approach(request, yaw, ops, planning, biome, seed, out _, rockRadius, inFootprint, rocks, keepSmallRocks, root,
                    onStairs, joinedAims, placed, stood, faceInto, refuseBare, answers, rules, keepForecourt) is RoadStairSpan inItsKit)
            {
                LastApproachSteps += spent;
                return inItsKit;
            }
            LastApproachSteps = spent;
            if (besideAnAim && laidIn == null) Count(ApproachCount.LaidBesideTheirAim);
            if (RoadNetworkGenerator.RoadsLog && topAtLocation)
            {
                var (rowDepth, deepest) = LipGap(plan, landing, Width);
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                    $"[STAIRS] lipgap approach to {request.Centre} from ({roadEnd.x:F1}, {roadEnd.y:F1}): width {Width:F0}, kit {kit.Name}, top ({plan.End.x:F1}, {plan.End.y:F2}, {plan.End.z:F1}), last stair row's exit {rowDepth:F2} m in, deepest walked edge {deepest:F2} m in"));
            }
            return Span(plan, roadEnd, request.RoadHeight, target, apron, kit, request.RoadTail.Count - 1);
        }
        }
        finally { if (offeredAhead) LayoutsAhead.DropLocation(); }
        }
        (ground, landing) = (natural, naturalLanding);
        why = string.Join("; ", tried);
        LastApproachSteps = spent;
        // Cut short by its allowance: whether the hold bore on what it did not search is not known.
        if (spent >= facingAllowance) facingBore = true;
        // None faces into the location from any aim: laid unheld, its end held as the location is turned, rather than none laid.
        // Only where some aim was searched (searched) and the hold bore on it (facingBore): a refusal after a search may come
        // of the facing hold (a tower's flight held to face in missed the raised landing's lip, and laid not facing in met
        // it), but none before one does, nor one the hold never touched.
        if (faceInto && laidIn == null && searched && facingBore)
        {
            Count(ApproachCount.ApproachFacingReruns);
            RoadStairSpan? turned = Approach(request, yaw, ops, planning, biome, seed, out string notFacing, rockRadius, inFootprint, rocks,
                keepSmallRocks, root, onStairs, joinedAims, placed, null, false, refuseBare, answers, rules, keepForecourt);
            LastApproachSteps += spent;
            if (turned != null) Count(ApproachCount.ApproachesNotFacingIn);
            else why = notFacing;
            if (turned != null) return turned;
        }
        // If keeping the door forecourt excluded every reachable approach (e.g. a narrow cliffside shelf where only a close-to-door
        // stair fits), fall back without the forecourt setback so cliffside entrances never lose reachability.
        if (keepForecourt && hasForecourtRim && faceInto && laidIn == null)
        {
            RoadStairSpan? close = Approach(request, yaw, ops, planning, biome, seed, out string closeWhy, rockRadius, inFootprint, rocks,
                keepSmallRocks, root, onStairs, joinedAims, placed, null, true, refuseBare, answers, rules, keepForecourt: false);
            LastApproachSteps += spent;
            if (close != null) return close;
            why = closeWhy;
        }
        if (laidIn == null && why.Contains(AcrossItsRoad))
        {
            Count(ApproachCount.ApproachStartsAcross);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                $"[STAIRS] across its road: approach start at ({roadEnd.x:F1}, {roadEnd.y:F1}) to {request.Centre}, arriving {request.Arriving:F0}"));
        }
        return null;
    }

    /// <summary>
    /// How an approach staircase arrives at a location's landing (one owner): its last flight faces into the location, toward its
    /// centre, climbing onto the landing or coming down onto it (StairLayout.ArrivalHeld holds the flight's last stairs, and
    /// every floor walked after them, within 90 degrees of it, as seen from where it arrives: from along a tangent to the location's
    /// radius up to straight in, never away, StairLayout.ArrivalSteps). Not held to the location's turn (its yaw turned round),
    /// nor at its last piece only: that faces into a cave's mouth but not into a tower from its side (the staircase down to the
    /// Mountain tower at -1917,6724, yaw 247.5, comes round the tower onto the landing's lip to its north west, and turns
    /// toward the location rather than along the tower's wall into it).
    /// </summary>
    internal static Vector2 IntoTheLocation(PlacedLocationShape shape) => IntoTheLocation(shape.Centre);

    /// <summary>
    /// The heading an approach arriving at an entrance's landing is held to (approach ends
    /// held to the entrance's heading, not the Location's centre): straight in at its door, back along its front
    /// (<see cref="PlacedLocationShape.Front"/>, the way the walk in leaves its landing, <see cref="PlacedLocationShape.DoorStairs"/>).
    /// In game a 4 m staircase down to a crypt ended beside its mouth, its end turned off the way in. Held as
    /// <see cref="IntoTheLocation"/>'s bearing is (StairLayout.ArrivalHeld: its last stairs and every floor after them within
    /// <see cref="StairLayout.ArrivalSteps"/> of it), every path through it (the straight layout, its feet laid any way, a crest's
    /// or a valley's second leg). Null at a Location's fallback or one with no entrance: faced into its centre.
    /// </summary>
    internal static float? IntoTheEntrance(PlacedLocationShape shape) =>
        shape.Door.HasValue && shape.Entrance >= 0 ? StairLayout.Bearing(new Vector2(0f, 0f), -shape.Front) : null;

    /// <summary>The same for a location's levelled ground as a whole, coming onto the apron round its <paramref name="centre"/>
    /// (its fallback, the levelled area).</summary>
    internal static Vector2 IntoTheLocation(Vector2 centre) => centre;

    /// <summary>An approach held to face into its location (<see cref="IntoTheLocation"/>) is not the worse at its road's end for it:
    /// one set off from the road on a pad of floors (no stair out of the road reached the landing facing in, StairLayout.Build)
    /// is refused, and laid unheld where none faces in (<see cref="ApproachesNotFacingIn"/>). Its floors would stand flush with
    /// the road and be dropped as buried once the ground settled (PlacedLandingStairTests'
    /// TheValidWalkSurvivesSettlementFirstBuildReloadAndZoneReplay).</summary>
    internal const string HeldOnAPad = "held: set off on a pad";

    /// <summary>
    /// What an approach's layouts keep to (<see cref="PlanPlacedLocationApproach"/>), made from the location's shape on the ground the
    /// layouts are laid on and nothing else: the location's rock and pit (<see cref="Allowed"/>, every piece's centre a filler's
    /// reach further off, <see cref="Kept"/>), the landing level with the ground beside the mouth (<see cref="Landing"/>),
    /// which a top climbing to it finishes on as soon as it steps onto it (<see cref="OnLanding"/>: the lip met sooner is as
    /// good) and comes no further onto than its lip (<see cref="WithinLip"/>, every piece's centre and its top's exit edge,
    /// as the plan is refused there, <see cref="PastTheLip"/>), and over a raised landing, its surface (<see cref="RaisedSurface"/>).
    /// </summary>
    internal sealed class ApproachBounds
    {
        public readonly PlacedLocationShape Shape;
        public readonly LayoutGround Ground;
        public readonly PlacedLocationShape.LandingRegion Landing;
        public readonly float DoorSetback;
        public readonly Func<Vector2, bool> WithinLip, Kept, OnLanding;
        public readonly StairLayout.SurfaceRule RaisedSurface;

        public ApproachBounds(PlacedLocationShape shape, LayoutGround ground, float doorSetback = 0f)
        {
            Shape = shape;
            Ground = ground;
            DoorSetback = doorSetback;
            PlacedLocationShape.LandingRegion landing = Landing = shape.ConnectedLanding(ground.Read, PlacedLocationShape.LevelGroundClearance);
            Vector2? door = doorSetback > 0f ? shape.Door : null;
            float doorSetbackSq = doorSetback * doorSetback;
            PlacedLocationShape.Walker fillerWalker = PlacedLocationShape.Walker.Stairs(FillerReach);
            WithinLip = p => landing.WithinDepth(p, RoadStairRuns.LipReach + 0.01f);
            Kept = p =>
            {
                if (door is Vector2 d)
                {
                    float dx = p.x - d.x, dy = p.y - d.y;
                    float dSq = dx * dx + dy * dy;
                    if (dSq < doorSetbackSq - 1e-3f || (dSq <= doorSetbackSq + 1e-3f && Vector2.Distance(p, d) < doorSetback))
                        return false;
                }
                return shape.Allows(p, fillerWalker) && WithinLip(p);
            };
            OnLanding = landing.Contains;
            // Refused only on the landing's cells (LandingRegion.Contains: a point within half a cell of one).
            RaisedSurface = new StairLayout.SurfaceRule(sample => RaisedLandingSurfaceAllowed(sample, landing), landing.CellsBox());
        }

        /// <summary>Clear of the location's pit and rock by <paramref name="margin"/> (PlacedLocationShape.Allowed).</summary>
        public bool Allowed(Vector2 p, float margin) => Shape.Allows(p, PlacedLocationShape.Walker.Stairs(margin));
    }

    /// <summary>What the first of a laid approach's pieces (its supports aside) whose centre stands in the location's pit or rock
    /// runs into, as the shape reads it (PlacedLocationShape.KeepsOff with no margin, as ApproachBounds.Allowed at 0: a built piece,
    /// a boulder, its entrance, or only its radius); "" where none does. The search keeps every piece's centre a filler's reach off
    /// (ApproachBounds.Kept); a turn's fillers and a top's finish come after it and are refused here, saying what they hit.</summary>
    internal static string InItsRock(StairPlan laid, PlacedLocationShape shape)
    {
        foreach (StairPiece pc in laid.Pieces)
        {
            if (pc.Kind == StairPieceKind.Support) continue;
            string hit = shape.KeepsOff(new Vector2(pc.Position.x, pc.Position.z), PlacedLocationShape.Walker.Stairs(0f));
            if (hit != "") return hit;
        }
        return "";
    }

    private static StairKeepOut? KeepOutOfLeg(StairPlan first)
    {
        var boxes = new List<StairKeepOut.Box>();
        foreach (StairPiece p in first.Pieces)
        {
            if (!p.Walked) continue;
            var (back, heading, across, depth, _) = StairLayout.Footprint(p);
            Vector2 f = StairLayout.Forward(heading);
            float halfAlong = depth * 0.5f - StairLayout.OverlapTolerance;
            float halfAcross = across * 0.5f - StairLayout.OverlapTolerance;
            if (halfAlong <= 0f || halfAcross <= 0f) continue;
            boxes.Add(new StairKeepOut.Box(back + f * (depth * 0.5f), f, halfAlong, halfAcross,
                float.NegativeInfinity, float.PositiveInfinity, StructurePieceKind.StairStep, StairKeepOut.Source.Structure));
        }
        return boxes.Count == 0 ? null : s_plans.Bodies(boxes);
    }

    /// <summary>One leg of a way onto a placed location's landing, laid through the layouts made this generation
    /// (<see cref="PlanCache"/>), as every road staircase is: an approach is searched again on every trial of its road's
    /// approach, retry and replan, and each leg afresh each time before.</summary>
    private static StairPlan FromLocation(LocationLay lay, StretchAnswers? answers) => s_plans.Laid(lay, answers);

    /// <summary>How many approach legs this generation are kept (tests).</summary>
    internal static int LocationLaysKept => s_plans.LocationLays;

    /// <summary>
    /// One leg of an approach (<see cref="FromLocation"/>), and its key in <see cref="PlanCache"/>: the call itself, every argument
    /// <see cref="Lay"/> passes to <see cref="StairLayout.Build"/>, compared bit for bit, the bounds it keeps to by the location's
    /// shape and the ground they and it are laid on (<see cref="ApproachBounds"/>, made from those alone), and what else it
    /// reads as it stands when the call is made: the ground's <see cref="GroundGeneration"/>, the ledge price setting
    /// (StairLayout.UnpricedLedge) and the end guard's reach (StairLayout.EndGuardReach), as <see cref="RowLay"/>.
    /// </summary>
    internal sealed class LocationLay : IEquatable<LocationLay>, AmongBodies<LocationLay>.IKey
    {
        public readonly Vector2 From, To;
        public readonly ApproachBounds Bounds;
        public readonly StairKit Kit;
        public readonly float Width;
        public readonly int Legs;
        public readonly float? Arriving, Leaving;
        public readonly Vector2[]? Corridor;
        public readonly int Total, Stall, TopLandings;
        public readonly bool SunkFoot;
        public readonly float MaxBuried;
        public readonly float? ArriveWithin;
        public readonly bool OnLanding, RaisedArrival;
        public readonly StairContinuation? After;
        public readonly float? Facing;
        public readonly RoadEndRing? Ring;
        public readonly Vector2? IntoLocation;
        /// <summary>The entrance's heading in, held in place of the bearing to <see cref="IntoLocation"/> (<see cref="IntoTheEntrance"/>).</summary>
        public readonly float? IntoHeading;
        public readonly int Generation;
        public readonly bool UnpricedLedge;
        public readonly float EndGuardReach;
        /// <summary>The bodies its walk keeps out of where it is asked, and what they are made of, compared
        /// (StairKeepOut.ForRoadStairs, as RoadStairRuns.PlanKey). Null and empty where there are none.</summary>
        public readonly StairKeepOut? KeepOut;
        public readonly int RestFloors;
        private readonly int m_hash;

        internal LocationLay(Vector2 from, Vector2 to, ApproachBounds bounds, StairKit kit, float width, int legs, float? arriving, float? leaving,
            IReadOnlyList<Vector2>? corridor, int total, int stall, int topLandings, bool sunkFoot, float maxBuried, float? arriveWithin,
            bool onLanding, bool raisedArrival, StairContinuation? after, float? facing, RoadEndRing? ring, Vector2? intoLocation,
            int generation, bool unpricedLedge, float endGuardReach, StairKeepOut? keepOut, float? intoHeading = null, int? restFloors = null)
        {
            IntoHeading = intoHeading;
            (From, To, Bounds, Kit, Width, Legs, Arriving, Leaving) = (from, to, bounds, kit, width, legs, arriving, leaving);
            Corridor = corridor?.ToArray();
            (Total, Stall, TopLandings, SunkFoot, MaxBuried, ArriveWithin) = (total, stall, topLandings, sunkFoot, maxBuried, arriveWithin);
            (OnLanding, RaisedArrival, After, Facing, Ring, IntoLocation) = (onLanding, raisedArrival, after, facing, ring, intoLocation);
            (Generation, UnpricedLedge, EndGuardReach) = (generation, unpricedLedge, endGuardReach);
            KeepOut = keepOut;
            RestFloors = restFloors ?? StairLayout.RestFloors;
            unchecked
            {
                int h = Bits(From.x) * 31 + Bits(From.y);
                h = (h * 31 + Bits(To.x)) * 31 + Bits(To.y);
                m_hash = h * 31 + (Corridor?.Length ?? -1);
            }
        }

        /// <summary>The leg itself, from this call's arguments alone; <paramref name="answers"/>, what holds up its pieces as its
        /// approach's other legs chose it on its ground (StairLayout.Build's answers), change nothing of it.</summary>
        public StairPlan Lay(StairSupport.Answers? answers = null)
        {
            // Its walk kept out of the bodies it was asked with, on whichever thread lays it.
            StairKeepOut? keptOut = StairLayout.KeptOut;
            if (KeepOut != null) StairLayout.KeptOut = KeepOut;
            try
            {
                return StairLayout.Build(From, To, Bounds.Ground.Read, Width, Kit, Legs, Arriving, Leaving, Corridor == null ? null : new List<Vector2>(Corridor),
                    Total, Stall, TopLandings, SunkFoot, MaxBuried, ArriveWithin, Bounds.Kept, after: After, facing: Facing,
                    surfaceAllowed: RaisedArrival ? Bounds.RaisedSurface : null, exitAllowed: Bounds.WithinLip, ring: Ring, intoLocation: IntoLocation,
                    onLanding: OnLanding ? Bounds.OnLanding : null, answers: answers, intoHeading: IntoHeading, restFloors: RestFloors);
            }
            finally { StairLayout.KeptOut = keptOut; }
        }

        /// <summary>This call with its end not held.</summary>
        internal LocationLay EndNotHeld() => new(From, To, Bounds, Kit, Width, Legs, Arriving, null, Corridor, Total, Stall, TopLandings, SunkFoot, MaxBuried, ArriveWithin,
            OnLanding, RaisedArrival, After, Facing, Ring, IntoLocation, Generation, UnpricedLedge, EndGuardReach, KeepOut, IntoHeading, RestFloors);

        private static int Bits(float v) => TerrainFingerprint.Bits(v);
        private static bool Same(float a, float b) => Bits(a) == Bits(b);
        private static bool Same(Vector2 a, Vector2 b) => Same(a.x, b.x) && Same(a.y, b.y);
        private static bool Same(float? a, float? b) => a.HasValue == b.HasValue && (!a.HasValue || Same(a.Value, b!.Value));
        private static bool Same(Vector2? a, Vector2? b) => a.HasValue == b.HasValue && (!a.HasValue || Same(a.Value, b!.Value));
        private static bool Same(StairContinuation? a, StairContinuation? b) =>
            a.HasValue == b.HasValue && (a is not StairContinuation r || b is StairContinuation o
                && Same(r.Edge, o.Edge) && Same(r.Heading, o.Heading) && Same(r.Height, o.Height) && r.Kind == o.Kind && r.Rows == o.Rows);
        private static bool Same(RoadEndRing? a, RoadEndRing? b) =>
            a.HasValue == b.HasValue && (a is not RoadEndRing r || b is RoadEndRing o
                && Same(r.Centre, o.Centre) && Same(r.Travel, o.Travel) && Same(r.Height, o.Height) && Same(r.Radius, o.Radius) && r.Through == o.Through);

        public bool Equals(LocationLay? o) => Matches(o, bodies: true);

        /// <summary>The same call but the bodies its walk keeps out of (AmongBodies).</summary>
        bool AmongBodies<LocationLay>.IKey.SameButBodies(LocationLay other) => Matches(other, bodies: false);

        /// <summary>A road staircase's bodies (StairKeepOut.ForRoadStairs), or null where there are none.</summary>
        StairKeepOut? AmongBodies<LocationLay>.IKey.Bodies => KeepOut;

        private bool Matches(LocationLay? o, bool bodies)
        {
            if (o is null) return false;
            if (ReferenceEquals(this, o)) return true;
            if (m_hash != o.m_hash || !ReferenceEquals(Kit, o.Kit) || !ReferenceEquals(Bounds.Shape, o.Bounds.Shape) || !Bounds.Ground.Equals(o.Bounds.Ground) || !Same(Bounds.DoorSetback, o.Bounds.DoorSetback)) return false;
            if (!Same(From, o.From) || !Same(To, o.To) || !Same(Width, o.Width) || Legs != o.Legs || !Same(Arriving, o.Arriving) || !Same(Leaving, o.Leaving)) return false;
            if (Total != o.Total || Stall != o.Stall || TopLandings != o.TopLandings || SunkFoot != o.SunkFoot || !Same(MaxBuried, o.MaxBuried)) return false;
            if (!Same(ArriveWithin, o.ArriveWithin) || OnLanding != o.OnLanding || RaisedArrival != o.RaisedArrival || !Same(After, o.After)) return false;
            if (!Same(Facing, o.Facing) || !Same(Ring, o.Ring) || !Same(IntoLocation, o.IntoLocation) || !Same(IntoHeading, o.IntoHeading)) return false;
            if (Generation != o.Generation || UnpricedLedge != o.UnpricedLedge || !Same(EndGuardReach, o.EndGuardReach) || RestFloors != o.RestFloors) return false;
            if (!SameBodies(KeepOut, o.KeepOut, exact: bodies)) return false;
            if (Corridor == null || o.Corridor == null) return Corridor == null && o.Corridor == null;
            if (Corridor.Length != o.Corridor.Length) return false;
            for (int i = 0; i < Corridor.Length; i++) if (!Same(Corridor[i], o.Corridor[i])) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is LocationLay o && Equals(o);
        public override int GetHashCode() => m_hash;
    }

    /// <summary>An approach whose top no finish fits (<see cref="FinishOverLedge"/>) and has no way off as laid (StairEnds: a bare
    /// stair, or floors with no edge stepped off).</summary>
    internal const string NoWayOffItsTop = "no way off its top";

    /// <summary>An approach down onto its Location whose foot no finish fits and the end reader reads unfinished there
    /// (<see cref="FinishLocationFoot"/>, <see cref="FootFinished"/>): the mirror of <see cref="NoWayOffItsTop"/>.</summary>
    internal const string NoWayOffItsFoot = "no way off its foot";

    /// <summary>The top end of <paramref name="plan"/> as the end reader reads it on <paramref name="ground"/>
    /// (<see cref="Ends"/>), or null where it has no walked piece.</summary>
    internal static StairEnds.End? TopEnd(StairPlan plan, Func<float, float, float> ground, RoadRules rules) =>
        ReadEnds(plan, ground, rules)?.Find(e => e.Top);

    /// <summary>Whether a walker steps off <paramref name="plan"/>'s top by the end reader (<see cref="TopEnd"/>: not a miss nor
    /// a gap; a plan with no walked piece is not judged). An approach's first pass refuses a top with no finish and none
    /// (<see cref="FinishApproachTop"/>); a floor a top's finish lays is asked more (<see cref="TopFinished"/>).</summary>
    internal static bool WayOffItsTop(StairPlan plan, Func<float, float, float> ground, RoadRules rules) =>
        TopEnd(plan, ground, rules) is not { Verdict: not StairEnds.Verdict.Ok };

    /// <summary>Whether <paramref name="plan"/>'s top is finished by the end reader (<see cref="TopEnd"/>): a way off it (not a
    /// miss nor a gap) and finished as its rule chose (StairEnds.Unfinished: a stair down's case with no stair down is not), the
    /// verdict the end audit gives it, as a foot's finish asks it (<see cref="FootFinished"/>); a plan with no walked piece is
    /// not judged. Every top's finish asks it of a floor it lays (StairLayout.FinishTop's wayOff): a road's
    /// (<see cref="TopOntoSurface"/>) and an approach's, both its passes (<see cref="FinishOverLedge"/>). With a way off alone
    /// (<see cref="WayOffItsTop"/>), floors laid on in a stair down's case were kept where the end still needed its stair down,
    /// and the audit read the top unfinished. Nor is a top whose finish walks a level run past a rest (<see cref="WalksPastARest"/>,
    /// the final check's rule): its next case is tried, where the road was refused whole at the final check (a search's 4 top
    /// rows and a finish's floor on are 5).</summary>
    internal static bool TopFinished(StairPlan plan, Func<float, float, float> ground, RoadRules rules) =>
        (TopEnd(plan, ground, rules) is not StairEnds.End end || StairEnds.Finished(end)) && !WalksPastARest(plan, ground, top: true, rules);

    /// <summary>An approach whose finished top has not reached the landing as the network reaches it (PlacedLocationShape.Arrives).</summary>
    internal const string DoesNotReachTheLanding = "does not reach the landing";

    /// <summary>An approach whose top stands under the Location's own rock: inside a cave, past its mouth
    /// (PlacedLocationShape.UnderItsRock).</summary>
    internal const string UnderTheRock = "its top under the location's rock";

    /// <summary>An approach to an entrance with no end on its landing clear of the Location (PlacedLocationShape.Ends).</summary>
    internal const string NoEndClear = "no end on its landing clear of it (under its rock, past its mouth)";

    /// <summary>Where an approach's walker steps off its top: its top's exit edge, else its end (the landing side of the plan).</summary>
    internal static Vector2 TopOf(StairPlan plan) =>
        StairLayout.Terminal(plan) is { } exit ? new Vector2(exit.Edge.x, exit.Edge.z) : new Vector2(plan.End.x, plan.End.z);

    /// <summary>The height a walker steps off an approach's top at (<see cref="TopOf"/>): its top's exit edge, else its end.</summary>
    internal static float TopHeightOf(StairPlan plan) =>
        StairLayout.Terminal(plan) is { } exit ? exit.Edge.y : plan.End.y;

    /// <summary>How many stalls' worth of search steps (LocationApproachRequest.Stall each) an approach held to face into its location
    /// may spend, every landing and start together, before it is laid again not facing in (PlanPlacedLocationApproach): a
    /// landing the hold turns away is searched until it stalls, so about this many landings are searched facing in. On the
    /// tests' grounds the approaches laid facing in spent at most 8223 steps but one (24108, its fourth landing).</summary>
    internal const int FacingStalls = 4;

    /// <summary>
    /// Whether a layout held to face into its location (<see cref="IntoTheLocation"/>) was refused for burial at the point it was
    /// aimed at on the landing: laid up from there to a road above (Reversed), no first piece off it fitted and some, facing
    /// in, stood deeper in the ground than the search allows (StairPlan.FitOffRoot, BuriedOffRoot). The saved tower's road's
    /// end 26 m out at 337.5 degrees (TowerPlacedFirstTests): from its first aims, the lip at the foot of the bank north west
    /// of the landing (-4803,1743) and the level landing (-4796,1733), every first stair facing in stood in the bank, and the
    /// approach was laid not facing in, 65 degrees off; 2 m along the lip from the level landing one faces in.
    /// </summary>
    internal static bool BuriedAtItsAim(StairPlan plan) => !plan.Reached && plan.Reversed && plan.FitOffRoot == 0 && plan.BuriedOffRoot > 0;

    /// <summary>
    /// How far apart the points beside a buried aim are tried (<see cref="BesideOnTheLip"/>): 0.6 of a piece's width
    /// (StairLayout.PieceRun), so each try sets the first stair's 2 m on ground more than half new and no strip of the bank a
    /// piece wide is stepped over between two tries.
    /// </summary>
    public const float LipStep = 0.6f * StairLayout.PieceRun;

    /// <summary>
    /// How many steps (<see cref="LipStep"/>) from a buried aim the points beside it are tried, either way: 1.2, 2.4 and
    /// 3.6 m, out past the landings aimed at apart (PlacedLocationShape.LandingApart, 3 m), so beyond that the next aim's
    /// neighbourhood is the next aim's own, and well within the reach a ledge's arrival may finish from its aim
    /// (<see cref="LedgeReach"/>). Tried within the approach's facing allowance (<see cref="FacingStalls"/>), so the approach
    /// costs no more for them.
    /// </summary>
    public const int LipSteps = 3;

    /// <summary>
    /// The points beside <paramref name="aim"/> on the landing's lip, nearest first, at most two per step (<see cref="LipSteps"/>):
    /// each <see cref="LipStep"/> or more from the aim and from each other, and at most LipSteps steps from the aim (and
    /// half a step more, the lip's cells standing on a whole-metre lattice). They are the aim moved along the lip's run
    /// (square to the outward of the lip cells within a metre and a half) where that stays on the landing within its lip
    /// (<see cref="WithinLip"/>), and the lip's own cells: along the run alone, the tower's lip cell at -4803,1743, at the end
    /// of a spur of the landing with the lip's row 3 m south of it, found nothing beside it. <c>along</c>: the distance,
    /// signed by the side of the run.
    /// </summary>
    internal static List<(float along, Vector2 at)> BesideOnTheLip(PlacedLocationShape.LandingRegion landing, Vector2 aim)
    {
        var beside = new List<(float along, Vector2 at)>();
        if (landing.Lip.Count == 0) return beside;
        Vector2 outward = new Vector2(0f, 0f);
        foreach (var (cell, o) in landing.Lip)
            if (Vector2.Distance(cell, aim) <= 1.5f) outward += o;
        if (outward.sqrMagnitude < 1e-4f) outward = landing.Lip.OrderBy(l => Vector2.Distance(l.at, aim)).First().outward;
        Vector2 run = outward.sqrMagnitude < 1e-4f ? new Vector2(1f, 0f) : new Vector2(-outward.y, outward.x).normalized;
        float most = LipSteps * LipStep + LipStep / 2f;
        var candidates = new List<(float along, Vector2 at)>();
        for (int k = 1; k <= LipSteps; k++)
            foreach (float side in new[] { 1f, -1f })
            {
                Vector2 p = aim + run * (side * k * LipStep);
                if (landing.Contains(p) && WithinLip(landing.Depth(p))) candidates.Add((side * k * LipStep, p));
            }
        foreach (var (cell, _) in landing.Lip)
        {
            float d = Vector2.Distance(cell, aim);
            if (d >= LipStep - 0.01f && d <= most) candidates.Add((Vector2.Dot(cell - aim, run) < 0f ? -d : d, cell));
        }
        foreach (var c in candidates.OrderBy(c => FloatBits.Abs(c.along)).ThenBy(c => c.along < 0f).ThenBy(c => c.at.x).ThenBy(c => c.at.y))
        {
            if (beside.Exists(b => Vector2.Distance(b.at, c.at) < LipStep - 0.01f)) continue;
            beside.Add(c);
            if (beside.Count == 2 * LipSteps) break;
        }
        return beside;
    }

    /// <summary>Aims this generation whose layout held to face into the location was refused for burial at them
    /// (<see cref="BuriedAtItsAim"/>), and the points beside them tried (<see cref="BesideOnTheLip"/>);
    /// <see cref="LaidBesideTheirAim"/> counts the approaches laid from one of those points.</summary>
    public static int AimsBuried, LaidBesideTheirAim;
    /// <summary>Approaches searched again not facing into their location after no layout facing in was laid, laid or not;
    /// <see cref="ApproachesNotFacingIn"/> counts those laid.</summary>
    public static int ApproachFacingReruns;

    /// <summary>Whether a staircase laid up from its road's end sets off on a pad of floors (<see cref="HeldOnAPad"/>).</summary>
    internal static bool SetsOffOnAPad(StairPlan plan) => !plan.Reversed && plan.StartsOnFloor;

    /// <summary>Approaches laid this generation whose last flight could not face into the location from any aim
    /// (<see cref="IntoTheLocation"/>), laid unheld: the end held as the location is turned, or free.</summary>
    public static int ApproachesNotFacingIn;

    /// <summary>
    /// How deep the ground stands over an approach's walked pieces where no earthwork uncovers them (one owner, with the
    /// search's reading of each piece, StairLayout.Cover: the whole walking surface, its edges included), point by point over
    /// <paramref name="ground"/>: every piece but its supports, the steps sunk under its feet (StairPiece.Sunk; a crest's second
    /// staircase has its own, at the landing) and a top stair stepping down onto
    /// what it meets (StairLayout.Terminal, descending): both buried on purpose, a foot set into the ground it comes off or
    /// onto (its high edge is judged by RaisedLandingWalk).
    /// </summary>
    internal static IEnumerable<(StairPiece piece, Vector3 at, float depth)> CoverSamples(StairPlan plan, Func<float, float, float> ground)
    {
        StairLayout.TerminalExit? exit = StairLayout.Terminal(plan);
        for (int i = plan.SunkPieces; i < plan.Pieces.Count; i++)
        {
            StairPiece p = plan.Pieces[i];
            if (p.Kind == StairPieceKind.Support || p.Sunk || exit != null && exit.Descending && exit.Pieces.Contains(p)) continue;
            foreach (var (at, depth) in StairLayout.Cover(StairLayout.WalkingSurface(p), ground)) yield return (p, at, depth);
        }
    }

    /// <summary>The deepest <see cref="CoverSamples"/> reads where <paramref name="where"/> holds (a placed location's footprint,
    /// which the terrain writer leaves alone; everywhere where null), over the ground the search read: across the road's end
    /// that is the road's (RoadEndRing.RoadsGround), as the road's earthwork levels it.</summary>
    internal static float Cover(StairPlan plan, Func<float, float, float> ground, Func<Vector2, float, bool>? where = null)
    {
        float deepest = 0f;
        if (plan.Ring is RoadEndRing ring) ground = ring.RoadsGround(ground);
        foreach (var (_, at, depth) in CoverSamples(plan, ground))
            if (depth > deepest && (where == null || where(new Vector2(at.x, at.z), at.y - StairLayout.CutBelowSurface))) deepest = depth;
        return deepest;
    }

    // The placed-approach validity owner, shared by final finish acceptance and precise regression controls.
    internal static (bool clear, bool arrival) RaisedLandingWalk(StairPlan plan, PlacedLocationShape.LandingRegion landing)
    {
        bool clear=true;
        var exit=StairLayout.Terminal(plan);
        Vector2 edge=exit==null ? default : new Vector2(exit.Edge.x,exit.Edge.z);
        bool near=exit!=null && exit.ForwardEdge.Any(s=>landing.Near(new Vector2(s.x,s.z),StairLayout.SurfaceSpacing));
        // A stair down onto the landing: the one descending-finish acceptance of every top (StairLayout.StepsDownStraightOnto:
        // onto the ground, straight on) on the landing's heights, its high edge by the landing's own surface rule.
        bool contact=exit!=null && near
            && StairLayout.StepsDownStraightOnto(plan,(x,z)=>landing.Height(new Vector2(x,z)),s=>RaisedLandingSurfaceAllowed(s,landing));
        for(int i=plan.SunkPieces;i<plan.Pieces.Count;i++)
        {
            StairPiece piece=plan.Pieces[i];
            if(contact && exit!.Pieces.Contains(piece))continue;
            if(StairLayout.WalkingSurface(piece).Any(s=>!RaisedLandingSurfaceAllowed(s,landing)))clear=false;
        }
        // A floor top, and a stair down (the contact above), at its own far corners (the finish the rule lays where a floor off
        // the stair before it would stand), a stair's off its edge.
        Vector2 from=exit!=null && exit.Pieces[0].Kind==StairPieceKind.Landing ? edge-exit.Direction*exit.Depth : edge;
        bool arrival=exit!=null && near && (contact || !exit.Descending
            && StairEnds.Lands(from,exit.Direction,exit.Edge.y,exit.Width,(x,z)=>landing.Height(new Vector2(x,z))));
        return(clear,arrival);
    }

    /// <summary>The two far corners of the floor off an exit edge (StairEnds.Corners, the one place the ground off it is read).</summary>
    private static Vector2[] Corners(Vector2 edge, Vector2 dir, float width)
    {
        var (l, r) = StairEnds.Corners(edge, dir, width);
        return new[] { l, r };
    }

    /// <summary>Whether an approach's walking sample may stand where it does over a raised landing: off the landing, or no more
    /// than a step (StairLayout.StepUp) under its ground, the step a walker takes up onto it. Held to a centimetre, an approach
    /// climbing a cliff to a stone tower's landing (-840,-4550) whose top stood 0.17 m under the landing (its rises are whole
    /// metres from its road) could lay no floor onto it, and was laid with a top floor at the landing's corner with no way off.</summary>
    internal static bool RaisedLandingSurfaceAllowed(Vector3 sample, PlacedLocationShape.LandingRegion landing)
    {
        Vector2 at = new Vector2(sample.x, sample.z);
        return !landing.Contains(at) || SurfaceUnderGroundAllowed(sample.y, landing.Height(at));
    }

    /// <summary>Whether a walking surface at <paramref name="surface"/> may stand where the ground is <paramref name="ground"/>:
    /// no more than a step (StairLayout.StepUp) under it, the step a walker takes up onto it (ground not read: refused). The one
    /// allowance for a walk sunk under the ground: an approach's walk over its raised landing (<see cref="RaisedLandingSurfaceAllowed"/>)
    /// and a floor that need not land by its own edges, carrying the walk to its stair down (StairLayout.AddTopFloor's onward
    /// floor, at its corners: up to a step).</summary>
    internal static bool SurfaceUnderGroundAllowed(float surface, float ground) => StairLayout.WithinStepUnder(surface, ground);

    /// <summary>
    /// An approach climbing to a location's landing ends on the first walked piece, from its foot, whose step off its far edge
    /// is onto the landing level with it, within the lip (<see cref="WithinLip"/>): the far corners of the floor off it (a
    /// floor's own; StairEnds.Corners, the one reader) on the landing region (<see cref="PlacedLocationShape.LandingRegion"/>), and a floor
    /// there landing on it by the end rule (StairEnds.Lands, as a top floor is laid). Every walked piece laid on past it at or over its height
    /// goes (StairLayout.TrimAbove), its top set there; the top is finished from there (<see cref="FinishOverLedge"/>). In
    /// game: a cave's approach whose top stair at 1600.2,157.2,6920.2 stood level with the landing went on, turned onto a
    /// floor and stepped back down off it toward the cave's mouth; the lip is where its top stair ends, one floor laid on
    /// from it level with the ground and nothing past it. Returns whether it cut anything.
    /// With <paramref name="lipCuts"/> given, a row whose floor does not land on the landing's natural ground lands
    /// on it as the floor's own cuts leave it (<see cref="LipCuts"/>): it is stopped at, and those cuts are handed back in
    /// <paramref name="lipCuts"/> (returning true though nothing above it was cut, where it is the top row itself); the caller
    /// finishes and judges its top on that ground. A row landing on the natural ground is stopped at with no cuts.
    /// With <paramref name="arrival"/> given and no row stopped at on the landing, nothing is laid past the first floor that
    /// arrives either (<see cref="FirstFloorThatArrives"/>): returns true where floors were taken away.
    /// </summary>
    internal static bool StopAtTheLip(StairPlan plan, PlacedLocationShape.LandingRegion landing, float width, StairKit kit,
        List<Vector3>? lipCuts = null, TopArrival? arrival = null, List<Vector3>? lipFills = null)
    {
        LastStopTrimmedFloors = false;
        if (!plan.Reached || plan.Reversed) return false;
        int last = plan.Pieces.FindLastIndex(p => p.Kind is StairPieceKind.Stair or StairPieceKind.Landing);
        // The top row too, which lands only on its cuts (on its natural ground nothing is cut).
        for (int i = plan.SunkPieces; i < last || lipCuts != null && i == last; i++)
        {
            StairPiece piece = plan.Pieces[i];
            if (piece.Kind is not (StairPieceKind.Stair or StairPieceKind.Landing)) continue;
            // A wide staircase's lane piece read as its row, the cut keeping its every lane (StairLayout.RowExit).
            var (edge, heading, surface) = StairLayout.RowExit(plan, i, width, out int rowLast);
            Vector2 dir = StairLayout.Forward(heading);
            if (!WithinLip(landing.Depth(edge))) continue;
            // A stair by the floor off it, a floor by its own far corners.
            Vector2 from = piece.Kind == StairPieceKind.Landing ? edge - dir * StairLayout.Footprint(piece).depth : edge;
            bool onIt = Corners(from, dir, width).All(landing.Contains);
            bool lands = onIt && StairEnds.Lands(from, dir, surface, width, (x, z) => landing.Height(new Vector2(x, z)));
            // Lip work: or on the landing as the floor's own cuts leave it, the ground on past it to the landing blended by them
            // (LipCuts).
            float deepest = 0f;
            string? noCuts = null;
            List<Vector3> fills = new();
            List<Vector3>? cuts = !lands && lipCuts != null ? LipCuts(from, dir, surface, width, landing, out deepest, out noCuts, out fills) : null;
            if (LipTrace is { } trace)
            {
                var (dl, dr) = StairEnds.Drops(from, dir, surface, width, (x, z) => landing.Height(new Vector2(x, z)));
                trace.Add(FormattableString.Invariant($"#{i} {piece.Kind} ({edge.x:F1}, {surface:F2}, {edge.y:F1}) {landing.Depth(edge):F2} m in, corners {(onIt ? "on" : "off")} the landing, drops {dl:+0.00;-0.00}/{dr:+0.00;-0.00}{(lands ? ", lands" : cuts != null ? ", lands on its cuts" : noCuts != null ? ", no lip cuts: " + noCuts : "")}"));
            }
            if (!lands && cuts == null) continue;
            int trimmed = StairLayout.TrimAbove(plan, rowLast, false, kit, width);
            if (trimmed == 0 && cuts == null) return false;
            plan.End = new Vector3(edge.x, surface, edge.y);
            plan.EndHeading = heading;
            if (cuts != null) { lipCuts!.AddRange(cuts); lipFills?.AddRange(fills); plan.MaxCut = Mathf.Max(plan.MaxCut, deepest); }
            return true;
        }
        return arrival is TopArrival judges && FirstFloorThatArrives(plan, width, kit, judges);
    }

    /// <summary>What judges an approach's top arriving (<see cref="FirstFloorThatArrives"/>): the ground it is laid on, the rules
    /// the end owner reads with, and the approach's own refusals of a finished top (<paramref name="Arrives"/>:
    /// PlacedLocationShape.TopArrives, the one "landing reached" owner, among them).</summary>
    internal readonly record struct TopArrival(Func<float, float, float> Ground, RoadRules Rules, Func<StairPlan, bool> Arrives);

    /// <summary>Whether the last <see cref="StopAtTheLip"/> ended its top on the first floor that arrives (log only).</summary>
    [ThreadStatic] internal static bool LastStopTrimmedFloors;

    /// <summary>
    /// Nothing past the first floor that arrives (a cave's approach that lays its 4x4 pad ends there, rather than turning on it
    /// and laying 4 floors more toward the cave; nothing is blended or cut). The layout's search ends a top only where its front edge stands within its reach of the aim
    /// (StairLayout.Arrived), and lays floors on until it does; the owners of a top judge more than its front. Of the floor rows
    /// laid past the last stair, with only level floors past them, the first in walk order whose top as the end there (every
    /// walked piece past it at or over its height taken away, StairLayout.TrimAbove) is (a) finished with a way off by the end
    /// owner (<see cref="TopFinished"/>: StairEnds.Read, any edge within a step, its room beyond along the real way off) and
    /// (b) accepted by the approach's refusals of a finished top (<see cref="TopArrival.Arrives"/>, PlacedLocationShape.TopArrives
    /// among them) ends it; else the floors stay as laid. The ground from its way off on to the Location is judged by those
    /// owners alone, as at every approach's top: the stair keeps no walk of its own past its step off and cuts nothing for it.
    /// No new number. Returns whether floors were taken away.
    /// </summary>
    internal static bool FirstFloorThatArrives(StairPlan plan, float width, StairKit kit, TopArrival arrival)
    {
        int lastStair = plan.Pieces.FindLastIndex(p => p.Kind == StairPieceKind.Stair);
        int lastWalked = plan.Pieces.FindLastIndex(p => p.Kind != StairPieceKind.Support);
        if (lastStair < 0) return false;
        float Surface(StairPiece p) => p.Kind == StairPieceKind.Stair ? p.Position.y : p.Position.y + kit.FloorTop;
        var rows = new HashSet<int>();
        for (int i = lastStair + 1; i < lastWalked; i++)
        {
            if (plan.Pieces[i].Kind != StairPieceKind.Landing) continue;
            var (edge, heading, surface) = StairLayout.RowExit(plan, i, width, out int rowLast);
            if (rowLast >= lastWalked || !rows.Add(rowLast)) continue;
            // Only level floors (a turn's fillers among them) laid on past it.
            bool level = true;
            for (int k = rowLast + 1; k < plan.Pieces.Count && level; k++)
                if (plan.Pieces[k].Kind != StairPieceKind.Support)
                    level = plan.Pieces[k].Kind != StairPieceKind.Stair && FloatBits.Abs(Surface(plan.Pieces[k]) - Surface(plan.Pieces[i])) < 0.01f;
            if (!level) continue;
            StairPlan trial = plan.Copy(deepPieces: true);
            int trimmed = StairLayout.TrimAbove(trial, rowLast, false, kit, width);
            if (trimmed == 0) continue;
            // The top at the kept row's exit, as every top cut back is set (above, StairLayout.StepBack); which edge is walked off
            // is the end owner's to read.
            trial.End = new Vector3(edge.x, surface, edge.y);
            trial.EndHeading = heading;
            StairEnds.End? end = TopEnd(trial, arrival.Ground, arrival.Rules);
            bool finished = end != null && TopFinished(trial, arrival.Ground, arrival.Rules);
            bool arrives = finished && arrival.Arrives(trial);
            if (LipTrace is { } trace)
                trace.Add(FormattableString.Invariant(
                    $"floors past, #{rowLast} ({edge.x:F1}, {surface:F2}, {edge.y:F1}) as the top: {(end == null ? "no end read" : StairEnds.Line(end))}; {(!finished ? "not finished" : arrives ? "arrives" : "refused as a finished top")} -> {(arrives ? $"{trimmed} piece(s) past it taken away" : "kept")}"));
            if (!arrives) continue;
            plan.Restore(trial);
            LastStopTrimmedFloors = true;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Lip work: the cuts of the floor off a row's exit at the lip (StairLayout.FloorCuts, the stair excavation owner, its floor's
    /// every row CutBelowSurface under its walk), where the floor then lands by the end rule (StairEnds.Lands on
    /// <see cref="AfterCuts"/> of the landing's ground) and no cut touches the ground the terrain writer leaves to the Location
    /// whole (RoadLocationProtection.CutFloor: the ground under its pieces; over a kept rock its ground is cut only down to the
    /// rock's real top, as AfterCuts reads the writer) nor passes the earthwork's limit
    /// (RoadRules.ShapedLimit); and only a floor that ends low at one of the landings' level (<see cref="EndsLowAt"/>: at it or
    /// under it by less than a rise, or over it by no more than half a rise). Else null. The ground between the floor and its
    /// landing is blended over an area rather than levelled, within the room beyond an end (StairEnds.BeyondDepth from the
    /// row's exit, the floor counting toward it; whether the top arrives is PlacedLocationShape.TopArrives' alone); where the ground on past the floor is not walked
    /// as a road is, it is blended to the floor a floor's size at a time within that room, each piece cut by the same owner under a
    /// walk ramping from the floor's surface to the ground where the blend meets it (the floor ending low at that ground,
    /// <see cref="EndsLowAt"/>). The floor lands by the end
    /// rule on the ground the cuts leave (its corners, StairEnds.Lands), and that ground on past it, a floor's size past the blend
    /// over the uncut ground, is walked as a road is, metre by metre within the road's grade cap, along the walker's way off: the
    /// walk's middle, the line the end owner judges the room beyond an end along (StairEnds.RoomBeyond: the
    /// real way off), never a line of its own (cut only: a dip is never filled; a crest the cuts could not take, a drop, or the step
    /// back onto the uncut ground past a trench refuses). A Location's rock standing at the ground beside that way off (in game the
    /// cave's boulder rising half a metre in a metre a metre and a half right of the walk's middle, held at its top) is the
    /// landing's, as a rock beside any end's way off is. Whether the top so stopped arrives on the landing is the
    /// landing-reached owner's (PlacedLocationShape.TopArrives), asked by the caller of the finished top. In game a cave's approach
    /// (its top at 1025.2,122.7,3896.9) laid its row's exit 0.47 m over the landing's level 3 m from it, then climbed the 0.4-0.8 m
    /// crest between a row more and laid two stairs back down across the landing.
    /// </summary>
    internal static List<Vector3>? LipCuts(Vector2 from, Vector2 dir, float surface, float width, PlacedLocationShape.LandingRegion landing,
        out float deepest) => LipCuts(from, dir, surface, width, landing, out deepest, out _);

    /// <summary>
    /// Whether a top's walk at <paramref name="surface"/> ends low at ground or a landing at <paramref name="level"/>: at it or
    /// under it, by less than a rise (a top a whole rise under takes one more stair, which lands on it), or over it by no more
    /// than half a rise (StairLayout.StairFitsFrom). An approach's top at its Location ends low: a floor at or under the
    /// arrival's ground with that ground cut down to it (<see cref="LipCuts"/>), never a row climbed past the ground and a stair
    /// laid back down off it, nor a floor standing over it. The one window of the lip work, for the landing's level it ends at and
    /// for the ground its blend meets.
    /// </summary>
    internal static bool EndsLowAt(float surface, float level) =>
        level - surface < StairLayout.PieceRise - 1e-3f && surface - level <= StairLayout.StairFitsFrom;

    /// <summary>Whether an approach's top as finished ends high at its Location: its highest walk (<see cref="HighestWalk"/>: a
    /// crest's climbed stair, a floor laid over the ground) more than a step (StairLayout.StepUp) over the Location's arrival
    /// height (<paramref name="arrival"/>, RoadNetworkGenerator.ArrivalHeight, the one reading of it); never where that height is
    /// not known. Lip work then ends it low where it can (<see cref="LipCuts"/>, RoadStairRuns.Approach).</summary>
    internal static bool EndsHigh(StairPlan plan, float? arrival) =>
        arrival is float level && !StairLayout.WithinStepOver(HighestWalk(plan), level);

    /// <summary>The highest walking surface of a staircase's walked pieces past its sunk foot: a stair's high edge (its base a
    /// rise under it), a floor's top.</summary>
    internal static float HighestWalk(StairPlan plan)
    {
        StairKit kit = StairKit.Of(plan.Kit);
        float most = float.NegativeInfinity;
        for (int i = plan.SunkPieces; i < plan.Pieces.Count; i++)
        {
            StairPiece p = plan.Pieces[i];
            if (p.Sunk) continue;
            if (p.Kind == StairPieceKind.Stair) most = Mathf.Max(most, p.Position.y + StairLayout.PieceRise);
            else if (p.Kind == StairPieceKind.Landing) most = Mathf.Max(most, p.Position.y + kit.FloorTop);
        }
        return most;
    }

    /// <summary><see cref="LipCuts(Vector2, Vector2, float, float, PlacedLocationShape.LandingRegion, out float)"/>, and why none
    /// were kept (<paramref name="why"/>, for the lip trace, every blend tried; null where kept). The smallest blend that serves is
    /// taken (the floor alone first: landing earthwork kept to a minimum).</summary>
    internal static List<Vector3>? LipCuts(Vector2 from, Vector2 dir, float surface, float width, PlacedLocationShape.LandingRegion landing,
        out float deepest, out string? why) => LipCuts(from, dir, surface, width, landing, out deepest, out why, out _);

    /// <summary><see cref="LipCuts(Vector2, Vector2, float, float, PlacedLocationShape.LandingRegion, out float, out string)"/>, and
    /// the fills its floor lands on with them (<paramref name="fills"/>, <see cref="WalkOffFills"/>; empty where none).</summary>
    internal static List<Vector3>? LipCuts(Vector2 from, Vector2 dir, float surface, float width, PlacedLocationShape.LandingRegion landing,
        out float deepest, out string? why, out List<Vector3> fills)
    {
        deepest = 0f;
        fills = new List<Vector3>();
        var whys = new List<string>();
        float level = float.NaN;
        foreach (var (_, height) in landing.Landings)
            if (EndsLowAt(surface, height) && !(FloatBits.Abs(level - surface) <= FloatBits.Abs(height - surface)))
                level = height;
        if (float.IsNaN(level)) { why = "not at or under a landing's level (half a rise over it to a rise under it)"; return null; }
        // Whether the top then arrives is the landing-reached owner's alone (PlacedLocationShape.TopArrives, asked of the
        // finished top by its caller, StopAtTheLip's TopArrival): a top ending low short of the landing's cells, its ground
        // blended up to them, arrives where that owner reads it arriving.
        Func<float, float, float> natural = (x, z) => landing.Height(new Vector2(x, z));
        // The floor, and at most as many blend pieces as fit after it in the room beyond.
        int most = Mathf.FloorToInt(StairEnds.BeyondDepth / StairLayout.PieceRun + 1e-3f) - 1;
        float cap = RoadRules.OfNetwork.GradeCap;
        why = null;
        for (int blend = 0; blend <= most; blend++)
        {
            float reach = (blend + 1) * StairLayout.PieceRun;
            // The blend runs from the floor's surface to the ground where it meets it (the middle of its far edge: the landing's,
            // or the uncut ground walked on to it), the floor ending low at it (EndsLowAt).
            Vector2 meet = from + dir * reach;
            float met = blend == 0 ? surface : natural(meet.x, meet.y);
            if (float.IsNaN(met) || !EndsLowAt(surface, met))
            { whys.Add(FormattableString.Invariant($"blend {blend}: the ground it meets {met - surface:+0.00;-0.00} m off the floor")); continue; }
            // The floor at its surface; each blend piece on past it cut under the walk ramping on from its near edge to its far
            // edge (StairLayout.FloorCuts' rise), the first from the floor's surface, the last to the ground it meets.
            var cuts = new List<Vector3>();
            float worst = StairLayout.FloorCuts(cuts, from, dir, surface, width, natural);
            float rise = blend == 0 ? 0f : (met - surface) / blend;
            for (int k = 1; k <= blend; k++)
                worst = Mathf.Max(worst, StairLayout.FloorCuts(cuts, from + dir * (k * StairLayout.PieceRun), dir, surface + rise * (k - 1), width, natural, rise));
            if (cuts.Count == 0) { whys.Add($"blend {blend}: nothing to cut"); continue; }
            if (worst > RoadRules.OfNetwork.ShapedLimit) { whys.Add(FormattableString.Invariant($"blend {blend}: a cut {worst:F2} m deep")); continue; }
            // Not on ground the writer keeps whole (its commit drops such a cut, CutsOutsideFootprints); over a kept rock the ground
            // after the cuts is held at the rock's real top, as the writer holds it (AfterCuts: RoadTerrainModifier.CutAt).
            int kept = cuts.FindIndex(c => float.IsPositiveInfinity(RoadLocationProtection.CutFloor(new Vector2(c.x, c.z))));
            if (kept >= 0) { whys.Add(FormattableString.Invariant($"blend {blend}: a cut on the location's kept ground at ({cuts[kept].x:F1}, {cuts[kept].z:F1})")); continue; }
            Func<float, float, float> after = AfterCuts(cuts, natural);
            // The floor lands by the end rule; past it the blended ground is walked as a road is, metre by metre within the road's
            // grade cap along the walker's way off (the walk's middle, the line StairEnds.RoomBeyond judges), and a floor's size on
            // over the uncut ground (the step back onto it at the blend's far edge; a dip, a crest or a trench the cuts left refuses).
            // Where the ground falls away under a walk-off corner by a little, that corner's small fill (WalkOffFills).
            var filled = new List<Vector3>();
            if (!StairEnds.Lands(from, dir, surface, width, after)
                && WalkOffFills(from, dir, surface, width, after) is { Count: > 0 } corner
                && AfterWork(cuts, corner, natural) is var worked
                && StairEnds.Lands(from, dir, surface, width, worked))
            {
                filled = corner;
                after = worked;
            }
            if (!StairEnds.Lands(from, dir, surface, width, after))
            {
                var d = StairEnds.FloorDrops(from, dir, surface, width, after);
                whys.Add(FormattableString.Invariant($"blend {blend}: the floor does not land on its cuts (drops back {d.backLeft:+0.00;-0.00}/{d.backRight:+0.00;-0.00}, far {d.farLeft:+0.00;-0.00}/{d.farRight:+0.00;-0.00})"));
                continue;
            }
            if (WalkedOn(after, from + dir * StairLayout.PieceRun, dir, reach, cap) is string steep) { whys.Add($"blend {blend}: {steep}"); continue; }
            deepest = worst;
            why = null;
            fills = filled;
            return cuts;
        }
        // No blend serves: the walk-off strip (WalkOffStrip), the ground the floor walks off onto cut down to a ramp at the grade
        // cap out to where it meets the ground.
        if (WalkOffStrip(from, dir, surface, width, landing, cap, out deepest, out List<Vector3> stripFills, out string? stripWhy) is { } strip)
        {
            why = null;
            fills = stripFills;
            return strip;
        }
        whys.Add("strip: " + stripWhy);
        deepest = 0f;
        why = string.Join("; ", whys);
        return null;
    }

    /// <summary>How far the ground in front of an end floor (its walk-off strip, <see cref="WalkOffStrip"/>, a Location's own landing
    /// ground among it) may stand over the strip's walk where it is cut: enough to bring the walk-off within the step, unnoticed
    /// by a player.</summary>
    internal const float KeptGroundWalkOffCut = 0.6f;

    /// <summary>
    /// The walk-off strip: the floor off a row's exit at its walk, and the ground it walks off onto, the floor's width, cut under
    /// a walk ramping up from the floor's surface at the road's grade cap (<paramref name="cap"/> a metre, a floor's size a piece,
    /// StairLayout.FloorCuts) out to where the ramp meets the ground within a step (StairLayout.StepUp), the writer's batter beyond;
    /// no ground past the floor over the walk by more than <see cref="KeptGroundWalkOffCut"/>, none on ground the
    /// writer keeps whole (a Location's built pieces), only for a floor on the landing (its far corners on its cells); over a kept rock the strip is
    /// read held at its top, as the writer holds it (AfterCuts). The floor must land by the end rule (a walk-off corner's small fill, <see cref="WalkOffFills"/>)
    /// and the strip be walked as a road is (WalkedOn). Null where it is not: why in <paramref name="why"/>. In game a cave's
    /// approach whose row exit stood 0.11 m under its arrival met the cave's bank rising 0.57 m in the metre past its floor.
    /// </summary>
    internal static List<Vector3>? WalkOffStrip(Vector2 from, Vector2 dir, float surface, float width, PlacedLocationShape.LandingRegion landing,
        float cap, out float deepest, out List<Vector3> fills, out string? why)
    {
        Func<float, float, float> natural = (x, z) => landing.Height(new Vector2(x, z));
        deepest = 0f;
        fills = new List<Vector3>();
        if (!Corners(from, dir, width).All(landing.Contains)) { why = "the floor off the landing"; return null; }
        var cuts = new List<Vector3>();
        float worst = StairLayout.FloorCuts(cuts, from, dir, surface, width, natural);
        // Each cut row reads the walk a cut's reach ahead (StairLayout.FloorCuts' ramp), so the walk rises at the grade cap over a
        // floor and that reach: no metre of the ground it leaves steeper than the cap.
        float rise = cap * StairLayout.PieceRun * StairLayout.PieceRun / (StairLayout.PieceRun + StairLayout.CutRadius);
        const int most = 4;
        int pieces = 0;
        float strip = 0f;
        for (int k = 1; k <= most; k++)
        {
            Vector2 near = from + dir * (k * StairLayout.PieceRun);
            float at = surface + rise * (k - 1);
            // Needed where the ground along it (its near edge, middle, far edge) stands over the ramp by more than a step.
            bool over = false;
            for (int s = 0; s <= 2; s++)
            {
                Vector2 q = near + dir * (s * StairLayout.PieceRun / 2f);
                float g = natural(q.x, q.y);
                if (float.IsNaN(g)) { why = "ground not known"; return null; }
                over |= !StairLayout.WithinStepOver(g, at + rise * s / 2f + 1e-3f);
            }
            if (!over) break;
            strip = Mathf.Max(strip, StairLayout.FloorCuts(cuts, near, dir, at, width, natural, rise));
            pieces = k;
        }
        if (pieces == 0) { why = "nothing past the floor to cut"; return null; }
        Vector2 end = from + dir * ((pieces + 1) * StairLayout.PieceRun);
        float endWalk = surface + rise * pieces;
        float endGround = natural(end.x, end.y);
        if (!float.IsNaN(endGround) && !StairLayout.WithinStepOver(endGround, endWalk + 1e-3f)) { why = FormattableString.Invariant($"the ramp does not meet the ground within {most} floors"); return null; }
        if (strip - StairLayout.CutBelowSurface > KeptGroundWalkOffCut + 1e-3f)
        { why = FormattableString.Invariant($"the ground past the floor {strip - StairLayout.CutBelowSurface:F2} m over its walk"); return null; }
        if (worst > RoadRules.OfNetwork.ShapedLimit) { why = FormattableString.Invariant($"a cut {worst:F2} m deep"); return null; }
        int kept = cuts.FindIndex(c => float.IsPositiveInfinity(RoadLocationProtection.CutFloor(new Vector2(c.x, c.z))));
        if (kept >= 0) { why = FormattableString.Invariant($"a cut on the location's kept ground at ({cuts[kept].x:F1}, {cuts[kept].z:F1})"); return null; }
        Func<float, float, float> after = AfterCuts(cuts, natural);
        if (!StairEnds.Lands(from, dir, surface, width, after)
            && WalkOffFills(from, dir, surface, width, after) is { Count: > 0 } corner)
        {
            fills = corner;
            after = AfterWork(cuts, corner, natural);
        }
        if (!StairEnds.Lands(from, dir, surface, width, after))
        {
            var d = StairEnds.FloorDrops(from, dir, surface, width, after);
            why = FormattableString.Invariant($"the floor does not land on its cuts (drops back {d.backLeft:+0.00;-0.00}/{d.backRight:+0.00;-0.00}, far {d.farLeft:+0.00;-0.00}/{d.farRight:+0.00;-0.00})");
            fills = new List<Vector3>();
            return null;
        }
        if (WalkedOn(after, from + dir * StairLayout.PieceRun, dir, (pieces + 1) * StairLayout.PieceRun, cap) is string steep)
        {
            int held = cuts.Count(c => RoadLocationProtection.CutFloor(new Vector2(c.x, c.z)) > c.y + 1e-3f);
            why = (held > 0 ? FormattableString.Invariant($"{steep} ({held} of its cuts held by the location's kept ground)") : steep);
            fills = new List<Vector3>();
            return null;
        }
        deepest = Mathf.Max(worst, strip);
        why = null;
        return cuts;
    }

    /// <summary>
    /// The small fills under an end floor's walk-off corners (its far corners, the edge it is walked off by, StairEnds.Corners)
    /// where the ground falls away under them by a little: a corner over the ground by more than a step (StairLayout.StepUp) and
    /// no more than half a rise (StairLayout.StairFitsFrom) gets a mound (StructureGround.Mound: the mesh cell round it raised flat
    /// to the floor's cut floor, its walk less StairLayout.CutBelowSurface, the terrain writer's own fill and batter blending it
    /// into the ground), just enough that the corner reads within the step; never where the ground stands over the corner (a cut's
    /// work), never on ground a Location keeps whole (RoadLocationProtection.CutFloor, the test the terrain writer lays a mound
    /// inside a footprint by, RoadTerrainModifier.EnteringAt), never a vertex raised past the earthwork limit
    /// (StructureGround.MayRaise). Empty where no corner takes one. The end rule's step band is unchanged (StairEnds.Exit): the
    /// floor must still land on the ground the cuts and fills leave.
    /// </summary>
    internal static List<Vector3> WalkOffFills(Vector2 from, Vector2 dir, float surface, float width, Func<float, float, float> ground)
    {
        var fills = new List<Vector3>();
        var (left, right) = StairEnds.Corners(from, dir, width);
        float top = surface - StairLayout.CutBelowSurface;
        foreach (Vector2 corner in new[] { left, right })
        {
            float cornerGround = ground(corner.x, corner.y);
            float drop = surface - cornerGround;
            if (float.IsNaN(drop) || StairLayout.WithinStepOver(surface, cornerGround + 1e-3f)) continue;
            if (drop > StairLayout.StairFitsFrom) return new List<Vector3>();
            // The writer lays a mound inside a footprint only where the Location does not keep its ground whole.
            foreach (var (x, z) in MoundVertices(corner))
                if (float.IsPositiveInfinity(RoadLocationProtection.CutFloor(new Vector2(x, z))) || !StructureGround.MayRaise(ground(x, z), top, RoadRules.OfNetwork))
                    return new List<Vector3>();
            fills.Add(new Vector3(corner.x, top, corner.y));
        }
        return fills;
    }

    /// <summary>The whole-metre vertices a mound at <paramref name="at"/> stands flat (StructureGround.Mound.Width: the mesh cell
    /// round it).</summary>
    private static IEnumerable<(int x, int z)> MoundVertices(Vector2 at)
    {
        float reach = StructureGround.Mound.Width / 2f + 1e-3f;
        for (int z = Mathf.FloorToInt(at.y - reach); z <= Mathf.CeilToInt(at.y + reach); z++)
            for (int x = Mathf.FloorToInt(at.x - reach); x <= Mathf.CeilToInt(at.x + reach); x++)
                if ((new Vector2(x, z) - at).sqrMagnitude <= reach * reach) yield return (x, z);
    }

    /// <summary><see cref="AfterCuts"/> with <paramref name="fills"/> too (<see cref="WalkOffFills"/>): each mound's vertices flat at
    /// its top, then lowered by any cut in <paramref name="cuts"/> standing below it (held under <paramref name="walks"/> where given),
    /// matching RoadTerrainModifier.RoadDelta.</summary>
    internal static Func<float, float, float> AfterWork(IReadOnlyList<Vector3> cuts, IReadOnlyList<Vector3>? fills, Func<float, float, float> ground,
        StairStructures.WalkFloor? walks = null)
    {
        if (fills == null || fills.Count == 0) return AfterCuts(cuts, ground, walks);
        var flat = new Dictionary<(int, int), float>();
        foreach (Vector3 f in fills)
            foreach (var v in MoundVertices(new Vector2(f.x, f.z))) flat[v] = f.y;
        float fillReach = StructureGround.Mound.Width / 2f + 1.5f;
        const float cutReach = RoadTerrainModifier.StairCutReach + 1.5f;
        return (x, z) =>
        {
            var at = new Vector2(x, z);
            bool near = false;
            foreach (Vector3 f in fills)
                if ((new Vector2(f.x, f.z) - at).sqrMagnitude <= fillReach * fillReach) { near = true; break; }
            if (!near)
                foreach (Vector3 c in cuts)
                    if ((new Vector2(c.x, c.z) - at).sqrMagnitude <= cutReach * cutReach) { near = true; break; }
            if (!near) return ground(x, z);
            return BuriedPieces.MeshHeight(x, z, (i, k) =>
            {
                float h = flat.TryGetValue((i, k), out float top) ? top : ground(i, k);
                float cut = cuts.Count > 0 ? RoadTerrainModifier.CutAt(cuts, new Vector2(i, k), walks) : float.PositiveInfinity;
                return cut < h ? cut : h;
            });
        };
    }

    /// <summary>Where <paramref name="ground"/> is not walked on from <paramref name="start"/> along <paramref name="dir"/> for
    /// <paramref name="length"/> metres as a road is, metre by metre within <paramref name="cap"/>, along the walk's middle
    /// (<see cref="LipCuts"/>' blend: the walker's way off, the line StairEnds.RoomBeyond judges), in words; null where it is. Ground
    /// not known refuses.</summary>
    private static string? WalkedOn(Func<float, float, float> ground, Vector2 start, Vector2 dir, float length, float cap)
    {
        float was = ground(start.x, start.y);
        for (int m = 1; m <= Mathf.RoundToInt(length); m++)
        {
            Vector2 q = start + dir * m;
            float g = ground(q.x, q.y);
            if (float.IsNaN(g) || float.IsNaN(was) || FloatBits.Abs(g - was) > cap + 1e-3f)
                return FormattableString.Invariant($"ground {g - was:+0.00;-0.00} m in a metre at ({q.x:F1}, {q.y:F1})");
            was = g;
        }
        return null;
    }

    /// <summary><paramref name="ground"/> as the terrain writer leaves it under <paramref name="cuts"/>
    /// (RoadTerrainModifier.GroundAfterCuts at the whole-metre vertices, the game's mesh between them, as the end audit reads
    /// a staircase's cut ground: AfterItsCuts); <paramref name="ground"/> itself where no cut reaches a vertex the mesh reads. Each
    /// vertex as the writer composes it (RoadTerrainModifier.CutAt: the lowest cut within reach, held at the walk floor of the
    /// staircases laid, StairStructures.CutFloor, the one hold of a cut under a walk), so lip cuts reaching under another
    /// approach's or staircase's walk on the landing are read as the writer leaves them, held under that walk.</summary>
    internal static Func<float, float, float> AfterCuts(IReadOnlyList<Vector3> cuts, Func<float, float, float> ground,
        StairStructures.WalkFloor? walks = null)
    {
        // A cut's reach and the mesh cell round a point (a vertex diagonal).
        const float reach = RoadTerrainModifier.StairCutReach + 1.5f;
        return (x, z) =>
        {
            var at = new Vector2(x, z);
            bool near = false;
            foreach (Vector3 c in cuts)
                if ((new Vector2(c.x, c.z) - at).sqrMagnitude <= reach * reach) { near = true; break; }
            return near ? BuriedPieces.MeshHeight(x, z, (i, k) =>
            {
                float g = ground(i, k), cut = RoadTerrainModifier.CutAt(cuts, new Vector2(i, k), walks);
                return cut < g ? cut : g;
            }) : ground(x, z);
        };
    }

    /// <summary>Roads log only: each row <see cref="StopAtTheLip"/> reads within the lip, set by its caller while the log is on.</summary>
    [ThreadStatic] internal static List<string>? LipTrace;

    /// <summary>Roads log only (decides nothing): how far onto its landing an approach's top comes, read by the landing's own
    /// depth (<see cref="PlacedLocationShape.LandingRegion.Depth"/>, 0 off it): its last ascending stair row's exit edge
    /// (<see cref="StairLayout.RowExit"/>), and the deepest exit edge of any walked piece (a crest's or a floor's past it).</summary>
    internal static (float rowExit, float deepest) LipGap(StairPlan plan, PlacedLocationShape.LandingRegion landing, float width)
    {
        float rowExit = 0f, deepest = 0f;
        int lastUp = -1;
        for (int i = plan.SunkPieces; i < plan.Pieces.Count; i++)
        {
            StairPiece p = plan.Pieces[i];
            if (p.Sunk || p.Kind is not (StairPieceKind.Stair or StairPieceKind.Landing or StairPieceKind.Filler)) continue;
            deepest = Mathf.Max(deepest, landing.Depth(StairLayout.ExitOf(p).edge));
            // The highest row's first stair (a crest's reversed stair stands at the same height after it).
            if (p.Kind == StairPieceKind.Stair && (lastUp < 0 || p.Position.y > plan.Pieces[lastUp].Position.y + 0.01f)) lastUp = i;
        }
        if (lastUp >= 0) rowExit = landing.Depth(StairLayout.RowExit(plan, lastUp, width, out _).edge);
        return (rowExit, deepest);
    }

    /// <summary>
    /// An approach's top finished over its ledge (<see cref="FinishOverLedge"/>) on either pass of
    /// <see cref="PlanPlacedLocationApproach"/>, and whether the layout is refused for its bare top: every top has a way off it
    /// (StairEnds), so on the first pass (<paramref name="refuseBare"/>) a top no finish fits and no way off as laid is refused
    /// and the next aim or start is tried, never laid a bare stair (three approach tops in game: 5706.4,3591.7,
    /// -1870.9,7095.9 and -9138.9,1981.2, each a bare stair over ground level with it, every floor refused by the approach's
    /// own rules). On the second pass none is refused: it is laid as it is finished, by the same finish, its floor too kept
    /// only with a way off it, and bare only where no finish has one. Finished there with the way-off check off, a floor
    /// within a step at one corner only, standing 0.6-0.8 m over the ground round the rest of it, would be kept: the proud floor the
    /// first pass refuses.
    /// </summary>
    internal static (StairLayout.TopFinish finish, bool bare) FinishApproachTop(StairPlan plan, Func<float, float, float> ground,
        Func<StairPlan, bool> fits, bool refuseBare, RoadRules rules, Func<float, float, float>? unworked = null)
    {
        StairLayout.LastStepBack = null;
        StairLayout.TopFinish finish = FinishOverLedge(plan, ground, Width, fits, rules, unworked);
        return (finish, refuseBare && finish == StairLayout.TopFinish.None && !WayOffItsTop(plan, ground, rules));
    }

#if ROADS_TESTS
    /// <summary>Tests only (the tests' build): handed each approach top as its layout leaves it, before its finish
    /// (<see cref="FinishApproachTop"/>), a copy, with the approach's own test of a finished top (its refusals of it,
    /// RoadStairRuns.Approach's Refused) and the ground it is laid out on: so a test finishes a real top through production's
    /// own gates, not a copy of them.</summary>
    [ThreadStatic] internal static Action<StairPlan, Func<StairPlan, bool>, Func<float, float, float>>? BeforeTopFinish;
#endif

    /// <summary>Staircase tops finished with a crest this generation (StairLayout.FinishTop: climbed on, then a stair down).</summary>
    public static int Crests;

    /// <summary>Staircase tops carried on up more stairs this generation (<see cref="StairLayout.ClimbOn"/>).</summary>
    public static int ClimbedOn;

    /// <summary>
    /// A staircase's top over the lip in front of a location's mouth steps down onto it, without the top at the
    /// lip's exact height (one stair laid back down from the top floors lets a player climb onto the lip without
    /// needing exact heights): up, then straight back down, back to back (its top floor made the step down, or the stair
    /// down off its last stair); a 2x2 landing between them only where back to back does not fit (StairLayout.FinishTop's
    /// order). At most one reversed stair: where that cannot reach the ground, another arrival must be tried.
    /// Every tentative finish passes <paramref name="fits"/>, and a floor is finished with a way off by the end reader (<see cref="TopFinished"/>),
    /// or restores the complete plan.
    /// </summary>
    internal static StairLayout.TopFinish FinishOverLedge(StairPlan plan, Func<float, float, float> ground, float width, Func<StairPlan, bool> fits, RoadRules rules,
        Func<float, float, float>? unworked = null)
    {
        // A terminal down row already used the single reverse finish; it cannot acquire another one.
        bool traced = RoadNetworkGenerator.RoadsLog;
        Vector3 readAt = plan.End;
        if (traced) StairLayout.Trace = new List<string>();
        try
        {
        if (StairLayout.Terminal(plan)?.Descending == true) { StairLayout.Trace?.Add("None: the terminal row already descends"); return StairLayout.TopFinish.None; }
        // The one owner of a top's finish (StairLayout.FinishTop), within an approach's cover and kept out of the location's pit
        // and rock, onto ground it may step down onto.
        // Every top has a way off it (StairEnds, the one end reader), its floor too, on both of an approach's passes: a floor
        // laid with no edge stepped off is not kept, so the finisher tries the other corner's case (a stair down off it), and
        // with none the layout is refused as a bare top is (the first pass), or laid bare (the second). A cave's approach's top
        // floor, 0.16 m over the ground at one far corner and 0.6-0.8 m round the rest of it, and a cabin's, 0.12 and 0.59 m,
        // were kept as the rule's floor.
        Func<StairPlan, Func<float, float, float>> endGround = unworked != null
            ? p => p.LipCuts != null ? AfterWork(CutsOutsideFootprints(p), p.LipFills, unworked, RoadEndRing.WalksOf(p)) : ground
            : _ => ground;
        StairLayout.TopFinish finish = StairLayout.FinishTop(plan, ground, width, StairCover.ApproachRefusal, fits, out bool climbed, down: true,
            wayOff: p => TopFinished(p, endGround(p), rules));
        if (climbed) Count(ApproachCount.ClimbedOn);
        if (finish is StairLayout.TopFinish.TopFloor or StairLayout.TopFinish.StepBack) Count(ApproachCount.TopFloors);
        else if (finish == StairLayout.TopFinish.Crest) Count(ApproachCount.Crests);
        return finish;
        }
        finally
        {
            if (traced && StairLayout.Trace is { } lines)
            {
                StairLayout.Trace = null;
                foreach (string line in lines)
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(FormattableString.Invariant(
                        $"[STAIRS] finish trace at ({readAt.x:F2}, {readAt.z:F2}): {line}"));
            }
        }
    }

    /// <summary>How far a turn's fillers can stand from the piece the search placed.</summary>
    public const float FillerReach = 1.5f;

    /// <summary>A cave's landing is aimed at this far beyond its entrance pit (its floor's smoothing).</summary>
    public const float LandingOut = 3f;

    /// <summary>Waypoints from a road's end behind a location round to its side, the shorter way,
    /// every 30 degrees on its lead-round <paramref name="ring"/> (PlacedLocationShape.LeadRoundRing, <see cref="PlacedLocationShape.RockClearance"/> outside
    /// its keep-out for a staircase). From the side
    /// the layout finds its own way in (it keeps out of the rock regardless): led on round to
    /// the cone, a staircase down a hillside dipped below the ledge and had to climb again,
    /// and a staircase only goes one way.</summary>
    internal static List<Vector2> Around(Vector2 roadEnd, Vector2 centre, Vector2 front, float ring)
    {
        float from = Mathf.Atan2(roadEnd.y - centre.y, roadEnd.x - centre.x) * Mathf.Rad2Deg;
        float facing = Mathf.Atan2(front.y, front.x) * Mathf.Rad2Deg;
        static float Delta(float a, float b) { float d = (b - a) % 360f; if (d > 180f) d -= 360f; if (d < -180f) d += 360f; return d; }
        float delta = Delta(from, facing);
        float side = delta >= 0f ? 1f : -1f;
        // Stop at the location's side, 90 degrees off its facing, on the side we come round from.
        float sweep = delta - side * 90f;
        var points = new List<Vector2> { roadEnd };
        int steps = Mathf.Max(1, Mathf.CeilToInt(FloatBits.Abs(sweep) / 30f));
        for (int i = 1; i <= steps; i++)
        {
            float a = (from + sweep * i / steps) * Mathf.Deg2Rad;
            points.Add(centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * ring);
        }
        return points;
    }
}
