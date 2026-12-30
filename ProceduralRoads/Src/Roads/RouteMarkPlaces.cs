using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Where along a surveyed route its markers stand (RouteMarks): the dots' indices, pure. The dots lie in the order the route is
/// walked, and distances are measured along them; where the route does not run on to a dot (<see cref="PreviewDot.Apart"/>) another
/// stretch starts, with markers at its own two ends.</summary>
internal static class RouteMarkPlaces
{
    /// <summary>The route's length along its dots, metres.</summary>
    internal static float Length(IReadOnlyList<PreviewDot> dots) => dots.Count == 0 ? 0f : Along(dots)[dots.Count - 1];

    /// <summary>Whether the route runs from dot <paramref name="from"/> to the later <paramref name="to"/>.</summary>
    internal static bool Joined(IReadOnlyList<PreviewDot> dots, int from, int to)
    {
        for (int i = from + 1; i <= to; i++) if (dots[i].Apart) return false;
        return true;
    }

    /// <summary>How far along the route each dot is, metres.</summary>
    private static float[] Along(IReadOnlyList<PreviewDot> dots)
    {
        var along = new float[dots.Count];
        for (int i = 1; i < along.Length; i++)
            along[i] = along[i - 1] + (dots[i].Apart ? 0f : Vector3.Distance(dots[i - 1].Position, dots[i].Position));
        return along;
    }

    /// <summary>The route's stretches, first and last dot.</summary>
    private static List<(int first, int last)> Stretches(IReadOnlyList<PreviewDot> dots)
    {
        var stretches = new List<(int, int)>();
        for (int first = 0, i = 1; i <= dots.Count; i++)
            if (i == dots.Count || dots[i].Apart) { stretches.Add((first, i - 1)); first = i; }
        if (dots.Count == 0) stretches.Clear();
        return stretches;
    }

    /// <summary>Adds dots about <paramref name="spacing"/> metres apart from <paramref name="first"/> to <paramref name="last"/>, both among them.</summary>
    private static void AddBetween(List<int> at, float[] along, int first, int last, float spacing)
    {
        void Add(int i) { if (at.Count == 0 || at[at.Count - 1] < i) at.Add(i); }
        float length = along[last] - along[first];
        int gaps = Math.Max(1, (int)Math.Round(length / spacing));
        Add(first);
        for (int k = 1, i = first; k < gaps; k++)
        {
            float to = along[first] + length * k / gaps;
            while (i < last && along[i + 1] <= to) i++;
            Add(i < last && along[i + 1] - to < to - along[i] ? i + 1 : i);
        }
        Add(last);
    }

    private static bool OnStairs(PreviewDot dot) => dot.Stand is PreviewDotStand.Stairs or PreviewDotStand.StairCorner;

    /// <summary>Whether a post belongs at this very dot: a corner of a staircase, or an end of a bridge.</summary>
    internal static bool Fixed(IReadOnlyList<PreviewDot> dots, int i) => dots[i].Stand == PreviewDotStand.StairCorner || EndsBridge(dots, i);

    /// <summary>Whether a bridge ends at this very dot. Its post stands alone: no other that is not <see cref="Fixed"/> is nearer than <see cref="OffBridge"/>.</summary>
    internal static bool EndsBridge(IReadOnlyList<PreviewDot> dots, int i)
    {
        bool Deck(int k) => k >= 0 && k < dots.Count && dots[k].Stand == PreviewDotStand.Deck;
        return Deck(i) && (dots[i].Apart || !Deck(i - 1) || !Deck(i + 1) || dots[i + 1].Apart);
    }

    /// <summary>How near a bridge's end no post stands that need not be there, metres, as they stand: a deck may begin a little off where the road along it does.</summary>
    internal const float OffBridge = 3f;

    /// <summary>Dots about <paramref name="spacing"/> metres apart, each stretch's first and last among them, every corner point of a staircase and
    /// both ends of a bridge, one where two are at one place, and none beside a bridge's end; on the staircase between those, about <paramref name="onStairs"/> apart, and on the
    /// bridge none.</summary>
    internal static List<int> Every(IReadOnlyList<PreviewDot> dots, float spacing, float onStairs)
    {
        var at = new List<int>();
        float[] along = Along(dots);
        foreach (var (first, last) in Stretches(dots))
        {
            var fixedAt = new List<int> { first };
            int start = at.Count;
            for (int i = first + 1; i <= last; i++)
            {
                bool own = Fixed(dots, i);
                if (!own && i != last) continue;
                int before = fixedAt[fixedAt.Count - 1];
                if (along[i] - along[before] >= OnePlace) { fixedAt.Add(i); continue; }
                // One place: a staircase's corner rather than a bridge's end, and either rather than a road's.
                if (own && (!Fixed(dots, before) || dots[i].Stand == PreviewDotStand.StairCorner && dots[before].Stand != PreviewDotStand.StairCorner)) fixedAt[fixedAt.Count - 1] = i;
            }
            if (fixedAt.Count == 1 && fixedAt[0] < last) fixedAt.Add(last);
            for (int k = 1; k < fixedAt.Count; k++)
            {
                int from = fixedAt[k - 1], to = fixedAt[k];
                bool stairs = to > from, deck = stairs;
                for (int i = from; i <= to; i++) (stairs, deck) = (stairs && OnStairs(dots[i]), deck && (dots[i].Stand == PreviewDotStand.Deck || i == from || i == to));
                AddBetween(at, along, from, to, stairs ? onStairs : deck && to > from + 1 ? float.PositiveInfinity : spacing);
            }
            if (fixedAt.Count == 1) at.Add(first);
            for (int k = at.Count - 1; k >= start; k--)
                if (!Fixed(dots, at[k]) && (k > start && BesideBridge(at[k - 1], at[k]) || k + 1 < at.Count && BesideBridge(at[k + 1], at[k]))) at.RemoveAt(k);
        }
        return at;

        bool BesideBridge(int end, int i)
        {
            Vector3 off = dots[i].Position - dots[end].Position;
            return EndsBridge(dots, end) && off.x * off.x + off.z * off.z < OffBridge * OffBridge;
        }
    }

    private const float OnePlace = 1f;

    // ---- Where the route changes kind ----

    /// <summary>A post at which the route goes over from one kind to another; null before it where the rope starts there, and after it where it ends.</summary>
    internal readonly record struct Change(int Post, PreviewDotKind? Before, PreviewDotKind? After);

    /// <summary>The <paramref name="posts"/> of a rope at which the route along <paramref name="dots"/> starts, changes kind and ends: the nearest to each, along the route.
    /// Road and earthwork shorter than <paramref name="shortest"/> metres count as what is before them, or at a stretch's start as what comes after; a bridge and
    /// a staircase always count. Several changes nearest to one post are one, from the first's kind to the last's, or none where that is the same.</summary>
    internal static List<Change> Changes(IReadOnlyList<PreviewDot> dots, IReadOnlyList<RouteLine.Post> posts, float shortest)
    {
        var changes = new List<Change>();
        float[] along = Along(dots);
        float Metres(float dot)
        {
            int i = Math.Min((int)dot, along.Length - 1);
            return Mathf.Lerp(along[i], along[Math.Min(i + 1, along.Length - 1)], dot - i);
        }
        // Between a structure and the road before or after it, where the structure ends.
        float At(int i) => dots[i].Stand != PreviewDotStand.Ground ? along[i] : dots[i - 1].Stand != PreviewDotStand.Ground ? along[i - 1] : (along[i - 1] + along[i]) / 2f;
        foreach (var (first, last) in Stretches(dots))
        {
            PreviewDotKind? before = null;
            for (int from = first, next; from <= last; from = next)
            {
                PreviewDotKind kind = dots[from].Kind;
                next = from + 1;
                while (next <= last && dots[next].Kind == kind) next++;
                float start = from == first ? along[first] : At(from), end = next > last ? along[last] : At(next);
                if (kind == before || (kind is PreviewDotKind.Standard or PreviewDotKind.HeavyEarthwork && end - start < shortest)) continue;
                Add(before == null ? along[first] : start, before, kind);
                before = kind;
            }
            // Of nothing but short parts it is what it starts as.
            if (before == null) Add(along[first], null, before = dots[first].Kind);
            Add(along[last], before, null);

            void Add(float metres, PreviewDotKind? was, PreviewDotKind? kind)
            {
                int near = -1;
                for (int k = 0; k < posts.Count; k++)
                    if (posts[k].Dot >= first && posts[k].Dot <= last && (near < 0 || Mathf.Abs(Metres(posts[k].Dot) - metres) < Mathf.Abs(Metres(posts[near].Dot) - metres))) near = k;
                if (near < 0) return;
                if (changes.Count > 0 && changes[changes.Count - 1].Post == near)
                {
                    was = changes[changes.Count - 1].Before;
                    changes.RemoveAt(changes.Count - 1);
                }
                if (was != kind) changes.Add(new Change(near, was, kind));
            }
        }
        return changes;
    }

    /// <summary>The ribbons along the rope, each by the post its rope runs on to, how much of the way there, and the kind of the route there: in the middle of every second one between two
    /// <paramref name="changes"/>, clear of those with a ribbon at either post, and more on any longer than <paramref name="far"/> metres, as across a bridge.</summary>
    internal static IEnumerable<(int post, float share, PreviewDotKind kind)> Between(IReadOnlyList<Change> changes, IReadOnlyList<RouteLine.Post> posts, float far)
    {
        for (int c = 0; c + 1 < changes.Count; c++)
        {
            if (changes[c].After is not PreviewDotKind kind) continue;
            for (int k = changes[c].Post + 1; k <= changes[c + 1].Post; k++)
            {
                if (posts[k].Apart) break;
                float length = Vector3.Distance(posts[k - 1].At, posts[k].At);
                bool second = (k - changes[c].Post) % 2 == 0 && k < changes[c + 1].Post;
                int many = Math.Max(second ? 1 : 0, (int)(length / far));
                for (int i = 0; i < many; i++) yield return (k, (i + 1f) / (many + 1f), kind);
            }
        }
    }

    // ---- The survey stakes as posts ----

    /// <summary>A stake this near the road's end marks it, metres.</summary>
    internal const float EndStakeReach = 8.5f;
    /// <summary>How far along the route from its end the stake there may stand.</summary>
    private const float EndReach = 12f;
    /// <summary>The route passes closely by a stake this near a dot and no higher or lower than <see cref="StakeLevel"/>.</summary>
    private const float StakeReach = 2.5f, StakeLevel = 2f;
    /// <summary>A staircase's corner or a bridge's end this near a stake along the route has the stake for its post.</summary>
    private const float BesideStake = 1.5f;

    /// <summary>Which stakes carry a ribbon: the green one that of the road's <paramref name="start"/>, the red one that of its <paramref name="end"/>, each only where
    /// the line is <paramref name="tied"/> to it (<see cref="Tied"/>); -1 for none. A stake that is both is the end.</summary>
    internal static (int green, int red) Ribbons(List<(int dot, int stake)> tied, int start, int end)
    {
        int Tied(int stake) => stake >= 0 && tied.Exists(p => p.stake == stake) ? stake : -1;
        return (start == end ? -1 : Tied(start), Tied(end));
    }

    /// <summary>Whether the stake the player aims with is that of the road's end: of the road surveyed while one is being placed and the road goes
    /// on to it, never of the road staked alone, nor of a <paramref name="yard"/>'s near by.</summary>
    internal static bool EndsAtTheAim(IReadOnlyList<PreviewDot> dots, bool placing, bool yard) => placing && !yard && dots.Count > 0 && dots[dots.Count - 1].IsLiveTail;

    /// <summary>What the rope is laid by, as one number: where it is <paramref name="tied"/> (<see cref="Tied"/>), and of the stakes only those it is tied to, as each stands.</summary>
    internal static int KeyOf(List<(int dot, int stake)> tied, IReadOnlyList<(Vector3 at, float yaw)> stakes, int start, int end)
    {
        int key = tied.Count;
        foreach (var (dot, stake) in tied)
        {
            key = unchecked(key * 31 + dot);
            if (stake >= 0) key = unchecked((key * 31 + KeyOf(stakes[stake])) * 31 + (stake == start ? 1 : 0) + (stake == end ? 2 : 0) + 4);
        }
        return key;
    }

    /// <summary>A stake as it stands, to a centimetre and a degree.</summary>
    internal static int KeyOf((Vector3 at, float yaw) stake) => unchecked(
        ((Mathf.RoundToInt(stake.yaw) * 31 + Mathf.RoundToInt(stake.at.x * 100f)) * 31 + Mathf.RoundToInt(stake.at.y * 100f)) * 31 + Mathf.RoundToInt(stake.at.z * 100f));

    /// <summary>The posts of a line tied along the route, in order: the stake's number in <paramref name="stakes"/>, or -1 for one of its own
    /// at the dot. The line starts at the stake <paramref name="start"/> and ends at <paramref name="end"/> (-1 for none shown: its own post
    /// there), and is tied to each other stake the route passes closely. No post of its own is before the first, past the last, or nearer to
    /// a stake than half of <paramref name="spacing"/>; a staircase's corners and a bridge's ends keep theirs up to beside it.</summary>
    internal static List<(int dot, int stake)> Tied(IReadOnlyList<PreviewDot> dots, List<int> places, IReadOnlyList<Vector3> stakes, int start, int end, float spacing)
    {
        var posts = new List<(int dot, int stake)>();
        if (dots.Count == 0) return posts;
        float[] along = Along(dots);
        List<(int first, int last)> stretches = Stretches(dots);
        static float Off(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
        int Nearest(int stake, int first, int last)
        {
            int near = -1;
            for (int i = first; i <= last; i++) if (near < 0 || Off(dots[i].Position, stakes[stake]) < Off(dots[near].Position, stakes[stake])) near = i;
            return near;
        }

        int from = -1, to = dots.Count, lastDot = dots.Count - 1;
        if (end >= 0 && Off(dots[lastDot].Position, stakes[end]) <= EndStakeReach)
        {
            int first = lastDot;
            while (first > stretches[stretches.Count - 1].first && along[lastDot] - along[first - 1] <= EndReach) first--;
            to = Nearest(end, first, lastDot);
            posts.Add((to, end));
        }
        if (start >= 0 && start != end)
        {
            int last = 0;
            while (last < stretches[0].last && along[last + 1] <= EndReach) last++;
            int near = Nearest(start, 0, last);
            if (near < to) { from = near; posts.Add((from, start)); }
        }
        for (int s = 0; s < stakes.Count; s++)
        {
            if (s == start || s == end) continue;
            int near = Nearest(s, 0, lastDot);
            if (near <= from || near >= to || Off(dots[near].Position, stakes[s]) > StakeReach
                || Mathf.Abs(dots[near].Position.y - PlayerRoadClientPlanner.PreviewDotHoverHeight - stakes[s].y) > StakeLevel) continue;
            if (!posts.Exists(p => p.dot == near)) posts.Add((near, s));
        }
        int tied = posts.Count;
        foreach (int i in places)
        {
            if (i <= from || i >= to) continue;
            float room = Fixed(dots, i) ? BesideStake : spacing / 2f;
            bool beside = false;
            for (int p = 0; !beside && p < tied; p++)
                beside = Mathf.Abs(along[i] - along[posts[p].dot]) < room && Joined(dots, Math.Min(i, posts[p].dot), Math.Max(i, posts[p].dot));
            if (!beside) posts.Add((i, -1));
        }
        posts.Sort((a, b) => a.dot.CompareTo(b.dot));
        return posts;
    }
}
