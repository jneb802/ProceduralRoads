using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A road's grade and walk judged on the finished ground: the ground the terrain
/// writer builds once the road is stored, after every cut and fill of the network so far and its own (StructureGround.At, the one
/// predictor, read with the road as written: <see cref="AsWritten"/>), by the judges its stored heights are judged by: the one judge of a
/// finished profile's grade (RoadSpatialGrid.WorstOverLimit, at the cap: RoadGrade.Configured, a last-resort pitch's edges at their own,
/// RoadPitches.LimitCap; a stretch of two steps in a row past it refused, as the offline gate fails the built ground) and the walk between its stretches (<see cref="WalkStep"/>: <see cref="PiecesMeet"/>, StairLayout.Walkable). The
/// laid roads its earthwork moves are judged again on the finished ground with it and without it: a road that spoils the grade or the
/// walk of a road laid before it is refused, never the earlier road moved (reject, never protect). No number of its own.
/// </summary>
public static partial class RoadNetworkGenerator
{
    /// <summary>Why a road with a stretch past the grade cap on the finished ground is refused (<see cref="FinishedRefusal"/>).</summary>
    internal const string FinishedGradeRefusal = "past the grade cap on the finished ground";
    /// <summary>Why a road with a step no one walks up on the finished ground is refused (<see cref="FinishedRefusal"/>).</summary>
    internal const string FinishedWalkRefusal = "a step no one walks up on the finished ground";
    /// <summary>Why a road whose earthwork takes a road laid before it past the grade cap, or leaves a step on it or between the two that
    /// no one walks up, on the finished ground, is refused (<see cref="FinishedRefusal"/>).</summary>
    internal const string SpoilsALaidRoadRefusal = "it spoils a road laid before it on the finished ground";
    /// <summary>Why a road that does not walk onto a structure's end it meets, on the finished ground, is refused (<see cref="FinishedRefusal"/>,
    /// StructureEnds.WalksOntoItsRoad).</summary>
    internal const string FinishedEndRefusal = "a structure's end its road does not walk onto on the finished ground";

    /// <summary>Why a road on the dry ground in a river's course whose fill or shoulders raise the river's own bed is refused
    /// (<see cref="FinishedRefusal"/>, <see cref="FillsARiver"/>).</summary>
    internal const string FillsARiverRefusal = "it fills a river's bed";
    /// <summary>How much of a road's shoulder may lie on a river's bed, metres high: the thin edge of a bank's slope, never a channel filled.</summary>
    private const float MostBedRaised = 0.5f;

    /// <summary>Roads refused by the finished-ground judge (<see cref="FinishedRefusal"/>): for their own grade, their own walk, a structure's
    /// end of their own they do not walk onto, a laid road or a laid structure's end they spoil; and laid roads or ends already past the
    /// rules there without the road (not this road's: counted, not judged).</summary>
    internal static int FinishedGradeRefused, FinishedWalkRefused, FinishedEndRefused, FinishedSpoilsRefused, FinishedLaidAlreadyFailing;
    /// <summary>Roads refused on the finished ground at a ford they wade given its next treatment (GenerateRoadCore,
    /// <see cref="WadedFordAt"/>): a shallow pool's style refused at its site, the roads then built; a river's ford searched round.</summary>
    internal static int FordEdgeRetried, FordEdgeBuilt, FordEdgeSearchedRound;

    /// <summary>
    /// The ford <paramref name="road"/> wades (of its own: not shared, valid, waded) on whose crossing, or on whose bank within the land road's writing reach
    /// (RoadSpatialGrid.ZoneReach of the road's width: the land road's last levelled points blend over the wade's paint-only bank,
    /// the writer's own reach), <paramref name="at"/> lies; null where none.
    /// </summary>
    internal static RoadCrossing? WadedFordAt(PlannedRoad road, Vector2 at)
    {
        if (road.Crossings == null || road.Path == null || road.Path.Count == 0) return null;
        float width = road.Plans is { Count: > 0 } ? road.Plans.Max(p => p.Width) : RoadConstants.RoadWidth;
        float reach = RoadSpatialGrid.ZoneReach(width);
        foreach (RoadCrossing c in road.Crossings)
        {
            if (c.Shared || c.Invalid || c.Kind != CrossingKind.Ford || c.Style != FordStyle.Wade) continue;
            int from = Mathf.Clamp(c.FromIndex, 0, road.Path.Count - 1), to = Mathf.Clamp(c.ToIndex, 0, road.Path.Count - 1);
            for (int i = from; i <= to; i++)
            {
                Vector2 a = road.Path[i], b = road.Path[Mathf.Min(i + 1, to)];
                Vector2 ab = b - a;
                float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(at - a, ab) / ab.sqrMagnitude) : 0f;
                if (Vector2.Distance(at, a + ab * t) <= reach) return c;
            }
        }
        return null;
    }

    /// <summary>
    /// The road's grade and walk on the finished ground, and the laid roads' it moves; null where all hold. Asked last in the one list
    /// (<see cref="RoadRefusal"/>), of what the road stores (<paramref name="written"/>): its own pieces (<see cref="WrittenRoad.Own"/>: no
    /// stretch it rides, no deck kept clear) in travel order with its ends carried into their locations and its ways onto their landings
    /// (as <see cref="ShapeRefusal"/>), its waded pieces among them (a wade is stored road, walked on its bed), its junctions' fill and its
    /// staircases' start pads, off the walked pieces over them (<see cref="OffItsWalkedPieces"/>). A point a structure end's joining piece covers is walked on the piece, not on the ground (StructureEnds.End.Covers):
    /// left out. A point whose finished ground is not known (inside a Location whose ground is not read yet) is read at its stored height.
    /// </summary>
    internal static Refusal? FinishedRefusal(PlannedRoad road, WrittenRoad written, RoadRules rules)
    {
        // Every judge here reads the finished ground: a walker's step there is StairLayout.FinishedStepUp (everything is planned to StepUp).
        using IDisposable finishedStep = StairLayout.OnTheFinishedGround();
        // Every place it meets steps, read on the finished ground as the road will stand once stored (AsWritten):
        // first each end of every staircase it lays, by the one end reader (StairEnds.Read through RoadStairRuns.NoWayOff, on
        // StairEnds.GroundOf: the ground the staircase-end audit reads them on once stored), its own and the network's meeting it end to
        // end joined to it (StairStructures.MetAtEnds), and every flight off its decks it stores as a staircase (DeckFlightRuns: a deck
        // flight's ends read by the same end reader as a road staircase's, its foot or top on the road met by its road or the road
        // refused), on the ground with their cuts and walks as they are stored with it ...
        Vector2? noWay;
        string noWayWhy;
        var flights = DeckFlightRuns(written.Stored, written.Own).ConvertAll(f => (f.run, f.flight.Plan));
        List<StairRun> stored = written.Footprint.Runs.ConvertAll(r => r.run);
        stored.AddRange(flights.ConvertAll(f => f.run));
        using (AsWritten(written.Footprint, flights))
            noWay = RoadStairRuns.NoWayOff(stored, run => StairEnds.GroundOf(GenerationWorld, rules), out noWayWhy, rules);
        if (noWay is Vector2 offAt) return new Refusal(noWayWhy, offAt) { Tag = "[STAIRS]", Kind = PlannerRefusalKind.TooSteep };
        WorldGenerator? world = GenerationWorld ?? WorldGenerator.instance;
        if (world == null) return null;

        // What writes: its points at the writer's reach (as ChangedUnderStructures reads them), and the stored points it raises.
        var reaching = new List<(Vector2 p, float reach)>();
        foreach (RoadSpatialGrid.RoadPoint rp in WrittenPoints(written.Footprint))
            reaching.Add((rp.p, rp.cutOnly ? RoadTerrainModifier.CutReach(rp.w) : RoadSpatialGrid.ZoneReach(rp.w)));
        foreach (RoadSpatialGrid.RoadPoint rp in written.Ground.Raises().Sources) reaching.Add((rp.p, RoadSpatialGrid.ZoneReach(rp.w)));
        Vector2 low = new(float.PositiveInfinity, float.PositiveInfinity), high = new(float.NegativeInfinity, float.NegativeInfinity);
        foreach (var (p, r) in reaching)
        {
            low = new Vector2(Mathf.Min(low.x, p.x - r), Mathf.Min(low.y, p.y - r));
            high = new Vector2(Mathf.Max(high.x, p.x + r), Mathf.Max(high.y, p.y + r));
        }
        // ... then each structure end it meets, walked onto from it: its own crossings' ends with it, and the network's ends near what it
        // writes with it where they were walked onto without it (a laid end it spoils). The points a joining piece covers are left out of
        // the road's walk below; this is the walk between the road and the piece.
        if (EndNotWalkedOnto(written, world, low, high, out Vector2 endAt, out string endSaid, rules) is bool laidEnd)
        {
            DevBuild.Count(ref laidEnd ? ref FinishedSpoilsRefused : ref FinishedEndRefused);
            return laidEnd
                ? new Refusal(SpoilsALaidRoadRefusal, SpoilsALaidRoadRefusal + ": " + endSaid, endAt) { Tag = "[FINISHED]", Kind = PlannerRefusalKind.AnotherRoadInTheWay }
                : new Refusal(FinishedEndRefusal, FinishedEndRefusal + ": " + endSaid, endAt) { Tag = "[FINISHED]", Kind = PlannerRefusalKind.TooSteep };
        }

        // Its grade and walk on the finished ground.
        if (reaching.Count == 0) return null;
        Func<Vector2, float> with;
        using (AsWritten(written.Footprint)) with = StructureGround.At(world, rules);
        var extras = new List<RoadSpatialGrid.PlannedPath>(road.Carried);
        foreach (var entry in road.Entries) if (entry.road != null) extras.Add(entry.road);
        List<RoadSpatialGrid.PlannedPath> line = InTravelOrder(written.Own, extras);
        List<StructureEnds.End> ends = CoveringEnds(written.Stored, world, low, high, rules);

        var own = new List<RoadSpatialGrid.PlannedPath>();
        foreach (RoadSpatialGrid.PlannedPath piece in line) own.AddRange(OnTheGround(piece, with, ends));
        var level = new List<RoadSpatialGrid.PlannedPath>();
        foreach (RoadSpatialGrid.PlannedPath piece in written.Fills.Concat(written.Pads)) level.AddRange(PointByPoint(OnTheGround(OffItsWalkedPieces(piece), with, ends)));

        float cap = RoadGrade.Configured;
        foreach (RoadSpatialGrid.PlannedPath piece in own)
            if (PastTheCap(piece, cap) is int i)
            {
                DevBuild.Count(ref FinishedGradeRefused);
                return new Refusal(FinishedGradeRefusal, FormattableString.Invariant(
                    $"{FinishedGradeRefusal}: {piece.Heights[i - 1]:F2} -> {piece.Heights[i]:F2} -> {piece.Heights[i + 1]:F2} m over {Vector2.Distance(piece.Points[i - 1], piece.Points[i]):F2} and {Vector2.Distance(piece.Points[i], piece.Points[i + 1]):F2} m"),
                    piece.Points[i]) { Tag = "[FINISHED]", Kind = PlannerRefusalKind.TooSteep };
            }
        if (WalkStep(own, out Vector2 at, level) is string step)
        {
            DevBuild.Count(ref FinishedWalkRefused);
            return new Refusal(FinishedWalkRefusal, FinishedWalkRefusal + step.Substring(WalkStepRefusal.Length), at) { Tag = "[FINISHED]", Kind = PlannerRefusalKind.TooSteep };
        }

        if (rules.DryRiverBeds && FillsARiver(written, road.Crossings, world, with, rules, out at))
            return new Refusal(FillsARiverRefusal, at) { Tag = "[FINISHED]", Kind = PlannerRefusalKind.FillsARiver };

        // The laid roads it moves, read with it and without it. Only a change it makes is its own: a laid road already past the rules
        // there without it is counted, not judged.
        Func<Vector2, float> without = StructureGround.At(world, rules);
        if (WadesSpoiled(reaching, own, with, without, ends, out at, out string? wade))
        {
            DevBuild.Count(ref FinishedSpoilsRefused);
            return new Refusal(SpoilsALaidRoadRefusal, SpoilsALaidRoadRefusal + ": a waded ford's walk" + wade, at) { Tag = "[FINISHED]", Kind = PlannerRefusalKind.AnotherRoadInTheWay };
        }
        List<(int road, Vector2[][] pieces)> laid = RoadSpatialGrid.LaidNear(reaching);
        if (laid.Count == 0) return null;
        var laidWith = new List<RoadSpatialGrid.PlannedPath>();
        var laidWithout = new List<RoadSpatialGrid.PlannedPath>();
        foreach (var (_, pieces) in laid)
            foreach (Vector2[] piece in pieces)
            {
                if (piece.Length < 2) continue;
                // The stretch of it within the box its writing reaches, and a walker's reach either side (WalkStepReach) along it.
                int first = -1, last = -1;
                for (int i = 0; i < piece.Length; i++)
                    if (piece[i].x >= low.x && piece[i].x <= high.x && piece[i].y >= low.y && piece[i].y <= high.y) { if (first < 0) first = i; last = i; }
                if (first < 0) continue;
                first = Along(piece, first, -1);
                last = Along(piece, last, 1);
                var points = new List<Vector2>(piece.Skip(first).Take(last - first + 1));
                foreach (var (p0, p1) in Uncovered(points, RoadConstants.RoadWidth * 0.5f, ends))
                {
                    var pts = points.GetRange(p0, p1 - p0 + 1);
                    var hw = pts.ConvertAll(p => with(p));
                    var ho = pts.ConvertAll(p => without(p));
                    var a = Piece(pts, hw);
                    var b = Piece(pts, ho);
                    laidWith.Add(a);
                    laidWithout.Add(b);
                    // A stretch past the cap with it that is not one without it, on a point it moves (a laid pitch's edges stay as
                    // they were: the record keeps no grades, so a stretch past the cap there without it is not its own).
                    var moved = new bool[pts.Count];
                    for (int i = 0; i < pts.Count; i++) moved[i] = FloatBits.Abs(hw[i] - ho[i]) > RoadConstants.MinHeightDeltaThreshold;
                    if (Array.IndexOf(moved, true) < 0) continue;
                    var before = new HashSet<int>(StretchesPastTheCap(pts, ho, null, cap, RoadSpatialGrid.RoadStep(a.Width)));
                    foreach (int i in StretchesPastTheCap(pts, hw, null, cap, RoadSpatialGrid.RoadStep(a.Width)))
                    {
                        if (before.Contains(i)) { DevBuild.Count(ref FinishedLaidAlreadyFailing); continue; }
                        if (!moved[i - 1] && !moved[i] && !moved[i + 1]) continue;
                        DevBuild.Count(ref FinishedSpoilsRefused);
                        return new Refusal(SpoilsALaidRoadRefusal, FormattableString.Invariant(
                            $"{SpoilsALaidRoadRefusal}: its grade {ho[i - 1]:F2} -> {ho[i]:F2} -> {ho[i + 1]:F2} m without it, {hw[i - 1]:F2} -> {hw[i]:F2} -> {hw[i + 1]:F2} m with it"),
                            pts[i]) { Tag = "[FINISHED]", Kind = PlannerRefusalKind.AnotherRoadInTheWay };
                    }
                }
            }
        if (laidWith.Count == 0) return null;
        if (WalkStep(laidWithout, out _) != null)
        {
            DevBuild.Count(ref FinishedLaidAlreadyFailing);
            return null;
        }
        if ((WalkStep(laidWith, out at) ?? WalkStep(own.Concat(laidWith).ToList(), out at, level)) is string spoiled)
        {
            DevBuild.Count(ref FinishedSpoilsRefused);
            return new Refusal(SpoilsALaidRoadRefusal, SpoilsALaidRoadRefusal + ": its walk" + spoiled.Substring(WalkStepRefusal.Length), at) { Tag = "[FINISHED]", Kind = PlannerRefusalKind.AnotherRoadInTheWay };
        }
        return null;
    }

    /// <summary>
    /// Whether a road raises ground under a river's water: each terrain vertex the writer reaches that is nearest a point of the road standing in
    /// the river's course (RoadWater.InCourse), off the jumps of its crossings (<see cref="RoadCrossing.Searched"/>: their banks are their own), its finished ground
    /// (<paramref name="with"/>) more than <see cref="MostBedRaised"/> over the bed as it is.
    /// </summary>
    private static bool FillsARiver(WrittenRoad written, List<RoadCrossing> crossings, WorldGenerator world, Func<Vector2, float> with, RoadRules rules, out Vector2 at)
    {
        Func<Vector2, float>? without = null;
        var asked = new HashSet<(int, int)>();
        bool Crosses(Vector2 p) => crossings.Exists(c => (c.Searched ?? new List<(Vector2 from, Vector2 to)> { (c.FromBank, c.ToBank) })
            .Exists(jump => Geometry2D.DistanceToSegment(p, jump.from, jump.to) <= RoadConstants.RoadWidth));
        List<RoadSpatialGrid.RoadPoint> road = WrittenPoints(written.Footprint).FindAll(rp => rp.Levelled);
        foreach (RoadSpatialGrid.RoadPoint rp in road)
        {
            if (!RoadWater.InCourse(RoadWater.RiverAt(world, rp.p)) || Crosses(rp.p)) continue;
            float reach = RoadSpatialGrid.ZoneReach(rp.w);
            for (int x = Mathf.CeilToInt(rp.p.x - reach); x <= rp.p.x + reach; x++)
                for (int z = Mathf.CeilToInt(rp.p.y - reach); z <= rp.p.y + reach; z++)
                {
                    var bed = new Vector2(x, z);
                    float away = (bed - rp.p).sqrMagnitude;
                    if (away > reach * reach || asked.Contains((x, z)) || !RoadWater.Wet(RoadWater.Ground(world, bed))
                        || !RoadWater.InCourse(RoadWater.RiverAt(world, bed))) continue;
                    // The nearest of the road's points shapes it: another in the course asks of its own.
                    if (road.Exists(other => (other.p - bed).sqrMagnitude < away)) continue;
                    asked.Add((x, z));
                    without ??= StructureGround.At(world, rules);
                    if (with(bed) - without(bed) <= MostBedRaised) continue;
                    // Told where the road stands, for the next search to go round.
                    at = rp.p;
                    return true;
                }
        }
        at = default;
        return false;
    }

    /// <summary>
    /// A waded ford stored before the road (its points painted on the bed, RoadSpatialGrid.RoadPoint.paintOnly: the laid record keeps no
    /// wade, so <see cref="RoadSpatialGrid.LaidNear"/> never reads one) that the road's levelling spoils: each such point within the writer's
    /// reach of what it writes (RoadSpatialGrid.GetRoadPointsNearPosition) that it moves (<see cref="RoadConstants.MinHeightDeltaThreshold"/>),
    /// paired with every stored road point and every point of the road's own stretches within a walker's reach (<see cref="WalkStepReach"/>),
    /// as the offline gate pairs points it knows no piece of: two that no longer meet (<see cref="PiecesMeet"/>) with the road and met
    /// without it (a pair with one of the road's own points: with it only). Said in <paramref name="said"/> with the step and the
    /// heights.
    /// </summary>
    private static bool WadesSpoiled(List<(Vector2 p, float reach)> reaching, List<RoadSpatialGrid.PlannedPath> own, Func<Vector2, float> with,
        Func<Vector2, float> without, List<StructureEnds.End> ends, out Vector2 at, out string? said)
    {
        at = default;
        said = null;
        var wades = new Dictionary<Vector2, RoadSpatialGrid.RoadPoint>();
        foreach (var (p, reach) in reaching)
            foreach (RoadSpatialGrid.RoadPoint rp in RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(p.x, 0f, p.y), reach))
                if (rp.paintOnly && rp.Walked && !wades.ContainsKey(rp.p)) wades[rp.p] = rp;
        if (wades.Count == 0) return false;
        var ownPoints = new List<(Vector2 p, float h)>();
        foreach (RoadSpatialGrid.PlannedPath piece in own)
            for (int i = 0; i < Mathf.Min(piece.Points.Count, piece.Heights.Count); i++) ownPoints.Add((piece.Points[i], piece.Heights[i]));
        foreach (RoadSpatialGrid.RoadPoint w in wades.Values)
        {
            if (ends.Exists(e => e.Covers(w.p, w.w * 0.5f))) continue;
            float aw = with(w.p), ao = without(w.p);
            if (float.IsNaN(aw) || float.IsNaN(ao)) continue;
            bool moved = FloatBits.Abs(aw - ao) > RoadConstants.MinHeightDeltaThreshold;
            if (moved)
                foreach (RoadSpatialGrid.RoadPoint b in RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(w.p.x, 0f, w.p.y), WalkStepReach))
                {
                    if (!b.Walked || b.p == w.p || ends.Exists(e => e.Covers(b.p, b.w * 0.5f))) continue;
                    float d = Vector2.Distance(w.p, b.p);
                    if (d > WalkStepReach) continue;
                    float bw = with(b.p), bo = without(b.p);
                    if (float.IsNaN(bw) || float.IsNaN(bo)) continue;
                    if (PiecesMeet(FloatBits.Abs(aw - bw), d) || !PiecesMeet(FloatBits.Abs(ao - bo), d)) continue;
                    at = w.p;
                    said = FormattableString.Invariant($": {FloatBits.Abs(aw - bw):F2} m over {d:F1} m ({ao:F2} / {bo:F2} m without it, {aw:F2} / {bw:F2} m with it)");
                    return true;
                }
            foreach (var (p, h) in ownPoints)
            {
                float d = Vector2.Distance(w.p, p);
                if (d > WalkStepReach || d < 1e-3f || PiecesMeet(FloatBits.Abs(aw - h), d)) continue;
                at = w.p;
                said = FormattableString.Invariant($": {FloatBits.Abs(aw - h):F2} m over {d:F1} m to its own stretch");
                return true;
            }
        }
        return false;
    }

    /// <summary>The index <paramref name="from"/> moved along <paramref name="piece"/> in direction <paramref name="dir"/> as far as a
    /// walker's reach (<see cref="WalkStepReach"/>): the points a step judge pairs with it.</summary>
    private static int Along(Vector2[] piece, int from, int dir)
    {
        float run = 0f;
        int i = from;
        while (i + dir >= 0 && i + dir < piece.Length && run <= WalkStepReach)
        {
            run += Vector2.Distance(piece[i], piece[i + dir]);
            i += dir;
        }
        return i;
    }

    /// <summary>A piece of road at <paramref name="points"/>, <paramref name="heights"/> high, the default width, judged at the cap.</summary>
    private static RoadSpatialGrid.PlannedPath Piece(List<Vector2> points, List<float> heights) =>
        new(points, heights, RoadConstants.RoadWidth,
            points.Zip(points.Skip(1), Vector2.Distance).Sum(), false);

    /// <summary>
    /// A start pad's points no walked piece of its staircase stands over (RoadSpatialGrid.PlannedPath.UnderAWalkedPiece, the pad owner's
    /// own lattice test, RoadEndRing.PadUnder): under a piece the walker stands on the piece, whose walk is judged as the staircase's
    /// (its steps by its layout, StairLayout.Walkable; its end onto the road by StairEnds.Read through RoadStairRuns.NoWayOff, first in
    /// <see cref="FinishedRefusal"/>), and the ground its own cuts leave under it is no one's walk. The road's own end outside every walked
    /// piece is walked on the pad. Any other path (a junction's fill) whole.
    /// </summary>
    internal static RoadSpatialGrid.PlannedPath OffItsWalkedPieces(RoadSpatialGrid.PlannedPath piece)
    {
        if (piece.UnderAWalkedPiece is not List<bool> under || !under.Contains(true)) return piece;
        var points = new List<Vector2>();
        var heights = new List<float>();
        for (int i = 0; i < Mathf.Min(piece.Points.Count, piece.Heights.Count); i++)
            if (i >= under.Count || !under[i]) { points.Add(piece.Points[i]); heights.Add(piece.Heights[i]); }
        return new RoadSpatialGrid.PlannedPath(points, heights, piece.Width, 0f, false);
    }

    /// <summary>
    /// A junction's fill or a start pad on the finished ground as the walk judge reads it (<see cref="WalkStep"/>'s pads): each point its
    /// own, so every two of its points within a walker's reach are judged as two stretches meet (<see cref="PiecesMeet"/>). Stored, a pad
    /// is level and its points are never steps of one another; on the finished ground a staircase's cut can dig part of it (the writer's
    /// lower cut beats its fill), and a walker crosses the pad from point to point, as the offline gate pairs them.
    /// </summary>
    internal static IEnumerable<RoadSpatialGrid.PlannedPath> PointByPoint(IEnumerable<RoadSpatialGrid.PlannedPath> pieces)
    {
        foreach (RoadSpatialGrid.PlannedPath piece in pieces)
            for (int i = 0; i < Mathf.Min(piece.Points.Count, piece.Heights.Count); i++)
                yield return new RoadSpatialGrid.PlannedPath(new List<Vector2> { piece.Points[i] }, new List<float> { piece.Heights[i] },
                    piece.Width, 0f, false);
    }

    /// <summary>
    /// A structure end the road meets that a walker does not step between and the road on the finished ground (StructureEnds.WalksOntoItsRoad,
    /// the staircase ends' one reader, StairLayout.StepUp): of the road's own crossings (<see cref="WrittenRoad.Stored"/>), on the ground with it
    /// (false); else of the network's crossings with an end in the box (<paramref name="low"/>, <paramref name="high"/>) what it writes reaches,
    /// one not walked onto with it that was without it (true: a laid end it spoils; one not walked onto either way is counted, not judged).
    /// Null where every end is walked onto. Said in <paramref name="said"/>, where in <paramref name="at"/> (the meeting point).
    /// </summary>
    private static bool? EndNotWalkedOnto(WrittenRoad written, WorldGenerator world, Vector2 low, Vector2 high, out Vector2 at, out string said, RoadRules rules)
    {
        at = default;
        said = "";
        var own = new List<(RoadCrossing c, StructureEnds.End end, string which)>();
        var near = new List<(RoadCrossing c, StructureEnds.End end, string which)>();
        foreach (RoadCrossing c in written.Stored) Add(own, c, null);
        foreach (RoadCrossing c in CrossingsSnapshot()) if (!written.Stored.Contains(c)) Add(near, c, e => e.Meet.x >= low.x && e.Meet.x <= high.x && e.Meet.y >= low.y && e.Meet.y <= high.y);
        if (own.Count == 0 && near.Count == 0) return null;
        var spoiled = new List<(RoadCrossing c, StructureEnds.End end, string which, float off)>();
        using (AsWritten(written.Footprint))
        {
            Func<float, float, float> with = StairEnds.FinishedGround(world, rules);
            foreach (var (c, end, which) in own)
                if (!StructureEnds.WalksOntoItsRoad(end, with, out float off))
                {
                    (at, said) = (end.Meet, Said(c, end, which, off));
                    return false;
                }
            foreach (var (c, end, which) in near)
                if (!StructureEnds.WalksOntoItsRoad(end, with, out float off)) spoiled.Add((c, end, which, off));
        }
        if (spoiled.Count == 0) return null;
        Func<float, float, float> without = StairEnds.FinishedGround(world, rules);
        foreach (var (c, end, which, off) in spoiled)
        {
            if (!StructureEnds.WalksOntoItsRoad(end, without, out _)) { DevBuild.Count(ref FinishedLaidAlreadyFailing); continue; }
            (at, said) = (end.Meet, Said(c, end, which, off));
            return true;
        }
        return null;

        void Add(List<(RoadCrossing, StructureEnds.End, string)> to, RoadCrossing c, Func<StructureEnds.End, bool>? inBox)
        {
            var (n, f) = StructureEnds.Of(c, world, rules);
            if (!n.IsStructure) return;
            // A RowStairs end meets a staircase directly off the deck edge (checked by NoWayOff above via run.DeckTop), not a road.
            if (!c.FromRowStairs && (inBox == null || inBox(n))) to.Add((c, n, "near"));
            if (!c.ToRowStairs && (inBox == null || inBox(f))) to.Add((c, f, "far"));
        }
        static string Said(RoadCrossing c, StructureEnds.End end, string which, float off) => FormattableString.Invariant(
            $"the {which} end of {c} ({StructureEnds.MeetKind(end)}) meets its road at {end.MeetHeight:F2} m at ({end.Meet.x:F1}, {end.Meet.y:F1}), the finished ground {StairLayout.EndReach:F1} m past it {off:+0.00;-0.00} m off");
    }

    /// <summary>The crossing of <paramref name="crossings"/> one of whose structure ends meets its road at <paramref name="at"/> (a
    /// finished-ground end refusal's point, <see cref="FinishedEndRefusal"/>: <c>End.Meet</c>); null where none does.</summary>
    internal static RoadCrossing? EndCrossingAt(IEnumerable<RoadCrossing> crossings, Vector2 at)
    {
        foreach (RoadCrossing c in crossings)
            foreach (StructureEnds.End? e in new[] { c.FromEnd, c.ToEnd })
                if (e is StructureEnds.End { IsStructure: true } end && Vector2.Distance(end.Meet, at) <= 0.01f) return c;
        return null;
    }

    /// <summary>The structure ends whose joining pieces may cover road in the box (<paramref name="low"/>, <paramref name="high"/>): the
    /// road's own crossings' (<paramref name="own"/>) and the network's, each a structure end (StructureEnds.Of, End.IsStructure).</summary>
    private static List<StructureEnds.End> CoveringEnds(IReadOnlyList<RoadCrossing> own, WorldGenerator world, Vector2 low, Vector2 high, RoadRules rules)
    {
        var ends = new List<StructureEnds.End>();
        foreach (RoadCrossing c in own.Concat(CrossingsSnapshot()))
        {
            var (near, far) = StructureEnds.Of(c, world, rules);
            foreach (var (end, rowStairs) in new[] { (near, c.FromRowStairs), (far, c.ToRowStairs) })
            {
                if (rowStairs || !end.IsStructure) continue;
                // A covered point lies within the joint's length along and a road's width across of the meeting point.
                float r = StructureEnds.JoinOverlap + RoadConstants.RoadWidth;
                if (end.Meet.x < low.x - r || end.Meet.x > high.x + r || end.Meet.y < low.y - r || end.Meet.y > high.y + r) continue;
                ends.Add(end);
            }
        }
        return ends;
    }

    /// <summary>The runs of <paramref name="points"/> no end's joining piece covers (StructureEnds.End.Covers), first and last index each.</summary>
    private static IEnumerable<(int first, int last)> Uncovered(IReadOnlyList<Vector2> points, float halfWidth, List<StructureEnds.End> ends)
    {
        int start = -1;
        for (int i = 0; i <= points.Count; i++)
        {
            bool open = i < points.Count && !ends.Exists(e => e.Covers(points[i], halfWidth));
            if (open && start < 0) start = i;
            if (!open && start >= 0) { yield return (start, i - 1); start = -1; }
        }
    }

    /// <summary>A stored piece of road as it stands on the finished ground <paramref name="ground"/>: each run of it no joining piece covers
    /// (<see cref="Uncovered"/>), its heights the finished ground's (its stored height where that is not known), walked (a waded piece too),
    /// its edges' limits the cap but for a last-resort pitch's own (the gate's reading: a rest or a landing judged at the cap).</summary>
    private static IEnumerable<RoadSpatialGrid.PlannedPath> OnTheGround(RoadSpatialGrid.PlannedPath piece, Func<Vector2, float> ground, List<StructureEnds.End> ends)
    {
        int n = Mathf.Min(piece.Points.Count, piece.Heights.Count);
        if (n == 0) yield break;
        float cap = RoadGrade.Configured;
        var points = piece.Points.GetRange(0, n);
        foreach (var (first, last) in Uncovered(points, piece.Width * 0.5f, ends))
        {
            var pts = points.GetRange(first, last - first + 1);
            var heights = new List<float>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                float g = ground(pts[i]);
                heights.Add(float.IsNaN(g) ? piece.Heights[first + i] : g);
            }
            List<float>? grades = piece.Grades != null && piece.Grades.Count == piece.Points.Count
                ? piece.Grades.GetRange(first, pts.Count).ConvertAll(g => g > cap ? g : cap) : null;
            yield return new RoadSpatialGrid.PlannedPath(pts, heights, piece.Width,
                pts.Zip(pts.Skip(1), Vector2.Distance).Sum(), false) { Grades = grades };
        }
    }

    /// <summary>Where a piece on the finished ground climbs past the cap for a stretch (RoadSpatialGrid.WorstOverLimit, its edges at their
    /// limits, RoadPitches.LimitCap, over one road step): the first point with a step past it on both sides; null where none. One step
    /// past it alone, the road within it either side, is not a stretch (the offline gate's reading of the built ground: it fails a stretch
    /// of two or more steps, an isolated step is a warning).</summary>
    private static int? PastTheCap(RoadSpatialGrid.PlannedPath piece, float cap)
    {
        foreach (int i in StretchesPastTheCap(piece.Points, piece.Heights, piece.Grades, RoadPitches.LimitCap(cap, piece.Grades), RoadSpatialGrid.RoadStep(piece.Width)))
            return i;
        return null;
    }

    /// <summary>Each point of a profile with a step past its limit on both sides of it (RoadSpatialGrid.WorstOverLimit's steps, judged as
    /// the built ground is: RoadGrade.BuiltRiseAllowance, the allowance the offline gate reads too): two steps in a row past the cap, a
    /// stretch.</summary>
    private static IEnumerable<int> StretchesPastTheCap(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, IReadOnlyList<float>? grades,
        float cap, float step)
    {
        if (points.Count < 3) yield break;
        var over = new List<int>();
        RoadSpatialGrid.WorstOverLimit(points, heights, grades, cap, step, null, over, built: true);
        var past = new HashSet<int>(over);
        foreach (int i in over)
            if (past.Contains(i + 1) && i + 1 < points.Count) yield return i;
    }
}
