using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A road laid in a trench or along a ridge: over at least <see cref="MinLength"/> metres of it, the natural ground
/// <see cref="Side"/> metres out to each side is higher on both sides by more than <see cref="Depth"/> (a trench) or lower
/// on both sides by more than it (a ridge). Its sides are read straight across the road and on the two diagonals across
/// it, the worst of the three: a fill climbing a slope stands over the ground on both its diagonals while straight across
/// it the slope may still rise to one side. Never along the road, where any climb is higher ahead and lower behind. A shelf on a hillside, the ground up on one side and down on the other, is
/// neither, however deep its cut or fill; a stretch shorter than <see cref="MinLength"/> is a blip, not a defect. The one
/// test of it: the generator's re-route and staircase fallback, and what they keep, ask it.
/// </summary>
public static class RoadRidges
{
    /// <summary>How far out to each side of the road the natural ground is read, metres.</summary>
    public const float Side = 7f;
    /// <summary>How much higher (a trench) or lower (a ridge) the ground must stand on both sides, metres: a player's height
    /// (<see cref="RoadRockPolicy.PlayerHeight"/>), past which a road reads as a causeway a player cannot step off, or a cut
    /// he cannot see out of. A 4 m depth let a road ride ground 2.6 to 3.2 m under it on both sides for more than 30 m.</summary>
    public const float Depth = RoadRockPolicy.PlayerHeight;
    /// <summary>The shortest stretch that is a trench or a ridge, metres.</summary>
    public const float MinLength = 10f;
    /// <summary>A trench (the ground more than <see cref="Depth"/> over the road on both sides for <see cref="MinLength"/> or
    /// more) is one only where it is this long or longer, metres, or <see cref="TrenchMinDepth"/> deep or deeper: a shorter,
    /// shallower cut is a notch, and is built. A ridge is held to <see cref="MinLength"/> alone.</summary>
    public const float TrenchMinLength = 20f;
    /// <summary>A trench at least this deep (its <see cref="Stretch.Worst"/>), metres, is one at any length from
    /// <see cref="MinLength"/> (<see cref="TrenchMinLength"/>).</summary>
    public const float TrenchMinDepth = 4f;

    /// <summary>A biome's own ridge and trench values, one set a kind (<see cref="Of"/>): each biome's is defined with its other
    /// overrides beside the globals, RoadRules (its Ridge, read through RoadRules.For).</summary>
    public sealed class Override
    {
        private readonly Limits m_trench, m_ridge;
        public Override(Limits trench, Limits ridge) { m_trench = trench; m_ridge = ridge; }
        /// <summary>The values a stretch of <paramref name="kind"/> is judged by.</summary>
        public Limits Of(Kind kind) => kind == Kind.Trench ? m_trench : m_ridge;
    }

    /// <summary>One kind's values in a biome with an override (<see cref="Override"/>).</summary>
    public sealed class Limits
    {
        /// <summary>The depth a stretch shorter than <see cref="Long"/> is judged at, metres (instead of <see cref="RoadRidges.Depth"/>):
        /// it counts where it is deeper than this for <see cref="DeepFor"/> or more.</summary>
        public float Depth(RoadRules rules) => m_depth(rules);
        private readonly Func<RoadRules, float> m_depth;
        /// <summary>How much of a stretch must be deeper than <see cref="Depth"/>, metres; 0: any point of it.</summary>
        public readonly float DeepFor;
        /// <summary>How long a stretch must be to be judged at the global <see cref="RoadRidges.Depth"/>, metres.</summary>
        public readonly float Long;
        /// <summary>How far along the road from a viaduct's end a stretch is judged by these values, metres
        /// (<see cref="Judged"/>); null: every stretch; infinity: every stretch of a road with a viaduct of its own. A stretch
        /// further from every one is judged by <see cref="Counts(Stretch)"/>.</summary>
        public readonly float? ViaductReach;
        public Limits(float depth, float deepFor, float longLength, float? viaductReach = null)
            : this(_ => depth, deepFor, longLength, viaductReach) { }
        /// <summary>Limits whose depth is read from its owner each time (<paramref name="depth"/>: an accessor, such as the
        /// earthwork cap's, RoadRules.ShapedLimit, read from the record the stretch is judged under).</summary>
        public Limits(Func<RoadRules, float> depth, float deepFor, float longLength, float? viaductReach = null)
        { m_depth = depth; DeepFor = deepFor; Long = longLength; ViaductReach = viaductReach; }
    }

    /// <summary>The viaduct ends a road's stretches are measured from (<see cref="Limits.ViaductReach"/>): the bank ends of
    /// the road's own viaducts, its crossings (one it rides among them), and those of the viaducts already laid in the network.</summary>
    public sealed class Viaducts
    {
        public readonly IReadOnlyList<Vector2> Own, Laid;
        public Viaducts(IReadOnlyList<Vector2> own, IReadOnlyList<Vector2> laid) { Own = own; Laid = laid; }
    }

    /// <summary>Whether a stretch in a biome with an override is judged by its kind's values there (<see cref="Limits.ViaductReach"/>): with no
    /// reach, or no viaducts read (<paramref name="viaducts"/> null, the offline tools'), always; with an infinite one, where
    /// the road has a viaduct of its own; else where a viaduct's end lies within the reach of it, travelled along the road
    /// (<paramref name="along"/>, the road's points at their distance along it, as Find places its stretches): from the
    /// road's point nearest the end, plus that point's distance to the end.</summary>
    public static bool Judged(Stretch stretch, Limits biome, Viaducts? viaducts, IReadOnlyList<(Vector2 at, float along)> along)
    {
        if (biome.ViaductReach is not float reach || viaducts == null) return true;
        if (float.IsPositiveInfinity(reach)) return viaducts.Own.Count > 0;
        bool Near(IReadOnlyList<Vector2> ends)
        {
            foreach (Vector2 end in ends)
            {
                float gap = float.PositiveInfinity, at = 0f;
                foreach (var (p, a) in along)
                {
                    float d = Vector2.Distance(p, end);
                    if (d < gap) { gap = d; at = a; }
                }
                float travelled = gap + (at < stretch.From ? stretch.From - at : at > stretch.To ? at - stretch.To : 0f);
                if (travelled <= reach) return true;
            }
            return false;
        }
        return Near(viaducts.Own) || Near(viaducts.Laid);
    }

    /// <summary>Whether a stretch of <see cref="MinLength"/> or more is a trench or ridge: every ridge, and a trench
    /// <see cref="TrenchMinLength"/> long or <see cref="TrenchMinDepth"/> deep. Where no biome overrides it; a stretch in a
    /// biome that does is judged by <see cref="Counts(Stretch, Limits, IReadOnlyList{Stretch})"/>.</summary>
    public static bool Counts(Stretch stretch) => Counts(stretch.Kind, stretch.Length, stretch.Worst);

    private static bool Counts(Kind kind, float length, float worst) =>
        kind == Kind.Ridge || length >= TrenchMinLength || worst >= TrenchMinDepth;

    /// <summary>Whether a stretch of <see cref="MinLength"/> or more in a biome with an override is a trench or ridge by its
    /// kind's values there: one <see cref="Limits.Long"/> long, or one that holds a stretch of its kind deeper than
    /// <see cref="Limits.Depth"/> for <see cref="Limits.DeepFor"/> or more (<paramref name="deep"/>, the road's stretches judged
    /// so). A shorter, shallower one is built.</summary>
    public static bool Counts(Stretch stretch, Limits biome, IReadOnlyList<Stretch> deep)
    {
        if (stretch.Length >= biome.Long) return true;
        foreach (Stretch d in deep)
            if (d.Kind == stretch.Kind && d.From < stretch.To && d.To > stretch.From) return true;
        return false;
    }

    /// <summary>A stretch carries on over a gap of the road shorter than this, metres.</summary>
    public const float Link = 3f;
    /// <summary>Spacing of the points read along a road, metres: none, every planned point (about a metre apart) is read,
    /// so a stretch is measured to the metre the road stands on it (read every 2 m, its ends were placed up to a metre off
    /// either way, and a crest ridden for 11 m read as under 10).</summary>
    public const float Spacing = 0f;

    public enum Kind { Trench, Ridge }

    /// <summary>One trench or ridge: its kind, its length along the road, the most the ground stands over (a trench) or
    /// under (a ridge) the road on its lower (higher) side, and the points read on it.</summary>
    public sealed class Stretch
    {
        public Kind Kind;
        public float Length, Worst;
        public readonly List<Vector2> Points = new();
        /// <summary>Where along its road it runs, metres from the road's first point: from half way back to the reading
        /// before its first to half way on to the reading after its last.</summary>
        public float From, To;
    }

    /// <summary>The ground over the road on both sides (positive: a trench that deep) and under it on both sides (positive: a
    /// ridge that high) at <paramref name="at"/>, the road <paramref name="height"/> high and heading along
    /// <paramref name="heading"/>: the worst of straight across and the two diagonals.</summary>
    public static (float trench, float ridge) Across(Vector2 at, float height, Vector2 heading, Func<Vector2, float> ground)
    {
        Vector2 along = heading.normalized, across = new Vector2(-along.y, along.x);
        float trench = float.NegativeInfinity, ridge = float.NegativeInfinity;
        void Read(Vector2 side)
        {
            float left = ground(at + side * Side), right = ground(at - side * Side);
            trench = Mathf.Max(trench, Mathf.Min(left, right) - height);
            ridge = Mathf.Max(ridge, height - Mathf.Max(left, right));
        }
        Read(across);
        Read((across + along).normalized);
        Read((across - along).normalized);
        return (trench, ridge);
    }

    /// <summary>Allocation-free <see cref="Across"/> reading a <see cref="Func{Single, Single, Single}"/> ground directly,
    /// using <see cref="RoadStairRuns.LatticeGround"/>'s direct vertex reader when available.</summary>
    internal static (float trench, float ridge) Across(Vector2 at, float height, Vector2 heading, Func<float, float, float> ground)
    {
        Vector2 along = heading.normalized, across = new Vector2(-along.y, along.x);
        float trench = float.NegativeInfinity, ridge = float.NegativeInfinity;
        if (ground.Target is RoadStairRuns.LatticeGround lattice)
        {
            WorldGenerator world = lattice.World;
            RoadStairRuns.GroundScratch scratch = RoadStairRuns.FreshVertexReader(world);
            static void ReadLattice(Vector2 at, float height, Vector2 side, RoadStairRuns.GroundScratch scratch, WorldGenerator world, ref float trench, ref float ridge)
            {
                float dx = side.x * Side, dy = side.y * Side;
                float left = RoadStairRuns.GroundAt(scratch, at.x + dx, at.y + dy, world);
                float right = RoadStairRuns.GroundAt(scratch, at.x - dx, at.y - dy, world);
                trench = Mathf.Max(trench, Mathf.Min(left, right) - height);
                ridge = Mathf.Max(ridge, height - Mathf.Max(left, right));
            }
            ReadLattice(at, height, across, scratch, world, ref trench, ref ridge);
            ReadLattice(at, height, (across + along).normalized, scratch, world, ref trench, ref ridge);
            ReadLattice(at, height, (across - along).normalized, scratch, world, ref trench, ref ridge);
            return (trench, ridge);
        }
        static void Read(Vector2 at, float height, Vector2 side, Func<float, float, float> ground, ref float trench, ref float ridge)
        {
            float dx = side.x * Side, dy = side.y * Side;
            float left = ground(at.x + dx, at.y + dy), right = ground(at.x - dx, at.y - dy);
            trench = Mathf.Max(trench, Mathf.Min(left, right) - height);
            ridge = Mathf.Max(ridge, height - Mathf.Max(left, right));
        }
        Read(at, height, across, ground, ref trench, ref ridge);
        Read(at, height, (across + along).normalized, ground, ref trench, ref ridge);
        Read(at, height, (across - along).normalized, ground, ref trench, ref ridge);
        return (trench, ridge);
    }

    /// <summary>The trench or ridge the road builds at <paramref name="at"/>: as <see cref="Across"/>, but no deeper than its
    /// own cut or fill over the ground under it. A road at its ground along a crest or down a gully builds neither; one on fill
    /// along a crest, over its ground and both sides, builds a ridge.</summary>
    public static (float trench, float ridge) Built(Vector2 at, float height, Vector2 heading, Func<Vector2, float> ground)
    {
        float under = ground(at);
        var (trench, ridge) = Across(at, height, heading, ground);
        return (Mathf.Min(trench, under - height), Mathf.Min(ridge, height - under));
    }

    /// <summary>What one reading of a road is (the point verdict of <see cref="Find(IReadOnlyList{Vector2}, IReadOnlyList{float}, Func{Vector2, float}, float, float, bool, float?)"/>):
    /// a trench where the ground it builds over it (<paramref name="trench"/>) stands deeper than <paramref name="depth"/>
    /// (<paramref name="trenchDepth"/> where given), else a ridge where it stands higher than <paramref name="depth"/> over the
    /// ground (<paramref name="ridge"/>), else neither.</summary>
    internal static Kind? KindOf(float trench, float ridge, float depth = Depth, float? trenchDepth = null) =>
        trench > (trenchDepth ?? depth) ? Kind.Trench : ridge > depth ? Kind.Ridge : null;

    /// <summary>What the road builds at one reading (<see cref="Built"/>, judged by <see cref="KindOf"/>), its sides read only
    /// where its own cut or fill over the ground under it is deeper than the depth judged: <see cref="Built"/> is never deeper
    /// than that, so a reading nearer its ground is neither without them (<paramref name="trench"/> and <paramref name="ridge"/>
    /// then its cut and fill alone).</summary>
    internal static Kind? BuiltKind(Vector2 at, float height, Vector2 heading, Func<Vector2, float> ground, out float trench, out float ridge,
        float depth = Depth, float? trenchDepth = null)
    {
        float under = ground(at);
        trench = under - height;
        ridge = height - under;
        if (trench <= (trenchDepth ?? depth) && ridge <= depth) return null;
        var (acrossTrench, acrossRidge) = Across(at, height, heading, ground);
        trench = Mathf.Min(acrossTrench, trench);
        ridge = Mathf.Min(acrossRidge, ridge);
        return KindOf(trench, ridge, depth, trenchDepth);
    }

    /// <summary>One reading of a walk kept between the judgements that read it again (a staircase's rows, each read for every
    /// row its search tries above it): <see cref="BuiltKind"/>'s verdict from the ground it read last time where the reading
    /// is the same (the same point, height and ground generation; its sides again only for another heading). Unmanaged value
    /// type stored in a pooled slab (<see cref="StairLayout"/>) with zero per-node heap allocation or GC scanning; pure memo,
    /// bit-for-bit <see cref="BuiltKind"/>'s verdict.</summary>
    public struct Reading
    {
        private Vector2 m_at, m_heading;
        private float m_height, m_under, m_sideTrench, m_sideRidge;
        private int m_groundId;
        private byte m_flags; // 1 = hasUnder, 2 = hasSides

        internal void Clear() => m_flags = 0;

        /// <summary>Where it reads, how high, and on what ground (<paramref name="groundId"/>, the caller's ground generation:
        /// a reading made on another is read afresh).</summary>
        internal void Set(Vector2 at, float height, int groundId)
        {
            if (m_flags != 0 && at.x == m_at.x && at.y == m_at.y && height == m_height && groundId == m_groundId) return;
            m_at = at;
            m_height = height;
            m_groundId = groundId;
            m_flags = 0;
        }

        /// <summary><see cref="BuiltKind"/> at this reading. When <paramref name="ridges"/> is false (precheck on deck flights),
        /// skips side reads when the cut over ground cannot exceed the trench depth.</summary>
        internal Kind? Judge(Vector2 heading, Func<float, float, float> ground, out float trench, out float ridge,
            float depth, float? trenchDepth, bool ridges = true)
        {
            if ((m_flags & 1) == 0) { m_under = ground(m_at.x, m_at.y); m_flags = 1; }
            trench = m_under - m_height;
            ridge = m_height - m_under;
            float tDepth = trenchDepth ?? depth;
            if (trench <= tDepth && (!ridges || ridge <= depth)) return null;
            if ((m_flags & 2) == 0 || heading.x != m_heading.x || heading.y != m_heading.y)
            {
                (m_sideTrench, m_sideRidge) = Across(m_at, m_height, heading, ground);
                m_heading = heading;
                m_flags |= 2;
            }
            trench = Mathf.Min(m_sideTrench, trench);
            ridge = Mathf.Min(m_sideRidge, ridge);
            return KindOf(trench, ridge, depth, trenchDepth);
        }
    }

    /// <summary>How far apart a staircase's walk is read (<see cref="OnAWalk"/>), metres: every metre, as a road's planned points
    /// stand about a metre apart (<see cref="Spacing"/>), so a staircase's stretch is measured to the metre as a road's is.</summary>
    public const float WalkReading = 1f;

    /// <summary>How far back along a staircase's walk <see cref="OnAWalk"/> is read from the piece it judges, metres: the window a
    /// junction's stretch is read over (<see cref="JoinedReach"/> and two <see cref="Link"/>s), the longest stretch these rules
    /// need to count one, so a stretch the piece ends counts on the window as it would on the whole walk.</summary>
    public static float WalkWindow => JoinedReach + 2f * Link;

    /// <summary>
    /// The trench or ridge a staircase's walk builds, judged by the road's own rule (every
    /// staircase gets the road's trench judge, a ridge stair is refused; one owner for both, the direction a parameter): the
    /// walk (<paramref name="walk"/> at <paramref name="heights"/>, read every <see cref="WalkReading"/>) read as one road by
    /// <see cref="Find(IEnumerable{RoadSpatialGrid.PlannedPath}, Func{Vector2, float}, RoadRules, Func{Vector2, Heightmap.Biome}?)"/>
    /// (<see cref="Built"/>: no deeper than the stair's own cut, no higher than it stands over the ground under it, so one drop
    /// side is never a ridge; <see cref="Counts(Stretch)"/>, or the biome's own <see cref="Limits"/>, the Mistlands' override).
    /// The first stretch that counts, of a kind judged (<paramref name="ridges"/> false: trenches only, as for a flight off a
    /// deck, whose sides fall away by nature), holding a point <paramref name="judged"/> asks about (the search's new piece, an
    /// end way's steps); null where none does.
    /// </summary>
    internal static Stretch? OnAWalk(List<Vector2> walk, List<float> heights, Func<Vector2, float> ground, RoadRules rules,
        Func<Vector2, Heightmap.Biome>? biomeAt, bool ridges, Predicate<Vector2> judged)
    {
        float length = 0f;
        for (int i = 1; i < walk.Count; i++) length += Vector2.Distance(walk[i - 1], walk[i]);
        var plan = new RoadSpatialGrid.PlannedPath(walk, heights, new List<RoadPointDebugInfo>(), 0f, length, false);
        foreach (Stretch stretch in Find(new[] { plan }, ground, biomeAt, null, rules))
            if ((ridges || stretch.Kind == Kind.Trench) && stretch.Points.Exists(judged)) return stretch;
        return null;
    }

    private struct WalkSpan
    {
        public Kind Kind;
        public float From, To, Worst;
        public int PtStart, PtCount;
    }

    /// <summary>Reusable per-thread scratch for zero-allocation <see cref="OnAWalk"/> calls from <see cref="StairLayout"/>;
    /// cleared on island teardown (<see cref="ForgetThreadScratch"/>) and generation end.</summary>
    private sealed class WalkScratch : RoadNetworkGenerator.GenerationScratch
    {
        public WalkSpan[] Raw = new WalkSpan[16];
        public WalkSpan[] Merged = new WalkSpan[16];
        public int[] RawPts = new int[64];
        public WalkSpan[] DeepRaw = new WalkSpan[16];
        public WalkSpan[] DeepMerged = new WalkSpan[16];
        public int[] DeepPts = new int[64];
        public Vector2[] OwnPts = new Vector2[4];
        internal override void Clear()
        {
            Raw = Array.Empty<WalkSpan>();
            Merged = Array.Empty<WalkSpan>();
            RawPts = Array.Empty<int>();
            DeepRaw = Array.Empty<WalkSpan>();
            DeepMerged = Array.Empty<WalkSpan>();
            DeepPts = Array.Empty<int>();
            OwnPts = Array.Empty<Vector2>();
        }
    }

    [ThreadStatic] private static WalkScratch? t_walkScratch;
#if ROADS_TESTS
    [ThreadStatic] internal static float LastWalkFrom, LastWalkTo, LastWalkWorst;
    [ThreadStatic] internal static int LastWalkPoints;
#endif

    /// <summary>Release this worker thread's <see cref="OnAWalk"/> scratch buffers (called from <see cref="StairLayout.ForgetThreadScratch"/>).</summary>
    internal static void ForgetThreadScratch()
    {
        t_walkScratch?.Clear();
        t_walkScratch = null;
    }

    /// <summary>Zero-allocation <see cref="OnAWalk"/> over a single walk's arrays and pooled <see cref="Reading"/> slab:
    /// exact same <see cref="Find"/>, <see cref="Join"/>, <see cref="Counts"/> and biome <see cref="Limits"/> rules,
    /// returning the <see cref="Kind"/> of the first counting stretch containing any point from <paramref name="ownFrom"/>
    /// not at <paramref name="ownStart"/>, or null.</summary>
    internal static Kind? OnAWalk(Vector2[] points, float[] along, int count, Reading[] readingSlab, int[] readingIndices,
        Func<float, float, float> ground, RoadRules rules, Func<Vector2, Heightmap.Biome>? biomeAt, bool ridges,
        int ownFrom, Vector2 ownStart)
    {
        if (count < 2) return null;
        WalkScratch sc = t_walkScratch is { Released: false } existing ? existing : (t_walkScratch = new WalkScratch());
        if (sc.Raw.Length == 0)
        {
            sc.Raw = new WalkSpan[16]; sc.Merged = new WalkSpan[16]; sc.RawPts = new int[64];
            sc.DeepRaw = new WalkSpan[16]; sc.DeepMerged = new WalkSpan[16]; sc.DeepPts = new int[64];
            sc.OwnPts = new Vector2[4];
        }
        int ownCount = 0;
        for (int i = ownFrom; i < count; i++)
        {
            if ((points[i] - ownStart).sqrMagnitude < 1e-6f) continue;
            if (ownCount == sc.OwnPts.Length) Array.Resize(ref sc.OwnPts, ownCount * 2);
            sc.OwnPts[ownCount++] = points[i];
        }
        if (ownCount == 0) return null;

        int mergedCount = FindAndMergeWalk(points, along, count, readingSlab, readingIndices, ground, Depth, MinLength,
            ref sc.Raw, ref sc.RawPts, ref sc.Merged);
        bool hasDeep = false;
        float deepDepthCached = 0f, deepForCached = 0f;
        int deepMergedCount = 0;

        for (int m = 0; m < mergedCount; m++)
        {
            WalkSpan s = sc.Merged[m];
            if (!ridges && s.Kind != Kind.Trench) continue;
            bool hitsOwn = false;
            for (int k = 0; k < s.PtCount && !hitsOwn; k++)
            {
                Vector2 pt = points[sc.RawPts[s.PtStart + k]];
                for (int o = 0; o < ownCount; o++)
                    if (pt == sc.OwnPts[o]) { hitsOwn = true; break; }
            }
            if (!hitsOwn) continue;

            Limits? biome = null;
            if (biomeAt != null)
            {
                for (int k = 0; k < s.PtCount; k++)
                    if ((biome = RoadRules.For(biomeAt(points[sc.RawPts[s.PtStart + k]])).Ridge?.Of(s.Kind)) != null) break;
            }
            float len = s.To - s.From;
            bool counts;
            if (biome == null)
            {
                counts = Counts(s.Kind, len, s.Worst);
            }
            else if (len >= biome.Long)
            {
                counts = true;
            }
            else
            {
                float dDepth = biome.Depth(rules), dFor = biome.DeepFor;
                if (!hasDeep || dDepth != deepDepthCached || dFor != deepForCached)
                {
                    deepMergedCount = FindAndMergeWalk(points, along, count, readingSlab, readingIndices, ground, dDepth, dFor,
                        ref sc.DeepRaw, ref sc.DeepPts, ref sc.DeepMerged);
                    deepDepthCached = dDepth;
                    deepForCached = dFor;
                    hasDeep = true;
                }
                counts = false;
                for (int d = 0; d < deepMergedCount; d++)
                {
                    WalkSpan ds = sc.DeepMerged[d];
                    if (ds.Kind == s.Kind && ds.From < s.To && ds.To > s.From) { counts = true; break; }
                }
            }
            if (counts)
            {
#if ROADS_TESTS
                LastWalkFrom = s.From;
                LastWalkTo = s.To;
                LastWalkWorst = s.Worst;
                LastWalkPoints = s.PtCount;
#endif
                return s.Kind;
            }
        }
        return null;
    }

    /// <summary>Single-walk equivalent of <see cref="Find(IReadOnlyList{Vector2}, IReadOnlyList{float}, Func{Vector2, float}, float, float, bool, float?)"/>
    /// followed by <see cref="Join"/> into reusable arrays, preserving exact <see cref="Link"/>-gap merge boundaries.</summary>
    private static int FindAndMergeWalk(Vector2[] points, float[] along, int count, Reading[] readingSlab, int[] readingIndices,
        Func<float, float, float> ground, float depth, float minLength,
        ref WalkSpan[] raw, ref int[] rawPts, ref WalkSpan[] merged)
    {
        int rawCount = 0, ptCount = 0;
        bool hasOpen = false;
        Kind openKind = default;
        float openFrom = 0f, openTo = 0f, openWorst = 0f, lastRead = float.NegativeInfinity, previous = float.NaN, afterLast = float.NaN;
        int openPtStart = 0, openPtCount = 0;
        void CloseRaw(ref WalkSpan[] r)
        {
            float end = float.IsNaN(afterLast) ? openTo : (openTo + afterLast) / 2f;
            if (hasOpen && end - openFrom >= 0f)
            {
                if (rawCount == r.Length) Array.Resize(ref r, rawCount * 2);
                r[rawCount++] = new WalkSpan { Kind = openKind, From = openFrom, To = end, Worst = openWorst, PtStart = openPtStart, PtCount = openPtCount };
            }
            hasOpen = false;
        }
        for (int i = 0; i < count; i++)
        {
            float a = along[i];
            if (i > 0 && i < count - 1 && a - lastRead < Spacing) continue;
            lastRead = a;
            Vector2 heading = points[Mathf.Min(count - 1, i + 1)] - points[Mathf.Max(0, i - 1)];
            if (heading.sqrMagnitude < 1e-6f) continue;
            float before = previous;
            previous = a;
            Kind? kind = readingSlab[readingIndices[i]].Judge(heading, ground, out float trench, out float ridge, depth, null);
            if (hasOpen)
            {
                bool gap = a - openTo > Link;
                if (float.IsNaN(afterLast) && (kind == null || kind != openKind)) afterLast = a;
                if (kind == null ? gap : kind != openKind || gap) CloseRaw(ref raw);
            }
            if (kind == null) continue;
            if (!hasOpen)
            {
                hasOpen = true;
                openKind = kind.Value;
                openFrom = float.IsNaN(before) ? a : (before + a) / 2f;
                openWorst = 0f;
                openPtStart = ptCount;
                openPtCount = 0;
            }
            if (ptCount == rawPts.Length) Array.Resize(ref rawPts, ptCount * 2);
            rawPts[ptCount++] = i;
            openPtCount++;
            openWorst = Mathf.Max(openWorst, kind == Kind.Trench ? trench : ridge);
            openTo = a;
            afterLast = float.NaN;
        }
        CloseRaw(ref raw);

        int mergedCount = 0;
        float offset = 2f * Link;
        bool hasMerged = false;
        WalkSpan mOpen = default;
        void CloseMerged(ref WalkSpan[] m)
        {
            if (hasMerged && mOpen.To - mOpen.From >= minLength)
            {
                if (mergedCount == m.Length) Array.Resize(ref m, mergedCount * 2);
                m[mergedCount++] = mOpen;
            }
            hasMerged = false;
        }
        for (int r = 0; r < rawCount; r++)
        {
            WalkSpan run = raw[r];
            float from = offset + run.From, to = offset + run.To;
            if (hasMerged && (run.Kind != mOpen.Kind || from - mOpen.To > Link)) CloseMerged(ref merged);
            if (!hasMerged)
            {
                hasMerged = true;
                mOpen = new WalkSpan { Kind = run.Kind, From = from, To = to, Worst = run.Worst, PtStart = run.PtStart, PtCount = run.PtCount };
            }
            else
            {
                mOpen.PtCount += run.PtCount;
                mOpen.Worst = Mathf.Max(mOpen.Worst, run.Worst);
                mOpen.To = Mathf.Max(mOpen.To, to);
            }
        }
        CloseMerged(ref merged);
        return mergedCount;
    }

    /// <summary>The trenches and ridges of at least <paramref name="minLength"/> metres along one road's points and
    /// heights, deeper than <paramref name="depth"/> (a trench deeper than <paramref name="trenchDepth"/> where given);
    /// <paramref name="built"/>, only what the road builds (<see cref="Built"/>).</summary>
    public static List<Stretch> Find(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, Func<Vector2, float> ground,
        float minLength = MinLength, float depth = Depth, bool built = false, float? trenchDepth = null)
    {
        var found = new List<Stretch>();
        int n = Mathf.Min(points.Count, heights.Count);
        if (n < 2) return found;
        Stretch? open = null;
        // Each reading stands for the road half way to the readings beside it: a stretch runs from half way back to the
        // reading before its first to half way on to the reading after its last (the road's own ends where none), so a
        // ridge is measured at its length, not short by up to a reading's spacing at each end.
        float openFrom = 0f, openTo = 0f, along = 0f, lastRead = float.NegativeInfinity, previous = float.NaN, afterLast = float.NaN;
        void Close()
        {
            float end = float.IsNaN(afterLast) ? openTo : (openTo + afterLast) / 2f;
            if (open != null && end - openFrom >= minLength) { open.Length = end - openFrom; open.From = openFrom; open.To = end; found.Add(open); }
            open = null;
        }
        for (int i = 0; i < n; i++)
        {
            if (i > 0) along += Vector2.Distance(points[i - 1], points[i]);
            if (i > 0 && i < n - 1 && along - lastRead < Spacing) continue;
            lastRead = along;
            Vector2 heading = points[Mathf.Min(n - 1, i + 1)] - points[Mathf.Max(0, i - 1)];
            if (heading.sqrMagnitude < 1e-6f) continue;
            float before = previous;
            previous = along;
            // Natural draws and ridges are allowed: a
            // trench and a ridge are read as the road builds them (Built: no deeper than its own cut, no higher than its own fill,
            // over the ground it stands on), so a road at its ground down a natural gully's floor or along a natural crest is
            // neither, and only what the road cuts or raises counts.
            Kind? kind = BuiltKind(points[i], heights[i], heading, ground, out float trench, out float ridge, depth, trenchDepth);
            if (open != null)
            {
                bool gap = along - openTo > Link;
                if (float.IsNaN(afterLast) && (kind == null || kind != open.Kind)) afterLast = along;
                if (kind == null ? gap : kind != open.Kind || gap) Close();
            }
            if (kind == null) continue;
            if (open == null) { open = new Stretch { Kind = kind.Value }; openFrom = float.IsNaN(before) ? along : (before + along) / 2f; }
            open.Points.Add(points[i]);
            open.Worst = Mathf.Max(open.Worst, kind == Kind.Trench ? trench : ridge);
            openTo = along;
            afterLast = float.NaN;
        }
        Close();
        return found;
    }

    /// <summary>The trenches and ridges of a road's planned pieces (a ford painted on its bed is ground, not judged), read
    /// along the road as one: the pieces in their order, which the caller gives in travel order, each running the way the road
    /// is travelled (RoadNetworkGenerator.InTravelOrder: a way in or carried edge at the road's start comes reversed ahead of its
    /// pieces; out of order, a stretch across that joint was read as two short ones), each joined to the one before where it starts within
    /// <see cref="Link"/> of where that one ends, their stretches placed along the joined road and one carried on into the
    /// next where no more than <see cref="Link"/> of road lies between them. A stretch is measured over the road it covers,
    /// the road between two it joins counted once; a piece that does not start where the one before ends (a carried end,
    /// another leg) starts the road again, placed further along than <see cref="Link"/> so no stretch of one run overlaps one of
    /// another. A stretch with a point in a biome that overrides the rule (<paramref name="biomeAt"/>,
    /// RoadRules.For(...).Ridge of its first such point; null: no biome read) is judged by its kind's values there
    /// (<see cref="Counts(Stretch, Limits, IReadOnlyList{Stretch})"/>), every other by <see cref="Counts(Stretch)"/>.</summary>
    public static List<Stretch> Find(IEnumerable<RoadSpatialGrid.PlannedPath> plans, Func<Vector2, float> ground, RoadRules rules, Func<Vector2, Heightmap.Biome>? biomeAt = null) =>
        Find(plans, ground, biomeAt, null, rules);

    /// <summary>As <see cref="Find(IEnumerable{RoadSpatialGrid.PlannedPath}, Func{Vector2, float}, Func{Vector2, Heightmap.Biome}?)"/>,
    /// a stretch in a biome with an override judged by it only where <see cref="Judged"/> says so, from the road's
    /// <paramref name="viaducts"/> (generation's, RoadNetworkGenerator.Ridges).</summary>
    public static List<Stretch> Find(IEnumerable<RoadSpatialGrid.PlannedPath> plans, Func<Vector2, float> ground, Func<Vector2, Heightmap.Biome>? biomeAt,
        Viaducts? viaducts, RoadRules rules) =>
        FindCore(plans, ground, biomeAt, viaducts, null, rules);

    private static List<Stretch> FindCore(IEnumerable<RoadSpatialGrid.PlannedPath> plans, Func<Vector2, float> ground, Func<Vector2, Heightmap.Biome>? biomeAt,
        Viaducts? viaducts, Func<Viaducts>? getViaducts, RoadRules rules)
    {
        var pieces = plans as IReadOnlyList<RoadSpatialGrid.PlannedPath> ?? new List<RoadSpatialGrid.PlannedPath>(plans);
        var found = new List<Stretch>();
        Dictionary<(float, float), List<Stretch>>? deep = null;
        var along = viaducts != null || getViaducts != null ? new List<(Vector2, float)>() : null;
        foreach (Stretch stretch in Join(pieces, ground, Depth, MinLength, along))
        {
            Limits? biome = null;
            if (biomeAt != null)
                foreach (Vector2 p in stretch.Points)
                    if ((biome = RoadRules.For(biomeAt(p)).Ridge?.Of(stretch.Kind)) != null) break;
            if (biome != null && biome.ViaductReach.HasValue)
            {
                if (viaducts == null && getViaducts != null) viaducts = getViaducts();
                if (!Judged(stretch, biome, viaducts, along!)) biome = null;
            }
            if (biome == null) { if (Counts(stretch)) found.Add(stretch); continue; }
            List<Stretch>? deeper = null;
            if (stretch.Length < biome.Long && !(deep ??= new()).TryGetValue((biome.Depth(rules), biome.DeepFor), out deeper))
                deep[(biome.Depth(rules), biome.DeepFor)] = deeper = Join(pieces, ground, biome.Depth(rules), biome.DeepFor);
            if (Counts(stretch, biome, deeper ?? new List<Stretch>())) found.Add(stretch);
        }
        return found;
    }

    /// <summary>The roads already laid that a road meets at the ends of its runs (a junction: a run's first or last point within
    /// <see cref="Link"/> of a laid road's point; a run is its pieces as <see cref="Join"/> joins them, <see cref="Runs"/>: a road
    /// riding a laid road between two of its pieces meets it at both), each as the laid road's stored stretch from the junction
    /// out to <see cref="JoinedReach"/> along it, one per way it runs from there: a run's <see cref="Run.AtStart"/> run toward the
    /// junction (read ahead of the run), its <see cref="Run.AtEnd"/> run from it (read after). RoadSpatialGrid.JoinedAt reads
    /// them.</summary>
    public sealed class Joined
    {
        /// <summary>One run of the road's pieces (<see cref="From"/> to <see cref="To"/>, inclusive) and the laid stretches met at
        /// its two ends.</summary>
        public sealed class Run
        {
            public readonly int From, To;
            public readonly IReadOnlyList<RoadSpatialGrid.PlannedPath> AtStart, AtEnd;
            public Run(int from, int to, IReadOnlyList<RoadSpatialGrid.PlannedPath> atStart, IReadOnlyList<RoadSpatialGrid.PlannedPath> atEnd)
            { From = from; To = to; AtStart = atStart; AtEnd = atEnd; }
        }
        public readonly IReadOnlyList<Run> Runs;
        /// <summary>The pieces its runs index: the road as it is stored (RoadNetworkGenerator.OwnPieces: none of what rides the
        /// network), where the junctions are.</summary>
        public readonly IReadOnlyList<RoadSpatialGrid.PlannedPath> Pieces;
        public Joined(IReadOnlyList<Run> runs, IReadOnlyList<RoadSpatialGrid.PlannedPath> pieces) { Runs = runs; Pieces = pieces; }
        /// <summary>Every laid stretch met at a run's start, and at a run's end.</summary>
        public IReadOnlyList<RoadSpatialGrid.PlannedPath> AtStart => Runs.SelectMany(r => r.AtStart).ToList();
        public IReadOnlyList<RoadSpatialGrid.PlannedPath> AtEnd => Runs.SelectMany(r => r.AtEnd).ToList();
        public bool Any => Runs.Any(r => r.AtStart.Count > 0 || r.AtEnd.Count > 0);
    }

    /// <summary>A road's runs: its pieces as <see cref="Join"/> joins them, each a piece range (inclusive), a piece starting
    /// within <see cref="Link"/> of where the one before ends going on as that run; a piece not judged as road (a ford painted
    /// on its bed, an empty one) in none.</summary>
    public static List<(int from, int to)> Runs(IReadOnlyList<RoadSpatialGrid.PlannedPath> plans)
    {
        var runs = new List<(int, int)>();
        int from = -1;
        Vector2? lastEnd = null;
        for (int k = 0; k < plans.Count; k++)
        {
            var plan = plans[k];
            int n = Mathf.Min(plan.Points.Count, plan.Heights.Count);
            if (plan.FollowTerrain || n == 0)
            {
                if (from >= 0) runs.Add((from, k - 1));
                from = -1; lastEnd = null; continue;
            }
            if (!(lastEnd is Vector2 end && Vector2.Distance(end, plan.Points[0]) <= Link))
            {
                if (from >= 0) runs.Add((from, k - 1));
                from = k;
            }
            lastEnd = plan.Points[n - 1];
        }
        if (from >= 0) runs.Add((from, plans.Count - 1));
        return runs;
    }

    /// <summary>
    /// What a road lays at one of its pieces' ends besides its pieces, read along its line (the player sees one embankment): its junction's fill carried onto the met road's centreline (RoadJunctionFillet.For) and a
    /// staircase's start pad from the road's end onto the staircase (RoadEndRing.Pad.Line, RoadStairRuns.StartPads). Each is
    /// its owner's own points, as it lays them; <see cref="From"/> is the piece's end it goes on from, the line's first point.
    /// </summary>
    public sealed class AtEnd
    {
        public readonly Vector2 From;
        /// <summary>From <see cref="From"/> outward, away from the road.</summary>
        public readonly RoadSpatialGrid.PlannedPath Line;
        public AtEnd(Vector2 from, RoadSpatialGrid.PlannedPath line) { From = from; Line = line; }
    }

    /// <summary>
    /// A road's pieces, in their order, with what it lays at the ends of its runs (<paramref name="ends"/>, <see cref="AtEnd"/>)
    /// read as part of its line: each line after the piece a run ends with at its <see cref="AtEnd.From"/>, or reversed ahead
    /// of the piece a run starts with there (<see cref="Runs"/>: where the road goes on in another piece, it is no end). A line
    /// whose end is none of its runs' ends (a piece end on a stretch the road rides) is not read. What every ridge path reads
    /// (RoadNetworkGenerator.Ridges) and what a laid road is recorded as (RoadSpatialGrid.RecordLaid), so the judge, the
    /// junction a later road meets and the offline gate read one line.
    /// </summary>
    public static List<RoadSpatialGrid.PlannedPath> WithEnds(IReadOnlyList<RoadSpatialGrid.PlannedPath> pieces, IReadOnlyList<AtEnd>? ends)
    {
        var line = new List<RoadSpatialGrid.PlannedPath>(pieces);
        if (ends == null || ends.Count == 0 || pieces.Count == 0) return line;
        var starts = new HashSet<int>();
        var lasts = new HashSet<int>();
        foreach (var (from, to) in Runs(pieces)) { starts.Add(from); lasts.Add(to); }
        var used = new bool[ends.Count];
        RoadSpatialGrid.PlannedPath? At(Vector2 p)
        {
            for (int e = 0; e < ends.Count; e++)
                if (!used[e] && ends[e].From == p && ends[e].Line.Points.Count >= 2) { used[e] = true; return ends[e].Line; }
            return null;
        }
        line.Clear();
        for (int k = 0; k < pieces.Count; k++)
        {
            var piece = pieces[k];
            int n = Mathf.Min(piece.Points.Count, piece.Heights.Count);
            if (starts.Contains(k) && n > 0 && At(piece.Points[0]) is RoadSpatialGrid.PlannedPath before) line.Add(before.Reversed());
            line.Add(piece);
            if (lasts.Contains(k) && n > 0 && At(piece.Points[n - 1]) is RoadSpatialGrid.PlannedPath after) line.Add(after);
        }
        return line;
    }

    /// <summary>How far along a laid road from a junction its stretch is read (<see cref="Joined"/>), metres: the longest
    /// stretch these rules need to count one, <see cref="MinLength"/> for a ridge and <see cref="TrenchMinLength"/> for a
    /// trench (a biome's <see cref="Limits.Long"/> is no longer). Further along, a stretch of the laid road's own counts on
    /// it alone, and was that road's to be refused for.</summary>
    public static float JoinedReach => Mathf.Max(MinLength, TrenchMinLength);

    /// <summary>
    /// As <see cref="Find(IEnumerable{RoadSpatialGrid.PlannedPath}, Func{Vector2, float}, Func{Vector2, Heightmap.Biome}?, Viaducts?)"/>,
    /// and a trench or ridge that runs through a junction at either end of one of the road's runs (<paramref name="joined"/>, the
    /// laid roads it meets there): the run read as one line with the stretch of each road it joins, in travel order (that
    /// stretch ahead of its pieces at its start, after them at its end), through the one <see cref="Join"/>, so 8 m of the road and 5 m of the
    /// road it meets along one ridge are one ridge of 13 m (a ridge or trench through a junction is refused, or searched round,
    /// as any other). Only a stretch with points of both is added: one wholly of the
    /// road is found on its own, one wholly of the laid road was that road's; one overlapping a stretch already found (of
    /// its kind, on the road's own points) is that one. Each end is read with the run's own pieces within
    /// <see cref="JoinedReach"/> and two <see cref="Link"/>s of it: a stretch running further into the road is that long of
    /// its own, and counts on it alone; a run no longer than twice that is read whole, with each pair of stretches met at its
    /// two ends.
    /// </summary>
    public static List<Stretch> Find(IEnumerable<RoadSpatialGrid.PlannedPath> plans, Func<Vector2, float> ground, Func<Vector2, Heightmap.Biome>? biomeAt,
        Viaducts? viaducts, Joined? joined, RoadRules rules) =>
        Find(plans, ground, biomeAt, viaducts, null, joined, rules);

    internal static List<Stretch> FindLazy(IEnumerable<RoadSpatialGrid.PlannedPath> plans, Func<Vector2, float> ground, Func<Vector2, Heightmap.Biome>? biomeAt,
        Func<Viaducts> getViaducts, Joined? joined, RoadRules rules) =>
        Find(plans, ground, biomeAt, null, getViaducts, joined, rules);

    private static List<Stretch> Find(IEnumerable<RoadSpatialGrid.PlannedPath> plans, Func<Vector2, float> ground, Func<Vector2, Heightmap.Biome>? biomeAt,
        Viaducts? viaducts, Func<Viaducts>? getViaducts, Joined? joined, RoadRules rules)
    {
        var pieces = plans as IReadOnlyList<RoadSpatialGrid.PlannedPath> ?? new List<RoadSpatialGrid.PlannedPath>(plans);
        Func<Viaducts>? cachedGet = getViaducts == null ? null : () => viaducts ??= getViaducts();
        List<Stretch> found = FindCore(pieces, ground, biomeAt, viaducts, cachedGet, rules);
        if (joined == null || !joined.Any) return found;
        var laid = new HashSet<Vector2>();
        foreach (var run in joined.Runs) { foreach (var b in run.AtStart) laid.UnionWith(b.Points); foreach (var b in run.AtEnd) laid.UnionWith(b.Points); }
        float window = WalkWindow;
        void Ask(RoadSpatialGrid.PlannedPath? lead, IReadOnlyList<RoadSpatialGrid.PlannedPath> own, RoadSpatialGrid.PlannedPath? tail)
        {
            var line = new List<RoadSpatialGrid.PlannedPath>(own.Count + 2);
            if (lead != null) line.Add(lead);
            line.AddRange(own);
            if (tail != null) line.Add(tail);
            foreach (Stretch st in FindCore(line, ground, biomeAt, viaducts, cachedGet, rules))
            {
                bool ofLaid = false, ofOwn = false;
                foreach (Vector2 p in st.Points) { if (laid.Contains(p)) ofLaid = true; else ofOwn = true; }
                if (!ofLaid || !ofOwn) continue;
                if (found.Exists(f => f.Kind == st.Kind && f.Points.Exists(p => !laid.Contains(p) && st.Points.Contains(p)))) continue;
                found.Add(st);
            }
        }
        foreach (var run in joined.Runs)
        {
            if (run.AtStart.Count == 0 && run.AtEnd.Count == 0) continue;
            var own = new List<RoadSpatialGrid.PlannedPath>();
            for (int k = run.From; k <= run.To; k++) own.Add(joined.Pieces[k]);
            float length = 0f;
            foreach (var p in own) for (int i = 1; i < p.Points.Count; i++) length += Vector2.Distance(p.Points[i - 1], p.Points[i]);
            if (run.AtStart.Count > 0 && run.AtEnd.Count > 0 && length <= 2f * window)
            {
                foreach (var lead in run.AtStart) foreach (var tail in run.AtEnd) Ask(lead, own, tail);
                continue;
            }
            if (run.AtStart.Count > 0)
            {
                var head = Within(own, window, fromStart: true);
                foreach (var lead in run.AtStart) Ask(lead, head, null);
            }
            if (run.AtEnd.Count > 0)
            {
                var end = Within(own, window, fromStart: false);
                foreach (var tail in run.AtEnd) Ask(null, end, tail);
            }
        }
        return found;
    }

    /// <summary>A road's pieces within <paramref name="metres"/> along it of its start (or of its end), in their order: the
    /// piece the reach ends in cut there (PlannedPath.Slice).</summary>
    private static List<RoadSpatialGrid.PlannedPath> Within(IReadOnlyList<RoadSpatialGrid.PlannedPath> pieces, float metres, bool fromStart)
    {
        var kept = new List<RoadSpatialGrid.PlannedPath>();
        float along = 0f;
        for (int k = 0; k < pieces.Count; k++)
        {
            var plan = pieces[fromStart ? k : pieces.Count - 1 - k];
            int n = Mathf.Min(plan.Points.Count, plan.Heights.Count);
            int cut = -1;
            for (int j = 1; j < n && cut < 0; j++)
            {
                int a = fromStart ? j - 1 : n - j, b = fromStart ? j : n - j - 1;
                along += Vector2.Distance(plan.Points[a], plan.Points[b]);
                if (along >= metres) cut = j;
            }
            if (cut < 0) { if (fromStart) kept.Add(plan); else kept.Insert(0, plan); continue; }
            if (fromStart) kept.Add(plan.Slice(0, cut)); else kept.Insert(0, plan.Slice(n - 1 - cut, n - 1));
            break;
        }
        return kept;
    }

    /// <summary>The stretches of <paramref name="minLength"/> or more deeper than <paramref name="depth"/> along a road's planned
    /// pieces read as one (<see cref="Find(IEnumerable{RoadSpatialGrid.PlannedPath}, Func{Vector2, float}, Func{Vector2, Heightmap.Biome}?)"/>),
    /// before they are judged.</summary>
    private static List<Stretch> Join(IReadOnlyList<RoadSpatialGrid.PlannedPath> plans, Func<Vector2, float> ground, float depth,
        float minLength, List<(Vector2 at, float along)>? along = null)
    {
        var found = new List<Stretch>();
        Stretch? open = null;
        float offset = 0f;
        Vector2? lastEnd = null;
        void Close()
        {
            if (open != null && open.To - open.From >= minLength) { open.Length = open.To - open.From; found.Add(open); }
            open = null;
        }
        foreach (var plan in plans)
        {
            int n = Mathf.Min(plan.Points.Count, plan.Heights.Count);
            if (plan.FollowTerrain || n == 0) { Close(); lastEnd = null; continue; }
            if (lastEnd is Vector2 end && Vector2.Distance(end, plan.Points[0]) <= Link) offset += Vector2.Distance(end, plan.Points[0]);
            // A road started again (a carried end, another leg, past a deck or a ford) goes on further along than Link, so its
            // stretches never share positions with the run before it: a stretch is judged against its own run (Counts).
            else { Close(); offset += 2f * Link; }
            foreach (Stretch run in Find(plan.Points, plan.Heights, ground, minLength: 0f, depth: depth))
            {
                float from = offset + run.From, to = offset + run.To;
                if (open != null && (run.Kind != open.Kind || from - open.To > Link)) Close();
                if (open == null) { open = new Stretch { Kind = run.Kind, From = from, To = to }; }
                open.Points.AddRange(run.Points);
                open.Worst = Mathf.Max(open.Worst, run.Worst);
                open.To = Mathf.Max(open.To, to);
            }
            for (int i = 0; i < n; i++)
            {
                if (i > 0) offset += Vector2.Distance(plan.Points[i - 1], plan.Points[i]);
                along?.Add((plan.Points[i], offset));
            }
            lastEnd = plan.Points[n - 1];
        }
        Close();
        return found;
    }

    /// <summary>Metres of road in these stretches.</summary>
    public static float Metres(List<Stretch> stretches)
    {
        float metres = 0f;
        foreach (var s in stretches) metres += s.Length;
        return metres;
    }
}
