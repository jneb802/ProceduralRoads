using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The gates of a crossing's ends (the bridge-end solver's gates, D1 and D9): the one end rule
/// (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>) asked of each end on the road a searched road
/// would be there if it arrived straight along one of the search's headings (RoadPathfinder.Directions): out of the crossing's
/// bank through the search cells' centres along that heading. Where the end is met on it, its gate is the first of those
/// centres past every point the way's landing changes (its zone); from there out the road is ordinary road on the ground.
/// The search enters a crossing only from a near gate and lands it on each far gate, the gate road between (RoadPathfinder);
/// the build finds the gate road on the searched path and meets the end by the way the gate's verdict chose
/// (<see cref="PlannedAt"/>), never choosing again. No new number: the road's reach is the site rule's, its spacing the
/// search's cells.
/// </summary>
public static partial class StructureEnds
{
    /// <summary>Read-only slice into a shared gate-road point array, avoiding one small <see cref="Vector2"/> array per gate.</summary>
    internal readonly struct GateRoadSlice : IEnumerable<Vector2>
    {
        private readonly Vector2[] m_points;
        private readonly ushort m_offset, m_count;

        internal GateRoadSlice(Vector2[] points, ushort offset, ushort count)
        {
            m_points = points;
            m_offset = offset;
            m_count = count;
        }

        internal int Length => m_count;
        internal Vector2 this[int index] => m_points[m_offset + index];

        public Enumerator GetEnumerator() => new(m_points, m_offset, m_count);
        IEnumerator<Vector2> IEnumerable<Vector2>.GetEnumerator() => GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        internal struct Enumerator : IEnumerator<Vector2>
        {
            private readonly Vector2[] m_points;
            private readonly int m_start, m_end;
            private int m_index;

            internal Enumerator(Vector2[] points, int offset, int count)
            {
                m_points = points;
                m_start = offset;
                m_end = offset + count;
                m_index = offset - 1;
            }

            public Vector2 Current => m_points[m_index];
            object System.Collections.IEnumerator.Current => Current;
            public bool MoveNext() => ++m_index < m_end;
            public void Reset() => m_index = m_start - 1;
            public void Dispose() { }
        }
    }

    /// <summary>One end met on one gate road: the search heading (an index into RoadPathfinder.Directions) the road leaves the
    /// end by, its points from the bank out to the gate (the last, a search cell's centre), their length, and the end rule's
    /// verdict on it (the cheapest way of each kind, for <see cref="Pair"/>).</summary>
    internal sealed class EndGate
    {
        private readonly Vector2[] m_points;
        private readonly ushort m_offset, m_count;
        private readonly sbyte m_heading;
        internal readonly float Length;
        private readonly GateOptions m_ways;

        internal EndGate(int heading, Vector2[] road, Options ways)
            : this(heading, road, 0, road.Length, MeasureLength(road, 0, road.Length), GateOptions.From(ways)) { }

        internal EndGate(int heading, Vector2[] points, int offset, int count, float length, in GateOptions ways)
        {
            m_heading = (sbyte)heading;
            m_points = points;
            m_offset = (ushort)offset;
            m_count = (ushort)count;
            Length = length;
            m_ways = ways;
        }

        private static float MeasureLength(Vector2[] points, int offset, int count)
        {
            float len = 0f;
            for (int i = 1; i < count; i++) len += Vector2.Distance(points[offset + i - 1], points[offset + i]);
            return len;
        }

        internal int Heading => m_heading;
        internal GateRoadSlice Road => new(m_points, m_offset, m_count);
        internal Vector2 Gate => m_points[m_offset + m_count - 1];
        internal GateOptions Ways => m_ways;
        /// <summary>The heading of an exact gate at a pinned point (<see cref="PinnedGate"/>): none of the search's.</summary>
        internal const int PinnedHeading = -1;
        /// <summary>An exact gate at a pinned point: its road runs from the bank straight to the point itself.</summary>
        internal bool Pinned => m_heading == PinnedHeading;
    }

    /// <summary>A crossing's ends' gates (<see cref="Gates"/>): none where the crossing is road (a waded or raised ford, met at
    /// its banks for nothing: <see cref="IsRoad"/>).</summary>
    internal sealed class CrossingGates
    {
        internal readonly bool IsRoad;
        internal readonly EndGate[] Near;
        private EndGate[]? m_far;
        /// <summary>Asks the far end, the first time <see cref="Far"/> is read (null once asked, or where it was given).</summary>
        private Func<(EndGate[] far, RoadSpatialGrid.CellsRead read)>? m_askFar;
        /// <summary>The stored road cells the end rule read for these gates (the roads its landings would raise), null where none:
        /// the near end's (with the far end's where both were asked together), and the far end's where it was asked later.</summary>
        private readonly RoadSpatialGrid.CellsRead? m_read;
        private RoadSpatialGrid.CellsRead? m_farRead;
        internal CrossingGates(bool isRoad, EndGate[] near, EndGate[] far, RoadSpatialGrid.CellsRead? read = null)
        {
            IsRoad = isRoad; Near = near; m_far = far; m_read = read;
        }
        /// <summary>Gates whose far end is asked only when first read (<see cref="Far"/>): by the search where a near gate is
        /// reached (RoadPathfinder.Offer), by the build where it plans the ends (<see cref="PlannedAt"/>). A far end nobody reads
        /// is never asked. Its verdict is the one asked at once would give: the end rule on the network as it stands then, its
        /// reads kept with the gates (<see cref="Unchanged"/>).</summary>
        internal CrossingGates(EndGate[] near, RoadSpatialGrid.CellsRead? read, Func<(EndGate[] far, RoadSpatialGrid.CellsRead read)> askFar)
        {
            IsRoad = false; Near = near; m_read = read; m_askFar = askFar;
        }
        /// <summary>The far end's gates, asked the first time they are read where they were not given.</summary>
        internal EndGate[] Far
        {
            get
            {
                EndGate[]? far = System.Threading.Volatile.Read(ref m_far);
                if (far != null) return far;
                lock (this)
                {
                    if (m_far != null) return m_far;
                    var (asked, read) = m_askFar!();
                    m_askFar = null;
                    if (read.Count > 0) m_farRead = read;
                    System.Threading.Volatile.Write(ref m_far, asked);
                    return asked;
                }
            }
        }
        /// <summary>Whether the search may buy it: road, or met at a gate at each end.</summary>
        internal bool Meets => IsRoad || (Near.Length > 0 && Far.Length > 0);
        /// <summary>Whether the search may enter it from a near gate: road, or met at a gate at the near end. Where the far end has
        /// none, an offer from a near gate lands no state (RoadPathfinder.Offer), as a crossing refused for it is never offered: the
        /// far end is asked only where a near gate is reached.</summary>
        internal bool NearMet => IsRoad || Near.Length > 0;
        /// <summary>Whether these gates are still the end rule's verdict on the network as it stands: every stored road cell it
        /// read (the roads its landings would raise, RoadStairRuns.RaiseOnTheGround) holds what it held (RoadSpatialGrid.CellsRead).
        /// Where not, <see cref="Gates"/> works them out again: a gate kept for speed is served only while this holds.</summary>
        internal bool Unchanged
        {
            get
            {
                if (m_read != null && !m_read.Unchanged()) return false;
                RoadSpatialGrid.CellsRead? farRead;
                lock (this) farRead = m_farRead;
                return farRead == null || farRead.Unchanged();
            }
        }
    }

    /// <summary>The way a planned end is met by (<see cref="PlannedAt"/>): its steps, from its pad or on its line, and the point
    /// it meets the road at.</summary>
    internal readonly record struct EndChoice(int Steps, bool Pad, Vector2 Meet);

    /// <summary>
    /// The gates of <paramref name="crossing"/>'s two ends at <paramref name="cap"/>: for each end and each search heading that
    /// leaves it away from the crossing (along its outward line, as <see cref="Approach"/> reads "out"), the end rule on the
    /// gate road (<see cref="GateRoad"/>); a heading the end is not met on has no gate. Terrain and the crossing, and the roads
    /// stored so far where a way's landing would raise them (RoadStairRuns.RaiseOnTheGround, as the build's landing does): kept
    /// for the generation only while those roads are stored as they were read (<see cref="CrossingGates.Unchanged"/>), so a gate
    /// worked out before a road was laid across an end's landing is worked out again, on the network the build meets it on.
    /// </summary>
    internal static CrossingGates Gates(RoadCrossing crossing, WorldGenerator world, float cap, RoadRules rules)
    {
        var (n, f) = Natural(crossing, world, rules);
        if (!n.IsSet) return new CrossingGates(true, Array.Empty<EndGate>(), Array.Empty<EndGate>());
        int most = MostSteps(crossing, world);
        // The island asking's (CrossIslandReads.Me): the stored roads its end rule reads are those its island sees.
        IslandMemos memos = IslandMemos.For(world, rules);
        var key = new GateKey(crossing.FromBank, crossing.ToBank, n.Edge, n.Up, n.Height, n.Steps, f.Edge, f.Height, f.Steps, most, cap);
        var known = memos.Gates;
        bool again = false;
        while (true)
        {
            if (known.TryGet(key, out CrossingGates? had))
            {
                if (had.Unchanged) return had;
                again = true;
            }
            var mine = new InFlightGate(world, rules);
            InFlightGate slot;
            lock (mine)
            {
                slot = memos.InFlightGates.GetOrAdd(key, mine);
                if (ReferenceEquals(slot, mine))
                {
                    try
                    {
                        if (known.TryGet(key, out had) && had.Unchanged)
                        {
                            mine.Result = had;
                            return had;
                        }
                        long started = System.Diagnostics.Stopwatch.GetTimestamp();
                        Func<Vector2, float> G = RoadNetworkGenerator.GroundBeforeRoads(world);
                        // Probed when reached: the far end is asked only when a search reaches a near gate or the build plans the
                        // ends (CrossingGates.Far); its reads kept with the gates as the near end's are.
                        EndGate[] nearOnly = RoadSpatialGrid.CellsRead.Reading(() => EndGates(crossing, n, crossing.FromBank, crossing.ToBank, G, cap, most, world, rules), out RoadSpatialGrid.CellsRead nearRead);
                        // A valley viaduct whose near end has no plain gate may still be entered by a stair gate (OfferFromStair), so keep
                        // its lazy far-end probe attached: it costs nothing unless a stair step reaches the near bank, and returns true far gates.
                        CrossingGates lazy;
                        if (nearOnly.Length == 0 && !BridgeStructures.IsViaduct(crossing, world, rules))
                        {
                            lazy = new CrossingGates(false, nearOnly, Array.Empty<EndGate>(), nearRead.Count > 0 ? nearRead : null);
                        }
                        else
                        {
                            Vector2 fromBank = crossing.FromBank, toBank = crossing.ToBank;
                            RoadCrossing farCrossing = SnapshotForGates(crossing);
                            lazy = new CrossingGates(nearOnly, nearRead.Count > 0 ? nearRead : null, () =>
                            {
                                long asked = System.Diagnostics.Stopwatch.GetTimestamp();
                                EndGate[] farOnly = RoadSpatialGrid.CellsRead.Reading(() => EndGates(farCrossing, f, toBank, fromBank, G, cap, most, world, rules, false), out RoadSpatialGrid.CellsRead farRead);
                                System.Threading.Interlocked.Add(ref SiteTicks, System.Diagnostics.Stopwatch.GetTimestamp() - asked);
                                System.Threading.Interlocked.Increment(ref FarAsked);
                                if (farOnly.Length == 0) System.Threading.Interlocked.Increment(ref SitesUnmet);
                                System.Threading.Interlocked.Add(ref GatesFar, farOnly.Length);
                                return (farOnly, farRead);
                            });
                        }
                        System.Threading.Interlocked.Add(ref SiteTicks, System.Diagnostics.Stopwatch.GetTimestamp() - started);
                        System.Threading.Interlocked.Increment(ref SitesAsked);
                        if (again) System.Threading.Interlocked.Increment(ref SitesAskedAgain);
                        if (nearOnly.Length == 0) System.Threading.Interlocked.Increment(ref SitesUnmet);
                        System.Threading.Interlocked.Add(ref GatesNear, nearOnly.Length);
                        known.Set(key, lazy);
                        mine.Result = lazy;
                        return lazy;
                    }
                    finally
                    {
                        memos.InFlightGates.TryRemove(key, out _);
                    }
                }
            }
            lock (slot)
            {
                if (slot.Result is CrossingGates shared && ReferenceEquals(slot.World, world) && Equals(slot.Rules, rules) && shared.Unchanged)
                    return shared;
            }
        }
    }

    internal sealed class InFlightGate
    {
        public readonly WorldGenerator World;
        public readonly RoadRules Rules;
        public CrossingGates? Result;
        public InFlightGate(WorldGenerator world, RoadRules rules) { World = world; Rules = rules; }
    }

    /// <summary>Value-type key for <see cref="IslandMemos.Gates"/> and <see cref="IslandMemos.InFlightGates"/> avoiding 12-tuple generic comparer overhead in Mono.</summary>
    internal readonly struct GateKey : IEquatable<GateKey>
    {
        internal readonly Vector2 FromBank, ToBank, NearEdge, NearUp, FarEdge;
        internal readonly float NearHeight, FarHeight, Cap;
        internal readonly int NearSteps, FarSteps, Most;

        internal GateKey(Vector2 fromBank, Vector2 toBank, Vector2 nearEdge, Vector2 nearUp, float nearHeight, int nearSteps,
            Vector2 farEdge, float farHeight, int farSteps, int most, float cap)
        {
            FromBank = fromBank; ToBank = toBank; NearEdge = nearEdge; NearUp = nearUp; FarEdge = farEdge;
            NearHeight = nearHeight; FarHeight = farHeight; Cap = cap;
            NearSteps = nearSteps; FarSteps = farSteps; Most = most;
        }

        public bool Equals(GateKey o) =>
            Most == o.Most && NearSteps == o.NearSteps && FarSteps == o.FarSteps
            && FromBank == o.FromBank && ToBank == o.ToBank
            && NearEdge == o.NearEdge && NearUp == o.NearUp && FarEdge == o.FarEdge
            && NearHeight.Equals(o.NearHeight) && FarHeight.Equals(o.FarHeight) && Cap.Equals(o.Cap);

        public override bool Equals(object? obj) => obj is GateKey o && Equals(o);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = FromBank.GetHashCode();
                h = h * 397 ^ ToBank.GetHashCode();
                h = h * 397 ^ NearEdge.GetHashCode();
                h = h * 397 ^ NearUp.GetHashCode();
                h = h * 397 ^ FarEdge.GetHashCode();
                h = h * 397 ^ NearHeight.GetHashCode();
                h = h * 397 ^ FarHeight.GetHashCode();
                h = h * 397 ^ Cap.GetHashCode();
                h = h * 397 ^ NearSteps;
                h = h * 397 ^ FarSteps;
                h = h * 397 ^ Most;
                return h;
            }
        }
    }

#if ROADS_TESTS
    /// <summary>The test build only: a crossing's far gates asked at once, read out of the far bank as the build reads them:
    /// the reference the lazy far gates are held to.</summary>
    internal static EndGate[] FarGatesForTests(RoadCrossing crossing, WorldGenerator world, float cap, RoadRules rules)
    {
        var (_, f) = Natural(crossing, world, rules);
        return EndGates(crossing, f, crossing.ToBank, crossing.FromBank, RoadNetworkGenerator.GroundBeforeRoads(world), cap, MostSteps(crossing, world), world, rules, false);
    }
#endif

    private static RoadCrossing SnapshotForGates(RoadCrossing c) => new()
    {
        Kind = c.Kind,
        Style = c.Style,
        EndsToWater = c.EndsToWater,
        Island = c.Island,
        FromBank = c.FromBank,
        ToBank = c.ToBank,
        FromLand = c.FromLand,
        ToLand = c.ToLand,
        Shallow = c.Shallow,
        Shared = c.Shared,
        Invalid = c.Invalid,
        ValleyJump = c.ValleyJump,
        OnTops = c.OnTops,
        Kit = c.Kit,
        RaiseAtMost = c.RaiseAtMost,
        Center = c.Center,
        Direction = c.Direction,
        Width = c.Width,
        WaterLevel = c.WaterLevel,
        RiverbedHeight = c.RiverbedHeight,
        FairwayCenter = c.FairwayCenter,
        FairwayWidth = c.FairwayWidth,
    };

    private static EndGate[] EndGates(RoadCrossing crossing, End natural, Vector2 bank, Vector2 across, Func<Vector2, float> ground, float cap, int most, WorldGenerator world, RoadRules rules,
        bool nearEnd = true)
    {
        if (!natural.IsStructure) return Array.Empty<EndGate>();
        using IDisposable site = EndSite(crossing, world);
        var pending = new List<(int heading, int offset, int count, float length, GateOptions ways)>(8);
        var packed = new List<Vector2>(48);
        var road = new List<Vector2>(16);
        Vector2 outward = -natural.Up;
        bool isViaduct = BridgeStructures.IsViaduct(crossing, world, rules);
        // A viaduct jump longer than HighBankReach isolates the gate road from across->beyond (BankTop cannot walk across the jump,
        // and DetectShallows closes at the viaduct segment), so dry gate roads need not inspect across->beyond.
        bool farClear = isViaduct && (across - bank).sqrMagnitude > RoadConstants.HighBankReach * RoadConstants.HighBankReach;
        if (isViaduct && !farClear)
        {
            Vector2 beyond = across + (across - bank).normalized * RoadConstants.HighBankReach;
            farClear = nearEnd ? SegmentStrictlyDry(across, beyond, world) : SegmentStrictlyDry(beyond, across, world);
        }
        for (int h = 0; h < RoadPathfinder.Directions.Length; h++)
        {
            Vector2Int d = RoadPathfinder.Directions[h];
            if (Vector2.Dot(new Vector2(d.x, d.y), outward) <= 0f) continue;
            FillGateRoad(natural, bank, h, cap, most, road);
            Options ways = AtSite(natural, false, new Road(road, 0, +1, road.Count - 1, false, null, RoadConstants.RoadWidth, ground), ground, cap, most, rules);
            if (ways.Best is null) continue;
            // The gate: the last road point the end rule reads for either way kept (the pair may take either; GateIndex).
            int gate = 1;
            if (ways.Flush is Met mf) gate = Mathf.Max(gate, GateIndex(road, natural, mf, cap));
            if (ways.Stepped is Met ms) gate = Mathf.Max(gate, GateIndex(road, natural, ms, cap));
            // The gate road is ordinary road out to its gate: a crossing the detector makes there (WaterOnGateRoad) bounds the
            // end's road at its bank, as the build's end rule reads the next crossing beside a structure (MeetEnds: its Bound
            // and RoadAtBound): a structure's bank with no road past it, a ford that is road (raised or waded) with the road
            // running on over it. The end rule is asked again so bounded, and the gate is that verdict's.
            int water = WaterOnGateRoadCore(crossing, nearEnd, across, road, gate, world, rules, isViaduct, farClear, out bool structure, out var pair, out int read);
            if (water == AnotherCrossingOnGateRoad)
            {
                continue;
            }
            if (water != NoWaterOnGateRoad)
            {
                ways = AtSite(natural, false, new Road(road, 0, +1, water, !structure, null, RoadConstants.RoadWidth, ground), ground, cap, most, rules);
                if (ways.Best is null) continue;
                // The structure the gate road runs into meets this end as a pair across the road between them, as the build meets
                // the two (PairMeets: MeetEnds' own facing ends): the gate is met only where that structure's facing end is met too.
                if (pair is var (pairPath, first, second) && !PairMeets(new List<Vector2>(pairPath), first, second, world, cap, rules, RoadConstants.RoadWidth))
                {
                    continue;
                }
                gate = 1;
                if (ways.Flush is Met mf2) gate = Mathf.Max(gate, GateIndex(road, natural, mf2, cap));
                if (ways.Stepped is Met ms2) gate = Mathf.Max(gate, GateIndex(road, natural, ms2, cap));
                // A structure's bank ends the end's road: the gate is the road point before it at the furthest, where the other
                // structure's own gate road starts from its bank, so the two ends' gates can be one cell (none: no road left for a gate).
                if (structure)
                {
                    if (water < 2) continue;
                    gate = Mathf.Min(gate, water - 1);
                }
                // A ford that is road: the gate is past what the detector reads of the road beyond it (WaterOnGateRoad's read).
                else if (read >= 0)
                {
                    if (read >= road.Count)
                    {
                        continue;
                    }
                    gate = Mathf.Max(gate, read);
                }
            }
            int offset = packed.Count;
            int count = gate + 1;
            float length = 0f;
            packed.Add(road[0]);
            for (int i = 1; i < count; i++)
            {
                packed.Add(road[i]);
                length += Vector2.Distance(road[i - 1], road[i]);
            }
            pending.Add((h, offset, count, length, GateOptions.From(ways)));
        }
        if (pending.Count == 0) return Array.Empty<EndGate>();
        Vector2[] points = packed.ToArray();
        var result = new EndGate[pending.Count];
        for (int i = 0; i < pending.Count; i++)
        {
            var g = pending[i];
            result[i] = new EndGate(g.heading, points, g.offset, g.count, g.length, g.ways);
        }
        return result;
    }

    /// <summary><see cref="WaterOnGateRoad"/>: no crossing on the gate road.</summary>
    internal const int NoWaterOnGateRoad = -1;

    /// <summary><see cref="WaterOnGateRoad"/>: the build's detector makes another crossing of the jump on this gate road than
    /// the one being bought (its water runs on past the bank): no gate.</summary>
    internal const int AnotherCrossingOnGateRoad = -2;

    /// <summary>
    /// What the crossing detector (RoadCrossingDetector.Detect, as the build runs it on the finished path) makes on the gate road
    /// <paramref name="road"/> of <paramref name="crossing"/> from its bank out to point <paramref name="gate"/>: nothing
    /// (<see cref="NoWaterOnGateRoad"/>), or the point on the road of the nearest crossing's bank, where the build's end rule
    /// bounds the end's road; <paramref name="structure"/>: that crossing is a structure (a natural end, as MeetEnds reads a
    /// crossing beside a structure: no road past its bank), else road (a raised or waded ford the road runs on over). The detector is asked of the road as the build
    /// has it there, in the build's direction (a near end's gate road runs in to its bank, a far end's out of it): the gate road
    /// and the crossing's own jump from the bank to the other bank <paramref name="across"/>, with road past that bank
    /// (RoadConstants.HighBankReach) for its context. The crossing being bought is detected with it, as the build detects it (a
    /// river viaduct left to its jump, the detector's own viaduct rule), so the detector's spacing and joining rules read it
    /// beside the gate road's water as the build's do; it is then set aside. Standing water is therefore only a crossing where
    /// the detector makes one of it (a run of at least RoadCrossingDetector.ShallowMinLength); a shorter puddle is raised by the
    /// dry-land floor, at the search as at the build.
    /// </summary>
    internal static int WaterOnGateRoad(RoadCrossing crossing, bool near, Vector2 across, List<Vector2> road, int gate,
        WorldGenerator world, RoadRules rules, out bool structure) =>
        WaterOnGateRoad(crossing, near, across, road, gate, world, rules, out structure, out _, out _);

    /// <summary><see cref="WaterOnGateRoad(RoadCrossing, bool, Vector2, List{Vector2}, int, WorldGenerator, RoadRules, out bool)"/>, with
    /// the pair a structure that bounds the end's road makes with the crossing (<paramref name="pair"/>: the detected road, the first
    /// structure along it, then the second, as the build meets them; null where the bound is no detected structure), and where the
    /// bound is a ford that is road, the last gate road point the detector reads of the road past such fords (<paramref name="read"/>:
    /// their bank tops' reach, RoadConstants.HighBankReach; road.Count where the road ends first; -1 for none).</summary>
    internal static int WaterOnGateRoad(RoadCrossing crossing, bool near, Vector2 across, List<Vector2> road, int gate,
        WorldGenerator world, RoadRules rules, out bool structure, out (List<Vector2> path, RoadCrossing first, RoadCrossing second)? pair, out int read)
    {
        bool isViaduct = BridgeStructures.IsViaduct(crossing, world, rules);
        bool farClear = isViaduct && road.Count > 0 && (across - road[0]).sqrMagnitude > RoadConstants.HighBankReach * RoadConstants.HighBankReach;
        if (isViaduct && !farClear && road.Count > 0)
        {
            Vector2 bank = road[0];
            Vector2 beyond = across + (across - bank).normalized * RoadConstants.HighBankReach;
            farClear = near ? SegmentStrictlyDry(across, beyond, world) : SegmentStrictlyDry(beyond, across, world);
        }
        return WaterOnGateRoadCore(crossing, near, across, road, gate, world, rules, isViaduct, farClear, out structure, out pair, out read);
    }

    /// <summary>Whether every sample <see cref="RoadCrossingDetector.Detect"/> reads along <paramref name="a"/> to
    /// <paramref name="b"/> (1 m shallow samples and 2 m river samples) stands dry at or over sea level.</summary>
    private static bool SegmentStrictlyDry(Vector2 a, Vector2 b, WorldGenerator world)
    {
        float len = Vector2.Distance(a, b);
        int n = Mathf.Max(1, Mathf.CeilToInt(len));
        for (int k = 0; k <= n; k++)
        {
            Vector2 p = Vector2.Lerp(a, b, (float)k / n);
            if (RoadWater.Wet(RoadCrossingDetector.Ground(p.x, p.y, world))) return false;
        }
        int m = Mathf.Max(1, Mathf.CeilToInt(len * 0.5f));
        if (n != 2 * m)
        {
            for (int s = 1; s < m; s++)
            {
                float t = (float)s / m;
                if (RoadWater.Wet(RoadCrossingDetector.Ground(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, world))) return false;
            }
        }
        return true;
    }

    private static int WaterOnGateRoadCore(RoadCrossing crossing, bool near, Vector2 across, List<Vector2> road, int gate,
        WorldGenerator world, RoadRules rules, bool isViaduct, bool farDry, out bool structure,
        out (List<Vector2> path, RoadCrossing first, RoadCrossing second)? pair, out int read)
    {
        structure = false;
        pair = null;
        read = -1;
        // Exact fast-path for viaducts: when every segment outside the viaduct jump (both the gate road and across->beyond)
        // has no wet sample at Detect's 1 m or 2 m spacings, Detect is guaranteed to return empty (no river, shallow, or own).
        if (isViaduct && farDry)
        {
            bool roadDry = road.Count == 1
                ? !RoadWater.Wet(RoadCrossingDetector.Ground(road[0].x, road[0].y, world))
                : true;
            if (roadDry)
            {
                for (int i = 1; i < road.Count; i++)
                {
                    if (!(near ? SegmentStrictlyDry(road[i], road[i - 1], world) : SegmentStrictlyDry(road[i - 1], road[i], world)))
                    {
                        roadDry = false;
                        break;
                    }
                }
            }
            if (roadDry)
            {
                int rimDry = ValleyOnGateRoad(road, gate, world, rules);
                if (rimDry >= 0) { structure = true; return Mathf.Max(0, rimDry); }
                return NoWaterOnGateRoad;
            }
        }
        Vector2 bank = road[0];
        Vector2 beyond = across + (across - bank).normalized * RoadConstants.HighBankReach;
        // The road runs on past the gate (the gate road's own points past it, straight on): a crossing whose water reaches back
        // over the gate is detected whole, as the build detects it on the road running on, not as a pool the road ends in (the
        // detector's wet path end, where only a wade can end). A crossing from the gate on is the search's road, set aside.
        int past = road.Count - 1 - gate;
        var path = new List<Vector2>(road.Count + 2);
        if (near) { for (int i = road.Count - 1; i >= 0; i--) path.Add(road[i]); path.Add(across); path.Add(beyond); }
        else { path.Add(beyond); path.Add(across); for (int i = 0; i < road.Count; i++) path.Add(road[i]); }
        int bankIndex = near ? gate + past : 2, jump = near ? bankIndex : bankIndex - 1;
        Func<Vector2, Vector2, bool>? viaduct = isViaduct
            ? (a, b) => (a == across && b == bank) || (a == bank && b == across) : null;
        List<RoadCrossing> found = RoadCrossingDetector.Detect(path, world, rules, bridges: true, fords: true, viaduct: viaduct);
        int bound = int.MaxValue;
        RoadCrossing? own = null, other = null;
        foreach (RoadCrossing c in found)
        {
            if (c.FromIndex <= jump && c.ToIndex >= jump + 1) { own = c; continue; }
            if (near ? c.FromIndex >= bankIndex : c.ToIndex <= bankIndex) continue;
            int at = near ? bankIndex - c.ToIndex : c.FromIndex - bankIndex;
            if (at >= gate) continue;
            if (at < bound) { bound = at; structure = Natural(c, world, rules).near.IsSet; other = c; }
        }
        // The crossing the build's detector makes of the jump on this gate road is the one being bought (the same site: its banks,
        // RoadCrossing.SameBanks, as two roads' crossings over one jump are matched); where its water runs on past the bank, the
        // build makes another crossing there, whose ends the search never judged: no gate on this road. A dry bank-top climb on the
        // gate road (own.OnTops with no water between the bought bank and the climbed bank) is the same water crossing climbed onto
        // a high bank, not water running on past the bank; and a non-structure ford (wade/raise, e.g. a Fords=false bridge tested
        // with fords: true here) has no structure ends.
        if (own != null && Natural(own, world, rules).near.IsSet && !RoadCrossing.SameBanks(own, crossing)
            && !(own.OnTops && !crossing.OnTops
                && !RoadCrossingDetector.LineOverWater(bank, near ? own.FromBank : own.ToBank, world, rules)
                && !RoadCrossingDetector.LineOverWater(across, near ? own.ToBank : own.FromBank, world, rules)))
        {
            structure = false;
            read = -1;
            return AnotherCrossingOnGateRoad;
        }
        if (structure && own != null && other != null) pair = (path, near ? other : own, near ? own : other);
        // A ford that is road is treated by what the detector reads of the road past its gate-side end (its bank tops,
        // RoadConstants.HighBankReach along the road): the gate is past that read, so the road the search takes on from the gate
        // never changes the ford the build makes there (more than the road holds: no gate).
        read = -1;
        if (!structure && bound != int.MaxValue)
        {
            int structureAt = int.MaxValue;
            foreach (RoadCrossing c in found)
            {
                if (c == own || (near ? c.FromIndex >= bankIndex : c.ToIndex <= bankIndex)) continue;
                int at = near ? bankIndex - c.ToIndex : c.FromIndex - bankIndex;
                if (Natural(c, world, rules).near.IsSet) { structureAt = Mathf.Min(structureAt, at); continue; }
                if (at >= gate) continue;
                int i = Mathf.Clamp(near ? bankIndex - c.FromIndex : c.ToIndex - bankIndex, 0, road.Count - 1);
                float walked = 0f;
                while (walked < RoadConstants.HighBankReach && i < road.Count - 1) { walked += Vector2.Distance(road[i], road[i + 1]); i++; }
                read = Mathf.Max(read, walked < RoadConstants.HighBankReach ? road.Count : i);
            }
            // The gate moved out over a structure's bank would run the gate road into it: no gate.
            if (read >= structureAt) read = road.Count;
        }
        // A dry valley the gate road runs into is a viaduct's at the build where the search jumps it, and a structure: its near
        // rim bounds the end's road like any other structure's bank.
        int rim = ValleyOnGateRoad(road, Mathf.Min(gate, bound == int.MaxValue ? gate : bound), world, rules);
        if (rim >= 0 && rim < bound) { bound = rim; structure = true; pair = null; read = -1; }
        return bound == int.MaxValue ? NoWaterOnGateRoad : Mathf.Max(0, bound);
    }

    /// <summary>The point on gate road <paramref name="road"/> (out from its bank) where it leaves the near rim of a valley the
    /// search would jump on a viaduct (the first point past the rim, the viaduct's as a crossing's bank point is), its rim at or before point <paramref name="last"/>; -1 for none. Found by the one valley jump
    /// scan the search finds a jump by (DvergrViaduct.ValleyJump, as RoadPathfinder.ViaductOverTerrain: the next point well below the
    /// rim, the far rim the first point back within a bridge's bank difference of it, within DvergrViaduct.MaxValleySpan, judged by the
    /// viaduct's own rule, DvergrViaduct.ValleyCrossing), on the gate road's points, so a gate road over a dry valley is bounded where the build bounds the end's road at that
    /// viaduct's bank.</summary>
    internal static int ValleyOnGateRoad(List<Vector2> road, int last, WorldGenerator world, RoadRules rules)
    {
        if (road.Count < 3 || last <= 0) return -1;
        Vector2 step = road[2] - road[1];
        float stepLength = step.magnitude;
        if (stepLength <= 1e-3f) return -1;
        int maxSteps = Mathf.FloorToInt(DvergrViaduct.MaxValleySpan / stepLength + 1e-3f);
        int needed = last + Math.Max(maxSteps, 1) + 1;
        float[] memo = LandScratch.Mine().EnsureValleyHeights(needed);
        for (int i = 0; i < needed; i++) memo[i] = float.NaN;
        for (int i = 0; i < last; i++)
        {
            if (DvergrViaduct.HasValleyJumpOnGateRoad(road, step, i, maxSteps, memo, world, rules)) return i + 1;
        }
        return -1;
    }

    /// <summary>The road a searched road arriving straight along search heading <paramref name="heading"/> is at an end whose
    /// crossing's bank is <paramref name="bank"/>: the bank, then the centres of the search cells along the heading from the
    /// bank's cell, out to the site rule's reach (the end's landing reach and the pad's, as the straight site read had it).</summary>
    internal static List<Vector2> GateRoad(End natural, Vector2 bank, int heading, float cap, int most = 0)
    {
        var road = new List<Vector2>();
        FillGateRoad(natural, bank, heading, cap, most, road);
        return road;
    }

    private static void FillGateRoad(End natural, Vector2 bank, int heading, float cap, int most, List<Vector2> road)
    {
        road.Clear();
        float reach = Vector2.Distance(natural.Edge, bank) + LandReach(Mathf.Max(natural.StepCount, most), cap) + 2f * PadLength;
        Vector2Int d = RoadPathfinder.Directions[heading];
        float cell = RoadPathfinder.CellSize;
        int bx = Mathf.RoundToInt(bank.x / cell), bz = Mathf.RoundToInt(bank.y / cell);
        float step = Mathf.Sqrt(d.x * d.x + d.y * d.y) * cell;
        road.Add(bank);
        for (int k = 1; ; k++)
        {
            var p = new Vector2((bx + k * d.x) * cell, (bz + k * d.y) * cell);
            if (Vector2.Distance(bank, p) > reach + step) break;
            road.Add(p);
        }
    }

    /// <summary>The index on <paramref name="road"/> of the gate of <paramref name="met"/>: the last road point the end rule reads
    /// for it (<see cref="Lands"/> reads the road on from the way's join, K, out to the first point past its landing reach from
    /// the way's meeting point; <see cref="Approach"/> stops before it). Past it the end rule reads nothing, so a road that runs
    /// along the gate road to here and goes anywhere after is judged the same.</summary>
    private static int GateIndex(List<Vector2> road, End natural, Met met, float cap)
    {
        float reach = LandReach(natural, cap);
        for (int i = Mathf.Max(1, met.K + 1); i < road.Count; i++)
            if (Vector2.Distance(road[i], met.End.Meet) > reach) return i;
        return road.Count - 1;
    }

    /// <summary>The ways a near gate and a far gate are met by, chosen as a pair (<see cref="Pair(Options, Options, int, out int)"/>),
    /// at <paramref name="rank"/> in price order (0: the pair's choice), as the build meets them.</summary>
    internal static (EndChoice near, EndChoice far) Choose(EndGate near, EndGate far) => Choose(near, far, 0, out _);

    internal static (EndChoice near, EndChoice far) Choose(EndGate near, EndGate far, int rank, out int combinations)
    {
        var (n, f) = Pair(near.Ways, far.Ways, rank, out combinations);
        return (new EndChoice(n.Steps, n.Pad, n.Meet), new EndChoice(f.Steps, f.Pad, f.Meet));
    }

    /// <summary>Whether <paramref name="crossing"/> is road, so <see cref="Gates"/> gives it no gates (<see cref="CrossingGates.IsRoad"/>):
    /// its near end unset as the bank takes it (<see cref="Natural"/>), Gates' own first question, asked alone (a few ground reads),
    /// so the search can tell a gated crossing from a road one before it pays for the gates (RoadPathfinder's deferred bridges).</summary>
    internal static bool IsRoad(RoadCrossing crossing, WorldGenerator world, RoadRules rules) => !Natural(crossing, world, rules).near.IsSet;

    internal static void ForgetGates() => IslandMemos.ForgetAllGates();

    /// <summary>The search's end gates: crossings asked, crossings with no gate at an end, gates worked out at near and far ends;
    /// the time, summed over threads (stopwatch ticks; log only).</summary>
    internal static int SitesAsked, SitesUnmet;
    /// <summary>Of <see cref="SitesAsked"/>: crossings whose kept gates were worked out again, a road stored since where a landing
    /// of theirs would raise it (log only).</summary>
    internal static int SitesAskedAgain;
    internal static long GatesNear, GatesFar, SiteTicks;
    /// <summary>Of <see cref="SitesAsked"/> with a near gate: far ends asked later, when a search reached a near gate or the build planned the
    /// ends (log only).</summary>
    internal static long FarAsked;

    /// <summary>
    /// The build's plan for <paramref name="c"/>'s ends on <paramref name="path"/>: where the path runs out of each bank along a
    /// gate road of the crossing's own gates (<see cref="Gates"/>) to its gate, the way the search bought it on (the pair
    /// <see cref="Choose"/> takes); null where it does not (a crossing the search did not buy by its gates, a path shaped since).
    /// </summary>
    internal static (EndChoice near, EndChoice far)? PlannedAt(List<Vector2> path, RoadCrossing c, WorldGenerator world, float cap, RoadRules rules) =>
        PlannedAt(path, c, world, cap, rules, 0, out _);

    internal static (EndChoice near, EndChoice far)? PlannedAt(List<Vector2> path, RoadCrossing c, WorldGenerator world, float cap, RoadRules rules, int rank, out int combinations)
    {
        combinations = 0;
        if (c.FromIndex < 0 || c.ToIndex >= path.Count) return null;
        CrossingGates gates = Gates(c, world, cap, rules);
        if (gates.IsRoad) return null;
        // The path's own start or end, the point the road is pinned to (RoadFixed), within an end's landing reach:
        // the search bought that side at its exact gate there (PinnedGates), the same question asked here with the search's inputs.
        if (RoadFixed is FixedEnds fixedEnds)
        {
            var starts = new List<Vector2>();
            var ends = new List<Vector2>();
            if (c.FromIndex == 1 && Vector2.Distance(path[0], fixedEnds.Start) <= 0.5f) starts.Add(path[0]);
            if (c.ToIndex == path.Count - 2 && Vector2.Distance(path[path.Count - 1], fixedEnds.End) <= 0.5f) ends.Add(path[path.Count - 1]);
            if (starts.Count > 0 || ends.Count > 0) gates = PinnedGates(gates, c, world, cap, rules, starts, ends, fixedEnds.Locations);
        }
        if (!gates.Meets) return null;
        EndGate? near = Along(gates.Near, path, c.FromIndex, -1), far = Along(gates.Far, path, c.ToIndex, +1);
        if (near == null || far == null) return null;
        return Choose(near, far, rank, out combinations);
    }

    /// <summary>The gate whose road the path runs along from point <paramref name="at"/> (the bank) outward by
    /// <paramref name="step"/>, to its gate, within a hand's breadth (StructureEnds.TopReach, the one the deck flight's top is
    /// read within) a point.</summary>
    private static EndGate? Along(EndGate[] gates, List<Vector2> path, int at, int step)
    {
        foreach (EndGate g in gates)
        {
            bool on = true;
            for (int k = 1; k < g.Road.Length && on; k++)
            {
                int i = at + k * step;
                on = i >= 0 && i < path.Count && Vector2.Distance(path[i], g.Road[k]) <= TopReach;
            }
            if (on) return g;
        }
        return null;
    }

    /// <summary>D11: the build's backstop (an end the road does not meet, the road searched round its crossing or refused): per
    /// planned crossing (its ends bought at the gates) and not, and the planned ones by why (the way's approach, its landing
    /// refused, past the cap across, under the floor, the pinned point, the way not offered, a deck lowered or moved, a flight's try).</summary>
    internal static int PlannedEnds, PlannedMissed, BackstopPlanned, BackstopUnplanned;
    internal static readonly ConcurrentDictionary<string, int> BackstopWhy = new();

    /// <summary>The crossings the last <see cref="MeetEndsOnce"/> on this thread met by the search's plan.</summary>
    [ThreadStatic] private static HashSet<RoadCrossing>? t_planned;
    /// <summary>Why the planned ends on this thread were not met by their plan since the road's ends were last met
    /// (<see cref="PlanMissed"/>), each try's reason in the order tried, the last the one the road was given up on; for the
    /// backstop.</summary>
    [ThreadStatic] private static string? t_planWhy;

    /// <summary>A planned end the build did not meet by its plan: counted, and why, from what the end rule's last call read, after
    /// the reasons of the tries before it (a raised deck, then at grade; moved banks; a flight's try).</summary>
    private static void PlanMissed(string which)
    {
        System.Threading.Interlocked.Increment(ref PlannedMissed);
        string why = t_waysOffered == 0 ? "way not offered"
            : t_waysUnderFloor == t_waysOffered ? "under the floor"
            : t_fixedRefused > 0 ? "earthwork to the pinned point"
            : t_landsPastCap > 0 ? "landing past the cap across"
            : t_landsRefused > 0 ? "landing refused"
            : t_approachFails is { Count: > 0 } f ? "approach " + string.Join("/", f.Keys)
            : "approach";
        string reason = $"{which}: {why}{(t_movingBanks ? " (moved banks)" : "")}";
        if (t_planWhy == null) t_planWhy = reason;
        else if (!t_planWhy.EndsWith(reason, StringComparison.Ordinal)) t_planWhy += "; then " + reason;
    }

    /// <summary>D11: the build gave <paramref name="unmet"/> up (RoadNetworkGenerator.MeetEnds): a backstop use, a defect where the
    /// search planned it, counted and classed, one [S5BACK] line under the roads log.</summary>
    internal static void Backstop(RoadCrossing unmet, RoadRules rules)
    {
        bool planned = t_planned?.Contains(unmet) ?? false;
        System.Threading.Interlocked.Increment(ref planned ? ref BackstopPlanned : ref BackstopUnplanned);
        string why = planned ? t_planWhy ?? "?" : "unplanned";
        BackstopWhy.AddOrUpdate(why, 1, (_, v) => v + 1);
        if (RoadNetworkGenerator.RoadsLog)
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(FormattableString.Invariant(
                $"[S5BACK] road {RoadLabel ?? "(unlabelled)"}: {unmet} given up at the build, {(planned ? "planned at its gates" : "not planned")}: {why}"));
    }

    /// <summary>Forgets why planned ends were missed: each road's backstop is classed by its own misses, the last the final one.</summary>
    internal static void ForgetPlanWhy() => t_planWhy = null;

    internal static void ResetGateCounters()
    {
        SitesAsked = SitesUnmet = SitesAskedAgain = 0;
        GatesNear = GatesFar = SiteTicks = FarAsked = 0;
        PlannedEnds = PlannedMissed = BackstopPlanned = BackstopUnplanned = 0;
        RoadPathfinder.GateOffersNow = RoadPathfinder.GateOffersWaiting = RoadPathfinder.GateLandings = 0;
        RoadPathfinder.StairGateOffers = RoadPathfinder.StairGateLandings = RoadPathfinder.StairGateNearBought = RoadPathfinder.StairGateFarBought = 0;
        StairGateEnds = StairGateEndsMet = StairGateEndsUp = 0;
        RoadStairRuns.RowStairsLaid = RoadStairRuns.RowStairsRefusedCount = 0;
        RoadStairRuns.RowStairsRefusedBy.Clear();
        BackstopWhy.Clear();
        ForgetGates();
    }

    /// <summary>The gates' summary lines ([ENDSITE], [S5BACK]).</summary>
    internal static IEnumerable<string> GateSummary()
    {
        yield return FormattableString.Invariant($"[ENDSITE] crossings asked at their gates {SitesAsked}, with no gate at an end {SitesUnmet}, asked again after a road was stored where their landings raise roads {SitesAskedAgain}; gates near {GatesNear}, far {GatesFar}; {SiteTicks * 1.0 / System.Diagnostics.Stopwatch.Frequency:F1} s summed over threads");
        yield return FormattableString.Invariant($"[ENDSITE] far ends asked when a near gate was reached or the ends planned: {FarAsked}");
        yield return FormattableString.Invariant($"[ENDSITE] search: crossings offered from an expanded near gate {RoadPathfinder.GateOffersNow}, waiting for one {RoadPathfinder.GateOffersWaiting}; far gate states pushed {RoadPathfinder.GateLandings}");
        yield return FormattableString.Invariant($"[STAIRGATE] search: crossings offered from a near stair gate {RoadPathfinder.StairGateOffers}, far stair gate states pushed {RoadPathfinder.StairGateLandings}; on returned paths: near {RoadPathfinder.StairGateNearBought}, far {RoadPathfinder.StairGateFarBought}; build: stair-gate ends tried {StairGateEnds}, met flush {StairGateEndsMet} (up {StairGateEndsUp}); staircases off a deck's row laid {RoadStairRuns.RowStairsLaid}, refused {RoadStairRuns.RowStairsRefusedCount}");
        foreach (var kv in RoadStairRuns.RowStairsRefusedBy.OrderByDescending(k => k.Value))
            yield return FormattableString.Invariant($"[STAIRGATE]   {kv.Value} {kv.Key}");
        yield return FormattableString.Invariant($"[S5BACK] planned ends at the build {PlannedEnds}, not met by their plan {PlannedMissed}; backstop uses: planned {BackstopPlanned}, unplanned {BackstopUnplanned}");
        foreach (var kv in BackstopWhy.OrderByDescending(k => k.Value)) yield return FormattableString.Invariant($"[S5BACK]   {kv.Value} {kv.Key}");
    }
}
