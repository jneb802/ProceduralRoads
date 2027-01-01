using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// What an island's searches remember together, the pricing's and the building's alike: the terrain's viaducts and crossings, the
/// crossings' gates, the ends' priced ways and the structures' bodies. All of it goes at once as the island ends
/// (<see cref="End"/>), and nothing before: a road asks again for what a road on the other side of the island worked out. The
/// terrain's answers, the gates and the priced ways are worked out again the same. A structure's bodies are those it had when first
/// asked of (the kits it may be built in, the ground as it was), so an island keeps them to its end. An island remembers from its start
/// (<see cref="Begin"/>) to its end; work still under way for one that ended (a layout laid ahead that nobody waits for) keeps
/// nothing. Off the islands (a manual road, a player's survey and the server's check of it, the main thread) there is one more, number 0, with a set of
/// memos for each rules asked under and each lot of places that stand there (GoesRound.Standing), all the terrain's answers read of what is gone round: a player's searches run several at once,
/// each with its own effort. What an attempt may not use the next may: a gate and a priced way hold what its search goes round in their keys (<see cref="GoneRound"/>), and of the keep-outs its line is led round what
/// they read (<see cref="ReadsKeepOuts"/>). No such search ends as an island does, so all sets
/// start again as they come to <see cref="BytesOffTheIslands"/> together, and all go as a long search ends, as the network changes and as the Hoe is put away
/// (PlayerRoadClientPlanner), and about the server's check (PlayerRoadVerifier.VerifyCoarsePath). A manual
/// road ends it as its search begins and as it ends, whatever comes of its plan (ManualRoads.EndSearch, ManualRoads.Prepare), as its
/// structures join the network and once it is stored (ManualRoads.ForgetSearch), so a later road reads them as they stand.
/// </summary>
internal sealed class IslandMemos
{
    private static readonly ConcurrentDictionary<int, IslandMemos> s_islands = new();
    /// <summary>Those off the islands (0), one for each rules and what stands there, in the order made; under its own lock.</summary>
    private static readonly List<IslandMemos> s_off = new();
    /// <summary>How much the sets off the islands keep together, by their entries' estimates, before they start again, and how many sets, before the one not asked for longest
    /// goes: a cache's size, no rule. A long search asks after tens of thousands of crossings, each with bodies of its own; it goes up to fifteen ways at once
    /// (PlayerRoadClientPlanner.AllWays), under a few sets of rules.</summary>
    internal const long BytesOffTheIslands = 32L << 20;
    internal const int SetsOffTheIslands = 16;
    private static long s_offBytes;
    [ThreadStatic] private static IslandMemos? t_mine;
    /// <summary>How often a thread went from one set off the islands to another, and how often it had when this one was last asked for: what a search
    /// still reads is never the one to go.</summary>
    private static int s_turns;
    private volatile int m_asked;
    private readonly int m_island;
    private volatile bool m_ended;
    internal bool Ended => m_ended;
    private readonly List<IIslandCache> m_caches = new();
    private readonly object m_gate = new();
    private volatile WorldGenerator? m_world;
    private RoadRules? m_rules;
    private int m_settings;
    /// <summary>Off the islands: what stands there (GoesRound.Standing).</summary>
    private object? m_standing;
    /// <summary>All that the search asking goes round but the keep-outs its line is led round (NetworkCutoff.PlanningStampButKeepOuts), which an answer that reads it holds in its key. An island's: null.</summary>
    internal object? GoneRound => m_island == 0 ? NetworkCutoff.PlanningStampButKeepOuts : null;
    /// <summary>Whether an answer keeps what it read of those keep-outs (RoadLocationProtection.LineRead).</summary>
    internal bool ReadsKeepOuts => m_island == 0;

    internal readonly IslandCache<Vector2i, RoadPathfinder.ViaductRow> Viaducts;
    internal readonly IslandCache<long, RoadPathfinder.CrossingFacts> Crossings;
    internal readonly IslandCache<long, bool> BridgeIsRoad;
    internal readonly IslandCache<StructureEnds.GateKey, StructureEnds.CrossingGates> Gates;
    /// <summary>The gates being worked out now, one slot each: pricing workers that ask for the same wait for the one at it.</summary>
    internal readonly ConcurrentDictionary<StructureEnds.GateKey, StructureEnds.InFlightGate> InFlightGates = new();
    internal readonly IslandCache<StructureEnds.PinnedGateKey, StructureEnds.CachedPinnedGate> PinnedGates;
    internal readonly IslandCache<StructureEnds.PricedKey, StructureEnds.PricedWay> Priced;
    internal readonly IslandCache<(int, int, int, int, int, int, int), StairKeepOut?> Models;
    internal readonly IslandCache<(StairKeepOut, int, int, int, int, int), StairKeepOut?> Leaving;
    internal readonly IslandCache<(int, int, int, int, int, int, int, bool), StairKeepOut?> Structures;

    internal IslandMemos(int island = 0)
    {
        m_island = island;
        Viaducts = new(this, "viaducts", 80, comparer: RoadGridComparer.Instance);
        Crossings = new(this, "crossings", 160, comparer: RoadPathfinder.MixedKey.Instance);
        BridgeIsRoad = new(this, "bridgeIsRoad", 80, comparer: RoadPathfinder.MixedKey.Instance);
        // Off the islands with what each read of the keep-outs (RoadLocationProtection.LineRead), and a crossing's with what asks its far end again.
        bool line = ReadsKeepOuts;
        Gates = new(this, "gates", line ? 3000 : 2200);
        PinnedGates = new(this, "pinnedGates", line ? 1150 : 1000);
        Priced = new(this, "priced", line ? 350 : 200);
        Models = new(this, "models", 1000);
        Leaving = new(this, "leaving", 250);
        Structures = new(this, "structures", 17000);
    }

    /// <summary>Island <paramref name="island"/> starts being built (RoadNetworkGenerator.BuildIsland), remembering nothing yet.</summary>
    internal static void Begin(int island)
    {
        End(island);
        s_islands[island] = Made(island);
    }

    private static IslandMemos Made(int island)
    {
        var memos = new IslandMemos(island);
        foreach (IIslandCache cache in memos.m_caches) GenerationCaches.Register(cache);
        return memos;
    }

    /// <summary>This thread's island's (CrossIslandReads.Me); of an island not being built, ones that keep nothing.</summary>
    internal static IslandMemos Mine
    {
        get
        {
            int me = CrossIslandReads.Me;
            IslandMemos? mine = t_mine;
            if (mine != null && mine.m_island == me && !mine.m_ended) return mine;
            if (me == 0) return t_mine = OffTheIslands(null, null);
            if (s_islands.TryGetValue(me, out IslandMemos? found)) return t_mine = found;
            return mine != null && mine.m_island == me ? mine : t_mine = new IslandMemos(me) { m_ended = true };
        }
    }

    /// <summary>This thread's island's (<see cref="Mine"/>) for an answer worked out in <paramref name="world"/> under
    /// <paramref name="rules"/>: they hold for one world, one set of rules and one of settings (<see cref="CacheRules"/>), and
    /// asked for another, all they keep goes.</summary>
    internal static IslandMemos For(WorldGenerator world, RoadRules rules)
    {
        IslandMemos mine = Mine;
        if (mine.m_island == 0)
        {
            if (mine.m_ended || !mine.Holds(world, rules)) t_mine = mine = OffTheIslands(world, rules);
            int turns = System.Threading.Volatile.Read(ref s_turns);
            if (mine.m_asked != turns) mine.m_asked = turns;
            return mine;
        }
        if (!mine.m_ended && !mine.Holds(world, rules)) mine.Turn(world, rules);
        return mine;
    }

    private static IslandMemos OffTheIslands(WorldGenerator? world, RoadRules? rules)
    {
        lock (s_off)
        {
            s_turns++;
            foreach (IslandMemos memos in s_off)
                if (world == null || memos.Holds(world, rules!)) { memos.m_asked = s_turns; return memos; }
            // Of another world, or of settings changed since: nobody asks for them again. Nor, mostly, for the one not asked for longest of many.
            foreach (IslandMemos old in s_off.FindAll(m => m.m_world != null && (!ReferenceEquals(m.m_world, world) || m.m_settings != CacheRules.Fingerprint()))) Finish(old);
            s_off.RemoveAll(m => m.m_ended);
            if (s_off.Count >= SetsOffTheIslands)
            {
                IslandMemos old = s_off[0];
                foreach (IslandMemos memos in s_off) if (memos.m_asked < old.m_asked) old = memos;
                Finish(old);
                s_off.Remove(old);
            }
            IslandMemos? made = s_off.Find(m => m.m_world == null);
            if (made == null) s_off.Add(made = Made(0));
            if (world != null) made.Turn(world, rules!);
            made.m_asked = s_turns;
            return made;
        }
    }

    private bool Holds(WorldGenerator world, RoadRules rules)
        => ReferenceEquals(m_world, world) && (ReferenceEquals(m_rules, rules) || Equals(m_rules, rules)) && m_settings == CacheRules.Fingerprint()
            && (m_island != 0 || ReferenceEquals(m_standing, GoesRound.Standing));

    private void Turn(WorldGenerator world, RoadRules rules)
    {
        lock (m_gate)
        {
            if (Holds(world, rules)) return;
            Clear();
            m_rules = rules;
            m_settings = CacheRules.Fingerprint();
            m_standing = m_island == 0 ? GoesRound.Standing : null;
            m_world = world;
        }
    }

    internal void ForgetGates()
    {
        Gates.Clear();
        PinnedGates.Clear();
    }

    /// <summary>Island <paramref name="island"/> is built (RoadNetworkGenerator.LetGoOfIsland), or the manual road off the islands (0): all it
    /// remembered goes, and nothing more is kept for it.</summary>
    internal static void End(int island)
    {
        if (island == 0) lock (s_off) { s_off.ForEach(Finish); s_off.Clear(); }
        else if (s_islands.TryRemove(island, out IslandMemos? ended)) Finish(ended);
    }

    private static void Finish(IslandMemos ended)
    {
        ended.m_ended = true;
        // Emptied, not only dropped: a thread that ran as the island may hold it until it next asks.
        ended.Forget();
        foreach (IIslandCache cache in ended.m_caches) GenerationCaches.Retire(cache);
    }

    /// <summary>Every island's, forgotten: one still being built remembers on from nothing.</summary>
    internal static void Reset()
    {
        foreach (IslandMemos memos in s_islands.Values) memos.Forget();
        End(0);
    }

    private void Forget()
    {
        lock (m_gate)
        {
            Clear();
            m_world = null;
            m_rules = null;
            m_standing = null;
        }
    }

    /// <summary>Every island's gates, forgotten (a generation's counters start again, a test).</summary>
    internal static void ForgetAllGates()
    {
        foreach (IslandMemos memos in s_islands.Values) memos.ForgetGates();
        lock (s_off) foreach (IslandMemos memos in s_off) memos.ForgetGates();
    }

    private void Clear()
    {
        foreach (IIslandCache cache in m_caches) cache.Clear();
    }

    /// <summary>How many answers are held (tests).</summary>
    internal static int Held(int island)
    {
        if (island != 0) return s_islands.TryGetValue(island, out IslandMemos? memos) ? memos.Count : 0;
        int n = 0;
        lock (s_off) foreach (IslandMemos off in s_off) n += off.Count;
        return n;
    }
    private int Count
    {
        get
        {
            int n = 0;
            foreach (IIslandCache cache in m_caches) n += cache.Count;
            return n;
        }
    }

    internal void Add(IIslandCache cache) => m_caches.Add(cache);

    /// <summary>One of them keeps <paramref name="bytes"/> more, by its estimate, or as many less.</summary>
    internal void Kept(long bytes)
    {
        if (m_island != 0 || System.Threading.Interlocked.Add(ref s_offBytes, bytes) <= BytesOffTheIslands || bytes < 0) return;
        lock (s_off) foreach (IslandMemos memos in s_off) memos.Clear();
    }
}

internal interface IIslandCache : IGenerationCacheStats
{
    int Count { get; }
    void Clear();
}

/// <summary>One of an island's memos (<see cref="IslandMemos"/>, which lets go of it). Read without a lock, by the island's thread and those
/// pricing or laying ahead for it. Reported beside every other memo of a generation (<see cref="GenerationCaches.Report"/>).</summary>
internal sealed class IslandCache<TKey, TVal> : IIslandCache, IGenerationCacheStats where TKey : notnull
{
    private readonly IslandMemos m_island;
    private readonly ConcurrentDictionary<TKey, TVal> m_map;
    private readonly int m_bytes;
    private long m_hit, m_miss, m_clears;
    private int m_peak, m_charged;

    internal IslandCache(IslandMemos island, string name, int bytesPerEntry, IEqualityComparer<TKey>? comparer = null)
    {
        Name = name;
        m_island = island;
        m_bytes = bytesPerEntry;
        m_map = comparer == null ? new() : new(comparer);
        island.Add(this);
    }

    public string Name { get; }
    public int Count => m_map.Count;

#if ROADS_TESTS
    internal IEnumerable<TVal> Values => m_map.Values;
    internal bool Holds(TKey key) => m_map.ContainsKey(key);
#endif

    internal bool TryGet(TKey key, out TVal value)
    {
        // Counted without a lock (the report's, a few lost where threads meet): this is read as the search runs.
        bool had = m_map.TryGetValue(key, out value!);
        if (DevBuild.Built)
        {
            if (had) m_hit++;
            else m_miss++;
        }
        return had;
    }

    /// <summary>Keeps <paramref name="value"/>, in place of what stood there; nothing once the island ended.</summary>
    internal void Set(TKey key, TVal value)
    {
        if (m_island.Ended) return;
        if (m_map.TryAdd(key, value)) Charge();
        else m_map[key] = value;
        if (m_island.Ended) Clear();
    }

    /// <summary>Keeps <paramref name="value"/>, or answers with what another thread kept meanwhile; once the island ended, only answers.</summary>
    internal TVal Add(TKey key, TVal value)
    {
        while (true)
        {
            if (m_island.Ended) return value;
            if (m_map.TryAdd(key, value))
            {
                Charge();
                if (m_island.Ended) Clear();
                return value;
            }
            if (m_map.TryGetValue(key, out TVal? existing)) return existing!;
        }
    }

    private void Charge()
    {
        System.Threading.Interlocked.Increment(ref m_charged);
        if (DevBuild.Built) GenerationCaches.ChargeTotal(m_bytes);
        m_island.Kept(m_bytes);
    }

    public void Clear()
    {
        if (!m_map.IsEmpty)
        {
            if (DevBuild.Built)
            {
                m_clears++;
                m_peak = Math.Max(m_peak, m_map.Count);
            }
            m_map.Clear();
        }
        long drained = System.Threading.Interlocked.Exchange(ref m_charged, 0);
        if (drained == 0) return;
        if (DevBuild.Built) GenerationCaches.ChargeTotal(-drained * m_bytes);
        m_island.Kept(-drained * m_bytes);
    }

    string IGenerationCacheStats.Policy => "the island's";
    int IGenerationCacheStats.BytesPerEntry => m_bytes;
    void IGenerationCacheStats.Forget() => Clear();
    void IGenerationCacheStats.Take(out long hit, out long miss, out long evict, out long clears, out int size, out int peak)
    {
        size = m_map.Count;
        (hit, miss, evict, clears, peak) = (m_hit, m_miss, 0L, m_clears, Math.Max(m_peak, size));
        m_hit = m_miss = m_clears = 0;
        m_peak = size;
    }
}
