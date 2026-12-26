using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// How steeply a road is allowed to climb, as rise over run.
///
/// Two locations enforce it. The pathfinder refuses a step whose ground is
/// steeper than the cap, so the search has to traverse or fail instead of
/// paying a large but finite price for the direct climb. This class enforces
/// the other half: the height profile that is actually stored. Smoothing and
/// the endpoint ramp both move stored heights away from the ground the search
/// judged, so a route inside the cap can still be built outside it.
///
/// <see cref="Limit"/> replaces a profile with the closest profile whose every
/// step is inside the cap, holding both ends where they were. Ends are held
/// because they are the heights the road has to meet: a location's ground at
/// one end, a bridge bank or the natural terrain at the other. Holding them
/// makes one case impossible - two ends further apart in height than the cap
/// allows over the length between them - and that case is a road that cannot
/// be built at this grade, which <see cref="Limit"/> reports rather than
/// quietly delivering a ramp too steep to walk.
/// </summary>
public static class RoadGrade
{
    /// <summary>
    /// The cap in force, <see cref="RoadConstants.DefaultMaxRoadGrade"/>, as set (RoadRules.GradeCap, the config's
    /// record; a positive cap: there is no uncapped mode). One value, read by both
    /// halves: the pathfinder takes it as its default and the spatial grid
    /// holds the stored profile to it. They were briefly two - the grid read
    /// the pathfinder's copy - which is a coupling with nothing to say for
    /// itself and two values to get out of step.
    /// The one owner of the road grade cap, pitches, and the landing at a road's end (docs/OWNERS.md).
    /// </summary>
    public static float Configured => RoadRules.Ambient.GradeCap;

    /// <summary>The rounding allowance a grade on the built ground is judged with: a rise is past the cap only where it
    /// exceeds the cap over the run plus <see cref="BuiltRunAllowance"/> metres of run, plus <see cref="BuiltRiseAllowance"/> metres of rise
    /// (rise &gt; cap * (run + 0.015) + 0.01). Named once, here, and read by both judges of the built ground: generation's
    /// (RoadNetworkGenerator.FinishedRefusal, through RoadSpatialGrid.WorstOverLimit) and the offline gate (grade-check.py reads these two
    /// lines). It is the export's 0.01 m rounding at its worst, and it holds the centimetres the terrain writer's fit and the game's mesh
    /// move a road planned at the cap.</summary>
    public const float BuiltRiseAllowance = 0.01f;
    /// <summary>See <see cref="BuiltRiseAllowance"/>: the run allowance, metres.</summary>
    public const float BuiltRunAllowance = 0.015f;

    /// <summary>The cap as a divisor: never under 0.01, so a cap at or near 0 does not divide by zero.</summary>
    public static float Floored => Mathf.Max(Configured, 0.01f);

    /// <summary>The metres of road that ease a rise of <paramref name="rise"/> at the grade cap.</summary>
    public static float EaseLength(float rise) => rise / Floored;

    /// <summary>
    /// The steepest step of any road planned since the last reset, as rise
    /// over run. This is the cap's own claim about the roads it let through,
    /// and it has to be recorded here: once points are in the spatial grid
    /// they are a set per cell with no order and no road they belong to, so
    /// the nearest neighbour of a point can be a different road crossing it
    /// rather than the next metre of its own.
    /// </summary>
    public static float SteepestPlanned;

    private static readonly object m_steepestGate = new object();

    /// <summary>Trial plans on this thread (a location approach's or entry's candidates) are not recorded: only roads count.</summary>
    [System.ThreadStatic] private static int t_trial;
    /// <summary>Whether a trial is planned on this thread (<see cref="Trial{T}"/>).</summary>
    internal static bool InTrial => t_trial > 0;
    /// <summary>The steepest recorded on this thread (<see cref="RecordSteepest"/>), read round a remembered piece
    /// (RoadSpatialGrid's) to record it again as it is answered.</summary>
    [System.ThreadStatic] internal static float RecordedSteepest;

    /// <summary>Plan a trial: nothing it plans is recorded as the steepest, on this thread only (other islands go on recording).</summary>
    public static T Trial<T>(System.Func<T> plan)
    {
        t_trial++;
        try { return plan(); }
        finally { t_trial--; }
    }

    /// <summary>Keep the steepest of everything planned. Islands are planned on
    /// worker threads, so this is a guarded read-modify-write rather than a
    /// compare and assign.</summary>
    public static void RecordSteepest(float grade)
    {
        if (t_trial > 0) return;
        if (grade > RecordedSteepest) RecordedSteepest = grade;
        lock (m_steepestGate)
            if (grade > SteepestPlanned) SteepestPlanned = grade;
    }

    /// <summary>A cap at or below zero is no cap at all.</summary>
    public static bool Capped(float maxGrade) => maxGrade > 0f;

    /// <summary>
    /// The steepest step in a profile, as rise over run. Steps shorter than a
    /// millimetre are skipped: two coincident dense points would otherwise
    /// report an infinite grade over no distance.
    /// </summary>
    public static float SteepestStep(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights)
    {
        float steepest = 0f;
        for (int i = 1; i < points.Count && i < heights.Count; i++)
        {
            float run = Vector2.Distance(points[i - 1], points[i]);
            if (run < 0.001f) continue;
            float grade = FloatBits.Abs(heights[i] - heights[i - 1]) / run;
            if (grade > steepest) steepest = grade;
        }
        return steepest;
    }

    /// <summary>The grade edge <paramref name="i"/> (from point i-1 to i) may climb: its own limit in
    /// <paramref name="edgeGrades"/> (a pitch, a rest, a turn landing) under <paramref name="maxGrade"/>, their
    /// never past <paramref name="maxGrade"/>; <paramref name="maxGrade"/> without them. The one reading of
    /// per-edge limits, for the limiter and for a road eased to the roads it meets (RoadSpatialGrid.HoldToNetwork).</summary>
    public static float EdgeLimit(IReadOnlyList<float>? edgeGrades, int i, float maxGrade) =>
        edgeGrades != null && i < edgeGrades.Count ? Mathf.Min(maxGrade, Mathf.Max(0f, edgeGrades[i])) : maxGrade;

    /// <summary>
    /// Rewrite <paramref name="heights"/> in place as the greatest profile at or below them no step of which exceeds
    /// <paramref name="maxGrade"/>: the road cut down into the ground until it is within the cap, never raised over it
    /// (one forward and one backward pass of a cone, the lower half of <see cref="Limit"/>). Returns false where that lowers a
    /// point <paramref name="held"/> says must keep its height (true): no cut alone meets it within the cap there, only fill.
    /// Asked by a levelled wade's ramp, which cuts into its bank and never fills out over the pool's bed
    /// (RoadCrossingDetector.LevelledWadeWithinGrade).
    /// </summary>
    public static bool CutWithin(IReadOnlyList<Vector2> points, IList<float> heights, float maxGrade, System.Func<int, bool> held)
    {
        if (!Capped(maxGrade)) return true;
        int n = Mathf.Min(points.Count, heights.Count);
        LimitScratch scratch = LimitScratchMine();
        scratch.Ensure(n);
        float[] was = scratch.Below;
        for (int i = 0; i < n; i++) was[i] = heights[i];
        for (int i = 1; i < n; i++)
            heights[i] = Mathf.Min(heights[i], heights[i - 1] + maxGrade * Vector2.Distance(points[i - 1], points[i]));
        for (int i = n - 2; i >= 0; i--)
            heights[i] = Mathf.Min(heights[i], heights[i + 1] + maxGrade * Vector2.Distance(points[i + 1], points[i]));
        for (int i = 0; i < n; i++)
            if (held(i) && heights[i] < was[i] - RoadSpatialGrid.HeldCapMargin) return false;
        return true;
    }

    /// <summary>
    /// Rewrite <paramref name="heights"/> in place as the closest profile no
    /// step of which exceeds <paramref name="maxGrade"/>, with the first and
    /// last heights unchanged. Returns false and leaves the profile untouched
    /// when the two ends cannot be joined inside the cap over the length
    /// between them; the caller decides what an unbuildable road means.
    ///
    /// The result is the grade-limited profile nearest the input, then clamped
    /// between the two cones that rise from the held ends. Both are built from
    /// minima and maxima of cones and so are themselves inside the cap, and
    /// clamping one by the others keeps it there, so the three-way clamp is
    /// inside the cap too - and it equals the end heights at the ends, because
    /// there the two cones meet.
    /// The one owner of the road grade cap, pitches, and the landing at a road's end (docs/OWNERS.md).
    /// </summary>
    private sealed class LimitScratch : RoadNetworkGenerator.GenerationScratch
    {
        public float[] S = new float[64], Below = new float[64], Above = new float[64];

        public void Ensure(int n)
        {
            if (S.Length >= n) return;
            int cap = System.Math.Max(n, S.Length * 2);
            S = new float[cap];
            Below = new float[cap];
            Above = new float[cap];
        }

        internal override void Clear()
        {
            S = System.Array.Empty<float>();
            Below = System.Array.Empty<float>();
            Above = System.Array.Empty<float>();
        }
    }

    [System.ThreadStatic] private static LimitScratch? t_limitScratch;

    private static LimitScratch LimitScratchMine()
    {
        LimitScratch? s = t_limitScratch;
        if (s == null || s.Released) t_limitScratch = s = new LimitScratch();
        return s;
    }

    public static bool Limit(IReadOnlyList<Vector2> points, IList<float> heights, float maxGrade, IReadOnlyList<float>? edgeGrades = null) =>
        Limit(points, heights, 0, Mathf.Min(points.Count, heights.Count), maxGrade, edgeGrades, maxGrade);

    /// <summary><see cref="Limit(IReadOnlyList{Vector2}, IList{float}, float, IReadOnlyList{float}?)"/> on the sub-range
    /// <c>[start, start + count)</c> in place, without copying sub-lists.</summary>
    internal static bool Limit(IReadOnlyList<Vector2> points, IList<float> heights, int start, int count, float maxGrade,
        IReadOnlyList<float>? edgeGrades, float edgeCapFallback)
    {
        if (!Capped(maxGrade)) return true;
        int n = count;
        // Two points are all ends and no middle: nothing to reshape, but they
        // can still be further apart than the cap allows, and that is a road
        // refused just the same.
        if (n < 2) return true;

        LimitScratch scratch = LimitScratchMine();
        scratch.Ensure(n);
        // Optional per-edge caps shorten the available climb through turn landings.
        // Arc length along the profile, so the cap is metres of rise per metre
        // of road travelled rather than per point.
        float[] s = scratch.S;
        s[0] = 0f;
        for (int i = 1; i < n; i++)
        {
            int idx = start + i;
            float edgeLim;
            if (edgeGrades == null) edgeLim = maxGrade;
            else
            {
                float raw = idx < edgeGrades.Count ? edgeGrades[idx] : edgeCapFallback;
                edgeLim = Mathf.Min(maxGrade, Mathf.Max(0f, raw));
            }
            s[i] = s[i - 1] + Vector2.Distance(points[idx - 1], points[idx]) * (edgeLim / maxGrade);
        }
        float length = s[n - 1];
        if (length <= 0f) return true;

        float first = heights[start];
        float last = heights[start + n - 1];
        if (FloatBits.Abs(last - first) > maxGrade * length + 0.001f)
            return false;

        // Greatest capped profile at or below the input, and least capped
        // profile at or above it: each is one forward and one backward pass of
        // a cone. Their midpoint is the capped profile nearest the input.
        float[] below = scratch.Below;
        float[] above = scratch.Above;
        for (int i = 0; i < n; i++) { float h = heights[start + i]; below[i] = h; above[i] = h; }

        for (int i = 1; i < n; i++)
        {
            float reach = maxGrade * (s[i] - s[i - 1]);
            below[i] = Mathf.Min(below[i], below[i - 1] + reach);
            above[i] = Mathf.Max(above[i], above[i - 1] - reach);
        }
        for (int i = n - 2; i >= 0; i--)
        {
            float reach = maxGrade * (s[i + 1] - s[i]);
            below[i] = Mathf.Min(below[i], below[i + 1] + reach);
            above[i] = Mathf.Max(above[i], above[i + 1] - reach);
        }

        for (int i = 0; i < n; i++)
        {
            float nearest = (below[i] + above[i]) * 0.5f;
            float floor = Mathf.Max(first - maxGrade * s[i], last - maxGrade * (length - s[i]));
            float ceiling = Mathf.Min(first + maxGrade * s[i], last + maxGrade * (length - s[i]));
            heights[start + i] = Mathf.Min(Mathf.Max(nearest, floor), ceiling);
        }

        // The ends are held exactly: at i = 0 and i = n-1 the two cones meet,
        // so the clamp has no room to move them. Say so rather than trust it.
        heights[start] = first;
        heights[start + n - 1] = last;
        return true;
    }
}
