namespace ProceduralRoads;

/// <summary>
/// Worker limits for island generation and candidate pricing. Several islands
/// use one worker each; a single island can instead price candidates in parallel.
/// Building and joining stay ordered within each island because they read the
/// growing road network.
///
/// How many is decided from the machine, or set by a developer (DevBuild.IslandWorkers).
/// </summary>
public static class RoadParallel
{
    /// <summary>How many islands may be built at once. Islands are isolated
    /// networks -- no road on one can join a road on another, and the network
    /// hash is computed in canonical order -- so building them together gives
    /// the same roads as building them in turn. The one owner of server work (docs/OWNERS.md). On a thread working for the
    /// islands staged generation builds in the background (<see cref="OnBackgroundThread"/>) the background budget's
    /// (<see cref="BackgroundBudget"/>: half of them to start, flexed by the game's frame time) shared by the islands being
    /// built, never fewer than its least each (so an island's pricing never changes its pricers mid-search, RoadNetworkRouting)
    /// and never more than the count here: the game plays meanwhile. Every other thread (a run's islands, the starting area
    /// built beside background islands among them) keeps the count here.</summary>
    public static int IslandWorkers => OnBackgroundThread && s_threads != null ? System.Math.Min(BackgroundShare(s_budget, s_backgroundIslands), All) : All;

    /// <summary>Whether this thread works for the islands built in the background: one of the background's own threads
    /// (<see cref="Scheduler"/>: an island's task and its pricing), or a thread laying layouts ahead opened by one
    /// (<see cref="MarkBackgroundThread"/>). Every count, scheduler and priority here is asked per thread, so a run's islands
    /// built meanwhile (a staged first load's starting area) keep their own workers, threads and priority.</summary>
    internal static bool OnBackgroundThread => t_background;

    [System.ThreadStatic] private static bool t_background;

    /// <summary>This thread works for the background islands from now on (<see cref="OnBackgroundThread"/>): a thread laying
    /// layouts ahead opened by one of them (RoadStairRuns.LayoutsAhead).</summary>
    internal static void MarkBackgroundThread() => t_background = true;

    /// <summary>What each of <paramref name="islands"/> background islands may use of <paramref name="budget"/>'s workers: an even
    /// share, never below its least (<see cref="BackgroundBudget.Min"/>).</summary>
    private static int BackgroundShare(BackgroundBudget? budget, int islands) =>
        budget == null ? Half : System.Math.Max(budget.Min, (budget.Workers - s_behind) / System.Math.Max(1, islands));

    private static int All => DevBuild.IslandWorkers > 0 ? DevBuild.IslandWorkers : System.Math.Max(1, System.Environment.ProcessorCount - 1);
    private static int Half => System.Math.Max(1, All / 2);

    private static volatile BelowNormal? s_threads;

    /// <summary>How many background islands are being built now (<see cref="BeginBackground"/> to <see cref="EndBackground"/>).
    /// Main thread writes.</summary>
    private static volatile int s_backgroundIslands;

    /// <summary>Staged generation builds islands while the game plays (<see cref="BeginBackground"/> to <see cref="EndBackground"/>):
    /// on their threads (<see cref="OnBackgroundThread"/>) every count of workers here is the background budget's, and their
    /// work runs below normal priority (<see cref="WorkerPriority"/>, <see cref="Scheduler"/>).</summary>
    internal static bool Background => s_threads != null;

    /// <summary>The priority a thread started for island work runs at: below normal for the background's islands
    /// (<see cref="OnBackgroundThread"/>), normal for every other.</summary>
    internal static System.Threading.ThreadPriority WorkerPriority =>
        OnBackgroundThread ? System.Threading.ThreadPriority.BelowNormal : System.Threading.ThreadPriority.Normal;

    /// <summary>Whether <paramref name="error"/> only says that work was stopped: a cancellation, or one met by several workers at
    /// once (Parallel.For throws them together). With a fault among them it is that fault.</summary>
    internal static bool IsStop(System.Exception error) => error is System.OperationCanceledException
        || error is System.AggregateException several && several.Flatten().InnerExceptions is { Count: > 0 } all && !System.Linq.Enumerable.Any(all, e => e is not System.OperationCanceledException);

    /// <summary>Where island work is scheduled (an island's own task, its pricing's Parallel.For): the background's below-normal
    /// threads for the background's islands (<see cref="OnBackgroundThread"/>), the thread pool for every other, as before.</summary>
    internal static System.Threading.Tasks.TaskScheduler Scheduler =>
        (OnBackgroundThread ? (System.Threading.Tasks.TaskScheduler?)s_threads : null) ?? System.Threading.Tasks.TaskScheduler.Default;

    /// <summary>A background island starts (StagedIslands.Start, main thread, before its work is scheduled): the background
    /// budget's workers (<see cref="BackgroundBudget"/>, the session's, made at its first island), on threads of their own below
    /// normal priority (<see cref="Scheduler"/>), as many as the budget may ever grant, so a worker it adds has its thread; the
    /// islands built at once share them (<see cref="IslandWorkers"/>).</summary>
    internal static System.Threading.Tasks.TaskScheduler BeginBackground()
    {
        BackgroundBudget budget = Budget;
        s_threads ??= new BelowNormal(budget.Max);
        s_backgroundIslands++;
        return s_threads;
    }

    /// <summary>A background island's work is joined (main thread): once no other is being built, the threads end and the workers
    /// are back to their count. The budget stays for the session's next island (<see cref="EndBudget"/>).</summary>
    internal static void EndBackground()
    {
        if (s_backgroundIslands > 0) s_backgroundIslands--;
        if (s_backgroundIslands > 0) return;
        BelowNormal? threads = s_threads;
        s_threads = null;
        threads?.Dispose();
    }

    /// <summary>The session's background budget, made at its first ask (<see cref="BeginBackground"/>, <see cref="AnotherIsland"/>).</summary>
    private static BackgroundBudget Budget =>
        s_budget ??= BackgroundBudget.ForMachine(Half, DevBuild.IslandWorkers > 0 ? DevBuild.IslandWorkers : System.Environment.ProcessorCount - 2);

    /// <summary>Whether the staged queue may start one more background island with <paramref name="running"/> being built
    /// (StagedIslands.Tick, main thread): the budget's call (<see cref="BackgroundBudget.TakesAnotherIsland"/>: spare workers
    /// beyond what the islands built use, not paused), the memory's after (GenerationMemory.OneMoreFits, the first load's island
    /// admission's rule, read by the caller). Shrinking never stops an island being built: it only starts none.</summary>
    internal static bool AnotherIsland(int running) => Budget.TakesAnotherIsland(running, s_behind);

    /// <summary>Whether the background is paused for a low frame rate (<see cref="BackgroundBudget.Paused"/>): no island starts,
    /// and the islands being built wait at their next pause point (<see cref="WaitWhilePaused"/>).</summary>
    internal static bool Paused => s_budget?.Paused == true;

    /// <summary>The session's background budget for the status (the F2 panel, road_status): the workers granted now and the most it
    /// may grant; (0, 0) with no budget.</summary>
    internal static (int Workers, int MaxWorkers) BackgroundWorkerStats() => s_budget is BackgroundBudget b ? (b.Workers, b.Max) : (0, 0);

    /// <summary>Set while the background is not paused: what a pause point waits on (<see cref="WaitWhilePaused"/>).</summary>
    private static readonly System.Threading.ManualResetEventSlim s_running = new(true);

    /// <summary>A background island's pause point (StagedIslands.WaitWhilePaused, on its threads, where its work holds nothing the
    /// game's thread may wait for): waits while the background is paused, or until <paramref name="stop"/> (a drain wakes it,
    /// throwing as a cancel does). Nothing while not paused.</summary>
    internal static void WaitWhilePaused(System.Threading.CancellationToken stop)
    {
        if (!Paused) return;
        s_running.Wait(stop);
    }

    /// <summary>The pause point's gate set to the budget's state, after each sample (<see cref="Frame"/>) and as the session ends.</summary>
    private static void Gate()
    {
        if (Paused) s_running.Reset();
        else s_running.Set();
    }

    /// <summary>The session's background budget, made by its first background island; null before it and after
    /// <see cref="EndBudget"/>.</summary>
    private static volatile BackgroundBudget? s_budget;
    private static float s_sampleSeconds;
    private static int s_sampleFrames, s_sampleCollections = -1;
    private static bool s_sampleBackground;

    /// <summary>The staged queue let go of its session (StagedIslands.Release, main thread): the next session's budget starts
    /// afresh, from the machine and its own frames (an island still joining meanwhile counts half the workers, never fewer
    /// than the budget's least).</summary>
    internal static void EndBudget()
    {
        s_budget = null;
        Gate();
        s_sampleSeconds = 0f;
        s_sampleFrames = 0;
        s_sampleCollections = -1;
        s_sampleBackground = false;
    }

    /// <summary>One game frame while a staged queue holds a session (the plugin's Update, main thread): its length, and whether
    /// a background island was being built in it. About once a second the frames are handed to the budget as one sample (their
    /// mean length, the garbage collections in them, whether any had background work; none while paused, the islands waiting);
    /// its decision, if any, is returned to be logged, and the pause points follow it (<see cref="Gate"/>). Nothing before the
    /// session's budget is made.</summary>
    internal static string? Frame(float seconds, bool background)
    {
        BackgroundBudget? budget = s_budget;
        if (budget == null) return null;
        int collections = System.GC.CollectionCount(0);
        if (s_sampleCollections < 0) s_sampleCollections = collections;
        s_sampleSeconds += seconds;
        s_sampleFrames++;
        s_sampleBackground |= background && !budget.Paused;
        if (s_sampleSeconds < BackgroundBudget.SampleSeconds) return null;
        string? decision = budget.Sample(s_sampleSeconds * 1000f / s_sampleFrames, collections - s_sampleCollections, s_sampleBackground);
        s_sampleSeconds = 0f;
        s_sampleFrames = 0;
        s_sampleCollections = collections;
        s_sampleBackground = false;
        Gate();
        return decision;
    }

    /// <summary>
    /// How many workers a background island may use: driven by what the player feels, not by the
    /// core count. One sample about a second (<see cref="Sample"/>): the game's mean frame time and the garbage collections in
    /// it. Samples with no background work set the reference (a running mean); with no such sample yet, the first one with
    /// background work at the starting budget does. A sample within the reference (no slower than it by more than
    /// <see cref="SlipShare"/> and <see cref="SlipMs"/>, and no more collections than twice its rate and
    /// <see cref="SlipCollections"/>) counts as good; <see cref="GoodToAdd"/> good ones in a row add one worker, up to
    /// <see cref="Max"/> (add slowly); a slipped one halves the workers at once, down to <see cref="Min"/> (AIMD).
    /// <see cref="Min"/> is two wherever the budget can flex (never one once more were granted: pricing chooses its pricers by
    /// whether more than one worker prices, RoadNetworkRouting, and must not change that choice under a running search);
    /// a machine whose half is one worker stays at one.
    /// <para>Islands at once: as many as the workers hold at <see cref="Min"/> each
    /// (<see cref="TakesAnotherIsland"/>): one more starts while the workers have room for it beside those being built, none while
    /// they do not; shrinking never stops an island being built. Low frame rate: a sample whose frame time is past
    /// the reference by <see cref="PauseShare"/> (and <see cref="SlipMs"/>) pauses the background (<see cref="Paused"/>, the
    /// workers halved as on a slip): no island starts and those being built wait at their pause points. It resumes once a
    /// sample is back within the slip line; frames still that slow after <see cref="PauseMostSamples"/> samples are the game's
    /// own pace now (no background work ran in them), so they become the reference and the work resumes at that pace, never
    /// held for good.</para>
    /// Pure, so a test feeds it a frame-time series.
    /// </summary>
    internal sealed class BackgroundBudget
    {
        internal const float SampleSeconds = 1f;
        internal const float SlipShare = 0.10f;
        internal const float SlipMs = 1f;
        internal const int SlipCollections = 2;
        internal const int GoodToAdd = 5;
        internal const float PauseShare = 0.5f;
        internal const int PauseMostSamples = 30;
        private const float ReferenceWeight = 0.2f;

        internal readonly int Min, Max;
        private volatile int _workers;
        private float? _referenceMs;
        private float _referenceCollections;
        private int _good;
        /// <summary>Samples since the background paused; 0 while it runs.</summary>
        private volatile int _paused;

        internal BackgroundBudget(int min, int max, int start)
        {
            if (min < 1 || max < min || start < min || start > max)
                throw new System.ArgumentException($"a budget of {start} workers in {min} to {max}");
            Min = min; Max = max; _workers = start;
        }

        /// <summary>The machine's budget: starting at half the workers (<paramref name="half"/>, the fixed budget it replaces), up
        /// to <paramref name="most"/> (the configured workers, else the cores less two), at least two; one where half is one.</summary>
        internal static BackgroundBudget ForMachine(int half, int most)
        {
            if (half < 2) return new BackgroundBudget(half, half, half);
            int max = System.Math.Max(half, most);
            return new BackgroundBudget(2, max, half);
        }

        /// <summary>The workers granted now.</summary>
        internal int Workers => _workers;

        /// <summary>Whether the background is paused for a low frame rate (see the class).</summary>
        internal bool Paused => _paused > 0;

        /// <summary>Whether one more island may start with <paramref name="running"/> being built: not paused, and the first, or
        /// the workers, less those <paramref name="taken"/> by a player's search, hold <see cref="Min"/> for each island once it starts.</summary>
        internal bool TakesAnotherIsland(int running, int taken = 0) => !Paused && (running == 0 || (running + 1) * Min <= _workers - taken);

        /// <summary>One sample: the mean frame time in it (ms), the collections in it, and whether a background island was built
        /// in it. Returns the decision taken, said in the log, or null for none.</summary>
        internal string? Sample(float frameMs, int collections, bool background)
        {
            if (_paused > 0)
            {
                float paused = _referenceMs!.Value;
                if (frameMs <= paused * (1f + SlipShare) + SlipMs)
                {
                    _paused = 0;
                    _good = 0;
                    return System.FormattableString.Invariant($"Background road work resumed: frame {frameMs:F1} ms, reference {paused:F1} ms ({_workers} workers)");
                }
                if (++_paused <= PauseMostSamples) return null;
                // As slow with nothing running in the background: the game's own pace now.
                _referenceMs = frameMs;
                _paused = 0;
                _good = 0;
                return System.FormattableString.Invariant($"Background road work resumed: frame {frameMs:F1} ms for {PauseMostSamples} s with it paused, the reference now ({_workers} workers)");
            }
            if (_referenceMs is float known && frameMs > known * (1f + PauseShare) + SlipMs)
            {
                int was = _workers;
                _workers = System.Math.Max(Min, _workers / 2);
                _paused = 1;
                _good = 0;
                return System.FormattableString.Invariant(
                    $"Background road work paused: frame {frameMs:F1} ms, reference {known:F1} ms (workers {was} -> {_workers}, of {Min} to {Max})");
            }
            if (!background)
            {
                _referenceMs = _referenceMs is float r ? r + ReferenceWeight * (frameMs - r) : frameMs;
                _referenceCollections += ReferenceWeight * (collections - _referenceCollections);
                _good = 0;
                return null;
            }
            if (_referenceMs is not float reference)
            {
                _referenceMs = frameMs;
                _referenceCollections = collections;
                return null;
            }
            bool slipped = frameMs > reference * (1f + SlipShare) + SlipMs || collections > 2f * _referenceCollections + SlipCollections;
            if (slipped)
            {
                _good = 0;
                if (_workers == Min) return null;
                int was = _workers;
                _workers = System.Math.Max(Min, _workers / 2);
                return Said(was, frameMs, collections, reference);
            }
            if (++_good < GoodToAdd || _workers == Max) return null;
            _good = 0;
            int before = _workers;
            _workers = before + 1;
            return Said(before, frameMs, collections, reference);
        }

        private string Said(int was, float frameMs, int collections, float reference) => System.FormattableString.Invariant(
            $"Background road workers {was} -> {_workers} (of {Min} to {Max}): frame {frameMs:F1} ms, {collections} collection(s), reference {reference:F1} ms, {_referenceCollections:F1}");
    }

    /// <summary>How long a frame waits for <see cref="SideWork{T, R}"/> (milliseconds): its threads work on while the frame is drawn.</summary>
    private const double PartMs = 15;

    /// <summary><paramref name="side"/> as a preparation's steps, a stage of its own: looked at once a frame (<see cref="PartMs"/>),
    /// its items counted, or all of it at once where the preparation runs in one go. Left before its end (the load dropped, or
    /// failed), its threads end first.</summary>
    internal static System.Collections.Generic.IEnumerable<bool> Steps<T, R>(SideWork<T, R> side, RoadPreparation preparation, string stage, string unit)
    {
        preparation.BeginStage(stage, side.Count, unit); yield return true;
        using (side)
        {
            bool ended = false;
            while (!ended)
            {
                int before = side.Done;
                ended = side.Advance(preparation.Draining ? double.PositiveInfinity : PartMs);
                preparation.Checkpoint(side.Done - before);
                preparation.EndSlice(); yield return true;
            }
        }
    }

    /// <summary>
    /// Work done for each of some items on as many threads as islands may be built on (<see cref="IslandWorkers"/>; with one, on
    /// the calling thread), looked at a part at a time or done in one go: the results in the items' order, whichever ended first.
    /// For a loaded network's own work (its locations' ground, its decks, its pieces), each item's independent of the others'. Its
    /// threads work on between the parts (<see cref="Advance"/>), so what they read stands still until all is done or it is
    /// disposed, which ends them (each after the item it is on). Once all have ended, the first in order that threw is thrown.
    /// Each thread sees the network as the caller does (<see cref="CrossIslandReads.Tag"/>), and its buffers go with it. The
    /// game's prefabs are read on the calling thread alone: the locations' footprints first, before any thread starts, and an
    /// item that still asks for one (<see cref="NeedsThisThread"/>, TemporaryAssetRead.Read) is done again there once the others
    /// have ended.
    /// </summary>
    internal sealed class SideWork<T, R> : System.IDisposable
    {
        private readonly System.Collections.Generic.IReadOnlyList<T> m_items;
        private readonly System.Func<T, R> m_work;
        private readonly R[] m_done;
        private readonly System.Exception?[] m_failed;
        /// <summary>Which items have ended, their result or their exception written before (1; read and written volatile).</summary>
        private readonly int[] m_ended;
        private readonly object m_gate = new();
        private System.Threading.Thread[]? m_threads;
        private int m_taken, m_working;
        private volatile bool m_stopped;

        internal SideWork(System.Collections.Generic.IReadOnlyList<T> items, System.Func<T, R> work)
        {
            m_items = items; m_work = work;
            m_done = new R[items.Count];
            m_failed = new System.Exception?[items.Count];
            m_ended = new int[items.Count];
        }

        internal int Count => m_items.Count;
        /// <summary>How many items are done: the first ones, in order.</summary>
        internal int Done { get; private set; }

        /// <summary>The results, once every item is done.</summary>
        internal R[] Results => Done == Count ? m_done : throw new System.InvalidOperationException($"{Done} of {Count} done");

        internal R[] ToEnd()
        {
            using (this) while (!Advance(double.PositiveInfinity)) { }
            return m_done;
        }

        /// <summary>Its threads waited for, for <paramref name="milliseconds"/> at most; whether every item is done. On the calling
        /// thread alone (one worker), items done for that long, at least one.</summary>
        internal bool Advance(double milliseconds)
        {
            if (m_stopped) throw new System.ObjectDisposedException(nameof(SideWork<T, R>));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (m_threads == null && IslandWorkers <= 1)
                while (Done < Count)
                {
                    m_done[Done] = m_work(m_items[Done]); Done++;
                    if (clock.Elapsed.TotalMilliseconds >= milliseconds) break;
                }
            else if (Done < Count)
            {
                if (m_threads == null) Start(System.Math.Min(IslandWorkers, Count - Done));
                bool working;
                lock (m_gate)
                {
                    while (m_working > 0)
                    {
                        double left = milliseconds - clock.Elapsed.TotalMilliseconds;
                        if (left <= 0) break;
                        System.Threading.Monitor.Wait(m_gate, (int)System.Math.Min(System.Math.Ceiling(left), 1000));
                    }
                    working = m_working > 0;
                }
                for (; Done < Count && System.Threading.Volatile.Read(ref m_ended[Done]) != 0; Done++)
                    if (m_failed[Done] is NeedsThisThread)
                    {
                        if (working) break;
                        m_failed[Done] = null;
                        m_done[Done] = m_work(m_items[Done]);
                    }
            }
            if (Done < Count) return false;
            foreach (System.Exception? e in m_failed)
                if (e != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw();
            return true;
        }

        private void Start(int threads)
        {
            RoadLocationProtection.Prime();
            m_taken = Done;
            int island = CrossIslandReads.Tag;
            void Take()
            {
                try
                {
                    RoadNetworkGenerator.GenerationScratch.ForWorker(() => CrossIslandReads.On(island, () =>
                    {
                        t_sideBySide = true;
                        while (!m_stopped)
                        {
                            int i = System.Threading.Interlocked.Increment(ref m_taken) - 1;
                            if (i >= Count) break;
                            try { m_done[i] = m_work(m_items[i]); }
                            catch (System.Exception e) { m_failed[i] = e; }
                            System.Threading.Volatile.Write(ref m_ended[i], 1);
                        }
                        return true;
                    }));
                }
                finally { lock (m_gate) { m_working--; System.Threading.Monitor.PulseAll(m_gate); } }
            }
            m_threads = new System.Threading.Thread[threads];
            for (int t = 0; t < threads; t++)
            {
                m_threads[t] = new System.Threading.Thread(Take) { IsBackground = true, Name = "ProceduralRoads network load" };
                lock (m_gate) m_working++;
                try { m_threads[t].Start(); }
                catch { lock (m_gate) m_working--; throw; }
            }
        }

        /// <summary>Its threads end, each after the item it is on: none reads the network after this.</summary>
        public void Dispose()
        {
            m_stopped = true;
            lock (m_gate) while (m_working > 0) System.Threading.Monitor.Wait(m_gate);
        }
    }

    /// <summary>Whether this thread is one of several doing a loaded network's work side by side (<see cref="SideWork{T, R}"/>): it may
    /// read none of the game's prefabs, which only the main thread can.</summary>
    internal static bool SideBySide => t_sideBySide;
    [System.ThreadStatic] private static bool t_sideBySide;

    /// <summary>An item of <see cref="SideWork{T, R}"/> asked for what only the thread that called it may read.</summary>
    internal sealed class NeedsThisThread : System.Exception
    {
        internal NeedsThisThread() : base("a prefab is read on the main thread alone") { }
    }

    /// <summary>One long job a player waits for while the game plays (a road they survey, PlayerRoadClientPlanner), on a thread of
    /// its own below normal priority, as the background islands' are, and out of the same budget: the islands have that much less
    /// meanwhile (<see cref="BackgroundShare"/>). Cancelled where it ends by <paramref name="stop"/>.</summary>
    internal static System.Threading.Tasks.Task<T> BehindTheGame<T>(System.Func<T> job, System.Threading.CancellationToken stop)
    {
        var done = new System.Threading.Tasks.TaskCompletionSource<T>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        System.Threading.Interlocked.Increment(ref s_behind);
        new System.Threading.Thread(() =>
        {
            T made = default!;
            System.Exception? fault = null;
            try { made = job(); }
            catch (System.Exception e) { fault = e; }
            System.Threading.Interlocked.Decrement(ref s_behind);
            if (fault == null) done.SetResult(made);
            else if (fault is System.OperationCanceledException && stop.IsCancellationRequested) done.SetCanceled();
            else done.SetException(fault);
        }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "ProceduralRoads player road" }.Start();
        return done.Task;
    }

    /// <summary>The threads a player's search has now (<see cref="BehindTheGame"/>).</summary>
    private static volatile int s_behind;

    /// <summary>Whether a player waits for a search now: its frames are read for the budget as a background island's are (<see cref="Frame"/>).</summary>
    internal static bool PlayerWaits => s_behind > 0;

    /// <summary>The threads a player's searches have now, and the most a search of theirs may have (<see cref="PlayerWays"/>).</summary>
    internal static (int Searching, int Allowed) PlayerThreads => (s_behind, System.Math.Max(2, s_budget?.Workers ?? Half));

    /// <summary>How many of <paramref name="ways"/> to a road are searched at once, the asking thread's own among them: what the budget
    /// grants less what other searches of the player's have, two at least, so a road on stairs and one with none never wait for each other.</summary>
    internal static int PlayerWays(int ways) => WaysOf(Budget.Workers, System.Math.Max(0, s_behind - 1), ways);

    /// <summary><see cref="PlayerWays"/> of a budget of <paramref name="workers"/> with <paramref name="taken"/> of them in use.</summary>
    internal static int WaysOf(int workers, int taken, int ways) => System.Math.Min(ways, System.Math.Max(2, workers - taken));

    /// <summary>
    /// The threads a background island runs on (<see cref="BeginBackground"/>), below normal priority: its own task and its
    /// pricing (<see cref="Scheduler"/>), so no island work of the background runs at normal priority.
    /// </summary>
    private sealed class BelowNormal : System.Threading.Tasks.TaskScheduler, System.IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<System.Threading.Tasks.Task> _queue = new();
        private readonly System.Threading.Thread[] _threads;
        [System.ThreadStatic] private static BelowNormal? t_mine;

        internal BelowNormal(int threads)
        {
            _threads = new System.Threading.Thread[System.Math.Max(1, threads)];
            for (int i = 0; i < _threads.Length; i++)
            {
                _threads[i] = new System.Threading.Thread(Work)
                    { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "ProceduralRoads staged island" };
                _threads[i].Start();
            }
        }

        private void Work() => RoadNetworkGenerator.GenerationScratch.ForWorker(() =>
        {
            t_mine = this;
            t_background = true;
            while (true)
            {
                if (!_queue.TryTake(out System.Threading.Tasks.Task? task))
                {
                    // Nothing waits (its pricing is done, or its island): the buffers go until there is work again.
                    RoadNetworkGenerator.GenerationScratch.ReleaseMine();
                    if (!_queue.TryTake(out task, System.Threading.Timeout.Infinite)) break;
                }
                TryExecuteTask(task);
            }
            return true;
        });

        public override int MaximumConcurrencyLevel => _threads.Length;
        protected override void QueueTask(System.Threading.Tasks.Task task) => _queue.Add(task);
        // A wait on one of its own threads runs the task waited for there (a task already run is skipped where it is dequeued).
        protected override bool TryExecuteTaskInline(System.Threading.Tasks.Task task, bool taskWasPreviouslyQueued) =>
            ReferenceEquals(t_mine, this) && TryExecuteTask(task);
        protected override System.Collections.Generic.IEnumerable<System.Threading.Tasks.Task> GetScheduledTasks() => _queue.ToArray();

        public void Dispose()
        {
            _queue.CompleteAdding();
            foreach (System.Threading.Thread thread in _threads) thread.Join();
            _queue.Dispose();
        }
    }

    /// <summary>How many islands are being built right now. Set before the
    /// island loop so pricing knows whether there is anything spare.</summary>
    public static int IslandsRunning = 1;

    /// <summary>Pricing threads WITHIN one island. Islands in parallel already
    /// use the machine, and nesting the two only oversubscribes it -- but a
    /// world with a single island has nothing to spread, so there the threads
    /// go back to pricing. A background island (<see cref="OnBackgroundThread"/>) prices on its share of the background budget
    /// (<see cref="IslandWorkers"/>), whatever a run building beside it counts.</summary>
    public static int PricingWorkers => !OnBackgroundThread && IslandsRunning > 1 ? 1 : IslandWorkers;

    /// <summary>Per side (0: a run's islands, 1: the background's, <see cref="OnBackgroundThread"/>): islands not finished yet
    /// (<see cref="Islands"/>), island workers waiting on work laid ahead for them, and the work laid ahead now
    /// (RoadStairRuns.LayoutsAhead). The two sides never count each other's islands, so a run's last island gets its spare
    /// workers whatever the background builds beside it.</summary>
    private static int s_left, s_waiting, s_ahead;
    private static int s_backLeft, s_backWaiting, s_backAhead;

    private static int Side => OnBackgroundThread ? 1 : 0;
    private static ref int Left(int side) => ref side == 1 ? ref s_backLeft : ref s_left;
    private static ref int WaitingOn(int side) => ref side == 1 ? ref s_backWaiting : ref s_waiting;
    private static ref int Ahead(int side) => ref side == 1 ? ref s_backAhead : ref s_ahead;

    /// <summary>This side's islands are about to be built (<paramref name="count"/> of them): a run's (<see cref="Side"/> 0), or
    /// none left of the background's (its last island ended).</summary>
    internal static void Islands(int count) => System.Threading.Volatile.Write(ref Left(Side), count);

    /// <summary>One more background island is being built beside those counted (RoadNetworkGenerator.GenerationWork.BuildLater,
    /// on its thread): counted until it finishes (<see cref="IslandDone"/>).</summary>
    internal static void IslandStarts() => System.Threading.Interlocked.Increment(ref Left(Side));

    /// <summary>An island worker finished its island.</summary>
    internal static void IslandDone() => System.Threading.Interlocked.Decrement(ref Left(Side));

    /// <summary>An island worker waits (true) for work laid ahead for it, or goes on (false).</summary>
    internal static void Waiting(bool waits) => System.Threading.Interlocked.Add(ref WaitingOn(Side), waits ? 1 : -1);

    /// <summary>Workers spare now for the last island's work laid ahead: the last island left of a generation gets the workers
    /// the others left (<see cref="IslandWorkers"/>, less itself unless it waits, less those laying ahead), as a world of one
    /// island gets every worker for its pricing (<see cref="PricingWorkers"/>); none while two or more islands are being built.
    /// Asked of this thread's side.</summary>
    internal static int Spare => System.Threading.Volatile.Read(ref Left(Side)) != 1 ? 0 : SpareNow(Side, System.Threading.Volatile.Read(ref Ahead(Side)));

    /// <summary>Workers spare now for a location's approach aims laid ahead: as <see cref="Spare"/>, and while several
    /// of a run's islands are still built, once every island has its worker: the workers the finished ones left, shared by those
    /// still built.</summary>
    internal static int SpareForAims => SpareNow(Side, System.Threading.Volatile.Read(ref Ahead(Side)));

    /// <summary>The current spare-worker count of side <paramref name="side"/> for queries and reservations.</summary>
    private static int SpareNow(int side, int ahead)
    {
        int left = System.Threading.Volatile.Read(ref Left(side));
        // A run's islands not finished are at most its workers only once each has one.
        if (left < 1 || left > 1 && (side != 0 || left > IslandWorkers)) return 0;
        return IslandWorkers - (left - System.Threading.Volatile.Read(ref WaitingOn(side))) - ahead;
    }

    /// <summary>Takes a spare worker of this thread's side to lay ahead on, if there is one.</summary>
    internal static bool TakeSpare()
    {
        int side = Side;
        while (true)
        {
            int ahead = System.Threading.Volatile.Read(ref Ahead(side));
            if (SpareNow(side, ahead) <= 0) return false;
            if (System.Threading.Interlocked.CompareExchange(ref Ahead(side), ahead + 1, ahead) == ahead) return true;
        }
    }

    /// <summary>Gives back a worker <see cref="TakeSpare"/> took.</summary>
    internal static void ReturnSpare() => System.Threading.Interlocked.Decrement(ref Ahead(Side));
}
