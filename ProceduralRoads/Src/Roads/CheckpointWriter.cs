using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ProceduralRoads;

/// <summary>
/// When a staged island's checkpoints are written, and when a road may be stored while they are:
/// the one writer of the open store (<see cref="CheckpointStore"/>), a thread of its own beside the islands' workers,
/// writing what islands hand it in the order handed; and the one commit permit. An island built in the background
/// (StagedIslands.Start, <see cref="Island"/>) hands its checkpoint over at each of its routing's checkpoints
/// (RoadNetworkGenerator.RouteCheckpoint: its routing and its image, made on its own thread) and goes on only once it is on the disk.
/// A road that begins to be stored on such an island takes the permit first (<see cref="BeforeStoring"/>) and holds it until its
/// island's next checkpoint is on the disk: so at any moment at most one stored road, over every island, is not yet in a checkpoint,
/// and a stop at any moment repeats at most that one, with the pairs being priced or the one step of searches in hand. Each checkpoint is of its island's attempt (StagedIslands.Attempt.Generation):
/// an attempt let go of (<see cref="Forget"/>) has none put in place from then on and its files deleted. No wait here waits on the game's thread: the writer reads only the disk, and
/// every wait ends with the island's stop (a drain). A disk that refuses a write (full, gone) stalls the writer, said once: islands
/// go on to their next road and wait there, the queue starts none (StagedIslands), and the write is tried again at each save
/// (<see cref="Retry"/>) until the disk takes it. An island whose checkpoint cannot be made (its image refused) is said and goes on
/// without checkpoints: after a stop it is built again from its last one, or whole.
/// <para>
/// What a stop recovers, and its limits (by design): only the builds the loaded save names are built on
/// (<see cref="Open"/>): an island the save names is built on from its newest checkpoint (at most the one road after it repeated),
/// and work on an island begun after the last save, or before the session's first save (a kill then), is built again from its
/// start. A newest file that does not read whole falls back to the one before it (CheckpointStore.Read, ReadAnchors); one that
/// reads whole but is refused as it is built on is not retried from the one before: the island is built from its start. Each write
/// is flushed and put in place by one replace, but the directory itself is not flushed: a kill of the process at any moment is
/// covered, a power loss is not proven to be. A published island's files stay until the next load deletes what no save names;
/// a world kept in the cloud keeps its checkpoints beside the game's local copy of it (CheckpointStore.World), so deleting the
/// cloud world leaves them. The anchors are rewritten whole at each save, on the game's thread, and flushed before the save goes
/// on: a quit's own save must name its builds on the disk before the store closes; the file holds each save of the
/// session once with only the builds still on the disk (<see cref="Saved"/>), a few bytes a save.
/// </para>
/// </summary>
internal static class CheckpointWriter
{
    private sealed class Job
    {
        internal readonly CheckpointStore.Kept Kept;
        internal readonly long Attempt;
        internal readonly CancellationToken Stop;
        internal readonly bool Again;
        internal readonly ManualResetEventSlim Done = new(false);
        internal bool Written;
        internal Job(CheckpointStore.Kept kept, long attempt, CancellationToken stop, bool again) { Kept = kept; Attempt = attempt; Stop = stop; Again = again; }
    }

    private static readonly object s_gate = new();
    private static CheckpointStore? s_store;
    private static Thread? s_thread;
    private static readonly Queue<Job> s_jobs = new();
    private static bool s_closing, s_retry;
    private static string? s_stalled;

    /// <summary>The commit permit: held from a checkpointing island's road beginning to be stored until its next checkpoint is on
    /// the disk (<see cref="BeforeStoring"/>).</summary>
    private static readonly SemaphoreSlim s_permit = new(1, 1);

    /// <summary>The store open (<see cref="Open"/>), or null: islands are then built without checkpoints.</summary>
    internal static CheckpointStore? Store { get { lock (s_gate) return s_store; } }

    /// <summary>Why the writer is stalled (the disk refused its last write), or null.</summary>
    internal static string? Stalled { get { lock (s_gate) return s_stalled; } }

    /// <summary>By island tag, the build whose checkpoints are this session's work on it (<see cref="CheckpointStore.Kept.Chain"/>):
    /// one the loaded save continues from (<see cref="s_loaded"/>), or one begun this session (<see cref="BuildsOn"/>). Under s_gate.</summary>
    private static readonly Dictionary<int, Guid> s_chains = new();

    /// <summary>By island tag, the builds the loaded save continues from (its anchor) that no attempt has built on yet. Under s_gate.</summary>
    private static readonly Dictionary<int, Guid> s_loaded = new();

    /// <summary>The anchors of the loaded save and of every save prepared this session, in that order (<see cref="Saved"/>). Under s_gate.</summary>
    private static readonly List<CheckpointStore.Anchor> s_anchors = new();

    /// <summary>A warning of the store's open, build choice or save (main thread): logged, and seen by a test.</summary>
    private static void Say(string warning)
    {
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(warning);
#if ROADS_TESTS
        SaidForTests?.Invoke(warning);
#endif
    }

#if ROADS_TESTS
    /// <summary>Each warning <see cref="Say"/> logs, as logged: a test reads which fallback was said.</summary>
    internal static Action<string>? SaidForTests;
#endif

    /// <summary>
    /// <paramref name="store"/> opened for the staged queue's session (StagedIslands.Resume for a saved queue, Take for a first
    /// load's), its writer started. One at a time. What the session may build on is what the save it was loaded from
    /// (<paramref name="loaded"/>, RoadNetworkPersistence.LoadSaveId; null: none, a first load or a world saved without one)
    /// continues from by the store's anchors: each island's build named there; every other island's files are
    /// deleted now (another save's work, an island since published, a build let go of), and an anchors file that cannot be
    /// read is said and nothing is built on. That deletion is cleanup only: a directory that cannot be listed or a file that
    /// cannot be deleted is said and left for a later load, never a reason not to open. The directory's work is done before the
    /// writer is installed and started, so nothing it throws leaves a writer behind. Main thread.
    /// </summary>
    internal static void Open(CheckpointStore store, Guid? loaded)
    {
        lock (s_gate)
            if (s_store != null) throw new InvalidOperationException("a checkpoint store is open already");
        List<CheckpointStore.Anchor> anchors = store.ReadAnchors(out List<string> refused, out bool previous);
        CheckpointStore.Anchor? from = loaded is Guid id ? anchors.Find(a => a.Save == id) : null;
        if (refused.Count > 0)
            Say($"Staged generation: the checkpoints' anchors in {store.Directory} cannot be read ({string.Join("; ", refused)}); " +
                (previous ? from != null ? "the previous anchors are read: the loaded save is named there, and its islands' work continues from them"
                          : "the previous anchors are read: the loaded save is not named there, so its islands are built from their start"
                          : "islands are built from their start"));
        IReadOnlyList<int> islands;
        try { islands = store.Islands(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Staged generation: the checkpoints in {store.Directory} could not be listed ({e.Message}); those no save continues from are deleted at a later load");
            islands = Array.Empty<int>();
        }
        foreach (int tag in islands)
        {
            if (from != null && from.Chains.ContainsKey(tag)) continue;
            try { store.Forget(tag, 0); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Say($"Staged generation: island {tag}'s checkpoints in {store.Directory}, which no save continues from, could not be deleted ({e.Message})");
            }
        }
        lock (s_gate)
        {
            if (s_store != null) throw new InvalidOperationException("a checkpoint store is open already");
            s_store = store;
            s_closing = false;
            s_stalled = null;
            s_chains.Clear();
            s_loaded.Clear();
            s_anchors.Clear();
            if (from != null)
            {
                foreach (var chain in from.Chains) { s_chains[chain.Key] = chain.Value; s_loaded[chain.Key] = chain.Value; }
                s_anchors.Add(from);
            }
            s_thread = new Thread(Work) { IsBackground = true, Name = "ProceduralRoads checkpoints" };
            s_thread.Start();
        }
    }

    /// <summary>
    /// What island <paramref name="tag"/> builds on as an attempt at it starts (StagedIslands.StartLater, on the attempt's thread): of
    /// the build the loaded save continues from (<see cref="Open"/>), or one stopped this session (<see cref="KeepForResume"/>), the
    /// newest checkpoint read whole with no road in a zone what is planned now goes round (<see cref="NetworkCutoff.Avoids(Vector2s)"/>:
    /// land explored since), the later ones deleted (CheckpointStore.GoBack); else null, said where a
    /// build was named, and the island built from its start as a new build, its files deleted. Asked once per build named: an
    /// attempt that cannot build on it (its image or routing refused, <see cref="Refused"/>) is let go of, and the next is built
    /// from its start. Null where no store is open.
    /// </summary>
    internal static CheckpointStore.Kept? BuildsOn(int tag)
    {
        CheckpointStore? store = Store;
        if (store == null) return null;
        bool named;
        Guid chain;
        lock (s_gate)
        {
            named = s_loaded.TryGetValue(tag, out chain);
            s_loaded.Remove(tag);
        }
        var refused = new List<string>();
        string Refusals() => string.Join("; ", refused);
        int passed = 0;
        string? notNewest = null;
        CheckpointStore.Kept? kept = named ? store.Read(tag, out refused, chain, NetworkCutoff.Avoids, out passed, out notNewest) : null;
        if (kept != null)
        {
            if (passed > 0)
            {
                string back = $"Staged island {tag} goes back to its checkpoint {kept.Number}: its later roads ran through land explored since";
                if (refused.Count == 0) ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(back);
                else Say($"{back}, and not every later checkpoint can be built on ({Refusals()})");
            }
            // The newest is gone or was refused (it did not read whole, or is of a build the save does not continue from) and the one
            // before it was not: said as the fallback taken, with which refusal it was.
            else if (notNewest != null)
                Say($"Staged island {tag} builds on its previous checkpoint ({kept.Number}): the newest {notNewest}" +
                    (refused.Count == 0 ? "" : $" ({Refusals()})"));
            // It takes the newest's place and the ones passed over go, so that those written from here on are filed each under its own number.
            if (notNewest != null)
                try { store.GoBack(tag, kept.Number); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Say($"Staged island {tag}'s checkpoint {kept.Number} could not be put in the newest's place ({e.Message}); its new ones replace it");
                }
            return kept;
        }
        if (named)
            Say($"Staged island {tag} is built from its start, not from its checkpoints: " + (passed > 0 ? "each has a road through land explored since" + (refused.Count > 0 ? $" or cannot be read ({Refusals()})" : "")
                : refused.Count > 0 ? $"they cannot be read ({Refusals()})" : "none is on the disk"));
        try { store.Forget(tag, 0); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Staged island {tag}'s old checkpoints could not be deleted ({e.Message}); its new ones replace them");
        }
        Guid fresh = Guid.NewGuid();
#if ROADS_TESTS
        if (NewBuildForTests != null) fresh = NewBuildForTests();
#endif
        lock (s_gate) s_chains[tag] = fresh;
        return null;
    }

#if ROADS_TESTS
    /// <summary>A test's id for each build begun (<see cref="BuildsOn"/>) in place of a fresh random one: runs whose files are
    /// compared byte for byte name the same build.</summary>
    internal static Func<Guid>? NewBuildForTests;
#endif

    /// <summary>
    /// The save being prepared (its id, <paramref name="save"/>, RoadNetworkPersistence.SaveSaveId; StagedIslands.BeforeSave)
    /// anchored, main thread: it continues from this session's build of each island it keeps waiting
    /// (<paramref name="keeps"/>), written to the store's anchors
    /// beside those of the loaded save and of the session's saves before it (a save that fails is never loaded, and the one
    /// before it is still anchored). A disk that refuses is said: after a load of that save its islands are built from their start.
    /// Nothing where no store is open.
    /// </summary>
    internal static void Saved(Guid save, Func<int, bool> keeps)
    {
        CheckpointStore? store;
        List<(int tag, Guid chain)> chains;
        lock (s_gate)
        {
            store = s_store;
            if (store == null) return;
            chains = new List<(int, Guid)>();
            foreach (var chain in s_chains) chains.Add((chain.Key, chain.Value));
        }
        var anchored = new Dictionary<int, Guid>();
        foreach (var (tag, chain) in chains)
            if (keeps(tag)) anchored[tag] = chain;
        List<CheckpointStore.Anchor> anchors;
        lock (s_gate)
        {
            // Only builds still on the disk are kept: a build let go of (Forget) or replaced by a new one (BuildsOn) had its files
            // deleted, so a load of a save naming it builds the island from its start whatever the anchors say. Each save keeps
            // the builds of its that are still this session's; a save left naming none is dropped (a load of it builds every
            // island from its start, as one the anchors do not name does). So the file holds each save of the session once, with
            // at most the builds still on the disk, not every build the session let go of.
            s_anchors.Add(new CheckpointStore.Anchor(save, anchored));
            for (int i = s_anchors.Count - 1; i >= 0; i--)
            {
                var live = new Dictionary<int, Guid>();
                foreach (var chain in s_anchors[i].Chains)
                    if (s_chains.TryGetValue(chain.Key, out Guid now) && now == chain.Value) live[chain.Key] = chain.Value;
                if (live.Count == 0) s_anchors.RemoveAt(i);
                else if (live.Count < s_anchors[i].Chains.Count) s_anchors[i] = new CheckpointStore.Anchor(s_anchors[i].Save, live);
            }
            anchors = new List<CheckpointStore.Anchor>(s_anchors);
        }
        try { store.WriteAnchors(anchors); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Staged generation: the checkpoints' anchors could not be written to {store.Directory} ({e.Message}); after a load of this save its islands are built from their start");
        }
    }

    /// <summary>The one refusal of a checkpoint an attempt was to build on (<see cref="BuildsOn"/>): its routing or its image does
    /// not read (RoadNetworkGenerator.GenerationWork.BuildIsland, which says it). The attempt ends as one stopped does
    /// (StagedIslands.Finish drains it: its files deleted, what it restored forgotten, the island left waiting), and the next
    /// attempt builds the island from its start.</summary>
    internal sealed class Refused : OperationCanceledException
    {
        internal Refused(int tag, Exception why) : base($"island {tag}'s checkpoint cannot be built on ({why.Message})", why) { }
    }

    /// <summary>The store closed as the queue's session ends (StagedIslands.Release, End), its islands joined first: the writer
    /// stopped once the checkpoint it is writing is on the disk, those it had not begun dropped. Nothing where none is open.</summary>
    internal static void Close()
    {
        Thread? thread;
        lock (s_gate)
        {
            if (s_store == null) return;
            s_closing = true;
            thread = s_thread;
            Monitor.PulseAll(s_gate);
        }
        thread?.Join();
        lock (s_gate)
        {
            s_store = null;
            s_thread = null;
            s_chains.Clear();
            s_loaded.Clear();
            s_anchors.Clear();
            s_stalled = null;
            s_retry = false;
            s_closing = false;
        }
    }

    /// <summary>A stalled writer (<see cref="Stalled"/>) tries its write again: at each save (StagedIslands.BeforeSave).</summary>
    internal static void Retry()
    {
        lock (s_gate)
        {
            if (s_stalled == null) return;
            s_retry = true;
            Monitor.PulseAll(s_gate);
        }
    }

    /// <summary>
    /// Island <paramref name="tag"/>'s attempts up to <paramref name="upTo"/> let go of while the session goes on, on the game's thread (StagedIslands.LetGoOf,
    /// before what the attempt built out of sight is forgotten): the open store refuses their checkpoints from now on and deletes
    /// the island's files (<see cref="CheckpointStore.Forget"/>; throws what the disk throws), and a writer stalled on one of them
    /// tries again at once, so it drops it and is no longer stalled on it. Waits for no write but a replace under way. The
    /// island's build is no save's from then on (<see cref="Saved"/>). Nothing where no store is open.
    /// </summary>
    internal static void Forget(int tag, long upTo)
    {
        Store?.Forget(tag, upTo);
        lock (s_gate) { s_chains.Remove(tag); s_loaded.Remove(tag); }
        Retry();
    }

    /// <summary>
    /// Island <paramref name="tag"/>'s attempt <paramref name="upTo"/> stopped to be built on (it yields to a manual road, or land one
    /// of its roads runs through was explored, StagedIslands.Finish):
    /// no further checkpoint of that attempt is put in place (<see cref="CheckpointStore.StopTaking"/>), a writer stalled on it
    /// drops it (<see cref="Retry"/>), and where a checkpoint of its build is already on the disk, that build is put back for
    /// the next attempt to build on (<see cref="BuildsOn"/>). Nothing where no store is open. Main thread.
    /// </summary>
    internal static void KeepForResume(int tag, long upTo)
    {
        CheckpointStore? store = Store;
        if (store == null) return;
        store.StopTaking(tag, upTo);
        bool hasCheckpoint = store.HasCheckpoint(tag);
        lock (s_gate)
        {
            if (hasCheckpoint && s_chains.TryGetValue(tag, out Guid chain))
                s_loaded[tag] = chain;
        }
        Retry();
    }

#if ROADS_TESTS
    /// <summary>How many checkpoints are handed over and not yet written or dropped.</summary>
    internal static int Queued { get { lock (s_gate) return s_jobs.Count; } }
#endif

    private static void Work()
    {
        var log = ProceduralRoadsPlugin.ProceduralRoadsLogger;
        while (true)
        {
            Job job;
            CheckpointStore store;
            lock (s_gate)
            {
                while (!s_closing && (s_jobs.Count == 0 || (s_stalled != null && !s_retry))) Monitor.Wait(s_gate);
                if (s_closing)
                {
                    while (s_jobs.Count > 0) s_jobs.Dequeue().Done.Set();
                    return;
                }
                s_retry = false;
                job = s_jobs.Peek();
                store = s_store!;
            }
            // An attempt let go of meanwhile (Forget): the store refuses what it handed over, before or after its bytes are written.
            try { job.Written = store.Write(job.Kept, job.Attempt, job.Again); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                bool first;
                lock (s_gate) { first = s_stalled == null; s_stalled = e.Message; }
                if (first)
                    log.LogWarning($"Staged generation: island {job.Kept.Tag}'s checkpoint could not be written to {store.Directory} ({e.Message}); " +
                        "background islands wait at their next road and no island starts until it can be (tried again at each save)");
                continue;
            }
            string? was;
            lock (s_gate) { s_jobs.Dequeue(); was = s_stalled; s_stalled = null; }
            if (was != null && job.Written) log.LogInfo($"Staged generation: checkpoints are written again to {store.Directory}");
            job.Done.Set();
        }
    }

    /// <summary>The island this thread builds with checkpoints (<see cref="Island"/>), or null.</summary>
    [ThreadStatic] private static Writing? t_island;

    private sealed class Writing : IDisposable
    {
        internal readonly int Tag;
        internal readonly long Attempt;
        internal readonly Guid Chain;
        internal readonly CancellationToken Stop;
        internal int Number;
        internal bool Holds, Off;
        internal readonly Func<IReadOnlyList<Vector2s>>? Zones;
        internal Writing(int tag, long attempt, Guid chain, CancellationToken stop, int number, Func<IReadOnlyList<Vector2s>>? zones)
        { Tag = tag; Attempt = attempt; Chain = chain; Stop = stop; Number = number; Zones = zones; }

        internal void Release()
        {
            if (!Holds) return;
            Holds = false;
            s_permit.Release();
        }

        public void Dispose()
        {
            Release();
            if (ReferenceEquals(t_island, this)) { t_island = null; RoadNetworkGenerator.RouteCheckpoint = null; }
        }
    }

    /// <summary>
    /// Island <paramref name="tag"/> built on this thread with checkpoints while a store is open (StagedIslands.Start, every
    /// background attempt, until the returned scope is disposed), its waits ended by <paramref name="stop"/> (its attempt's): each
    /// of its routing's checkpoints (RoadNetworkGenerator.RouteCheckpoint) written as its next, numbered on from
    /// <paramref name="after"/> (a resumed island's last), of the island's build this session (<see cref="BuildsOn"/>), each with the zones its roads run through so far
    /// (<paramref name="zones"/>). Null, and nothing set, where no store is open.
    /// </summary>
    internal static IDisposable? Island(int tag, long attempt, CancellationToken stop, int after = 0, Func<IReadOnlyList<Vector2s>>? zones = null)
    {
        Guid chain;
        lock (s_gate)
        {
            if (s_store == null) return null;
            s_chains.TryGetValue(tag, out chain);
        }
        var writing = new Writing(tag, attempt, chain, stop, after, zones);
        t_island = writing;
        RoadNetworkGenerator.RouteCheckpoint = Checkpoint;
        return writing;
    }

    /// <summary>A road beginning to be stored on this thread (RoadNetworkGenerator's storing, before it changes the network): on an
    /// island built with checkpoints, the commit permit taken (waited for while another island's stored road is not yet on the
    /// disk; the island's stop ends the wait), held until this island's next checkpoint is. Nothing elsewhere.</summary>
    internal static void BeforeStoring()
    {
        Writing? writing = t_island;
        if (writing == null || writing.Off || writing.Holds) return;
        s_permit.Wait(writing.Stop);
        writing.Holds = true;
    }

    private static void Checkpoint(RoadNetworkGenerator.IslandRoute route)
    {
        Writing? writing = t_island;
        if (writing == null || writing.Off) return;
        byte[] routing, image;
        try
        {
            routing = route.Encode();
            image = IslandImage.Capture(writing.Tag);
        }
        catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException)
        {
            writing.Off = true;
            writing.Release();
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError(
                $"Staged generation: island {writing.Tag}'s checkpoint could not be made; it is built on without checkpoints (after a stop it is built again from its last one): {e}");
            return;
        }
        // A round's pricing is one checkpoint, written again as it goes and once all is priced (IslandRoute.KeptPricing).
        bool again = route.KeptPricing && writing.Number > 0;
        route.KeptPricing = route.Pricing;
        if (!again) writing.Number++;
        var job = new Job(new CheckpointStore.Kept(writing.Tag, writing.Number, routing, image, writing.Chain, writing.Zones?.Invoke()), writing.Attempt, writing.Stop, again);
        lock (s_gate)
        {
            if (s_store == null) throw new OperationCanceledException("the checkpoint store was closed under a running island");
            s_jobs.Enqueue(job);
            Monitor.PulseAll(s_gate);
        }
        job.Done.Wait(writing.Stop);
        if (!job.Written) throw new OperationCanceledException("the checkpoint store was closed under a running island");
        writing.Release();
    }
}
