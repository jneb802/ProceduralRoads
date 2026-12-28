using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A gentle side-to-side sway put into a road's straights after the search,
/// before its bends are shaped. The meander bends the route, but the search
/// moves on an 8 m grid in a few fixed headings, so a small cost ripple never
/// bends a line inside one heading; the sway has to be laid on the road itself.
///
/// The offset across the road is layered value noise along the road's length
/// (97, 41 and 17 m waves, weighted 0.5/0.33/0.17), phased by where the road
/// starts, so no two roads sway alike and nothing repeats: a repeating
/// period is noticed. It is at most the amplitude (RoadRules.Sway) metres,
/// scaled by the biome (the meander's table: none in mountains or Mistlands; faded along the road over
/// <see cref="ShareFade"/> before a biome with less, <see cref="FadeAcrossBiomes"/>),
/// eased on climbs (full up to 0.12 grade, then down to <see cref="SlopeFloor"/>
/// of it at the road's grade cap, never to nothing), faded in over the first
/// and last 24 m, round a structure end's held foot and apron, and wherever the swayed point would be wetter than where it was (wet and lower) or inside a location. On a sidehill
/// it follows the hillside's contour instead of crossing it (<see cref="FollowContour"/>). A short swing (out and
/// back within <see cref="ShortWave"/> m: a tight wave, a short piece between two ends, a gully followed) is
/// eased to half its size, a long one kept (<see cref="EaseShortWaves"/>). The shaped road
/// then passes every check any road does; if it is refused or moves more earth, the road is
/// planned again with the sway held round the stretch at fault (<see cref="HeldAt"/>), and
/// without the sway where that fails too. Its amplitude is RoadRules.Sway; 0 is no sway.
/// </summary>
public static class RoadWiggle
{

    /// <summary>Spacing of the swayed waypoints, metres.</summary>
    public const float Spacing = 12f;
    /// <summary>Distance from each end over which the sway fades in, metres.</summary>
    public const float EndFade = 24f;
    /// <summary>Distance over which the sway fades back in after a stretch shared with another road, metres.</summary>
    public const float ShareFade = 16f;
    /// <summary>Where the road being planned keeps its plain line, on this thread: within <see cref="HoldRadius"/>
    /// of each point the sway is held, faded back in over <see cref="ShareFade"/> beyond it. Set by the planner
    /// round the stretches where a swayed plan moved more earth or was refused (RoadSpatialGrid.PlanRoadPath).</summary>
    [ThreadStatic] internal static List<Vector2>? HeldAt;
    /// <summary>Radius round a held point within which the sway is held, metres.</summary>
    public const float HoldRadius = 24f;
    /// <summary>Times a refused or earth-moving swayed plan is planned again with more of its sway held.</summary>
    public const int HoldRounds = 3;
    /// <summary>Ground grade along the road up to which the sway is at full strength; above it
    /// the sway eases down to <see cref="SlopeFloor"/> at the grade cap.</summary>
    public const float Flat = 0.12f;

    /// <summary>The share of the sway kept at the road's grade cap, and beyond it: a reduced
    /// sway on slopes instead of switching it off.
    /// Fading the sway out completely by <see cref="Flat"/> would leave roads dead
    /// straight on every steep slope (ground falling 56.0, 52.6, 50.5, 47.9 every 10 m, about
    /// 0.27 grade).</summary>
    public const float SlopeFloor = 0.4f;

    /// <summary>
    /// The share of the sway kept on ground of this grade: 1 up to <see cref="Flat"/>, then
    /// falling in a straight line to <see cref="SlopeFloor"/> at <paramref name="cap"/>, and
    /// <see cref="SlopeFloor"/> beyond it. Never zero. A cap of 0 means no cap and takes the
    /// default one.
    /// </summary>
    public static float GradeFactor(float grade, float cap)
    {
        if (cap <= 0f) cap = RoadConstants.DefaultMaxRoadGrade;
        grade = FloatBits.Abs(grade);
        if (grade <= Flat) return 1f;
        if (cap <= Flat || grade >= cap) return SlopeFloor;
        return Mathf.Lerp(1f, SlopeFloor, (grade - Flat) / (cap - Flat));
    }

    private static readonly (float wave, float weight)[] Octaves = { (97f, 0.5f), (41f, 0.33f), (17f, 0.17f) };

    /// <summary>The sway in [-1,1] at a distance along a road with this phase. The one owner of post-search sway (docs/OWNERS.md).</summary>
    internal static float Sway(float along, float phase)
    {
        float sum = 0f;
        for (int i = 0; i < Octaves.Length; i++)
            sum += Octaves[i].weight * RoadPathfinder.ValueNoise(along / Octaves[i].wave + phase * (i + 1), 17.3f * i + phase);
        // An average of octaves sits near the middle (measured: about +/-0.2
        // typical), so stretch it to use the range; the ends are clamped.
        return Mathf.Clamp((2f * sum - 1f) * Stretch, -1f, 1f);
    }

    /// <summary>How much the averaged octaves are stretched so a typical sway
    /// reaches about half the amplitude.</summary>
    public const float Stretch = 2.5f;

    /// <summary>
    /// The path, resampled every <see cref="Spacing"/> metres and swayed
    /// sideways; the ends stay where they are, and so do the waypoints in
    /// <paramref name="keep"/> (a structure end's stair foot and apron), the
    /// sway held round each as round a point in <see cref="HeldAt"/>.
    /// Where a leg of the unswayed resample cuts a corner the search kept round a location's clearance or an avoided zone
    /// (<see cref="KeepClearOfLocations"/>), the path's own waypoints along that leg are kept too (<see cref="ResampleKeeping"/>),
    /// the sway held round them as round any kept waypoint, and the path is swayed again: the sway is lost round that corner
    /// only. The path comes back untouched, not even resampled, where it is too short to sway or where a blocked leg has no
    /// waypoint of the path along it (the search's own line is blocked there). Where no point of it may sway (every hold none:
    /// the biome's meander none, as in the Mistlands, or shared road all along) it is still resampled as before, its offsets
    /// none (<see cref="Outcome.ResampledNothingSwayed"/>). <see cref="LastOutcome"/> says which.
    /// The one owner of post-search sway (docs/OWNERS.md).
    /// </summary>
    public static List<Vector2> Apply(List<Vector2> path, Func<Vector2, float> ground, Func<Vector2, bool> wet,
        Func<Vector2, Heightmap.Biome> biome, float width, float amplitude, Func<Vector2, bool>? onRoad = null, List<Vector2>? keep = null,
        RoadLocationProtection.Targets locations = default)
    {
        LastOutcome = Outcome.None;
        if (!(amplitude > 0f) || path.Count < 2) return path;
        List<Vector2>? keeping = keep;
        // Each round keeps at least one more waypoint of the path, so this ends.
        for (bool roundCorner = false; ; roundCorner = true)
        {
            var swayed = SwayOnce(path, ground, wet, biome, width, amplitude, onRoad, keeping, locations, out var even, out int blocked, out Outcome early, out bool anySway);
            if (swayed != null)
            {
                LastOutcome = !anySway ? Outcome.ResampledNothingSwayed : roundCorner ? Outcome.SwayedRoundCorner : Outcome.Swayed;
                return swayed;
            }
            if (blocked < 0)
            {
                LastOutcome = roundCorner ? Outcome.DroppedByKeepClear : early;
                return path;
            }
            var more = WaypointsAlong(path, even, blocked);
            if (keeping != null) more.RemoveAll(keeping.Contains);
            if (more.Count == 0) { LastOutcome = Outcome.DroppedByKeepClear; return path; }
            keeping = keeping != null ? new List<Vector2>(keeping) : new List<Vector2>();
            keeping.AddRange(more);
        }
    }

    /// <summary>What the last <see cref="Apply"/> on this thread did with its path (RoadSpatialGrid.PlanRoadPath counts the
    /// swayed plans by it).</summary>
    internal enum Outcome
    {
        /// <summary>Not swayed: the sway is off, or the path has one point.</summary>
        None,
        /// <summary>Swayed.</summary>
        Swayed,
        /// <summary>Swayed, the sway held round corners of the path a resampled leg cut into a location's clearance.</summary>
        SwayedRoundCorner,
        /// <summary>Resampled, nothing swayed: no point of the path may sway (every hold none), so the line is the resample, or
        /// the resample with the corners a leg cut kept. Not counted as a kept sway.</summary>
        ResampledNothingSwayed,
        /// <summary>Too short to sway: the path comes back as it was.</summary>
        TooShort,
        /// <summary>The sway dropped to keep the line clear of a location (<see cref="KeepClearOfLocations"/>): the path comes
        /// back as it was.</summary>
        DroppedByKeepClear,
    }
    /// <summary>What the last <see cref="Apply"/> on this thread did.</summary>
    [ThreadStatic] internal static Outcome LastOutcome;

    /// <summary>One sway of <paramref name="path"/>, its waypoints in <paramref name="keep"/> kept: the swayed line; or null,
    /// with the reason in <paramref name="early"/> (too short) and -1 in <paramref name="blocked"/>, or with
    /// the leg of the unswayed resample <paramref name="even"/> that still comes into a location's clearance in
    /// <paramref name="blocked"/>.</summary>
    private static List<Vector2>? SwayOnce(List<Vector2> path, Func<Vector2, float> ground, Func<Vector2, bool> wet,
        Func<Vector2, Heightmap.Biome> biome, float width, float amplitude, Func<Vector2, bool>? onRoad, List<Vector2>? keep,
        RoadLocationProtection.Targets locations, out List<Vector2> even, out int blocked, out Outcome early, out bool anySway)
    {
        blocked = -1;
        anySway = false;
        early = Outcome.TooShort;
        even = keep != null && keep.Count > 0 ? ResampleKeeping(path, Spacing, keep) : Resample(path, Spacing);
        var points = even;
        if (points.Count < 4) return null;
        float total = (points.Count - 1) * Spacing;
        if (total < 2f * EndFade + Spacing) return null;
        // Phase from where the road starts: deterministic, and different per road.
        float seed = path[0].x * 0.0137f + path[0].y * 0.0291f;
        float phase = seed - 97f * Mathf.Floor(seed / 97f);
        // No sway where the road runs on or beside a road already built, faded
        // back in over ShareFade: a road that shares another's line must stay
        // on it, not sway beside it, or corners are drawn twice. Nor round a
        // spot the sway is held at (HeldAt).
        List<Vector2>? held = HeldAt;
        static bool Near(List<Vector2>? spots, Vector2 p)
        {
            if (spots == null) return false;
            const float r2 = HoldRadius * HoldRadius;
            for (int i = 0; i < spots.Count; i++)
                if ((spots[i] - p).sqrMagnitude <= r2) return true;
            return false;
        }
        bool Still(Vector2 p) => (onRoad != null && onRoad(p)) || Near(held, p) || Near(keep, p);
        var shareFade = new float[points.Count];
        {
            int since = int.MaxValue / 2;
            for (int i = 0; i < points.Count; i++)
            {
                since = Still(points[i]) ? 0 : since + 1;
                shareFade[i] = Mathf.Clamp01(since * Spacing / ShareFade);
            }
            since = int.MaxValue / 2;
            for (int i = points.Count - 1; i >= 0; i--)
            {
                since = Still(points[i]) ? 0 : since + 1;
                shareFade[i] = Mathf.Min(shareFade[i], Mathf.Clamp01(since * Spacing / ShareFade));
            }
        }
        int n = points.Count;
        var meander = new float[n];
        for (int i = 0; i < n; i++) meander[i] = RoadRules.For(biome(points[i])).Meander;
        FadeAcrossBiomes(meander, Spacing);
        var hold = new float[n];
        for (int i = 1; i < n - 1; i++)
        {
            float along = i * Spacing;
            hold[i] = Mathf.Clamp01(Mathf.Min(along, total - along) / EndFade) * meander[i] * shareFade[i];
        }
        for (int i = 1; i < n - 1; i++) if (hold[i] > 0f) { anySway = true; break; }
        // Where no point may sway (the biome's meander none, as in the Mistlands, or shared road all along) every offset is none:
        // the path still comes back resampled, as before, and is judged as a swayed line is.
        var across = new Vector2[n];
        var offset = new float[n];
        var cross = new float[n];
        for (int i = 1; i < n - 1; i++)
        {
            Vector2 p = points[i];
            Vector2 tangent = (points[i + 1] - points[i - 1]).normalized;
            across[i] = new Vector2(-tangent.y, tangent.x);
            float along = i * Spacing;
            float grade = FloatBits.Abs(ground(points[i + 1]) - ground(points[i - 1])) / (2f * Spacing);
            offset[i] = amplitude * hold[i] * GradeFactor(grade, RoadGrade.Configured) * Sway(along, phase);
            cross[i] = (ground(p + across[i] * CrossProbe) - ground(p - across[i] * CrossProbe)) / (2f * CrossProbe);
        }
        FollowContour(points, across, offset, hold, cross, ground, amplitude);
        EaseShortWaves(offset, Spacing);
        var result = new List<Vector2>(n) { points[0] };
        for (int i = 1; i < n - 1; i++)
        {
            Vector2 p = points[i], q = p + across[i] * offset[i];
            // Never onto wetter ground: a point may move onto wet ground only as dry as where it was or drier (a waded swamp
            // point onto shallower water or a bank), never from dry ground into water.
            if (hold[i] > 0f && wet(q) && !(wet(p) && ground(q) >= ground(p))) q = p;
            // Never onto a cell a structure of the network closes to every road (a flight no road climbed, a viaduct's deck),
            // as the search and the network snap keep the road off it (RoadPathfinder.ClosedToARoad).
            if (hold[i] > 0f && RoadPathfinder.ClosedToARoad(q)) q = p;
            result.Add(q);
        }
        result.Add(points[n - 1]);
        return KeepClearOfLocations(result, points, path, width, out blocked, locations);
    }

    /// <summary>The waypoints of <paramref name="path"/> its resample <paramref name="even"/> (every point of which lies on
    /// the path, in order) passes between its points <paramref name="leg"/> - 1 and <paramref name="leg"/>: the corners that
    /// leg cuts. None where the leg runs along one stretch of the path.</summary>
    internal static List<Vector2> WaypointsAlong(List<Vector2> path, List<Vector2> even, int leg)
    {
        // The stretch of the path each resampled point lies on, walked in order; a point at a waypoint is on the stretch
        // before it. Resampled points are interpolated, so "on" is within a centimetre.
        int stretch = 0;
        int On(Vector2 p)
        {
            for (int j = stretch; j < path.Count - 1; j++)
            {
                Vector2 a = path[j], ab = path[j + 1] - a;
                float l2 = ab.sqrMagnitude;
                float t = l2 > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / l2) : 0f;
                if ((a + ab * t - p).sqrMagnitude <= 1e-4f) return stretch = j;
            }
            return stretch;
        }
        int from = 0;
        for (int i = 0; i < leg; i++) from = On(even[i]);
        int to = On(even[leg]);
        var corners = new List<Vector2>();
        for (int j = from + 1; j <= to; j++) corners.Add(path[j]);
        return corners;
    }

    /// <summary>
    /// The sway's biome factor (<see cref="RoadRules.For"/>'s <see cref="RoadRules.Meander"/> at each resampled point,
    /// <paramref name="spacing"/> apart) faded along the road where it changes: each point keeps at most its neighbour's
    /// factor plus the share of <see cref="ShareFade"/> between them, so the factor falls to a biome's lower value over
    /// <see cref="ShareFade"/> before its border, as the sway fades back after a shared stretch. Only ever lowered: a point
    /// never sways more than its own biome lets it, and a road swaying into a biome with less (the Mountains, the Mistlands)
    /// does not jog sideways by its whole offset within one resample step.
    /// </summary>
    internal static void FadeAcrossBiomes(float[] meander, float spacing)
    {
        float step = spacing / ShareFade;
        for (int i = 1; i < meander.Length; i++) meander[i] = Mathf.Min(meander[i], meander[i - 1] + step);
        for (int i = meander.Length - 2; i >= 0; i--) meander[i] = Mathf.Min(meander[i], meander[i + 1] + step);
    }

    /// <summary>
    /// The swayed line held to the location clearance the final road is checked against
    /// (<see cref="RoadLocationProtection.BlocksRoad"/>, the road's width and its planned ends): the sway is taken back at
    /// both ends of each leg that would come into a location's clearance, until none does. A leg that still does runs between
    /// resampled points of the unswayed line, which cut a corner the search kept round a location: null then, with that leg
    /// in <paramref name="blocked"/> (-1 otherwise), and <see cref="Apply"/> keeps the path's own waypoints along it and sways
    /// again. Every leg is checked, not only the sideways step from each point, so no swayed leg is refused at the final
    /// check. A leg that enters a zone the network goes round
    /// (<see cref="NetworkCutoff.AvoidsSegment"/>, the search's own rule) is taken back alike, and so is a leg through a cell a
    /// structure of the network closes to every road (<see cref="RoadPathfinder.ClosedToARoadBetween"/>, as the search keeps it).
    /// </summary>
    internal static List<Vector2>? KeepClearOfLocations(List<Vector2> swayed, List<Vector2> even, List<Vector2> path, float width,
        out int blocked, RoadLocationProtection.Targets locations = default)
    {
        blocked = -1;
        Vector2 start = path[0], end = path[path.Count - 1];
        for (int round = 0; round <= swayed.Count; round++)
        {
            bool changed = false;
            for (int i = 1; i < swayed.Count; i++)
            {
                if (!NetworkGround.BlocksRoad(swayed[i - 1], swayed[i], width, start, end, locations)
                    && !RoadPathfinder.ClosedToARoadBetween(swayed[i - 1], swayed[i])) continue;
                if (swayed[i - 1] != even[i - 1]) { swayed[i - 1] = even[i - 1]; changed = true; }
                if (swayed[i] != even[i]) { swayed[i] = even[i]; changed = true; }
                if (!changed) { blocked = i; return null; }
            }
            if (!changed) return swayed;
        }
        return swayed;
    }

    /// <summary>Length of a swing, metres (from where the road leaves its plain line to where it is back on it), at
    /// or under which the swing is eased to <see cref="ShortWaveShare"/> of its size.</summary>
    public const float ShortWave = 40f;
    /// <summary>Length of a swing, metres, from which it keeps its full size; eased smoothly between.</summary>
    public const float LongWave = 80f;
    /// <summary>The share of a short swing's size kept, as set (RoadRules.ShortWaveShare, the config's; tests vary it); 1 is every swing at full size.</summary>
    internal static float ShortWaveShare => RoadRules.Ambient.ShortWaveShare;

    /// <summary>The share of its size a swing this long keeps: <see cref="ShortWaveShare"/> up to
    /// <see cref="ShortWave"/>, all of it from <see cref="LongWave"/>, a smoothstep between.</summary>
    public static float WaveShare(float length)
    {
        float t = Mathf.Clamp01((length - ShortWave) / (LongWave - ShortWave));
        return Mathf.Lerp(ShortWaveShare, 1f, t * t * (3f - 2f * t));
    }

    /// <summary>
    /// In game (1474,2574 in the Plains), short sections of the swayed roads were a bit too wavy: the
    /// sway is kept, its amplitude about halved. There the road swung 5-9 m out
    /// and back every 25 m or so, kept level along a sidehill: a full-size swing with no room to make it. Each swing of
    /// the sway (a run of <paramref name="offset"/> on one side of the plain line, from where it leaves the line to where
    /// it is back, the zero crossings read between waypoints <paramref name="spacing"/> apart) is scaled as a whole by
    /// <see cref="WaveShare"/> of its length, so the line stays continuous and the noise keeps its shape (no period).
    /// A swing is short wherever it comes from: the noise's short waves, a short piece whose two end fades squeeze one
    /// swing, a stretch between shared road or held points, or the contour round a spur or gully. Swings of
    /// <see cref="LongWave"/> and more, most of a long road's sway, are unchanged.
    /// </summary>
    internal static void EaseShortWaves(float[] offset, float spacing)
    {
        static float Zero(float p, float q) => p / (p - q);
        int n = offset.Length;
        for (int i = 0; i < n;)
        {
            if (offset[i] == 0f) { i++; continue; }
            int a = i;
            bool positive = offset[i] > 0f;
            while (i < n && offset[i] != 0f && offset[i] > 0f == positive) i++;
            int b = i - 1;
            float from = a == 0 ? 0f : (a - 1 + Zero(offset[a - 1], offset[a])) * spacing;
            float to = b == n - 1 ? b * spacing : (b + Zero(offset[b], offset[b + 1])) * spacing;
            float share = WaveShare(to - from);
            for (int k = a; k <= b; k++) offset[k] *= share;
        }
    }

    /// <summary>Half the width over which the ground's fall across the road is read, metres.</summary>
    public const float CrossProbe = 4f;
    /// <summary>Fall across the road below which the sway is left as it is.</summary>
    public const float SidehillFrom = 0.05f;
    /// <summary>Fall across the road from which the sway follows the contour fully.</summary>
    public const float SidehillFull = 0.15f;
    /// <summary>Half-width of the window, in swayed points, over which the ground along the
    /// swayed line is smoothed to find its contour (3 points, 36 m each side).</summary>
    public const int ContourWindow = 3;

    /// <summary>How far the sway follows the contour on ground falling this much across the road:
    /// 0 up to <see cref="SidehillFrom"/>, 1 from <see cref="SidehillFull"/>.</summary>
    public static float SidehillShare(float crossFall)
    {
        float t = Mathf.Clamp01((FloatBits.Abs(crossFall) - SidehillFrom) / (SidehillFull - SidehillFrom));
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// On a sidehill a sideways step is a step up or down the hill, so a sway laid across the
    /// slope gives the swayed line's ground a bump each bend, which the grade limiter cuts or
    /// fills. There each swayed point is moved along the fall line onto the height of the
    /// swayed line's ground smoothed over <see cref="ContourWindow"/> points: the long waves
    /// stay (the smoothed line rises and falls with them), the short ones turn into following
    /// the hillside, out round each spur and in along each gully. Within the amplitude; nothing
    /// moves where the sway is held (the ends, shared road, biomes without sway); on ground
    /// falling less than <see cref="SidehillFrom"/> across the road the sway is unchanged.
    /// </summary>
    internal static void FollowContour(List<Vector2> even, Vector2[] across, float[] offset, float[] hold, float[] cross,
        Func<Vector2, float> ground, float amplitude)
    {
        int n = even.Count;
        var swayed = new float[n];
        var smooth = new float[n];
        for (int pass = 0; pass < 3; pass++)
        {
            for (int i = 0; i < n; i++) swayed[i] = ground(even[i] + across[i] * offset[i]);
            for (int i = 0; i < n; i++)
            {
                float sum = 0f, weights = 0f;
                for (int k = -ContourWindow; k <= ContourWindow; k++)
                {
                    int j = i + k;
                    if (j < 0 || j >= n) continue;
                    float w = ContourWindow + 1 - FloatBits.Abs(k);
                    sum += w * swayed[j]; weights += w;
                }
                smooth[i] = sum / weights;
            }
            for (int i = 1; i < n - 1; i++)
            {
                float share = SidehillShare(cross[i]) * hold[i];
                if (share <= 0f) continue;
                float step = (smooth[i] - swayed[i]) / cross[i];
                offset[i] = Mathf.Clamp(offset[i] + share * step, -amplitude * hold[i], amplitude * hold[i]);
            }
        }
    }

    internal static List<Vector2> Resample(List<Vector2> path, float spacing)
    {
        var result = new List<Vector2> { path[0] };
        float carry = 0f;
        for (int i = 1; i < path.Count; i++)
        {
            Vector2 a = path[i - 1], b = path[i];
            float len = Vector2.Distance(a, b), t = spacing - carry;
            while (t <= len) { result.Add(a + (b - a) * (t / len)); t += spacing; }
            carry = len - (t - spacing);
        }
        Vector2 last = path[path.Count - 1];
        float tail = Vector2.Distance(result[result.Count - 1], last);
        if ((result.Count == 1 && tail > 1e-4f) || tail > spacing * 0.25f) result.Add(last);
        else if (result.Count > 1) result[result.Count - 1] = last;
        return result;
    }

    /// <summary>
    /// <see cref="Resample"/>, but every waypoint of the path in <paramref name="keep"/> is kept where it is: the
    /// path is resampled between them.
    /// </summary>
    internal static List<Vector2> ResampleKeeping(List<Vector2> path, float spacing, List<Vector2> keep)
    {
        var result = new List<Vector2>();
        int from = 0;
        for (int i = 1; i < path.Count; i++)
        {
            if (i < path.Count - 1 && !keep.Contains(path[i])) continue;
            var part = Resample(path.GetRange(from, i - from + 1), spacing);
            if (result.Count > 0) part.RemoveAt(0);
            result.AddRange(part);
            from = i;
        }
        return result;
    }

    /// <summary>Earthwork a swayed plan may add to its deepest cut or fill, metres.</summary>
    public const float EarthSlack = 0.5f;

    /// <summary>The plain plan's earthwork, as the sway's comparison reads it: <see cref="RoadNetworkGenerator.EarthworkAcross"/>
    /// against the shaped limit (<see cref="RoadRules.ShapedLimit"/> (the record passed)). Measured once per plain plan and compared
    /// with each swayed plan planned against it (<see cref="NoMoreEarth"/>, <see cref="MoreEarthAt"/>).</summary>
    internal static RoadNetworkGenerator.Earthwork EarthOf(RoadSpatialGrid.PlannedPath plan, Func<Vector2, float> ground, RoadRules rules) =>
        RoadNetworkGenerator.EarthworkAcross(plan, ground, rules.ShapedLimit);

    /// <summary>
    /// The points of a swayed plan that move more earth than the plain plan (<paramref name="plain"/>, <see cref="EarthOf"/>)
    /// allows: past its deepest cut or fill by more than <see cref="EarthSlack"/>, or past the earthwork cap
    /// (<see cref="RoadRules.ShapedLimit"/> (the record passed)) where the plain one is not, anywhere across the road's width
    /// (<see cref="RoadNetworkGenerator.EarthworkAcross"/>); at least <see cref="HoldRadius"/> apart: where its sway is to be held.
    /// </summary>
    internal static List<Vector2> MoreEarthAt(RoadSpatialGrid.PlannedPath swayed, RoadNetworkGenerator.Earthwork plain, Func<Vector2, float> ground, RoadRules rules)
    {
        float deepest = plain.Worst;
        float allowed = Mathf.Min(deepest + EarthSlack, Mathf.Max(deepest, rules.ShapedLimit));
        var spots = new List<Vector2>();
        RoadNetworkGenerator.EarthworkAcross(swayed, ground, allowed, p =>
        {
            if (spots.Count == 0 || (spots[spots.Count - 1] - p).sqrMagnitude >= HoldRadius * HoldRadius) spots.Add(p);
        });
        return spots;
    }

    /// <summary>
    /// Points every <see cref="HoldRadius"/> along one half of a path (the first, or the second), which hold the
    /// sway over that half: for a swayed plan refused where nothing says where.
    /// </summary>
    public static List<Vector2> HalfOf(List<Vector2> path, bool second)
    {
        var even = Resample(path, HoldRadius);
        int mid = even.Count / 2;
        return second ? even.GetRange(mid, even.Count - mid) : even.GetRange(0, mid + 1);
    }

    /// <summary>Whether holding the sway at <paramref name="next"/> holds nothing <paramref name="held"/> did not: no point, or
    /// every point already held. Planned again it would be the same sway (RoadSpatialGrid.PlanRoadPath's hold rounds). By the
    /// points, not by how many: on a line with an odd count of <see cref="HalfOf"/>'s points both halves hold as many, and the
    /// second half was never tried.</summary>
    internal static bool HoldsNothingNew(List<Vector2> next, List<Vector2>? held) =>
        next.Count == 0 || (held != null && next.TrueForAll(held.Contains));

    /// <summary><see cref="NoMoreEarth(RoadSpatialGrid.PlannedPath, RoadNetworkGenerator.Earthwork, Func{Vector2, float})"/> of a whole
    /// road: the swayed road's pieces against the plain road's, its deepest cut or fill within the slack of the plain road's
    /// deepest and no more of it past the cap.</summary>
    internal static bool NoMoreEarth(IList<RoadSpatialGrid.PlannedPath> swayed, IList<RoadSpatialGrid.PlannedPath> plain, Func<Vector2, float> ground, RoadRules rules)
    {
        static (float worst, int past) Of(IList<RoadSpatialGrid.PlannedPath> plans, Func<Vector2, float> ground, RoadRules rules)
        {
            float worst = 0f; int past = 0;
            foreach (var p in plans) { var e = EarthOf(p, ground, rules); worst = Mathf.Max(worst, e.Worst); past += e.Past; }
            return (worst, past);
        }
        var s = Of(swayed, ground, rules);
        var p0 = Of(plain, ground, rules);
        return s.worst <= p0.worst + EarthSlack && s.past <= p0.past;
    }

    /// <summary>
    /// The swayed road moves no more earth than the plain one (<paramref name="plain"/>, <see cref="EarthOf"/>), both measured
    /// as every road's earthwork is, across the road's width (<see cref="RoadNetworkGenerator.EarthworkAcross"/>): its deepest
    /// cut or fill is within <see cref="EarthSlack"/> of the plain one's, and it has no more points past the shaped limit
    /// (<see cref="RoadRules.ShapedLimit"/> (the record passed)). The deepest sample and a count of points, not a volume.
    /// </summary>
    internal static bool NoMoreEarth(RoadSpatialGrid.PlannedPath swayed, RoadNetworkGenerator.Earthwork plain, Func<Vector2, float> ground, RoadRules rules)
    {
        RoadNetworkGenerator.Earthwork s = EarthOf(swayed, ground, rules);
        return s.Worst <= plain.Worst + EarthSlack && s.Past <= plain.Past;
    }
}
