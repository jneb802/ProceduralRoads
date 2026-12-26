#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The search's side of the bridge-end solver's gates: a valley viaduct or a river
/// bridge whose ends the end owner meets at their gates (StructureEnds.Gates) is entered only from a near gate and lands a
/// state on each far gate, the gate roads between bought with it, so the road the build meets each end on is the road the
/// end rule judged there (StructureEnds.PlannedAt). A crossing found while its near gate is not yet expanded is offered from
/// it when it is (a cell's cost is final once expanded). Nothing new is priced: a gate road's metres at the plain distance
/// price (BaseCost, as a jump's own length), the turn onto it at the gate priced by TurnWeight and judged by the bend owner
/// (RoadSwitchbacks.EndsRounded), the crossing as before; a gate road clear of the locations and zones by the rule every jump asks (NetworkGround.BlocksRoute).
/// </summary>
public partial class RoadPathfinder
{
    /// <summary>A crossing the search found, with its gates: its banks, the jump's price as found, and whether it is a viaduct.</summary>
    private class GatedCrossing
    {
        public readonly Vector2 FromBank, ToBank;
        public readonly StructureEnds.CrossingGates Gates;
        public readonly float Price;
        public readonly bool Viaduct;
        /// <summary>A valley viaduct's stair gates: an end with no plain gate on any heading is met by the road's own staircase
        /// off its bank cell. <see cref="NearStair"/>: offered from the near bank cell reached by a stair step;
        /// <see cref="FarStair"/>: lands on the far bank cell where the far end has no plain gate, from which only stair steps
        /// are taken.</summary>
        public readonly bool NearStair;
        public readonly bool FarStair;
        /// <summary>The cell the jump leaves from and the cell it lands on (a stair gate's bank cells).</summary>
        public readonly Vector2i FromCell, ToCell;
        public readonly int Heading;
        public GatedCrossing(Vector2 fromBank, Vector2 toBank, StructureEnds.CrossingGates gates, float price, bool viaduct,
            bool nearStair = false, bool farStair = false, Vector2i fromCell = default, Vector2i toCell = default, int heading = -1)
        {
            FromBank = fromBank; ToBank = toBank; Gates = gates; Price = price; Viaduct = viaduct;
            NearStair = nearStair; FarStair = farStair; FromCell = fromCell; ToCell = toCell; Heading = heading;
        }
        /// <summary>The least a state it lands can cost, where it was deferred (<see cref="Defer"/>).</summary>
        public float? Floor;
        /// <summary>The iteration it was found in, where it was deferred (-1: offered as found); the states closed by then are
        /// those it would have been offered from at once (<see cref="PlainFirst"/>).</summary>
        public int FoundAt = -1;
    }

    /// <summary>A deferred bridge or uncached viaduct awaiting its admissible floor in the open set (<see cref="Defer"/>):
    /// kept as a pointerless value type so crossings never popped allocate no <see cref="GatedCrossing"/>.</summary>
    private struct DeferredEntry
    {
        public Vector2i FromCell, StairAt;
        public Vector2 Leaving;
        public float Price, Floor;
        public int FoundAt;
        public sbyte Heading, DirX, DirY;
        public byte Flags;

        private const byte FlagViaduct = 1;
        private const byte FlagFarStair = 2;
        private const byte FlagByStairHere = 4;
        private const byte FlagAtStart = 8;
        private const byte FlagHasLeaving = 16;

        public bool Viaduct => (Flags & FlagViaduct) != 0;
        public bool FarStair => (Flags & FlagFarStair) != 0;
        public bool ByStairHere => (Flags & FlagByStairHere) != 0;
        public bool AtStart => (Flags & FlagAtStart) != 0;
        public bool HasLeaving => (Flags & FlagHasLeaving) != 0;

        public static DeferredEntry ForBridge(Vector2i from, Vector2? leaving, Vector2Int direction, float price) =>
            new DeferredEntry
            {
                FromCell = from,
                Leaving = leaving ?? default,
                Price = price,
                DirX = (sbyte)direction.x,
                DirY = (sbyte)direction.y,
                Flags = leaving.HasValue ? FlagHasLeaving : (byte)0
            };

        public static DeferredEntry ForViaduct(Vector2i from, int heading, float price, bool farStair,
            Vector2i stairAt, bool byStairHere, bool atStart) =>
            new DeferredEntry
            {
                FromCell = from,
                StairAt = stairAt,
                Price = price,
                Heading = (sbyte)heading,
                Flags = (byte)(FlagViaduct
                    | (farStair ? FlagFarStair : 0)
                    | (byStairHere ? FlagByStairHere : 0)
                    | (atStart ? FlagAtStart : 0))
            };
    }

    /// <summary>Pending river-bridge wrapper returned via <see cref="m_lastGated"/> by the test entry point
    /// <see cref="TryGetRiverCrossing"/>; production searches defer via <see cref="DeferredEntry"/>.</summary>
    private sealed class DeferredBridge : GatedCrossing
    {
        public readonly DeferredEntry Entry;
        public DeferredBridge(Vector2 fromBank, Vector2 toBank, in DeferredEntry entry)
            : base(fromBank, toBank, null!, entry.Price, viaduct: false) => Entry = entry;
    }

    /// <summary>Inputs for computing an admissible lower bound on any state a deferred crossing can land (<see cref="Defer"/>).</summary>
    private readonly struct DeferBounds
    {
        public readonly IReadOnlyList<(Vector2 at, float cost)> Starts;
        public readonly float CheapestStart, LeastCost, MinPathRate;
        public readonly Func<Vector2i, float> Bound;
        public DeferBounds(IReadOnlyList<(Vector2 at, float cost)> starts, float cheapestStart, float leastCost,
            Func<Vector2i, float> bound, float minPathRate)
        {
            Starts = starts; CheapestStart = cheapestStart; LeastCost = leastCost; Bound = bound; MinPathRate = minPathRate;
        }
    }

    /// <summary>Admissible lower bound on <c>g + bound(landed)</c> for any state a deferred crossing can land: by the triangle
    /// inequality on both gate roads, any path from a start to a near gate plus its gate road travels at least the distance from
    /// that start to <paramref name="fromBank"/>, and any far gate road plus the heuristic from its far gate is at least the heuristic from
    /// <paramref name="toBank"/> (minus cell rounding and any viaduct approach discount).</summary>
    private float DeferFloor(bool viaduct, Vector2 fromBank, Vector2 toBank, float price, in DeferBounds bounds)
    {
        float nearG = bounds.CheapestStart;
        if (bounds.MinPathRate > 0f && BaseCost > 0f)
        {
            float gateRate = viaduct ? BaseCost : BaseCost * Mathf.Min(1f, ViaductApproachFactor);
            float rate = Mathf.Min(bounds.MinPathRate, gateRate);
            float bestNear = float.PositiveInfinity;
            var starts = bounds.Starts;
            for (int s = 0; s < starts.Count; s++)
            {
                float d = Mathf.Max(0f, Vector2.Distance(starts[s].at, fromBank) - 2f * CellSize);
                bestNear = Mathf.Min(bestNear, starts[s].cost + rate * d);
            }
            if (bestNear > nearG) nearG = bestNear;
        }
        float nearPlusJump;
        if (viaduct && ViaductApproachReach > 0f && ViaductApproachFactor < 1f)
        {
            float u = Mathf.Max(0f, nearG - bounds.CheapestStart);
            nearPlusJump = bounds.CheapestStart + price + ViaductApproachFactor * u;
        }
        else
        {
            nearPlusJump = nearG + price;
        }
        float farBound = bounds.LeastCost;
        if (BaseCost >= 1f)
        {
            float toBound = bounds.Bound(WorldToGrid(toBank));
            float margin = 2f * CellSize + (viaduct && ViaductApproachReach > 0f && ViaductApproachFactor < 1f ? (1f - ViaductApproachFactor) * BaseCost * ViaductApproachReach : 0f);
            farBound = Mathf.Max(bounds.LeastCost, toBound - margin);
        }
        return Mathf.Max(bounds.CheapestStart + bounds.LeastCost, nearPlusJump + farBound - 0.01f);
    }

    /// <summary>
    /// A crossing's gates are the dearest thing a search asks (the end rule on every heading out of both banks, StructureEnds.Gates),
    /// and most crossings a search finds are never bought: their price plus approach/remaining distance is past what the road costs.
    /// So a bridge or uncached valley viaduct is not offered at once (<see cref="OfferGates"/>) but put in the open set at an
    /// admissible lower bound on any state it can land (<see cref="DeferFloor"/>), and its gates are worked out, and it is offered,
    /// only when the search reaches that (<see cref="RunDeferred"/>). Every state the crossing lands is pushed before the search
    /// takes any state costing as much, and the open set takes states in one total order (OpenHeap.Compare), so the search takes
    /// the states, and returns the path, it would have with the crossing offered at once. Not counted as an iteration.
    /// </summary>
    private void Defer(DeferredEntry entry, Vector2 fromBank, Vector2 toBank, OpenHeap openSet, in DeferBounds bounds, int iteration)
    {
        entry.Floor = DeferFloor(entry.Viaduct, fromBank, toBank, entry.Price, bounds);
        entry.FoundAt = iteration;
        openSet.Push((entry.Floor, new Vector2i(DeferMark, m_deferred.Count)));
        if (m_journal != null) NoteDeferred(in entry);
        m_deferred.Add(entry);
    }

    /// <summary>What a step into a river cell (a move priced at RiverPenalty or more) becomes (<see cref="TryRiverStep"/>).</summary>
    private enum RiverStep { None, Deferred, Landed }

    /// <summary>
    /// A blocked step in direction <paramref name="i"/> from <paramref name="currentPos"/> that may be the near edge of a river: with
    /// fords or bridges on, the dry ground on its far side (TryGetRiverCrossing) taken as one move. A gated bridge is deferred until the
    /// search reaches its admissible floor (<see cref="Defer"/>, with <paramref name="deferBounds"/> in iteration <paramref name="iteration"/>); else
    /// the crossing lands on <paramref name="landing"/>, priced with the turn onto it (GateAwareTurn, the one owner: a crossing turned
    /// back sharper than the limit on the step before it is no move) in <paramref name="moveCost"/>, <paramref name="closed"/> where that
    /// cell is closed already. A closed landing is landed on again only where the search may end there: at
    /// <paramref name="closedGoal"/> (a joined junction's own cell), or, given <paramref name="joinAt"/>, at any junction it may
    /// end at (JunctionStep, <paramref name="joinAt"/>). The one owner of a river step, both searches' (each its own closed-landing exception).
    /// </summary>
    private RiverStep TryRiverStep(Vector2i currentCell, Vector2i currentPos, Vector2? leaving, int i, CellMap<Vector2i> cameFrom,
        CellMap<int> byStair, CellSet byViaduct, CellSet closedSet, OpenHeap openSet, in DeferBounds deferBounds, int iteration,
        Vector2i? closedGoal, Func<Vector2i, Vector2?>? joinAt, out Vector2i landing, out float moveCost, out bool closed)
    {
        landing = default;
        moveCost = 0f;
        closed = false;
        // The start's cell, the path's first: left from the exact start (ReconstructPath).
        if (!(Fords || Bridges) || !TryGetRiverCrossingCore(currentCell, leaving, Directions[i], out landing, out float crossingCost,
                out DeferredEntry deferred, out Vector2 fromBank, out Vector2 toBank, out bool isDeferred))
            return RiverStep.None;
        // A gated bridge: entered at its near gates, landed on its far gates (OfferGates), once the search reaches its floor (Defer).
        if (isDeferred) { Defer(deferred, fromBank, toBank, openSet, deferBounds, iteration); return RiverStep.Deferred; }
        closed = closedSet.Contains(landing);
        if (closed && !(closedGoal is Vector2i goal && landing == goal) && !(joinAt != null && JunctionStep > 0f && joinAt(landing) != null))
            return RiverStep.None;
        moveCost = crossingCost + GateAwareTurn(cameFrom, byStair, byViaduct, currentPos, i, CellCentre(landing), true);
        return float.IsPositiveInfinity(moveCost) ? RiverStep.None : RiverStep.Landed;
    }

    /// <summary>
    /// The valley viaducts found from <paramref name="currentCell"/> (TryGetViaduct, on each of RoadRules.ViaductHeadings) offered from
    /// the state <paramref name="currentPos"/>: from a stair step's landing (a crossing whose near end is its stair gate,
    /// <see cref="OfferFromStair"/>), else at its near gates (<see cref="OfferGates"/>). A viaduct whose gates are not yet kept on
    /// this pathfinder is deferred until the search reaches its admissible floor (<see cref="Defer"/>). None from a state that is a
    /// far stair gate (<paramref name="stairGate"/>). A start's own cell (<paramref name="startAt"/>) offers no stair start (the path
    /// begins at the exact start, not that cell's centre, so the jump could not be found on it again) and only a crossing's exact
    /// gates at the start (StructureEnds.PinnedGates). The one owner of the viaducts offered, both searches'.
    /// </summary>
    private void OfferViaducts(Vector2i currentCell, Vector2i currentPos, int arriving, bool stairGate, CellMap<int> startAt,
        CellMap<float> gCosts, CellMap<Vector2i> cameFrom, CellSet closedSet, CellMap<int> byStair, CellSet byViaduct,
        CellMap<float> stretchLeft, OpenHeap openSet, Func<Vector2i, float> bound, in DeferBounds deferBounds, int iteration)
    {
        if (stairGate || !(Viaducts && Bridges)) return;
        bool atStart = startAt.ContainsKey(currentCell);
        for (int d = 0; d < RoadRules.ViaductHeadings; d++)
        {
            if (!TryGetViaduct(currentCell, d, arriving != 0, out _, out _, out DeferredEntry deferred, out Vector2 fromBank, out Vector2 toBank, out bool isDeferred, currentPos, atStart))
                continue;
            if (isDeferred) { Defer(deferred, fromBank, toBank, openSet, deferBounds, iteration); continue; }
            if (m_lastGated is GatedCrossing { NearStair: true } sx) { if (!atStart) OfferFromStair(sx, currentPos, gCosts, cameFrom, closedSet, byStair, byViaduct, stretchLeft, openSet, bound); continue; }
            if (m_lastGated is GatedCrossing vx) OfferGates(vx, gCosts, cameFrom, closedSet, byStair, byViaduct, stretchLeft, openSet, bound, startAt, onlyPinned: atStart);
        }
    }

    /// <summary>The open-set mark of a deferred bridge (its index in <see cref="m_deferred"/> the y): after a finish's
    /// (FinishMark) at the same cost, before any cell's.</summary>
    private const int DeferMark = int.MinValue + 1;

    /// <summary>This search's deferred river bridges and uncached viaducts (<see cref="Defer"/>), by their open-set mark.</summary>
    private List<DeferredEntry> m_deferred = new();

    /// <summary>The cells this search closed a viaduct's discounted state of (ApproachKey): the iteration it closed in, and the
    /// iteration its plain state closed in (-1: before it; int.MaxValue: not yet). A near gate cell both of whose states are closed
    /// is offered from the one a bridge found earlier would have been offered from (<see cref="PlainFirst"/>).</summary>
    private Dictionary<Vector2i, (int approach, int plain)> m_closedOrder = new(RoadGridComparer.Instance);

    /// <summary>State <paramref name="key"/> closed in iteration <paramref name="iteration"/>: kept where its cell has a discounted
    /// state (<see cref="m_closedOrder"/>).</summary>
    private void ClosedInOrder(Vector2i key, CellSet closedSet, int iteration)
    {
        if (OnApproach(key)) m_closedOrder[CellOf(key)] = (iteration, closedSet.Contains(CellOf(key)) ? -1 : int.MaxValue);
        else if (m_closedOrder.Count > 0 && m_closedOrder.TryGetValue(key, out var order) && order.plain == int.MaxValue)
            m_closedOrder[key] = (order.approach, iteration);
    }

    /// <summary>Whether gate cell <paramref name="cell"/>, both of whose states are closed, is offered <paramref name="x"/> from its
    /// plain state, as it would have been where found: from the plain state if it was closed then, else from whichever closed first
    /// after (OfferGates at once, else OfferWaiting at the first expanded). A bridge offered as found: the plain state.</summary>
    private bool PlainFirst(Vector2i cell, GatedCrossing x) =>
        x.FoundAt < 0 || !m_closedOrder.TryGetValue(cell, out var order) || order.plain == -1 || order.plain <= x.FoundAt;

    /// <summary><see cref="OpenHeap.TrimClosed"/>, with each deferred crossing at the top of the open set worked out and offered
    /// (<paramref name="offer"/>, <paramref name="offerFromStair"/>) first: whether a state is left to take.</summary>
    private bool TrimClosedAndDeferred(OpenHeap openSet, CellSet closedSet, Action<GatedCrossing, bool> offer, Action<GatedCrossing, Vector2i> offerFromStair)
    {
        while (openSet.TrimClosed(closedSet))
        {
            if (openSet.Min.pos.x != DeferMark) return true;
            RunNextDeferred(openSet, offer, offerFromStair);
        }
        return false;
    }

    /// <summary>The deferred crossing at the top of the open set taken, worked out and offered (<see cref="RunDeferred"/>), noted
    /// in the search's journal.</summary>
    private void RunNextDeferred(OpenHeap openSet, Action<GatedCrossing, bool> offer, Action<GatedCrossing, Vector2i> offerFromStair)
    {
        int next = openSet.Pop().pos.y;
        m_journal?.Entries.Add(new Entry { Kind = Wrote.DeferredRun, At = new Vector2i(DeferMark, next) });
        RunDeferred(m_deferred[next], offer, offerFromStair);
    }

    /// <summary>A deferred crossing reached: its gates worked out (BridgeGates or LineGates, WithPins), and it offered
    /// (<paramref name="offer"/>: OfferGates, or <paramref name="offerFromStair"/> for a stair-entered viaduct) where its near end is met.</summary>
    private void RunDeferred(in DeferredEntry entry, Action<GatedCrossing, bool> offer, Action<GatedCrossing, Vector2i> offerFromStair)
    {
        RoadLifecycleManager.ThrowIfCancellationRequested();
        if (entry.Viaduct)
        {
            if (!ViaductsFrom(entry.FromCell).TryGet(entry.Heading, out ViaductRow.Jump jump)) return;
            Vector2 a = jump.From, b = jump.To;
            StructureEnds.CrossingGates gates = LineGates(a, b, jump.Viaduct);
            if (gates.NearMet || PinNear(a, b)) gates = WithPins(a, b, gates, null);
            if (gates.NearMet)
            {
                var x = new GatedCrossing(a, b, gates, entry.Price, viaduct: true,
                    nearStair: false, farStair: entry.FarStair, fromCell: entry.FromCell, toCell: jump.Landing, heading: entry.Heading)
                    { Floor = entry.Floor, FoundAt = entry.FoundAt };
                offer(x, entry.AtStart);
            }
            else if (entry.ByStairHere && !entry.AtStart)
            {
                var x = new GatedCrossing(a, b, gates, entry.Price, viaduct: true,
                    nearStair: true, farStair: entry.FarStair, fromCell: entry.FromCell, toCell: jump.Landing, heading: entry.Heading)
                    { Floor = entry.Floor, FoundAt = entry.FoundAt };
                offerFromStair(x, entry.StairAt);
            }
            return;
        }
        Vector2? leaving = entry.HasLeaving ? entry.Leaving : (Vector2?)null;
        var direction = new Vector2Int(entry.DirX, entry.DirY);
        CrossingFacts facts = CrossingFactsFor(entry.FromCell, leaving, direction);
        StructureEnds.CrossingGates bridgeGates = WithPins(facts.FromBank, facts.ToBank, BridgeGates(entry.FromCell, leaving, direction, facts), facts);
        if (bridgeGates.NearMet)
        {
            var x = new GatedCrossing(facts.FromBank, facts.ToBank, bridgeGates, entry.Price, viaduct: false)
                { Floor = entry.Floor, FoundAt = entry.FoundAt };
            offer(x, false);
        }
    }

    /// <summary><paramref name="x"/>'s gates, a pending river bridge's worked out first, as they were found (BridgeGates, WithPins).</summary>
    private StructureEnds.CrossingGates WorkedOut(GatedCrossing x)
    {
        if (x is DeferredBridge db)
        {
            Vector2? leaving = db.Entry.HasLeaving ? db.Entry.Leaving : (Vector2?)null;
            var direction = new Vector2Int(db.Entry.DirX, db.Entry.DirY);
            CrossingFacts facts = CrossingFactsFor(db.Entry.FromCell, leaving, direction);
            return WithPins(facts.FromBank, facts.ToBank, BridgeGates(db.Entry.FromCell, leaving, direction, facts), facts);
        }
        return x.Gates;
    }

    /// <summary>How a state was landed on by a gated crossing: the crossing and the near and far gates between (null: that end's
    /// stair gate, its bank cell).</summary>
    private readonly struct GateJump
    {
        public readonly GatedCrossing Crossing;
        public readonly StructureEnds.EndGate? Near, Far;
        public GateJump(GatedCrossing crossing, StructureEnds.EndGate? near, StructureEnds.EndGate? far) { Crossing = crossing; Near = near; Far = far; }
        /// <summary>Landed at its far end's exact gate at a pinned point.</summary>
        public bool FarPinned => Far is { Pinned: true };
    }

    /// <summary>This search's states landed on a far stair gate: only stair steps are taken from them.</summary>
    private HashSet<Vector2i> m_stairGates = new(RoadGridComparer.Instance);

    /// <summary>Counted (log only): crossings offered from a near stair gate, states landed on a far stair gate, and
    /// stair-gate ends on the paths the searches returned (near, far).</summary>
    internal static long StairGateOffers, StairGateLandings, StairGateNearBought, StairGateFarBought;

    /// <summary>The gated crossing the last successful TryGetViaduct or TryGetRiverCrossing found (null: none, or not gated).</summary>
    private GatedCrossing? m_lastGated;
    /// <summary>The gates of the valley viaduct on (<paramref name="fromBank"/>, <paramref name="toBank"/>), worked out the first time a
    /// search asks (TryGetViaduct, once the line's own test passed) and kept by its deck line while every road they read is stored as it was (StructureEnds.CrossingGates.Unchanged), else worked out again on the network as it stands, as
    /// the build plans it (StructureEnds.PlannedAt).</summary>
    private StructureEnds.CrossingGates LineGates(Vector2 fromBank, Vector2 toBank, RoadCrossing viaduct)
    {
        var line = (fromBank, toBank);
        if (m_lineGates.TryGetValue(line, out StructureEnds.CrossingGates? known) && known.Unchanged) return known;
        StructureEnds.CrossingGates gates = StructureEnds.Gates(viaduct, m_worldGen, Rules.EarthworkLimit, Rules);
        m_lineGates[line] = gates;
        return gates;
    }

    private Dictionary<(Vector2 a, Vector2 b), StructureEnds.CrossingGates> m_lineGates = new();

    /// <summary>This search's: the states landed by a gated crossing, the crossings waiting for a near gate to be expanded,
    /// a per-search memo of <see cref="GateRoadClear"/>, pooled waiting-list buckets, and per-search gate counter accumulators.</summary>
    private Dictionary<Vector2i, GateJump> m_gateJumps = new(RoadGridComparer.Instance);
    private Dictionary<Vector2i, List<(GatedCrossing crossing, StructureEnds.EndGate near)>> m_gateOffers = new(RoadGridComparer.Instance);
    private Stack<List<(GatedCrossing crossing, StructureEnds.EndGate near)>> m_gateOfferPool = new();
    private Dictionary<StructureEnds.EndGate, bool> m_gateRoadClear = new();
    private GateCounters m_gateCounters;

    private struct GateCounters
    {
        public long OffersNow, OffersWaiting, Landings, StairOffers, StairLandings;
        public void Fold()
        {
            if (OffersNow != 0) { System.Threading.Interlocked.Add(ref GateOffersNow, OffersNow); OffersNow = 0; }
            if (OffersWaiting != 0) { System.Threading.Interlocked.Add(ref GateOffersWaiting, OffersWaiting); OffersWaiting = 0; }
            if (Landings != 0) { System.Threading.Interlocked.Add(ref GateLandings, Landings); Landings = 0; }
            if (StairOffers != 0) { System.Threading.Interlocked.Add(ref StairGateOffers, StairOffers); StairOffers = 0; }
            if (StairLandings != 0) { System.Threading.Interlocked.Add(ref StairGateLandings, StairLandings); StairLandings = 0; }
        }
    }

    internal void FoldGateCounters() => m_gateCounters.Fold();

    /// <summary>Counted (log only): crossings offered from their near gates at once, waiting for one, and far gate states pushed.</summary>
    internal static long GateOffersNow, GateOffersWaiting, GateLandings;

    private void ClearGates()
    {
        m_gateCounters.Fold();
        m_gateJumps.Clear();
        m_deferred.Clear();
        m_closedOrder.Clear();
        m_offGateKnown = false;
        foreach (var waiting in m_gateOffers.Values)
        {
            waiting.Clear();
            if (m_gateOfferPool.Count < 256) m_gateOfferPool.Push(waiting);
        }
        m_gateOffers.Clear();
        m_gateRoadClear.Clear();
        m_stairGates.Clear();
        m_lastGated = null;
    }

    private static readonly int[] s_opposite = BuildOpposite();

    private static int[] BuildOpposite()
    {
        var opp = new int[Directions.Length];
        for (int h = 0; h < Directions.Length; h++)
        {
            Vector2Int d = Directions[h];
            opp[h] = -1;
            for (int i = 0; i < Directions.Length; i++)
                if (Directions[i].x == -d.x && Directions[i].y == -d.y) { opp[h] = i; break; }
        }
        return opp;
    }

    /// <summary>The index in <see cref="Directions"/> of the heading opposite <paramref name="h"/>'s.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int Opposite(int h) => s_opposite[h];

    /// <summary>Whether a gate road's points, bank to gate, cross no location or zone the network goes round.</summary>
    private bool GateRoadClear(StructureEnds.EndGate gate)
    {
        if (m_gateRoadClear.TryGetValue(gate, out bool clear)) return clear;
        var road = gate.Road;
        clear = true;
        for (int i = 1; i < road.Length; i++)
            if (NetworkGround.BlocksRoute(road[i - 1], road[i], LocationClearance, m_locations, m_searchStart, m_searchEnd)) { clear = false; break; }
        m_gateRoadClear[gate] = clear;
        return clear;
    }

    private List<(GatedCrossing crossing, StructureEnds.EndGate near)> RentGateOfferList() =>
        m_gateOfferPool.Count > 0 ? m_gateOfferPool.Pop() : new List<(GatedCrossing, StructureEnds.EndGate)>();

    private void ReturnGateOfferList(List<(GatedCrossing crossing, StructureEnds.EndGate near)> list)
    {
        list.Clear();
        if (m_gateOfferPool.Count < 256) m_gateOfferPool.Push(list);
    }

    /// <summary>
    /// <paramref name="x"/>, just found, offered from each of its near gates: at once from a gate already expanded (its cost final),
    /// else when it is (<see cref="OfferWaiting"/>). Not from a start's own cell (the path leaves it from the exact start, not
    /// its centre, so the gate road would not be the road), but for an exact gate at the start itself.
    /// </summary>
    private void OfferGates(GatedCrossing x, CellMap<float> gCosts, CellMap<Vector2i> cameFrom, CellSet closedSet, CellMap<int> byStair,
        CellSet byViaduct, CellMap<float> stretchLeft, OpenHeap openSet, Func<Vector2i, float> bound, CellMap<int> startAt, bool onlyPinned = false)
    {
        foreach (StructureEnds.EndGate near in x.Gates.Near)
        {
            Vector2i cell = WorldToGrid(near.Gate);
            // An exact gate at a start (StructureEnds.PinnedGate): offered from that start's own state, the road
            // leaving the exact point it is (the path's first); never from a state reached there from elsewhere.
            if (near.Pinned)
            {
                if (!startAt.ContainsKey(cell)) continue;
                if (closedSet.Contains(cell))
                {
                    if (cameFrom.ContainsKey(cell)) continue;
                    m_gateCounters.OffersNow++;
                    Offer(x, near, cell, gCosts, cameFrom, closedSet, byStair, byViaduct, stretchLeft, openSet, bound);
                }
                else
                {
                    m_gateCounters.OffersWaiting++;
                    if (!m_gateOffers.TryGetValue(cell, out var waitingAt)) m_gateOffers[cell] = waitingAt = RentGateOfferList();
                    waitingAt.Add((x, near));
                    m_journal?.Entries.Add(new Entry { Kind = Wrote.Waits, At = cell, Crossing = x, Near = near });
                }
                continue;
            }
            // Found at a start's own cell (a viaduct): only its exact gates there.
            if (onlyPinned) continue;
            if (startAt.ContainsKey(cell)) continue;
            Vector2i? at = closedSet.Contains(cell)
                ? closedSet.Contains(ApproachKey(cell)) && !PlainFirst(cell, x) ? ApproachKey(cell) : cell
                : closedSet.Contains(ApproachKey(cell)) ? ApproachKey(cell) : null;
            if (at is Vector2i key)
            {
                m_gateCounters.OffersNow++;
                Offer(x, near, key, gCosts, cameFrom, closedSet, byStair, byViaduct, stretchLeft, openSet, bound);
            }
            else
            {
                m_gateCounters.OffersWaiting++;
                if (!m_gateOffers.TryGetValue(cell, out var waiting)) m_gateOffers[cell] = waiting = RentGateOfferList();
                waiting.Add((x, near));
                m_journal?.Entries.Add(new Entry { Kind = Wrote.Waits, At = cell, Crossing = x, Near = near });
            }
        }
    }

    /// <summary>The crossings waiting for state <paramref name="at"/>'s cell, now expanded, offered from it.</summary>
    private void OfferWaiting(Vector2i at, CellMap<float> gCosts, CellMap<Vector2i> cameFrom, CellSet closedSet, CellMap<int> byStair,
        CellSet byViaduct, CellMap<float> stretchLeft, OpenHeap openSet, Func<Vector2i, float> bound)
    {
        if (m_gateOffers.Count == 0 || !m_gateOffers.TryGetValue(CellOf(at), out var waiting)) return;
        m_gateOffers.Remove(CellOf(at));
        m_journal?.Entries.Add(new Entry { Kind = Wrote.WaitsTaken, At = CellOf(at) });
        for (int i = 0; i < waiting.Count; i++)
        {
            var (x, near) = waiting[i];
            if (!near.Pinned || !cameFrom.ContainsKey(at)) Offer(x, near, at, gCosts, cameFrom, closedSet, byStair, byViaduct, stretchLeft, openSet, bound);
        }
        ReturnGateOfferList(waiting);
    }

    /// <summary>The crossing taken from the expanded near gate state <paramref name="gate"/>: a state on each far gate, at the gate's
    /// cost, the turn onto the gate road there, both gate roads' metres and the crossing's price (a viaduct's less the discount on the
    /// road before it, ApproachToJump, and clear of the viaducts before it, ClearOfJumpsBefore, as its jump from the bank was). A
    /// viaduct's gate roads are the road at its ends, so the one discount owner prices them: the near road as the last metres before
    /// the jump (ApproachToJump, the search's own steps after it), the far road as the first of the stretch after it
    /// (FarGateRoadCost; the stretch left past the far gate is what the far road did not take).</summary>
    private void Offer(GatedCrossing x, StructureEnds.EndGate near, Vector2i gate, CellMap<float> gCosts, CellMap<Vector2i> cameFrom,
        CellSet closedSet, CellMap<int> byStair, CellSet byViaduct, CellMap<float> stretchLeft, OpenHeap openSet, Func<Vector2i, float> bound)
    {
        if (!gCosts.TryGetValue(gate, out float atGate)) return;
        if (!GateRoadClear(near)) return;
        // An exact gate at a start: no step arrives at a start, so there is no turn onto its road (TurnAngle's own reading: 0).
        // Any other: the turn onto the gate road pays its price, and is taken only where the bend owner rounds it on the line the
        // search holds (GateLineRefusal): no angle limit of the search's own at a gate.
        float turn = 0f;
        bool checkTurn = false;
        if (!near.Pinned)
        {
            int onto = Opposite(near.Heading);
            if (onto < 0) return;
            m_turnFor = null;
            turn = TurnWeight <= 0f ? 0f : TurnWeight * TurnAngle(cameFrom, gate, onto);
            m_turnFor = null;
            checkTurn = true;
        }
        float before = atGate + turn + BaseCost * near.Length;
        // A crossing's near gate road reached on the discounted stretch after a viaduct's far bank is that stretch's road up to
        // the crossing's bank (the one discount owner: the stretch left at the gate, ApproachLeft; the crossing itself is not
        // discounted and ends it). A viaduct's own near road is the discount before its jump (ApproachToJump).
        if (!x.Viaduct && OnApproach(gate))
            before -= (1f - ViaductApproachFactor) * BaseCost * Mathf.Min(near.Length, ApproachLeft(stretchLeft, gate));
        if (x.FarStair && x.Gates.Far.Length == 0)
        {
            LandStairGate(x, near, gate, before, gCosts, cameFrom, closedSet, byStair, byViaduct, stretchLeft, openSet, bound, checkTurn);
            return;
        }
        // ClearOfJumpsBefore(gate, ..., (FromBank, ToBank)) and ApproachBefore(gate, ...) depend only on the near gate and
        // the crossing's banks, never on which far gate is offered: hoisted lazily out of the far-gate loop.
        bool jumpsChecked = false, jumpsClear = true;
        bool approachRead = false;
        float approachCost = 0f;
        foreach (StructureEnds.EndGate far in x.Gates.Far)
        {
            Vector2i cell = WorldToGrid(far.Gate);
            float farRoad = FarGateRoadCost(x.Viaduct, far.Length, out float stretch);
            Vector2i landed = stretch > 0f ? ApproachKey(cell) : cell;
            if (closedSet.Contains(landed)) continue;
            float jump;
            if (x.Viaduct)
            {
                if (!approachRead) { approachRead = true; approachCost = ApproachBefore(gate, cameFrom, gCosts, byViaduct, near.Length); }
                jump = ApproachToJumpWith(gate, cell, x.Price, approachCost);
            }
            else jump = x.Price;
            float g = before + jump + farRoad;
            if (gCosts.TryGetValue(landed, out float had) && g >= had) continue;
            if (!GateRoadClear(far)) continue;
            if (x.Viaduct)
            {
                if (!jumpsChecked) { jumpsChecked = true; jumpsClear = ClearOfJumpsBefore(gate, cell, cameFrom, byViaduct, (x.FromBank, x.ToBank)); }
                if (!jumpsClear) return;
            }
            if (checkTurn)
            {
                checkTurn = false;
                if (GateLineRefusal(cameFrom, byStair, byViaduct, gate, near, null) != null) return;
            }
            PushGateLanding(x, near, far, gate, landed, g, stretch, gCosts, cameFrom, byStair, byViaduct, stretchLeft, openSet, bound);
        }
    }

    private void PushGateLanding(GatedCrossing x, StructureEnds.EndGate? near, StructureEnds.EndGate far, Vector2i from, Vector2i landed,
        float g, float stretch, CellMap<float> gCosts, CellMap<Vector2i> cameFrom, CellMap<int> byStair, CellSet byViaduct, CellMap<float> stretchLeft,
        OpenHeap openSet, Func<Vector2i, float> bound)
    {
        cameFrom[landed] = from;
        byStair.Remove(landed);
        if (x.Viaduct) byViaduct.Add(landed); else byViaduct.Remove(landed);
        m_gateJumps[landed] = new GateJump(x, near, far);
        m_stairGates.Remove(landed);
        if (OnApproach(landed)) stretchLeft[landed] = stretch;
        gCosts[landed] = g;
#if ROADS_TESTS
        // The test build holds Defer's promise: a deferred bridge lands no state under the cost it was deferred at.
        if (x.Floor is float floor && g + bound(landed) < floor)
            throw new InvalidOperationException(FormattableString.Invariant($"deferred bridge {x.FromBank}->{x.ToBank} landed {landed} at {g + bound(landed)}, under its floor {floor}"));
#endif
        float priority = g + bound(landed);
        openSet.Push((priority, landed));
        m_journal?.Entries.Add(new Entry { Kind = Wrote.Landing, At = landed, From = from, Cost = g, Priority = priority, Stretch = stretch, Flag = x.Viaduct, Crossing = x, Near = near, Far = far });
        m_gateCounters.Landings++;
    }

    /// <summary>
    /// A valley viaduct <paramref name="x"/> offered from its near end's stair gate, the bank cell <paramref name="at"/> itself,
    /// expanded and reached by a stair step: a state on each plain far gate as <see cref="Offer"/> lands them, or on the far bank
    /// cell where the far end has no plain gate either (<see cref="LandStairGate"/>). The jump pays the viaduct's turn price
    /// (<see cref="ViaductTurnPrice"/>), less the approach discount on the road before it (ApproachToJump), and any plain far gate
    /// road takes the far discount through FarGateRoadCost.
    /// </summary>
    private void OfferFromStair(GatedCrossing x, Vector2i at, CellMap<float> gCosts, CellMap<Vector2i> cameFrom, CellSet closedSet,
        CellMap<int> byStair, CellSet byViaduct, CellMap<float> stretchLeft, OpenHeap openSet, Func<Vector2i, float> bound)
    {
        if (!gCosts.TryGetValue(at, out float atBank)) return;
        m_gateCounters.StairOffers++;
        float turn = ViaductTurnPrice(cameFrom, at, x.Heading);
        if (float.IsPositiveInfinity(turn)) return;
        float before = atBank + turn;
        if (x.FarStair && x.Gates.Far.Length == 0)
        {
            LandStairGate(x, null, at, before, gCosts, cameFrom, closedSet, byStair, byViaduct, stretchLeft, openSet, bound);
            return;
        }
        bool jumpsChecked = false, jumpsClear = true;
        bool approachRead = false;
        float approachCost = 0f;
        foreach (StructureEnds.EndGate far in x.Gates.Far)
        {
            Vector2i cell = WorldToGrid(far.Gate);
            float farRoad = FarGateRoadCost(x.Viaduct, far.Length, out float stretch);
            Vector2i landed = stretch > 0f ? ApproachKey(cell) : cell;
            if (closedSet.Contains(landed)) continue;
            float jump;
            if (x.Viaduct)
            {
                if (!approachRead) { approachRead = true; approachCost = ApproachBefore(at, cameFrom, gCosts, byViaduct); }
                jump = ApproachToJumpWith(at, cell, x.Price, approachCost);
            }
            else jump = x.Price;
            float g = before + jump + farRoad;
            if (gCosts.TryGetValue(landed, out float had) && g >= had) continue;
            if (!GateRoadClear(far)) continue;
            if (x.Viaduct)
            {
                if (!jumpsChecked) { jumpsChecked = true; jumpsClear = ClearOfJumpsBefore(at, cell, cameFrom, byViaduct, (x.FromBank, x.ToBank)); }
                if (!jumpsClear) return;
            }
            PushGateLanding(x, null, far, at, landed, g, stretch, gCosts, cameFrom, byStair, byViaduct, stretchLeft, openSet, bound);
        }
    }

    /// <summary>The jump from <paramref name="gate"/> (a near gate's state, or the near bank cell where <paramref name="near"/> is
    /// null) landed on the far end's stair gate, the far bank cell, at <paramref name="before"/> plus the crossing; only stair steps
    /// are taken from it (<see cref="m_stairGates"/>).</summary>
    private bool LandStairGate(GatedCrossing x, StructureEnds.EndGate? near, Vector2i gate, float before, CellMap<float> gCosts,
        CellMap<Vector2i> cameFrom, CellSet closedSet, CellMap<int> byStair, CellSet byViaduct, CellMap<float> stretchLeft, OpenHeap openSet,
        Func<Vector2i, float> bound, bool checkTurn = false)
    {
        Vector2i cell = x.ToCell;
        Vector2i landed = x.Viaduct && ViaductApproachReach > 0f ? ApproachKey(cell) : cell;
        if (closedSet.Contains(landed)) return false;
        if (x.Viaduct && !ClearOfJumpsBefore(gate, cell, cameFrom, byViaduct, (x.FromBank, x.ToBank))) return false;
        float jump = x.Viaduct ? ApproachToJump(gate, cell, x.Price, cameFrom, gCosts, byViaduct, near?.Length ?? 0f) : x.Price;
        float g = before + jump;
        if (gCosts.TryGetValue(landed, out float had) && g >= had) return false;
        if (checkTurn && GateLineRefusal(cameFrom, byStair, byViaduct, gate, near, null) != null) return false;
        cameFrom[landed] = gate;
        byStair.Remove(landed);
        if (x.Viaduct) byViaduct.Add(landed); else byViaduct.Remove(landed);
        m_gateJumps[landed] = new GateJump(x, near, null);
        m_stairGates.Add(landed);
        if (OnApproach(landed)) stretchLeft[landed] = ViaductApproachReach;
        gCosts[landed] = g;
#if ROADS_TESTS
        if (x.Floor is float floor && g + bound(landed) < floor)
            throw new InvalidOperationException(FormattableString.Invariant($"deferred crossing {x.FromBank}->{x.ToBank} landed stair gate {landed} at {g + bound(landed)}, under its floor {floor}"));
#endif
        float priority = g + bound(landed);
        openSet.Push((priority, landed));
        m_journal?.Entries.Add(new Entry { Kind = Wrote.Landing, At = landed, From = gate, Cost = g, Priority = priority, Stretch = ViaductApproachReach, Flag = x.Viaduct, Crossing = x, Near = near, Stair = 1 });
        m_gateCounters.StairLandings++;
        return true;
    }

    /// <summary>The gate roads and banks of the gated crossing state <paramref name="landed"/> was landed by, into the path being
    /// built backwards (<see cref="ReconstructPath"/>, its far gate's centre last added): the far gate road back to the far bank,
    /// the near bank, the near gate road out to just before its gate (the next state's centre). A viaduct's jump recorded.</summary>
    private bool AddGateJump(Vector2i landed, List<Vector2> path)
    {
        if (m_gateJumps.Count == 0 || !m_gateJumps.TryGetValue(landed, out GateJump gj)) return false;
        // A stair gate's road is its bank alone: the bank cell's centre is the state's, the bank added where it differs.
        Vector2 farBank, nearBank;
        if (gj.Far is StructureEnds.EndGate farGate)
        {
            var far = farGate.Road;
            farBank = far[0];
            for (int k = far.Length - 2; k >= 0; k--) path.Add(far[k]);
        }
        else
        {
            System.Threading.Interlocked.Increment(ref StairGateFarBought);
            farBank = gj.Crossing.ToBank;
            if (path[path.Count - 1] != farBank) path.Add(farBank);
        }
        if (gj.Near is StructureEnds.EndGate nearGate)
        {
            var near = nearGate.Road;
            nearBank = near[0];
            for (int k = 0; k <= near.Length - 2; k++) path.Add(near[k]);
        }
        else
        {
            System.Threading.Interlocked.Increment(ref StairGateNearBought);
            nearBank = gj.Crossing.FromBank;
            if (nearBank != CellCentre(gj.Crossing.FromCell)) path.Add(nearBank);
        }
        if (gj.Crossing.Viaduct)
        {
            LastViaductJumps.Add((nearBank, farBank));
            LastViaductGrounds.Add(Ground);
        }
        return true;
    }

    [ThreadStatic] private static List<Vector2>? s_gateLine;
    [ThreadStatic] private static WorldGenerator? s_groundGen;
    [ThreadStatic] private static Vector2 s_probeAt;
    [ThreadStatic] private static float s_probeH;
    private static readonly Func<Vector2, float> s_searchGround = q => RoadSpatialGrid.SearchGround(q, null, s_groundGen!);
    private static readonly Func<Vector2, float> s_probeGround = q => (q - s_probeAt).sqrMagnitude < 1e-4f
        ? s_probeH : RoadSpatialGrid.SearchGround(q, null, s_groundGen!);

    /// <summary>
    /// Why the bend owner does not round a turn the search takes at a crossing's gate, null where it does: the line
    /// the search holds through state <paramref name="at"/> (its cells back to the piece's start, a staircase's or a jump's
    /// landing, or a far gate road it left by, as far back as Shape weighs a turn: RoadSwitchbacks.SwitchbackReach), then on
    /// along <paramref name="onto"/>'s gate road to its bank (the arrival onto a near gate road), or to <paramref name="next"/>
    /// (the run off a far gate road turning or ending there), shaped as the build shapes it (RoadSwitchbacks.EndsRounded). Asked of
    /// the turns onto a gate road (the near gate vertex) and off one (the far gate vertex): the one judge either way.
    /// </summary>
    private string? GateLineRefusal(CellMap<Vector2i> cameFrom, CellMap<int> byStair, CellSet byViaduct, Vector2i at,
        StructureEnds.EndGate? onto, Vector2? next, Vector2? probeStep = null)
    {
        List<Vector2> line = s_gateLine ??= new List<Vector2>(32);
        line.Clear();
        Vector2? startGate = null;
        Vector2i s = at;
        Vector2 atPos = CellCentre(CellOf(at));
        Vector2 last = atPos;
        line.Add(last);
        float length = 0f, reach = RoadSwitchbacks.SwitchbackReach(RoadConstants.RoadWidth), longest = DirectionCosts[DirectionCosts.Length - 1] * CellSize + 0.01f;
        Vector2? heading = null;
        bool past = false;
        while (true)
        {
            if (m_gateJumps.Count > 0 && m_gateJumps.TryGetValue(s, out GateJump gj))
            {
                if (gj.Far is { Pinned: false } farGate)
                {
                    startGate = last;
                    var far = farGate.Road;
                    for (int k = far.Length - 2; k >= 0; k--) line.Add(far[k]);
                }
                break;
            }
            // A staircase's step or a viaduct's jump lands a new piece: the line starts there.
            if (byStair.ContainsKey(s) || byViaduct.Contains(s) || !cameFrom.TryGetValue(s, out Vector2i before)) break;
            Vector2 p = CellCentre(CellOf(before));
            float leg = Vector2.Distance(p, last);
            if (leg > longest) break; // a crossing's jump: a piece of its own
            Vector2 along = (last - p) * (1f / leg);
            // Past Shape's reach: the line ends one waypoint beyond the next turn, so every turn in reach has both its legs.
            bool turns = heading is Vector2 h && Vector2.Dot(h, along) < 0.9999f;
            if (past && turns) { line.Add(p); break; }
            heading = along;
            line.Add(p);
            last = p;
            s = before;
            length += leg;
            past |= length > reach;
        }
        line.Reverse();
        if (onto != null) for (int k = onto.Road.Length - 2; k >= 0; k--) line.Add(onto.Road[k]);
        else if (next is Vector2 to) line.Add(to);
        WorldGenerator? prevGen = s_groundGen;
        s_groundGen = m_worldGen;
        try
        {
            Func<Vector2, float> heightAt = s_searchGround;
            if (probeStep is Vector2 step && next is Vector2 probe)
            {
                float hAt = RoadSpatialGrid.SearchGround(atPos, null, m_worldGen);
                float hStep = RoadSpatialGrid.SearchGround(step, null, m_worldGen);
                float hProbe = RoadSpatialGrid.SearchGround(probe, null, m_worldGen);
                s_probeAt = probe;
                s_probeH = Mathf.Abs(hProbe - hAt) >= Mathf.Abs(hStep - hAt) ? hProbe : hStep;
                heightAt = s_probeGround;
            }
            return RoadSwitchbacks.EndsRounded(line, RoadConstants.RoadWidth, Rules, heightAt,
                start: startGate.HasValue, end: onto != null, startAt: startGate, endAt: onto != null ? atPos : null);
        }
        finally { s_groundGen = prevGen; }
    }

    /// <summary>The expanded state the off-gate reading below was made for, and its reading: whether the state is a far gate's
    /// landing (<see cref="m_offGateLanding"/>) or on the straight turned run off one (<see cref="m_offGateRun"/>).</summary>
    private Vector2i m_offGateAt;
    private bool m_offGateKnown, m_offGateLanding, m_offGateRun;

    /// <summary>
    /// The turn into step <paramref name="direction"/> from <paramref name="at"/> towards <paramref name="next"/>: the search's own
    /// (<see cref="TurnCost"/>) everywhere but off a crossing's far gate road (the mirror of the turn onto a near
    /// one, <see cref="Offer"/>). A road step off the gate's landing pays its price only, and is judged by the bend owner: at the
    /// landing for turns Shape cannot round at any outgoing length (a reversal, a clipped spur, or a gate road too short for the
    /// turn), and again once the run off the gate turns or ends (<paramref name="ends"/>: at a goal, or a staircase's step or a
    /// crossing taken from there), on the line the search holds (<see cref="GateLineRefusal"/>). A stair step leaving the landing
    /// (<paramref name="next"/> null) is no road bend and keeps <see cref="TurnCost"/>.
    /// </summary>
    private float GateAwareTurn(CellMap<Vector2i> cameFrom, CellMap<int> byStair, CellSet byViaduct, Vector2i at, int direction,
        Vector2? next, bool ends)
    {
        if (m_gateJumps.Count == 0) return TurnCost(cameFrom, at, direction);
        ReadOffGate(cameFrom, byStair, byViaduct, at);
        if (!m_offGateLanding && !m_offGateRun) return TurnCost(cameFrom, at, direction);
        float cost = m_offGateLanding && next.HasValue
            ? (TurnWeight <= 0f ? 0f : TurnWeight * TurnAngle(cameFrom, at, direction))
            : TurnCost(cameFrom, at, direction);
        if (float.IsPositiveInfinity(cost)) return cost;
        return OffGateRefused(cameFrom, byStair, byViaduct, at, direction, next, ends) ? Impassable : cost;
    }

    /// <summary>Whether the turn off a crossing's far gate road is one the bend owner does not round (<see cref="GateAwareTurn"/>):
    /// a road step turning off its landing (probed on a straight SwitchbackReach leg before the outgoing length is known, or on
    /// <paramref name="next"/> where it ends there), or a step from a turned straight run off it that turns or ends. Elsewhere
    /// false: not a turn off a gate road.</summary>
    private bool OffGateRefused(CellMap<Vector2i> cameFrom, CellMap<int> byStair, CellSet byViaduct, Vector2i at, int direction,
        Vector2? next, bool ends)
    {
        if (m_gateJumps.Count == 0) return false;
        ReadOffGate(cameFrom, byStair, byViaduct, at);
        if (!m_offGateLanding && !m_offGateRun) return false;
        if (m_offGateLanding)
        {
            if (next is not Vector2 step || TurnAngle(cameFrom, at, direction) <= 1e-4f) return false;
            if (ends) return GateLineRefusal(cameFrom, byStair, byViaduct, at, null, step) != null;
            Vector2 from = CellCentre(CellOf(at));
            Vector2 probe = from + (step - from).normalized * RoadSwitchbacks.SwitchbackReach(RoadConstants.RoadWidth);
            return GateLineRefusal(cameFrom, byStair, byViaduct, at, null, probe, step) != null;
        }
        bool judge = ends || TurnAngle(cameFrom, at, direction) > 1e-4f;
        return judge && GateLineRefusal(cameFrom, byStair, byViaduct, at, null, next) != null;
    }

    /// <summary>Whether <paramref name="at"/> is a far gate's landing, or on a straight run of plain steps that turned off one;
    /// read once a state's expansion (forgotten at each state taken from the open set, as <see cref="TurnAngle"/>'s arrival).</summary>
    private void ReadOffGate(CellMap<Vector2i> cameFrom, CellMap<int> byStair, CellSet byViaduct, Vector2i at)
    {
        if (m_offGateKnown && m_offGateAt.x == at.x && m_offGateAt.y == at.y) return;
        m_offGateKnown = true;
        m_offGateAt = at;
        m_offGateLanding = m_gateJumps.TryGetValue(at, out GateJump here) && here.Far is { Pinned: false };
        m_offGateRun = false;
        if (m_offGateLanding || byStair.ContainsKey(at) || byViaduct.Contains(at) || !cameFrom.TryGetValue(at, out Vector2i before)) return;
        Vector2i run = new Vector2i(CellOf(at).x - CellOf(before).x, CellOf(at).y - CellOf(before).y);
        if (run.x * run.x + run.y * run.y > 5) return; // a crossing's jump: a piece of its own
        Vector2i s = before;
        while (true)
        {
            if (m_gateJumps.TryGetValue(s, out GateJump gj))
            {
                if (gj.Far is { Pinned: false } farGate)
                {
                    Vector2Int gateDir = Directions[farGate.Heading];
                    // Only a run that turned at the far gate has a gate turn to judge; leaving straight on leaves no bend there.
                    m_offGateRun = run.x != gateDir.x || run.y != gateDir.y;
                }
                return;
            }
            if (byStair.ContainsKey(s) || byViaduct.Contains(s) || !cameFrom.TryGetValue(s, out Vector2i back)) return;
            if (CellOf(s).x - CellOf(back).x != run.x || CellOf(s).y - CellOf(back).y != run.y) return;
            s = back;
        }
    }
}
