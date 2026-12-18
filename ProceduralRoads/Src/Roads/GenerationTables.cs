using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace ProceduralRoads;

/// <summary>Where a <see cref="GenerationTable{TKey,TValue}"/> keeps its entries (<see cref="GenerationTables.Backend"/>).</summary>
internal enum TableBackend
{
    /// <summary>In blocks the generation allocates itself, outside the managed heap: given back to the operating system when
    /// the generation ends, never scanned by the collector, and reused between tables while it runs.</summary>
    Native,
    /// <summary>A managed <see cref="Dictionary{TKey,TValue}"/>, dropped with its table.</summary>
    Managed,
}

/// <summary>
/// The one owner of where a generation's big memo tables are kept (docs/OWNERS.md). Every such table is a
/// <see cref="GenerationTable{TKey,TValue}"/>; none touches the blocks or Marshal itself. The game's collector (Unity Mono) keeps
/// every heap block it ever grew, so a table churned per road stretch costs its peak again in heap that is never given back;
/// a table kept here (<see cref="TableBackend.Native"/>) is given back when the generation ends (<see cref="End"/>), and while it
/// runs a table let go of (<see cref="GenerationTable{TKey,TValue}.Release"/> or <see cref="GenerationTable{TKey,TValue}.Dispose"/>)
/// hands its block to the next table of the same entries. Which backend is decided by <see cref="Backend"/> alone: changing that
/// one line swaps every table, with no other change; the tables answer the same either way (GenerationTableTests runs every
/// behaviour on both).
/// <para>
/// Unmanaged-memory discipline:
/// (1) Every native block pointer is owned by one <see cref="NativeTable{TKey,TValue}"/> or one <see cref="Pool"/> at a time
///     and released via atomic <see cref="Interlocked.Exchange(ref IntPtr, IntPtr)"/> so concurrent/duplicate release,
///     <see cref="IDisposable.Dispose"/>, and finalization can never double-free.
/// (2) Deterministic <see cref="GenerationTable{TKey,TValue}.Release"/> and <see cref="GenerationTable{TKey,TValue}.Dispose"/>
///     suppress finalization via <see cref="GC.SuppressFinalize"/> so hot-path tables incur zero finalizer-queue overhead;
///     reusing a released table re-registers finalization before publishing a newly rented block, keeping the finalizer as a
///     leak safety net for abandoned/exceptional tables.
/// (3) Every raw-pointer dereference pins <c>this</c> with <see cref="GC.KeepAlive"/> so eager JIT/GC finalization cannot free
///     a block while an instance method is still reading or writing through its pointer.
/// (4) Growth (<c>Grow</c>) allocates and rehashes into the new block before committing fields, returning the new block on any
///     exception so neither the old nor the new block is ever leaked and table state stays intact.
/// (5) <see cref="GC.AddMemoryPressure"/> / <see cref="GC.RemoveMemoryPressure"/> is intentionally NOT called: Unity's Mono
///     runtime uses the conservative Boehm GC (where memory pressure is either a no-op or triggers extra stop-the-world /
///     incremental sweeps), while these native blocks are bounded by <see cref="MaxPooledBytes"/> (64 MiB per layout) and
///     deterministically freed by <see cref="IslandBuilt"/>, <see cref="Trim"/>, and <see cref="End"/>.
/// </para>
/// </summary>
internal static class GenerationTables
{
    /// <summary>THE backend switch: every generation table's storage. One line to swap back to managed dictionaries.</summary>
    internal static readonly TableBackend Backend = TableBackend.Native;

    private static readonly object s_lock = new();
    private static readonly List<Pool> s_pools = new();
    private static int s_open;
    private static long s_held, s_peak, s_liveBlocks;

#if ROADS_TESTS
    /// <summary>Tests only: optional native allocator override (e.g., to inject <see cref="OutOfMemoryException"/> mid-grow).
    /// The game always allocates via <see cref="Marshal.AllocHGlobal(IntPtr)"/>.</summary>
    internal static Func<long, IntPtr>? AllocatorForTests { get; set; }
#endif

    /// <summary>Bytes allocated outside the managed heap and not yet freed (held by tables, or pooled for the next one).</summary>
    internal static long Held => Interlocked.Read(ref s_held);

    /// <summary>Count of live native blocks currently allocated outside the managed heap and not yet freed.</summary>
    internal static long LiveBlocks => Interlocked.Read(ref s_liveBlocks);

    /// <summary>The most held at once since the generation began (<see cref="Begin"/>).</summary>
    internal static long Peak { get { lock (s_lock) return s_peak; } }

    /// <summary>A generation begins (RoadNetworkGenerator's island workers): blocks let go of are kept for the next table until
    /// <see cref="End"/>. Outside a generation a block let go of is freed at once.</summary>
    internal static void Begin()
    {
        lock (s_lock) { if (s_open++ == 0) { s_peak = Interlocked.Read(ref s_held); s_freedByIslands = 0; } }
    }

    /// <summary>What <see cref="IslandBuilt"/> freed since the generation began, for its memory line.</summary>
    private static long s_freedByIslands;

    /// <summary>An island is built (RoadNetworkGenerator.LetGoOfIsland, on its worker's thread; other islands may still run): every
    /// pooled block is freed now, given back to the operating system, not kept to the generation's end; a table still running rents
    /// a new block when it needs one. A block a table holds is not touched. Nothing outside a generation (nothing is pooled).</summary>
    internal static void IslandBuilt()
    {
        long freed = FreePooled(endsGeneration: false);
        lock (s_lock) s_freedByIslands += freed;
    }

    /// <summary>Frees every currently pooled block back to the operating system without changing whether a generation is open.
    /// Live blocks held by active tables are untouched. Returns bytes freed.</summary>
    internal static long Trim()
    {
        var freeing = new List<(IntPtr at, long bytes)>();
        lock (s_lock)
        {
            foreach (Pool pool in s_pools)
            {
                freeing.AddRange(pool.Free);
                pool.Free.Clear();
                pool.PooledBytes = 0;
            }
        }
        return FreeBlocks(freeing);
    }

    /// <summary>The generation has ended and no thread asks its tables any more (its island workers and the layouts laid ahead
    /// have stopped): every pooled block is freed, given back to the operating system. A block a table still holds is not
    /// touched (it is freed when that table lets go of it, or by its finalizer). Returns the generation's memory line.</summary>
    internal static string End()
    {
        long peak, byIslands;
        lock (s_lock) { peak = s_peak; byIslands = s_freedByIslands; }
        long freed = FreePooled(endsGeneration: true);
        long held = Held;
        return $"[ROADS] memory: generation tables ({(Backend == TableBackend.Native ? "native" : "managed")}) peak {peak >> 20} MB, " +
               $"freed {byIslands >> 20} MB as islands were built and {freed >> 20} MB at the end, {held >> 20} MB still held";
    }

    /// <summary>Frees every pooled block: while a generation runs (<see cref="IslandBuilt"/>), or as the last open generation ends
    /// (<paramref name="endsGeneration"/>: <see cref="End"/>). Returns the bytes freed.</summary>
    private static long FreePooled(bool endsGeneration)
    {
        var freeing = new List<(IntPtr at, long bytes)>();
        lock (s_lock)
        {
            bool free = endsGeneration ? s_open > 0 && --s_open == 0 : s_open > 0;
            if (free)
                foreach (Pool pool in s_pools) { freeing.AddRange(pool.Free); pool.Free.Clear(); pool.PooledBytes = 0; }
        }
        return FreeBlocks(freeing);
    }

    private static long FreeBlocks(List<(IntPtr at, long bytes)> freeing)
    {
        long freed = 0;
        foreach (var (at, bytes) in freeing)
        {
            if (at == IntPtr.Zero) continue;
            Marshal.FreeHGlobal(at);
            Interlocked.Add(ref s_held, -bytes);
            Interlocked.Decrement(ref s_liveBlocks);
            freed += bytes;
        }
        return freed;
    }

    /// <summary>The most free bytes one layout's pool keeps for reuse while a generation runs (64 MiB), and the most pooled
    /// blocks kept at any single byte size: beyond that a released or grown-past block is freed to the operating system at once
    /// instead of sitting idle across concurrent islands until one finishes.</summary>
    internal const long MaxPooledBytes = 64L << 20;
    private const int MaxPooledPerSize = 4;

    /// <summary>The blocks let go of by tables of one entry layout, for the next table of that layout only: a block never
    /// changes its entries' layout, so its stamps stay where its tables read them.</summary>
    internal sealed class Pool
    {
        internal readonly List<(IntPtr at, long bytes)> Free = new();
        internal long PooledBytes;
        internal long Pooled
        {
            get { lock (s_lock) return PooledBytes; }
        }
    }

    internal static Pool NewPool()
    {
        var pool = new Pool();
        lock (s_lock) s_pools.Add(pool);
        return pool;
    }

    /// <summary>A block of at least <paramref name="bytes"/> for a table of <paramref name="pool"/>'s layout: the smallest pooled
    /// one that fits, else a new one (<paramref name="fresh"/>: its bytes are not set).</summary>
    internal static IntPtr Rent(Pool pool, long bytes, out long got, out bool fresh)
    {
        if (bytes <= 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        lock (s_lock)
        {
            List<(IntPtr at, long bytes)> free = pool.Free;
            int best = -1;
            for (int i = 0; i < free.Count; i++)
                if (free[i].bytes >= bytes && (best < 0 || free[i].bytes < free[best].bytes)) best = i;
            if (best >= 0)
            {
                var (at, b) = free[best];
                free[best] = free[free.Count - 1];
                free.RemoveAt(free.Count - 1);
                pool.PooledBytes -= b;
                got = b; fresh = false;
                return at;
            }
        }
#if ROADS_TESTS
        Func<long, IntPtr>? allocator = AllocatorForTests;
        IntPtr made = allocator != null ? allocator(bytes) : Marshal.AllocHGlobal(new IntPtr(bytes));
#else
        IntPtr made = Marshal.AllocHGlobal(new IntPtr(bytes));
#endif
        if (made == IntPtr.Zero) throw new OutOfMemoryException($"Native allocation of {bytes} bytes returned null.");
        long nowHeld = Interlocked.Add(ref s_held, bytes);
        Interlocked.Increment(ref s_liveBlocks);
        lock (s_lock)
        {
            if (nowHeld > s_peak) s_peak = nowHeld;
        }
        got = bytes; fresh = true;
        return made;
    }

    /// <summary>A table lets go of its block: pooled for the next table of its layout while a generation runs and the pool
    /// stays within <see cref="MaxPooledBytes"/> / <see cref="MaxPooledPerSize"/>, else freed at once.</summary>
    internal static void Return(Pool pool, IntPtr at, long bytes)
    {
        if (at == IntPtr.Zero) return;
        bool open = false;
        lock (s_lock)
        {
            if (s_open > 0)
            {
                open = true;
                if (pool.PooledBytes + bytes <= MaxPooledBytes)
                {
                    int same = 0;
                    var free = pool.Free;
                    for (int i = 0; i < free.Count; i++) if (free[i].bytes == bytes) same++;
                    if (same < MaxPooledPerSize)
                    {
                        free.Add((at, bytes));
                        pool.PooledBytes += bytes;
                        return;
                    }
                }
            }
        }
        Free(at, bytes);
        if (open) lock (s_lock) s_freedByIslands += bytes;
    }

    /// <summary>Frees a block outright (outside a generation, or a table never let go of, from its finalizer).</summary>
    internal static void Free(IntPtr at, long bytes)
    {
        if (at == IntPtr.Zero) return;
        Marshal.FreeHGlobal(at);
        Interlocked.Add(ref s_held, -bytes);
        Interlocked.Decrement(ref s_liveBlocks);
    }
}

/// <summary>
/// One of a generation's big memo tables (<see cref="GenerationTables"/>): a key's value, set and read as a Dictionary's, by one
/// thread at a time. Its storage is <see cref="GenerationTables.Backend"/>'s; <see cref="Release"/> lets go of it when its owner is
/// done (a road's stretch, an approach, an arrival), and the table is empty after, taking new storage if asked again.
/// <see cref="Dispose"/> permanently releases storage (idempotent; subsequent reads/writes throw <see cref="ObjectDisposedException"/>).
/// </summary>
internal sealed class GenerationTable<TKey, TValue> : IDisposable where TKey : unmanaged, IEquatable<TKey> where TValue : unmanaged
{
    private readonly NativeTable<TKey, TValue>? m_native;
    private Dictionary<TKey, TValue>? m_managed;
    private int m_disposed;

    internal GenerationTable() : this(GenerationTables.Backend) { }

    /// <summary>A table on <paramref name="backend"/> (tests: every behaviour on both).</summary>
    internal GenerationTable(TableBackend backend)
    {
        if (backend == TableBackend.Native) m_native = new NativeTable<TKey, TValue>();
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref m_disposed) != 0)
            throw new ObjectDisposedException(nameof(GenerationTable<TKey, TValue>));
    }

    internal int Count => Volatile.Read(ref m_disposed) != 0 ? 0 : (m_native != null ? m_native.Count : m_managed?.Count ?? 0);

    internal bool TryGet(in TKey key, out TValue value)
    {
        ThrowIfDisposed();
        if (m_native != null) return m_native.TryGet(key, out value);
        if (m_managed != null) return m_managed.TryGetValue(key, out value);
        value = default;
        return false;
    }

    /// <summary>Sets <paramref name="key"/>'s value, adding it where it is not held.</summary>
    internal void Set(in TKey key, in TValue value)
    {
        ThrowIfDisposed();
        if (m_native != null) m_native.Set(key, value);
        else (m_managed ??= new Dictionary<TKey, TValue>())[key] = value;
    }

    /// <summary>Lets go of the table's storage; it is empty after (and may be used again unless disposed).</summary>
    internal void Release()
    {
        if (m_native != null) m_native.Release();
        else m_managed = null;
    }

    /// <summary>Permanently releases storage and suppresses finalization. Safe to call multiple times.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref m_disposed, 1);
        if (m_native != null) m_native.Dispose();
        else m_managed = null;
    }

#if ROADS_TESTS
    /// <summary>Tests: as if the native block's stamp had been taken <paramref name="stamp"/> times (its wrap); nothing on managed.</summary>
    internal void AgeForTests(uint stamp)
    {
        ThrowIfDisposed();
        m_native?.AgeForTests(stamp);
    }

    /// <summary>Tests: the bytes pooled for this table's entry layout (native), 0 on managed.</summary>
    internal static long PooledForTests => NativeTable<TKey, TValue>.Pooled;
#endif
}

/// <summary>
/// <see cref="GenerationTables"/>' native storage for one <see cref="GenerationTable{TKey,TValue}"/>: open addressing with linear
/// probing in one block, a slot empty unless its stamp is the block's current one, so a reused block needs no clearing (its stamp
/// is taken afresh by each table; when it wraps, every slot is cleared). Blocks are pooled per entry layout (one pool per
/// <typeparamref name="TKey"/>, <typeparamref name="TValue"/>), never handed to a table of another layout.
/// </summary>
internal sealed unsafe class NativeTable<TKey, TValue> : IDisposable where TKey : unmanaged, IEquatable<TKey> where TValue : unmanaged
{
    private struct Entry { public TKey Key; public TValue Value; public uint Stamp; }

    private static readonly GenerationTables.Pool s_pool = GenerationTables.NewPool();
#if ROADS_TESTS
    internal static long Pooled => s_pool.Pooled;
#endif

    /// <summary>The block's header: the stamp its live slots carry (kept with the block from table to table).</summary>
    private const int Header = 16;
    private const int FirstCapacity = 64;
    private const int MaxCapacity = 1 << 28; // power-of-two cap to prevent int overflow on doubling

    private IntPtr m_block;
    private long m_bytes;
    private Entry* m_slots;
    private int m_mask, m_count, m_limit;
    private uint m_stamp;
    private int m_disposed;
    private bool m_finalizerSuppressed;

    internal int Count => m_count;

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref m_disposed) != 0)
            throw new ObjectDisposedException(nameof(NativeTable<TKey, TValue>));
    }

    internal bool TryGet(in TKey key, out TValue value)
    {
        ThrowIfDisposed();
        Entry* slots = m_slots;
        if (slots != null)
        {
            int mask = m_mask;
            uint stamp = m_stamp;
            for (int i = key.GetHashCode() & mask; ; i = (i + 1) & mask)
            {
                Entry* e = slots + i;
                if (e->Stamp != stamp) break;
                if (e->Key.Equals(key)) { value = e->Value; GC.KeepAlive(this); return true; }
            }
            GC.KeepAlive(this);
        }
        value = default;
        return false;
    }

    internal void Set(in TKey key, in TValue value)
    {
        ThrowIfDisposed();
        if (m_slots == null) Take(FirstCapacity);
        else if (m_count + 1 > m_limit) Grow();
        Put(key, value);
    }

    private void Put(in TKey key, in TValue value)
    {
        Entry* slots = m_slots;
        int mask = m_mask;
        uint stamp = m_stamp;
        for (int i = key.GetHashCode() & mask; ; i = (i + 1) & mask)
        {
            Entry* e = slots + i;
            if (e->Stamp != stamp) { e->Key = key; e->Value = value; e->Stamp = stamp; m_count++; GC.KeepAlive(this); return; }
            if (e->Key.Equals(key)) { e->Value = value; GC.KeepAlive(this); return; }
        }
    }

    private static void PutInto(Entry* slots, int mask, uint stamp, ref int count, in TKey key, in TValue value)
    {
        for (int i = key.GetHashCode() & mask; ; i = (i + 1) & mask)
        {
            Entry* e = slots + i;
            if (e->Stamp != stamp) { e->Key = key; e->Value = value; e->Stamp = stamp; count++; return; }
            if (e->Key.Equals(key)) { e->Value = value; return; }
        }
    }

    private static void RentBlock(int capacity, out IntPtr block, out long got, out Entry* slots, out uint nextStamp, out int cap)
    {
        if (capacity <= 0 || capacity > MaxCapacity)
            throw new OutOfMemoryException($"NativeTable capacity {capacity} exceeds limit {MaxCapacity}.");
        long want = checked(Header + (long)capacity * sizeof(Entry));
        block = GenerationTables.Rent(s_pool, want, out got, out bool fresh);
        cap = capacity;
        while (cap <= MaxCapacity / 2 && Header + (long)cap * 2 * sizeof(Entry) <= got) cap *= 2; // a reused bigger block: all of it
        uint* stamp = (uint*)block;
        slots = (Entry*)((byte*)block + Header);
        long slotsIn = (got - Header) / sizeof(Entry);
        if (fresh) { ClearStamps(slots, slotsIn); *stamp = 0; }
        if (++*stamp == 0)
        {
            ClearStamps(slots, slotsIn);
            *stamp = 1;
        }
        nextStamp = *stamp;
    }

    private void Take(int capacity)
    {
        RentBlock(capacity, out IntPtr block, out long got, out Entry* slots, out uint stamp, out int cap);
        if (m_finalizerSuppressed)
        {
            m_finalizerSuppressed = false;
            GC.ReRegisterForFinalize(this);
        }
        m_slots = slots;
        m_stamp = stamp;
        m_mask = cap - 1;
        m_limit = cap / 4 * 3;
        m_count = 0;
        Interlocked.Exchange(ref m_bytes, got);
        Interlocked.Exchange(ref m_block, block);
        GC.KeepAlive(this);
    }

    private static void ClearStamps(Entry* slots, long n)
    {
        for (long i = 0; i < n; i++) slots[i].Stamp = 0;
    }

    /// <summary>Strong exception-safe growth: rents and rehashes into the new block before committing fields, returning the new
    /// block if rehashing throws so neither block is leaked and existing entries stay intact.</summary>
    private void Grow()
    {
        IntPtr oldBlock = m_block;
        long oldBytes = m_bytes;
        Entry* old = m_slots;
        int oldCap = m_mask + 1;
        uint oldStamp = m_stamp;
        if (oldCap > MaxCapacity / 2)
            throw new OutOfMemoryException($"NativeTable capacity {oldCap} cannot double past {MaxCapacity}.");

        RentBlock(oldCap * 2, out IntPtr newBlock, out long newBytes, out Entry* newSlots, out uint newStamp, out int newCap);
        int newMask = newCap - 1;
        int newCount = 0;
        try
        {
            for (int i = 0; i < oldCap; i++)
                if (old[i].Stamp == oldStamp)
                    PutInto(newSlots, newMask, newStamp, ref newCount, old[i].Key, old[i].Value);
        }
        catch
        {
            GenerationTables.Return(s_pool, newBlock, newBytes);
            GC.KeepAlive(this);
            throw;
        }

        // Commit new block atomically (no throwing operations possible here), then release the old block.
        m_slots = newSlots;
        m_stamp = newStamp;
        m_mask = newMask;
        m_limit = newCap / 4 * 3;
        m_count = newCount;
        Interlocked.Exchange(ref m_bytes, newBytes);
        Interlocked.Exchange(ref m_block, newBlock);
        GC.KeepAlive(this);
        GenerationTables.Return(s_pool, oldBlock, oldBytes);
    }

    private void ReleaseBlock(bool pool)
    {
        // Atomic pointer claim: guarantees at most one caller (Release, Dispose, or finalizer) ever frees or returns a block.
        IntPtr block = Interlocked.Exchange(ref m_block, IntPtr.Zero);
        if (block != IntPtr.Zero)
        {
            long bytes = Interlocked.Exchange(ref m_bytes, 0);
            m_slots = null;
            m_count = 0;
            m_mask = 0;
            m_limit = 0;
            m_stamp = 0;
            if (pool) GenerationTables.Return(s_pool, block, bytes);
            else GenerationTables.Free(block, bytes);
        }
    }

    /// <summary>Lets go of the block (pooled for the next table, <see cref="GenerationTables.Return"/>); the table holds no
    /// pointer into it after and is empty, and finalization is suppressed until a new block is taken.</summary>
    internal void Release()
    {
        ReleaseBlock(pool: true);
        if (!m_finalizerSuppressed)
        {
            m_finalizerSuppressed = true;
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>Permanently releases the native block and suppresses finalization. Idempotent and thread-safe against finalization.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref m_disposed, 1);
        ReleaseBlock(pool: true);
        if (!m_finalizerSuppressed)
        {
            m_finalizerSuppressed = true;
            GC.SuppressFinalize(this);
        }
    }

#if ROADS_TESTS
    internal void AgeForTests(uint stamp)
    {
        ThrowIfDisposed();
        Entry* slots = m_slots;
        if (slots == null) return;
        long n = (m_bytes - Header) / sizeof(Entry);
        for (long i = 0; i < n; i++)
            if (slots[i].Stamp == m_stamp) slots[i].Stamp = stamp;
        *(uint*)m_block = stamp;
        m_stamp = stamp;
        GC.KeepAlive(this);
    }
#endif

    /// <summary>Safety net for a table never released or disposed: frees its block outright, never pooling from the finalizer thread.</summary>
    ~NativeTable()
    {
        ReleaseBlock(pool: false);
    }
}
