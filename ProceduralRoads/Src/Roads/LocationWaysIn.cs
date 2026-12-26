using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// One owner of the ways into a location: a location has one way in up a face. Every way into a location, an approach staircase, a
/// road's way onto its landing and a road arriving at it as plain road, is a <see cref="Way"/>: where it sets off toward the
/// location and where it arrives, over its last stretch (<see cref="RoadNetworkGenerator.PlacedLocationReach"/> along it, a staircase whole),
/// and its grade read from the location's landing outward over the one reach (<see cref="Way.Grade"/>: net rise going away from the
/// location over the reach, or over its length along it where longer; up, down or level, <see cref="Way.Direction"/>).
/// A second way into the same location arriving the same way as one there already, heading within
/// <see cref="SameSideAngle"/> (90 degrees, not the road corridor's 25) of it, over its last stretch or as it steps onto the location
/// (<see cref="Way.Arrival"/>: a staircase's last flight onto its top, wherever its foot and its road lie), and going the same way
/// from the landing (both up or both down, however differently; else at a grade within <see cref="RoadSwitchbacks.LandingGrade"/> of
/// its grade), is that way built
/// twice (two staircases side by side up one face to one landing; a road up beside the staircase): a duplicate, dropped
/// (<see cref="Joining"/>, RoadNetworkGenerator.ReEndOnAWayIn): not built, and nothing replaces it where its other end is reached too (the location is reached
/// already); else only its stretch there, the road to its other end searched again from that way's road (RoadNetworkGenerator.DuplicateWhole). A road that joins a way in there straight away is one too
/// (<see cref="OnAWayIn"/>). Ways going opposite ways from the landing (one up and one down, or a level one and either) whose grades
/// differ by more than <see cref="RoadSwitchbacks.LandingGrade"/>, and ways 90 degrees or more apart (other faces, or in from the
/// other side), are other ways in. Off with the corridor snap, as the rest of the
/// corridor rule. The road corridor snap for roads not arriving at a location is its own rule (RoadNetworkGenerator.SnapToNetwork).
/// </summary>
public static class LocationWaysIn
{
    /// <summary>How far apart, in degrees, two ways climbing the same way onto one location may head and still be one way in
    /// (the same side of it): under it they are twins, at or over it other ways in (the road
    /// corridor's <see cref="RoadNetworkGenerator.CorridorAngle"/>, 25, is too tight for a location: a second staircase 30 to
    /// 60 degrees off the first still looks like two up the same side). Ways going opposite ways from the landing whose grades
    /// differ by more than <see cref="RoadSwitchbacks.LandingGrade"/> are never twins (<see cref="SameWay"/>).</summary>
    public const float SameSideAngle = 90f;

    /// <summary>A way into a location: its line toward the location over its last stretch (outer end first), on its walking
    /// surface; and, for an approach staircase, where its own road meets it.</summary>
    public sealed class Way
    {
        public readonly List<Vector2> Line;
        public readonly List<float> Heights;
        /// <summary>The approach staircase it is, if it is one: joined at its foot (<see cref="RoadStairRuns.RoadEndOf"/>).</summary>
        public readonly StairRun? Approach;
        /// <summary>The road's last <see cref="RoadNetworkGenerator.PlacedLocationReach"/> along it to a staircase's foot at the location: part of
        /// that staircase's way in (<see cref="OnAWayIn"/>), never a way of its own (<see cref="There"/> and <see cref="Twins"/> leave it out).</summary>
        public readonly bool Foot;
        internal Way(List<Vector2> line, List<float> heights, StairRun? approach, bool foot = false) { Line = line; Heights = heights; Approach = approach; Foot = foot; }
        public Vector2 Outer => Line[0];
        public Vector2 Inner => Line[Line.Count - 1];
        /// <summary>How it steps onto the location: its heading over its last <see cref="RoadStairRuns.MeetReach"/> along it to
        /// its inner end (a staircase's last flight onto its top). Two staircases up one face to one landing climb onto it
        /// side by side however their feet lie: at MountainCave02 (5696,3584) one set off north from its road and turned west,
        /// the other set off west, their lines 31 degrees apart foot to top and their last flights side by side, 2.5 m apart.</summary>
        public Vector2 Arrival
        {
            get
            {
                float along = 0f;
                for (int i = Line.Count - 2; i >= 0; i--)
                {
                    float d = Vector2.Distance(Line[i], Line[i + 1]);
                    if (along + d >= RoadStairRuns.MeetReach)
                        return Inner - Vector2.Lerp(Line[i + 1], Line[i], (RoadStairRuns.MeetReach - along) / d);
                    along += d;
                }
                return Inner - Outer;
            }
        }
        /// <summary>Its grade read from the location's landing outward over the one reach
        /// (<see cref="RoadNetworkGenerator.PlacedLocationReach"/>): its net
        /// rise inner to outer over the reach, or over its length along <see cref="Line"/> where it is longer (a staircase read
        /// whole). A way shorter than the reach (a staircase, a short road) is read over the reach all the same, so two ways up one
        /// face compare by how much they climb, not by how steeply their own pieces do. Positive where it climbs going away from
        /// the landing, negative where it drops.</summary>
        public float Grade
        {
            get
            {
                float along = 0f;
                for (int i = 1; i < Line.Count; i++) along += Vector2.Distance(Line[i - 1], Line[i]);
                return (Heights[0] - Heights[Heights.Count - 1]) / Mathf.Max(along, RoadNetworkGenerator.PlacedLocationReach);
            }
        }
        /// <summary>Which way it goes from the landing: 1 up (<see cref="Grade"/> over <see cref="RoadSwitchbacks.LandingGrade"/>),
        /// -1 down (under minus it), 0 level (within it: the grade a switchback landing counts as level within, reused).</summary>
        public int Direction => Grade > RoadSwitchbacks.LandingGrade ? 1 : Grade < -RoadSwitchbacks.LandingGrade ? -1 : 0;
    }

    private static readonly List<(Vector2 location, Way way, int island)> s_roads = new();
    /// <summary>The roads' last stretches to a staircase's foot at a location (<see cref="Way.Foot"/>), recorded as laid.</summary>
    private static readonly List<(Vector2 location, Way way, int island)> s_feet = new();

    /// <summary>Whether the rule is read at all: off where the corridor snap is off (plain roads, tests).</summary>
    internal static bool On(RoadRules rules) => rules.CorridorOn;

    /// <summary>
    /// A way into <paramref name="location"/> along <paramref name="points"/> at <paramref name="heights"/>, in either order:
    /// its last <see cref="RoadNetworkGenerator.PlacedLocationReach"/> along it to its end nearer the location, outer end first; the whole of it
    /// where it is <paramref name="whole"/> (a staircase). Null where it has no length.
    /// The one owner of ways into a location, and twin ways (docs/OWNERS.md).
    /// </summary>
    public static Way? Of(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, Vector2 location, bool whole = false, StairRun? approach = null,
        bool? locationEndIsLast = null, bool foot = false)
    {
        if (points.Count < 2) return null;
        // Which end is the location end: a staircase says so itself (locationEndIsLast, from its own ends); a plain road has no better
        // signal than the end nearer the location. Never nearness for a staircase: one that turns, or whose top lands farther from
        // the location's centre than its foot, would read its climb backwards (an up as a down).
        bool towardLocation = locationEndIsLast ?? Vector2.Distance(points[points.Count - 1], location) <= Vector2.Distance(points[0], location);
        var line = new List<Vector2>();
        var hs = new List<float>();
        float along = 0f;
        for (int k = 0; k < points.Count; k++)
        {
            int i = towardLocation ? points.Count - 1 - k : k;
            if (k > 0)
            {
                along += Vector2.Distance(line[line.Count - 1], points[i]);
                if (!whole && along > RoadNetworkGenerator.PlacedLocationReach) break;
            }
            line.Add(points[i]);
            hs.Add(heights[i]);
        }
        line.Reverse();
        hs.Reverse();
        return line.Count < 2 || Vector2.Distance(line[0], line[line.Count - 1]) < 1e-3f ? null : new Way(line, hs, approach, foot);
    }

    /// <summary>A staircase's walked pieces (steps and floors) as a way into <paramref name="location"/>, whole. Its location end is
    /// the plan's own: where the layout ends (<see cref="StairPlan.End"/>) unless it was laid out from the location
    /// (<see cref="StairPlan.Reversed"/>, as RoadStairRuns.Span reads it).</summary>
    public static Way? Of(StairPlan plan, Vector2 location)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        foreach (StairPiece p in plan.Pieces)
            if (p.Kind == StairPieceKind.Stair || p.Kind == StairPieceKind.Landing)
            {
                points.Add(new Vector2(p.Position.x, p.Position.z));
                heights.Add(StairLayout.CentreSurface(p));
            }
        if (points.Count < 2) return null;
        var end = new Vector2(plan.End.x, plan.End.z);
        bool layoutEndIsLast = Vector2.Distance(points[points.Count - 1], end) <= Vector2.Distance(points[0], end);
        return Of(points, heights, location, whole: true, locationEndIsLast: layoutEndIsLast != plan.Reversed);
    }

    /// <summary>A laid approach staircase as a way into <paramref name="location"/>, whole. Its location end is the run's own
    /// <see cref="StairRun.To"/> end, not the end nearer the location's centre.</summary>
    public static Way? Of(StairRun run, Vector2 location)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        foreach (StructurePiece p in run.Pieces)
            if (p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor)
            {
                points.Add(new Vector2(p.Position.x, p.Position.z));
                heights.Add(RoadStairRuns.Surface(p));
            }
        if (points.Count < 2) return null;
        bool toIsLast = Vector2.Distance(points[points.Count - 1], run.To) <= Vector2.Distance(points[0], run.To);
        return Of(points, heights, location, whole: true, approach: run, locationEndIsLast: toIsLast);
    }

    /// <summary>Whether <paramref name="mine"/> arrives the same way as <paramref name="theirs"/>: heading within
    /// <see cref="SameSideAngle"/> of it toward the location, over its last stretch (outer end to inner) or
    /// as it steps onto the location (<see cref="Way.Arrival"/>), and going the same way from the landing: both up or both down (<see cref="Way.Direction"/>), however different their grades, or
    /// else (one up and one down, or a level way, which counts as opposite to either) its grade from the landing
    /// (<see cref="Way.Grade"/>) within <see cref="RoadSwitchbacks.LandingGrade"/> of theirs; not where one
    /// carries on from the other (the foot of one at the other's top, within <see cref="RoadStairRuns.MeetReach"/>). Judged by
    /// the ways themselves, never by where their roads go on from their outer ends. The one owner of ways into a location, and twin ways (docs/OWNERS.md).</summary>
    public static bool SameWay(Way mine, Way theirs)
    {
        bool bothUpOrBothDown = mine.Direction != 0 && mine.Direction == theirs.Direction;
        bool gradesApart = FloatBits.Abs(mine.Grade - theirs.Grade) > RoadSwitchbacks.LandingGrade;
        if (!bothUpOrBothDown && gradesApart) return false;
        static bool Heads(Vector2 a, Vector2 b) =>
            a.sqrMagnitude >= 1e-4f && b.sqrMagnitude >= 1e-4f
            && Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector2.Dot(a.normalized, b.normalized)))) * 180.0 / Math.PI < SameSideAngle - 1e-3f;
        if (!Heads(mine.Inner - mine.Outer, theirs.Inner - theirs.Outer) && !Heads(mine.Arrival, theirs.Arrival)) return false;
        bool Meet(Vector2 p, float hp, Vector2 q, float hq) =>
            Vector2.Distance(p, q) <= RoadStairRuns.MeetReach && FloatBits.Abs(hp - hq) <= StairLayout.PieceRise;
        bool same = !Meet(mine.Outer, mine.Heights[0], theirs.Inner, theirs.Heights[theirs.Heights.Count - 1])
            && !Meet(mine.Inner, mine.Heights[mine.Heights.Count - 1], theirs.Outer, theirs.Heights[0]);
        // Twins only because both go up or both go down from the landing, their grades more than a landing grade apart: the
        // verdicts the direction part decides, logged so each can be found on the map.
        if (same && gradesApart)
            ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogDebug(FormattableString.Invariant(
                $"[WAYSIN] twins by direction ({(mine.Direction > 0 ? "both up" : "both down")} from the landing): mine ({mine.Outer.x:F1}, {mine.Outer.y:F1}) -> ({mine.Inner.x:F1}, {mine.Inner.y:F1}) {mine.Grade:P1}{(mine.Approach != null ? " staircase" : "")}; theirs ({theirs.Outer.x:F1}, {theirs.Outer.y:F1}) -> ({theirs.Inner.x:F1}, {theirs.Inner.y:F1}) {theirs.Grade:P1}{(theirs.Approach != null ? " staircase" : "")}"));
        return same;
    }

    /// <summary>The ways into <paramref name="location"/> there already: its approach staircases (<see cref="RoadStairRuns.LocationOf"/>)
    /// and the roads that arrive at it as road (<see cref="Record"/>), as this island sees them (CrossIslandReads).</summary>
    public static List<Way> There(Vector2 location)
    {
        var ways = new List<Way>();
        Vector2 into = RoadStairRuns.IntoTheLocation(location);
        float reach = RoadNetworkGenerator.PlacedLocationReach;
        foreach (StairRun run in StairStructures.ApproachesNear(location - new Vector2(reach, reach), location + new Vector2(reach, reach), 0f))
            if (RoadStairRuns.LocationOf(run) is Vector2 p && (p - into).sqrMagnitude < 1f && Of(run, location) is Way w) ways.Add(w);
        int me = CrossIslandReads.Me;
        lock (s_roads)
            foreach (var (at, way, island) in s_roads)
                if ((RoadStairRuns.IntoTheLocation(at) - into).sqrMagnitude < 1f && CrossIslandReads.Sees(me, island)) ways.Add(way);
        return ways;
    }

    /// <summary>The way into <paramref name="location"/> there already that <paramref name="mine"/> would build twice
    /// (<see cref="SameWay"/>), and where its road takes the second instead (<paramref name="joinAt"/>): an approach's foot,
    /// where its own road meets it, or the point of a road's arrival nearest where the second sets off toward the location.
    /// Null where none (and always where the rule is off).</summary>
    public static Way? Joining(Vector2 location, Way? mine, out Vector2 joinAt, RoadRules rules)
    {
        joinAt = default;
        if (!On(rules) || mine == null) return null;
        foreach (Way theirs in There(location))
        {
            if (!SameWay(mine, theirs)) continue;
            if (theirs.Approach is StairRun run) joinAt = RoadStairRuns.RoadEndOf(run, location);
            else
            {
                float best = float.MaxValue;
                foreach (Vector2 q in theirs.Line)
                    if (Vector2.Distance(q, mine.Outer) is float d && d < best) { best = d; joinAt = q; }
            }
            return theirs;
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="p"/>, where a road joins the network, meets a way into <paramref name="location"/> there already:
    /// the serving road's last <see cref="RoadNetworkGenerator.PlacedLocationReach"/> along it by the location (<see cref="Record"/>), or its
    /// road's last <see cref="RoadNetworkGenerator.PlacedLocationReach"/> along it to a staircase's foot (<see cref="Way.Foot"/>); one
    /// definition, measured along the road. Meeting is the junction's own test (RoadNetworkGenerator.DropStubs' MergeWithin: a
    /// road point within <see cref="RoadBeside.OnRoad"/>, <see cref="RoadSpatialGrid.TryGetRoadWithin"/>), held to that stretch's
    /// points. A road that joins the serving road there straight away is a duplicate, dropped. The one owner of ways into a location (docs/OWNERS.md).
    /// </summary>
    public static bool OnAWayIn(Vector2 location, Vector2 p, RoadRules rules)
    {
        if (!On(rules)) return false;
        Vector2 into = RoadStairRuns.IntoTheLocation(location);
        int me = CrossIslandReads.Me;
        var wayIn = new HashSet<Vector2>();
        foreach (var list in new[] { s_roads, s_feet })
            lock (list)
                foreach (var (at, way, island) in list)
                    if ((RoadStairRuns.IntoTheLocation(at) - into).sqrMagnitude < 1f && CrossIslandReads.Sees(me, island)) wayIn.UnionWith(way.Line);
        return wayIn.Count > 0 && RoadSpatialGrid.TryGetRoadWithin(p, RoadBeside.OnRoad, out _, wayIn.Contains);
    }

    /// <summary>A road arriving at <paramref name="location"/> as road (no staircase at that end), or its last stretch to a
    /// staircase's foot there (<see cref="Way.Foot"/>), recorded as it is laid.</summary>
    public static void Record(Vector2 location, Way way)
    {
        var list = way.Foot ? s_feet : s_roads;
        lock (list) list.Add((location, way, CrossIslandReads.Tag));
    }

    /// <summary>
    /// The whole network's twins: every location with two ways in that arrive the same way (<see cref="SameWay"/>, the rule's own
    /// test), each pair once, with a line naming the location and both ways by their ends. Read over the network as it stands
    /// (its approach staircases, <see cref="RoadStairRuns.LocationOf"/>, and the roads recorded arriving as road), whether or
    /// not the rule was on: the invariant beside the staircase-end audit (StairEnds), which a gate holds at none.
    /// The one owner of ways into a location, and twin ways (docs/OWNERS.md).
    /// </summary>
    public static List<(Vector2 location, Way first, Way second, string line)> Twins()
    {
        var byLocation = new List<(Vector2 into, List<Way> ways)>();
        List<Way> At(Vector2 into)
        {
            foreach (var (at, ways) in byLocation) if ((at - into).sqrMagnitude < 1f) return ways;
            var added = new List<Way>();
            byLocation.Add((into, added));
            return added;
        }
        foreach (StairRun run in StairStructures.Runs)
            if (RoadStairRuns.LocationOf(run) is Vector2 into && Of(run, into) is Way w) At(into).Add(w);
        var view = CrossIslandReads.Capture();
        lock (s_roads)
            foreach (var (location, way, island) in s_roads)
                if (view.Sees(island)) At(RoadStairRuns.IntoTheLocation(location)).Add(way);
        var twins = new List<(Vector2, Way, Way, string)>();
        foreach (var (into, ways) in byLocation)
            for (int i = 0; i < ways.Count; i++)
                for (int j = i + 1; j < ways.Count; j++)
                    if (SameWay(ways[j], ways[i]))
                        twins.Add((into, ways[i], ways[j], FormattableString.Invariant(
                            $"[STAIRS] twin ways in at ({into.x:F1}, {into.y:F1}): {Name(ways[i])} and {Name(ways[j])} arrive the same way")));
        return twins;
    }

    private static string Name(Way way) => FormattableString.Invariant(
        $"{(way.Approach != null ? "staircase" : "road")} ({way.Outer.x:F1}, {way.Outer.y:F1}) -> ({way.Inner.x:F1}, {way.Inner.y:F1})");

    /// <summary>No roads arriving anywhere: a new network.</summary>
    public static void Reset()
    {
        lock (s_roads) s_roads.Clear();
        lock (s_feet) s_feet.Clear();
    }

    /// <summary>No roads arriving at the locations on <paramref name="on"/> (RoadNetworkGenerator.LeaveOutFailedIslands).</summary>
    internal static void ForgetOn(Func<Vector2, bool> on)
    {
        lock (s_roads) s_roads.RemoveAll(r => on(r.location));
        lock (s_feet) s_feet.RemoveAll(r => on(r.location));
    }

    /// <summary>Whether a way into any location, as this island sees it (CrossIslandReads), has its inner end within
    /// <paramref name="within"/> of <paramref name="end"/>: a road's end there is a location's way in, not a join between roads
    /// (RoadSpatialGrid.BendJoin). The ending-at reading of <see cref="ForgetEndingAt"/>.</summary>
    internal static bool EndsNear(Vector2 end, float within)
    {
        int me = CrossIslandReads.Me;
        foreach (var list in new[] { s_roads, s_feet })
            lock (list)
                foreach (var (_, way, island) in list)
                    if (CrossIslandReads.Sees(me, island) && (way.Inner - end).sqrMagnitude <= within * within) return true;
        return false;
    }

    /// <summary>The ways in at <paramref name="location"/> whose inner end stands within <paramref name="within"/> of
    /// <paramref name="end"/> are gone: that road's end was trimmed back to a junction (RoadNetworkGenerator.TrimSecondWaysIn).</summary>
    internal static void ForgetEndingAt(Vector2 location, Vector2 end, float within)
    {
        bool Gone((Vector2 location, Way way, int island) r) =>
            (r.location - location).sqrMagnitude < 1f && (r.way.Inner - end).sqrMagnitude <= within * within;
        lock (s_roads) s_roads.RemoveAll(r => Gone(r));
        lock (s_feet) s_feet.RemoveAll(r => Gone(r));
    }

    /// <summary>These very ways in are gone: the road that recorded them was refused as it was built, or torn up
    /// (RoadNetworkGenerator.ManualUndo).</summary>
    internal static void Forget(IReadOnlyCollection<Way> ways)
    {
        if (ways.Count == 0) return;
        foreach (var store in new[] { s_roads, s_feet })
            lock (store) store.RemoveAll(r => System.Linq.Enumerable.Contains(ways, r.way));
    }

    /// <summary>The ways in recorded by the islands <paramref name="byTag"/> takes that are hidden while they build go with them
    /// (RoadNetworkGenerator.ForgetNetworkOn); nothing outside a staged run.</summary>
    internal static void ForgetStaged(Func<int, bool> byTag)
    {
        bool Goes(int island) => CrossIslandReads.IsHidden(island) && byTag(island);
        lock (s_roads) s_roads.RemoveAll(r => Goes(r.island));
        lock (s_feet) s_feet.RemoveAll(r => Goes(r.island));
    }

    /// <summary>Hidden island <paramref name="tag"/>'s ways in and feet in the order recorded, each with its location, for its
    /// checkpoint (IslandImage).</summary>
    internal static void WriteIsland(System.IO.BinaryWriter w, int tag)
    {
        foreach (var store in new[] { s_roads, s_feet })
        {
            List<(Vector2 location, Way way)> mine;
            lock (store) mine = store.FindAll(r => r.island == tag).ConvertAll(r => (r.location, r.way));
            CheckpointCodec.WriteRecords(w, mine);
        }
    }

    /// <summary>Hidden island <paramref name="tag"/>'s ways in and feet read back (<see cref="WriteIsland"/>) where it has none.</summary>
    internal static void ReadIsland(System.IO.BinaryReader r, int tag)
    {
        foreach (var store in new[] { s_roads, s_feet })
        {
            var mine = CheckpointCodec.ReadRecords<(Vector2 location, Way way)>(r);
            lock (store)
            {
                if (store.Exists(s => s.island == tag)) throw new InvalidOperationException($"island {tag} already has ways in");
                foreach (var (location, way) in mine) store.Add((location, way, tag));
            }
        }
    }
}
