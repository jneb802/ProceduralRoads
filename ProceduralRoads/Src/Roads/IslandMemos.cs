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
/// nothing. Off the islands (a manual road, the main thread) there is one more, number 0: a manual
/// road ends it as its search begins and as it ends, whatever comes of its plan (ManualRoads.EndSearch, ManualRoads.Prepare), as its
/// structures join the network and once it is stored (ManualRoads.ForgetSearch), so a later road reads them as they stand.
/// </summary>
internal sealed class IslandMemos
{
    private static readonly ConcurrentDictionary<int, IslandMemos> s_islands = new();
    [ThreadStatic] private static IslandMemos? t_mine;
    private readonly int m_island;
    private volatile bool m_ended;
    internal bool Ended => m_ended;
    private readonly List<IIslandCache> m_caches = new();
    private readonly object m_gate = new();
    private volatile WorldGenerator? m_world;
    private RoadRules? m_rules;
    private int m_settings;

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
        Gates = new(this, "gates", 2200);
        PinnedGates = new(this, "pinnedGates", 1000);
        Priced = new(this, "priced", 200);
        Models = new(this, "models", 1000);
        Leaving = new(this, "leaving", 250);
        Structures = new(this, "structures", 17000);
    }

    /// <summary>Island <paramref name="island"/> starts being built (RoadNetworkGenerator.BuildIsland), remembering nothing yet.</summary>
    internal static void Begin(int island)
    {
        End(island);
        s_islands[island] = Kept(island);
    }

    private static IslandMemos Kept(int island)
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
            if (me == 0) return t_mine = s_islands.GetOrAdd(0, Kept);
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
        if (!mine.m_ended && !mine.Holds(world, rules)) mine.Turn(world, rules);
        return mine;
    }

    private bool Holds(WorldGenerator world, RoadRules rules)
        => ReferenceEquals(m_world, world) && (ReferenceEquals(m_rules, rules) || Equals(m_rules, rules)) && m_settings == CacheRules.Fingerprint();

    private void Turn(WorldGenerator world, RoadRules rules)
    {
        lock (m_gate)
        {
            if (Holds(world, rules)) return;
            Clear();
            m_rules = rules;
            m_settings = CacheRules.Fingerprint();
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
        if (!s_islands.TryRemove(island, out IslandMemos? ended)) return;
        ended.m_ended = true;
        // Emptied, not only dropped: a thread that ran as the island may hold it until it next asks.
        ended.Forget();
        foreach (IIslandCache cache in ended.m_caches) GenerationCaches.Retire(cache);
    }

    /// <summary>Every island's, forgotten: one still being built remembers on from nothing.</summary>
    internal static void Reset()
    {
        foreach (IslandMemos memos in s_islands.Values) memos.Forget();
    }

    private void Forget()
    {
        lock (m_gate)
        {
            Clear();
            m_world = null;
            m_rules = null;
        }
    }

    /// <summary>Every island's gates, forgotten (a generation's counters start again, a test).</summary>
    internal static void ForgetAllGates()
    {
        foreach (IslandMemos memos in s_islands.Values) memos.ForgetGates();
    }

    private void Clear()
    {
        foreach (IIslandCache cache in m_caches) cache.Clear();
    }

    /// <summary>How many answers are held (tests).</summary>
    internal static int Held(int island) => s_islands.TryGetValue(island, out IslandMemos? memos) ? memos.Count : 0;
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

    [System.Diagnostics.Conditional(DevBuild.Symbol)]
    private void Charge()
    {
        System.Threading.Interlocked.Increment(ref m_charged);
        GenerationCaches.ChargeTotal(m_bytes);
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
        if (DevBuild.Built)
        {
            long drained = System.Threading.Interlocked.Exchange(ref m_charged, 0);
            if (drained != 0) GenerationCaches.ChargeTotal(-drained * m_bytes);
        }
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
