using System;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>How a <see cref="CacheBudget"/> makes room once it is full: <see cref="None"/> never (unbounded),
/// <see cref="ClearAll"/> forgets everything its caches hold and starts again (the pieces' and ends' memo today), <see cref="Fifo"/>
/// forgets the entry made first, <see cref="Lru"/> the one asked least recently.</summary>
internal enum CacheEviction { None, ClearAll, Fifo, Lru }

/// <summary>
/// What every memo cache is stamped with, and cleared when it changes (one place, in <see cref="GenerationCache{TKey,TVal}.Enter"/>):
/// the settings the answers were made under (<see cref="Fingerprint"/>), the network they were made on (RoadNetworkGenerator.IslandNetworkVersion
/// where the cache is per network version) and the world they were made in (where the cache is per world). A cache stamped this way
/// never serves an answer made under other settings, another network or another world; the stamp is the key's settings part, held
/// once per cache instead of in every key.
/// </summary>
internal static class CacheRules
{
    private static int s_epoch;

    /// <summary>The settings the answers are made under, beside the road rules record a cache is entered with (<see cref="GenerationCache{TKey,TVal}.Enter"/>,
    /// compared value for value): the biome overrides are one table, so a process has one set unless the tests swap the exceptions or
    /// <see cref="Changed"/> is called.</summary>
    internal static int Fingerprint()
    {
#if ROADS_TESTS
        unchecked { return s_epoch * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(LocationRules.TestExceptions); }
#else
        return s_epoch;
#endif
    }

    /// <summary>The settings changed (a test, an experiment): every cache forgets what it holds.</summary>
    internal static void Changed()
    {
        System.Threading.Interlocked.Increment(ref s_epoch);
        GenerationCaches.ForgetAll();
    }
}

/// <summary>
/// How much a group of caches may hold, and who goes when it is full: one rule, whether the group is one cache (its own bound, in
/// entries) or all of them (one limit, in estimated bytes). A cache asks <see cref="Trim"/> for room before it adds an entry; the
/// budget evicts by its policy across its members: the oldest entry made (<see cref="CacheEviction.Fifo"/>) or asked
/// (<see cref="CacheEviction.Lru"/>) of any of them, or all of them at once (<see cref="CacheEviction.ClearAll"/>).
/// </summary>
internal sealed class CacheBudget
{
    private readonly object m_lock = new();
    private readonly List<WeakReference<IBudgeted>> m_members = new();
    private long m_used;

    internal CacheBudget(long max, CacheEviction eviction, bool inBytes)
    {
        Max = max;
        Eviction = eviction;
        InBytes = inBytes;
    }

    internal long Max { get; }
    internal CacheEviction Eviction { get; }
    /// <summary>Whether it counts estimated bytes (every cache's per-entry estimate) rather than entries.</summary>
    internal bool InBytes { get; }
    internal long Used => System.Threading.Interlocked.Read(ref m_used);

    internal void Join(IBudgeted cache) { lock (m_lock) m_members.Add(new WeakReference<IBudgeted>(cache)); }
    internal void Charge(long delta) => System.Threading.Interlocked.Add(ref m_used, delta);

    /// <summary>Makes room for one more entry of <paramref name="cost"/> (in the budget's unit) added by <paramref name="caller"/>.</summary>
    internal void Trim(IBudgeted caller, long cost)
    {
        if (Eviction == CacheEviction.None || Max <= 0) return;
        lock (m_lock)
        {
            while (Used + cost > Max)
            {
                if (Eviction == CacheEviction.ClearAll)
                {
                    foreach (var w in m_members) if (w.TryGetTarget(out IBudgeted? c)) c.EvictAll();
                    return;
                }
                IBudgeted? oldest = null;
                long at = long.MaxValue;
                for (int i = m_members.Count - 1; i >= 0; i--)
                {
                    if (!m_members[i].TryGetTarget(out IBudgeted? c)) { m_members.RemoveAt(i); continue; }
                    if (c.OldestTick(out long t) && t < at) { at = t; oldest = c; }
                }
                if (oldest == null || !oldest.EvictOldest()) return;
            }
        }
    }
}

internal interface IBudgeted
{
    /// <summary>The tick of the entry this cache would evict first (made or asked first, by its order), if it holds any.</summary>
    bool OldestTick(out long tick);
    bool EvictOldest();
    void EvictAll();
}

/// <summary>
/// One memo cache of a generation, with its scope, budget, eviction policy and counters in one place. Thread safe (one lock; a
/// per-thread cache never contends). Cleared by <see cref="Clear"/> or, stamped, by <see cref="Enter"/> when the settings, the
/// network version or the world it was made under change. Counted: hits, misses, evictions (entries pushed out by a budget),
/// clears, size and the peak size; <see cref="GenerationCaches.Report"/> logs one "[cache] name ..." line per name at the end of a
/// generation (every thread's cache of that name together; peak is the largest one). What an island's searches remember together is
/// an <see cref="IslandCache{TKey, TVal}"/> (<see cref="IslandMemos"/>), reported here with the rest.
/// </summary>
internal sealed class GenerationCache<TKey, TVal> : IGenerationCacheStats, IBudgeted where TKey : notnull
{
    private struct Entry { public TKey Key; public TVal Value; public long Tick; }

    private readonly object m_lock = new();
    private readonly Dictionary<TKey, LinkedListNode<Entry>> m_map;
    private readonly LinkedList<Entry> m_order = new();
    private readonly CacheBudget? m_budget;
    private readonly CacheEviction m_ordering;
    private readonly int m_bytes;
    private readonly long m_cost;
    private bool m_stamped;
    private int m_stampNetwork, m_stampRules;
    private RoadRules? m_stampRoadRules;
    private object? m_stampWorld;
    private long m_hit, m_miss, m_evict, m_clears;
    private int m_peak;

    /// <param name="name">The name its log line carries.</param>
    /// <param name="bound">The most entries held (0: no bound) with the policy the release uses; an experiment (<see cref="GenerationCaches"/>)
    /// may replace both, or put every cache under one shared budget.</param>
    /// <param name="bytesPerEntry">Its estimate of what an entry holds, bytes (the shared budget's unit, the report's sizes).</param>
    internal GenerationCache(string name, int bound, CacheEviction eviction, int bytesPerEntry, IEqualityComparer<TKey>? comparer = null, CacheBudget? shared = null)
    {
        Name = name;
        m_bytes = bytesPerEntry;
        (m_budget, m_ordering) = shared != null ? (shared, shared.Eviction) : GenerationCaches.Budget(name, bound, eviction);
        m_cost = m_budget != null && m_budget.InBytes ? bytesPerEntry : 1;
        m_map = new Dictionary<TKey, LinkedListNode<Entry>>(comparer);
        m_budget?.Join(this);
        GenerationCaches.Register(this);
    }

    public string Name { get; }
    /// <summary>The network version the entries were made on (the last <see cref="Enter"/>).</summary>
    internal int Network { get { lock (m_lock) return m_stampNetwork; } }
    public int Count { get { lock (m_lock) return m_map.Count; } }
    public long Hits => m_hit;
    public long Misses => m_miss;
    public long Evictions => m_evict;
    public long Clears => m_clears;
    public int Peak { get { lock (m_lock) return m_peak; } }

    /// <summary>Forgets everything held when the stamp (settings, network version, world) is not the one the entries were made under,
    /// and keeps the new one. Call before every <see cref="TryGet"/> / <see cref="Set"/>; null/0 where the cache does not depend on it;
    /// <paramref name="roadRules"/> the record the answers are made under (RoadRules), compared value for value.</summary>
    internal void Enter(int network = 0, object? world = null, RoadRules? roadRules = null)
    {
        int rules = CacheRules.Fingerprint();
        lock (m_lock)
        {
            if (m_stamped && m_stampNetwork == network && m_stampRules == rules && ReferenceEquals(m_stampWorld, world)
                && Equals(m_stampRoadRules, roadRules)) return;
            if (m_map.Count > 0) ClearLocked();
            m_stamped = true;
            m_stampNetwork = network;
            m_stampRules = rules;
            m_stampWorld = world;
            m_stampRoadRules = roadRules;
        }
    }

    internal bool TryGet(TKey key, out TVal value)
    {
        lock (m_lock)
        {
            if (m_map.TryGetValue(key, out LinkedListNode<Entry>? node))
            {
                m_hit++;
                if (m_ordering == CacheEviction.Lru)
                {
                    node.Value = new Entry { Key = key, Value = node.Value.Value, Tick = GenerationCaches.Tick() };
                    if (node != m_order.Last) { m_order.Remove(node); m_order.AddLast(node); }
                }
                value = node.Value.Value;
                return true;
            }
            m_miss++;
            value = default!;
            return false;
        }
    }

    /// <summary>Keeps <paramref name="value"/> under <paramref name="key"/> (an entry already there is replaced in place), making room
    /// first by the budget's policy.</summary>
    internal void Set(TKey key, TVal value)
    {
        if (m_budget != null && !Contains(key)) m_budget.Trim(this, m_cost);
        lock (m_lock) SetLocked(key, value);
    }

    private void SetLocked(TKey key, TVal value)
    {
        if (m_map.TryGetValue(key, out LinkedListNode<Entry>? node)) { node.Value = new Entry { Key = key, Value = value, Tick = node.Value.Tick }; return; }
        LinkedListNode<Entry> added = new(new Entry { Key = key, Value = value, Tick = GenerationCaches.Tick() });
        m_map.Add(key, added);
        m_order.AddLast(added);
        Charge(1);
        if (m_map.Count > m_peak) m_peak = m_map.Count;
    }

    private void Charge(int entries)
    {
        m_budget?.Charge(entries * m_cost);
        GenerationCaches.ChargeTotal((long)entries * m_bytes);
    }

    /// <summary>Whether <paramref name="key"/> is held (not counted).</summary>
    internal bool Contains(TKey key) { lock (m_lock) return m_map.ContainsKey(key); }

    /// <summary>Forgets every entry (the cache keeps its stamp and its counters).</summary>
    internal void Clear() { lock (m_lock) ClearLocked(); }

    private void ClearLocked()
    {
        if (m_map.Count == 0) return;
        m_clears++;
        Charge(-m_map.Count);
        m_map.Clear();
        m_order.Clear();
    }

    void IGenerationCacheStats.Forget() => Clear();
    int IGenerationCacheStats.BytesPerEntry => m_bytes;

    bool IBudgeted.OldestTick(out long tick)
    {
        lock (m_lock)
        {
            tick = m_order.First?.Value.Tick ?? 0;
            return m_order.First != null;
        }
    }

    bool IBudgeted.EvictOldest()
    {
        lock (m_lock)
        {
            LinkedListNode<Entry>? oldest = m_order.First;
            if (oldest == null) return false;
            m_map.Remove(oldest.Value.Key);
            m_order.RemoveFirst();
            m_evict++;
            Charge(-1);
            return true;
        }
    }

    void IBudgeted.EvictAll()
    {
        lock (m_lock)
        {
            m_evict += m_map.Count;
            Charge(-m_map.Count);
            m_map.Clear();
            m_order.Clear();
        }
    }

    void IGenerationCacheStats.Take(out long hit, out long miss, out long evict, out long clears, out int size, out int peak)
    {
        lock (m_lock)
        {
            hit = m_hit; miss = m_miss; evict = m_evict; clears = m_clears; size = m_map.Count; peak = m_peak;
            m_hit = m_miss = m_evict = m_clears = 0;
            m_peak = m_map.Count;
        }
    }

    string IGenerationCacheStats.Policy => m_budget == null || m_budget.Eviction == CacheEviction.None ? "unbounded"
        : $"{m_budget.Eviction}/{m_budget.Max}{(m_budget.InBytes ? "B-shared" : "")}";
}

internal interface IGenerationCacheStats
{
    string Name { get; }
    string Policy { get; }
    int BytesPerEntry { get; }
    void Forget();
    void Take(out long hit, out long miss, out long evict, out long clears, out int size, out int peak);
}

/// <summary>The registry of the generation's caches: the one "[cache]" log line per name, and the experiment switches.</summary>
internal static class GenerationCaches
{
    private static readonly object s_lock = new();
    private static readonly List<WeakReference<IGenerationCacheStats>> s_all = new();
    private static long s_tick, s_totalBytes, s_peakBytes;

    internal static long Tick() => System.Threading.Interlocked.Increment(ref s_tick);

    internal static void ChargeTotal(long bytes)
    {
        long now = System.Threading.Interlocked.Add(ref s_totalBytes, bytes);
        if (bytes > 0 && now > System.Threading.Interlocked.Read(ref s_peakBytes)) System.Threading.Interlocked.Exchange(ref s_peakBytes, now);
    }

    internal static void Register(IGenerationCacheStats cache)
    {
        lock (s_lock) s_all.Add(new WeakReference<IGenerationCacheStats>(cache));
    }

    /// <summary>What the caches let go of since the last report counted, by name (<see cref="Retire"/>).</summary>
    private static readonly Dictionary<string, (long hit, long miss, long evict, long clears, long size, int peak, int n, string policy, int bytes)> s_retired = new(StringComparer.Ordinal);

    /// <summary><paramref name="cache"/> is let go of for good (an island's end): what it counted stays for the next report.</summary>
    internal static void Retire(IGenerationCacheStats cache)
    {
        lock (s_lock)
        {
            if (s_all.RemoveAll(w => !w.TryGetTarget(out IGenerationCacheStats? c) || ReferenceEquals(c, cache)) > 0) Count(s_retired, cache);
        }
    }

    private static void Count(IDictionary<string, (long hit, long miss, long evict, long clears, long size, int peak, int n, string policy, int bytes)> by, IGenerationCacheStats c)
    {
        c.Take(out long hit, out long miss, out long evict, out long clears, out int size, out int peak);
        by.TryGetValue(c.Name, out var t);
        by[c.Name] = (t.hit + hit, t.miss + miss, t.evict + evict, t.clears + clears, t.size + size, Math.Max(t.peak, peak), t.n + 1, c.Policy, c.BytesPerEntry);
    }

    /// <summary>Every cache forgets everything it holds (the settings changed: <see cref="CacheRules.Changed"/>).</summary>
    internal static void ForgetAll()
    {
        lock (s_lock)
            foreach (var w in s_all)
                if (w.TryGetTarget(out IGenerationCacheStats? c)) c.Forget();
    }

    /// <summary>The budget a cache of <paramref name="name"/> lives under, and how its entries are ordered (by asking for an LRU budget, by making otherwise).</summary>
    internal static (CacheBudget? budget, CacheEviction ordering) Budget(string name, int bound, CacheEviction eviction)
    {
        if (bound <= 0 || eviction == CacheEviction.None) return (null, CacheEviction.Fifo);
        return (new CacheBudget(bound, eviction, inBytes: false), eviction == CacheEviction.Lru ? CacheEviction.Lru : CacheEviction.Fifo);
    }

    /// <summary>One "[cache] name hit= miss= evict= size= peak=" line per cache name since the last report (every thread's cache of that
    /// name together: size is their sum, peak the largest one), counters then reset; the estimated total held and its peak; and the
    /// process's peak memory.</summary>
    internal static List<string> Report()
    {
        var by = new SortedDictionary<string, (long hit, long miss, long evict, long clears, long size, int peak, int n, string policy, int bytes)>(StringComparer.Ordinal);
        lock (s_lock)
        {
            foreach (var kv in s_retired) by[kv.Key] = kv.Value;
            s_retired.Clear();
            for (int i = s_all.Count - 1; i >= 0; i--)
            {
                if (!s_all[i].TryGetTarget(out IGenerationCacheStats? c)) { s_all.RemoveAt(i); continue; }
                Count(by, c);
            }
        }
        var lines = new List<string>();
        foreach (var kv in by)
        {
            var t = kv.Value;
            lines.Add($"[cache] {kv.Key} hit={t.hit} miss={t.miss} evict={t.evict} size={t.size} peak={t.peak} clears={t.clears} instances={t.n} policy={t.policy} estBytesPerEntry={t.bytes}");
        }
        lines.Add($"[cache] total estHeldMB={System.Threading.Interlocked.Read(ref s_totalBytes) >> 20} estPeakMB={System.Threading.Interlocked.Read(ref s_peakBytes) >> 20} estPeakKB={System.Threading.Interlocked.Read(ref s_peakBytes) >> 10}");
        using (var p = System.Diagnostics.Process.GetCurrentProcess())
            lines.Add($"[cache] process peakWorkingSetMB={p.PeakWorkingSet64 >> 20} peakPagedMB={p.PeakPagedMemorySize64 >> 20} workingSetMB={p.WorkingSet64 >> 20} gcHeapMB={GC.GetTotalMemory(false) >> 20}");
        return lines;
    }
}
