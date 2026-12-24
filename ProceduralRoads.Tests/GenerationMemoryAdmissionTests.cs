using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Islands start by the memory available (GenerationMemory.IslandAdmission): an island starts when the memory read holds a share
/// for each island building once it starts plus the reserve, else waits for one to finish; with none building it always starts;
/// unread memory holds back nothing; the workers cap the rest. Read through a fake reader.
/// </summary>
public sealed class GenerationMemoryAdmissionTests
{
    private const long Share = GenerationMemory.IslandShareBytes, Reserve = GenerationMemory.ReserveBytes;

    [Fact]
    public void MonitoredPairNeedsBothSharesAndStopsBeforeCriticalPressure()
    {
        const long total = 8L << 30, held = total - Reserve - 2 * Share;
        const long free = 640L << 20;
        Assert.Equal(GenerationMemory.PairRoom.Fits, GenerationMemory.MachineMemory.RoomForPair(free, total, held, 2, true));
        Assert.Equal(GenerationMemory.PairRoom.Low, GenerationMemory.MachineMemory.RoomForPair(free - 1, total, held, 1, true));
        Assert.Equal(GenerationMemory.PairRoom.None, GenerationMemory.MachineMemory.RoomForPair(free, total, held + 1, 1, true));
        Assert.Equal(GenerationMemory.PairRoom.Low, GenerationMemory.MachineMemory.RoomForPair(free, total, null, 1, true));
        Assert.Equal(GenerationMemory.PairRoom.Fits, GenerationMemory.MachineMemory.RoomForPair(512L << 20, total, total - Reserve, 2, false));
        Assert.Equal(GenerationMemory.PairRoom.Low, GenerationMemory.MachineMemory.RoomForPair(511L << 20, total, held, 2, false));
        Assert.Equal(GenerationMemory.PairRoom.None, GenerationMemory.MachineMemory.RoomForPair(free, total, total - Reserve + 1, 2, false));
        Assert.Equal(GenerationMemory.PairRoom.None, GenerationMemory.MachineMemory.RoomForPair(free, total, held, 4, false));

        var admission = new GenerationMemory.IslandAdmission(() => free);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        admission.Enter(1, timeout.Token);
        admission.Enter(2, timeout.Token, paired: true);
        Assert.Equal(2, admission.Building);
        // No stair layouts are laid ahead beside a pair: the memory does not hold the shares of both.
        Assert.False(admission.MayLayAhead());
        admission.Leave();
        admission.Leave();
    }

    [Fact]
    public void OneMoreFitsWhenTheMemoryHoldsAShareForEachIslandBuildingAndTheReserve()
    {
        Assert.Equal(700L << 20, Share);
        Assert.Equal(1L << 30, Reserve);
        Assert.True(GenerationMemory.OneMoreFits(null, 50));
        Assert.True(GenerationMemory.OneMoreFits(Reserve + Share, 0));
        Assert.False(GenerationMemory.OneMoreFits(Reserve + Share - 1, 0));
        Assert.True(GenerationMemory.OneMoreFits(Reserve + 3 * Share, 2));
        Assert.False(GenerationMemory.OneMoreFits(Reserve + 3 * Share - 1, 2));
    }

    /// <summary>Builds <paramref name="islands"/> islands on <paramref name="workers"/> workers through one admission, as
    /// GenerationWork.Compute does; returns the most observed building at once and the admission. <paramref name="body"/> runs
    /// while an island is built, with how many started before it.</summary>
    private static (int most, GenerationMemory.IslandAdmission admission, string[] log) Build(int islands, int workers, Func<long?> available,
        Action<GenerationMemory.IslandAdmission, int>? body = null)
    {
        var log = new ConcurrentQueue<string>();
        var admission = new GenerationMemory.IslandAdmission(available, log.Enqueue);
        int now = 0, most = 0, began = 0;
        Parallel.ForEach(Partitioner.Create(Enumerable.Range(0, islands), EnumerablePartitionerOptions.NoBuffering),
            new ParallelOptions { MaxDegreeOfParallelism = workers },
            number =>
            {
                admission.Enter(number + 1, CancellationToken.None);
                try
                {
                    int at = Interlocked.Increment(ref now);
                    int seen;
                    while ((seen = Volatile.Read(ref most)) < at && Interlocked.CompareExchange(ref most, at, seen) != seen) { }
                    body?.Invoke(admission, Interlocked.Increment(ref began) - 1);
                    Interlocked.Decrement(ref now);
                }
                finally { admission.Leave(); }
            });
        return (most, admission, log.ToArray());
    }

    [Fact]
    public void IslandsWaitForOneToFinishWhenTheMemoryHoldsNoMore()
    {
        // Memory for two islands building: the third waits for one of them to finish.
        // The first two are built until the third waits.
        var (most, admission, log) = Build(8, 4, () => Reserve + 2 * Share, (all, before) =>
        {
            if (before < 2) Hang.Until(() => all.Waited > 0, "no island waited");
        });
        Assert.Equal(2, most);
        Assert.Equal(2, admission.MostAtOnce);
        Assert.True(admission.Waited > 0);
        Assert.Equal(0, admission.Building);
        Assert.Contains(log, l => l.Contains("waits for an island to finish") && l.Contains("with 2 being built"));
        Assert.Contains("at most 2 built at once of 4 worker(s)", admission.Describe(4));
    }

    [Fact]
    public void WithNoMemoryToSpareIslandsAreBuiltOneAfterAnotherAndAllFinish()
    {
        int reads = 0;
        // The first is built until another waits: the memory is read only beside an island being built.
        var (most, admission, _) = Build(6, 4, () => { Interlocked.Increment(ref reads); return 0L; }, (all, before) =>
        {
            if (before == 0) Hang.Until(() => all.Waited > 0, "no island waited");
        });
        Assert.Equal(1, most);
        Assert.Equal(1, admission.MostAtOnce);
        Assert.True(reads > 0);
    }

    [Fact]
    public void UnreadMemoryHoldsBackNoIslandAndTheWorkersCapThem()
    {
        // Each island waits until three build at once: only reachable if all three workers' islands started together.
        using var all = new CountdownEvent(3);
        var (most, admission, log) = Build(3, 3, () => null, (_, _) => { all.Signal(); Hang.For(all, "the three islands were not built at once"); });
        Assert.Equal(3, most);
        Assert.Equal(0, admission.Waited);
        Assert.Empty(log);
        Assert.Contains("least available read unread", admission.Describe(3));
    }

    [Fact]
    public void ASerialGenerationNeverReadsTheMemory()
    {
        int reads = 0;
        var (most, _, _) = Build(4, 1, () => { Interlocked.Increment(ref reads); return 0L; });
        Assert.Equal(1, most);
        Assert.Equal(0, reads);
    }

    [Fact]
    public async Task AnIslandWaitingToStartThrowsWhenTheGenerationIsCancelled()
    {
        var admission = new GenerationMemory.IslandAdmission(() => 0L);
        using var cancel = new CancellationTokenSource();
        admission.Enter(1, cancel.Token);
        var waiting = Task.Run(() => admission.Enter(2, cancel.Token));
        Hang.Until(() => admission.Waited == 1, "the island did not wait");
        Assert.False(waiting.IsCompleted);
        cancel.Cancel();
        admission.Wake();
        await Hang.Ended(waiting, "the cancelled island went on waiting");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        admission.Leave();
        Assert.Equal(0, admission.Building);
    }

    /// <summary>Layouts are laid ahead while the reserve and a share for each island being built are available, however many are
    /// laid already (none is counted as an island), never ahead of an island waiting to start, and never wait: refused, its
    /// island lays it.</summary>
    [Fact]
    public async Task LayoutsAreLaidAheadWhileTheIslandsBeingBuiltHaveTheirShares()
    {
        long available = Reserve + Share;
        var admission = new GenerationMemory.IslandAdmission(() => available);
        admission.Enter(1, CancellationToken.None);
        for (int i = 0; i < 6; i++) Assert.True(admission.MayLayAhead());
        Assert.Equal(1, admission.Building);
        available--;
        Assert.False(admission.MayLayAhead());
        // An island waiting to start goes first: no layout starts ahead of it, even with memory to spare once it is let start.
        available = 0;
        var waiting = Task.Run(() => admission.Enter(2, CancellationToken.None));
        Hang.Until(() => admission.Waited == 1, "the island did not wait");
        Assert.False(waiting.IsCompleted);
        available = 64L << 30;
        Assert.False(admission.MayLayAhead());
        admission.Wake();
        await Hang.Ends(waiting, "the island was not let start");
        // Two islands being built: a share for each.
        available = Reserve + 2 * Share;
        Assert.True(admission.MayLayAhead());
        available--;
        Assert.False(admission.MayLayAhead());
        admission.Leave(); admission.Leave();
        Assert.Equal(0, admission.Building);
        Assert.Contains("layouts laid ahead 7 started, 2 held back", admission.Describe(2));
    }

    [Fact]
    public void TheMachineIsReadOnThisHost()
    {
        long? available = GenerationMemory.MachineMemory.Available();
        // Read natively on each platform (on a Mac this runs the libSystem calls): a positive amount and its source.
        if (Environment.OSVersion.Platform == PlatformID.Win32NT || System.IO.File.Exists("/proc/meminfo") ||
            System.IO.File.Exists("/System/Library/CoreServices/SystemVersion.plist"))
        {
            Assert.True(available > 0);
            Assert.NotEqual("unread", GenerationMemory.MachineMemory.Source);
        }
        long machine = GenerationMemory.SimulatedMachineBytes;
        try
        {
            // A simulated machine no bigger than this process holds leaves nothing available.
            GenerationMemory.SimulatedMachineBytes = 1;
            if (available != null) Assert.Equal(0L, GenerationMemory.MachineMemory.Available());
        }
        finally { GenerationMemory.SimulatedMachineBytes = machine; }
    }
}
