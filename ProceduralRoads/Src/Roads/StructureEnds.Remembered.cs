using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The structure ends met while an island's roads are planned (<see cref="RoadSpatialGrid.RemembersPlans"/>, with its pieces of
/// road): a bridge's or viaduct's ends met again by the next plan of the same road (a re-route, the last resort, an approach's
/// trial), each met afresh. <see cref="MeetEnds"/> reads the road as searched, every field of its crossings, the world, the
/// earthwork cap, the stair steps its search bought and the road's width, what the road being planned has set on this thread
/// (as a remembered piece reads it, <see cref="RoadSpatialGrid.PlanningState"/>), what its moved viaduct banks are asked
/// beside the network (the search's test of a viaduct's line, RoadPathfinder.MovedViaductAllowed: the bought jumps, the ground
/// each was bought on, the road's bans and the location clearance, RoadPathfinder.MoveAsked, keyed here), and the island's network
/// (<see cref="RoadNetworkGenerator.IslandNetworkVersion"/>); it writes the path and its crossings' fields and nothing else.
/// Asked again with all of those the same, it is answered as it was: the path as it left it, every field of each crossing
/// as it left it, and the same crossing unmet (by its place in the list). Forgotten as the network changes and as the
/// island ends.
/// </summary>
public static partial class StructureEnds
{
    [ThreadStatic] private static GenerationCache<EndsAsked, EndsAnswered>? t_remembered;
    [ThreadStatic] private static GenerationCache<MovedViaductKey, MovedViaductFailure>? t_movedViaductFailed;
    /// <summary>The most ends remembered on one network; past it they are forgotten and remembered again.</summary>
    private const int MostRemembered = 1024;
    private static int s_recalled;
    /// <summary>Structure ends answered from memory this process (tests).</summary>
    internal static int EndsRecalled => s_recalled;

    /// <summary>Forgets every end this thread remembered, the crossings and world they hold with them: as the piece memo is
    /// turned on or off (RoadSpatialGrid.RemembersPlans), at an island's start and its end.</summary>
    internal static void ForgetRememberedEnds()
    {
        t_remembered?.Clear();
        t_movedViaductFailed?.Clear();
    }

    /// <summary>Whether this thread holds remembered ends (tests).</summary>
    internal static bool HoldsRememberedEnds => t_remembered is { Count: > 0 };

    /// <summary>
    /// Every instance field of a crossing, typed: what <see cref="MeetEnds"/> may read of it, and write. Its lists are copied
    /// as it is taken and as it is put back (what they hold shared: values). Compared as the fields' own values compare
    /// (a float bit for bit, a point exactly, a list item by item). A field added to <see cref="RoadCrossing"/> is added here
    /// too (the memo's tests read every field of a crossing and fail on one this leaves out).
    /// </summary>
    internal sealed class CrossingFields
    {
        private CrossingKind m_kind;
        private FordStyle m_style;
        private int m_island, m_fromIndex, m_toIndex, m_raiseAtMost;
        private Vector2 m_fromBank, m_toBank, m_center, m_direction, m_fairwayCenter;
        private Vector2? m_fromLand, m_toLand, m_shallowSite;
        private bool m_shallow, m_shared, m_invalid, m_valleyJump, m_onTops, m_endsToWater, m_noBoatLane;
        private bool m_fromEarthwork, m_toEarthwork, m_fromPad, m_toPad, m_fromStands, m_toStands, m_fromShared, m_toShared, m_fromRowStairs, m_toRowStairs;
        private string? m_shallowNote;
        private float m_wetLength, m_width, m_waterLevel, m_riverbedHeight, m_fairwayWidth;
        private BridgeStructures.Kit? m_kit;
        private End? m_fromEnd, m_toEnd;
        private List<(RoadSpatialGrid.RoadPoint at, float to)>? m_fromRaised, m_toRaised;
        private float? m_fromLanding, m_toLanding;
        private List<(Vector2 from, Vector2 to)>? m_searched;

        internal static CrossingFields Of(RoadCrossing c) => Of(c, 0);

        internal static CrossingFields Of(RoadCrossing c, int indexOffset) => new()
        {
            m_kind = c.Kind, m_style = c.Style, m_island = c.Island, m_fromIndex = c.FromIndex + indexOffset, m_toIndex = c.ToIndex + indexOffset,
            m_fromBank = c.FromBank, m_toBank = c.ToBank, m_fromLand = c.FromLand, m_toLand = c.ToLand,
            m_shallow = c.Shallow, m_shared = c.Shared, m_invalid = c.Invalid, m_shallowNote = c.ShallowNote,
            m_shallowSite = c.ShallowSite, m_wetLength = c.WetLength, m_valleyJump = c.ValleyJump, m_onTops = c.OnTops, m_endsToWater = c.EndsToWater, m_noBoatLane = c.NoBoatLane, m_kit = c.Kit,
            m_fromEnd = c.FromEnd, m_toEnd = c.ToEnd, m_raiseAtMost = c.RaiseAtMost,
            m_fromRaised = Copy(c.FromRaised), m_toRaised = Copy(c.ToRaised), m_searched = Copy(c.Searched),
            m_fromEarthwork = c.FromEarthwork, m_toEarthwork = c.ToEarthwork, m_fromPad = c.FromPad, m_toPad = c.ToPad,
            m_fromStands = c.FromStands, m_toStands = c.ToStands, m_fromShared = c.FromShared, m_toShared = c.ToShared,
            m_fromRowStairs = c.FromRowStairs, m_toRowStairs = c.ToRowStairs,
            m_fromLanding = c.FromLanding, m_toLanding = c.ToLanding,
            m_center = c.Center, m_direction = c.Direction, m_width = c.Width, m_waterLevel = c.WaterLevel,
            m_riverbedHeight = c.RiverbedHeight, m_fairwayCenter = c.FairwayCenter, m_fairwayWidth = c.FairwayWidth,
        };

        /// <summary>Sets every field of <paramref name="c"/> as taken, its lists copied again.</summary>
        internal void Put(RoadCrossing c) => Put(c, 0);

        internal void Put(RoadCrossing c, int indexOffset)
        {
            c.Kind = m_kind; c.Style = m_style; c.Island = m_island; c.FromIndex = m_fromIndex + indexOffset; c.ToIndex = m_toIndex + indexOffset;
            c.FromBank = m_fromBank; c.ToBank = m_toBank; c.FromLand = m_fromLand; c.ToLand = m_toLand;
            c.Shallow = m_shallow; c.Shared = m_shared; c.Invalid = m_invalid; c.ShallowNote = m_shallowNote;
            c.ShallowSite = m_shallowSite; c.WetLength = m_wetLength; c.ValleyJump = m_valleyJump; c.OnTops = m_onTops; c.EndsToWater = m_endsToWater; c.NoBoatLane = m_noBoatLane; c.Kit = m_kit;
            c.FromEnd = m_fromEnd; c.ToEnd = m_toEnd; c.RaiseAtMost = m_raiseAtMost;
            c.FromRaised = Copy(m_fromRaised); c.ToRaised = Copy(m_toRaised); c.Searched = Copy(m_searched);
            c.FromEarthwork = m_fromEarthwork; c.ToEarthwork = m_toEarthwork; c.FromPad = m_fromPad; c.ToPad = m_toPad;
            c.FromStands = m_fromStands; c.ToStands = m_toStands; c.FromShared = m_fromShared; c.ToShared = m_toShared;
            c.FromRowStairs = m_fromRowStairs; c.ToRowStairs = m_toRowStairs;
            c.FromLanding = m_fromLanding; c.ToLanding = m_toLanding;
            c.Center = m_center; c.Direction = m_direction; c.Width = m_width; c.WaterLevel = m_waterLevel;
            c.RiverbedHeight = m_riverbedHeight; c.FairwayCenter = m_fairwayCenter; c.FairwayWidth = m_fairwayWidth;
        }

        internal bool Same(CrossingFields o) => m_island == o.m_island && SameButIsland(o);

        /// <summary><see cref="Same(CrossingFields)"/>, whichever island's work it is tagged: what it is built as.</summary>
        internal bool SameButIsland(CrossingFields o) =>
            m_kind == o.m_kind && m_style == o.m_style && m_fromIndex == o.m_fromIndex && m_toIndex == o.m_toIndex
            && m_raiseAtMost == o.m_raiseAtMost
            && Exact(m_fromBank, o.m_fromBank) && Exact(m_toBank, o.m_toBank) && Exact(m_center, o.m_center)
            && Exact(m_direction, o.m_direction) && Exact(m_fairwayCenter, o.m_fairwayCenter)
            && Exact(m_fromLand, o.m_fromLand) && Exact(m_toLand, o.m_toLand) && Exact(m_shallowSite, o.m_shallowSite)
            && m_shallow == o.m_shallow && m_shared == o.m_shared && m_invalid == o.m_invalid && m_valleyJump == o.m_valleyJump
            && m_onTops == o.m_onTops && m_endsToWater == o.m_endsToWater && m_noBoatLane == o.m_noBoatLane
            && m_fromEarthwork == o.m_fromEarthwork && m_toEarthwork == o.m_toEarthwork && m_fromPad == o.m_fromPad && m_toPad == o.m_toPad
            && m_fromStands == o.m_fromStands && m_toStands == o.m_toStands && m_fromShared == o.m_fromShared && m_toShared == o.m_toShared
            && m_fromRowStairs == o.m_fromRowStairs && m_toRowStairs == o.m_toRowStairs
            && Bits(m_fromLanding, o.m_fromLanding) && Bits(m_toLanding, o.m_toLanding)
            && string.Equals(m_shallowNote, o.m_shallowNote, StringComparison.Ordinal)
            && Bits(m_wetLength, o.m_wetLength) && Bits(m_width, o.m_width) && Bits(m_waterLevel, o.m_waterLevel)
            && Bits(m_riverbedHeight, o.m_riverbedHeight) && Bits(m_fairwayWidth, o.m_fairwayWidth)
            && m_kit == o.m_kit && Exact(m_fromEnd, o.m_fromEnd) && Exact(m_toEnd, o.m_toEnd)
            && Same(m_fromRaised, o.m_fromRaised) && Same(m_toRaised, o.m_toRaised) && Same(m_searched, o.m_searched);

        private static List<T>? Copy<T>(List<T>? list) => list == null ? null : new List<T>(list);
        private static bool Bits(float a, float b) => TerrainFingerprint.Bits(a) == TerrainFingerprint.Bits(b);
        private static bool Bits(float? a, float? b) => a.HasValue == b.HasValue && (!a.HasValue || Bits(a.Value, b!.Value));
        /// <summary>A point compared as its own Equals compares it: each coordinate exactly (not the game's near ==).</summary>
        private static bool Exact(Vector2 a, Vector2 b) => a.x == b.x && a.y == b.y;
        private static bool Exact(Vector2? a, Vector2? b) => a.HasValue == b.HasValue && (a is not Vector2 u || Exact(u, b!.Value));
        /// <summary>An end compared field by field, as a struct's own Equals compares it.</summary>
        private static bool Exact(End? a, End? b) => a.HasValue == b.HasValue && (a is not End u || b is End v
            && Exact(u.Edge, v.Edge) && Exact(u.Up, v.Up) && u.Height.Equals(v.Height) && u.Steps == v.Steps && u.Road == v.Road
            && u.RowStairs == v.RowStairs && ReferenceEquals(u.Flight, v.Flight));
        private static bool Same(List<(Vector2 from, Vector2 to)>? a, List<(Vector2 from, Vector2 to)>? b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (!Exact(a[i].from, b[i].from) || !Exact(a[i].to, b[i].to)) return false;
            return true;
        }
        private static bool Same<T>(List<T>? a, List<T>? b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            var same = EqualityComparer<T>.Default;
            for (int i = 0; i < a.Count; i++) if (!same.Equals(a[i], b[i])) return false;
            return true;
        }
    }

    private static bool SameFields(CrossingFields[] a, CrossingFields[] b)
    {
        for (int i = 0; i < a.Length; i++) if (!a[i].Same(b[i])) return false;
        return true;
    }

    private static bool Same(Vector2 a, Vector2 b) => TerrainFingerprint.Bits(a.x) == TerrainFingerprint.Bits(b.x) && TerrainFingerprint.Bits(a.y) == TerrainFingerprint.Bits(b.y);

    private sealed class EndsAsked : IEquatable<EndsAsked>
    {
        public Vector2[] Path = null!;
        public CrossingFields[] Crossings = null!;
        public (Vector2 from, Vector2 to)[] Steps = null!;
        public WorldGenerator World = null!;
        public float Cap, Width;
        public RoadSpatialGrid.PlanningState State = null!;
        /// <summary>What the move test reads beside the network (RoadPathfinder.MoveAsked); null where no move is asked (a move
        /// asked without its key is met afresh, never remembered).</summary>
        public object? MoveAsked;
        /// <summary>The points the road is pinned to (StructureEnds.RoadFixed), compared by value.</summary>
        public FixedEnds? Pinned;
        /// <summary>Which combination each pair is met by (StructureEnds.PairRanks), in key order, compared by value.</summary>
        public ((Vector2 from, Vector2 to) key, int rank)[]? Ranks;
        public int Hash;

        public bool Equals(EndsAsked? o)
        {
            if (o is null || Hash != o.Hash || !ReferenceEquals(World, o.World) || !State.Same(o.State) || !Equals(MoveAsked, o.MoveAsked) || !Equals(Pinned, o.Pinned) || !SameRanks(Ranks, o.Ranks)) return false;
            if (TerrainFingerprint.Bits(Cap) != TerrainFingerprint.Bits(o.Cap) || TerrainFingerprint.Bits(Width) != TerrainFingerprint.Bits(o.Width)) return false;
            if (Path.Length != o.Path.Length || Steps.Length != o.Steps.Length || Crossings.Length != o.Crossings.Length) return false;
            for (int i = 0; i < Path.Length; i++) if (!Same(Path[i], o.Path[i])) return false;
            for (int i = 0; i < Steps.Length; i++) if (!Same(Steps[i].from, o.Steps[i].from) || !Same(Steps[i].to, o.Steps[i].to)) return false;
            return SameFields(Crossings, o.Crossings);
        }

        public override bool Equals(object? obj) => obj is EndsAsked o && Equals(o);
        private static bool SameRanks(((Vector2 from, Vector2 to) key, int rank)[]? a, ((Vector2 from, Vector2 to) key, int rank)[]? b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (!Same(a[i].key.from, b[i].key.from) || !Same(a[i].key.to, b[i].key.to) || a[i].rank != b[i].rank) return false;
            return true;
        }
        public override int GetHashCode() => Hash;
    }

    private sealed class EndsAnswered
    {
        public Vector2[] Path = null!;
        public CrossingFields[] Crossings = null!;
        public int Unmet;
        /// <summary>What <see cref="PairCombinations"/> said of it.</summary>
        public Dictionary<(Vector2 from, Vector2 to), int>? Combinations;
        /// <summary>Log only: what <see cref="LastUnmetSaid"/> said of it.</summary>
        public string? Said;
    }

    /// <summary>Log only: the end the last <see cref="MeetEndsRemembered"/> on this thread left unmet, which end and of which
    /// crossing ("the far end of Bridge ..."), null where it met every end (the death line names it, RoadNetworkGenerator).</summary>
    [ThreadStatic] internal static string? LastUnmetSaid;
    /// <summary>Log only: which end of each crossing the passes of one <see cref="MeetEnds"/> left unmet (<see cref="NoteUnmet"/>).</summary>
    [ThreadStatic] private static Dictionary<RoadCrossing, string>? t_unmetWhich;

    private static RoadCrossing? Said(RoadCrossing? unmet)
    {
        LastUnmetSaid = unmet == null ? null : $"the {(t_unmetWhich != null && t_unmetWhich.TryGetValue(unmet, out string? which) ? which : "?")} end of {unmet}";
        t_unmetWhich?.Clear();
        return unmet;
    }

    /// <summary><see cref="MeetEnds"/>, or, while this thread remembers its plans (<see cref="RoadSpatialGrid.RemembersPlans"/>), the
    /// same ends met already on the same network with the same asking, answered as they were met. <paramref name="steps"/>: the
    /// stair steps the search bought, which <paramref name="isStep"/> tests; <paramref name="moveAsked"/>: what
    /// <paramref name="mayMove"/> reads beside the network, compared by its Equals.</summary>
    internal static RoadCrossing? MeetEndsRemembered(List<Vector2> path, List<RoadCrossing> crossings, WorldGenerator world, float cap, RoadRules rules,
        IReadOnlyList<(Vector2 from, Vector2 to)> steps, Func<Vector2, Vector2, bool> isStep, float width,
        Func<RoadCrossing, RoadCrossing, bool>? mayMove = null, object? moveAsked = null)
    {
        t_unmetWhich?.Clear();
        if (!RoadSpatialGrid.RemembersPlans || world == null || mayMove != null && moveAsked == null)
            return Said(MeetEnds(path, crossings, world!, cap, rules, isStep, width, mayMove));
        int network = RoadNetworkGenerator.IslandNetworkVersion;
        var remembered = t_remembered ??= new GenerationCache<EndsAsked, EndsAnswered>("ends", MostRemembered, CacheEviction.ClearAll, 3000);
        remembered.Enter(network, roadRules: rules);
        var asked = new EndsAsked
        {
            Path = path.ToArray(), Crossings = crossings.ConvertAll(CrossingFields.Of).ToArray(), Steps = new List<(Vector2, Vector2)>(steps).ToArray(),
            World = world, Cap = cap, Width = width, State = RoadSpatialGrid.PlanningState.Now(), MoveAsked = mayMove == null ? null : moveAsked, Pinned = RoadFixed,
            Ranks = PairRanks == null || PairRanks.Count == 0 ? null
                : PairRanks.OrderBy(kv => kv.Key.from.x).ThenBy(kv => kv.Key.from.y).ThenBy(kv => kv.Key.to.x).ThenBy(kv => kv.Key.to.y)
                    .Select(kv => (kv.Key, kv.Value)).ToArray(),
        };
        unchecked
        {
            int h = asked.Path.Length * 31 + asked.Crossings.Length;
            foreach (Vector2 p in asked.Path) h = (h * 31 + TerrainFingerprint.Bits(p.x)) * 31 + TerrainFingerprint.Bits(p.y);
            foreach (RoadCrossing c in crossings) h = (h * 31 + TerrainFingerprint.Bits(c.FromBank.x)) * 31 + TerrainFingerprint.Bits(c.ToBank.y);
            asked.Hash = h;
        }
        if (remembered.TryGet(asked, out EndsAnswered? known))
        {
            RoadLifecycleManager.ThrowIfCancellationRequested();
            DevBuild.Count(ref s_recalled);
            path.Clear();
            path.AddRange(known.Path);
            for (int i = 0; i < crossings.Count; i++) known.Crossings[i].Put(crossings[i]);
            LastUnmetSaid = known.Said;
            PairCombinations = known.Combinations == null ? null : new(known.Combinations);
            return known.Unmet >= 0 ? crossings[known.Unmet] : null;
        }
        RoadCrossing? unmet = Said(MeetEnds(path, crossings, world, cap, rules, isStep, width, mayMove, steps, moveAsked));
        if (RoadNetworkGenerator.IslandNetworkVersion != network || unmet != null && !crossings.Contains(unmet)) return unmet;
        remembered.Set(asked, new EndsAnswered
        {
            Path = path.ToArray(), Crossings = crossings.ConvertAll(CrossingFields.Of).ToArray(), Unmet = unmet == null ? -1 : crossings.IndexOf(unmet), Said = LastUnmetSaid,
            Combinations = PairCombinations == null ? null : new(PairCombinations),
        });
        return unmet;
    }

    private sealed class MovedViaductKey : IEquatable<MovedViaductKey>
    {
        public Vector2[] PathSlice = null!;
        public CrossingFields[] CrossingsSlice = null!;
        public (Vector2 from, Vector2 to)[] StepsSlice = null!;
        public WorldGenerator World = null!;
        public float Cap, Width;
        public RoadSpatialGrid.PlanningState State = null!;
        public object? MoveAsked;
        public FixedEnds? PinnedSuffix;
        public ((Vector2 from, Vector2 to) key, int rank)[]? RanksSlice;
        public bool AtStart;
        public int Hash;

        public bool Equals(MovedViaductKey? o)
        {
            if (o is null || Hash != o.Hash || AtStart != o.AtStart || !ReferenceEquals(World, o.World)
                || !State.Same(o.State) || !Equals(MoveAsked, o.MoveAsked) || !Equals(PinnedSuffix, o.PinnedSuffix)
                || !SameRanks(RanksSlice, o.RanksSlice)) return false;
            if (TerrainFingerprint.Bits(Cap) != TerrainFingerprint.Bits(o.Cap) || TerrainFingerprint.Bits(Width) != TerrainFingerprint.Bits(o.Width)) return false;
            if (PathSlice.Length != o.PathSlice.Length || StepsSlice.Length != o.StepsSlice.Length || CrossingsSlice.Length != o.CrossingsSlice.Length) return false;
            for (int i = 0; i < PathSlice.Length; i++) if (!Same(PathSlice[i], o.PathSlice[i])) return false;
            for (int i = 0; i < StepsSlice.Length; i++) if (!Same(StepsSlice[i].from, o.StepsSlice[i].from) || !Same(StepsSlice[i].to, o.StepsSlice[i].to)) return false;
            return SameFields(CrossingsSlice, o.CrossingsSlice);
        }

        public override bool Equals(object? obj) => obj is MovedViaductKey o && Equals(o);
        public override int GetHashCode() => Hash;

        private static bool SameRanks(((Vector2 from, Vector2 to) key, int rank)[]? a, ((Vector2 from, Vector2 to) key, int rank)[]? b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (!Same(a[i].key.from, b[i].key.from) || !Same(a[i].key.to, b[i].key.to) || a[i].rank != b[i].rank) return false;
            return true;
        }
    }

    internal sealed class MovedViaductFailure
    {
        public Vector2[] OutPathSuffix = null!;
        public CrossingFields[] OutCrossingsSuffix = null!;
        public bool WasPlanned;
        public string? PlanWhy;
        public string? UnmetWhich;
        public Dictionary<(Vector2 from, Vector2 to), int>? Combinations;
    }

    private const float ViaductSuffixIsolationSq = 80f * 80f;

    private static bool HasNearbyEarlierCrossing(List<RoadCrossing> order, int u)
    {
        for (int i = 0; i < u; i++)
        {
            RoadCrossing earlier = order[i];
            for (int j = u; j < order.Count; j++)
            {
                RoadCrossing later = order[j];
                if ((earlier.FromBank - later.FromBank).sqrMagnitude < ViaductSuffixIsolationSq
                    || (earlier.FromBank - later.ToBank).sqrMagnitude < ViaductSuffixIsolationSq
                    || (earlier.ToBank - later.FromBank).sqrMagnitude < ViaductSuffixIsolationSq
                    || (earlier.ToBank - later.ToBank).sqrMagnitude < ViaductSuffixIsolationSq)
                    return true;
            }
        }
        return false;
    }

    private static MovedViaductKey BuildMovedViaductKey(List<Vector2> road, List<RoadCrossing> order, int u,
        WorldGenerator world, float cap, IReadOnlyList<(Vector2 from, Vector2 to)> steps, float width, object? moveAsked)
    {
        int sliceStart = Math.Max(0, order[u].FromIndex - 1);
        int pathLen = road.Count - sliceStart;
        var pathSlice = new Vector2[pathLen];
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity, minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
        for (int i = 0; i < pathLen; i++)
        {
            Vector2 p = road[sliceStart + i];
            pathSlice[i] = p;
            if (p.x < minX) minX = p.x;
            if (p.x > maxX) maxX = p.x;
            if (p.y < minY) minY = p.y;
            if (p.y > maxY) maxY = p.y;
        }
        minX -= 24f; maxX += 24f; minY -= 24f; maxY += 24f;
        var stepList = new List<(Vector2 from, Vector2 to)>();
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if ((s.from.x >= minX && s.from.x <= maxX && s.from.y >= minY && s.from.y <= maxY)
                || (s.to.x >= minX && s.to.x <= maxX && s.to.y >= minY && s.to.y <= maxY))
                stepList.Add(s);
        }
        int cCount = order.Count - u;
        var crossingsSlice = new CrossingFields[cCount];
        for (int i = 0; i < cCount; i++) crossingsSlice[i] = CrossingFields.Of(order[u + i], -sliceStart);
        FixedEnds? pinned = RoadFixed == null ? null : sliceStart == 0 ? RoadFixed
            : new FixedEnds(default, null, RoadFixed.End, RoadFixed.EndHeight, RoadFixed.Locations);
        ((Vector2 from, Vector2 to) key, int rank)[]? ranksSlice = null;
        if (PairRanks != null && PairRanks.Count > 0)
        {
            var matched = new List<((Vector2 from, Vector2 to) key, int rank)>();
            for (int i = u; i < order.Count; i++)
            {
                var k = PairKey(order[i]);
                if (PairRanks.TryGetValue(k, out int r)) matched.Add((k, r));
            }
            if (matched.Count > 0)
                ranksSlice = matched.OrderBy(kv => kv.key.from.x).ThenBy(kv => kv.key.from.y).ThenBy(kv => kv.key.to.x).ThenBy(kv => kv.key.to.y).ToArray();
        }
        var key = new MovedViaductKey
        {
            PathSlice = pathSlice, CrossingsSlice = crossingsSlice, StepsSlice = stepList.ToArray(),
            World = world, Cap = cap, Width = width, State = RoadSpatialGrid.PlanningState.Now(),
            MoveAsked = moveAsked, PinnedSuffix = pinned, RanksSlice = ranksSlice, AtStart = sliceStart == 0,
        };
        unchecked
        {
            int h = pathSlice.Length * 31 + crossingsSlice.Length * 7 + (key.AtStart ? 1 : 0);
            for (int i = 0; i < pathSlice.Length; i++) h = (h * 31 + TerrainFingerprint.Bits(pathSlice[i].x)) * 31 + TerrainFingerprint.Bits(pathSlice[i].y);
            for (int i = u; i < order.Count; i++) h = (h * 31 + TerrainFingerprint.Bits(order[i].FromBank.x)) * 31 + TerrainFingerprint.Bits(order[i].ToBank.y);
            key.Hash = h;
        }
        return key;
    }

    private static bool TryRecallMovedViaductFailure(List<Vector2> road, List<RoadCrossing> crossings, WorldGenerator world, float cap, RoadRules rules,
        IReadOnlyList<(Vector2 from, Vector2 to)> steps, float width, object? moveAsked, int network,
        out List<RoadCrossing> order, out int unmetOrderIdx, out MovedViaductFailure? failure)
    {
        order = null!;
        unmetOrderIdx = -1;
        failure = null;
        if (t_movedViaductFailed is not { Count: > 0 } cache) return false;
        cache.Enter(network, roadRules: rules);
        if (cache.Count == 0) return false;
        order = crossings.OrderBy(c => c.FromIndex).ToList();
        for (int u = order.Count - 1; u >= 0; u--)
        {
            RoadCrossing c = order[u];
            if (Adopted(c)) continue;
            if (HasNearbyEarlierCrossing(order, u)) continue;
            MovedViaductKey key = BuildMovedViaductKey(road, order, u, world, cap, steps, width, moveAsked);
            if (cache.TryGet(key, out MovedViaductFailure? hit))
            {
                unmetOrderIdx = u;
                failure = hit;
                return true;
            }
        }
        return false;
    }

    private static void RememberMovedViaductFailure(List<Vector2> road, List<RoadCrossing> crossings, List<CrossingFields> given, List<RoadCrossing> order, int u,
        List<Vector2> leftPath, WorldGenerator world, float cap, RoadRules rules, IReadOnlyList<(Vector2 from, Vector2 to)> steps, float width, object? moveAsked, int network)
    {
        if (HasNearbyEarlierCrossing(order, u)) return;
        var origOrder = new List<RoadCrossing>(order.Count);
        for (int i = 0; i < order.Count; i++)
        {
            int idx = crossings.IndexOf(order[i]);
            var copy = new RoadCrossing();
            given[idx].Put(copy);
            origOrder.Add(copy);
        }
        int sliceStart = Math.Max(0, origOrder[u].FromIndex - 1);
        if (sliceStart > leftPath.Count) return;
        var cache = t_movedViaductFailed ??= new GenerationCache<MovedViaductKey, MovedViaductFailure>("endsViaductSuffix", MostRemembered, CacheEviction.ClearAll, 3000);
        cache.Enter(network, roadRules: rules);
        MovedViaductKey key = BuildMovedViaductKey(road, origOrder, u, world, cap, steps, width, moveAsked);
        var outPathSuffix = new Vector2[leftPath.Count - sliceStart];
        for (int i = 0; i < outPathSuffix.Length; i++) outPathSuffix[i] = leftPath[sliceStart + i];
        var outCrossingsSuffix = new CrossingFields[order.Count - u];
        for (int i = 0; i < outCrossingsSuffix.Length; i++) outCrossingsSuffix[i] = CrossingFields.Of(order[u + i], -sliceStart);
        RoadCrossing unmet = order[u];
        string? which = t_unmetWhich != null && t_unmetWhich.TryGetValue(unmet, out string? w) ? w : null;
        cache.Set(key, new MovedViaductFailure
        {
            OutPathSuffix = outPathSuffix,
            OutCrossingsSuffix = outCrossingsSuffix,
            WasPlanned = t_planned?.Contains(unmet) ?? false,
            PlanWhy = t_planWhy,
            UnmetWhich = which,
            Combinations = PairCombinations == null ? null : new(PairCombinations),
        });
    }

    private static void ApplyMovedViaductFailure(List<Vector2> road, List<RoadCrossing> crossings, List<CrossingFields> given,
        List<RoadCrossing> order, int u, MovedViaductFailure failure, List<Vector2> path)
    {
        // As they were given first: a pass since may have moved them, and the slice starts where the road came with them.
        for (int i = 0; i < crossings.Count; i++) given[i].Put(crossings[i]);
        int sliceStart = Math.Max(0, order[u].FromIndex - 1);
        path.Clear();
        for (int i = 0; i < sliceStart; i++) path.Add(road[i]);
        path.AddRange(failure.OutPathSuffix);
        for (int i = 0; i < failure.OutCrossingsSuffix.Length; i++)
            failure.OutCrossingsSuffix[i].Put(order[u + i], sliceStart);
    }
}
