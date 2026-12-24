using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Islands are separate networks: an island's worker builds as if no other island had been built. The one owner of that
/// rule. Every road point, ride line, staircase, crossing and viaduct an island worker commits carries its island's number
/// (<see cref="Tag"/>); every read of the network asks <see cref="Sees(int, int)"/> of each thing it finds, so a worker
/// sees its own island's work and untagged work (laid before the islands, loaded from a save, laid by a manual road) and
/// nothing of another island's, whichever island finished first. Off an island worker (the main thread, the bake, console
/// commands, a loaded network) everything is seen but the islands hidden from the game (<see cref="Hide"/>): an island a
/// staged generation builds while the game plays, until it is shown (<see cref="Show"/>, its publish) or its work is
/// forgotten (<see cref="Discard"/>). Nothing is hidden unless a staged run hides it, so every other generation reads as it
/// always did. A read that passed over another island's work is counted (<see cref="Skipped"/>) for the generation
/// summary; one off a worker that passed over a hidden island is counted apart (<see cref="HiddenSkips"/>): it is meant.
/// </summary>
internal static class CrossIslandReads
{
    internal enum Kind { Points, Lines, Staircases, Crossings, Viaducts }
    private static readonly string[] Names = { "road points", "ride lines", "staircases", "crossings", "viaducts" };

    /// <summary>The island worker running this thread, 1-based; 0 on any other thread. Set for an island's whole run, and
    /// on the worker threads its pricing runs on (<see cref="On{T}"/>).</summary>
    [System.ThreadStatic] internal static int Current;
    private static readonly long[] s_counts = new long[5];
    private static readonly ConcurrentQueue<string> s_samples = new();
    private static long s_hiddenSkips;

    /// <summary>The islands hidden from every reader off an island worker, sorted: a fresh array for each change, never
    /// edited, so a reader holding one holds a fixed view. Empty unless a staged run hides an island.</summary>
    private static int[] s_hidden = System.Array.Empty<int>();

    /// <summary>The tag of a kept network (RoadNetworkGenerator.KeepNetworkOff): the islands an island set builds again see it
    /// as another island's work, so they are built as a generation of them alone builds them. No island worker has it.</summary>
    internal const int Kept = int.MaxValue;

    /// <summary>This thread's island: its whole worker number, or 0 off an island worker.</summary>
    internal static int Me { get { int c = Current; return c > 0 ? c : 0; } }

    /// <summary>What a commit on this thread tags its work with: 0 for none.</summary>
    internal static int Tag => Me;

    /// <summary>Whether island worker <paramref name="me"/> (<see cref="Me"/>, read once per read) sees work tagged
    /// <paramref name="tag"/>: its own island's and untagged work; off an island worker everything not hidden.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static bool Sees(int me, int tag) => me != 0 ? tag == 0 || tag == me : tag == 0 || Shown(Volatile.Read(ref s_hidden), tag);

    /// <summary><see cref="Sees(int, int)"/> for this thread.</summary>
    internal static bool Sees(int tag) => Sees(Me, tag);

    private static bool Shown(int[] hidden, int tag) => hidden.Length == 0 || System.Array.BinarySearch(hidden, tag) < 0;

    /// <summary>One read's view: what a bulk read (a walk over a whole store, a save, a peer package) sees from its start to
    /// its end, whatever is shown or hidden meanwhile.</summary>
    internal readonly struct View
    {
        private readonly int _me;
        private readonly int[]? _hidden;
        internal View(int me, int[] hidden) { _me = me; _hidden = hidden; }
        internal bool Sees(int tag) => _me != 0 ? tag == 0 || tag == _me : tag == 0 || Shown(_hidden ?? System.Array.Empty<int>(), tag);
        /// <summary>Off a worker with nothing hidden: the read may skip its filter.</summary>
        internal bool SeesAll => _me == 0 && (_hidden == null || _hidden.Length == 0);
    }

    /// <summary>This thread's view, fixed now.</summary>
    internal static View Capture() => new(Me, Volatile.Read(ref s_hidden));

    /// <summary>Whether work tagged <paramref name="tag"/> is hidden from the game now (a writer defers what the game would
    /// see of it).</summary>
    internal static bool IsHidden(int tag) => tag > 0 && tag != Kept && !Shown(Volatile.Read(ref s_hidden), tag);

    /// <summary>Whether any island is hidden now.</summary>
    internal static bool AnyHidden => Volatile.Read(ref s_hidden).Length != 0;

    /// <summary>
    /// The one rule for a store's "anything kept apart for a hidden island" flag (StagedMap's, StairStructures' hidden floors
    /// and cells and the cells its staircases stand on, DvergrViaduct's under its decks, PlacedLocations' staged landings: read before every overlay read, so a reader skips the lookup while nothing
    /// is kept) wherever it may fall: a fold at an island's show, a forgetting, the store made again. <paramref name="holds"/>,
    /// the store's own emptiness read, is not enough alone: the worker of another hidden island may add its first entry (its
    /// writes, or its image read back on its own thread, IslandImage.Restore) and raise the flag between that read and the
    /// flag's store, and a stale false over its true hides its own entries from it. So the flag stays up while any island but
    /// those <paramref name="leaving"/> (whose entries this step takes) is hidden: only a hidden island's worker writes a
    /// store's kept-apart entries, and an island is hidden on the main thread (<see cref="Hide"/>) before its worker exists, so
    /// with no other island hidden nothing can raise the flag until a later Hide. A flag up over nothing costs one lookup that
    /// finds nothing. With nothing hidden (every run but a staged one), <paramref name="holds"/> as it is.
    /// </summary>
    internal static bool KeepsStaged(bool holds, Func<int, bool>? leaving = null)
    {
#if ROADS_TESTS
        BetweenStagedReadsForTests?.Invoke();
#endif
        if (holds) return true;
        foreach (int tag in Volatile.Read(ref s_hidden))
            if (leaving == null || !leaving(tag)) return true;
        return false;
    }

#if ROADS_TESTS
    /// <summary>Run by <see cref="KeepsStaged"/> after the store's emptiness was read and before its flag is stored: a test adds
    /// another hidden island's first entry there, as its worker racing the fold would.</summary>
    internal static Action? BetweenStagedReadsForTests;
#endif

    /// <summary><paramref name="list"/> put in its canonical order (<paramref name="canonical"/>) by a show (a run's end, a staged
    /// island's publish), under its writers' lock: with an island hidden while it builds (staged generation, several at
    /// once), only what is shown is sorted, and the hidden islands' entries (by <paramref name="tag"/>) follow in the
    /// order their workers wrote them, so a publish never reorders what an island being built reads of its own; its own show
    /// sorts them in. With none hidden, the one in-place sort it always was.</summary>
    internal static void SortShown<T>(List<T> list, System.Func<T, int> tag, System.Comparison<T> canonical)
    {
        if (!AnyHidden) { list.Sort(canonical); return; }
        List<T> shown = list.FindAll(x => !IsHidden(tag(x))), hidden = list.FindAll(x => IsHidden(tag(x)));
        shown.Sort(canonical);
        list.Clear();
        list.AddRange(shown);
        list.AddRange(hidden);
    }

    /// <summary>Hides island <paramref name="tag"/> from every reader off an island worker, before its worker starts or writes
    /// anything. Main thread only (the staged run owns the transitions); never untagged work or the kept network.</summary>
    internal static void Hide(int tag)
    {
        if (tag <= 0 || tag == Kept) throw new System.ArgumentOutOfRangeException(nameof(tag), tag, "only an island's own number can be hidden");
        int[] was = Volatile.Read(ref s_hidden);
        if (!Shown(was, tag)) return;
        var now = new int[was.Length + 1];
        System.Array.Copy(was, now, was.Length);
        now[was.Length] = tag;
        System.Array.Sort(now);
        Volatile.Write(ref s_hidden, now);
    }

    /// <summary>Shows island <paramref name="tag"/>: its publish, in one main-thread step, after everything that can fail is
    /// prepared.</summary>
    internal static void Show(int tag) => Unhide(tag);

    /// <summary>Lets go of hidden island <paramref name="tag"/> once its work is forgotten by tag while it was still hidden (a
    /// cancelled or failed island): nothing of it is left to show.</summary>
    internal static void Discard(int tag) => Unhide(tag);

    /// <summary>A staged session's end, its run drained: nothing hidden any more. Not <see cref="Reset"/> (diagnostics).</summary>
    internal static void EndStaging() => Volatile.Write(ref s_hidden, System.Array.Empty<int>());

    private static void Unhide(int tag)
    {
        int[] was = Volatile.Read(ref s_hidden);
        int at = System.Array.BinarySearch(was, tag);
        if (at < 0) return;
        var now = new int[was.Length - 1];
        System.Array.Copy(was, 0, now, 0, at);
        System.Array.Copy(was, at + 1, now, at, was.Length - at - 1);
        Volatile.Write(ref s_hidden, now);
    }

    /// <summary><paramref name="work"/> run as island worker <paramref name="island"/> on this thread (an island's pricing
    /// on another worker thread), this thread's own island restored after.</summary>
    internal static T On<T>(int island, System.Func<T> work)
    {
        int was = Current;
        Current = island;
        try { return work(); }
        finally { Current = was; }
    }

    /// <summary>A read on this thread passed over work of island <paramref name="tag"/> (one count per read): off a worker,
    /// an island hidden while it builds (meant, counted apart); on one, another island's work.</summary>
    internal static void Skipped(Kind kind, int tag, Vector2 at)
    {
        if (tag == 0) return;
        if (Me == 0) { Interlocked.Increment(ref s_hiddenSkips); return; }
        Interlocked.Increment(ref s_counts[(int)kind]);
        if (s_samples.Count < 6) s_samples.Enqueue(System.FormattableString.Invariant($"{Names[(int)kind]} of island {tag} passed over by island {Current} at ({at.x:F0}, {at.y:F0})"));
    }

    internal static void Reset()
    {
        for (int i = 0; i < s_counts.Length; i++) Interlocked.Exchange(ref s_counts[i], 0);
        Interlocked.Exchange(ref s_hiddenSkips, 0);
        while (s_samples.TryDequeue(out _)) { }
    }

    internal static long Total { get { long t = 0; for (int i = 0; i < s_counts.Length; i++) t += Interlocked.Read(ref s_counts[i]); return t; } }

    /// <summary>Reads off a worker that passed over a hidden island: meant, so not in <see cref="Total"/>.</summary>
    internal static long HiddenSkips => Interlocked.Read(ref s_hiddenSkips);

    internal static string Describe()
    {
        var parts = new System.Collections.Generic.List<string>();
        for (int i = 0; i < s_counts.Length; i++) parts.Add($"{Names[i]} {Interlocked.Read(ref s_counts[i])}");
        string text = $"{Total} read(s) passed over another island's work (" + string.Join(", ", parts) + ")";
        if (HiddenSkips != 0) text += $"; {HiddenSkips} read(s) off a worker passed over an island still hidden";
        return s_samples.IsEmpty ? text : text + "; first: " + string.Join("; ", s_samples);
    }
}

/// <summary>
/// A keyed store the game reads (<see cref="Published"/>) with what each island hidden while it builds (CrossIslandReads.Hide)
/// writes kept apart, by its tag, until its show (<see cref="Fold"/>): an addition, a changed value or a removal (a tombstone)
/// of its own. The hidden island's worker reads its own writes over the published store; every other reader reads the
/// published store alone. A writer that is not hidden writes the published store, as it always did. One overlay for every
/// store whose filtered read cannot recover the published value once a hidden write replaced it.
/// </summary>
internal sealed class StagedMap<TKey, TValue> where TKey : notnull
{
    /// <summary>The store the game reads.</summary>
    internal readonly ConcurrentDictionary<TKey, TValue> Published = new();
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<TKey, (bool present, TValue value)>> m_staged = new();
    private volatile bool m_any;

    /// <summary>The hidden island this thread writes for, with its overlay; null where the thread writes the published store.</summary>
    private ConcurrentDictionary<TKey, (bool present, TValue value)>? Writing()
    {
        int tag = CrossIslandReads.Tag;
        if (!CrossIslandReads.IsHidden(tag)) return null;
        var mine = m_staged.GetOrAdd(tag, _ => new ConcurrentDictionary<TKey, (bool present, TValue value)>());
        m_any = true;
        return mine;
    }

    /// <summary>This thread's own overlay, where it is the worker of an island that wrote one.</summary>
    private ConcurrentDictionary<TKey, (bool present, TValue value)>? Reading()
    {
        int me;
        return m_any && (me = CrossIslandReads.Me) != 0 && m_staged.TryGetValue(me, out var mine) ? mine : null;
    }

    private static bool Visible(ConcurrentDictionary<TKey, (bool present, TValue value)>? mine, ConcurrentDictionary<TKey, TValue> published,
        TKey key, out TValue value)
    {
        if (mine != null && mine.TryGetValue(key, out var own)) { value = own.value; return own.present; }
        return published.TryGetValue(key, out value!);
    }

    internal bool TryGetValue(TKey key, out TValue value) => Visible(Reading(), Published, key, out value);

    internal bool ContainsKey(TKey key) => TryGetValue(key, out _);

    /// <summary>Adds <paramref name="key"/> where this thread does not see it; whether it was added.</summary>
    internal bool TryAdd(TKey key, TValue value)
    {
        var mine = Writing();
        if (mine == null) return Published.TryAdd(key, value);
        if (Visible(mine, Published, key, out _)) return false;
        mine[key] = (true, value);
        return true;
    }

    /// <summary>Removes <paramref name="key"/> where this thread sees it; whether it was removed.</summary>
    internal bool TryRemove(TKey key)
    {
        var mine = Writing();
        if (mine == null) return Published.TryRemove(key, out _);
        if (!Visible(mine, Published, key, out _)) return false;
        mine[key] = (false, default!);
        return true;
    }

    /// <summary><paramref name="key"/> set to <paramref name="value"/> as this thread writes (a dictionary indexer's set).</summary>
    internal void Set(TKey key, TValue value)
    {
        var mine = Writing();
        if (mine == null) Published[key] = value;
        else mine[key] = (true, value);
    }

    /// <summary>How many keys hidden island <paramref name="tag"/> wrote (added, changed or took away) and has not folded yet.</summary>
    internal int StagedCount(int tag) => m_staged.TryGetValue(tag, out var mine) ? mine.Count : 0;

    internal TValue AddOrUpdate(TKey key, Func<TKey, TValue> add, Func<TKey, TValue, TValue> update)
    {
        var mine = Writing();
        if (mine == null) return Published.AddOrUpdate(key, add, update);
        return mine.AddOrUpdate(key,
            k => (true, Published.TryGetValue(k, out TValue? old) ? update(k, old!) : add(k)),
            (k, own) => (true, own.present ? update(k, own.value) : add(k))).value;
    }

    internal TValue GetOrAdd(TKey key, Func<TKey, TValue> add)
    {
        var mine = Writing();
        if (mine == null) return Published.GetOrAdd(key, add);
        // A published value it reads stays published: only what this island adds is its own.
        if (mine.TryGetValue(key, out var own)) { if (own.present) return own.value; }
        else if (Published.TryGetValue(key, out TValue? old)) return old!;
        return mine.AddOrUpdate(key, k => (true, add(k)), (k, was) => was.present ? was : (true, add(k))).value;
    }

    /// <summary>Hidden island <paramref name="tag"/>'s writes into the published store: at its show, on the main thread. Whether
    /// any changed it (an addition it took back again changes nothing).</summary>
    internal bool Fold(int tag)
    {
        if (!m_staged.TryRemove(tag, out var mine)) return false;
        m_any = CrossIslandReads.KeepsStaged(!m_staged.IsEmpty, t => t == tag);
        bool changed = false;
        foreach (var entry in mine)
        {
            if (!entry.Value.present) { changed |= Published.TryRemove(entry.Key, out _); continue; }
            changed |= !Published.TryGetValue(entry.Key, out TValue? was) || !EqualityComparer<TValue>.Default.Equals(was!, entry.Value.value);
            Published[entry.Key] = entry.Value.value;
        }
        return changed;
    }

    /// <summary>The writes of the hidden islands <paramref name="byTag"/> takes go with them.</summary>
    internal void Forget(Func<int, bool> byTag)
    {
        foreach (int tag in m_staged.Keys) if (byTag(tag)) m_staged.TryRemove(tag, out _);
        m_any = CrossIslandReads.KeepsStaged(!m_staged.IsEmpty, byTag);
    }

    /// <summary>Hidden island <paramref name="tag"/>'s writes, for its checkpoint (IslandImage): each key it added, changed or
    /// took away, in <paramref name="order"/>.</summary>
    internal void WriteStaged(int tag, System.IO.BinaryWriter w, Comparison<TKey> order, Action<System.IO.BinaryWriter, TKey> key,
        Action<System.IO.BinaryWriter, TValue> value)
    {
        var entries = m_staged.TryGetValue(tag, out var mine) ? new List<KeyValuePair<TKey, (bool present, TValue value)>>(mine) : new();
        entries.Sort((a, b) => order(a.Key, b.Key));
        w.Write(entries.Count);
        foreach (var e in entries) { key(w, e.Key); w.Write(e.Value.present); if (e.Value.present) value(w, e.Value.value); }
    }

    /// <summary>Hidden island <paramref name="tag"/>'s writes read back (<see cref="WriteStaged"/>, <paramref name="each"/>
    /// bytes at least per entry) where it has none.</summary>
    internal void ReadStaged(int tag, System.IO.BinaryReader r, int each, Func<System.IO.BinaryReader, TKey> key,
        Func<System.IO.BinaryReader, TValue> value)
    {
        if (m_staged.ContainsKey(tag)) throw new InvalidOperationException($"island {tag} already has staged writes");
        int n = CheckpointCodec.Count(r, each);
        if (n == 0) return;
        var mine = new ConcurrentDictionary<TKey, (bool present, TValue value)>();
        for (int i = 0; i < n; i++)
        {
            TKey k = key(r);
            mine[k] = r.ReadBoolean() ? (true, value(r)) : (false, default!);
        }
        m_staged[tag] = mine;
        m_any = true;
    }

    /// <summary>Nothing published or staged.</summary>
    internal void Clear()
    {
        Published.Clear();
        m_staged.Clear();
        m_any = false;
    }
}
