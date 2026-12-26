using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadStairRuns
{
    /// <summary>The layouts <see cref="LayOnce"/> asks for a road staircase, in order, and lays ahead
    /// (<see cref="LayoutsAhead.Offer"/>): the one owner of their calls. First free of the road's headings (its facing prices
    /// them) in its cells; then, where that found nothing or nothing usable, free of its cells (still facing as the first, its
    /// allowance held); with no facing, the second is laid on the whole allowance.</summary>
    internal static readonly (float? arriving, float? leaving, bool corridor, bool retried, bool faced)[] Ladder =
        { (null, null, true, true, true), (null, null, false, false, true) };
    /// <summary>As <see cref="Ladder"/>, where the first faces the road: the second is held, and a third, faced freely, follows.</summary>
    internal static readonly (float? arriving, float? leaving, bool corridor, bool retried, bool faced)[] FacedLadder =
        { (null, null, true, true, true), (null, null, false, true, true), (null, null, false, false, false) };
    /// <summary>Whether a road staircase's freer layouts (out of the road's cells, faced freely) are asked for after its first,
    /// priced search: where it found nothing, or found one it cannot use.
    /// <paramref name="usable"/> is read only for a layout that was reached.</summary>
    internal static bool FreeLayoutsAsked(StairPlan first, Func<StairPlan, bool> usable) => !first.Reached || !usable(first);

    /// <summary>
    /// The last island's stretch's later layouts laid ahead on the workers the other islands, all finished, left
    /// (<see cref="RoadParallel.Spare"/>):
    /// where a stretch's layout fails, <see cref="LayOnce"/> lays the next of its ladder (free of the road's headings, then of
    /// its cells, then of its facing), each a pure layout of its call (<see cref="PlanKey"/>), so those are laid on spare
    /// workers while the first is laid, and <see cref="Plan"/> takes the one it asks for as if it had laid it itself, exactly:
    /// the same call, the same layout, stored as Plan stores its own (<see cref="PlanCache.Store"/>). A layout never asked for
    /// is dropped, so the layouts made this generation are those laid without it. A location's approach aims are laid ahead the
    /// same way, and those also while several of a run's islands are still built, on the workers the finished ones left
    /// (<see cref="RoadParallel.SpareForAims"/>). Nothing is laid ahead where no worker is spare, on a thread no generation runs
    /// (<see cref="Start"/>), or for a layout traced.
    /// </summary>
    internal static class LayoutsAhead
    {
        private sealed class Job
        {
            public readonly PlanKey? Key;
            public readonly LocationLay? LocationKey;
            public readonly Func<StairPlan> Make;
            public readonly int Island;
            public readonly bool Unpriced;
            /// <summary>0 waiting, 1 being laid, 2 laid, 3 dropped (or taken back by its owner to lay itself).</summary>
            public int State;
            public StairPlan? Plan;
            public StairKeepOut.ReadBox? Read;
            public bool Paid, Failed;
            /// <summary>Whether its search turned an end away for its held heading alone (StairLayout.EndsTurnedAway).</summary>
            public bool EndTurned;
            /// <summary>The unheld pieces its search tallied, added once it is taken (StairLayout.Holding).</summary>
            public int Unheld;
            public Job(PlanKey key, Func<StairPlan> make, int island, bool unpriced) { Key = key; Make = make; Island = island; Unpriced = unpriced; }
            public Job(LocationLay locationKey, Func<StairPlan> make, int island, bool unpriced) { LocationKey = locationKey; Make = make; Island = island; Unpriced = unpriced; }
        }

        private static readonly object s_gate = new();
        /// <summary>Layouts laid ahead and taken (tests).</summary>
        internal static int Taken;
        /// <summary>Layouts laid ahead (tests).</summary>
        internal static int Laid;
#if ROADS_TESTS
        /// <summary>Called on the offering thread as its stretch's layouts are queued, with whether none of them is waiting or being laid.</summary>
        internal static Action<Func<bool>>? OfferedForTests;
#endif
        private static readonly Queue<Job> s_queue = new();
        /// <summary>What one <see cref="Start"/> opened: its spare workers and whether they are told to stop. <see cref="Stop"/> ends only the opening it is given, so a cancelled run that ends after the next one starts leaves the next one's workers.</summary>
        internal sealed class Opening
        {
            internal readonly List<Thread> Threads = new();
            internal volatile bool Stopping;
            /// <summary>Opened by a background island (RoadParallel.OnBackgroundThread): its threads work for the background's
            /// islands alone, and only those offer it layouts, so a run's islands built beside them keep to their own side.</summary>
            internal readonly bool Background = RoadParallel.OnBackgroundThread;
        }

        private static Opening? s_open;
        [ThreadStatic] private static Opening? t_opening;
        /// <summary>The layouts this thread's current stretch offered (<see cref="Offer"/>).</summary>
        private sealed class OfferedScratch : RoadNetworkGenerator.GenerationScratch
        {
            public List<Job>? Jobs;
            public List<Job>? LocationJobs;
            internal override void Clear()
            {
                Jobs = null;
                LocationJobs = null;
            }
        }

        [ThreadStatic] private static OfferedScratch? t_offered;
        private static List<Job>? Mine
        {
            get => t_offered?.Jobs;
            set
            {
                if (t_offered == null || t_offered.Released) t_offered = new OfferedScratch();
                t_offered.Jobs = value;
            }
        }
        private static List<Job>? MineLocations
        {
            get => t_offered?.LocationJobs;
            set
            {
                if (t_offered == null || t_offered.Released) t_offered = new OfferedScratch();
                t_offered.LocationJobs = value;
            }
        }
        [ThreadStatic] private static Job? t_job;

        /// <summary>The spare workers for one generation's islands: <see cref="RoadParallel.IslandWorkers"/> threads, each laying a
        /// waiting layout only while a worker is spare. Returns what it opened, for <see cref="Stop"/>; null where workers are
        /// already running (another run's: this start opened nothing and its end must stop nothing).</summary>
        internal static Opening? Start(
#if ROADS_TESTS
            Action<Thread>? beforeStart = null
#endif
        )
        {
            var opening = new Opening();
            int started = 0;
            try
            {
                lock (s_gate)
                {
                    if (s_open != null) return null;
                    for (int i = 0; i < RoadParallel.IslandWorkers; i++)
                    {
                        var t = new Thread(() => RoadNetworkGenerator.GenerationScratch.ForWorker(() =>
                        {
                            Work(opening);
                            return true;
                        })) { IsBackground = true, Name = "ProceduralRoads layouts ahead", Priority = RoadParallel.WorkerPriority };
                        opening.Threads.Add(t);
#if ROADS_TESTS
                        beforeStart?.Invoke(t);
#endif
                        t.Start();
                        started++;
                    }
                    Volatile.Write(ref s_open, opening);
                    return opening;
                }
            }
            catch
            {
                // Work cannot enter the gate until Start leaves it. An unpublished opening's
                // workers exit there without touching the queue, even if the next run has started.
                for (int i = 0; i < started; i++) opening.Threads[i].Join();
                throw;
            }
        }

        /// <summary>Abandons every unused layout and joins the spare workers <paramref name="opened"/> started (what
        /// <see cref="Start"/> returned) at their next search stop. Null, or an opening already stopped: nothing.</summary>
        internal static void Stop(Opening? opened)
        {
            if (opened == null) return;
            lock (s_gate)
            {
                if (!ReferenceEquals(s_open, opened)) return;
                Volatile.Write(ref s_open, null);
                opened.Stopping = true;
                foreach (Job job in s_queue) if (job.State == 0) job.State = 3;
                s_queue.Clear();
                Monitor.PulseAll(s_gate);
            }
            foreach (Thread t in opened.Threads) t.Join();
        }

        /// <summary>A worker became spare (an island finished): the waiting layouts are looked at again.</summary>
        internal static void Wake()
        {
            lock (s_gate) Monitor.PulseAll(s_gate);
        }

        /// <summary>
        /// Offers the layouts this thread's stretch may ask for next, each by <see cref="Plan"/>'s call (its arguments as Plan
        /// takes them), in the order it would ask; replaces what the thread offered before (abandoned where unused). Only where
        /// a worker is spare now on an opening of this thread's side (<see cref="Opening.Background"/>), and only layouts Plan would lay (not cached, not refused unlaid).
        /// </summary>
        internal static void Offer(Vector2 a, Vector2 b, StairKit kit, LayoutGround ground, List<Vector2>? corridor, int topLandings, bool relayPads,
            float? facing, float? topFacing, RoadEndRing? ring, IReadOnlyList<(float? arriving, float? leaving, bool corridor, bool retried, bool faced)> ladder, RoadRules rules, bool skipRelaxed = false)
        {
            Drop();
            Opening? open = Volatile.Read(ref s_open);
            if (open == null || open.Background != RoadParallel.OnBackgroundThread || StairLayout.Trace != null || StairLayout.KeptPad.HasValue || RoadParallel.Spare <= 0) return;
            List<Job>? mine = null;
            foreach (var (arriving, leaving, inCorridor, retried, faced) in ladder)
            {
                List<Vector2>? cells = inCorridor ? corridor : null;
                float? f = faced ? facing : null, tf = faced ? topFacing : null;
                PlanKey key = KeyOf(a, b, kit, ground, arriving, leaving, cells, StairCover.RoadStaircase, topLandings, null, null, ShareOf(retried, rules),
                    relayPads, f, tf, null, ring, null, rules, skipRelaxed);
                if (s_plans.Has(key) || Unlaid(a, b, cells, ground, rules) != null) continue;
                PlainLaid? plain = PlainOf(key);
                if (plain is { Answers: true }) continue;
                List<Vector2>? own = cells == null ? null : new List<Vector2>(cells);
                (mine ??= new List<Job>()).Add(new Job(key,
                    () => LayOut(key, arriving, leaving, own, StairCover.RoadStaircase, topLandings, null, null, relayPads, f, tf, null, ring, null, plain: plain),
                    CrossIslandReads.Current, StairLayout.UnpricedLedge));
            }
            if (mine == null) return;
            Mine = mine;
            lock (s_gate)
            {
                if (!ReferenceEquals(s_open, open)) { Mine = null; return; }
                foreach (Job job in mine) s_queue.Enqueue(job);
                Monitor.PulseAll(s_gate);
            }
#if ROADS_TESTS
            OfferedForTests?.Invoke(() => mine.TrueForAll(job => Volatile.Read(ref job.State) >= 2));
#endif
        }

        /// <summary>Drops this stretch's unused layouts, including searches already running.</summary>
        internal static void Drop()
        {
            List<Job>? mine = Mine;
            if (mine == null) return;
            Mine = null;
            DropList(mine);
        }

        /// <summary>Offers an approach's later aims' <see cref="LocationLay"/>s to spare workers while the caller searches the
        /// first aim; unused aims are abandoned via <see cref="DropLocation"/> as soon as an earlier aim succeeds.</summary>
        internal static void OfferLocation(IReadOnlyList<LocationLay> lays)
        {
            DropLocation();
            Opening? open = Volatile.Read(ref s_open);
            if (open == null || open.Background != RoadParallel.OnBackgroundThread || StairLayout.Trace != null || RoadParallel.SpareForAims <= 0 || lays.Count == 0) return;
            List<Job>? mine = null;
            int island = CrossIslandReads.Current;
            bool unpriced = StairLayout.UnpricedLedge;
            for (int i = 0; i < lays.Count; i++)
            {
                LocationLay lay = lays[i];
                if (s_plans.HasLocation(lay)) continue;
                (mine ??= new List<Job>()).Add(new Job(lay, () => lay.Lay(), island, unpriced));
            }
            if (mine == null) return;
            MineLocations = mine;
            lock (s_gate)
            {
                if (!ReferenceEquals(s_open, open)) { MineLocations = null; return; }
                foreach (Job job in mine) s_queue.Enqueue(job);
                Monitor.PulseAll(s_gate);
            }
        }

        /// <summary>Drops this approach's unused ahead aims, abandoning any still running on spare workers.</summary>
        internal static void DropLocation()
        {
            List<Job>? mine = MineLocations;
            if (mine == null) return;
            MineLocations = null;
            DropList(mine);
        }

        private static void DropList(List<Job> mine)
        {
            lock (s_gate)
            {
                foreach (Job job in mine)
                {
                    Volatile.Write(ref job.State, 3);
                    job.Plan = null;
                }
                mine.Clear();
                Monitor.PulseAll(s_gate);
            }
        }

        /// <summary>Takes a <see cref="LocationLay"/> laid ahead by a spare worker (waiting if in progress); false if none was
        /// started or it failed. <paramref name="endTurned"/>: whether its search turned an end away for its held heading alone.</summary>
        internal static bool TakeLocation(LocationLay lay, out StairPlan? plan, out StairKeepOut.ReadBox? read, out bool endTurned)
        {
            plan = null; read = null; endTurned = false;
            List<Job>? mine = MineLocations;
            if (mine == null) return false;
            Job? job = null;
            foreach (Job j in mine) if (j.LocationKey != null && j.LocationKey.Equals(lay)) { job = j; break; }
            if (job == null) return false;
            using var cancellation = RoadLifecycleManager.WakeOnCancellation(Wake);
            lock (s_gate)
            {
                RoadLifecycleManager.ThrowIfCancellationRequested();
                if (job.State == 0) { job.State = 3; return false; }
                if (job.State == 1)
                {
                    RoadParallel.Waiting(true);
                    Monitor.PulseAll(s_gate);
                    try
                    {
                        while (job.State == 1)
                        {
                            RoadLifecycleManager.ThrowIfCancellationRequested();
                            Monitor.Wait(s_gate);
                        }
                        RoadLifecycleManager.ThrowIfCancellationRequested();
                    }
                    finally { RoadParallel.Waiting(false); }
                }
                if (job.State != 2 || job.Failed) return false;
                job.State = 3;
            }
            plan = job.Plan;
            read = job.Read;
            endTurned = job.EndTurned;
            StairLayout.AddUnheld(job.Unheld);
            DevBuild.Count(ref Taken);
            return true;
        }

        /// <summary>
        /// The layout this thread offered for <paramref name="key"/>, laid ahead (waiting for it while a worker lays it), and
        /// whether its search paid the foot's ledge price; false where it offered none, no worker began it (it is taken back
        /// and the caller lays it), or its laying failed or missed preparation (the caller lays it, as it would have).
        /// </summary>
        internal static bool Take(PlanKey key, out StairPlan? plan, out bool paid)
        {
            plan = null; paid = false;
            List<Job>? mine = Mine;
            if (mine == null) return false;
            Job? job = null;
            foreach (Job j in mine) if (j.Key != null && j.Key.Equals(key)) { job = j; break; }
            if (job == null) return false;
            using var cancellation = RoadLifecycleManager.WakeOnCancellation(Wake);
            lock (s_gate)
            {
                RoadLifecycleManager.ThrowIfCancellationRequested();
                if (job.State == 0) { job.State = 3; return false; }
                if (job.State == 1)
                {
                    // Waiting, this island's worker is spare.
                    RoadParallel.Waiting(true);
                    Monitor.PulseAll(s_gate);
                    try
                    {
                        while (job.State == 1)
                        {
                            RoadLifecycleManager.ThrowIfCancellationRequested();
                            Monitor.Wait(s_gate);
                        }
                        RoadLifecycleManager.ThrowIfCancellationRequested();
                    }
                    finally { RoadParallel.Waiting(false); }
                }
                if (job.State != 2 || job.Failed) return false;
                job.State = 3;
            }
            plan = job.Plan;
            paid = job.Paid;
            StairLayout.AddUnheld(job.Unheld);
            DevBuild.Count(ref Taken);
            return true;
        }

        /// <summary>The roads each island being built has begun: what an idle spare worker's buffers are kept by (<see cref="RoadBegins"/>).</summary>
        private static readonly Dictionary<int, int> s_roads = new();
        /// <summary>The spare workers waiting for work with buffers in hand: a layout goes to one of them before a worker without any
        /// makes its own.</summary>
        private static int s_idleHolding;
#if ROADS_TESTS
        internal static int IdleHolding { get { lock (s_gate) return s_idleHolding; } }
#endif

        /// <summary>A road of this thread's island begins (RoadNetworkGenerator.GenerateRoad): a spare worker that last laid for the
        /// island, and nothing for the whole road before this one, lets go of its buffers, and makes them again when it next lays.</summary>
        internal static void RoadBegins()
        {
            if (Volatile.Read(ref s_open) == null) return;
            lock (s_gate)
            {
                int island = CrossIslandReads.Me;
                s_roads.TryGetValue(island, out int begun);
                s_roads[island] = begun + 1;
                Monitor.PulseAll(s_gate);
            }
        }

        /// <summary>Island <paramref name="island"/> is built: a spare worker that last laid for it lets go of its buffers.</summary>
        internal static void IslandBuilt(int island)
        {
            lock (s_gate)
                if (s_roads.Remove(island)) Monitor.PulseAll(s_gate);
        }

        private static void Work(Opening opening)
        {
            t_opening = opening;
            if (opening.Background) RoadParallel.MarkBackgroundThread();
            // The island a layout was last laid for here, and its road; none while this thread holds no buffers.
            (int island, int road)? laidOn = null;
            void Wait()
            {
                if (laidOn is var (island, road) && (!s_roads.TryGetValue(island, out int begun) || begun - road > 1)) { RoadNetworkGenerator.GenerationScratch.ReleaseMine(); laidOn = null; }
                if (laidOn == null) { Monitor.Wait(s_gate); return; }
                s_idleHolding++;
                try { Monitor.Wait(s_gate); }
                finally { s_idleHolding--; }
            }
            while (true)
            {
                Job? job = null;
                lock (s_gate)
                {
                    while (true)
                    {
                        if (!ReferenceEquals(s_open, opening)) return;
                        while (s_queue.Count > 0 && s_queue.Peek().State != 0) s_queue.Dequeue();
                        if (s_queue.Count > (laidOn == null ? s_idleHolding : 0) && RoadParallel.TakeSpare())
                        {
                            // Only while the generation's memory allows (GenerationMemory.IslandAdmission).
                            if (GenerationMemory.IslandAdmission.Running is { } admission && !admission.MayLayAhead())
                            {
                                RoadParallel.ReturnSpare();
                                Wait();
                                continue;
                            }
                            job = s_queue.Dequeue();
                            job.State = 1;
                            if (!s_roads.TryGetValue(job.Island, out int begun)) s_roads[job.Island] = begun;
                            laidOn = (job.Island, begun);
                            break;
                        }
                        Wait();
                    }
                }
                try { Run(job); }
                finally
                {
                    RoadParallel.ReturnSpare();
                    lock (s_gate)
                    {
                        if (job.State == 1) job.State = opening.Stopping ? 3 : 2;
                        if (job.State == 3) job.Plan = null;
                        Monitor.PulseAll(s_gate);
                    }
                }
            }
        }

        /// <summary>At the layout search's existing stop check, leave work its stretch no longer needs.</summary>
        internal static void ThrowIfAbandoned()
        {
            Job? job = t_job;
            if (job != null && (t_opening is { Stopping: true } || Volatile.Read(ref job.State) == 3))
                throw new OperationCanceledException();
        }

        /// <summary>Lays <paramref name="job"/> as its owner would: on its island (CrossIslandReads), with its ledge setting, and
        /// noting whether its search paid the ledge price and whether it missed preparation (then its owner lays it itself, so
        /// the miss marks its road).</summary>
        private static void Run(Job job)
        {
            bool unpriced = StairLayout.UnpricedLedge;
            t_job = job;
            try
            {
                ThrowIfAbandoned();
                StairLayout.UnpricedLedge = job.Unpriced;
                LocationLevelling.PreparationMissedHere = false;
                int before = StairLayout.LedgePrices, turned = StairLayout.EndsTurnedAway;
                // Search counters (log only): a rung or approach aim laid ahead on a spare worker.
                DevBuild.Note(ref StairLayout.SearchTier, "ahead");
                DevBuild.Note(ref StairLayout.SearchCause, job.LocationKey != null ? "A-ahead" : "R7-ahead");
                StairPlan plan;
                if (job.LocationKey != null)
                {
                    StairKeepOut.ReadBox? read = null;
                    plan = StairLayout.Holding(() => CrossIslandReads.On(job.Island, () => StairKeepOut.Reading(job.Make, out read)), out job.Unheld);
                    job.Read = read;
                }
                else
                {
                    plan = StairLayout.Holding(() => CrossIslandReads.On(job.Island, job.Make), out job.Unheld);
                }
                job.Paid = StairLayout.LedgePrices != before;
                job.EndTurned = StairLayout.EndsTurnedAway != turned;
                job.Failed = LocationLevelling.PreparationMissedHere;
                job.Plan = plan;
                DevBuild.Count(ref Laid);
            }
            catch (Exception)
            {
                // Its owner lays it and meets the same fault itself.
                job.Failed = true;
            }
            finally
            {
                t_job = null;
                StairLayout.UnpricedLedge = unpriced;
                LocationLevelling.PreparationMissedHere = false;
            }
        }
    }
}
