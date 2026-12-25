using System;
using System.Threading;

namespace ProceduralRoads;

internal static partial class GenerationMemory
{
    /// <summary>What one island being built may still take of the machine's memory, for <see cref="IslandAdmission"/>: the
    /// measured growth of the game's private bytes per island built at once (a server-only generation with 8 and 15
    /// islands at once: 0.70 GB each over a fixed share).</summary>
    internal const long IslandShareBytes = 700L << 20;

    /// <summary>What <see cref="IslandAdmission"/> leaves free for the system and other programs, besides the islands' shares.</summary>
    internal const long ReserveBytes = 1L << 30;

    /// <summary>The machine's memory available now (<see cref="MachineMemory"/>: Windows available physical memory, Linux
    /// MemAvailable within the process's cgroup limit, macOS free + file-backed + purgeable pages), or null where it cannot be
    /// read. Read before each island starts (<see cref="IslandAdmission"/>); tests put a fake reader here.</summary>
    internal static Func<long?> AvailableBytes = MachineMemory.Available;

    /// <summary>The room for a second background island where <see cref="OneMoreFits"/> holds it back; Low also where the
    /// memory could not be read.</summary>
    internal enum PairRoom { None, Low, Fits }

    /// <summary>The room for a second background island now, by the memory available and whether it would start or already runs
    /// (<see cref="MachineMemory.MacPair"/>); read by the staged queue on the main thread, tests put a fake reader here.</summary>
    internal static Func<long?, bool, PairRoom> PairRoomNow = MachineMemory.MacPair;

    /// <summary>A machine of this many bytes in all, for measuring a small machine on a large one (the MEMORY_LIMIT_MB
    /// validation switch, not a setting): available is then also at most this less what this process holds. 0 = the machine
    /// as it is.</summary>
    internal static long SimulatedMachineBytes;

    /// <summary>Whether one more island may start with <paramref name="building"/> islands being built: the memory available
    /// holds a share for each island building once it starts (<see cref="IslandShareBytes"/> x (building + 1)) and the
    /// reserve; unread memory (null) holds back nothing. With none building an island always starts
    /// (<see cref="IslandAdmission"/>), so a generation finishes on any machine, one island after another.</summary>
    internal static bool OneMoreFits(long? available, int building) =>
        available is not long free || free >= ReserveBytes + IslandShareBytes * (building + 1L);

    /// <summary>What one more island needs beside <paramref name="building"/> being built, against <paramref name="available"/>
    /// (<see cref="OneMoreFits"/>): the words of every "waits" line (the run's admission, the staged queue's).</summary>
    internal static string Needs(long? available, int building) =>
        $"{Gb(available)} available, {Gb(ReserveBytes + IslandShareBytes * (building + 1L))} needed with {building} being built";

    /// <summary>The islands of one generation let start by the memory they may take: before
    /// each island starts the machine's available memory is read; the island starts when one more fits
    /// (<see cref="OneMoreFits"/>), else it waits for an island being built to finish, and starts at once when none is being
    /// built. At most the workers (<see cref="RoadParallel.IslandWorkers"/>, cores - 1) build at once. Islands start in the
    /// order they are taken (first come, first started), so a later island never starts ahead of one waiting. Islands are
    /// separate networks, so how many build at once changes no road (the network is the same at any count).</summary>
    internal sealed class IslandAdmission
    {
        private readonly object m_gate = new();
        private readonly Func<long?> m_available;
        private readonly Action<string>? m_log;
        private int m_building, m_taken, m_started, m_aheadHeld, m_aheadStarted;
        private int m_reclaiming;
        private long? m_least;

        private readonly bool m_machine;

        internal IslandAdmission(Func<long?> available, Action<string>? log = null)
        {
            m_available = available;
            m_log = log;
            // Reading the machine (not a test's reader): the line says where the memory was read from.
            m_machine = available.Method == ((Func<long?>)MachineMemory.Available).Method;
        }

        /// <summary>The most islands built at once so far.</summary>
        internal int MostAtOnce { get; private set; }

        /// <summary>Islands that waited for another to finish before they started.</summary>
        internal int Waited { get; private set; }

        /// <summary>Islands being built now.</summary>
        internal int Building { get { lock (m_gate) return m_building; } }

        /// <summary>Islands let start so far.</summary>
        internal int Started { get { lock (m_gate) return m_started; } }

        /// <summary>Island <paramref name="island"/> starts once it may (see the class); throws if the generation is cancelled
        /// while it waits (the waiter is woken by <see cref="Wake"/>).</summary>
        internal void Enter(int island, CancellationToken cancellation, bool paired = false)
        {
            lock (m_gate)
            {
                int ticket = m_taken++;
                bool waits = false;
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (ticket == m_started)
                    {
                        if (m_building == 0) break;
                        long? available = m_available();
                        if (available is long read && (m_least is not long least || read < least)) m_least = read;
                        // Only the staged queue can grant a monitored second slot.
                        if ((paired && m_building == 1) || OneMoreFits(available, m_building)) break;
                        if (!waits)
                        {
                            waits = true;
                            Waited++;
                            m_log?.Invoke($"[ROADS] memory: island {island} waits for an island to finish: {Needs(available, m_building)}");
                        }
                    }
                    Monitor.Wait(m_gate);
                }
                m_started++;
                m_building++;
                if (m_building > MostAtOnce) MostAtOnce = m_building;
                Monitor.PulseAll(m_gate);
            }
        }

        /// <summary>The admission of the generation being built now (GenerationWork.Compute), asked by the islands' layouts
        /// laid ahead (RoadStairRuns.LayoutsAhead); null outside a generation.</summary>
        internal static volatile IslandAdmission? Running;

        /// <summary>Whether a layout may be laid ahead on a spare worker now: while the memory available holds the reserve and a
        /// share for each island being built, as <see cref="OneMoreFits"/> asks for the last of them, and no island waits to
        /// start. It takes no share of its own: all of an island's together take about one, and the memory available is read
        /// again before each. It does not wait: false, and the layout is left to its island, laid there the same.</summary>
        internal bool MayLayAhead()
        {
            lock (m_gate)
            {
                if (m_taken != m_started) return false;
                if (m_building > 0)
                {
                    long? available = m_available();
                    if (available is long read && (m_least is not long least || read < least)) m_least = read;
                    if (!OneMoreFits(available, m_building - 1)) { m_aheadHeld++; return false; }
                }
                m_aheadStarted++;
                return true;
            }
        }

        /// <summary>After a finished island drops its per-island stores (RoadNetworkGenerator.LetGoOfIsland) and before
        /// <see cref="Leave"/>: when an island is waiting for memory or available RAM cannot fit one more island, run one
        /// compacting Gen-2 collection (at most one thread at a time) so dead finished-island objects return real RAM to
        /// the OS (and free blocks to Mono) without changing <see cref="OneMoreFits"/>.</summary>
        internal void ReclaimIfTight()
        {
            bool tight;
            lock (m_gate)
            {
                tight = m_taken > m_started || (m_building > 1 && !OneMoreFits(m_available(), m_building - 1));
            }
            if (!tight) return;
            if (Interlocked.CompareExchange(ref m_reclaiming, 1, 0) != 0) return;
            try
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            }
            finally
            {
                Volatile.Write(ref m_reclaiming, 0);
            }
        }

        /// <summary>An island <see cref="Enter"/> let start is built (or failed): a waiting island may start.</summary>
        internal void Leave()
        {
            lock (m_gate)
            {
                m_building--;
                Monitor.PulseAll(m_gate);
            }
        }

        /// <summary>Wakes the waiting islands (the generation was cancelled: they throw).</summary>
        internal void Wake()
        {
            lock (m_gate) Monitor.PulseAll(m_gate);
        }

        /// <summary>The generation's line: how the islands were let start.</summary>
        internal string Describe(int workers) =>
            $"[ROADS] memory: islands started by available memory: at most {MostAtOnce} built at once of {workers} worker(s), " +
            $"{Waited} waited for another to finish; layouts laid ahead {m_aheadStarted} started, {m_aheadHeld} held back; least available read {Gb(m_least)}" +
            (m_machine ? $" from {MachineMemory.Source}" : "") + " " +
            $"(each island {Gb(IslandShareBytes)}, reserve {Gb(ReserveBytes)})";
    }

    private static string Gb(long? bytes) => bytes is long b ? $"{b / (double)(1L << 30):F1} GB" : "unread";
}
