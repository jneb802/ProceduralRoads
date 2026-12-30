using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ProceduralRoads.Tests;

public sealed class RoadParallelTests
{
    /// <summary>No budget to begin with: a player's search has one made too, whatever test it was in.</summary>
    public RoadParallelTests() => RoadParallel.EndBudget();

    private static FieldInfo Count(string name) => typeof(RoadParallel).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    [Fact]
    public void SpareAndTakeSpareAgreeForEveryWorkerStateAndShareOneDecision()
    {
        int configured = DevBuild.IslandWorkers;
        int left = (int)Count("s_left").GetValue(null)!;
        int waiting = (int)Count("s_waiting").GetValue(null)!;
        int ahead = (int)Count("s_ahead").GetValue(null)!;
        try
        {
            foreach (int workers in new[] { 1, 2, 4 })
                for (int islands = 0; islands <= workers + 1; islands++)
                    for (int waits = 0; waits <= 1; waits++)
                        for (int active = 0; active <= workers; active++)
                        {
                            DevBuild.IslandWorkers = workers;
                            RoadParallel.Islands(islands);
                            Count("s_waiting").SetValue(null, waits);
                            Count("s_ahead").SetValue(null, active);
                            int spare = RoadParallel.SpareForAims;
                            Assert.Equal(islands == 1 ? spare : 0, RoadParallel.Spare);
                            bool taken = RoadParallel.TakeSpare();
                            Assert.Equal(spare > 0, taken);
                            if (taken)
                            {
                                Assert.Equal(spare - 1, RoadParallel.SpareForAims);
                                RoadParallel.ReturnSpare();
                            }
                            Assert.Equal(spare, RoadParallel.SpareForAims);
                            Assert.Equal(active, (int)Count("s_ahead").GetValue(null)!);
                        }
        }
        finally
        {
            DevBuild.IslandWorkers = configured;
            Count("s_left").SetValue(null, left);
            Count("s_waiting").SetValue(null, waiting);
            Count("s_ahead").SetValue(null, ahead);
        }
        string code = OwnerLiteralTests.Code(File.ReadAllText(Path.Combine(OwnersDocTests.RepoRoot(),
            "ProceduralRoads", "Src", "Roads", "RoadParallel.cs")));
        Assert.Single(Regex.Matches(code, @"IslandWorkers\s*-\s*\(").Cast<Match>());
    }

    /// <summary>Workers spare for a location's approach aims while several of a run's islands are built: those the islands do not
    /// use, once every island can have one; none with one worker, none on the background's side, and never for a road's ladder.</summary>
    [Fact]
    public void ApproachAimsShareTheWorkersTheIslandsStillBuiltDoNotUse()
    {
        int configured = DevBuild.IslandWorkers;
        int left = (int)Count("s_left").GetValue(null)!, waiting = (int)Count("s_waiting").GetValue(null)!, ahead = (int)Count("s_ahead").GetValue(null)!;
        int backLeft = (int)Count("s_backLeft").GetValue(null)!;
        try
        {
            foreach (var (workers, islands, waits, active, spare) in new[]
                { (7, 0, 0, 0, 0), (7, 1, 0, 0, 6), (7, 3, 0, 0, 4), (7, 3, 1, 2, 3), (7, 7, 0, 0, 0), (7, 8, 1, 0, 0), (1, 1, 0, 0, 0), (1, 2, 0, 0, 0) })
            {
                DevBuild.IslandWorkers = workers;
                RoadParallel.Islands(islands);
                Count("s_waiting").SetValue(null, waits);
                Count("s_ahead").SetValue(null, active);
                Assert.Equal(spare, System.Math.Max(0, RoadParallel.SpareForAims));
                Assert.Equal(islands == 1 ? spare : 0, System.Math.Max(0, RoadParallel.Spare));
            }
            Count("s_backLeft").SetValue(null, 3);
            Assert.Equal(0, OnBackground(() => RoadParallel.SpareForAims));
        }
        finally
        {
            DevBuild.IslandWorkers = configured;
            Count("s_left").SetValue(null, left);
            Count("s_waiting").SetValue(null, waiting);
            Count("s_ahead").SetValue(null, ahead);
            Count("s_backLeft").SetValue(null, backLeft);
        }
    }

    /// <summary>Reads <paramref name="read"/> on a thread of staged generation's background islands (counts, scheduler and
    /// priority in RoadParallel are asked per thread).</summary>
    private static T OnBackground<T>(System.Func<T> read)
    {
        T value = default!;
        var thread = new System.Threading.Thread(() => { RoadParallel.MarkBackgroundThread(); value = read(); });
        thread.Start();
        thread.Join();
        return value;
    }

    /// <summary>While staged generation builds an island in the background (RoadParallel.BeginBackground) every count of workers
    /// starts halved, at least one (the background budget, which flexes it), and the island's work runs below normal priority, on
    /// as many threads as the budget may grant, its pricing's Parallel.For (scheduled where
    /// RoadParallel.Scheduler says) too; once it ends the counts and the thread pool are back.</summary>
    [Fact]
    public async System.Threading.Tasks.Task ABackgroundIslandTakesHalfTheWorkersOnThreadsBelowNormal()
    {
        int configured = DevBuild.IslandWorkers;
        try
        {
            DevBuild.IslandWorkers = 5;
            var threads = RoadParallel.BeginBackground();
            Assert.Equal(2, OnBackground(() => RoadParallel.IslandWorkers));
            Assert.Equal(5, threads.MaximumConcurrencyLevel);
            Assert.Equal(System.Threading.ThreadPriority.BelowNormal, OnBackground(() => RoadParallel.WorkerPriority));
            // A first load's own islands, built beside it, keep every worker at normal priority on the thread pool.
            Assert.Equal(5, RoadParallel.IslandWorkers);
            Assert.Equal(System.Threading.ThreadPriority.Normal, RoadParallel.WorkerPriority);
            Assert.Same(System.Threading.Tasks.TaskScheduler.Default, RoadParallel.Scheduler);
            Assert.Same(threads, OnBackground(() => RoadParallel.Scheduler));
            var priorities = new System.Collections.Concurrent.ConcurrentBag<System.Threading.ThreadPriority>();
            await System.Threading.Tasks.Task.Factory.StartNew(() => System.Threading.Tasks.Parallel.For(0, 64,
                    new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4, TaskScheduler = RoadParallel.Scheduler },
                    _ => priorities.Add(System.Threading.Thread.CurrentThread.Priority)),
                System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.DenyChildAttach, threads);
            Assert.Equal(64, priorities.Count);
            Assert.All(priorities, p => Assert.Equal(System.Threading.ThreadPriority.BelowNormal, p));
            DevBuild.IslandWorkers = 1;
            Assert.Equal(1, OnBackground(() => RoadParallel.IslandWorkers));
            RoadParallel.EndBackground();
            DevBuild.IslandWorkers = 4;
            Assert.Equal(4, RoadParallel.IslandWorkers);
            Assert.Same(System.Threading.Tasks.TaskScheduler.Default, RoadParallel.Scheduler);
            Assert.Equal(System.Threading.ThreadPriority.Normal, RoadParallel.WorkerPriority);
        }
        finally { RoadParallel.EndBackground(); RoadParallel.EndBudget(); DevBuild.IslandWorkers = configured; }
    }

    /// <summary>The background budget fed a frame-time series. Samples with no background work set the
    /// reference; five good samples in a row add one worker, up to the most; a slipped frame time or a burst of collections
    /// halves the workers at once, down to two, never one once it can flex; a machine whose half is one worker stays at one;
    /// with no reference yet, the first background sample is the reference.</summary>
    [Fact]
    public void TheBackgroundBudgetAddsAWorkerSlowlyAndHalvesOnASlip()
    {
        var fixedOne = RoadParallel.BackgroundBudget.ForMachine(1, 10);
        Assert.Equal((1, 1, 1), (fixedOne.Min, fixedOne.Max, fixedOne.Workers));
        for (int i = 0; i < 20; i++) Assert.Null(fixedOne.Sample(10f, 0, background: true));
        Assert.Null(fixedOne.Sample(15f, 50, background: true));
        Assert.Equal(1, fixedOne.Workers);

        var budget = RoadParallel.BackgroundBudget.ForMachine(3, 6);
        Assert.Equal((2, 6, 3), (budget.Min, budget.Max, budget.Workers));
        for (int i = 0; i < 3; i++) Assert.Null(budget.Sample(16f, 0, background: false));
        for (int i = 0; i < 4; i++) Assert.Null(budget.Sample(16.5f, 0, background: true));
        Assert.Contains("3 -> 4", budget.Sample(16.5f, 0, background: true));
        for (int i = 0; i < 4; i++) Assert.Null(budget.Sample(18f, 1, background: true));
        Assert.Contains("4 -> 5", budget.Sample(18f, 1, background: true));
        // 16 ms * 1.1 + 1 ms = 18.6 ms: slower is a slip, halved at once.
        Assert.Contains("5 -> 2", budget.Sample(19f, 0, background: true));
        Assert.Null(budget.Sample(24f, 0, background: true));
        Assert.Equal(2, budget.Workers);
        // A slip breaks the run of good samples; a quiet sample does too.
        for (int i = 0; i < 4; i++) budget.Sample(16f, 0, background: true);
        Assert.Null(budget.Sample(16f, 0, background: false));
        for (int i = 0; i < 4; i++) Assert.Null(budget.Sample(16f, 0, background: true));
        Assert.Contains("2 -> 3", budget.Sample(16f, 0, background: true));
        for (int i = 0; i < 30; i++) budget.Sample(16f, 0, background: true);
        Assert.Equal(6, budget.Workers);
        // Collections above twice the reference's rate and two more are a slip too.
        Assert.Null(budget.Sample(16f, 2, background: true));
        Assert.Contains("6 -> 3", budget.Sample(16f, 3, background: true));

        var unreferenced = RoadParallel.BackgroundBudget.ForMachine(4, 8);
        Assert.Null(unreferenced.Sample(30f, 0, background: true));
        Assert.Null(unreferenced.Sample(33f, 0, background: true));
        Assert.Contains("4 -> 2", unreferenced.Sample(35f, 0, background: true));
    }

    /// <summary>Islands at once and a low frame rate. The budget holds one more island while its workers have
    /// room for it at its least each beside those being built; a sample past the reference by half (and a millisecond) pauses
    /// the background (the workers halved, no island starts) and one back within the slip line resumes it; frames still that
    /// slow for the most paused samples are the game's own pace (nothing ran in the background in them): they become the
    /// reference and the work resumes.</summary>
    [Fact]
    public void TheBudgetHoldsIslandsByItsWorkersAndPausesWhileTheFrameRateIsLow()
    {
        var budget = RoadParallel.BackgroundBudget.ForMachine(4, 8);
        for (int i = 0; i < 3; i++) Assert.Null(budget.Sample(16f, 0, background: false));
        Assert.True(budget.TakesAnotherIsland(0));
        Assert.True(budget.TakesAnotherIsland(1));
        Assert.False(budget.TakesAnotherIsland(2));
        // The reference (about 17.7 ms once the quiet 24.5 ms sample is in) * 1.5 + 1 ms: slower pauses, with no island built too.
        Assert.Null(budget.Sample(24.5f, 0, background: false));
        Assert.StartsWith("Background road work paused", budget.Sample(30f, 0, background: true));
        Assert.True(budget.Paused);
        Assert.Equal(2, budget.Workers);
        Assert.False(budget.TakesAnotherIsland(0));
        Assert.Null(budget.Sample(22f, 0, background: false));
        Assert.StartsWith("Background road work resumed", budget.Sample(18f, 0, background: false));
        Assert.False(budget.Paused);
        Assert.True(budget.TakesAnotherIsland(0));
        Assert.False(budget.TakesAnotherIsland(1));

        Assert.StartsWith("Background road work paused", budget.Sample(40f, 0, background: false));
        for (int i = 1; i < RoadParallel.BackgroundBudget.PauseMostSamples; i++) Assert.Null(budget.Sample(40f, 0, background: false));
        Assert.Contains("the reference now", budget.Sample(40f, 0, background: false));
        Assert.False(budget.Paused);
        Assert.Null(budget.Sample(40f, 0, background: true));

        var fixedOne = RoadParallel.BackgroundBudget.ForMachine(1, 10);
        Assert.True(fixedOne.TakesAnotherIsland(0));
        Assert.False(fixedOne.TakesAnotherIsland(1));
    }

    /// <summary>Background islands built at once share the budget's threads and workers (an even share, never below its least,
    /// so an island's pricing keeps its pricers) until the last ends; the queue asks the budget for one more; a pause point
    /// waits while the frames say paused and goes on once they recover, or throws once its island is stopped.</summary>
    [Fact]
    public async System.Threading.Tasks.Task BackgroundIslandsShareTheBudgetAndWaitWhileItIsPaused()
    {
        int configured = DevBuild.IslandWorkers;
        try
        {
            DevBuild.IslandWorkers = 8;
            Assert.True(RoadParallel.AnotherIsland(0));
            Assert.True(RoadParallel.AnotherIsland(1));
            Assert.False(RoadParallel.AnotherIsland(2));
            var first = RoadParallel.BeginBackground();
            Assert.Equal(4, OnBackground(() => RoadParallel.IslandWorkers));
            Assert.Same(first, RoadParallel.BeginBackground());
            Assert.Equal(2, OnBackground(() => RoadParallel.IslandWorkers));
            Assert.Equal(8, RoadParallel.IslandWorkers);
            RoadParallel.EndBackground();
            Assert.True(RoadParallel.Background);
            Assert.Equal(4, OnBackground(() => RoadParallel.IslandWorkers));

            RoadParallel.WaitWhilePaused(System.Threading.CancellationToken.None);
            Assert.Null(RoadParallel.Frame(1f, background: false));
            Assert.StartsWith("Background road work paused", RoadParallel.Frame(2f, background: true));
            Assert.True(RoadParallel.Paused);
            Assert.False(RoadParallel.AnotherIsland(0));
            var waiting = new Beside(() => RoadParallel.WaitWhilePaused(System.Threading.CancellationToken.None));
            waiting.WaitsOrEnds("the worker neither waited nor went on");
            using (var stopped = new System.Threading.CancellationTokenSource())
            {
                stopped.Cancel();
                Assert.Throws<System.OperationCanceledException>(() => RoadParallel.WaitWhilePaused(stopped.Token));
            }
            Assert.False(waiting.Work.IsCompleted);
            Assert.StartsWith("Background road work resumed", RoadParallel.Frame(1f, background: true));
            await Hang.Ends(waiting.Work, "a worker stayed paused");
            RoadParallel.EndBackground();
            Assert.False(RoadParallel.Background);
        }
        finally { RoadParallel.EndBackground(); RoadParallel.EndBudget(); DevBuild.IslandWorkers = configured; }
    }

    /// <summary>The frames the plugin feeds (RoadParallel.Frame) reach no budget before the session's first background island
    /// or after its queue let go (RoadParallel.EndBudget); in between, a second's frames are one sample.</summary>
    [Fact]
    public void FramesReachTheBudgetOnlyWhileAStagedSessionHasOne()
    {
        int configured = DevBuild.IslandWorkers;
        try
        {
            DevBuild.IslandWorkers = 8;
            Assert.Null(RoadParallel.Frame(2f, background: false));
            RoadParallel.BeginBackground();
            RoadParallel.EndBackground();
            Assert.Equal(8, RoadParallel.IslandWorkers);
            for (int i = 0; i < 3; i++) Assert.Null(RoadParallel.Frame(0.25f, background: false));
            Assert.Null(RoadParallel.Frame(0.25f, background: false));
            RoadParallel.BeginBackground();
            Assert.Equal(4, OnBackground(() => RoadParallel.IslandWorkers));
            RoadParallel.EndBackground();
            RoadParallel.EndBudget();
            Assert.Null(RoadParallel.Frame(2f, background: true));
        }
        finally { RoadParallel.EndBackground(); RoadParallel.EndBudget(); DevBuild.IslandWorkers = configured; }
    }

    private static R[] InOrder<T, R>(System.Collections.Generic.IReadOnlyList<T> items, System.Func<T, R> work) => new RoadParallel.SideWork<T, R>(items, work).ToEnd();

    /// <summary>A loaded network's work side by side: the results in the items' order whichever ends first, on several threads,
    /// each seeing the network as the caller does; the first item in order that throws is thrown, the others done.</summary>
    [Fact]
    public void WorkSideBySideKeepsTheItemsOrder()
    {
        int was = DevBuild.IslandWorkers;
        try
        {
            DevBuild.IslandWorkers = 4;
            int[] items = System.Linq.Enumerable.Range(0, 60).ToArray();
            var threads = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
            using var together = new System.Threading.Barrier(4);
            int[] squares = CrossIslandReads.On(7, () => InOrder(items, i =>
            {
                if (threads.TryAdd(System.Environment.CurrentManagedThreadId, i)) Assert.True(together.SignalAndWait(Hang.Limit), "four threads never worked at once (the limit only guards against a hang)");
                Assert.Equal(7, CrossIslandReads.Tag);
                return i * i;
            }));
            Assert.Equal(items.Select(i => i * i), squares);
            Assert.Equal(4, threads.Count);

            int done = 0;
            var thrown = Assert.Throws<System.InvalidOperationException>(() => InOrder(items, i =>
            {
                System.Threading.Interlocked.Increment(ref done);
                return i is 20 or 41 ? throw new System.InvalidOperationException($"item {i}") : i;
            }));
            Assert.Equal(("item 20", items.Length), (thrown.Message, done));

            DevBuild.IslandWorkers = 1;
            int here = System.Environment.CurrentManagedThreadId;
            Assert.All(InOrder(items, _ => System.Environment.CurrentManagedThreadId), id => Assert.Equal(here, id));
        }
        finally { DevBuild.IslandWorkers = was; }
    }

    /// <summary>A prefab is read on the calling thread alone: the locations' index is built before any thread starts, and an item
    /// that asks for a prefab while others work is done again there, once, with no reference taken meanwhile.</summary>
    [Fact]
    public void OnlyTheCallingThreadReadsAPrefab()
    {
        int was = DevBuild.IslandWorkers, here = System.Environment.CurrentManagedThreadId, indexedOn = 0;
        var source = RoadLocationProtection.Source;
        try
        {
            DevBuild.IslandWorkers = 4;
            RoadLocationProtection.Reset();
            RoadLocationProtection.Source = () =>
            {
                indexedOn = System.Environment.CurrentManagedThreadId;
                Assert.False(RoadParallel.SideBySide);
                return System.Array.Empty<RoadLocationProtection.Footprint>();
            };
            var loads = new System.Collections.Concurrent.ConcurrentQueue<int>();
            int[] read = InOrder(System.Linq.Enumerable.Range(0, 40).ToArray(), i => i % 7 != 3 ? i
                : TemporaryAssetRead.Read(() => 0u, () => loads.Enqueue(System.Environment.CurrentManagedThreadId), () => { }, () => i));
            Assert.Equal(System.Linq.Enumerable.Range(0, 40), read);
            Assert.Equal(6, loads.Count);
            Assert.All(loads, id => Assert.Equal(here, id));
            Assert.Equal(here, indexedOn);
            Assert.False(RoadParallel.SideBySide);
        }
        finally { DevBuild.IslandWorkers = was; RoadLocationProtection.Source = source; RoadLocationProtection.Reset(); }
    }
}
