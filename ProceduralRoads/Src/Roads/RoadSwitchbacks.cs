using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>The switchback refusals, named once: the planner decides its fallbacks by these, so the text can change in one place.</summary>
internal static class SwitchbackRefusal
{
    public const string LegsTooClose = "switchback: legs too close at different heights";
    public const string CurveInWater = "switchback: a turn's curve runs into water";
    public const string CurveCrossesLocation = "switchback: a turn's curve crosses a location";
    public const string TurnsTooClose = "switchback: turns too close to fit their curves";
    public const string HairpinReverses = "switchback: a hairpin reverses in place";
    public const string NoTurningRoom = "switchback: no turning room";
    public const string SpurClipped = "switchback: a turn at the road's end clipped as a spur";
    public const string BelowLeastRadius = "switchback: a turn at the road's end rounded tighter than the least bend";
}

/// <summary>The turn <see cref="RoadSwitchbacks.Shape"/> laid at one end of its line (the line's first or last waypoint
/// between its ends): whether it dropped that turn as a snap spur, the radius it rounded it on (infinite where the line
/// runs straight there or the turn is a switchback's, which keeps its own radius; 0 for a corner it left), the least bend
/// radius it aimed at, and why the turn is not rounded (null where it is).</summary>
internal readonly record struct EndTurn(bool Clipped, float Radius, float Least, string? Why)
{
    internal static readonly EndTurn None = new(false, float.PositiveInfinity, 0f, null);
}

/// <summary>Give reversals a real turning radius and a gentle landing, or refuse them.
/// No terrain is changed here. The caller still checks water, locations and the final profile.</summary>
public static class RoadSwitchbacks
{
    public const float LandingGrade = 0.10f;

    internal const float StairRadius = StairLayout.PieceRun;

    /// <summary>
    /// Smallest radius a switchback turn tightens to when its curve and the
    /// next turn's overlap on the leg between them; only past it are the two
    /// "turns too close to fit their curves". A turn takes r * tan(turn / 2)
    /// of each leg, so at the full <see cref="StairRadius"/> two 160 degree
    /// turns needed 22 m of the search's 8 m leg between them (MountainCave02 -2176,-4288). Measured on the five offline worlds
    /// at 0.75 m: turns too close 26 -> 5, legs too close at different heights
    /// 11 -> 17 (the separation check still holds), destinations 1378 -> 1379.
    /// </summary>
    internal const float MinTurnRadius = 0.75f;


    /// <summary>Two waypoints nearer than this (metres) are one: <see cref="Shape"/> drops the second.</summary>
    internal const float SamePoint = 0.01f;

    /// <summary>A turn of less than this (radians) at a waypoint is no bend: the line runs straight through it, and it is not
    /// rounded. Read by the planner to tell a seam between two pieces that turns (RoadNetworkGenerator.PlanPieces).</summary>
    internal const float Straight = 0.01f;

    /// <summary>A turn of this (radians) or more is a switchback, level through its turn, where the road climbs (<see cref="Shape"/>).</summary>
    internal const double Switchback = Math.PI * 0.60;

    /// <summary>Whether the line turns at <paramref name="at"/>, coming from <paramref name="from"/> and going on to
    /// <paramref name="to"/>: a bend <see cref="Shape"/> rounds.</summary>
    internal static bool Bends(Vector2 from, Vector2 at, Vector2 to)
    {
        Vector2 a = (at - from).normalized, b = (to - at).normalized;
        return Math.Abs(Math.Atan2(a.x * b.y - a.y * b.x, a.x * b.x + a.y * b.y)) >= Straight;
    }

    /// <summary>The least radius of a bend, as <see cref="MinBendRadius"/> starts; a junction fill's radius starts as tight.</summary>
    internal const float DefaultMinBendRadius = 4f;

    /// <summary>
    /// No ordinary bend is rounded tighter than this. The 45% share of each leg
    /// leaves a bend between short legs a radius of a metre or two, which reads
    /// as a corner: the road runs to a point and leaves in another direction.
    /// At the road's width the paint's inner edge still turns on a 2 m radius
    /// and the levelled footprint's inner edge (half the road plus the 2 m
    /// blend margin) just closes at the arc's centre instead of folding into a
    /// point; on the 1 m dense step no point turns more than a quarter radian.
    /// A bend tighter than this takes more of a leg from a gentler neighbour,
    /// or, where short legs leave no room, the bends between the two longer
    /// legs round it become one arc tangent to both (<see cref="FilletSpan"/>).
    /// Switchbacks keep their own turns. Applies with bend rounding; 0 is off.
    /// </summary>
    internal const float MinBendRadius = DefaultMinBendRadius;

    /// <summary>A junction's inside corner radius at the paint's inner edge (RoadJunctionFillet): the least bend, so a junction
    /// turns as tight as a road may, with bend rounding as an ordinary bend's fillet is (<see cref="Shape"/>); 0 where the record
    /// rounds no bend. One radius for both.</summary>
    internal static float JunctionRadius(RoadRules rules) => rules.BendRadius > 0f ? Mathf.Min(MinBendRadius, rules.BendRadius) : 0f;

    /// <summary>The most road (in road widths) whose short legs may become one
    /// arc: a hook or a kink of a few metres, never a reshaped stretch.</summary>
    internal const float FilletSpan = 3f;

    /// <summary>How many bends the last Shape on this thread filleted to
    /// <see cref="MinBendRadius"/>: planning retries without them before it
    /// gives up the bend rounding.</summary>
    [ThreadStatic] public static int LastFilleted;
    /// <summary>Shapes made on this thread: whether one made since a count rewrote the Last* it leaves (RoadSpatialGrid's
    /// remembered pieces).</summary>
    [ThreadStatic] internal static int Shapes;

    /// <summary>Set by planning for one retry: shape with the ordinary bend
    /// arcs only, so a road whose fillet fails a check keeps its rounding.</summary>
    [ThreadStatic] public static bool SuppressFillets;

    /// <summary>Set by planning for one retry: every ordinary bend rounded on
    /// <see cref="MinBendRadius"/> and no wider, so a road whose full arcs
    /// fail a check or its profile (wide arcs cut the corners and shorten it)
    /// keeps arcs that leave its waypoints by centimetres before it keeps its
    /// corners.</summary>
    [ThreadStatic] public static bool LeastBends;

    /// <summary>Which points of the last Shape on this thread lie on a turn or
    /// bend arc, for the water and location checks on new geometry.</summary>
    [ThreadStatic] public static List<bool>? LastCurve;

    /// <summary>Set by planning for one retry: shape without bend arcs, so a
    /// road whose rounding fails a check keeps its corners instead of being
    /// refused: with no switchback to shape, no turns are returned and the planner lays the line's own legs
    /// (RoadSpatialGrid.Densify), corners and all.</summary>
    [ThreadStatic] public static bool SuppressBends;

    /// <summary>Set by planning for one retry (see RoadRules.SwitchbackFallback): shape
    /// with no switchbacks at all, so a U-turn keeps the search's own corner.</summary>
    [ThreadStatic] public static bool SuppressSwitchbacks;


    internal const float TightSpacing = 2f;
    internal const float TightWidth = 2f;
    internal const float TightTaper = 12f;


    /// <summary>Per-point road widths from the last Shape on this thread, when
    /// a tight switchback narrowed the road; null when the width is uniform.</summary>
    [ThreadStatic] public static List<float>? LastWidths;


    /// <summary>The landing grade in force: the staircase's when stair turns are on.</summary>
    public static float EffectiveLandingGrade(bool stair) => stair ? RoadPitches.JunctionLandingGrade : LandingGrade;

    /// <summary>Why the last Shape on this thread refused, for the refusal
    /// counts in the generation summary.</summary>
    [ThreadStatic] public static string? LastRefusal;
    /// <summary>Where the last "turns too close to fit their curves" on this
    /// thread was: the middle of the leg the two turns could not share. The
    /// generator searches that stretch again with stairs open.</summary>
    [ThreadStatic] public static Vector2? LastRefusalAt;
    /// <summary>The turns the last Shape on this thread laid at its line's two ends (<see cref="EndTurn"/>), set on every
    /// return, a refusal's too.</summary>
    [ThreadStatic] internal static (EndTurn start, EndTurn end) LastEnds;

    /// <summary>How far along a line same-direction bends are read as one switchback (<see cref="Shape"/>): a line reaching
    /// this far back from a turn holds everything Shape weighs for it.</summary>
    internal static float SwitchbackReach(float width) => width * 8;

    /// <summary>Thread-local scratch arrays for <see cref="Shape"/>: avoids per-call working-array allocations across both
    /// full shaping and <c>endsOnly</c> gate-turn checks while keeping the exact same math.</summary>
    private sealed class ShapeScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly List<Vector2> Points = new(32);
        public float[] Angle = new float[32], Trim = new float[32], Rad = new float[32], UseIn = new float[32], UseOut = new float[32];
        public bool[] Mark = new bool[32], BendAt = new bool[32];
        public int[] TightStart = new int[32], Group = new int[32];
        public float[] Along = new float[64];

        public void Prepare(int n)
        {
            if (Angle.Length < n)
            {
                int cap = Math.Max(n, Angle.Length * 2);
                Angle = new float[cap]; Trim = new float[cap]; Rad = new float[cap]; UseIn = new float[cap]; UseOut = new float[cap];
                Mark = new bool[cap]; BendAt = new bool[cap];
                TightStart = new int[cap]; Group = new int[cap];
            }
            Array.Clear(Mark, 0, n);
            Array.Clear(Trim, 0, n);
            Array.Clear(Rad, 0, n);
            Array.Clear(BendAt, 0, n);
        }

        public float[] EnsureAlong(int n)
        {
            if (Along.Length < n) Along = new float[Math.Max(n, Along.Length * 2)];
            return Along;
        }

        internal override void Clear()
        {
            Points.Clear();
            Angle = Trim = Rad = UseIn = UseOut = Along = Array.Empty<float>();
            Mark = BendAt = Array.Empty<bool>();
            TightStart = Group = Array.Empty<int>();
        }
    }
    [ThreadStatic] private static ShapeScratch? s_scratch;

    private static ShapeScratch ShapeScratchMine()
    {
        ShapeScratch? s = s_scratch;
        if (s == null || s.Released) s_scratch = s = new ShapeScratch();
        return s;
    }

    /// <summary>
    /// Whether the turns at the ends of <paramref name="line"/> (or at <paramref name="startAt"/> / <paramref name="endAt"/>
    /// when given) are rounded, as <see cref="Shape"/> lays them: why the start's (<paramref name="start"/>) or the end's
    /// (<paramref name="end"/>) is not, null where every one asked is. The one verdict on a turn the search takes onto or off a
    /// crossing's gate road (RoadPathfinder.Offer, RoadPathfinder.GateAwareTurn): a turn Shape clips as a spur or rounds tighter
    /// than its least bend is refused there, so the search takes another way. Leaves what the planner reads from the last Shape
    /// and its switches on this thread as they were.
    /// </summary>
    internal static string? EndsRounded(List<Vector2> line, float width, RoadRules rules, Func<Vector2, float>? heightAt,
        bool start, bool end, Vector2? startAt = null, Vector2? endAt = null)
    {
        var (refusal, refusalAt, curve, widths, filleted, shapes, ends) =
            (LastRefusal, LastRefusalAt, LastCurve, LastWidths, LastFilleted, Shapes, LastEnds);
        var (noFillets, leastBends, noBends, noSwitchbacks) =
            (SuppressFillets, LeastBends, SuppressBends, SuppressSwitchbacks);
        try
        {
            SuppressFillets = LeastBends = SuppressBends = SuppressSwitchbacks = false;
            Shape(line, width, out _, out _, rules, heightAt, startTurn: startAt, endTurn: endAt, endsOnly: true);
            return start && LastEnds.start.Why is string s ? s : end && LastEnds.end.Why is string e ? e : null;
        }
        finally
        {
            (LastRefusal, LastRefusalAt, LastCurve, LastWidths, LastFilleted, Shapes, LastEnds) =
                (refusal, refusalAt, curve, widths, filleted, shapes, ends);
            (SuppressFillets, LeastBends, SuppressBends, SuppressSwitchbacks) =
                (noFillets, leastBends, noBends, noSwitchbacks);
        }
    }

    /// <summary>
    /// The bend two roads meeting end to end are laid on as one road (RoadSpatialGrid.BendJoin): <paramref name="line"/>, from
    /// one road's leg through the join (its middle waypoint) to the other's, shaped as one road's line, with full arcs, or with
    /// every bend on the least radius where <paramref name="least"/> (<see cref="LeastBends"/>). Returns the shaped line and which
    /// of its points lie on the turn's curve (<paramref name="curve"/>), and the turn laid at the join (<paramref name="turn"/>);
    /// null where Shape refuses the line, gives it no turns, or lays the turn at the join as a corner, a clipped spur, no turn,
    /// a switchback's or a tight start's turn (no curve of its own: laid by their owners, not here) or tighter than its least
    /// bend. Leaves what the planner reads from the last Shape and its switches on this thread as they were.
    /// </summary>
    internal static List<Vector2>? JoinBend(List<Vector2> line, float width, RoadRules rules, Func<Vector2, float>? heightAt, bool least,
        out List<bool>? curve, out EndTurn turn)
    {
        var (refusal, refusalAt, lastCurve, widths, filleted, shapes, ends) =
            (LastRefusal, LastRefusalAt, LastCurve, LastWidths, LastFilleted, Shapes, LastEnds);
        var (noFillets, leastBends, noBends, noSwitchbacks) =
            (SuppressFillets, LeastBends, SuppressBends, SuppressSwitchbacks);
        try
        {
            SuppressFillets = SuppressBends = SuppressSwitchbacks = false;
            LeastBends = least;
            Vector2 join = line[line.Count / 2];
            bool shaped = Shape(line, width, out List<Vector2>? output, out _, rules, heightAt, startTurn: join, endTurn: join);
            turn = LastEnds.start;
            curve = LastCurve;
            if (!shaped || output == null || curve == null || turn.Clipped || turn.Why != null || !(turn.Radius > 0f)
                || float.IsPositiveInfinity(turn.Radius)) return null;
            return output;
        }
        finally
        {
            (LastRefusal, LastRefusalAt, LastCurve, LastWidths, LastFilleted, Shapes, LastEnds) =
                (refusal, refusalAt, lastCurve, widths, filleted, shapes, ends);
            (SuppressFillets, LeastBends, SuppressBends, SuppressSwitchbacks) =
                (noFillets, leastBends, noBends, noSwitchbacks);
        }
    }

    /// <summary>A line whose corners <see cref="Shape"/> keeps (it gave no turns: two points, or <see cref="SuppressBends"/>)
    /// still rounds them: a uniform Catmull-Rom through every waypoint, a point at even parameter steps of at most
    /// <paramref name="segmentLength"/> metres of leg. It passes through each kept vertex, tangent-continuous there, and swings
    /// a little outside the corner, never inside it; the steps close up near a sharp vertex, so a corner never reads as two
    /// stretches. The planner keeps to the legs instead where the swing would enter a Location's clearance.</summary>
    public static List<Vector2> RoundKeptCorners(List<Vector2> waypoints, float segmentLength)
    {
        if (waypoints.Count < 2) return new List<Vector2>(waypoints);
        int total = 1;
        for (int i = 0; i < waypoints.Count - 1; i++)
            total += Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(waypoints[i], waypoints[i + 1]) / segmentLength));
        var result = new List<Vector2>(total);
        for (int i = 0; i < waypoints.Count - 1; i++)
        {
            Vector2 p0 = waypoints[Mathf.Max(0, i - 1)], p1 = waypoints[i], p2 = waypoints[i + 1], p3 = waypoints[Mathf.Min(waypoints.Count - 1, i + 2)];
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(p1, p2) / segmentLength));
            for (int s = 0; s < steps; s++)
            {
                float t = s / (float)steps, t2 = t * t, t3 = t2 * t;
                result.Add(0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3));
            }
        }
        result.Add(waypoints[waypoints.Count - 1]);
        return result;
    }

    /// <summary>The one owner of tight turns and bend radius (docs/OWNERS.md).</summary>
    public static bool Shape(List<Vector2> input, float width,
        out List<Vector2>? shaped, out List<bool>? landing, RoadRules rules, Func<Vector2, float>? heightAt = null, bool? stair = null, float? bend = null, bool? tight = null,
        Func<Vector2, bool>? held = null, Func<Vector2, bool>? onRoad = null, float? minRadius = null,
        (bool start, bool end) stairStarts = default, Vector2? startTurn = null, Vector2? endTurn = null, bool endsOnly = false)
    {
        bool stairs = stair ?? rules.StairTurns;
        float bendRadius = bend ?? (SuppressBends ? 0f : LeastBends && rules.BendRadius > 0f ? Mathf.Min(rules.BendRadius, MinBendRadius) : rules.BendRadius);
        bool tightTurns = tight ?? rules.TightSwitchbacks;
        float filletRadius = bendRadius > 0f && !SuppressFillets ? Mathf.Min(minRadius ?? MinBendRadius, bendRadius) : 0f;
        LastRefusal = null; LastRefusalAt = null; LastCurve = null; LastWidths = null; LastFilleted = 0;
        LastEnds = (EndTurn.None, EndTurn.None);
        Shapes++;
        shaped = null; landing = null;
        ShapeScratch scratch = ShapeScratchMine();
        List<Vector2> p = scratch.Points;
        p.Clear();
        foreach (var v in input)
        {
            if (p.Count > 0 && Vector2.Distance(p[p.Count-1],v)<SamePoint) continue;
            while (p.Count > 1)
            {
                var a=(p[p.Count-1]-p[p.Count-2]).normalized;
                var b=(v-p[p.Count-1]).normalized;
                if (a.x*b.x+a.y*b.y<0.9999f) break;
                p.RemoveAt(p.Count-1);
            }
            p.Add(v);
        }
        // Snapping a grid route to an exact bank/POI can leave one short
        // overshoot at either end. Ignore that spur when identifying climbing
        // switchbacks. If there is no real reversal, preserve the old smoothing.
        // A spur clipped at an end drops the turn there: reported (LastEnds), the line laid without it.
        Vector2? clippedEndAt = ClipEnd(p, width * 2);
        p.Reverse(); Vector2? clippedStartAt = ClipEnd(p, width * 2); p.Reverse();
        bool WasClipped(Vector2? target, Vector2? primary, Vector2? other) => target is Vector2 t
            ? (primary is Vector2 a && (a - t).sqrMagnitude < 0.01f) || (other is Vector2 b && (b - t).sqrMagnitude < 0.01f)
            : primary.HasValue;
        bool clippedStart = WasClipped(startTurn, clippedStartAt, clippedEndAt);
        bool clippedEnd = WasClipped(endTurn, clippedEndAt, clippedStartAt);
        float least = bendRadius > 0f ? Mathf.Min(minRadius ?? MinBendRadius, bendRadius) : 0f;
        EndTurn Clip(bool clipped) => clipped ? new EndTurn(true, 0f, least, SwitchbackRefusal.SpurClipped) : EndTurn.None;
        LastEnds = (Clip(clippedStart), Clip(clippedEnd));
        if (p.Count<3) return true;
        int n=p.Count;
        scratch.Prepare(n);
        float[] angle = scratch.Angle;
        bool[] mark = scratch.Mark;
        bool any=false;
        for (int i=1;i<n-1;i++)
        {
            var a=(p[i]-p[i-1]).normalized; var b=(p[i+1]-p[i]).normalized;
            angle[i]=(float)Math.Atan2(a.x*b.y-a.y*b.x,a.x*b.x+a.y*b.y);
        }
        int VertexOf(Vector2? target, int fallback, bool fromEnd)
        {
            if (target is not Vector2 t) return fallback;
            if (fromEnd) { for (int i = n - 2; i >= 1; i--) if ((p[i] - t).sqrMagnitude < 0.01f) return i; }
            else { for (int i = 1; i <= n - 2; i++) if ((p[i] - t).sqrMagnitude < 0.01f) return i; }
            return -1;
        }
        int startV = VertexOf(startTurn, 1, fromEnd: false), endV = VertexOf(endTurn, n - 2, fromEnd: true);
        // The turn laid at the asked start/end vertex on radius r, or refused there for why; a clipped end keeps its clip.
        void End(int v, float r, string? why = null)
        {
            if (v != startV && v != endV) return;
            float radius = Math.Abs(angle[v]) < Straight ? float.PositiveInfinity : r;
            why ??= radius < least - 1e-3f ? SwitchbackRefusal.BelowLeastRadius : null;
            var turn = new EndTurn(false, radius, least, why);
            if (v == startV && !clippedStart) LastEnds.start = turn;
            if (v == endV && !clippedEnd) LastEnds.end = turn;
        }
        // A V, or several same-direction bends making a compact U.
        for (int i=1;i<n-1 && !SuppressSwitchbacks;i++)
        {
            float turn=angle[i],distance=0;
            for (int j=i;j<n-1;j++)
            {
                if (j>i)
                {
                    distance+=Vector2.Distance(p[j-1],p[j]);
                    if (distance>SwitchbackReach(width) || angle[j]*turn<=0) break;
                    turn+=angle[j];
                }
                if (Math.Abs(turn)<Switchback) continue;
                if (heightAt != null)
                {
                    float low = float.PositiveInfinity, high = float.NegativeInfinity;
                    for (int k=i-1;k<=j+1;k++)
                    { float h=heightAt(p[k]); low=Mathf.Min(low,h); high=Mathf.Max(high,h); }
                    // A flat bend cannot make the climbing-leg interference
                    // this rule addresses. Preserve its existing sharing geometry.
                    if (high-low<=0.5f) break;
                }
                for(int k=i;k<=j;k++) mark[k]=true;
                any=true;break;
            }
        }
        if (!any && bendRadius <= 0f) { if (startV >= 0) End(startV, 0f); if (endV >= 0 && endV != startV) End(endV, 0f); return true; }
        float radius=stairs ? StairRadius : width+RoadConstants.TerrainBlendMargin;
        float[] trim = scratch.Trim;
        float[] rad = scratch.Rad;
        bool[] bendAt = scratch.BendAt;
        for(int i=1;i<n-1;i++) if(mark[i])
        {
            if(Math.Abs(angle[i])>Math.PI-0.02) { LastRefusal=SwitchbackRefusal.HairpinReverses; End(i, 0f, LastRefusal); return false; }
            trim[i]=radius*(float)Math.Tan(Math.Abs(angle[i])*0.5);
            rad[i]=radius;
        }
        // Tight staircase switchbacks: a run of marked corners making a U.
        int[] tightStart = scratch.TightStart;
        for(int k=0;k<n;k++) tightStart[k]=-1;
        Dictionary<int,(Vector2 pin,Vector2 l1,Vector2 l2,Vector2 pout,int end)>? tightIn = null;
        if (tightTurns)
            for(int a=1;a<n-1;a++)
            {
                if(!mark[a] || (a>1 && mark[a-1])) continue;
                int b=a; while(b+1<n-1 && mark[b+1]) b++;
                float sum=0; for(int k=a;k<=b;k++) sum+=angle[k];
                float lateral=Vector2.Distance(p[a],p[b]);
                if(Math.Abs(sum)<Math.PI*150f/180f || Math.Abs(sum)>Math.PI*210f/180f || lateral<TightSpacing+0.5f) continue;
                // Nor where its taper cannot fit before the road's end where a staircase starts (RoadSpatialGrid.StairStarts):
                // the road meets a staircase's foot at its full width, on its level landing (RoadPitches.JunctionLanding). A
                // tight turn 15 m before an approach's foot ran its narrowed leg right into the foot. The ordinary turn there.
                float ToEnd(int from, int to) { float l=0f; for(int k=Math.Min(from,to);k<Math.Max(from,to);k++) l+=Vector2.Distance(p[k],p[k+1]); return l; }
                if(stairStarts.start && ToEnd(0,a)<TightTaper+rules.JunctionLanding
                   || stairStarts.end && ToEnd(b,n-1)<TightTaper+rules.JunctionLanding) continue;
                var dIn=(p[a]-p[a-1]).normalized; var dOut=(p[b+1]-p[b]).normalized;
                float inRoom=Vector2.Distance(p[a-1],p[a])-(a-1>0?trim[a-1]:0f)-0.25f;
                float outRoom=Vector2.Distance(p[b],p[b+1])-(b+1<n-1?trim[b+1]:0f)-0.25f;
                float tIn=Mathf.Min(TightTaper,0.9f*inRoom), tOut=Mathf.Min(TightTaper,0.9f*outRoom);
                if(tIn<4f || tOut<4f) continue;
                if (!endsOnly)
                {
                    var mid=(p[a]+p[b])*0.5f; var u=(p[b]-p[a]).normalized;
                    (tightIn ??= new())[a]=(p[a]-dIn*tIn, mid-u*(TightSpacing*0.5f), mid+u*(TightSpacing*0.5f), p[b]+dOut*tOut, b);
                }
                for(int k=a;k<=b;k++) { tightStart[k]=a; trim[k]=0f; }
                trim[a]=tIn; trim[b]=tOut;
            }
        if (bendRadius > 0f)
            for(int i=1;i<n-1;i++)
            {
                if(mark[i] || tightStart[i]>=0 || Math.Abs(angle[i])<Straight || Math.Abs(angle[i])>Math.PI-0.02) continue;
                // Share each leg with the bend or turn at its other end; a
                // leg ending at the road's end is all this bend's to use.
                float Avail(int other, float len) => other==0 || other==n-1 ? len : mark[other] ? len-trim[other]-0.25f : len*0.5f;
                float room=0.9f*Mathf.Min(Avail(i-1,Vector2.Distance(p[i-1],p[i])), Avail(i+1,Vector2.Distance(p[i],p[i+1])));
                float tan=(float)Math.Tan(Math.Abs(angle[i])*0.5);
                float t=Mathf.Min(bendRadius*tan, room);
                if(t<0.05f) continue;
                trim[i]=t; rad[i]=t/tan; bendAt[i]=true;
            }
        // Switchback turns whose curves overlap on the leg between them
        // tighten until they fit, no tighter than MinTurnRadius. Bends were
        // already held to their share of each leg, and a tight landing's
        // corners are drawn by the landing, so only the switchbacks give way.
        // A turn on a leg to the road's end keeps its radius: a short V there
        // is still refused. Staircase turns only: the 6 m curved turn of the
        // old shaping keeps its radius.
        if (stairs)
            for(int pass=0;pass<3;pass++)
                for(int i=1;i<n-2;i++)
                {
                    if(tightStart[i]>=0 && tightStart[i]==tightStart[i+1]) continue;
                    float over=trim[i]+trim[i+1]-(Vector2.Distance(p[i],p[i+1])-0.25f);
                    if(over<=0f) continue;
                    bool Gives(int k) => k>0 && k<n-1 && mark[k] && tightStart[k]<0;
                    float giving=(Gives(i)?trim[i]:0f)+(Gives(i+1)?trim[i+1]:0f);
                    if(giving<=0f) continue;
                    float scale=Mathf.Max(0f,(giving-over-0.01f)/giving); // a centimetre clear of the check below
                    for(int pair=0;pair<2;pair++)
                    {
                        int k = pair == 0 ? i : i + 1;
                        if(!Gives(k)) continue;
                        float tan=(float)Math.Tan(Math.Abs(angle[k])*0.5);
                        rad[k]=Mathf.Max(MinTurnRadius,trim[k]*scale/tan);
                        trim[k]=rad[k]*tan;
                    }
                }
        // How much of the leg before (useIn) and after (useOut) each vertex its turn takes.
        float[] useIn = scratch.UseIn;
        float[] useOut = scratch.UseOut;
        int[] group = scratch.Group;
        for(int k=0;k<n;k++){useIn[k]=useOut[k]=trim[k];group[k]=-1;}
        Dictionary<int,Fillet>? fillets = null;
        if (filletRadius > 0f)
            for(int a=1;a<n-1;a++)
            {
                if(!Free(a)) continue;
                bool sharp = bendAt[a] ? rad[a] < filletRadius-1e-3f : Math.Abs(angle[a])>Math.PI-0.02;
                if(!sharp) continue;
                Fillet? best=null;
                for(int lo=a;lo>=1 && Free(lo) && Inside(lo,a)<=FilletSpan*width;lo--)
                    for(int hi=a;hi<=n-2 && Free(hi) && Inside(lo,hi)<=FilletSpan*width;hi++)
                    {
                        // A waypoint on another road is the junction: it may be rounded, never dropped.
                        if(lo<hi && onRoad!=null){bool pinned=false;for(int k=lo;k<=hi;k++) pinned|=onRoad(p[k]);if(pinned) break;}
                        if(Fit(lo,hi) is Fillet f && (best==null || Better(f,best.Value))) best=f;
                    }
                float now = bendAt[a] ? rad[a] : 0f;
                if(best is not Fillet g || g.Radius<=now+0.05f) continue;
                for(int k=g.From;k<=g.To;k++){group[k]=g.From;bendAt[k]=false;}
                (fillets ??= new())[g.From]=g;
                useIn[g.From]=g.Trim-g.Before; useOut[g.To]=g.Trim+g.After;
                // A gentler neighbour gives up what the fillet took of its leg.
                Yield(g.From-1,Vector2.Distance(p[g.From-1],p[g.From])-useIn[g.From]-0.25f);
                Yield(g.To+1,Vector2.Distance(p[g.To],p[g.To+1])-useOut[g.To]-0.25f);
                LastFilleted++;
            }
        // A vertex no fillet or switchback holds, that is not the road's end or a held point.
        bool Free(int k) => k>0 && k<n-1 && !mark[k] && tightStart[k]<0 && group[k]<0 && !(held?.Invoke(p[k]) ?? false);
        // Road between two vertices along the waypoints.
        float Inside(int from,int to){float s=0;for(int k=from;k<to;k++) s+=Vector2.Distance(p[k],p[k+1]);return s;}
        // What a neighbour must keep of the leg it shares: a turn's own, an ordinary bend's as much as reaches the
        // minimum radius, the road's end nothing.
        float Keep(int k,bool after)
        {
            if(k<=0 || k>=n-1) return 0f;
            if(group[k]>=0) return after ? useOut[k] : useIn[k];
            if(mark[k] || tightStart[k]>=0) return trim[k];
            if(bendAt[k]) return Mathf.Min(trim[k],filletRadius*(float)Math.Tan(Math.Abs(angle[k])*0.5));
            return 0f;
        }
        void Yield(int k,float room)
        {
            if(k<=0 || k>=n-1 || !bendAt[k] || trim[k]<=room) return;
            trim[k]=useIn[k]=useOut[k]=Mathf.Max(0f,room);
            rad[k]=trim[k]/(float)Math.Tan(Math.Abs(angle[k])*0.5);
            if(trim[k]<0.05f) bendAt[k]=false;
        }
        // Vertices lo..hi as one arc tangent to the legs either side: its corner where those legs' lines meet, at the
        // minimum radius where they leave room for it, else as wide as they do.
        Fillet? Fit(int lo,int hi)
        {
            Vector2 dIn=(p[lo]-p[lo-1]).normalized, dOut=(p[hi+1]-p[hi]).normalized;
            float turn=(float)Math.Atan2(dIn.x*dOut.y-dIn.y*dOut.x,dIn.x*dOut.x+dIn.y*dOut.y), sum=0f;
            for(int k=lo;k<=hi;k++) sum+=angle[k];
            if(Math.Abs(sum-turn)>0.01f || Math.Abs(turn)<Straight || Math.Abs(turn)>Math.PI-0.02) return null;
            Vector2 corner=p[lo]; float before=0f, after=0f;
            if(hi>lo)
            {
                Vector2 r=p[hi]-p[lo];
                float cross=dIn.x*dOut.y-dIn.y*dOut.x;
                before=(r.x*dOut.y-r.y*dOut.x)/cross;
                corner=p[lo]+dIn*before;
                after=Vector2.Dot(corner-p[hi],dOut);
            }
            float tan=(float)Math.Tan(Math.Abs(turn)*0.5);
            float room=Mathf.Min(Vector2.Distance(p[lo-1],p[lo])+before-Keep(lo-1,true)-0.25f,
                                 Vector2.Distance(p[hi],p[hi+1])-after-Keep(hi+1,false)-0.25f);
            if(room<0.05f) return null;
            float t=Mathf.Min(room,filletRadius*tan);
            return new Fillet(lo,hi,corner,dIn,dOut,turn,t,before,after,t/tan);
        }
        // Reaching the minimum radius over the fewest vertices, then the widest arc.
        bool Better(Fillet f,Fillet than)
        {
            bool fits=f.Radius>=filletRadius-1e-3f, thanFits=than.Radius>=filletRadius-1e-3f;
            if(fits!=thanFits) return fits;
            if(fits && f.To-f.From!=than.To-than.From) return f.To-f.From<than.To-than.From;
            return f.Radius>than.Radius+1e-3f;
        }
        // Adjacent turns must not consume the same length of road.
        for(int i=0;i<n-1;i++)
            if(!(tightStart[i]>=0 && tightStart[i]==tightStart[i+1]) && !(group[i]>=0 && group[i]==group[i+1])
               && useOut[i]+useIn[i+1]>Vector2.Distance(p[i],p[i+1])-0.25f)
            {
                LastRefusal=SwitchbackRefusal.TurnsTooClose;
                LastRefusalAt=(p[i]+p[i+1])*0.5f;
                End(i, 0f, LastRefusal); End(i+1, 0f, LastRefusal);
                return false;
            }
        // The turn laid at each end: a switchback's on its own radius, a fillet's, a bend's arc, else a corner.
        float TurnRadius(int v) => mark[v] || tightStart[v]>=0 ? float.PositiveInfinity : group[v]>=0 ? fillets![group[v]].Radius : bendAt[v] ? rad[v] : 0f;
        if (startV >= 0) End(startV, TurnRadius(startV));
        if (endV >= 0 && endV != startV) End(endV, TurnRadius(endV));
        if (endsOnly) return true;
        float step = Mathf.Max(0.25f, width / 4);
        int est = 2;
        for (int i = 1; i < n; i++) est += Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(p[i - 1], p[i]) / step)) + 2;
        var output = new List<Vector2>(est);
        var flags = new List<bool>(est);
        var curve = new List<bool>(est);
        List<float>? widths = tightIn != null ? new List<float>(est) : null;
        void Add(Vector2 v,bool flat,bool onArc=false,float w=-1f)
        {
            if(w<0f) w=width;
            if(output.Count>0 && Vector2.Distance(output[output.Count-1],v)<0.001f)
            { flags[flags.Count-1]|=flat; curve[curve.Count-1]|=onArc; if (widths != null) widths[widths.Count-1]=Mathf.Min(widths[widths.Count-1],w); return; }
            output.Add(v);flags.Add(flat);curve.Add(onArc);if (widths != null) widths.Add(w);
        }
        void Line(Vector2 end,bool onArc=false)
        {
            if(output.Count==0) {Add(end,false,onArc);return;}
            var from=output[output.Count-1];int steps=Mathf.Max(1,Mathf.CeilToInt(Vector2.Distance(from,end)/step));
            for(int k=1;k<=steps;k++) Add(from+(end-from)*(k/(float)steps),false,onArc);
        }
        // An arc of radius r from begin, heading along incoming, turning through turn.
        void Arc(Vector2 begin,Vector2 incoming,float turn,float r,bool flat)
        {
            float sign=turn<0?-1:1;
            var centre=begin+new Vector2(-incoming.y,incoming.x)*(sign*r);
            float start=(float)Math.Atan2(begin.y-centre.y,begin.x-centre.x);
            int count=Mathf.Max(1,Mathf.CeilToInt(r*FloatBits.Abs(turn)/step));
            for(int k=1;k<count;k++)
            {float a=start+turn*k/count;Add(centre+new Vector2(Mathf.Cos(a),Mathf.Sin(a))*r,flat,true);}
        }
        void Taper(Vector2 end,float w0,float w1,bool flat)
        {
            var from=output[output.Count-1];int steps=Mathf.Max(1,Mathf.CeilToInt(Vector2.Distance(from,end)/step));
            for(int k=1;k<=steps;k++) Add(from+(end-from)*(k/(float)steps),flat,true,Mathf.Lerp(w0,w1,k/(float)steps));
        }
        bool anyTight=false;
        Add(p[0],false);
        for(int i=1;i<n-1;i++)
        {
            if(tightIn != null && tightIn.TryGetValue(i,out var t))
            {
                // In along the leg, converge onto the landing, cross it flat,
                // and spread back out to the leg on the other side.
                float narrow=Mathf.Min(width,TightWidth);
                Line(t.pin);
                Taper(t.l1,width,narrow,false);
                flags[flags.Count-1]=true;
                Taper(t.l2,narrow,narrow,true);
                Taper(t.pout,narrow,width,false);
                anyTight=true;
                i=t.end; continue;
            }
            if(fillets != null && fillets.TryGetValue(i,out var f))
            {
                // A leg carried on past its waypoint to the fillet's corner, or the next one met before its own, is
                // ground the search never judged: checked with the arc.
                var begin=f.Corner-f.In*f.Trim;
                if(f.Trim<f.Before) {Line(p[i]);Line(begin,true);} else Line(begin);
                curve[curve.Count-1]=true;
                Arc(begin,f.In,f.Turn,f.Radius,false);
                Add(f.Corner+f.Out*f.Trim,false,true);
                if(f.Trim+f.After<0f) Line(p[f.To],true);
                i=f.To; continue;
            }
            if(!mark[i] && !bendAt[i]) {Line(p[i]);continue;}
            bool flat=mark[i];
            var incoming=(p[i]-p[i-1]).normalized;var outgoing=(p[i+1]-p[i]).normalized;
            var start=p[i]-incoming*trim[i];
            Line(start);flags[flags.Count-1]|=flat;curve[curve.Count-1]=true;
            Arc(start,incoming,angle[i],rad[i],flat);
            Add(p[i]+outgoing*trim[i],flat,true);
        }
        Line(p[n-1]);
        if (any && stairs && rules.JunctionLanding > 0f)
        {
            // Carry each turn's landing RoadPitches.JunctionLanding metres along both legs.
            float[] along = scratch.EnsureAlong(output.Count);
            along[0] = 0f;
            for(int k=1;k<output.Count;k++) along[k]=along[k-1]+Vector2.Distance(output[k-1],output[k]);
            var extended=new List<bool>(flags);
            for(int k=0;k<output.Count;k++)
            {
                if(!flags[k]) continue;
                for(int m=k-1;m>=0 && along[k]-along[m]<=rules.JunctionLanding;m--) extended[m]=true;
                for(int m=k+1;m<output.Count && along[m]-along[k]<=rules.JunctionLanding;m++) extended[m]=true;
            }
            flags=extended;
        }
        shaped=output;landing=flags;LastCurve=curve;LastWidths=anyTight?widths:null;return true;
    }

    /// <summary>Waypoints <see cref="From"/>..<see cref="To"/> rounded as one arc: tangent to the leg into the first (<see cref="In"/>)
    /// and out of the last (<see cref="Out"/>) at <see cref="Trim"/> either side of <see cref="Corner"/>, where those legs' lines
    /// meet, <see cref="Before"/> along the leg in past the first waypoint and <see cref="After"/> along the leg out past the last.</summary>
    private readonly record struct Fillet(int From, int To, Vector2 Corner, Vector2 In, Vector2 Out, float Turn, float Trim, float Before,
        float After, float Radius);

    private static Vector2? ClipEnd(List<Vector2> points, float maximumSpur)
    {
        if (points.Count < 4) return null;
        int end = points.Count - 1;
        var incoming = points[end - 1] - points[end - 2];
        var last = points[end] - points[end - 1];
        if (last.magnitude > maximumSpur || incoming.x * last.x + incoming.y * last.y >= 0)
            return null;
        Vector2 removed = points[end - 1];
        points.RemoveAt(end - 1);
        return removed;
    }

    /// <summary>Non-neighbouring legs at different elevations must not share
    /// terrain blend footprints. Same-level junctions are deliberately allowed.</summary>
    /// <summary>
    /// Legs at different elevations must not change each other's road surface.
    ///
    /// By default the two legs' whole footprints (road plus blend margin on
    /// both) may not meet. With <paramref name="surfaceOnly"/> - the staircase
    /// rule - their margins may overlap, but neither leg's reach may touch the
    /// other's surface. The terrain fit weighs every road
    /// point whose influence reaches a vertex, so a vertex on the lower leg's
    /// surface inside the upper leg's reach is pulled toward it: the centres
    /// must be at least half the road plus the other leg's whole reach apart
    /// (road half-width, blend margin and the most the batter may add).
    /// Points of one landing may sit together: that is what a staircase turn is.
    /// </summary>
    public static bool Separated(List<Vector2> points, List<float> heights, float width, IReadOnlyList<bool>? landing = null, bool surfaceOnly = false,
        IReadOnlyList<float>? widths = null)
    {
        float W(int k) => widths != null && k < widths.Count ? widths[k] : width;
        // Points of one landing may sit together: that is what a staircase
        // turn is. Each unbroken run of landing points is one landing.
        int[]? run=null;
        if(landing!=null)
        {
            run=new int[points.Count]; int id=0;
            for(int k=0;k<points.Count;k++)
                run[k]= k<landing.Count && landing[k] ? ((k>0 && k-1<landing.Count && landing[k-1]) ? id : ++id) : 0;
        }
        float reach=width+2*RoadConstants.TerrainBlendMargin;
        float apart=surfaceOnly ? width*0.5f+RoadTerrainModifier.MaxInfluenceRadius(width) : reach;
        // Bins must be at least the largest separation compared, or a close
        // pair in non-neighbouring bins is never compared.
        float binSize=reach;
        if(surfaceOnly)
        {
            float widest=widths==null?width:System.Linq.Enumerable.Max(widths);
            binSize=Mathf.Max(reach,Mathf.Max(width,widest)*0.5f+RoadTerrainModifier.MaxInfluenceRadius(widest));
        }
        float Apart(int i,int j) => widths==null ? apart : surfaceOnly
            ? Mathf.Max(W(i)*0.5f+RoadTerrainModifier.MaxInfluenceRadius(W(j)), W(j)*0.5f+RoadTerrainModifier.MaxInfluenceRadius(W(i)))
            : (W(i)+W(j))*0.5f+2*RoadConstants.TerrainBlendMargin;
        var bins=new Dictionary<Vector2i,List<int>>();
        var distance=new float[points.Count];
        for(int i=0;i<points.Count;i++)
        {
            if(i>0) distance[i]=distance[i-1]+Vector2.Distance(points[i-1],points[i]);
            var cell=new Vector2i(Mathf.FloorToInt(points[i].x/binSize),Mathf.FloorToInt(points[i].y/binSize));
            for(int z=-1;z<=1;z++) for(int x=-1;x<=1;x++)
                if(bins.TryGetValue(new Vector2i(cell.x+x,cell.y+z),out var list))
                    foreach(int j in list)
                    {
                        if(distance[i]-distance[j]<reach*2) continue;
                        if(run!=null && run[i]!=0 && run[i]==run[j]) continue;
                        if(Vector2.Distance(points[i],points[j])<Apart(i,j) && FloatBits.Abs(heights[i]-heights[j])>0.5f)
                            return false;
                    }
            if(!bins.TryGetValue(cell,out var bucket)) bins[cell]=bucket=new List<int>();
            bucket.Add(i);
        }
        return true;
    }
}
