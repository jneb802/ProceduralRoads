using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A road staircase's top (one owner): it arrives facing the way its road leaves, only its joining piece lies on that road
/// (else it is laid again beside the road's start), and under ground that stands over it it is carried out over the lip and
/// finished onto the surface (StairLayout.FinishTop).
/// </summary>
public static partial class RoadStairRuns
{
    /// <summary>
    /// A ridge pair's top (<paramref name="up"/> climbing to it, <paramref name="down"/> the next stretch coming down from it):
    /// the ground the road may follow over the crest, read along the path from the first's foot to the second's a stair's run
    /// (<see cref="StairLayout.PieceRun"/>) at a time, out from its highest reading each way to the last reading the road
    /// reaches from the one before within the grade cap (<see cref="RoadGrade.Configured"/>): each face's rim, with the last
    /// path index on its stretch's foot's side of it, and the top's width (no more than its length between the two rims along the road).
    /// </summary>
    internal static (Vector2 upRim, int upFootSide, Vector2 downRim, int downFootSide, float width) RidgeTop(List<Vector2> path,
        (int from, int to) up, (int from, int to) down, Func<Vector2, float> ground)
    {
        float cap = RoadGrade.Configured;
        var (at, along, segment, height, crest) = RidgeReadings(path, up, down, ground);
        bool Walkable(int i, int j) => FloatBits.Abs(height[j] - height[i]) <= cap * Mathf.Max(along[j] - along[i], 1e-4f);
        int left = crest, right = crest;
        while (left > 0 && Walkable(left - 1, left)) left--;
        while (right < at.Count - 1 && Walkable(right, right + 1)) right++;
        // The rim's reading lies on the path's segment ending at segment[i]: the up stretch's foot side ends at its start, the
        // down stretch's starts at its end.
        int upFoot = Mathf.Clamp(segment[left] - 1, up.from, up.to);
        int downFoot = Mathf.Clamp(segment[right], down.from, down.to);
        // Its width: the shortest chord across it through the crest's reading, on any of the search's headings
        // (RoadPathfinder.Directions), each way to the last reading within the cap of the one before: crossed on a slant, a top
        // reads wider along the road than across (an 8 m top crossed on a knight's heading read 9 m).
        float reach = along[along.Count - 1], width = along[right] - along[left];
        float Out(Vector2 heading)
        {
            Vector2 p = at[crest];
            float h = height[crest], walked = 0f;
            while (walked < reach)
            {
                Vector2 next = p + heading * StairLayout.PieceRun;
                float g = ground(next);
                if (FloatBits.Abs(g - h) > cap * StairLayout.PieceRun) break;
                (p, h) = (next, g);
                walked += StairLayout.PieceRun;
            }
            return walked;
        }
        foreach (Vector2Int d in RoadPathfinder.Directions)
        {
            Vector2 heading = new Vector2(d.x, d.y).normalized;
            width = Mathf.Min(width, Out(heading) + Out(-heading));
        }
        return (at[left], upFoot, at[right], downFoot, width);
    }

    /// <summary>A ridge pair's ground read along the path from the first's foot to the second's, a stair's run
    /// (<see cref="StairLayout.PieceRun"/>) at a time: each reading's point, metres along, the path index its segment ends at, and
    /// height, and the highest reading (the first of equals): the crest <see cref="RidgeTop"/> and <see cref="RidgeCrest"/> read.</summary>
    private static (List<Vector2> at, List<float> along, List<int> segment, List<float> height, int crest) RidgeReadings(List<Vector2> path,
        (int from, int to) up, (int from, int to) down, Func<Vector2, float> ground)
    {
        var at = new List<Vector2> { path[up.from] };
        var along = new List<float> { 0f };
        var segment = new List<int> { up.from };
        for (int j = up.from + 1; j <= down.to; j++)
        {
            float length = Vector2.Distance(path[j - 1], path[j]);
            int pieces = Mathf.Max(1, Mathf.CeilToInt(length / StairLayout.PieceRun));
            for (int i = 1; i <= pieces; i++)
            {
                at.Add(Vector2.Lerp(path[j - 1], path[j], (float)i / pieces));
                along.Add(along[along.Count - 1] + length / pieces);
                segment.Add(j);
            }
        }
        var height = at.ConvertAll(p => ground(p));
        int crest = 0;
        for (int i = 1; i < at.Count; i++) if (height[i] > height[crest]) crest = i;
        return (at, along, segment, height, crest);
    }

    /// <summary>
    /// Where a ridge pair met top to top (<paramref name="up"/> climbing to the
    /// path point <paramref name="down"/> comes down from) meets, its crest: the highest reading of the ground along the road
    /// between the two (<see cref="RidgeReadings"/>, the crest <see cref="RidgeTop"/> takes its rims from), with the last path
    /// index on the first's foot side of it. Null where the shared path point is the crest within a staircase's arrival
    /// (<see cref="StairLayout.ReachHeight"/>): the two meet there. Over a hump between two of the path's points, the
    /// shared point lay on the far slope (the saddle at 5748,-5362: the point 1.9 m under the crest a stair's run beyond it), and
    /// no staircase of any width reached it, climbing one way only.
    /// </summary>
    internal static (Vector2 at, int footSide)? RidgeCrest(List<Vector2> path, (int from, int to) up, (int from, int to) down, Func<Vector2, float> ground)
    {
        var (at, _, segment, height, crest) = RidgeReadings(path, up, down, ground);
        if (height[crest] - ground(path[up.to]) <= StairLayout.ReachHeight) return null;
        return (at[crest], Mathf.Clamp(segment[crest] - 1, up.from, up.to));
    }

    /// <summary>Whether a ridge pair's top (<see cref="RidgeTop"/>) is wider than a rest: longer between its rims than
    /// <see cref="StairLayout.RestFloors"/> rows of <see cref="StairLayout.PieceRun"/>. Asked where the two were met top to top or
    /// could not be (<see cref="Lay"/>): a top within a rest stays a staircase's, met top to top or not at all.</summary>
    internal static bool TopWiderThanARest(List<Vector2> path, (int from, int to) up, (int from, int to) down, Func<Vector2, float> ground, RoadRules? rules = null) =>
        RidgeTop(path, up, down, ground).width > (rules != null ? StairLayout.RestFloorsOf(rules) : StairLayout.RestFloors) * StairLayout.PieceRun;

    /// <summary>
    /// The ridge pairs of <paramref name="stretches"/> crossed by road over their top: each first stretch of <paramref name="pairs"/>,
    /// climbing to a crest the next comes down from (<see cref="RidgePair"/>), over a top wider than a rest
    /// (<see cref="TopWiderThanARest"/>; <see cref="Lay"/>): met top to top there, the two would be a boardwalk across a top a road
    /// can cross, or they could not be met within the rules at all. Where the road over the top then cannot be laid, a pair that
    /// was met stays met as the lay that passed laid it, judged by the road's final check (<see cref="Lay"/>). Each is laid instead to its own
    /// rim (<see cref="RidgeTop"/>) and the road crosses the top between them. Keyed by
    /// stretch: its top at its rim, and the last path index on its foot's side of it.
    /// </summary>
    internal static Dictionary<int, (Vector2 at, int footSide)> RoadOverRidgeTops(List<Vector2> path, List<(int from, int to)> stretches,
        Func<Vector2, float> ground, IReadOnlyCollection<int> pairs)
    {
        var tops = new Dictionary<int, (Vector2, int)>();
        foreach (int k in pairs)
        {
            if (k + 1 >= stretches.Count || !RidgePair(path, stretches[k], stretches[k + 1], ground)) continue;
            var top = RidgeTop(path, stretches[k], stretches[k + 1], ground);
            tops[k] = (top.upRim, top.upFootSide);
            tops[k + 1] = (top.downRim, top.downFootSide);
        }
        return tops;
    }

    /// <summary>
    /// A stair stretch of <paramref name="path"/> ended higher, the staircase taking the height its road cannot: where the
    /// road leaving its top (its upper end) cannot climb on from it following its ground as it is built to (its ground more
    /// than <see cref="ApproachFill"/> over the line climbing on from the top, <see cref="ApproachOver"/>: a face's rim the
    /// search's step from the top cell crossed at under the cap end to end), the top moves on along the road to the nearest
    /// path point whose own way on is within it (<see cref="MoveToItsGround"/>, its top), so the flight is laid to the rim and the road
    /// leaves it at the ground. The mirror of <see cref="StartLower"/> at the foot, with its limits and its skip of ground (the
    /// road could climb on at the cap, RoadPitches.ClimbToFoot, passed over): not onto the path's ends, past a crossing, nor within
    /// <see cref="StoneGap"/> of the stretch before (<paramref name="before"/>, its last index, -1 for none) or after
    /// (<paramref name="after"/>, its first index, the path's count for none); nor for a run an earlier road laid between the
    /// stretch's ends. The stretch as it was where no such point is; the layout then lays it within its rules or refuses it.
    /// </summary>
    internal static (int from, int to) EndHigher(List<Vector2> path, (int from, int to) stretch, int before, int after,
        IReadOnlyList<RoadCrossing> crossings, Func<Vector2, float> ground, RoadRules rules)
    {
        var (from, to) = stretch;
        if (WalkedRun(path[from], path[to], rules) != null || StairStructures.Carrying(path[from], path[to], OnStairReach).HasValue)
            return stretch;
        bool up = ground(path[to]) >= ground(path[from]);
        int top = up ? to : from, step = up ? 1 : -1;
        // The way on runs to the structure after it: the stretch's neighbour, a crossing, or the path's end.
        int stop = up ? Mathf.Min(path.Count - 1, after) : Mathf.Max(0, before);
        bool neighbour = up ? after < path.Count : before >= 0;
        foreach (RoadCrossing c in crossings)
        {
            if (up && c.FromIndex >= top && c.FromIndex < stop) { stop = c.FromIndex; neighbour = true; }
            if (!up && c.ToIndex <= top && c.ToIndex > stop) { stop = c.ToIndex; neighbour = true; }
        }
        int j = MoveToItsGround(path, top, step, stop, neighbour, ground, StairEndKind.Top, rules, climbable: true);
        return j < 0 || j == top ? stretch : up ? (from, j) : (j, to);
    }

    /// <summary>
    /// A road staircase whose top stops under the ground it leads onto (more than a step-up under it at the end reader's corners, the
    /// way the road carries on) is carried out over the lip, up to <see cref="StairLayout.MostExtended"/> stairs, and
    /// finished with the back-to-back crest pair landing on the surface; the road then starts on the surface past the
    /// crest (at 6468.3,-1522.5 the top lands a bit out, the double stair over the ridge landing on the
    /// surface). Where the ground past the top is level with it or under it, the road's earthwork meets it.
    /// Only where the road carries on within 60 degrees of the top's heading, and once per plan (a plan is shared
    /// between the roads that walk it). Not at a top the road was carried on to (<see cref="StairPlan.TopFloorsTrimmed"/>): the
    /// road there was judged starting where it is. <paramref name="next"/>: the path index the road carries on from.
    /// Tests' entry to <see cref="FinishRoadTop"/> with no trim and no fits (a road staircase's top is finished by RoadStairRuns.Lay
    /// through FinishRoadTop itself; a deck flight's top is met by its road as laid, StructureEnds.Laid).
    /// </summary>
    internal static bool TopOntoSurface(StairPlan plan, List<Vector2> path, int next, Func<float, float, float> ground, Func<StairPlan, bool>? met,
        out Vector2 past, out float pastHeight, RoadRules rules) =>
        FinishRoadTop(ref plan, path, next, ground, null, met, finish: true, out past, out pastHeight, rules);

    /// <summary>
    /// The one finisher of a road staircase's top its road meets (RoadStairRuns.Lay; tests through
    /// <see cref="TopOntoSurface"/>): the one finish table's rows in its order (StairLayout.EndHead, then StairLayout.FinishTop's
    /// case rows). The met row first (StairLayout.Try.Met: its road's own owners passing the road leaving it from its height,
    /// <see cref="WhyTopNotMet"/>), and a met top keeps one landing row: the top as it stands with its extra level floor rows
    /// trimmed to its landing row (<paramref name="trim"/>, CarryRoadOntoStairs's top, judged by the met row's own judge; null
    /// where its floors are not trimmed there), <paramref name="plan"/> then the trimmed plan, nothing more laid; else the top
    /// as laid (<paramref name="met"/>; null where none is asked), nothing laid. Else, with <paramref name="finish"/>, the case
    /// rows (<see cref="TopOntoSurface"/>'s doc). Returns whether the road starts past the top (<paramref name="past"/> at
    /// <paramref name="pastHeight"/>).
    /// </summary>
    internal static bool FinishRoadTop(ref StairPlan plan, List<Vector2> path, int next, Func<float, float, float> ground, Func<StairPlan, StairPlan?>? trim,
        Func<StairPlan, bool>? met, bool finish, out Vector2 past, out float pastHeight, RoadRules rules, Func<StairPlan, int, bool>? fits = null)
    {
        past = default; pastHeight = 0f;
        StairPlan laid = plan;
        // One plan is shared between the roads that walk it: its top is finished once, the rows read under its lock.
        lock (laid)
        {
            foreach (StairLayout.Try row in StairLayout.EndHead(foot: false))
            {
                if (row != StairLayout.Try.Met) continue;
                // Met with its extra floor rows trimmed to its landing row: the road judged where the trimmed top now ends.
                if (trim?.Invoke(laid) is StairPlan trimmed && !ReferenceEquals(trimmed, laid)) { plan = trimmed; return false; }
                // Met as laid.
                if (finish && FinishesHere(laid, path, next) && met?.Invoke(laid) == true) return false;
            }
            return finish && TopCaseRows(laid, path, next, ground, out past, out pastHeight, fits, rules);
        }
    }

    /// <summary>Whether a road's top is finished where its road carries on (<see cref="FinishRoadTop"/>): reached, not carried
    /// onto, the road carrying on from <paramref name="next"/> within 60 degrees of its heading, and not finished already (a
    /// plan shared between roads is finished once: <see cref="StairPlan.TopCrested"/>).</summary>
    private static bool FinishesHere(StairPlan plan, List<Vector2> path, int next)
    {
        if (!plan.Reached || plan.TopFloorsTrimmed > 0 || next < 0 || next >= path.Count || plan.TopCrested != null) return false;
        Vector2 top = new Vector2(plan.End.x, plan.End.z), dir = StairLayout.Forward(plan.EndHeading);
        Vector2 toRoad = path[next] - top;
        return toRoad.sqrMagnitude >= 1e-4f && Vector2.Dot(dir, toRoad.normalized) >= 0.5f; // more than 60 degrees off: not here
    }


    /// <summary>The case rows of a road's top's finish (<see cref="FinishRoadTop"/>, after its head rows), under its plan's lock.</summary>
    private static bool TopCaseRows(StairPlan plan, List<Vector2> path, int next, Func<float, float, float> ground, out Vector2 past, out float pastHeight,
        Func<StairPlan, int, bool>? fits, RoadRules rules)
    {
        past = default; pastHeight = 0f;
        if (!plan.Reached || plan.TopFloorsTrimmed > 0 || next < 0 || next >= path.Count) return false;
        {
            if (plan.TopCrested is Vector3 done) { past = new Vector2(done.x, done.z); pastHeight = done.y; return true; }
            Vector2 top = new Vector2(plan.End.x, plan.End.z), dir = StairLayout.Forward(plan.EndHeading);
            Vector2 toRoad = path[next] - top;
            if (toRoad.sqrMagnitude < 1e-4f || Vector2.Dot(dir, toRoad.normalized) < 0.5f) return false; // more than 60 degrees off
            int pieces = plan.Pieces.Count, clearances = plan.Clearances.Count;
            Vector3 end = plan.End;
            int stairs = plan.Stairs;
            float rise = plan.Rise, walked = plan.WalkedLength;
            // Finished by the end rule (StairLayout.FinishTop): climbed on, then a floor level with the top onto the ground, the
            // road on from its far edge at its height; else the crest's stair down. Its top row is not a floor to keep the floor off.
            plan.LastRowPieces = -1;
            // What it adds past the top passes the staircase's own checks (<paramref name="fits"/>, given the plan and the index
            // of the first piece added: Lay's TopFits), or that finish is not laid and the next is tried; none fitting, the top
            // stays as it is (unchecked, a climb, crest or floor past the top could land on another road or
            // staircase, in water or a location). A floor is kept only where the end reader finds it finished with a way off (TopFinished,
            // as an approach's top asks it), else the top's other case is tried, and with none the top stays as laid; a top left
            // unfinished then refuses its road at the end gate (NoWayOff, TopUnfinished), as an unfinished foot does.
            StairLayout.TopFinish finish = StairLayout.FinishTop(plan, ground, Width, StairCover.RoadStaircase, p => fits == null || fits(p, pieces), out _,
                wayOff: p => TopFinished(p, ground, rules));
            if (finish == StairLayout.TopFinish.TopFloor)
            {
                Vector2 floorEnd = new Vector2(plan.End.x, plan.End.z) + StairLayout.Forward(plan.EndHeading) * StairLayout.PieceRun;
                past = floorEnd;
                pastHeight = plan.End.y;
                plan.TopCrested = new Vector3(past.x, pastHeight, past.y);
                System.Threading.Interlocked.Increment(ref TopFloors);
                return true;
            }
            if (finish == StairLayout.TopFinish.None)
            {
                plan.Pieces.RemoveRange(pieces, plan.Pieces.Count - pieces);
                plan.Clearances.RemoveRange(clearances, plan.Clearances.Count - clearances);
                plan.End = end; plan.Stairs = stairs; plan.Rise = rise; plan.WalkedLength = walked;
                return false;
            }
            // The crest's stair down off the stairs climbed on: the road on from its low end, at its walking height there, as
            // off a top floor (its slope meets the ground a rise over its low edge at most, StairEnds.MeetsLowEdge; a road
            // starting on that ground would stand up to a rise over the stair's end, and its start pad, level with the end,
            // would not be laid: 0.6 m in planning, 1.3 m on the finished ground at 904.1,5220.2).
            StairLayout.TerminalExit? down = StairLayout.Terminal(plan);
            past = down != null ? new Vector2(down.Edge.x, down.Edge.z)
                : new Vector2(plan.End.x, plan.End.z) + StairLayout.Forward(plan.EndHeading) * StairLayout.PieceRun;
            pastHeight = down != null ? down.Edge.y : ground(past.x, past.y);
            plan.TopCrested = new Vector3(past.x, pastHeight, past.y);
            return true;
        }
    }

    /// <summary>
    /// Whether what a staircase over path[from..to] adds past its top (<see cref="TopOntoSurface"/>, its pieces from
    /// <paramref name="added"/> on) may be laid, by the checks a staircase's own pieces pass in <see cref="Usable"/>: no walked
    /// piece in water or a location, on another road, on its own road away from the stretch and the road past the top that
    /// the additions replace (the road starts again past them), nor inside another staircase). Its own
    /// road is not in the grid yet, so every road the grid holds there is another.
    /// </summary>
    internal static bool TopFits(StairPlan plan, int added, List<Vector2> path, int from, int to, WorldGenerator world, List<RoadStairSpan> before, Vector2? meet, RoadRules rules,
        LayRefusal? said)
    {
        var extra = new List<StairPiece>();
        for (int i = added; i < plan.Pieces.Count; i++) extra.Add(plan.Pieces[i]);
        // The stretch and the road past its top as far as the additions reach (the road starts again past them), and as far
        // again as a piece may stand off the road and still be on it: the road starting again at the last piece's far edge is
        // the one it meets, not one it lands on (a top climbed on two stairs and floored, its floor against the next stretch).
        int top = plan.Reversed ? from : to, step = plan.Reversed ? -1 : 1;
        int end = AddedReach(extra, path, top, step);
        int low = plan.Reversed ? end : from, high = plan.Reversed ? to : end;
        if (!AddedFits(extra, path, low, high, world, before, meet, rules, said, plan.Kit,
            JoinEnds.TopOf(plan, path, from, to, (x, z) => GroundAt(x, z, world)))) return false;
        JudgedToo(plan, extra);
        return true;
    }

    /// <summary>
    /// Whether pieces added to a staircase over path[low..high] past where its layout was judged (a top's finish,
    /// <see cref="TopFits"/>; a foot's with no road past it, <see cref="FinishFootOntoNothing"/>) may be laid, by the checks a
    /// staircase's own pieces pass in <see cref="Usable"/>: no walked piece in water or a location, on another road, on its own
    /// road away from that stretch, nor inside another staircase. Its own road is not in the grid yet, so every road the grid
    /// holds there is another.
    /// </summary>
    /// <param name="ends">Where the staircase meets its road (<see cref="JoinEnds"/>): its joining step there may stand on a
    /// road, as its own pieces' may (<see cref="OverRoad"/>), a foot lowered or carried on at a junction. Null: none added there.</param>
    internal static bool AddedFits(List<StairPiece> added, List<Vector2> path, int low, int high, WorldGenerator world, List<RoadStairSpan> before,
        Vector2? meet, RoadRules rules, LayRefusal? said, string kit = "", JoinEnds? ends = null)
    {
        var extra = new StairPlan { Kit = kit, Reached = true };
        extra.Pieces.AddRange(added);
        // In water or a location: the one test every staircase gets (Blocked), on the ground it is laid on.
        if (Blocked(extra, world, rules, null, (x, z) => GroundAt(x, z, world)) != "") { said?.Judged(Refusal.WaterOrLocation); return false; }
        foreach (StairPiece piece in extra.Pieces)
        {
            if (piece.Kind != StairPieceKind.Stair && piece.Kind != StairPieceKind.Landing) continue;
            var p = new Vector2(piece.Position.x, piece.Position.z);
            if (ends is JoinEnds joins && joins.Joins(p, false, StairLayout.TopSurface(piece))) continue;
            Refusal why = RoadSpatialGrid.IsInitialized && RoadSpatialGrid.TryGetRoadWithin(p, OnRoad, out _) ? Refusal.OnItsRoad : Refusal.None;
            for (int i = 1; i < path.Count && why == Refusal.None; i++)
                if ((i <= low || i > high) && Geometry2D.DistanceToSegment(p, path[i - 1], path[i]) < OnRoad) why = Refusal.OnItsRoad;
            if (why != Refusal.None) { said?.Judged(why); return false; }
        }
        if (OverStairs(extra, before, meet)) { said?.Judged(Refusal.OnAnotherStaircase); return false; }
        return true;
    }

    /// <summary>Staircase tops finished with a floor out onto the ground this generation (<see cref="StairLayout.AddTopFloor"/>).</summary>
    public static int TopFloors;

    /// <summary>The way the road leaves the top of the staircase over path[from..to]: its heading over its first stretch
    /// on from the higher end, or null where no road leaves that end.</summary>
    internal static float? TopFacing(List<Vector2> path, int from, int to, Func<float, float, float> ground)
    {
        bool reversed = ground(path[to].x, path[to].y) < ground(path[from].x, path[from].y);
        int top = reversed ? from : to, beyond = reversed ? from - 1 : to + 1;
        if (beyond < 0 || beyond >= path.Count) return null;
        return RoadTravel(path, top, beyond, into: false);
    }

    /// <summary>
    /// A staircase over path[from..to] whose top lay on the road it hands to, laid again with its top beside that road's
    /// start, its edge on the road's edge, on each side in turn (the side it comes in from first): the road carries on from
    /// the top's own end (at the top at 6495.5,-1464.9 the top entered the road on the wrong side,
    /// taking over the road itself). Null where neither side lays.
    /// </summary>
    private static StairPlan? TopBesideItsRoad(List<Vector2> path, int from, int to, Vector2 a, Vector2 b, StairKit kit,
        LayoutGround laidOn, List<Vector2> corridor, int tops, float? facing, float? topFacing, WorldGenerator world,
        List<RoadStairSpan> spans, StretchAnswers? answers, RoadRules rules, LayRefusal said, bool skipRelaxed)
    {
        if (topFacing is not float leave) return null;
        Func<float, float, float> ground = laidOn.Read;
        bool reversed = ground(b.x, b.y) < ground(a.x, a.y);
        Vector2 top = reversed ? a : b, foot = reversed ? b : a;
        // The side it comes in from: the foot's side of the road leaving the top.
        Vector2 right = StairLayout.Right(leave);
        int first = Vector2.Dot(foot - top, right) >= 0f ? 1 : -1;
        // Its edge on the road's edge, carried on along the road.
        float offset = RoadConstants.RoadWidth / 2f + Width / 2f;
        foreach (int side in new[] { first, -first })
        {
            Vector2 beside = top + right * (side * offset);
            var line = new List<Vector2>(corridor);
            line[reversed ? 0 : line.Count - 1] = beside;
            StairPlan again = reversed
                ? Plan(beside, b, kit, laidOn, null, null, line, rules, topLandings: tops, retried: true, facing: facing, topFacing: topFacing, ring: FootRingOf(path, from, to, beside, b, ground), answers: answers, skipRelaxed: skipRelaxed)
                : Plan(a, beside, kit, laidOn, null, null, line, rules, topLandings: tops, retried: true, facing: facing, topFacing: topFacing, ring: FootRingOf(path, from, to, a, beside, ground), answers: answers, skipRelaxed: skipRelaxed);
            if (Usable(again, path, from, to, world, spans, null, rules, said)) return again;
        }
        return null;
    }
}
