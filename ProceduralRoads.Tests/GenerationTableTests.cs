using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The generation's memo tables (GenerationTables, GenerationTable): every behaviour on both backends, native blocks and managed
/// dictionaries, so swapping the one switch (GenerationTables.Backend) changes no answer. A table answers every key as a
/// Dictionary does; a block let go of is reused only by a table of the same entry layout and reads empty there, through its
/// stamp's wrap too; and no table points into a block once it is freed or handed on.
/// </summary>
public sealed class GenerationTableTests
{
    private readonly struct Key : IEquatable<Key>
    {
        public readonly int A, B;
        public Key(int a, int b) { A = a; B = b; }
        public bool Equals(Key o) => A == o.A && B == o.B;
        public override bool Equals(object? obj) => obj is Key o && Equals(o);
        public override int GetHashCode() => A & 63; // many collisions
    }

    /// <summary>Another entry layout (a different size from Key/long's).</summary>
    private readonly struct Small : IEquatable<Small>
    {
        public readonly short V;
        public Small(short v) => V = v;
        public bool Equals(Small o) => V == o.V;
        public override bool Equals(object? obj) => obj is Small o && Equals(o);
        public override int GetHashCode() => V;
    }

    private static TableBackend On(bool native) => native ? TableBackend.Native : TableBackend.Managed;

    /// <summary>Runs <paramref name="drop"/> on a thread that has ended before the caller collects: Mono scans stacks conservatively, so a
    /// table dropped on the test's own thread can stay reachable from a stale stack slot and never be finalized.</summary>
    private static void OnItsOwnThread(Action drop)
    {
        var thread = new Thread(() => drop());
        thread.Start();
        thread.Join();
    }

    /// <summary>Collects, so a table another test dropped is freed before this one counts what is held.</summary>
    private static long Settled()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GenerationTables.Held;
    }

    private static void Fill(GenerationTable<Key, long> table, Dictionary<Key, long> dict, Random rng, int n)
    {
        for (int i = 0; i < n * 3; i++)
        {
            var k = new Key(rng.Next(n), rng.Next(3));
            if (rng.Next(2) == 0)
            {
                long v = rng.Next();
                table.Set(k, v); dict[k] = v;
            }
            bool had = table.TryGet(k, out long got);
            Assert.Equal(dict.TryGetValue(k, out long want), had);
            if (had) Assert.Equal(want, got);
        }
    }

    private static void AnswersAs(GenerationTable<Key, long> table, Dictionary<Key, long> dict, int n)
    {
        Assert.Equal(dict.Count, table.Count);
        foreach (var kv in dict) { Assert.True(table.TryGet(kv.Key, out long got)); Assert.Equal(kv.Value, got); }
        for (int a = 0; a < n; a++)
            for (int b = 0; b < 3; b++)
                Assert.Equal(dict.ContainsKey(new Key(a, b)), table.TryGet(new Key(a, b), out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATableAnswersAsADictionaryThroughGrowthOverwritesAndCollisions(bool native)
    {
        var rng = new Random(20261207);
        GenerationTables.Begin();
        try
        {
            for (int round = 0; round < 6; round++)
            {
                var table = new GenerationTable<Key, long>(On(native));
                var dict = new Dictionary<Key, long>();
                int n = 50 + round * 700;
                Fill(table, dict, rng, n);
                AnswersAs(table, dict, n);
                table.Release();
            }
        }
        finally { GenerationTables.End(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATableLetGoOfIsEmptyAndAnswersAfreshWhenUsedAgain(bool native)
    {
        var rng = new Random(7);
        long before = Settled();
        GenerationTables.Begin();
        try
        {
            var table = new GenerationTable<Key, long>(On(native));
            var dict = new Dictionary<Key, long>();
            Fill(table, dict, rng, 400);
            table.Release();
            Assert.Equal(0, table.Count);
            for (int a = 0; a < 400; a++) Assert.False(table.TryGet(new Key(a, 0), out _));
            table.Release(); // twice: nothing
            dict.Clear();
            Fill(table, dict, rng, 300);
            AnswersAs(table, dict, 300);
            table.Release();
        }
        finally { GenerationTables.End(); }
        Assert.Equal(before, GenerationTables.Held);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheNextTableReusesABlockLetGoOfAndReadsItEmpty(bool native)
    {
        var rng = new Random(11);
        long before = Settled();
        GenerationTables.Begin();
        try
        {
            var first = new GenerationTable<Key, long>(On(native));
            var dict = new Dictionary<Key, long>();
            Fill(first, dict, rng, 2000);
            first.Release();
            long held = GenerationTables.Held;
            if (native) Assert.True(GenerationTable<Key, long>.PooledForTests > 0, "the block was not pooled");
            // The next table of the same layout takes the pooled blocks: nothing new is allocated, and none of the first's keys is there.
            var next = new GenerationTable<Key, long>(On(native));
            for (int a = 0; a < 2000; a++)
                for (int b = 0; b < 3; b++)
                    Assert.False(next.TryGet(new Key(a, b), out _));
            var nextDict = new Dictionary<Key, long>();
            Fill(next, nextDict, rng, 1500);
            AnswersAs(next, nextDict, 1500);
            Assert.Equal(held, GenerationTables.Held);
            next.Release();
        }
        finally { GenerationTables.End(); }
        Assert.Equal(before, GenerationTables.Held);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABlockLetGoOfIsNeverHandedToATableOfAnotherEntryLayout(bool native)
    {
        var rng = new Random(13);
        long before = Settled();
        GenerationTables.Begin();
        try
        {
            var wide = new GenerationTable<Key, long>(On(native));
            Fill(wide, new Dictionary<Key, long>(), rng, 3000);
            wide.Release();
            long pooledWide = GenerationTable<Key, long>.PooledForTests;
            long pooledSmall = GenerationTable<Small, byte>.PooledForTests;
            // A table of another layout: its own blocks, never the wide table's, and it reads empty.
            var small = new GenerationTable<Small, byte>(On(native));
            for (short v = 0; v < 2000; v++) Assert.False(small.TryGet(new Small(v), out _));
            var want = new Dictionary<Small, byte>();
            for (short v = 0; v < 2000; v += 3) { small.Set(new Small(v), (byte)(v & 0xFF)); want[new Small(v)] = (byte)(v & 0xFF); }
            for (short v = 0; v < 2000; v++)
            {
                Assert.Equal(want.TryGetValue(new Small(v), out byte w), small.TryGet(new Small(v), out byte got));
                if (want.ContainsKey(new Small(v))) Assert.Equal(w, got);
            }
            Assert.Equal(pooledWide, GenerationTable<Key, long>.PooledForTests);
            small.Release();
            Assert.True(GenerationTable<Small, byte>.PooledForTests >= pooledSmall);
        }
        finally { GenerationTables.End(); }
        Assert.Equal(before, GenerationTables.Held);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABlockWhoseStampWrapsIsClearedForTheNextTable(bool native)
    {
        var rng = new Random(17);
        GenerationTables.Begin();
        try
        {
            var first = new GenerationTable<Key, long>(On(native));
            Fill(first, new Dictionary<Key, long>(), rng, 10); // at most 30 keys: one block, never grown
            first.AgeForTests(uint.MaxValue); // as if the block had been taken 2^32 - 1 times
            first.Release();
            // The next table takes it: its stamp wraps to 0, which every unused slot carries; without the clear every slot reads live.
            var next = new GenerationTable<Key, long>(On(native));
            var dict = new Dictionary<Key, long>();
            for (int a = 0; a < 40; a++)
                for (int b = 0; b < 3; b++)
                    Assert.False(next.TryGet(new Key(a, b), out _));
            Fill(next, dict, rng, 40);
            AnswersAs(next, dict, 40);
            next.Release();
        }
        finally { GenerationTables.End(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnIslandBuiltFreesThePooledBlocksAndATableStillRunningAnswersOn(bool native)
    {
        // An island is built while others run (RoadNetworkGenerator.LetGoOfIsland): the pooled blocks are freed then, not at the
        // generation's end; a table another island still holds keeps its block and answers on, and pools again when it lets go.
        var rng = new Random(31);
        long before = Settled();
        GenerationTables.Begin();
        try
        {
            var done = new GenerationTable<Key, long>(On(native));
            Fill(done, new Dictionary<Key, long>(), rng, 1000);
            done.Release();
            if (native) Assert.True(GenerationTable<Key, long>.PooledForTests > 0);
            var running = new GenerationTable<Key, long>(On(native));
            var dict = new Dictionary<Key, long>();
            Fill(running, dict, rng, 50);
            long pooledBefore = GenerationTable<Key, long>.PooledForTests;
            GenerationTables.IslandBuilt();
            Assert.Equal(0, GenerationTable<Key, long>.PooledForTests);
            if (native) Assert.True(GenerationTables.Held > before && pooledBefore > 0);
            AnswersAs(running, dict, 50);
            Fill(running, dict, rng, 1000); // grows into new blocks
            AnswersAs(running, dict, 1000);
            running.Release();
            if (native) Assert.True(GenerationTable<Key, long>.PooledForTests > 0);
        }
        finally { GenerationTables.End(); }
        Assert.Equal(0, GenerationTable<Key, long>.PooledForTests);
        Assert.Equal(before, Settled());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATableStillHeldWhenTheGenerationEndsKeepsItsBlockUntilItLetsGo(bool native)
    {
        // The generation's end frees only pooled blocks: a table still holding one answers on (nothing managed points into a
        // freed block), and outside a generation its block is freed the moment it lets go.
        var rng = new Random(19);
        long before = Settled();
        var table = new GenerationTable<Key, long>(On(native));
        var dict = new Dictionary<Key, long>();
        GenerationTables.Begin();
        try { Fill(table, dict, rng, 1000); }
        finally { GenerationTables.End(); }
        AnswersAs(table, dict, 1000);
        Assert.Equal(0, GenerationTable<Key, long>.PooledForTests); // what it grew out of was freed with the generation
        if (native) Assert.True(GenerationTables.Held > before);
        table.Release();
        Assert.Equal(before, GenerationTables.Held);
        Assert.Equal(0, GenerationTable<Key, long>.PooledForTests);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Dropped(bool native)
    {
        var table = new GenerationTable<Key, long>(On(native));
        Fill(table, new Dictionary<Key, long>(), new Random(23), 1000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATableDroppedWithoutLettingGoIsFreedByItsFinalizer(bool native)
    {
        long before = Settled();
        OnItsOwnThread(() => Dropped(native));
        Assert.Equal(before, Settled());
    }

    [Fact]
    public void TheGenerationsMemoryLineNamesItsBackendPeakAndFreed()
    {
        GenerationTables.Begin();
        string line;
        try
        {
            var table = new GenerationTable<Key, long>();
            Fill(table, new Dictionary<Key, long>(), new Random(29), 500);
            table.Release();
        }
        finally { line = GenerationTables.End(); }
        Assert.StartsWith("[ROADS] memory: generation tables (", line);
        Assert.Contains(" peak ", line);
        Assert.Contains(" freed ", line);
        Assert.Contains(" as islands were built and ", line);
    }

    [Fact]
    public void ExcessSameSizeBlocksAreFreedImmediatelyInsteadOfHoardedInPool()
    {
        var rng = new Random(41);
        long before = Settled();
        GenerationTables.Begin();
        try
        {
            // Release 8 simultaneous small tables of identical size: pool caps duplicates per size and frees the rest immediately.
            var tables = new GenerationTable<Key, long>[8];
            for (int i = 0; i < tables.Length; i++)
            {
                tables[i] = new GenerationTable<Key, long>(TableBackend.Native);
                Fill(tables[i], new Dictionary<Key, long>(), rng, 10);
            }
            long heldWhileAlive = GenerationTables.Held - before;
            foreach (var t in tables) t.Release();
            long pooledAfter = GenerationTable<Key, long>.PooledForTests;
            Assert.True(pooledAfter > 0 && pooledAfter < heldWhileAlive,
                $"expected capped pool (0 < {pooledAfter} < {heldWhileAlive})");
        }
        finally { GenerationTables.End(); }
        Assert.Equal(before, Settled());
    }

    private readonly struct ThrowingKey : IEquatable<ThrowingKey>
    {
        public readonly int Id;
        public static bool ThrowOnHash;
        public ThrowingKey(int id) => Id = id;
        public bool Equals(ThrowingKey o) => Id == o.Id;
        public override bool Equals(object? obj) => obj is ThrowingKey o && Equals(o);
        public override int GetHashCode()
        {
            if (ThrowOnHash) throw new InvalidOperationException("injected rehash failure");
            return Id;
        }
    }

    [Fact]
    public void RepeatedAllocateGrowReleaseAndDisposeCyclesLeakZeroBytesAndBlocks()
    {
        long beforeBytes = Settled();
        long beforeBlocks = GenerationTables.LiveBlocks;
        var rng = new Random(1061);

        GenerationTables.Begin();
        try
        {
            for (int cycle = 0; cycle < 25; cycle++)
            {
                using var table = new GenerationTable<Key, long>(TableBackend.Native);
                var dict = new Dictionary<Key, long>();
                Fill(table, dict, rng, 150 + (cycle % 5) * 400);
                AnswersAs(table, dict, 150 + (cycle % 5) * 400);
                table.Release();
                Assert.Equal(0, table.Count);
                dict.Clear();
                Fill(table, dict, rng, 200);
                AnswersAs(table, dict, 200);
            }
            Assert.True(GenerationTables.Trim() > 0);
            Assert.Equal(beforeBytes, GenerationTables.Held);
            Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);
        }
        finally { GenerationTables.End(); }

        Assert.Equal(beforeBytes, Settled());
        Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DoubleDisposeAndPostDisposeOperationsAreSafe(bool native)
    {
        long beforeBytes = Settled();
        long beforeBlocks = GenerationTables.LiveBlocks;

        var table = new GenerationTable<Key, long>(On(native));
        table.Set(new Key(1, 2), 42L);
        Assert.True(table.TryGet(new Key(1, 2), out long v));
        Assert.Equal(42L, v);

        // Concurrent & repeated Dispose + Release must be idempotent and never double-free.
        Parallel.For(0, 8, _ => table.Dispose());
        table.Dispose();
        table.Release();
        Assert.Equal(0, table.Count);

        Assert.Throws<ObjectDisposedException>(() => table.Set(new Key(3, 4), 99L));
        Assert.Throws<ObjectDisposedException>(() => table.TryGet(new Key(1, 2), out _));

        Assert.Equal(beforeBytes, Settled());
        Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReleasedThenReusedThenAbandoned()
    {
        var table = new GenerationTable<Key, long>(TableBackend.Native);
        table.Set(new Key(1, 0), 10L);
        table.Release(); // suppresses finalizer
        table.Set(new Key(2, 0), 20L); // must re-register finalizer so abandoning still frees!
    }

    [Fact]
    public void ExceptionMidUseAndAbandonedReusedTableLeakZeroNativeBytes()
    {
        long beforeBytes = Settled();
        long beforeBlocks = GenerationTables.LiveBlocks;

        // 1. Exception inside using scope deterministically releases native block.
        Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using var table = new GenerationTable<Key, long>(TableBackend.Native);
            Fill(table, new Dictionary<Key, long>(), new Random(1062), 600);
            throw new InvalidOperationException("simulated mid-use failure");
        }));
        Assert.Equal(beforeBytes, GenerationTables.Held);
        Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);

        // 2. Released -> reused -> abandoned table still gets collected via re-registered finalizer.
        OnItsOwnThread(ReleasedThenReusedThenAbandoned);
        Assert.Equal(beforeBytes, Settled());
        Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);
    }

    [Fact]
    public void ExceptionMidGrowDoesNotLeakOrCorruptExistingEntries()
    {
        long beforeBytes = Settled();
        long beforeBlocks = GenerationTables.LiveBlocks;

        // A. OutOfMemoryException during AllocHGlobal on Grow: old entries stay intact and 0 bytes leak.
        using (var table = new GenerationTable<Key, long>(TableBackend.Native))
        {
            var dict = new Dictionary<Key, long>();
            for (int i = 0; i < 48; i++) // 48 == 64 * 3 / 4 (FirstCapacity load limit)
            {
                var k = new Key(i, 0);
                table.Set(k, i * 10L);
                dict[k] = i * 10L;
            }
            GenerationTables.AllocatorForTests = _ => throw new OutOfMemoryException("injected OOM on grow");
            try
            {
                Assert.Throws<OutOfMemoryException>(() => table.Set(new Key(999, 0), 999L));
            }
            finally { GenerationTables.AllocatorForTests = null; }

            // Existing entries must still be readable and uncorrupted.
            Assert.Equal(dict.Count, table.Count);
            foreach (var kv in dict)
            {
                Assert.True(table.TryGet(kv.Key, out long got));
                Assert.Equal(kv.Value, got);
            }
        }
        Assert.Equal(beforeBytes, Settled());
        Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);

        // B. Exception during rehash inside Grow: newly rented block is freed/returned, old entries stay intact.
        using (var table = new GenerationTable<ThrowingKey, long>(TableBackend.Native))
        {
            ThrowingKey.ThrowOnHash = false;
            try
            {
                for (int i = 0; i < 48; i++)
                    table.Set(new ThrowingKey(i), i * 7L);

                ThrowingKey.ThrowOnHash = true;
                Assert.Throws<InvalidOperationException>(() => table.Set(new ThrowingKey(100), 700L));

                ThrowingKey.ThrowOnHash = false;
                Assert.Equal(48, table.Count);
                for (int i = 0; i < 48; i++)
                {
                    Assert.True(table.TryGet(new ThrowingKey(i), out long got));
                    Assert.Equal(i * 7L, got);
                }
            }
            finally { ThrowingKey.ThrowOnHash = false; }
        }
        Assert.Equal(beforeBytes, Settled());
        Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);
    }

    [Fact]
    public void ConcurrentPoolReturnAndTrimLeakZeroNativeBytesAndRespectCap()
    {
        long beforeBytes = Settled();
        long beforeBlocks = GenerationTables.LiveBlocks;

        GenerationTables.Begin();
        try
        {
            Parallel.For(0, 32, new ParallelOptions { MaxDegreeOfParallelism = 8 }, worker =>
            {
                var rng = new Random(1063 + worker);
                for (int iter = 0; iter < 15; iter++)
                {
                    using var table = new GenerationTable<Key, long>(TableBackend.Native);
                    int n = 40 + (iter % 4) * 250;
                    for (int i = 0; i < n; i++)
                        table.Set(new Key(rng.Next(n), i & 3), i);
                    table.Release();
                    if ((iter & 3) == 0) GenerationTables.Trim();
                    Assert.True(GenerationTable<Key, long>.PooledForTests <= GenerationTables.MaxPooledBytes);
                }
            });
            GenerationTables.Trim();
            Assert.Equal(0, GenerationTable<Key, long>.PooledForTests);
            Assert.Equal(beforeBytes, GenerationTables.Held);
            Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);
        }
        finally { GenerationTables.End(); }

        Assert.Equal(beforeBytes, Settled());
        Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);
    }

    [Fact]
    public void CancelledGenerationDrainsPoolAndLeavesZeroLiveNativeBytes()
    {
        long beforeBytes = Settled();
        long beforeBlocks = GenerationTables.LiveBlocks;
        using var cts = new CancellationTokenSource();
        int started = 0;

        GenerationTables.Begin();
        try
        {
            Assert.ThrowsAny<OperationCanceledException>(() =>
            {
                Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cts.Token }, worker =>
                {
                    using var table = new GenerationTable<Key, long>(TableBackend.Native);
                    var rng = new Random(1064 + worker);
                    for (int i = 0; i < 600; i++)
                    {
                        if (i == 100 && Interlocked.Increment(ref started) == 4) cts.Cancel();
                        cts.Token.ThrowIfCancellationRequested();
                        table.Set(new Key(rng.Next(500), i & 3), i);
                    }
                    GenerationTables.IslandBuilt();
                });
            });
        }
        finally { GenerationTables.End(); }

        Assert.Equal(0, GenerationTable<Key, long>.PooledForTests);
        Assert.Equal(beforeBytes, Settled());
        Assert.Equal(beforeBlocks, GenerationTables.LiveBlocks);
    }
}
