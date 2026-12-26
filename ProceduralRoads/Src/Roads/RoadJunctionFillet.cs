using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// One owner of how a road's end meets the road it joins. Two ribbons meeting at an angle leave a point of grass between
/// them on the inside of the turn, and a road ending short of the other road's line leaves a notch. A road's end on a
/// road already laid is carried onto that road's centreline, and each inside corner the two roads make is filled with
/// road up to a curve of <see cref="RoadSwitchbacks.JunctionRadius"/> (the least bend): levelled and painted points on arcs tangent to both centrelines, so the
/// paint's inner edge runs round a curve instead of to a point. Nothing is laid past the other road's centreline (no
/// spur on the outside). A corner is left as it is where its fill would reach water, a location, a structure, a staircase's
/// flight or ground more than <see cref="MostEarth"/> off the road anywhere across its width (or past the earthwork cap), and
/// a road's end at a structure (a bridge's or a staircase's) is never a junction here: those ends are held where they are.
/// Nor where a fill's point would meet a road beside it, or the fill itself, more than the grade cap over their gap or a step
/// apart (RoadNetworkGenerator.PiecesMeet, the walk rule's one verdict on a seam).
/// Where the met road is later trimmed back to the junction (a second way in), the two roads meet end to end: the junction is then
/// laid as one road's bend on its inside corner's arc (RoadSpatialGrid.BendJoin, <see cref="LayBend"/>).
/// </summary>
public static class RoadJunctionFillet
{

    /// <summary>How far along each road (in road widths) a corner's fill may run from the junction: an acute Y's fill is
    /// held to this, with a smaller radius, rather than paving a long wedge between the two roads.</summary>
    internal const float MostReach = 3f;

    /// <summary>Corners opener than this (degrees) are already round enough; narrower than <see cref="LeastAngle"/>, the
    /// two roads run together (a merge, not a junction).</summary>
    internal const float MostAngle = 150f;
    internal const float LeastAngle = 10f;

    /// <summary>The most ground (metres) a corner's fill may raise or lower anywhere across its width: the fill is the
    /// junction's paint, not earthwork of its own. Read off the earthwork cap's own measurement (<see cref="Clear"/>).</summary>
    internal const float MostEarth = 2f;

    /// <summary>How far a road's end may stop short of the other road's centreline and still be carried onto it.</summary>
    private static float Reach(float width) => width;

    /// <summary>
    /// The fill for each end of <paramref name="own"/> that meets a road already laid: the stretch carrying the end onto
    /// that road's centreline and each inside corner's arcs, as pieces of their own (no length of road: they belong to the
    /// junction). Read against the network as it stands before <paramref name="own"/> is stored, with the road's own
    /// <paramref name="crossings"/> and new <paramref name="stairs"/> as structures: an end at one of them is held there, and
    /// no fill runs on or under a staircase's flight, the network's or the road's own.
    /// </summary>
    public static List<RoadSpatialGrid.PlannedPath> For(IReadOnlyList<RoadSpatialGrid.PlannedPath> own, WorldGenerator? world,
        RoadRules rules, IReadOnlyList<RoadCrossing>? crossings = null, IReadOnlyList<RoadStairSpan>? stairs = null) =>
        For(own, world, crossings, stairs, null, null, rules);

    /// <summary><see cref="For(IReadOnlyList{RoadSpatialGrid.PlannedPath}, WorldGenerator?, RoadRules, IReadOnlyList{RoadCrossing}?, IReadOnlyList{RoadStairSpan}?)"/>
    /// read against the network as it will stand once the road's <paramref name="proposed"/> changes are made (the roads it
    /// raises, a staircase it lands on cut back): what its checks read and its commit stores (RoadNetworkGenerator.Written),
    /// with each fill's stretch along the road's line in <paramref name="along"/> (RoadRidges.AtEnd): the road's end and the
    /// fill's points carrying it onto the met road's centreline, as laid (none where that stretch is not laid; a corner's arcs
    /// lie beside the line, not on it). What the ridge judge reads of the fill as part of the road (RoadNetworkGenerator.Ridges,
    /// one embankment with the road), from the one computation the writer stores.</summary>
    internal static List<RoadSpatialGrid.PlannedPath> For(IReadOnlyList<RoadSpatialGrid.PlannedPath> own, WorldGenerator? world,
        IReadOnlyList<RoadCrossing>? crossings, IReadOnlyList<RoadStairSpan>? stairs, RoadNetworkGenerator.Proposed? proposed,
        List<RoadRidges.AtEnd>? along, RoadRules rules)
    {
        var fills = new List<RoadSpatialGrid.PlannedPath>();
        float radius = RoadSwitchbacks.JunctionRadius(rules);
        if (!(radius > 0f) || !RoadSpatialGrid.IsInitialized || own.Count == 0) return fills;
        var ends = new List<Vector2>();
        foreach (var piece in own)
            if (piece.Points.Count >= 2 && !piece.FollowTerrain) { ends.Add(piece.Points[0]); ends.Add(piece.Points[piece.Points.Count - 1]); }
        if (ends.Count == 0) return fills;
        float widest = 0f;
        foreach (var piece in own) widest = Mathf.Max(widest, piece.Width);
        using RoadRide.Lease lease = RoadRide.RentAround(ends, (MostReach + 1f) * widest + radius, proposed);
        RoadRide.Lines lines = lease.Lines;
        // Structures' ends near the road's ends: the network's crossings and staircases and the road's own crossings.
        float near = (MostReach + 2f) * widest;
        var held = new List<Vector2>();
        void Hold(Vector2 q) { foreach (Vector2 e in ends) if ((q - e).sqrMagnitude < near * near) { held.Add(q); return; } }
        foreach (RoadCrossing c in RoadNetworkGenerator.CrossingsSnapshot()) { Hold(c.FromBank); Hold(c.ToBank); }
        if (crossings != null) foreach (RoadCrossing c in crossings) { Hold(c.FromBank); Hold(c.ToBank); }
        foreach (StairRun run in proposed != null ? proposed.Runs(StairStructures.Runs) : StairStructures.Runs) { Hold(run.From); Hold(run.To); }
        var ownRuns = new List<StairRun>();
        if (stairs != null)
            foreach (RoadStairSpan st in stairs)
            {
                Hold(st.FromPoint); Hold(st.ToPoint);
                ownRuns.Add(StairRun.FromPlan(st.FromPoint, st.ToPoint, RoadStairRuns.WidthOf(st.Plan), st.Plan, st.Kit));
            }
        bool Clear(List<Vector2> points, List<float> heights, float width) =>
            RoadJunctionFillet.Clear(points, heights, width, world, rules) && (points.Count == 0 || !RoadStairRuns.OnAFlight(ownRuns, points, heights, world, rules));
        foreach (var piece in own)
        {
            if (piece.Points.Count < 2 || piece.FollowTerrain) continue;
            if (Fill(piece, false, lines, held, Clear, proposed, along, radius) is RoadSpatialGrid.PlannedPath fillStart) fills.Add(fillStart);
            if (Fill(piece, true, lines, held, Clear, proposed, along, radius) is RoadSpatialGrid.PlannedPath fillEnd) fills.Add(fillEnd);
        }
        return fills;
    }

    /// <summary>The fill where one end of a piece meets the network, or null where it meets none.</summary>
    private static RoadSpatialGrid.PlannedPath? Fill(RoadSpatialGrid.PlannedPath piece, bool last, RoadRide.Lines lines, List<Vector2> held,
        Func<List<Vector2>, List<float>, float, bool> clear, RoadNetworkGenerator.Proposed? proposed, List<RoadRidges.AtEnd>? onLine, float radius)
    {
        var pts = piece.Points;
        int n = pts.Count, endIndex = last ? n - 1 : 0, step = last ? -1 : 1;
        float width = piece.Widths != null && endIndex < piece.Widths.Count ? piece.Widths[endIndex] : piece.Width;
        // An end levelled but not painted is a structure's (the ground under a deck's or a staircase's end).
        if (piece.Unpainted != null && endIndex < piece.Unpainted.Count && piece.Unpainted[endIndex]) return null;
        Vector2 end = pts[endIndex];
        float endHeight = piece.Heights[endIndex];
        // The road's own line back from its end: where it heads into the junction, over its last few metres.
        var back = new List<(Vector2 p, float h, float along)> { (end, endHeight, 0f) };
        for (int i = endIndex + step; i >= 0 && i < n; i += step)
        {
            float run = back[back.Count - 1].along + Vector2.Distance(pts[i], pts[i - step]);
            back.Add((pts[i], piece.Heights[i], run));
            if (run > MostReach * width + radius) break;
        }
        Vector2 behind = end;
        foreach (var b in back) { behind = b.p; if (b.along >= 3f) break; }
        if (Vector2.Distance(behind, end) < 1f) return null;
        Vector2 into = (end - behind).normalized;
        // The road it meets: a road's line at its height, never a structure's, nor at a structure's end (it holds the road
        // where it is).
        foreach (Vector2 h in held) if (Vector2.Distance(h, end) < width * 2f) return null;
        if (lines.Nearest(end, width * 2f, out _, roads: false)) return null;
        if (!lines.Nearest(end, Reach(width), out RoadRide.Hit other, height: endHeight, paintOnly: false, structures: false) || !other.HasHeading)
            return null;
        if (RoadLocationProtection.Contains(end)) return null;
        Vector2 along = other.Dir, across = new(-along.y, along.x);
        float meet = Vector2.Dot(into, across);
        if (FloatBits.Abs(meet) < Mathf.Sin(LeastAngle * Mathf.Deg2Rad)) return null;
        // Onto the other road's centreline along its own heading; an end already past it stays where it is.
        float offset = Vector2.Dot(end - other.At, across), toLine = -offset / meet;
        if (toLine > Reach(width)) return null;
        Vector2 junction = end + into * Mathf.Max(0f, toLine);
        if (toLine < 0f) junction = end;

        var points = new List<Vector2>();
        var heights = new List<float>();
        float spacing = Mathf.Max(0.25f, width / 4f);
        // The met road's surface there, read by the one reader of a met road's height (RoadSpatialGrid.SurfaceReader, on the
        // network as the road's proposed changes leave it): along its line as the terrain writer fits it, not its nearest
        // point's own height, which on a road climbing at the cap differed by its grade over half its point spacing.
        float JunctionHeight(Vector2 q) =>
            RoadSpatialGrid.TryGetRoadHeightWithin(q, RoadRide.Reach, out float met, proposed) ? met : other.Height;
        if (toLine > spacing)
        {
            int count = Mathf.CeilToInt(toLine / spacing);
            for (int k = 1; k <= count; k++)
            {
                Vector2 q = end + into * (toLine * k / count);
                points.Add(q); heights.Add(Mathf.Lerp(endHeight, JunctionHeight(q), (float)k / count));
            }
        }
        // The fill meets the roads it lies between as two pieces of road meet (RoadNetworkGenerator.PiecesMeet, the one verdict
        // on a seam): each of its points and every point within a lane's spacing of it (half the width), of the road it meets,
        // of this road's last metres and of the fill itself, within the grade cap over their gap or within a step. Read off the
        // roads, a fill's height can lie a step off a road beside it (a road climbing at the cap, its height read by distance
        // along it where its last metres double back): such a stretch or corner is not laid.
        float reach = width * 0.5f;
        bool Meets(List<Vector2> ps, List<float> hs, List<Vector2> laid, List<float> laidHeights)
        {
            for (int i = 0; i < ps.Count; i++)
            {
                if (!lines.MeetsEvery(ps[i], hs[i], reach)) return false;
                foreach (var b in back)
                    if (!MeetsAt(ps[i], hs[i], b.p, b.h)) return false;
                for (int k = 0; k < laid.Count; k++)
                    if (!MeetsAt(ps[i], hs[i], laid[k], laidHeights[k])) return false;
                for (int k = i + 1; k < ps.Count; k++)
                    if (!MeetsAt(ps[i], hs[i], ps[k], hs[k])) return false;
            }
            return true;
        }
        bool MeetsAt(Vector2 a, float ha, Vector2 b, float hb)
        {
            float d = Vector2.Distance(a, b);
            return d > reach || RoadNetworkGenerator.PiecesMeet(FloatBits.Abs(ha - hb), d);
        }
        if (!clear(points, heights, width) || !Meets(points, heights, new List<Vector2>(), new List<float>())) { points.Clear(); heights.Clear(); }
        // The stretch carrying the road's end onto the met road's centreline, from the end: part of the road's line (the
        // corners below lie beside it).
        List<Vector2>? carry = null;
        List<float>? carryHeights = null;
        if (onLine != null && points.Count > 0)
        {
            carry = new List<Vector2> { end };
            carry.AddRange(points);
            carryHeights = new List<float> { endHeight };
            carryHeights.AddRange(heights);
        }

        // Each inside corner: the road's line back (out) against the other road's either way (side). Its line over the
        // reach the fill may take along it (MostReach widths back from the junction), not its last few metres: a road
        // bending into the junction over its last metres (its mouth) read a corner far sharper than the two roads make, and
        // the fill's lanes were laid out along a line the road had already curved away from.
        Vector2 far = end;
        foreach (var b in back) { far = b.p; if (b.along >= MostReach * width) break; }
        Vector2 outward = (far - junction).sqrMagnitude > 1f ? (far - junction).normalized : -into;
        float reachBack = back[back.Count - 1].along + Mathf.Max(0f, toLine);
        var rounded = new List<Corner>();
        foreach (float sign in new[] { 1f, -1f })
        {
            Vector2 side = along * sign;
            float corner = FloatBits.Abs(Turn(outward, side)) * Mathf.Rad2Deg;
            if (corner < LeastAngle || corner > MostAngle) continue;
            float half = corner * 0.5f * Mathf.Deg2Rad;
            float centreRadius = radius + width * 0.5f;
            float tangent = centreRadius / (float)Math.Tan(half);
            // As far as both roads run from the junction, and no further than the fill may reach (stopping where the other road ends).
            float otherRuns = 0f;
            for (float d = 1f; d <= MostReach * width + 0.01f; d += 1f)
            {
                if (!lines.Nearest(junction + side * d, width * 0.5f, out RoadRide.Hit hit, side, endHeight, paintOnly: false, structures: false)) break;
                if (Vector2.Dot(hit.At - junction, side) < d - 0.5f) break;
                otherRuns = d;
            }
            // This road too, by the same test: as far as it runs on its end's line back from the junction (its own points
            // within half its width of that line). The corner is laid against that line; a road curving away from it within
            // the fill's reach left the fill's lanes on open ground beside both roads (two to six metres off either).
            float ownRuns = 0f;
            for (float d = 1f; d <= MostReach * width + 0.01f; d += 1f)
            {
                if (!OnOwnLine(back, junction, junction + outward * d, width * 0.5f)) break;
                ownRuns = d;
            }
            tangent = Mathf.Min(tangent, Mathf.Min(MostReach * width, Mathf.Min(Mathf.Min(reachBack, ownRuns), otherRuns)));
            centreRadius = tangent * (float)Math.Tan(half);
            // A corner whose arc would not reach past the roads' own paint has nothing to round.
            if (centreRadius <= width * 0.5f + 0.25f) continue;
            Vector2 bisector = (outward + side).normalized;
            Vector2 centre = junction + bisector * (centreRadius / Mathf.Sin(half));
            var corners = new List<Vector2>();
            var cornerHeights = new List<float>();
            float apex = Vector2.Distance(centre, junction);
            Vector2 first = junction + outward * tangent - centre, second = junction + side * tangent - centre;
            float from = Mathf.Atan2(first.y, first.x), sweep = Turn(first, second);
            // Lanes a half road apart, from the arc out to the junction: the paint's solid core reaches between them. The first
            // lane is the arc itself, tangent to both centrelines: the line the two roads run on where they meet as one bend
            // (RoadSpatialGrid.BendJoin).
            int arc = -1;
            for (float r = centreRadius; r < apex - 0.25f; r += width * 0.5f)
            {
                if (arc < 0 && r > centreRadius) arc = corners.Count;
                int count = Mathf.Max(1, Mathf.CeilToInt(r * FloatBits.Abs(sweep) / spacing));
                for (int k = 0; k <= count; k++)
                {
                    float a = from + sweep * k / count;
                    Vector2 q = centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                    // Between the two centrelines only: nothing past the other road's line, nor past this road's.
                    if (Geometry2D.Cross(side, q - junction) * Geometry2D.Cross(side, outward) < -1e-3f) continue;
                    if (Geometry2D.Cross(outward, q - junction) * Geometry2D.Cross(outward, side) < -1e-3f) continue;
                    float onOther = Vector2.Dot(q - junction, side), onOwn = Vector2.Dot(q - junction, outward);
                    float hOther = JunctionHeight(junction + side * onOther), hOwn = OwnHeight(back, toLine, onOwn, endHeight);
                    float dOther = FloatBits.Abs(Geometry2D.Cross(side, q - junction)), dOwn = FloatBits.Abs(Geometry2D.Cross(outward, q - junction));
                    corners.Add(q);
                    cornerHeights.Add(dOther + dOwn < 1e-3f ? hOther : (hOther * dOwn + hOwn * dOther) / (dOther + dOwn));
                }
            }
            if (corners.Count == 0 || !clear(corners, cornerHeights, width) || !Meets(corners, cornerHeights, points, heights)) continue;
            rounded.Add(new Corner(points.Count, corners.Count, arc < 0 ? corners.Count : arc, junction + side * tangent));
            points.AddRange(corners);
            heights.AddRange(cornerHeights);
        }
        if (points.Count == 0) return null;
        if (carry != null && carryHeights != null)
            onLine!.Add(new RoadRidges.AtEnd(end, new RoadSpatialGrid.PlannedPath(carry, carryHeights,
                carry.ConvertAll(_ => default(RoadPointDebugInfo)), width, Mathf.Max(0f, toLine), false)));
        var debug = new List<RoadPointDebugInfo>(points.Count);
        for (int i = 0; i < points.Count; i++) debug.Add(default);
        return new RoadSpatialGrid.PlannedPath(points, heights, debug, width, 0f, false) { Fillet = new Shape(end, junction, rounded) };
    }

    /// <summary>One inside corner of a junction's fill: its points in the fill's (<see cref="From"/>, <see cref="Count"/>), the
    /// first <see cref="Arc"/> of them its arc (the lane tangent to both centrelines, from the line of the road whose end the fill
    /// serves to the line of the road it meets), and where that arc is rounded onto the line of the road the fill meets
    /// (<see cref="OnOther"/>). Where it meets the line of the road whose end the fill serves is the arc's first point; it is not
    /// read by <see cref="LetGo"/>: that road is trimmed only with its end, and the whole fill with it.</summary>
    internal readonly record struct Corner(int From, int Count, int Arc, Vector2 OnOther);

    /// <summary>What a fill rounds (<see cref="RoadSpatialGrid.PlannedPath.Fillet"/>): the road end it serves, where that end is
    /// carried onto the met road's centreline (<see cref="Junction"/>), and its corners.</summary>
    internal sealed record Shape(Vector2 End, Vector2 Junction, IReadOnlyList<Corner> Corners);

    /// <summary>A fill as committed (<see cref="Commit"/>): what it rounds, its points (with which of them are let go already:
    /// <see cref="Gone"/>), the road it was laid with, its island.</summary>
    internal sealed record Laid(int Island, string? Label, float Width, Vector2 End, Vector2 Junction, Vector2[] Points, bool[] Gone,
        List<Corner> Corners);
    private static readonly List<Laid> s_laid = new();

    /// <summary>Stores a road's junction fills (<see cref="For"/>) with the network, levelled and painted, told to the owners'
    /// record as the road's (<paramref name="label"/>), and kept as committed so a stretch of road trimmed away later takes the
    /// corners rounded onto it with it (<see cref="LetGo"/>). The one commit of a generated road's fills (RoadNetworkGenerator's
    /// commit of a road).</summary>
    internal static void Commit(IReadOnlyList<RoadSpatialGrid.PlannedPath> fills, string? label)
    {
        foreach (RoadSpatialGrid.PlannedPath fill in fills)
        {
            RoadSpatialGrid.CommitLevelled(fill.Points, fill.Heights, fill.Width);
            RoadOwners.Record(label, "junction fill", fill.Points);
            if (fill.Fillet is not Shape shape) continue;
            var laid = new Laid(CrossIslandReads.Tag, label, fill.Width, shape.End, shape.Junction, fill.Points.ToArray(), new bool[fill.Points.Count],
                new List<Corner>(shape.Corners));
            lock (s_laid) s_laid.Add(laid);
        }
    }

    /// <summary>
    /// A stretch of a laid road taken out of the network (<paramref name="gone"/>, its points: RoadNetworkGenerator.TrimSecondWaysIn)
    /// takes the junction fill rounded onto it with it: a fill serving a road end on the stretch goes whole, and a corner whose arc
    /// is rounded onto the stretch (where it meets the met road's line, <see cref="Corner.OnOther"/>, within half the fill's width
    /// of the stretch) goes, as the fill lays no corner past where the road it meets runs. The road the fill serves is the one
    /// trimmed only where its end is on the stretch (the whole fill goes then), so where a corner meets that road's line is never
    /// read: at an oblique junction (132 to 150 degrees) the kept corner meets it within half a width of the stretch
    /// there. The fill's other corners stay. Returns the points let go, each once, for the caller to take out of the
    /// network, and tells the owners' record they are gone. Generation, on the island worker that laid them: only the fills this
    /// worker sees.
    /// </summary>
    internal static List<Vector2> LetGo(IReadOnlyCollection<Vector2> gone)
    {
        var taken = new List<Vector2>();
        if (gone.Count == 0) return taken;
        var stretch = new HashSet<Vector2>(gone);
        bool On(Vector2 q, float within)
        {
            foreach (Vector2 g in gone) if ((g - q).sqrMagnitude <= within * within) return true;
            return false;
        }
        int me = CrossIslandReads.Me;
        var told = new List<(string? label, List<Vector2> points)>();
        lock (s_laid)
            for (int f = s_laid.Count - 1; f >= 0; f--)
            {
                Laid fill = s_laid[f];
                if (!CrossIslandReads.Sees(me, fill.Island)) continue;
                var points = new List<Vector2>();
                void Take(int from, int count)
                {
                    for (int i = from; i < from + count; i++)
                        if (!fill.Gone[i]) { fill.Gone[i] = true; points.Add(fill.Points[i]); }
                }
                if (stretch.Contains(fill.End))
                {
                    Take(0, fill.Points.Length);
                    s_laid.RemoveAt(f);
                }
                else
                    fill.Corners.RemoveAll(c =>
                    {
                        if (!On(c.OnOther, fill.Width * 0.5f)) return false;
                        Take(c.From, c.Count);
                        return true;
                    });
                if (points.Count == 0) continue;
                taken.AddRange(points);
                told.Add((fill.Label, points));
            }
        foreach (var (label, points) in told) RoadOwners.Forget(label, points);
        return taken;
    }

    /// <summary>A fill kept at a junction (<see cref="FillsAt"/>), as a bend through the junction reads it: the fill, the road end
    /// it serves, how many corners it keeps, and its first corner's arc (the lane tangent to both centrelines, from the served
    /// road's line to the met road's; empty where it keeps no corner).</summary>
    internal sealed record AtJunction(Laid Fill, Vector2 End, int Corners, IReadOnlyList<Vector2> Arc);

    /// <summary>The fills this island worker sees whose junction (where the served end is carried onto the met road's centreline)
    /// lies within half the fill's width of <paramref name="junction"/>. Reads only: whether a join is laid as one bend on such a
    /// fill's arc is RoadSpatialGrid.BendJoin's verdict, and <see cref="LayBend"/> lays it.</summary>
    internal static List<AtJunction> FillsAt(Vector2 junction)
    {
        int me = CrossIslandReads.Me;
        var found = new List<AtJunction>();
        lock (s_laid)
            foreach (Laid fill in s_laid)
            {
                if (!CrossIslandReads.Sees(me, fill.Island)) continue;
                float within = fill.Width * 0.5f;
                if ((fill.Junction - junction).sqrMagnitude > within * within) continue;
                Vector2[] arc = fill.Corners.Count > 0
                    ? new List<Vector2>(fill.Points).GetRange(fill.Corners[0].From, fill.Corners[0].Arc).ToArray()
                    : Array.Empty<Vector2>();
                found.Add(new AtJunction(fill, fill.End, fill.Corners.Count, arc));
            }
        return found;
    }

    /// <summary>A join laid as one bend on <paramref name="at"/>'s arc (RoadSpatialGrid.BendJoin, the bend's verdict): of the fill
    /// only its one corner's arc is kept, as the line of the road it now belongs to (<paramref name="road"/>: the owners' record
    /// files it as that road's, not as a junction fill); every other point of the fill (its lanes between the arc and the junction,
    /// the stretch carrying the end onto the met road) is let go, the owners' record told; and the fill is no longer kept as one
    /// (the arc is the road's line, not a corner a later trim could round off). Returns the points let go, for the caller to take
    /// out of the network, or null where the fill is no longer kept as it was read (another worker changed it since).</summary>
    internal static List<Vector2>? LayBend(AtJunction at, string? road)
    {
        Laid fill = at.Fill;
        var taken = new List<Vector2>();
        lock (s_laid)
        {
            int f = s_laid.FindIndex(l => ReferenceEquals(l, fill));
            if (f < 0 || fill.Corners.Count != 1) return null;
            Corner c = fill.Corners[0];
            for (int i = 0; i < fill.Points.Length; i++)
                if (!fill.Gone[i] && (i < c.From || i >= c.From + c.Arc)) { fill.Gone[i] = true; taken.Add(fill.Points[i]); }
            s_laid.RemoveAt(f);
        }
        if (taken.Count > 0) RoadOwners.Forget(fill.Label, taken);
        RoadOwners.Forget(fill.Label, new List<Vector2>(at.Arc));
        RoadOwners.Record(road, "road", at.Arc);
        return taken;
    }

    /// <summary>No fill is kept as committed: a new network (RoadNetworkGenerator.Reset), and a generation published (the islands'
    /// stitches, the one reader, are done).</summary>
    internal static void Reset() { lock (s_laid) s_laid.Clear(); }

    /// <summary>Hidden island <paramref name="tag"/>'s fills as committed (IslandImage.Capture), with the points and corners
    /// let go already, so a restored island's stitch lets go of what it would have.</summary>
    internal static void WriteIsland(System.IO.BinaryWriter w, int tag)
    {
        List<Laid> mine;
        lock (s_laid) mine = s_laid.FindAll(f => f.Island == tag);
        w.Write(mine.Count);
        foreach (Laid fill in mine)
        {
            CheckpointCodec.WriteOptional(w, fill.Label);
            w.Write(fill.Width);
            CheckpointCodec.WriteVector2(w, fill.End);
            CheckpointCodec.WriteVector2(w, fill.Junction);
            w.Write(fill.Points.Length);
            for (int i = 0; i < fill.Points.Length; i++) { CheckpointCodec.WriteVector2(w, fill.Points[i]); w.Write(fill.Gone[i]); }
            w.Write(fill.Corners.Count);
            foreach (Corner c in fill.Corners) { w.Write(c.From); w.Write(c.Count); w.Write(c.Arc); CheckpointCodec.WriteVector2(w, c.OnOther); }
        }
    }

    /// <summary>Hidden island <paramref name="tag"/>'s fills read back (<see cref="WriteIsland"/>) where it has none.</summary>
    internal static void ReadIsland(System.IO.BinaryReader r, int tag)
    {
        int n = CheckpointCodec.Count(r, 1);
        var mine = new List<Laid>(n);
        for (int f = 0; f < n; f++)
        {
            string? label = CheckpointCodec.ReadOptional(r);
            float width = r.ReadSingle();
            Vector2 end = CheckpointCodec.ReadVector2(r);
            Vector2 junction = CheckpointCodec.ReadVector2(r);
            int count = CheckpointCodec.Count(r, 9);
            var points = new Vector2[count];
            var gone = new bool[count];
            for (int i = 0; i < count; i++) { points[i] = CheckpointCodec.ReadVector2(r); gone[i] = r.ReadBoolean(); }
            int corners = CheckpointCodec.Count(r, 20);
            var list = new List<Corner>(corners);
            for (int c = 0; c < corners; c++)
            {
                int from = r.ReadInt32(), cornerCount = r.ReadInt32(), arc = r.ReadInt32();
                if (from < 0 || cornerCount < 0 || from + cornerCount > count || arc < 0 || arc > cornerCount) throw new System.IO.InvalidDataException("a fill's corner past its points");
                list.Add(new Corner(from, cornerCount, arc, CheckpointCodec.ReadVector2(r)));
            }
            mine.Add(new Laid(tag, label, width, end, junction, points, gone, list));
        }
        lock (s_laid)
        {
            if (s_laid.Exists(f => f.Island == tag)) throw new InvalidOperationException($"island {tag} already has junction fills");
            s_laid.AddRange(mine);
        }
    }

    /// <summary>The fills of the roads going (RoadNetworkGenerator.ForgetNetworkOn): by island (<paramref name="byTag"/>) or where
    /// the road end they serve stands (<paramref name="byPlace"/>); the rest retagged to <paramref name="tag"/> where one is given.</summary>
    internal static void ForgetOn(Func<int, bool> byTag, Func<Vector2, bool> byPlace, int? tag)
    {
        lock (s_laid)
        {
            s_laid.RemoveAll(f => byTag(f.Island) || byPlace(f.End));
            if (tag is int kept) for (int f = 0; f < s_laid.Count; f++) s_laid[f] = s_laid[f] with { Island = kept };
        }
    }

    /// <summary>Whether <paramref name="q"/> lies within <paramref name="reach"/> of the road's own line: from the junction
    /// along its carried end and back over its last points (<paramref name="back"/>, from its end).</summary>
    private static bool OnOwnLine(List<(Vector2 p, float h, float along)> back, Vector2 junction, Vector2 q, float reach)
    {
        Vector2 a = junction;
        foreach (var b in back)
        {
            Vector2 ab = b.p - a;
            float t = ab.sqrMagnitude < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(q - a, ab) / ab.sqrMagnitude);
            if (Vector2.Distance(q, a + ab * t) <= reach) return true;
            a = b.p;
        }
        return false;
    }

    /// <summary>The road's own height <paramref name="onOwn"/> metres out from the junction along its line.</summary>
    private static float OwnHeight(List<(Vector2 p, float h, float along)> back, float toLine, float onOwn, float endHeight)
    {
        float fromEnd = onOwn - Mathf.Max(0f, toLine);
        if (fromEnd <= 0f) return endHeight;
        for (int i = 1; i < back.Count; i++)
            if (back[i].along >= fromEnd)
            {
                float t = (fromEnd - back[i - 1].along) / Mathf.Max(1e-4f, back[i].along - back[i - 1].along);
                return Mathf.Lerp(back[i - 1].h, back[i].h, t);
            }
        return back[back.Count - 1].h;
    }

    /// <summary>Whether a fill <paramref name="width"/> wide may be laid: none of it in a location or in water, and its
    /// earthwork as every road's is measured (RoadNetworkGenerator.EarthworkAcross: at its centre and both edges, over the
    /// ground before roads) within the earthwork cap and nowhere more than <see cref="MostEarth"/> off its height.</summary>
    internal static bool Clear(List<Vector2> points, List<float> heights, float width, WorldGenerator? world, RoadRules rules)
    {
        foreach (Vector2 q in points)
        {
            if (RoadLocationProtection.Contains(q)) return false;
            if (world != null && !RoadWater.BuiltDry(world, q)) return false;
        }
        if (world == null || points.Count == 0) return true;
        var fill = new RoadSpatialGrid.PlannedPath(points, heights, new List<RoadPointDebugInfo>(), width, 0f, false);
        // Any point past the cap refuses it: the measurement ends there (the worst earth then no longer matters).
        RoadNetworkGenerator.Earthwork earth = RoadNetworkGenerator.EarthworkAcross(fill, RoadNetworkGenerator.GroundBeforeRoads(world),
            rules.EarthworkLimit, null, _ => true);
        return earth.Past == 0 && !(earth.Worst > MostEarth);
    }

    /// <summary>The signed angle (radians) from one direction to another.</summary>
    private static float Turn(Vector2 a, Vector2 b) => Mathf.Atan2(Geometry2D.Cross(a, b), Vector2.Dot(a, b));
}
