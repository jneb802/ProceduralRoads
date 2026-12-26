using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A road searched again goes on from the search before it, from the first step the difference between them can reach
/// (<see cref="SearchJournal"/>). A road's searches again differ by what the refusal closed, priced up or banned, and by the
/// junctions left to join: until a search expands a cell that reads one of those, it takes the same cells at the same costs in the
/// same order as the search before it did. That part is not searched again: what the earlier search wrote is written again from
/// its journal, and the search goes on from there. The road, its cost and every step after are the ones a search from the start
/// gives. Only on one network (RoadNetworkGenerator.IslandNetworkVersion), while an island's roads are planned
/// (<see cref="RemembersSearches"/>).
/// </summary>
public partial class RoadPathfinder
{
    /// <summary>The searches kept to go on from. A road's search again mostly repeats the one just before it, or, where a join and
    /// the road built to its junction take turns, the one before that; more are held in memory for little more saved.</summary>
    private const int KeptSearches = 2;
#if ROADS_TESTS
    /// <summary>Tests: the fewest expansions gone on from, on this thread.</summary>
    [ThreadStatic] internal static int? t_leastResumed;
    private static int LeastResumed => t_leastResumed ?? LeastWorthIt;
#else
    private static int LeastResumed => LeastWorthIt;
#endif
    /// <summary>The fewest expansions worth going on from.</summary>
    private const int LeastWorthIt = 64;

    /// <summary>Counted (log only): searches gone on from an earlier one, and the expansions they did not make again.</summary>
    internal static long SearchesResumed, StepsResumed;
    /// <summary>Counted (log only): the most one pathfinder's journals held, in bytes.</summary>
    internal static long MostBytes;
    /// <summary>The counts begun again, with the search stats (SearchStats.Reset).</summary>
    internal static void ResetResumedCounts()
    {
        System.Threading.Interlocked.Exchange(ref SearchesResumed, 0);
        System.Threading.Interlocked.Exchange(ref StepsResumed, 0);
        System.Threading.Interlocked.Exchange(ref MostBytes, 0);
    }

    /// <summary>The searches of this pathfinder a later one may go on from, the latest last, all on network <see cref="m_journalNetwork"/>.</summary>
    private readonly List<SearchJournal> m_journals = new();
    private int m_journalNetwork;
    /// <summary>Journals let go of, for their room.</summary>
    private readonly Stack<SearchJournal> m_spareJournals = new();
    /// <summary>The journal of the search running now, or null where it is not kept.</summary>
    private SearchJournal? m_journal;

    private enum Wrote : byte { Step, Landing, Closed, Deferred, DeferredRun, Waits, WaitsTaken, Finish, Reached, Goal }

    /// <summary>One thing a search wrote (<see cref="Wrote"/>), with what writing it again takes.</summary>
    private struct Entry
    {
        public Wrote Kind;
        public sbyte Stair;
        public bool Flag;
        public Vector2i At, From;
        public float Cost, Priority, Stretch, X, Y;
        /// <summary>The iteration a state was closed in, or a crossing found in.</summary>
        public int Closed;
        /// <summary>A crossing and its gates, nothing made for the entry: what a search made for itself, kept past it, would be
        /// garbage only a full collection takes.</summary>
        public GatedCrossing? Crossing;
        public StructureEnds.EndGate? Near, Far;
    }

    /// <summary>One array that grows and keeps its room.</summary>
    private sealed class Rows<T> where T : struct
    {
        public T[] All = new T[256];
        public int Count;
        public void Add(in T row)
        {
            if (Count == All.Length) Array.Resize(ref All, 2 * Count);
            All[Count++] = row;
        }
        public void Take(Rows<T> from, int count)
        {
            if (All.Length < count) All = new T[Math.Max(count, 2 * All.Length)];
            Array.Copy(from.All, All, count);
            Count = count;
        }
        public void ClearRefs()
        {
            if (Count > 0) Array.Clear(All, 0, Count);
            Count = 0;
        }
    }

    /// <summary>A search's entries, each kind in rows of its own with no more than that kind takes: a search writes about ten
    /// entries an expansion. What one kind's entries are to another's is known by the iteration they were written in (<see cref="Mark"/>).</summary>
    private sealed class Written
    {
        /// <summary>A state reached: by a step going <see cref="More"/> less 2 on a staircase (-1 down, 0 road, 1 up) where that is under 4, else as the
        /// landing <see cref="More"/> less 4 says.</summary>
        public struct State { public Vector2i At, From; public float Cost, Priority; public int More; }
        public struct Land { public GatedCrossing? Crossing; public StructureEnds.EndGate? Near, Far; public float Stretch; public sbyte Stair; public bool Viaduct; }
        /// <summary>A crossing waiting at a gate's cell; without one, the cell's waiting taken.</summary>
        public struct Wait { public Vector2i At; public GatedCrossing? Crossing; public StructureEnds.EndGate? Near; }
        public struct Found { public Vector2i At, From; public float Cost, Priority, X, Y; public int Iteration; public sbyte Stair; public bool Flag; }
        /// <summary>How many of each were written before an iteration took its state; of the closed, one an iteration.</summary>
        public struct Mark { public int States, Lands, Waits, Founds, Runs, Rest; }

        public readonly Rows<State> States = new();
        public readonly Rows<Land> Lands = new();
        public readonly Rows<Vector2i> Closed = new();
        public readonly Rows<Wait> Waits = new();
        public readonly Rows<Found> Founds = new();
        public readonly Rows<int> Runs = new();
        public readonly Rows<Entry> Rest = new();
        public readonly Rows<Mark> Began = new();

        public void Add(in Entry e)
        {
            switch (e.Kind)
            {
                case Wrote.Step when e.Stretch == 0f:
                    States.Add(new State { At = e.At, From = e.From, Cost = e.Cost, Priority = e.Priority, More = e.Stair + 2 });
                    break;
                case Wrote.Step:
                case Wrote.Landing:
                    States.Add(new State { At = e.At, From = e.From, Cost = e.Cost, Priority = e.Priority, More = Lands.Count + 4 });
                    Lands.Add(new Land { Crossing = e.Crossing, Near = e.Near, Far = e.Far, Stretch = e.Stretch, Stair = e.Stair, Viaduct = e.Flag });
                    break;
                case Wrote.Closed: Closed.Add(e.At); break;
                case Wrote.Waits:
                case Wrote.WaitsTaken: Waits.Add(new Wait { At = e.At, Crossing = e.Crossing, Near = e.Near }); break;
                case Wrote.Deferred:
                    Founds.Add(new Found { At = e.At, From = e.From, Cost = e.Cost, Priority = e.Priority, X = e.X, Y = e.Y, Iteration = e.Closed, Stair = e.Stair, Flag = e.Flag });
                    break;
                case Wrote.DeferredRun: Runs.Add(e.At.y); break;
                default: Rest.Add(e); break;
            }
        }

        public void Begin() => Began.Add(new Mark
            { States = States.Count, Lands = Lands.Count, Waits = Waits.Count, Founds = Founds.Count, Runs = Runs.Count, Rest = Rest.Count });

        /// <summary>What <paramref name="from"/> wrote before <paramref name="iteration"/> took its state.</summary>
        public void Take(Written from, int iteration)
        {
            ref Mark m = ref from.Began.All[iteration - 1];
            States.Take(from.States, m.States); Lands.Take(from.Lands, m.Lands); Closed.Take(from.Closed, iteration - 1);
            Waits.Take(from.Waits, m.Waits); Founds.Take(from.Founds, m.Founds); Runs.Take(from.Runs, m.Runs); Rest.Take(from.Rest, m.Rest);
            Began.Take(from.Began, iteration - 1);
        }

        /// <summary>The estimated bytes its rows hold (64-bit), their room counted, for the search stats.</summary>
        public long Bytes => 28L * States.All.Length + 32L * Lands.All.Length + 8L * Closed.All.Length + 24L * Waits.All.Length
            + 40L * Founds.All.Length + 4L * Runs.All.Length + 72L * Rest.All.Length + 24L * Began.All.Length;

        public void Clear()
        {
            States.Count = Closed.Count = Founds.Count = Runs.Count = Began.Count = 0;
            Lands.ClearRefs();
            Waits.ClearRefs();
            Rest.ClearRefs();
        }
    }

    /// <summary>What a search was asked, as far as another may differ from it and still share its beginning.</summary>
    private sealed class JournalAsked
    {
        public SearchAsked Asked = null!;
        public bool Join;
        public float Reach;
        public IReadOnlyList<Vector2>? Hints;
        public int HintCount;
        public InsideLocationDeparture? Inside;
    }

    /// <summary>What one search wrote, in order, and what it read that a later one may read otherwise.</summary>
    private sealed class SearchJournal
    {
        public JournalAsked Asked = null!;
        public readonly Written Entries = new();
        /// <summary>How many iterations the search began.</summary>
        public int Iterations => Entries.Began.Count;
        /// <summary>The junction points the search asked its caller about (its targetAllowed), each once: the answer and the
        /// iteration it was first asked in.</summary>
        public readonly List<(int iteration, Vector2 at, bool allowed)> Targets = new();
        private readonly HashSet<Vector2> m_targetsNoted = new();
        public void NoteTarget(int iteration, Vector2 at, bool allowed)
        {
            if (m_targetsNoted.Add(at)) Targets.Add((iteration, at, allowed));
        }
        /// <summary>The far bank cells of the viaducts found, whose closing to stairs their offer reads, and the iteration.</summary>
        public readonly List<(int iteration, Vector2i cell)> FarBanks = new();
        /// <summary>The first iteration that priced a staircase's start by the rise left (RiseLeft); int.MaxValue for none.</summary>
        public int FirstRise = int.MaxValue;
        /// <summary>The farthest a crossing's bank lay from the cell it was found from, and the longest crossing, in metres.</summary>
        public float BankOff, Longest;
        /// <summary>The estimated bytes it holds, its room counted.</summary>
        public long Bytes => Entries.Bytes + 16L * m_order.Slots + 16L * Targets.Capacity + 20L * m_targetsNoted.Count + 12L * FarBanks.Capacity;
        private readonly CellMap<int> m_order = new();
        private bool m_ordered;

        /// <summary>Emptied for another search, its room kept: a search writes a few entries a step, and fresh rows for each were garbage.</summary>
        public void Clear()
        {
            Asked = null!;
            Entries.Clear();
            Targets.Clear(); m_targetsNoted.Clear(); FarBanks.Clear(); m_order.Clear();
            m_ordered = false;
            FirstRise = int.MaxValue;
            BankOff = Longest = 0f;
        }

        /// <summary>The first iteration that expanded a cell within <paramref name="cells"/> cells of <paramref name="at"/>; int.MaxValue for none.</summary>
        public int FirstNear(Vector2i at, int cells)
        {
            if (!m_ordered)
            {
                m_ordered = true;
                for (int i = 0; i < Entries.Closed.Count; i++) m_order.TryAdd(CellOf(Entries.Closed.All[i]), i + 1);
            }
            int first = int.MaxValue;
            for (int dx = -cells; dx <= cells; dx++)
                for (int dz = -cells; dz <= cells; dz++)
                    if (m_order.TryGetValue(new Vector2i(at.x + dx, at.y + dz), out int k) && k < first) first = k;
            return first;
        }
    }

    /// <summary>What a search going on from another starts with that is not in its maps.</summary>
    private struct Resumed
    {
        public int Iterations;
        public Entry? Goal;
    }

    /// <summary>Begins the journal of a search asked so, from the beginning it shares with one before it (<paramref name="resumed"/>);
    /// null where the search is not kept.</summary>
    private void ReturnSpare(SearchJournal journal)
    {
        journal.Clear();
        if (m_spareJournals.Count < KeptSearches) m_spareJournals.Push(journal);
    }

    private SearchJournal? BeginJournal(JournalAsked asked, Func<Vector2, bool>? targetAllowed, SearchState state, Action<Entry>? reached, out Resumed resumed)
    {
        resumed = default;
        int network = RoadNetworkGenerator.IslandNetworkVersion;
        if (m_journalNetwork != network)
        {
            foreach (SearchJournal old in m_journals) ReturnSpare(old);
            m_journals.Clear();
            m_journalNetwork = network;
        }
        SearchJournal? best = null;
        int shared = LeastResumed;
        for (int j = m_journals.Count - 1; j >= 0; j--)
        {
            int k = SharedUntil(m_journals[j], asked, targetAllowed, shared);
            if (k > shared) (best, shared) = (m_journals[j], k);
        }
        SearchJournal mine;
        if (m_spareJournals.Count > 0) { mine = m_spareJournals.Pop(); mine.Clear(); }
        else mine = new SearchJournal();
        mine.Asked = asked;
        if (best != null)
        {
            mine.Entries.Take(best.Entries, shared);
            foreach (var t in best.Targets) if (t.iteration < shared) mine.NoteTarget(t.iteration, t.at, t.allowed);
            foreach (var b in best.FarBanks) if (b.iteration < shared) mine.FarBanks.Add(b);
            if (best.FirstRise < shared) mine.FirstRise = best.FirstRise;
            (mine.BankOff, mine.Longest) = (best.BankOff, best.Longest);
            resumed.Iterations = shared - 1;
            resumed.Goal = WriteAgain(mine.Entries, state, reached);
            m_lastIterations = resumed.Iterations;
            System.Threading.Interlocked.Increment(ref SearchesResumed);
            System.Threading.Interlocked.Add(ref StepsResumed, resumed.Iterations);
        }
        return mine;
    }

    private void KeepJournal()
    {
        SearchJournal? done = m_journal;
        m_journal = null;
        if (done == null) return;
        if (done.Iterations <= LeastResumed) { ReturnSpare(done); return; }
        if (m_journals.Count >= KeptSearches) { ReturnSpare(m_journals[0]); m_journals.RemoveAt(0); }
        m_journals.Add(done);
        if (!SearchStats.Enabled) return;
        long bytes = 0;
        foreach (SearchJournal j in m_journals) bytes += j.Bytes;
        foreach (SearchJournal j in m_spareJournals) bytes += j.Bytes;
        long most = System.Threading.Interlocked.Read(ref MostBytes);
        while (bytes > most)
        {
            long seen = System.Threading.Interlocked.CompareExchange(ref MostBytes, bytes, most);
            if (seen == most) break;
            most = seen;
        }
    }

    /// <summary>The iteration up to which a search asked <paramref name="now"/> goes as <paramref name="had"/> did: the first whose
    /// state's expansion may read what the two were asked differently, at the most its last; 0 where they share nothing (or no more
    /// than <paramref name="atLeast"/>).</summary>
    private int SharedUntil(SearchJournal had, JournalAsked now, Func<Vector2, bool>? targetAllowed, int atLeast)
    {
        JournalAsked was = had.Asked;
        SearchAsked a = was.Asked, b = now.Asked;
        if (had.Iterations <= atLeast || was.Join != now.Join || a.IterationLimit != b.IterationLimit || !ReferenceEquals(a.World, b.World)
            || !ReferenceEquals(a.Planning, b.Planning)) return 0;
        if (!Same(a.Starts, b.Starts) || !Same(a.Ends, b.Ends) || !Same(a.ExemptStart, b.ExemptStart) || !Same(a.ExemptEnd, b.ExemptEnd)
            || !a.Locations.Same(b.Locations) || !Same(a.JoinedThrough, b.JoinedThrough)) return 0;
        for (int i = 0; i < a.Settings.Length; i++) if (a.Settings[i] != b.Settings[i]) return 0;
        if (now.Join && !(Same(was.Reach, now.Reach) && SameHints(was, now) && SameInside(was.Inside, now.Inside))) return 0;
        // Any cell open to stairs changes what every deferred crossing waits for.
        if (a.StairOpen.Length == 0 != (b.StairOpen.Length == 0)) return 0;
        int first = had.Iterations;
        if (a.StairLayerRefused != b.StairLayerRefused) first = Math.Min(first, had.FirstRise);
        // A step reads the cells it goes between, at most a knight's step from the cell expanded.
        const int Step = 2;
        foreach (Vector2i c in Differ(a.Earthwork, b.Earthwork)) first = Math.Min(first, had.FirstNear(c, Step));
        foreach (Vector2i c in Differ(a.StairOpen, b.StairOpen)) first = Math.Min(first, had.FirstNear(c, Step));
        if (first <= atLeast) return 0;
        List<Vector2i> closed = Differ(a.NoStairs, b.NoStairs);
        foreach (Vector2i c in closed) first = Math.Min(first, had.FirstNear(c, Step));
        if (closed.Count > 0)
        {
            var cells = new HashSet<Vector2i>(closed, RoadGridComparer.Instance);
            foreach (var (iteration, cell) in had.FarBanks)
            {
                if (iteration >= first) break;
                if (cells.Contains(cell)) { first = iteration; break; }
            }
        }
        // A banned crossing is read by one whose bank lies within a cell (a viaduct's within JumpMatch) of either end of the ban,
        // found from a cell its bank lies near.
        int Cells(float metres) => Mathf.CeilToInt(metres / CellSize) + 1;
        int bank = Cells(Mathf.Max(CellSize, DvergrViaduct.JumpMatch) + had.BankOff);
        foreach (var (from, to) in Differ(a.NoJumps, b.NoJumps)) first = Math.Min(first, Math.Min(had.FirstNear(WorldToGrid(from), bank), had.FirstNear(WorldToGrid(to), bank)));
        foreach (var (from, to) in Differ(a.NoViaducts, b.NoViaducts)) first = Math.Min(first, Math.Min(had.FirstNear(WorldToGrid(from), bank), had.FirstNear(WorldToGrid(to), bank)));
        // A site kept to the grid's headings is read by a crossing whose middle lies in it.
        foreach (var (at, radius) in Differ(a.GridOnly, b.GridOnly))
            first = Math.Min(first, had.FirstNear(WorldToGrid(at), Cells(radius + had.Longest * 0.5f + had.BankOff)));
        if (first <= atLeast) return 0;
        foreach (var (iteration, at, allowed) in had.Targets)
        {
            if (iteration >= first) break;
            if ((targetAllowed == null || targetAllowed(at)) != allowed) { first = iteration; break; }
        }
        return first <= atLeast ? 0 : first;
    }

    private static bool SameHints(JournalAsked a, JournalAsked b)
    {
        int n = a.HintCount;
        if (n != b.HintCount) return false;
        if (n == 0 || ReferenceEquals(a.Hints, b.Hints)) return true;
        for (int i = 0; i < n; i++) if (!Same(a.Hints![i], b.Hints![i])) return false;
        return true;
    }

    private static bool SameInside(InsideLocationDeparture? a, InsideLocationDeparture? b)
    {
        if (a.HasValue != b.HasValue) return false;
        if (a is not InsideLocationDeparture x || b is not InsideLocationDeparture y) return true;
        if (!ReferenceEquals(x.Placed, y.Placed) || !x.Walker.Equals(y.Walker) || x.Shapes.Count != y.Shapes.Count) return false;
        for (int i = 0; i < x.Shapes.Count; i++) if (!ReferenceEquals(x.Shapes[i], y.Shapes[i])) return false;
        return true;
    }

    private static readonly List<Vector2i> s_noCells = new();
    /// <summary>The cells in one of the two and not the other.</summary>
    private static List<Vector2i> Differ(Vector2i[] a, Vector2i[] b)
    {
        if (a.Length == 0 && b.Length == 0) return s_noCells;
        var one = new HashSet<Vector2i>(a, RoadGridComparer.Instance);
        one.SymmetricExceptWith(b);
        return new List<Vector2i>(one);
    }

    /// <summary>The bans (or sites) in one of the two and not the other: a ban's place in its list is not read.</summary>
    private static List<T> Differ<T>(T[] a, T[] b) where T : struct
    {
        var one = new HashSet<T>(a);
        one.SymmetricExceptWith(b);
        return new List<T>(one);
    }

    /// <summary>Writes <paramref name="entries"/> into the search's maps, waiting lists and open set as they left them; the last
    /// arrival kept as its end, or null. <paramref name="reached"/> takes the ends reached. A state written more than once is
    /// written as it was last (each writing sets all there is of it); a plain state is open again at that cost alone, the lowest,
    /// since the open set drops its dearer entries once it is taken.</summary>
    private Entry? WriteAgain(Written entries, SearchState state, Action<Entry>? reached)
    {
        Entry? goal = null;
        for (int i = 0; i < entries.Closed.Count; i++)
        {
            state.Closed.Add(entries.Closed.All[i]);
            ClosedInOrder(entries.Closed.All[i], state.Closed, i + 1);
        }
        for (int i = 0; i < entries.Waits.Count; i++)
        {
            ref Written.Wait w = ref entries.Waits.All[i];
            if (w.Crossing == null)
            {
                if (m_gateOffers.TryGetValue(w.At, out var taken)) { m_gateOffers.Remove(w.At); ReturnGateOfferList(taken); }
                continue;
            }
            if (!m_gateOffers.TryGetValue(w.At, out var waiting)) m_gateOffers[w.At] = waiting = RentGateOfferList();
            waiting.Add((w.Crossing, w.Near!));
        }
        // A crossing worked out already is not asked for again: its place is left empty.
        var run = new HashSet<int>();
        for (int i = 0; i < entries.Runs.Count; i++) run.Add(entries.Runs.All[i]);
        for (int i = 0; i < entries.Founds.Count; i++)
        {
            bool waits = !run.Contains(i);
            m_deferred.Add(waits ? DeferredFromFound(entries.Founds.All[i]) : default);
            if (waits) state.Open.Push((entries.Founds.All[i].Priority, new Vector2i(DeferMark, i)));
        }
        for (int i = 0; i < entries.Rest.Count; i++)
        {
            Entry e = entries.Rest.All[i];
            if (e.Kind == Wrote.Finish) state.Open.Push((e.Priority, e.At));
            else if (e.Kind == Wrote.Reached) reached?.Invoke(e);
            else if (e.Kind == Wrote.Goal) goal = e;
        }
        // The states, last writing first. A start's own cost, written as the search was set up, gives way to one written after it.
        for (int i = entries.States.Count - 1; i >= 0; i--)
        {
            ref Written.State s = ref entries.States.All[i];
            bool last = state.CameFrom.TryAdd(s.At, s.From);
            // On the discounted stretch a dearer writing may have the lower bound: every one of them is open.
            if ((last || OnApproach(s.At)) && !state.Closed.Contains(s.At)) state.Open.Push((s.Priority, s.At));
            if (!last) continue;
            state.GCosts[s.At] = s.Cost;
            if (s.More < 4)
            {
                if (s.More != 2) state.ByStair[s.At] = s.More - 2;
                if (OnApproach(s.At)) state.StretchLeft[s.At] = 0f;
                continue;
            }
            ref Written.Land land = ref entries.Lands.All[s.More - 4];
            if (land.Crossing != null)
            {
                if (land.Viaduct) state.ByViaduct.Add(s.At);
                m_gateJumps[s.At] = new GateJump(land.Crossing, land.Near, land.Far);
                if (land.Stair != 0) m_stairGates.Add(s.At);
            }
            else if (land.Stair != 0) state.ByStair[s.At] = land.Stair;
            if (OnApproach(s.At)) state.StretchLeft[s.At] = land.Stretch;
        }
        return goal;
    }

    /// <summary>A deferred crossing (<see cref="Defer"/>) into the journal: what it was found from, and its price.</summary>
    private void NoteDeferred(in DeferredEntry x)
    {
        var e = new Entry { Kind = Wrote.Deferred, Priority = x.Floor, Cost = x.Price, Closed = x.FoundAt };
        if (!x.Viaduct)
        {
            (e.At, e.From) = (x.FromCell, new Vector2i(x.DirX, x.DirY));
            if (x.HasLeaving) (e.Flag, e.X, e.Y) = (true, x.Leaving.x, x.Leaving.y);
        }
        else
        {
            (e.At, e.From, e.Stair, e.Flag, e.X) = (x.FromCell, x.StairAt, (sbyte)(x.Heading + 1), x.FarStair, (x.ByStairHere ? 1 : 0) + (x.AtStart ? 2 : 0));
        }
        m_journal!.Entries.Add(e);
    }

    /// <summary>The deferred crossing <see cref="NoteDeferred"/> noted, restored as a value type without heap allocation.</summary>
    private static DeferredEntry DeferredFromFound(in Written.Found e)
    {
        DeferredEntry entry;
        if (e.Stair > 0)
        {
            int d = e.Stair - 1, how = (int)e.X;
            entry = DeferredEntry.ForViaduct(e.At, d, e.Cost, e.Flag, e.From, (how & 1) != 0, (how & 2) != 0);
        }
        else
        {
            Vector2? leaving = e.Flag ? new Vector2(e.X, e.Y) : null;
            entry = DeferredEntry.ForBridge(e.At, leaving, new Vector2Int(e.From.x, e.From.y), e.Cost);
        }
        entry.Floor = e.Priority;
        entry.FoundAt = e.Iteration;
        return entry;
    }

    private void NoteStep(Vector2i at, Vector2i from, float cost, float priority, int stair, float stretch) =>
        m_journal!.Entries.Add(new Entry { Kind = Wrote.Step, At = at, From = from, Cost = cost, Priority = priority, Stair = (sbyte)stair, Stretch = stretch });

    private void NoteBank(Vector2i from, Vector2 near, Vector2 far)
    {
        SearchJournal j = m_journal!;
        float off = Vector2.Distance(CellCentre(from), near), length = Vector2.Distance(near, far);
        if (off > j.BankOff) j.BankOff = off;
        if (length > j.Longest) j.Longest = length;
    }
}
