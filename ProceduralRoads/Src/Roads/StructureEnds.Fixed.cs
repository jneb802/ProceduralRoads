using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The fixed-point rule (the bridge-end solver's, the earthwork cap only): an end is judged to
/// the fixed point its road is pinned to. Where the road an end is met from ends at a point it must reach (the road's own start or
/// end, the search's start or goal) within the end's landing reach (<see cref="Lands"/>' own), a way that lands is not left eased
/// to the ground: the road from that point to the end is planned as the road's planner plans the land between a road's end and a
/// structure's end (RoadNetworkGenerator.PlanPieces: the end's levelled stretch, End.ApronRun from its joint, landed at it
/// (RoadSpatialGrid.LevelledEnds), the road up to it planned by RoadSpatialGrid.PlanRoadPath held at the point's height and the
/// end's, the end's feet held and its last stretch levelled), and measured as the finished road's earthwork is
/// (RoadNetworkGenerator.EarthworkAcross against the cap). A way the planner refuses, or whose road is past the cap, is not met.
/// The one end rule (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>), so the search's check
/// (its exact gates at a pinned point, <see cref="PinnedGates"/>) and the build (<see cref="MeetEnds"/>) judge it alike. No new number.
/// </summary>
public static partial class StructureEnds
{
    /// <summary>A point the road an end is met from must reach (<see cref="Road.Fixed"/>): where, at what height (null: the
    /// planner's own, the ground there; a Location's ground where the road arrives at one), the Locations the road may arrive
    /// at (its planner's clearance targets), the world, and the ground the planner sees (null: the ground before roads).</summary>
    internal sealed record FixedPoint(Vector2 At, float? Height, RoadLocationProtection.Targets Locations, WorldGenerator World,
        Func<Vector2, float>? Terrain = null);

    /// <summary>The points the road being met on this thread is pinned to (RoadNetworkGenerator.MeetEnds sets them round
    /// <see cref="MeetEndsRemembered"/>, which remembers them with the asking): its start and end, each with the height the
    /// planner holds it at, and the Locations it arrives at.</summary>
    internal sealed record FixedEnds(Vector2 Start, float? StartHeight, Vector2 End, float? EndHeight, RoadLocationProtection.Targets Locations);

    [ThreadStatic] internal static FixedEnds? RoadFixed;

    /// <summary>The point <paramref name="path"/>'s point <paramref name="i"/> (its first or last) is pinned to (<see cref="RoadFixed"/>),
    /// the planner seeing the ground <paramref name="crossings"/> leave (RoadNetworkGenerator.StripGround); null where it is none.</summary>
    private static FixedPoint? PinnedAt(List<Vector2> path, int i, WorldGenerator world, List<RoadCrossing> crossings, float width)
    {
        if (RoadFixed is not FixedEnds pinned || i < 0 || i >= path.Count) return null;
        bool start = i == 0;
        if (Vector2.Distance(path[i], start ? pinned.Start : pinned.End) > 0.5f) return null;
        return new FixedPoint(path[i], start ? pinned.StartHeight : pinned.EndHeight, pinned.Locations, world, RoadNetworkGenerator.StripGround(crossings, width));
    }

    /// <summary>Ways a fixed point refused (log only): at the search, at the build.</summary>
    internal static int FixedRefusedSite, FixedRefusedBuild, FixedJudged, FixedPlannerRefused;

    /// <summary>How far out from a foot the landing of an end with <paramref name="steps"/> steps reaches
    /// (the ease inline, not RoadGrade.EaseLength: one rounding of the whole sum).</summary>
    internal static float LandReach(int steps, float cap) =>
        steps * StairLayout.PieceRun + ApronLength * 1.5f + RoadNetworkGenerator.Shaped(cap) / RoadGrade.Floored;

    /// <summary>How far out from a foot the landing of an end with the most steps any kit lays reaches (<see cref="LandReach(int, float)"/> at
    /// StructureEnds.MostEndSteps): the search asks the fixed-point rule only of a jump with a pinned point nearer than that (RoadPathfinder).</summary>
    internal static float MostLandReach(float cap) => LandReach(MostEndSteps, cap);

    /// <summary>How far out from an end's foot its landing reaches (<see cref="Lands"/>' reach).</summary>
    private static float LandReach(End natural, float cap) => LandReach(natural.StepCount, cap);

    /// <summary>Whether a way of <paramref name="end"/>, as the bank takes it <paramref name="natural"/>, is judged to
    /// <paramref name="fixedPoint"/>: within its landing's reach of its foot.</summary>
    private static bool FixedInReach(End end, End natural, FixedPoint fixedPoint, float cap) =>
        Vector2.Distance(fixedPoint.At, end.Meet) <= LandReach(natural, cap);

    /// <summary>
    /// The fixed-point rule: whether the road from the end's foot to the fixed point <paramref name="fixedPoint"/>, the way <paramref name="way"/>
    /// (foot first, to <paramref name="path"/>'s point <paramref name="k"/>) and the path on from there outward
    /// (<paramref name="step"/>) to its point <paramref name="bound"/> (the fixed point), is planned by the road's own planner and
    /// within <paramref name="cap"/> as the finished road's earthwork is measured.
    /// </summary>
    private static bool ToFixed(List<Vector2> path, int k, int step, int bound, in ApproachWay way, End end, FixedPoint fixedPoint, float cap, float width, RoadRules rules,
        float? landingHeight = null, bool sharedHeld = false)
    {
        // The land as the planner lays it from the end out (PlanPieces: the joint, the foot, the way, the road on), each point
        // more than half a metre from the last.
        var land = new List<Vector2> { end.Joint };
        void Add(Vector2 p) { if (Vector2.Distance(land[land.Count - 1], p) > 0.5f) land.Add(p); }
        for (int i = 0; i < way.Count; i++) Add(way[i]);
        for (int i = k + step; i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound); i += step) Add(path[i]);
        if (land.Count < 2) return true;
        // A near end's land runs from the fixed point (the road's start) to the end; a far end's from the end to it.
        bool fromFixed = step < 0;
        if (fromFixed) land.Reverse();
        float landing = landingHeight ?? end.MeetHeight;
        float? fixedH = sharedHeld ? landing : fixedPoint.Height;
        float? startHeight = fromFixed ? fixedH : landing, endHeight = fromFixed ? landing : fixedH;
        var (held, levelled, overlaps, locationEnds, stairStarts, endsHeld) = (RoadSpatialGrid.HeldPoints, RoadSpatialGrid.LevelledEnds, RoadSpatialGrid.LevelledOverlaps, RoadSpatialGrid.LocationEnds, RoadSpatialGrid.StairStarts, RoadSpatialGrid.StructureEndsHeld);
        var (why, at) = (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt);
        // What the planner finds of a Location's preparation is the road's own planning's to find, not this judge's.
        bool missed = LocationLevelling.PreparationMissedHere;
        RoadSpatialGrid.PlannedPath? plan;
        string? refused = null;
        Vector2? refusedAt = null;
        try
        {
            // The planner itself (RoadSpatialGrid.PlanRoadPathFresh, what PlanRoadPath answers with), not its memory of pieces: this
            // judge's stretches are not the road's, and kept there they crowd out the pieces the road's own planning recalls.
            // As PlanPieces holds a road's pieces: the end's feet held, its overlap flat and landing by RoadPitches.LandEnd, the road's own end
            // held at a Location's ground ending on its level landing.
            RoadSpatialGrid.HeldPoints = new List<Vector2> { end.Joint, end.Meet, end.Meet - end.RoadUp * PadTurn, end.Meet - end.RoadUp * (ApronLength * 0.5f), end.Apron };
            RoadSpatialGrid.LevelledEnds = new List<(Vector2 at, float height)> { (end.Joint, landing) };
            RoadSpatialGrid.LevelledOverlaps = new List<(Vector2 at, float overlap)> { (end.Joint, end.Overlap) };
            RoadSpatialGrid.LocationEnds = (fromFixed && fixedPoint.Height.HasValue, !fromFixed && fixedPoint.Height.HasValue);
            RoadSpatialGrid.StairStarts = default;
            RoadSpatialGrid.StructureEndsHeld = (!fromFixed, fromFixed);
            plan = RoadGrade.Trial(() => RoadSpatialGrid.PlanRoadPathFresh(land, width, fixedPoint.World, rules, startHeight, endHeight, false,
                RoadNetworkGenerator.LandFloor, fixedPoint.Terrain, checkLocations: true,
                new RoadLocationProtection.Targets(fromFixed ? fixedPoint.Locations.Start : null, fromFixed ? null : fixedPoint.Locations.End, fixedPoint.Locations.Into)));
            (refused, refusedAt) = (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt);
        }
        finally
        {
            (RoadSpatialGrid.HeldPoints, RoadSpatialGrid.LevelledEnds, RoadSpatialGrid.LevelledOverlaps, RoadSpatialGrid.LocationEnds, RoadSpatialGrid.StairStarts, RoadSpatialGrid.StructureEndsHeld) = (held, levelled, overlaps, locationEnds, stairStarts, endsHeld);
            (RoadSpatialGrid.LastRefusal, RoadSpatialGrid.RefusedAt) = (why, at);
            LocationLevelling.PreparationMissedHere = missed;
        }
        DevBuild.Count(ref FixedJudged);
        // A stretch the planner refuses on its own is not judged here: the build has remedies the plain planner does not (an approach
        // staircase up to a Location's end, a stair added, the road shaped again), and judging it here refused ways the build then
        // builds. Only the earthwork of a stretch the planner plans is judged: no remedy moves a pinned point.
        if (plan == null) DevBuild.Count(ref FixedPlannerRefused);
        bool ok = plan == null || RoadNetworkGenerator.EarthworkAcross(plan, RoadNetworkGenerator.GroundBeforeRoads(fixedPoint.World), cap).Past == 0;
        if ((!ok || plan == null) && DevBuild.RoadsLog)
            DevBuild.Say(FormattableString.Invariant(
                $"[ENDFIXED] {(t_inSiteFixed ? "site" : "build")} road {RoadLabel ?? "(unlabelled)"}: the way from the end at ({end.Edge.x:F1}, {end.Edge.y:F1}) foot ({end.Meet.x:F1}, {end.Meet.y:F1}) at {end.MeetHeight:F2} to the fixed point ({fixedPoint.At.x:F1}, {fixedPoint.At.y:F1}){(fixedPoint.Height is float h ? FormattableString.Invariant($" at {h:F2}") : "")} {(plan == null ? $"is refused by the planner, left to the build ({refused ?? "?"}{(refusedAt is Vector2 ra ? FormattableString.Invariant($" at ({ra.x:F1}, {ra.y:F1})") : "")})" : "is past the earthwork cap")}"));
        return ok;
    }

    [ThreadStatic] private static bool t_inSiteFixed;
    /// <summary>Ways the fixed-point rule refused (<see cref="ToFixed"/>) since this thread last set it to 0 (<see cref="PinnedGate"/>).</summary>
    [ThreadStatic] private static int t_fixedRefused;

    /// <summary>
    /// The exact gate at a pinned point: the end <paramref name="natural"/> of a crossing whose bank is
    /// <paramref name="bank"/>, met on the road straight from that bank to <paramref name="pinned"/> (the search's start, for a
    /// near end, its goal, for a far end), the road the search hands the build when it enters or leaves the crossing there, by
    /// the one end rule (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>) with that point fixed
    /// (the fixed-point rule, <see cref="ToFixed"/>); null where no way of the end meets it. The gate road is [bank, pinned point]: the gate is
    /// the point itself, not a search cell's centre.
    /// </summary>
    /// <summary>An exact pinned gate, kept (<see cref="IslandMemos.PinnedGates"/>) by network version, terrain/cutoff stamp, planning flags, crossing, end,
    /// pinned point, and arrival targets so repeated searches and build-time <see cref="PlannedAt"/> checks reuse the exact verdict
    /// without re-running <see cref="AtSite"/> and <see cref="ToFixed"/>.</summary>
    internal sealed class CachedPinnedGate
    {
        internal readonly EndGate? Gate;
        internal readonly RoadLocationProtection.LineRead? Line;
        internal CachedPinnedGate(EndGate? gate, RoadLocationProtection.LineRead? line) => (Gate, Line) = (gate, line);
    }

    private static int PinnedStateFlags() =>
        (RoadSpatialGrid.SuppressWiggle ? 1 : 0)
        | (RoadSwitchbacks.SuppressFillets ? 2 : 0)
        | (RoadSwitchbacks.SuppressSwitchbacks ? 4 : 0)
        | (RoadSwitchbacks.SuppressBends ? 8 : 0)
        | (RoadSwitchbacks.LeastBends ? 16 : 0)
        | (RoadPitches.LastResort ? 32 : 0)
        | (RoadGrade.InTrial ? 64 : 0)
        | (RoadSpatialGrid.ShapedBeforeCrossings ? 128 : 0);

    internal readonly struct PinnedGateKey : IEquatable<PinnedGateKey>
    {
        internal readonly int Network, GroundGen, StateFlags;
        internal readonly object CutoffStamp;
        internal readonly int NaturalSteps, Most, RaiseAtMost, Kind, Style, Kit, BoolFlags;
        internal readonly int FromX, FromY, ToX, ToY, BankX, BankY, PinX, PinY;
        internal readonly int EdgeX, EdgeY, UpX, UpY, HeightBits, CapBits, WaterBits, BedBits, FairwayWidthBits;
        internal readonly int FairwayX, FairwayY, StartX, StartY, EndX, EndY, IntoX, IntoY;
        internal readonly byte HasFlags;

        internal PinnedGateKey(int network, int groundGen, object cutoffStamp, int stateFlags,
            RoadCrossing c, End natural, Vector2 bank, Vector2 pinned, bool near, RoadLocationProtection.Targets locations, float cap, int most)
        {
            Network = network; GroundGen = groundGen; CutoffStamp = cutoffStamp; StateFlags = stateFlags;
            NaturalSteps = natural.Steps; Most = most; RaiseAtMost = c.RaiseAtMost;
            Kind = (int)c.Kind; Style = (int)c.Style; Kit = c.Kit.HasValue ? (int)c.Kit.Value : -1;
            BoolFlags = (near ? 1 : 0) | (c.ValleyJump ? 2 : 0) | (c.OnTops ? 4 : 0) | (c.EndsToWater ? 8 : 0)
                | (c.Shallow ? 16 : 0) | (c.Shared ? 32 : 0) | (c.Invalid ? 64 : 0) | (c.NoBoatLane ? 128 : 0);
            FromX = FloatBits.ToInt(c.FromBank.x); FromY = FloatBits.ToInt(c.FromBank.y);
            ToX = FloatBits.ToInt(c.ToBank.x); ToY = FloatBits.ToInt(c.ToBank.y);
            BankX = FloatBits.ToInt(bank.x); BankY = FloatBits.ToInt(bank.y);
            PinX = FloatBits.ToInt(pinned.x); PinY = FloatBits.ToInt(pinned.y);
            EdgeX = FloatBits.ToInt(natural.Edge.x); EdgeY = FloatBits.ToInt(natural.Edge.y);
            UpX = FloatBits.ToInt(natural.Up.x); UpY = FloatBits.ToInt(natural.Up.y);
            HeightBits = FloatBits.ToInt(natural.Height); CapBits = FloatBits.ToInt(cap);
            WaterBits = FloatBits.ToInt(c.WaterLevel); BedBits = FloatBits.ToInt(c.RiverbedHeight);
            FairwayWidthBits = FloatBits.ToInt(c.FairwayWidth);
            byte has = 0;
            if (c.FairwayCenter is Vector2 fw) { has |= 1; FairwayX = FloatBits.ToInt(fw.x); FairwayY = FloatBits.ToInt(fw.y); }
            else { FairwayX = 0; FairwayY = 0; }
            if (locations.Start is Vector2 s) { has |= 2; StartX = FloatBits.ToInt(s.x); StartY = FloatBits.ToInt(s.y); }
            else { StartX = 0; StartY = 0; }
            if (locations.End is Vector2 e) { has |= 4; EndX = FloatBits.ToInt(e.x); EndY = FloatBits.ToInt(e.y); }
            else { EndX = 0; EndY = 0; }
            if (locations.Into is Vector2 into) { has |= 8; IntoX = FloatBits.ToInt(into.x); IntoY = FloatBits.ToInt(into.y); }
            else { IntoX = 0; IntoY = 0; }
            HasFlags = has;
        }

        public bool Equals(PinnedGateKey o) =>
            Network == o.Network && GroundGen == o.GroundGen && ReferenceEquals(CutoffStamp, o.CutoffStamp)
            && StateFlags == o.StateFlags && BoolFlags == o.BoolFlags && HasFlags == o.HasFlags
            && PinX == o.PinX && PinY == o.PinY && BankX == o.BankX && BankY == o.BankY
            && FromX == o.FromX && FromY == o.FromY && ToX == o.ToX && ToY == o.ToY
            && EdgeX == o.EdgeX && EdgeY == o.EdgeY && UpX == o.UpX && UpY == o.UpY
            && HeightBits == o.HeightBits && NaturalSteps == o.NaturalSteps && Most == o.Most && CapBits == o.CapBits
            && RaiseAtMost == o.RaiseAtMost && Kind == o.Kind && Style == o.Style && Kit == o.Kit
            && WaterBits == o.WaterBits && BedBits == o.BedBits && FairwayWidthBits == o.FairwayWidthBits
            && FairwayX == o.FairwayX && FairwayY == o.FairwayY
            && StartX == o.StartX && StartY == o.StartY && EndX == o.EndX && EndY == o.EndY && IntoX == o.IntoX && IntoY == o.IntoY;

        public override bool Equals(object? obj) => obj is PinnedGateKey o && Equals(o);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = Network;
                h = h * 397 ^ GroundGen;
                h = h * 397 ^ System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(CutoffStamp);
                h = h * 397 ^ StateFlags;
                h = h * 397 ^ BoolFlags;
                h = h * 397 ^ HasFlags;
                h = h * 397 ^ FromX; h = h * 397 ^ FromY;
                h = h * 397 ^ ToX; h = h * 397 ^ ToY;
                h = h * 397 ^ PinX; h = h * 397 ^ PinY;
                h = h * 397 ^ EdgeX; h = h * 397 ^ EdgeY;
                h = h * 397 ^ HeightBits; h = h * 397 ^ NaturalSteps;
                h = h * 397 ^ CapBits; h = h * 397 ^ Most;
                h = h * 397 ^ StartX; h = h * 397 ^ EndX; h = h * 397 ^ IntoX;
                return h;
            }
        }
    }

    /// <summary>The ways of a pinned end (<see cref="AtSite"/>), with what they read of the keep-outs where the memos keep that.</summary>
    private static Options WaysRead(End natural, Road road, Func<Vector2, float> ground, float cap, int most, WorldGenerator world, RoadRules rules, out RoadLocationProtection.LineRead? line) =>
        RoadLocationProtection.LineRead.Reading(IslandMemos.For(world, rules).ReadsKeepOuts, () => AtSite(natural, false, road, ground, cap, most, rules), out line);

    internal static EndGate? PinnedGate(RoadCrossing crossing, End natural, Vector2 bank, Vector2 pinned, bool near, RoadLocationProtection.Targets locations,
        WorldGenerator world, float cap, int most, RoadRules rules)
    {
        bool cacheable = RoadWiggle.HeldAt == null && RoadTerrainModifier.StoringNow == null;
        int network = 0, groundGen = 0;
        object? cutoffStamp = null;
        PinnedGateKey key = default;
        if (cacheable)
        {
            network = RoadNetworkGenerator.IslandNetworkVersion;
            groundGen = RoadStairRuns.GroundGeneration;
            cutoffStamp = NetworkCutoff.PlanningStampButKeepOuts;
            key = new PinnedGateKey(network, groundGen, cutoffStamp, PinnedStateFlags(),
                crossing, natural, bank, pinned, near, locations, cap, most);
            if (IslandMemos.For(world, rules).PinnedGates.TryGet(key, out CachedPinnedGate? known) && known.Line?.Unchanged() != false)
            {
                RoadLocationProtection.LineRead.Taken(known.Line);
                t_fixedRefused = 0;
                return known.Gate;
            }
        }
        Func<Vector2, float> G = RoadNetworkGenerator.GroundBeforeRoads(world);
        // The road as the build sees it: from the start to the near bank, from the far bank to the goal.
        var path = near ? new List<Vector2> { pinned, bank } : new List<Vector2> { bank, pinned };
        var fixedPoint = new FixedPoint(pinned, null, locations, world);
        var road = new Road(path, near ? 1 : 0, near ? -1 : +1, near ? 0 : 1, false, null, RoadConstants.RoadWidth, G)
            { Fixed = fixedPoint, HeldEnd = HeldEndHeight(pinned, fixedPoint, RoadConstants.RoadWidth, rules) };
        t_inSiteFixed = true;
        t_fixedRefused = 0;
        bool missedBefore = LocationLevelling.PreparationMissedHere;
        Options ways;
        RoadLocationProtection.LineRead? line;
        try { using (EndSite(crossing, world)) ways = WaysRead(natural, road, G, cap, most, world, rules, out line); }
        finally { t_inSiteFixed = false; }
        EndGate? gate = ways.Best is null ? null : new EndGate(EndGate.PinnedHeading, new[] { bank, pinned }, ways);
        if (cacheable && (!LocationLevelling.PreparationMissedHere || missedBefore)
            && RoadNetworkGenerator.IslandNetworkVersion == network
            && RoadStairRuns.GroundGeneration == groundGen
            && ReferenceEquals(NetworkCutoff.PlanningStampButKeepOuts, cutoffStamp))
        {
            IslandMemos.For(world, rules).PinnedGates.Set(key, new CachedPinnedGate(gate, line));
        }
        return gate;
    }

    /// <summary>
    /// <paramref name="gates"/>, the gates of <paramref name="crossing"/>, for a search pinned to <paramref name="starts"/> and
    /// <paramref name="ends"/> (a pinned point inside an end's zone is the exact and only gate on that side): an end
    /// every pinned point of whose side lies within its landing reach of its foot (<see cref="LandReach"/>, the fixed-point rule's own reach; the
    /// scope the straight read had) has those points' exact gates (<see cref="PinnedGate"/>) and no other; a side with a pinned
    /// point out of reach, or none, keeps its gates. The same object where neither side is pinned.
    /// </summary>
    internal static CrossingGates PinnedGates(CrossingGates gates, RoadCrossing crossing, WorldGenerator world, float cap, RoadRules rules,
        IReadOnlyList<Vector2> starts, IReadOnlyList<Vector2> ends, RoadLocationProtection.Targets locations)
    {
        if (gates.IsRoad) return gates;
        var (n, f) = Natural(crossing, world, rules);
        if (!n.IsStructure) return gates;
        int most = MostSteps(crossing, world);
        EndGate[]? Side(End natural, Vector2 bank, IReadOnlyList<Vector2> pinned, bool near)
        {
            if (pinned.Count == 0 || !natural.IsStructure) return null;
            foreach (Vector2 p in pinned) if (Vector2.Distance(p, natural.Meet) > LandReach(natural, cap)) return null;
            var exact = new List<EndGate>();
            foreach (Vector2 p in pinned)
                if (PinnedGate(crossing, natural, bank, p, near, locations, world, cap, most, rules) is EndGate g) exact.Add(g);
            return exact.ToArray();
        }
        EndGate[]? near = Side(n, crossing.FromBank, starts, true), far = Side(f, crossing.ToBank, ends, false);
        if (near == null && far == null) return gates;
        // The far end is not asked where the near end has no gate (Gates): asked here where the near end's only gates are pinned.
        EndGate[] farGates = far ?? (gates.Near.Length > 0 || gates.Far.Length > 0 ? gates.Far
            : EndGates(crossing, f, crossing.ToBank, crossing.FromBank, RoadNetworkGenerator.GroundBeforeRoads(world), cap, most, world, rules));
        return new CrossingGates(false, near ?? gates.Near, farGates);
    }
}
