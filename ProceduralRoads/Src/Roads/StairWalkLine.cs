using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The line a walker takes over a planned staircase, from the end his road comes to: up or down the middle of each flight and the short
/// way over a landing. Its corner points: each flight's two ends and each turn. Pure, read of the plan's own rows
/// (<see cref="StairLanes.Rows"/>).
/// </summary>
internal static class StairWalkLine
{
    /// <summary>Two points nearer than this are one, metres.</summary>
    private const float Apart = 1.2f;
    /// <summary>Two flights meet on one level: how much a metre between their ends' heights weighs against one across.</summary>
    private const float LevelWeight = 10f;

    /// <summary>Stairs one after the other in one line, from its low end to its high end.</summary>
    private readonly struct Flight
    {
        internal readonly Vector3 Low, High;
        internal Flight(Vector3 low, Vector3 high) => (Low, High) = (low, high);
    }

    /// <summary>The corner points of the line <paramref name="stair"/> is walked along; its two ends where its pieces are not laid out.</summary>
    internal static List<Vector3> Of(RoadStairSpan stair)
    {
        Vector3 from = new(stair.FromPoint.x, stair.FromHeight, stair.FromPoint.y), to = new(stair.ToPoint.x, stair.ToHeight, stair.ToPoint.y);
        List<Vector3> line = stair.Plan == null ? new List<Vector3>() : Of(stair.Plan, from, to);
        return line.Count < 2 ? new List<Vector3> { from, to } : line;
    }

    /// <summary>The line's corner points from <paramref name="from"/> to <paramref name="to"/>, on the walking surface; none where the plan has no stairs.</summary>
    internal static List<Vector3> Of(StairPlan plan, Vector3 from, Vector3 to)
    {
        var line = new List<Vector3>();
        float width = RoadStairRuns.WidthOf(plan);
        List<StairSupport.Walk> walks = StairLayout.LaneRows(plan.Pieces.FindAll(p => p.Walked), width).walks;
        List<Flight> flights = Flights(walks, width);
        if (flights.Count == 0) return line;

        void Add(Vector3 p) { if (line.Count == 0 || Vector3.Distance(line[line.Count - 1], p) >= Apart) line.Add(p); }
        Vector3 at = from;
        Vector2 along = default;
        bool begun = false;
        while (flights.Count > 0)
        {
            int next = 0;
            bool up = true;
            float least = float.PositiveInfinity;
            for (int f = 0; f < flights.Count; f++)
                foreach (bool climbs in new[] { true, false })
                {
                    Vector3 end = climbs ? flights[f].Low : flights[f].High;
                    float way = (Flat(end) - Flat(at)).magnitude + LevelWeight * Mathf.Abs(end.y - at.y);
                    if (way < least) (least, next, up) = (way, f, climbs);
                }
            Flight flight = flights[next];
            flights.RemoveAt(next);
            Vector3 foot = up ? flight.Low : flight.High, top = up ? flight.High : flight.Low;
            Vector2 on = (Flat(top) - Flat(foot)).normalized;
            if (!begun) { Add(from); foreach (Vector3 corner in Ahead(from, foot, on)) Add(corner); }
            else foreach (Vector3 corner in OverALanding(at, along, foot, on, walks, width)) Add(corner);
            Add(foot);
            Add(top);
            (at, along, begun) = (top, on, true);
        }
        foreach (Vector3 corner in Ahead(to, at, along * -1f)) Add(corner);
        if (Vector3.Distance(line[line.Count - 1], to) >= Apart) line.Add(to);
        return line;
    }

    /// <summary>The corner points of <paramref name="line"/> a rope from one to the next keeps to the line by, <see cref="Slack"/> off it at
    /// most: both ends, each flight's ends and each turn, but of small turns close together only every few.</summary>
    internal static HashSet<int> Kept(List<Vector3> line)
    {
        var kept = new HashSet<int> { 0, line.Count - 1 };
        void Between(int a, int b)
        {
            Vector3 way = line[b] - line[a];
            float most = Slack, length = Vector3.Distance(line[a], line[b]);
            int at = -1;
            for (int i = a + 1; i < b; i++)
            {
                Vector3 off = line[i] - line[a];
                float t = length > 0.01f ? Mathf.Clamp01((off.x * way.x + off.y * way.y + off.z * way.z) / (length * length)) : 0f;
                float aside = Vector3.Distance(line[i], line[a] + way * t);
                if (aside > most) (most, at) = (aside, i);
            }
            if (at < 0) return;
            kept.Add(at);
            Between(a, at);
            Between(at, b);
        }
        Between(0, line.Count - 1);
        return kept;
    }

    private const float Slack = 0.65f;

    private static Vector2 Flat(Vector3 v) => new(v.x, v.z);
    private static Vector3 At(Vector2 p, float height) => new(p.x, height, p.y);

    /// <summary>The flights of a staircase <paramref name="width"/> wide. A row that has not all its lanes is one of its flight, whose
    /// middle is its widest rows'; of two flights abreast each has its own lanes.</summary>
    private static List<Flight> Flights(List<StairSupport.Walk> walks, float width)
    {
        // Each row of stairs, its lanes as one; a stair in no row by itself.
        var steps = new List<StairSupport.Walk>();
        var laned = new HashSet<int>();
        int lanes = StairLayout.Lanes(width);
        foreach (List<int> row in StairLanes.Rows(walks, width, i => walks[i].Stair))
        {
            laned.UnionWith(row);
            for (int lane = 0; lane < row.Count; lane += lanes)
                steps.Add(StairLanes.Joined(walks, row.GetRange(lane, Mathf.Min(lanes, row.Count - lane))));
        }
        for (int i = 0; i < walks.Count; i++) if (walks[i].Stair && !laned.Contains(i)) steps.Add(walks[i]);
        static Vector3 End(StairSupport.Walk w, float along) => At(w.At(along, 0f), w.Walking(along));

        var flights = new List<Flight>();
        while (steps.Count > 0)
        {
            StairSupport.Walk walk = steps[0];
            steps.RemoveAt(0);
            Vector3 low = End(walk, 0f), high = End(walk, walk.Depth);
            StairSupport.Walk widest = walk;
            float Beside(Vector3 end) => Vector2.Dot(Flat(end) - widest.Back, widest.Right);
            Vector3 Middle(Vector3 end) => end - At(widest.Right, 0f) * Beside(end);
            // A row goes on from the flight's end where the one lies within the other's width.
            bool GoesOn(Vector3 end, Vector3 step, float across) => Vector3.Distance(Middle(end), Middle(step)) < 0.1f
                && Mathf.Abs(Beside(step)) < Mathf.Abs(widest.Across - across) / 2f + 0.1f;
            bool grown = true;
            while (grown)
            {
                grown = false;
                for (int k = 0; k < steps.Count; k++)
                {
                    StairSupport.Walk step = steps[k];
                    if (FloatBits.Abs(StairRailing.Delta(walk.Heading, step.Heading)) > 1f) continue;
                    Vector3 foot = End(step, 0f), top = End(step, step.Depth);
                    if (GoesOn(high, foot, step.Across)) high = top;
                    else if (GoesOn(low, top, step.Across)) low = foot;
                    else continue;
                    if (step.Across > widest.Across) widest = step;
                    steps.RemoveAt(k);
                    grown = true;
                    break;
                }
            }
            flights.Add(new Flight(Middle(low), Middle(high)));
        }
        return flights;
    }

    /// <summary>The corner of the way from <paramref name="end"/>, the staircase's, onto the flight that starts at <paramref name="foot"/> along <paramref name="on"/>:
    /// where it comes in front of the flight; none for a way straight on.</summary>
    private static IEnumerable<Vector3> Ahead(Vector3 end, Vector3 foot, Vector2 on)
    {
        float before = Vector2.Dot(Flat(foot) - Flat(end), on);
        Vector2 corner = Flat(foot) - on * Mathf.Max(0f, before);
        if ((corner - Flat(end)).magnitude >= Apart) yield return At(corner, foot.y);
    }

    /// <summary>The corners of the way over the landing from a flight's end at <paramref name="at"/>, walked along <paramref name="along"/>, to the next one's at
    /// <paramref name="foot"/>, walked along <paramref name="on"/>: none straight on, one where the two lines cross near both; else a step out onto the landing, the
    /// short way over its floors, and in front of the next flight. The way never crosses itself and stays on the floors.</summary>
    private static List<Vector3> OverALanding(Vector3 at, Vector2 along, Vector3 foot, Vector2 on, List<StairSupport.Walk> walks, float width)
    {
        Vector2 start = Flat(at), next = Flat(foot), off = next - start;
        List<Vector3> Level(params Vector2[] corners) => corners.Select(c => At(c, at.y)).ToList();
        if (off.magnitude < Apart) return Level();
        float cross = along.x * on.y - along.y * on.x, dot = Vector2.Dot(along, on);
        float aside = (off - along * Vector2.Dot(off, along)).magnitude;
        if (dot > 0.98f && aside < 0.5f) return Level();

        List<StairSupport.Walk> floors = walks.Where(w => !w.Stair && Mathf.Abs(w.Walking(0f) - at.y) <= 0.5f).ToList();
        if (Mathf.Abs(cross) > 0.2f)
        {
            float s = (off.x * on.y - off.y * on.x) / cross;
            Vector2 corner = start + along * s;
            float left = Vector2.Dot(next - corner, on), most = width / 2f + 0.5f;
            if (s >= -0.1f && s <= most && left >= -0.1f && left <= most && Over(floors, start, corner) && Over(floors, corner, next)) return Level(corner);
        }
        for (float step = width / 2f; step >= 0f; step -= 0.5f)
        {
            Vector2 a = start + along * step, b = next - on * step;
            if (Crosses(start, a, b, next) || !Over(floors, start, a) || !Over(floors, b, next)) continue;
            if (ShortWay(floors, a, b) is List<Vector2> way) return Level(way.ToArray());
        }
        return Level();
    }

    /// <summary>The shortest way from <paramref name="a"/> to <paramref name="b"/> over the floors, straight where it can be, else by their middles; null where none is.</summary>
    private static List<Vector2>? ShortWay(List<StairSupport.Walk> floors, Vector2 a, Vector2 b)
    {
        var points = new List<Vector2> { a, b };
        points.AddRange(floors.Select(f => f.At(f.Depth / 2f, 0f)));
        var far = points.ConvertAll(_ => float.PositiveInfinity);
        var by = new int[points.Count];
        var open = new HashSet<int>(Enumerable.Range(0, points.Count));
        far[0] = 0f;
        while (open.Count > 0)
        {
            int p = open.OrderBy(i => far[i]).ThenBy(i => i).First();
            if (float.IsPositiveInfinity(far[p])) return null;
            if (p == 1) break;
            open.Remove(p);
            foreach (int q in open)
            {
                float reach = far[p] + (points[q] - points[p]).magnitude;
                if (reach < far[q] && Over(floors, points[p], points[q])) (far[q], by[q]) = (reach, p);
            }
        }
        var way = new List<Vector2> { b };
        for (int p = 1; p != 0;) way.Insert(0, points[p = by[p]]);
        return way;
    }

    /// <summary>Whether the straight way between two points stays on <paramref name="floors"/>, their edges a little over.</summary>
    private static bool Over(List<StairSupport.Walk> floors, Vector2 from, Vector2 to)
    {
        int steps = Mathf.CeilToInt((to - from).magnitude / 0.25f);
        for (int i = 0; i <= steps; i++)
        {
            Vector2 p = steps == 0 ? from : from + (to - from) * (i / (float)steps);
            if (!floors.Exists(w =>
                {
                    Vector2 d = p - w.Back;
                    float deep = Vector2.Dot(d, w.Dir), across = Vector2.Dot(d, w.Right);
                    return deep >= -0.3f && deep <= w.Depth + 0.3f && Mathf.Abs(across) <= w.Across / 2f + 0.3f;
                })) return false;
        }
        return true;
    }

    private static bool Crosses(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        static float Side(Vector2 p, Vector2 q, Vector2 r) => (q.x - p.x) * (r.y - p.y) - (q.y - p.y) * (r.x - p.x);
        return Side(a, b, c) * Side(a, b, d) < 0f && Side(c, d, a) * Side(c, d, b) < 0f;
    }
}
