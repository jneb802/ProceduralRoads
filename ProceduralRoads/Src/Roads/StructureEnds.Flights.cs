using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A short end's flight off a structure's deck (<see cref="StructureEnds.ShortFlight"/>): a staircase the deck's width between
/// the deck's end row and the road, its end at the deck flush with the deck's walking surface and on its edges, down from the
/// deck to the road (its foot on the road) or, where the deck stands under the road, up from it (<see cref="Climbs"/>: its top
/// on the road). The end keeps the deck's edge, line and height (the deck is built to them); the road meets the flight's end on
/// the road (<see cref="Foot"/>, at <see cref="FootHeight"/>) as a flush end, along <see cref="FootUp"/>, the way onto the
/// flight there.
/// </summary>
public sealed class DeckFlight
{
    public readonly Vector2 Foot;
    public readonly Vector2 FootUp;
    public readonly float FootHeight;
    public readonly StairPlan Plan;
    public readonly StairKit Kit;
    /// <summary>Climbed up from the deck to the road: its foot is the deck's, its top the road's.</summary>
    public readonly bool Climbs;
    /// <summary>The ground its cuts take away (cubic metres, its cut points at their spacing over the ground before roads): its
    /// terraces and battered faces where its buried rows are shaped in, its small cuts otherwise.</summary>
    public float CutVolume;
    /// <summary>The steps a short end met by this flight stands for, up or down as it <see cref="Climbs"/> (StructureEnds.ShortFlight:
    /// an end's way of that many steps within its structure's most, laid as the deck flight to it, priced and paired as that way,
    /// StructureEnds.End.WaySteps).</summary>
    public int Short;
    /// <summary>Whether the road meets the flight at a stair's low edge (StairEnds.StepsOntoItsRoad: up to a rise over it): a flight
    /// down's foot, its first stair's low edge as laid; else at a walking edge (a flight up's top, its last row's exit edge).</summary>
    public bool LowEdge;
    /// <summary>A short end's way priced in the road search, not laid (StructureEnds.Priced):
    /// its foot and climb are the straight flight's by arithmetic, its <see cref="Plan"/> empty. Never built: the commit lays
    /// the flight it stands for (StructureEnds.ShortFlight).</summary>
    public readonly bool Priced;

    public DeckFlight(Vector2 foot, Vector2 footUp, float footHeight, StairPlan plan, StairKit kit, bool climbs = false, bool priced = false)
    {
        Foot = foot; FootUp = footUp; FootHeight = footHeight; Plan = plan; Kit = kit; Climbs = climbs; LowEdge = !climbs; Priced = priced;
    }
}

public static partial class StructureEnds
{
    /// <summary>
    /// <see cref="MeetEndsMoved"/>: every crossing's ends met on the path, its banks moved and a raised viaduct lowered where
    /// that is what meets them. A viaduct whose end that leaves unmet gets one more pass from the road as it came with stair-gate
    /// ends allowed (<see cref="TryRowStairs"/>: a gateless viaduct end left or reached by bought stair steps off the bank cell,
    /// met flush at the deck edge so <see cref="RoadStairRuns.LayOnce"/> lays that stretch off the deck's end row); where that
    /// meets them all, the road keeps it; where not, the road and its crossings are as the tries before left them, and the unmet
    /// crossing (or an earlier crossing left unmet after the viaduct was met) is returned.
    /// </summary>
    public static RoadCrossing? MeetEnds(List<Vector2> path, List<RoadCrossing> crossings, WorldGenerator world, float cap, RoadRules rules,
        Func<Vector2, Vector2, bool>? isStep, float width = RoadConstants.RoadWidth, Func<RoadCrossing, RoadCrossing, bool>? mayMove = null) =>
        MeetEnds(path, crossings, world, cap, rules, isStep, width, mayMove, steps: null, moveAsked: null);

    internal static RoadCrossing? MeetEnds(List<Vector2> path, List<RoadCrossing> crossings, WorldGenerator world, float cap, RoadRules rules,
        Func<Vector2, Vector2, bool>? isStep, float width, Func<RoadCrossing, RoadCrossing, bool>? mayMove,
        IReadOnlyList<(Vector2 from, Vector2 to)>? steps, object? moveAsked)
    {
        var road = new List<Vector2>(path);
        var given = crossings.ConvertAll(CrossingFields.Of);
        bool canSuffixCache = RoadSpatialGrid.RemembersPlans && world != null && steps != null
            && (mayMove == null || moveAsked != null) && crossings.Count > 0;
        int network = canSuffixCache ? RoadNetworkGenerator.IslandNetworkVersion : 0;
        RoadCrossing? unmet;
        List<RoadCrossing>? order = null;
        int unmetOrderIdx = -1;
        MovedViaductFailure? hitFailure = null;
        if (canSuffixCache && TryRecallMovedViaductFailure(road, crossings, world!, cap, rules, steps!, width, mayMove != null ? moveAsked : null,
                network, out order, out unmetOrderIdx, out hitFailure))
        {
            unmet = order[unmetOrderIdx];
            if (isStep == null || !BridgeStructures.IsViaduct(unmet, world!, rules))
            {
                ApplyMovedViaductFailure(road, crossings, given, order!, unmetOrderIdx, hitFailure!, path);
                if (hitFailure!.WasPlanned) (t_planned ??= new HashSet<RoadCrossing>()).Add(unmet);
                else t_planned?.Remove(unmet);
                t_planWhy = hitFailure.PlanWhy;
                if (hitFailure.UnmetWhich != null) (t_unmetWhich ??= new Dictionary<RoadCrossing, string>())[unmet] = hitFailure.UnmetWhich;
                PairCombinations = hitFailure.Combinations == null ? null : new(hitFailure.Combinations);
                return unmet;
            }
        }
        else
        {
            bool missedBefore = LocationLevelling.PreparationMissedHere;
            t_meetMinNearIndex = int.MaxValue;
            unmet = MeetEndsMoved(path, crossings, world!, cap, rules, isStep, width, mayMove);
            if (unmet == null) return null;
            bool tryRowStairs = !Adopted(unmet) && isStep != null && BridgeStructures.IsViaduct(unmet, world!, rules);
            if (canSuffixCache && !Adopted(unmet) && (!LocationLevelling.PreparationMissedHere || missedBefore)
                && RoadNetworkGenerator.IslandNetworkVersion == network)
            {
                order ??= crossings.OrderBy(c => c.FromIndex).ToList();
                int u = order.IndexOf(unmet);
                if (u >= 0 && t_meetMinNearIndex > u)
                    RememberMovedViaductFailure(road, crossings, given, order, u, path, world!, cap, rules, steps!, width, mayMove != null ? moveAsked : null, network);
            }
            if (!tryRowStairs) return unmet;
        }
        var left = hitFailure == null ? (path: path.ToArray(), crossings: crossings.ConvertAll(CrossingFields.Of)) : default;
        path.Clear();
        path.AddRange(road);
        for (int i = 0; i < crossings.Count; i++) given[i].Put(crossings[i]);
        var metInPass = new HashSet<RoadCrossing>();
        RoadCrossing? again = MeetEndsOnce(path, crossings, world!, cap, rules, isStep, width, out _, allowRowStairs: true, metInPass);
        if (again == null) return null;
        bool blame = !ReferenceEquals(again, unmet) && metInPass.Contains(unmet);
        if (hitFailure != null)
        {
            ApplyMovedViaductFailure(road, crossings, given, order!, unmetOrderIdx, hitFailure, path);
            if (!blame)
            {
                if (hitFailure.WasPlanned) (t_planned ??= new HashSet<RoadCrossing>()).Add(unmet);
                else t_planned?.Remove(unmet);
                t_planWhy = hitFailure.PlanWhy;
                if (hitFailure.UnmetWhich != null) (t_unmetWhich ??= new Dictionary<RoadCrossing, string>())[unmet] = hitFailure.UnmetWhich;
                PairCombinations = hitFailure.Combinations == null ? null : new(hitFailure.Combinations);
            }
        }
        else
        {
            path.Clear();
            path.AddRange(left.path);
            for (int i = 0; i < crossings.Count; i++) left.crossings[i].Put(crossings[i]);
        }
        return blame ? again : unmet;
    }

    /// <summary>The staircase kit a flight off <paramref name="c"/>'s deck is laid in: a wooden kit's own stair kit
    /// (BridgeStructures.StairKitOf of its draw, BridgeStructures.Drawn), else <see cref="BiomeFlightKit"/>.</summary>
    internal static StairKit FlightKit(RoadCrossing c, WorldGenerator world, RoadRules rules) =>
        BridgeStructures.StairKitOf(BridgeStructures.Drawn(c, world, rules)) ?? BiomeFlightKit(c, world, rules);

    /// <summary>The staircase kit a flight off a stone bridge's or a viaduct's deck is laid in: black marble off a viaduct, else the
    /// kit of the crossing's biome (BridgeStructures.InMistlands, the one owner of structure kit by biome: black marble, else stone).</summary>
    internal static StairKit BiomeFlightKit(RoadCrossing c, WorldGenerator world, RoadRules rules) =>
        BridgeStructures.IsViaduct(c, world, rules) || BridgeStructures.InMistlands(c, world) ? StairKit.BlackMarble : StairKit.Stone;

    /// <summary>The staircase kit <paramref name="c"/>'s ends were met by flights in, as its ends were met (the kit of each end's
    /// flight; BridgeStructures.Draw keeps to the bridge kits whose stairs are that kit); null where no end is met by a flight.</summary>
    internal static StairKit? EndFlightKit(RoadCrossing c) =>
        c.FromEnd is End { Flight: DeckFlight a } ? a.Kit : c.ToEnd is End { Flight: DeckFlight b } ? b.Kit : null;

    /// <summary>Whether a flight <paramref name="rise"/> off the deck to a foot is one no end stairs reach: past the one cap of every
    /// structure's end steps (DvergrViaduct.EndStairsPastMost, <see cref="MostEndRise"/>), a
    /// viaduct's and a bridge's alike, up as down.</summary>
    internal static bool PastTheEndStairs(float rise) => DvergrViaduct.EndStairsPastMost(rise);

    /// <summary>The level rows the deck walks off into a flight as (StairContinuation.Rows): its end row, as a row is known
    /// (a whole deck as the laid run left no first stair down that fits: every heading refused at once).</summary>
    private const int DeckRows = 1;

    /// <summary>
    /// A viaduct end with no plain gate (<see cref="NoGateAt"/>) that the search left or reached by its own stair steps off the
    /// bank cell (<see cref="StairGateFoot"/>): met flush at the deck's edge (no end stairs, no apron, <see cref="End.RowStairs"/>)
    /// so <see cref="RoadStairRuns.LayOnce"/> lays that stretch as the road's own staircase off the deck's end row (both descending
    /// and climbing) and finishes its road end by the road staircase's owner.
    /// </summary>
    private static Options TryRowStairs(RoadCrossing crossing, End natural, Road road, Func<Vector2, float> ground, float cap, Options unmet, WorldGenerator world, RoadRules rules)
    {
        var (path, at, step, bound, _, isStep, _, _) = road;
        int gateFoot = NoGateAt(crossing, natural, world, cap, rules) ? StairGateFoot(path, at, step, bound, isStep) : -1;
        if (gateFoot < 0) return unmet;
        DevBuild.Count(ref StairGateEnds);
        float roadH = ground(path[gateFoot]);
        if (FloatBits.Abs(roadH - natural.Height) <= 1e-3f) return unmet;
        DevBuild.Count(ref StairGateEndsMet);
        if (roadH > natural.Height) DevBuild.Count(ref StairGateEndsUp);
        var flush = new End(natural.Edge, natural.Up, natural.Height, 0, rowStairs: true);
        return Options.Of(new Met(flush, new List<Vector2> { path[at] }, at, new List<(RoadSpatialGrid.RoadPoint at, float to)>(),
            false, false, false, 0f, RowStairs: true));
    }

    /// <summary>Counted (log only): gateless viaduct ends in the last try whose road leaves or reaches them by bought stair steps
    /// off the bank cell (a stair gate), those met flush for the road's staircase off the deck's row, and those climbing up off it.</summary>
    internal static int StairGateEnds, StairGateEndsMet, StairGateEndsUp;

    /// <summary>How many path points out from an end's bank the road's first stair step off it may start (the bank, then its
    /// cell's centre where RoadPathfinder.AddGateJump writes both) for the build to read that end as left by a stair gate.</summary>
    internal const int StairGateReach = 2;

    /// <summary>What the road's staircase off the deck's end row at an end met for it (<see cref="RoadCrossing.ToRowStairs"/>,
    /// <paramref name="far"/>; else its near end) is laid from: the deck's end row, the flight's kit (<see cref="FlightKit"/>:
    /// stepped black marble parapets on viaducts), the bodies its walk keeps out of (<see cref="StairKeepOut.ForFlight"/>), and
    /// the end.</summary>
    internal static (StairContinuation row, StairKit kit, StairKeepOut? bodies, End end)? RowStairsOf(RoadCrossing c, bool far, WorldGenerator world, RoadRules rules)
    {
        if (!(far ? c.ToRowStairs : c.FromRowStairs) || (far ? c.ToEnd : c.FromEnd) is not End end) return null;
        float heading = StairLayout.SnapHeading(StairLayout.Bearing(end.Edge, end.Edge - end.Up));
        return (new StairContinuation(end.Edge, heading, end.Height, StairPieceKind.Landing, DeckRows), FlightKit(c, world, rules),
            StairKeepOut.ForFlight(c, end, world, rules), end);
    }

    /// <summary>Why the road's staircase off <paramref name="end"/>'s row (<see cref="RowStairsOf"/>) is no flight off that deck:
    /// the one judge of a flight off a deck (<see cref="Laid"/>: reached the right way, on the deck, standing clear of bodies,
    /// water and locations, cut within the cap), up or down; null where it passes.</summary>
    internal static string? RowStairsRefused(End end, StairPlan plan, bool climbs, StairKit kit, WorldGenerator world, StairKeepOut? bodies, RoadRules rules) =>
        Laid(end, plan, climbs, kit, world, bodies, null, out string stage, out string why, rules, verdictOnly: false) == null
            ? (stage + (why.Length > 0 ? ": " + why : "")) : null;

    /// <summary>Whether <paramref name="natural"/>, an end of viaduct <paramref name="c"/>, has no plain gate on any heading
    /// (<see cref="Gates"/>, the search's own verdict with the same inputs): only such an end has a stair gate.</summary>
    private static bool NoGateAt(RoadCrossing c, End natural, WorldGenerator world, float cap, RoadRules rules)
    {
        CrossingGates gates = Gates(c, world, cap, rules);
        if (gates.IsRoad) return false;
        var (n, f) = Natural(c, world, rules);
        bool near = Vector2.Distance(natural.Edge, n.Edge) < Vector2.Distance(natural.Edge, f.Edge);
        return near ? gates.Near.Length == 0 : gates.Far.Length == 0;
    }

    /// <summary>Where the road at an end (its point <paramref name="at"/>, walking out by <paramref name="step"/>) leaves the bank
    /// by a stair step the search bought (within <see cref="StairGateReach"/> points), the index of that stair stretch's far end;
    /// -1 where it does not.</summary>
    internal static int StairGateFoot(List<Vector2> path, int at, int step, int bound, Func<Vector2, Vector2, bool>? isStep)
    {
        if (isStep == null) return -1;
        bool In(int i) => i >= 0 && i < path.Count && (step > 0 ? i <= bound : i >= bound);
        int first = -1;
        for (int i = at + step; In(i) && Math.Abs(i - at) <= StairGateReach && first < 0; i += step)
            if (isStep(path[i - step], path[i]) || isStep(path[i], path[i - step])) first = i;
        if (first < 0) return -1;
        int last = first;
        for (int i = first + step; In(i) && (isStep(path[i - step], path[i]) || isStep(path[i], path[i - step])); i += step) last = i;
        return last;
    }

    /// <summary>Why a deck flight laid was not taken (<see cref="Laid"/>'s stage): not reached the right way, off the deck, standing
    /// where the road lets no staircase stand, or cut past the cap.</summary>
    private const string NotReached = "not reached", OffTheDeck = "off the deck", BlockedStage = "blocked", OverCap = "over cap", PastMost = "past the most";

    /// <summary>
    /// The one reading of a deck flight laid off <paramref name="natural"/>'s deck (RoadStairRuns.DeckFlight), the flight past the end
    /// stairs (<see cref="Flight"/>) and a short end's (<see cref="ShortFlight"/>) alike, up (<paramref name="climbs"/>: climbed on from
    /// the deck's row) and down (laid as the climb from its foot) alike: null where it is not taken (<paramref name="stage"/> and
    /// <paramref name="why"/> say why). Its end on the road, its top up or its foot down (the direction the one parameter), is the end
    /// its road meets, and is left as laid (a deck flight's end is finished by the same owner as a
    /// road staircase's foot its road runs on past, StairLayout.EndHead: the carry row, a no-op at an end with no ring of its own, then
    /// the met row, met by its road as laid; a short end's way is met by its way, up and down). Its road is the end owner's, which
    /// judges the road onto that end afterwards (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>: a way
    /// it lands within the caps, or the flight is not taken), never a line of its own. The road meets its top at its last row's exit
    /// edge (StairPlan.End), the way onto it back down that row, and its foot at its first stair's low edge. Then on the deck
    /// (<see cref="OnTheDeck"/>), standing where the road lets any staircase it lays stand (<see cref="FlightBlocked"/>), and no cut
    /// past the terrain's own cap (reject, never protect: its fillers, its sunk foot, anything the search did not read).
    /// </summary>
    /// <param name="verdictOnly">Whether only taken or not is read (<see cref="ShortFlight"/>): the cut past the cap and the walked
    /// line are asked before the bodies (RoadStairRuns.Blocked's verdictOnly), the same verdict, the cheap checks that refuse most first;
    /// <paramref name="stage"/> may then name another of the refusals it meets.</param>
    private static DeckFlight? Laid(End natural, StairPlan plan, bool climbs, StairKit kit, WorldGenerator world, StairKeepOut? bodies,
        Func<Vector2, float>? ground, out string stage, out string why, RoadRules rules, bool verdictOnly, bool straight = false)
    {
        stage = why = "";
        bool reached = plan.Reached && (climbs ? !plan.Reversed : plan.Reversed && plan.Foot.HasValue);
        if (!reached) { stage = NotReached; why = plan.Reached ? "laid the wrong way" : plan.Reason; return null; }
        if (!OnTheDeck(plan, natural)) { stage = OffTheDeck; return null; }
        bool overCap = plan.MaxCut > rules.ShapedLimit;
        if (overCap && verdictOnly) { stage = OverCap; why = FormattableString.Invariant($"a cut {plan.MaxCut:F1} m deep"); return null; }
        // Down, the road meets the flight's foot and runs on under its bottom piece, levelled at the foot's height over its apron
        // (OnItsRoad): the pieces there stand on the road, which its landing judges (Lands: over water filled to it, or refused),
        // not on the ground before roads.
        Func<float, float, float>? onRoad = climbs ? null : OnItsRoad(natural, plan, kit, world);
        if (FlightBlocked(plan, world, rules, bodies, onRoad, verdictOnly, straight) is string blocked) { stage = BlockedStage; why = blocked; return null; }
        if (overCap) { stage = OverCap; why = FormattableString.Invariant($"a cut {plan.MaxCut:F1} m deep"); return null; }
        Vector3 meet = climbs ? plan.End : plan.Foot!.Value;
        Vector2 meetUp = climbs ? -StairLayout.Forward(plan.LastRowHeading) : StairLayout.Forward(plan.StartHeading);
        var flight = new DeckFlight(new Vector2(meet.x, meet.z), meetUp, meet.y, plan, kit, climbs);
        if (ground != null) flight.CutVolume = CutVolumeOf(plan, ground);
        return flight;
    }

    /// <summary>The ground a deck flight down's pieces stand on (<see cref="Laid"/>): its road where the road meets its foot, levelled at
    /// the foot's height over its apron and on under its bottom piece (End.OnItsLevelledRoad: the end steps' "the bottom step stands on
    /// the road", <see cref="JoinOverlap"/>), else the ground before roads. Read off <paramref name="plan"/>'s foot.</summary>
    private static Func<float, float, float> OnItsRoad(End natural, StairPlan plan, StairKit kit, WorldGenerator world)
    {
        Vector3 foot = plan.Foot!.Value;
        var end = new End(natural.Edge, natural.Up, natural.Height, 0,
            flight: new DeckFlight(new Vector2(foot.x, foot.z), StairLayout.Forward(plan.StartHeading), foot.y, plan, kit));
        float half = RoadStairRuns.WidthOf(plan) * 0.5f;
        return (x, z) => end.OnItsLevelledRoad(new Vector2(x, z), half) ? end.MeetHeight : RoadStairRuns.GroundAt(x, z, world);
    }

    /// <summary>The crossing and world whose ends the end rule is meeting on this thread (<see cref="AtSite(End, bool, Road, Func{Vector2, float}, float, int, bool)"/>):
    /// set by every caller that meets a crossing's ends (<see cref="MeetEnds"/>, <see cref="Gates"/>, <see cref="PinnedGates"/>, the site
    /// alone); where none is set, an end's ways up are met as bare steps (tests asking the rule of an end alone). It keeps the short
    /// flights laid while it stands (<see cref="ShortFlightOf"/>): the same end asked on every search heading of its gates, or again for
    /// its pair and its shared landing, is laid once (the same inputs give the same flight).</summary>
    [ThreadStatic] private static SiteScope? t_endSite;

    internal sealed class SiteScope : IDisposable
    {
        public readonly RoadCrossing Crossing;
        public readonly WorldGenerator World;
        /// <summary>Whether the road's ends are being met for good (MeetEnds, the commit) rather than searched: a short end's way of
        /// steps is then laid as its flight (<see cref="ShortFlightOf"/>), in the search priced (<see cref="Priced"/>).</summary>
        public readonly bool Commit;
        private Dictionary<(Vector2 edge, Vector2 up, float height, int steps, int most), DeckFlight?>? m_flights;
        private Dictionary<RoadCrossing, StairKit>? m_kits;
        /// <summary>The search's prices kept while the site stands (<see cref="Priced"/>), and each end's deck model.</summary>
        private Dictionary<(Vector2 edge, Vector2 up, float height, int steps, int most, int version), DeckFlight?>? m_priced;
        private Dictionary<(RoadCrossing, Vector2 edge), StairKeepOut?>? m_models;

        public Dictionary<(Vector2 edge, Vector2 up, float height, int steps, int most), DeckFlight?> Flights => m_flights ??= new();
        public Dictionary<RoadCrossing, StairKit> Kits => m_kits ??= new();
        public Dictionary<(Vector2 edge, Vector2 up, float height, int steps, int most, int version), DeckFlight?> Priced => m_priced ??= new();
        public Dictionary<(RoadCrossing, Vector2 edge), StairKeepOut?> Models => m_models ??= new();

        /// <summary>Fast inline cache for the site's primary crossing and end across all headings in <see cref="EndGates"/>.</summary>
        internal StairKit? PrimaryKit;
        private bool m_primaryModelKnown;
        private Vector2 m_primaryModelEdge;
        private StairKeepOut? m_primaryModel;
        private FastPricedCache? m_fast;
        private readonly SiteScope? m_was;

        public SiteScope(RoadCrossing crossing, WorldGenerator world, bool commit) { (Crossing, World, Commit) = (crossing, world, commit); m_was = t_endSite; t_endSite = this; }

        internal bool TryGetPrimaryModel(RoadCrossing crossing, Vector2 edge, out StairKeepOut? model)
        {
            if (ReferenceEquals(crossing, Crossing) && m_primaryModelKnown && m_primaryModelEdge == edge)
            {
                model = m_primaryModel;
                return true;
            }
            model = null;
            return false;
        }

        internal void SetPrimaryModel(RoadCrossing crossing, Vector2 edge, StairKeepOut? model)
        {
            if (ReferenceEquals(crossing, Crossing) && !m_primaryModelKnown)
            {
                m_primaryModelKnown = true;
                m_primaryModelEdge = edge;
                m_primaryModel = model;
            }
            else
            {
                Models[(crossing, edge)] = model;
            }
        }

        internal bool TryGetFastPriced(End natural, int steps, int most, int version, out DeckFlight? flight)
        {
            if (m_fast is { } f && f.Matches(natural, most, version))
            {
                int idx = steps + most;
                if ((uint)idx < (uint)f.Len && f.Known[idx])
                {
                    flight = f.Flights[idx];
                    return true;
                }
            }
            flight = null;
            return false;
        }

        internal void StoreFastPriced(End natural, int steps, int most, int version, DeckFlight? flight)
        {
            if (most < 0 || most > 32 || Math.Abs(steps) > most) return;
            if (m_fast == null)
            {
                m_fast = PricedScratch.RentFast();
                m_fast.Init(natural, most, version);
            }
            else if (!m_fast.Matches(natural, most, version))
            {
                m_fast.Reset();
                m_fast.Init(natural, most, version);
            }
            int idx = steps + most;
            m_fast.Flights[idx] = flight;
            m_fast.Known[idx] = true;
        }

        public void Dispose()
        {
            if (m_fast != null) { PricedScratch.ReturnFast(m_fast); m_fast = null; }
            t_endSite = m_was;
        }
    }

    private sealed class FastPricedCache
    {
        public Vector2 Edge, Up;
        public float Height;
        public int Most, Version, Len;
        public DeckFlight?[] Flights = new DeckFlight?[65];
        public bool[] Known = new bool[65];

        public void Init(End natural, int most, int version)
        {
            Edge = natural.Edge;
            Up = natural.Up;
            Height = natural.Height;
            Most = most;
            Version = version;
            Len = 2 * most + 1;
            if (Flights.Length < Len) { Flights = new DeckFlight?[Len]; Known = new bool[Len]; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public bool Matches(End natural, int most, int version) =>
            Version == version && Most == most && Height == natural.Height && Edge == natural.Edge && Up == natural.Up;

        public void Reset()
        {
            if (Len > 0)
            {
                Array.Clear(Flights, 0, Len);
                Array.Clear(Known, 0, Len);
                Len = 0;
            }
        }
    }

    private sealed class PricedScratch : RoadNetworkGenerator.GenerationScratch
    {
        private readonly Stack<FastPricedCache> m_free = new();
        internal readonly List<float> Headings = new(8);
        internal readonly List<StairPieceKind> Kinds = new(8);
        private int m_asked;
        private int m_counterGen = s_pricedCounterGen;
        [ThreadStatic] private static PricedScratch? t_mine;

        internal static PricedScratch Mine() => t_mine is { Released: false } mine ? mine : t_mine = new PricedScratch();

        internal static FastPricedCache RentFast()
        {
            var stack = Mine().m_free;
            return stack.Count > 0 ? stack.Pop() : new FastPricedCache();
        }

        internal static void ReturnFast(FastPricedCache cache)
        {
            cache.Reset();
            var stack = Mine().m_free;
            if (stack.Count < 8) stack.Push(cache);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal static void RecordAsked()
        {
            PricedScratch mine = Mine();
            int gen = s_pricedCounterGen;
            if (mine.m_counterGen != gen) { mine.m_asked = 0; mine.m_counterGen = gen; }
            if (++mine.m_asked >= 4096) mine.FlushCounters();
        }

        internal override void FlushCounters()
        {
            if (m_asked == 0) return;
            int gen = s_pricedCounterGen;
            if (m_counterGen != gen) { m_asked = 0; m_counterGen = gen; return; }
            DevBuild.Count(ref PricedAsked, m_asked);
            m_asked = 0;
        }

        internal override void Clear() { m_free.Clear(); m_asked = 0; }
    }

    private static int s_pricedCounterGen;
    internal static void ResetPricedCounters() => System.Threading.Interlocked.Increment(ref s_pricedCounterGen);

    /// <summary>Meets <paramref name="crossing"/>'s ends on this thread until disposed (<see cref="t_endSite"/>), for good where
    /// <paramref name="commit"/> (<see cref="SiteScope.Commit"/>).</summary>
    private static IDisposable EndSite(RoadCrossing crossing, WorldGenerator world, bool commit = false) => new SiteScope(crossing, world, commit);

    /// <summary>A short end's way of <paramref name="steps"/> steps off <paramref name="natural"/> of <paramref name="crossing"/> (under 0 up,
    /// as <see cref="End.Steps"/>) as the site scope meets it (<see cref="t_endSite"/>): at commit its flight laid
    /// (<see cref="ShortFlightOf"/>), in the search priced (<see cref="Priced"/>). Null where it is refused.</summary>
    private static DeckFlight? WayOf(SiteScope site, End natural, int steps, RoadCrossing crossing, Func<Vector2, float> ground, int most, RoadRules rules)
    {
        // The search's price is the one owner's (Priced): its site memo asked and kept there, once.
        StairKit kit;
        if (ReferenceEquals(crossing, site.Crossing)) kit = site.PrimaryKit ??= FlightKit(crossing, site.World, rules);
        else if (!site.Kits.TryGetValue(crossing, out kit!)) site.Kits[crossing] = kit = FlightKit(crossing, site.World, rules);
        return site.Commit ? ShortFlightOf(site, natural, steps, crossing, kit, ground, most, rules) : Priced(natural, steps, crossing, site.World, kit, most, rules, site);
    }

    /// <summary>A short end's flight for the way of <paramref name="steps"/> steps off <paramref name="natural"/> of
    /// <paramref name="crossing"/> (<see cref="ShortFlight"/>; under 0 up, as <see cref="End.Steps"/>), laid at commit (only the
    /// chosen crossing, solved whole) once while the site scope stands (<see cref="t_endSite"/>), with the bodies its walk keeps out
    /// of (StairKeepOut.ForWalk): only the parts reaching the walk it lays (<see cref="WalkRegion"/>: its walk meets no other), up the
    /// room beyond its top too (StairKeepOut.BeyondReach), none (StairKeepOut.None) where none does. Down, the room beyond its foot is
    /// asked of those parts alone: a body past its walk is not seen there;
    /// its own structure as solved (StairKeepOut.OfStructure). Refused where it is not laid (reject, never protect). Where the search's
    /// price (<see cref="Priced"/>) said otherwise it is counted (<see cref="PricedRefusedAtCommit"/>, <see cref="RefusedPricedLaid"/>)
    /// and said (the [E1MODEL] line).</summary>
    private static DeckFlight? ShortFlightOf(SiteScope site, End natural, int steps, RoadCrossing crossing, StairKit kit, Func<Vector2, float> ground, int most, RoadRules rules)
    {
        var key = (natural.Edge, natural.Up, natural.Height, steps, most);
        if (site.Flights.TryGetValue(key, out DeckFlight? had)) return had;
        StairKeepOut bodiesOf(StairPlan plan)
        {
            var walk = WalkRegion(new[] { plan }, steps <= 0 ? StairKeepOut.BeyondReach : 0f);
            return StairKeepOut.ForWalk(site.World, crossing, natural, walk, out _, rules, once: true) ?? StairKeepOut.None;
        }
        var way = new End(natural.Edge, natural.Up, natural.Height, steps);
        DeckFlight? flight = ShortFlight(natural, way, kit, site.World, bodiesOf, ground, most, out string stage, rules);
        // Log only: what the search's price said of this way.
        bool priced = Priced(natural, steps, crossing, site.World, kit, most, rules, site) != null;
        if (priced != (flight != null))
        {
            DevBuild.Count(ref priced ? ref PricedRefusedAtCommit : ref RefusedPricedLaid);
            if (DevBuild.RoadsLog)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(FormattableString.Invariant(
                    $"[E1MODEL] {(steps < 0 ? "up" : "down")} {Math.Abs(steps)} off ({natural.Edge.x:F1}, {natural.Edge.y:F1}) deck {natural.Height:F2}: search price {(priced ? "met" : "refused")}, commit {(flight != null ? "laid" : "refused: " + stage)}"));
        }
        site.Flights[key] = flight;
        return flight;
    }

    /// <summary>Log only (the [VEND] summary): short ends' ways judged at commit where the search's price said otherwise: priced
    /// but refused when laid (its flight not reached, off the deck, blocked, cut past the cap or past the most), and refused priced
    /// but laid.</summary>
    internal static int PricedRefusedAtCommit, RefusedPricedLaid;

    /// <summary>
    /// A short end's way of <paramref name="steps"/> steps (under 0 up) priced in the road search (as a staircase's supports
    /// are: priced in the search, laid at commit). It asks what the commit asks (<see cref="ShortFlight"/>:
    /// the same straight flight, <see cref="Laid"/>'s checks, reached, on the deck, out of water, every location and kept ground,
    /// no cut past the cap, within <paramref name="most"/>), its bodies the deck's model alone (StairKeepOut.DeckModel, through the
    /// end's joint: <see cref="StairKeepOut.Leaving"/>) where the commit's are the structure solved and
    /// the network's (<see cref="ShortFlightOf"/>). No structure is built, and the flight laid for it is not kept: the way holds its
    /// foot (<see cref="DeckFlight.Priced"/>). Each end and way priced once for the network as it stands (<see cref="IslandMemos.Priced"/>, keyed
    /// by every input it reads), and once per site (<paramref name="site"/>, the end site's own memo of it). Null where refused.
    /// </summary>
    internal static DeckFlight? Priced(End natural, int steps, RoadCrossing crossing, WorldGenerator world, StairKit kit, int most, RoadRules rules, SiteScope? site = null)
    {
        PricedScratch.RecordAsked();
        int groundGen = RoadStairRuns.GroundGeneration;
        bool useFast = site != null && !site.Commit && ReferenceEquals(crossing, site.Crossing) && most >= 0 && most <= 32 && Math.Abs(steps) <= most;
        var siteKey = (natural.Edge, natural.Up, natural.Height, steps, most, groundGen);
        if (site != null)
        {
            if (useFast && site.TryGetFastPriced(natural, steps, most, groundGen, out DeckFlight? fastHad)) return fastHad;
            if (!useFast && site.Priced.TryGetValue(siteKey, out DeckFlight? had)) return had;
        }
        StairKeepOut? model = null;
        if (site == null) model = StairKeepOut.Leaving(StairKeepOut.DeckModel(crossing, world, rules), natural);
        else if (!site.TryGetPrimaryModel(crossing, natural.Edge, out model) && !site.Models.TryGetValue((crossing, natural.Edge), out model))
        {
            model = StairKeepOut.Leaving(StairKeepOut.DeckModel(crossing, world, rules), natural);
            site.SetPrimaryModel(crossing, natural.Edge, model);
        }
        var key = new PricedKey(natural, steps, most, kit, model, world, groundGen, NetworkCutoff.PlanningStampButKeepOuts,
            rules.ShapedLimit, rules.GradeCap, StairLayout.EndGuardReach, StairLayout.CutFlight);
        IslandMemos memos = IslandMemos.For(world, rules);
        var kept = memos.Priced;
        if (!kept.TryGet(key, out PricedWay way) || way.Line != null && !way.Line.Unchanged())
        {
            way = PriceRead(memos, natural, steps, world, kit, model, most, rules);
            // This search's own: one kept meanwhile may be of a search led round other spots.
            if (way.Line != null) kept.Set(key, way);
            else way = kept.Add(key, way);
        }
        else RoadLocationProtection.LineRead.Taken(way.Line);
        DeckFlight? flight = way.Refusal != null ? null
            : new DeckFlight(way.Foot, way.FootUp, way.FootHeight, s_pricedPlan, kit, steps < 0, priced: true) { Short = way.Short, LowEdge = way.LowEdge };
        if (site != null)
        {
            if (useFast) site.StoreFastPriced(natural, steps, most, groundGen, flight);
            else site.Priced[siteKey] = flight;
        }
        return flight;
    }

    /// <summary><see cref="PriceOf"/>, with what it read of the keep-outs where <paramref name="memos"/> keep that.</summary>
    private static PricedWay PriceRead(IslandMemos memos, End natural, int steps, WorldGenerator world, StairKit kit, StairKeepOut? model, int most, RoadRules rules)
    {
        PricedWay way = RoadLocationProtection.LineRead.Reading(memos.ReadsKeepOuts, () => PriceOf(natural, steps, world, kit, model, most, rules), out RoadLocationProtection.LineRead? line) with { Line = line };
#if ROADS_TESTS
        PricedForTests?.Invoke();
#endif
        return way;
    }

#if ROADS_TESTS
    /// <summary>Runs as a way is priced and not kept yet: what another search does meanwhile.</summary>
    internal static Action? PricedForTests;
#endif

    /// <summary>A priced way's verdict (<see cref="Priced"/>): the stage its flight was refused at (<see cref="Laid"/>'s, or past the
    /// most), or null with where the road meets it.</summary>
    internal readonly record struct PricedWay(string? Refusal, Vector2 Foot, Vector2 FootUp, float FootHeight, bool LowEdge, int Short, RoadLocationProtection.LineRead? Line = null);

    /// <summary><see cref="Priced"/>'s verdict worked out fresh from every input it reads (<see cref="IslandMemos.Priced"/>'s key): the flight
    /// <see cref="ShortFlight"/> lays, against <paramref name="model"/> alone: where there is none, against no bodies
    /// (StairKeepOut.None), never the keep-out a staircase's walk falls back to (RoadStairRuns.Blocked: StairKeepOut.ForRoadStairs,
    /// the decks of the road this thread is planning, StairKeepOut.RoadCrossings), which no key here holds: the same way was priced
    /// open asked outside a road and blocked by its own deck's posts asked inside one, and a crossing's gates kept either.</summary>
    internal static PricedWay PriceOf(End natural, int steps, WorldGenerator world, StairKit kit, StairKeepOut? model, int most, RoadRules rules)
    {
        DevBuild.Count(ref PricedFresh);
        var way = new End(natural.Edge, natural.Up, natural.Height, steps);
        StairKeepOut bodies = model ?? StairKeepOut.None;
        DeckFlight? flight = ShortFlight(natural, way, kit, world, _ => bodies, null, most, out string stage, rules, priced: true);
        return flight == null ? new PricedWay(stage, default, default, 0f, false, 0)
            : new PricedWay(null, flight.Foot, flight.FootUp, flight.FootHeight, flight.LowEdge, flight.Short);
    }

    /// <summary>Key for <see cref="IslandMemos.Priced"/>: every input <see cref="PriceOf"/> reads (none of which depends on stored roads).
    /// A custom value-type key avoids Mono <see cref="ValueTuple"/> comparison overhead.</summary>
    internal readonly struct PricedKey : IEquatable<PricedKey>
    {
        public readonly int Ex, Ey, Ux, Uy, H, Steps, Most, GroundGen, ShapedLimit, GradeCap, GuardReach;
        public readonly bool CutFlight;
        public readonly StairKit Kit;
        public readonly StairKeepOut? Model;
        public readonly WorldGenerator World;
        public readonly object Cutoff;
        private readonly int m_hash;

        public PricedKey(End natural, int steps, int most, StairKit kit, StairKeepOut? model, WorldGenerator world,
            int groundGen, object cutoff, float shapedLimit, float gradeCap, float guardReach, bool cutFlight)
        {
            Ex = TerrainFingerprint.Bits(natural.Edge.x);
            Ey = TerrainFingerprint.Bits(natural.Edge.y);
            Ux = TerrainFingerprint.Bits(natural.Up.x);
            Uy = TerrainFingerprint.Bits(natural.Up.y);
            H = TerrainFingerprint.Bits(natural.Height);
            Steps = steps;
            Most = most;
            GroundGen = groundGen;
            ShapedLimit = TerrainFingerprint.Bits(shapedLimit);
            GradeCap = TerrainFingerprint.Bits(gradeCap);
            GuardReach = TerrainFingerprint.Bits(guardReach);
            CutFlight = cutFlight;
            Kit = kit;
            Model = model;
            World = world;
            Cutoff = cutoff;
            unchecked
            {
                int h = Ex;
                h = h * 397 ^ Ey;
                h = h * 397 ^ Ux;
                h = h * 397 ^ Uy;
                h = h * 397 ^ H;
                h = h * 397 ^ Steps;
                h = h * 397 ^ Most;
                h = h * 397 ^ GroundGen;
                h = h * 397 ^ GradeCap;
                h = h * 397 ^ System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(kit);
                h = h * 397 ^ (model != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(model) : 0);
                m_hash = h;
            }
        }

        public bool Equals(PricedKey o) =>
            m_hash == o.m_hash && Ex == o.Ex && Ey == o.Ey && Ux == o.Ux && Uy == o.Uy && H == o.H
            && Steps == o.Steps && Most == o.Most && GroundGen == o.GroundGen
            && ShapedLimit == o.ShapedLimit && GradeCap == o.GradeCap && GuardReach == o.GuardReach && CutFlight == o.CutFlight
            && ReferenceEquals(Kit, o.Kit) && ReferenceEquals(Model, o.Model) && ReferenceEquals(World, o.World)
            && ReferenceEquals(Cutoff, o.Cutoff);

        public override bool Equals(object? obj) => obj is PricedKey o && Equals(o);
        public override int GetHashCode() => m_hash;
    }

    /// <summary>The empty plan every priced way's flight holds (<see cref="DeckFlight.Priced"/>): never laid.</summary>
    private static readonly StairPlan s_pricedPlan = new();
    /// <summary>Sentinel plan marking a search-time straight-flight candidate whose exact geometry (<see cref="StraightFlightCandidate"/>)
    /// has not yet been verified through <see cref="Priced"/>; verified lazily only once a way passes Approach, Lands, and beats the best of its kind.</summary>
    private static readonly StairPlan s_unverifiedPlan = new();

    internal static bool IsUnverifiedFlight(End end) => ReferenceEquals(end.Flight?.Plan, s_unverifiedPlan);

    /// <summary>Exact straight-flight geometry (<see cref="ShortFlight"/>) for a search-time priced way before verifying
    /// through <see cref="Priced"/>: identical <see cref="DeckFlight.Foot"/>, <see cref="DeckFlight.FootUp"/>,
    /// <see cref="DeckFlight.FootHeight"/>, <see cref="DeckFlight.Short"/>, <see cref="DeckFlight.Climbs"/>, and
    /// <see cref="DeckFlight.LowEdge"/>.</summary>
    private static End StraightFlightCandidate(End natural, int steps)
    {
        bool climbs = steps < 0;
        int n = Math.Abs(steps);
        float heading = StairLayout.SnapHeading(StairLayout.Bearing(natural.Edge, natural.Edge + (climbs ? -natural.Up : natural.Up)));
        Vector2 fwd = StairLayout.Forward(heading);
        Vector2 foot;
        float footHeight;
        if (climbs)
        {
            foot = natural.Edge;
            footHeight = natural.Height;
            int total = n + RoadStairRuns.TopLandings;
            for (int k = 0; k < total; k++)
            {
                foot += fwd * StairLayout.PieceRun;
                if (k < n) footHeight += StairLayout.PieceRise;
            }
        }
        else
        {
            foot = natural.Edge - fwd * (n * StairLayout.PieceRun);
            footHeight = natural.Height - n * StairLayout.PieceRise;
        }
        var cand = new DeckFlight(foot, climbs ? -fwd : fwd, footHeight, s_unverifiedPlan, StairKit.Stone, climbs, priced: true) { Short = n };
        return new End(natural.Edge, natural.Up, natural.Height, 0, flight: cand);
    }

    /// <summary>Search-time lazy version of <see cref="TryAsFlight"/>: returns cached <see cref="Priced"/> verdicts immediately,
    /// and otherwise returns an exact <see cref="StraightFlightCandidate"/> so <see cref="ShortFlight"/> only runs if the way
    /// passes Approach, Lands, and beats the current best of its kind.</summary>
    private static bool TryAsFlightLazy(SiteScope site, End natural, End end, Func<Vector2, float> ground, int most, RoadRules rules, out End resolved)
    {
        if (site.Commit) return TryAsFlight(site, natural, end, ground, most, rules, out resolved);
        int steps = end.Flight is { Priced: true } ? end.WaySteps : end.Flight != null ? 0 : end.Steps;
        if (steps == 0 || (end.Flight is { Priced: true } && !IsUnverifiedFlight(end))) { resolved = end; return true; }
        if (most >= 0 && most <= 32 && Math.Abs(steps) <= most)
        {
            if (site.TryGetFastPriced(natural, steps, most, RoadStairRuns.GroundGeneration, out DeckFlight? fastHad))
            {
                if (fastHad == null) { resolved = default; return false; }
                resolved = new End(natural.Edge, natural.Up, natural.Height, 0, flight: fastHad);
                return true;
            }
            resolved = StraightFlightCandidate(natural, steps);
            return true;
        }
        return TryAsFlight(site, natural, end, ground, most, rules, out resolved);
    }

    /// <summary>Log only (the [VEND] summary): ways priced in the search (<see cref="Priced"/>), worked out afresh, and refused:
    /// not reached, off the deck, blocked (in water, a location, kept ground or the deck's model), cut past the cap, past the most.</summary>
    internal static int PricedAsked, PricedFresh, PricedNotReached, PricedOffTheDeck, PricedBlocked, PricedOverCap, PricedPastMost;

    /// <summary>
    /// One owner for an end's steps, up and down: an end's ways of steps, up (<see cref="End.Climbs"/>, a deck sunk under the road) or down, are met by the one deck flight
    /// route, as an end past its end stairs is (<see cref="Flight"/>): each way of n steps becomes the flight off the deck's end row
    /// (<see cref="ShortFlight"/>), joined as a staircase (its cuts, clearing, railing, burial, finish and finished read the staircase
    /// owners'), priced and paired as the way of steps it stands for (<see cref="End.WaySteps"/>). A way whose flight is not laid
    /// (<see cref="Laid"/>) or whose climb leaves its structure's <paramref name="most"/> is dropped. Flush stands as it is. Where no
    /// crossing is being met on this thread (<see cref="t_endSite"/>), the ways stand as they are. A wooden kit's ways
    /// are flights in its own stair kit (<see cref="FlightKit"/>), as every crossing's.
    /// </summary>
    /// <summary>Converts one way's steps to its deck flight through <see cref="WayOf"/> where needed; false when its flight is refused.</summary>
    private static bool TryAsFlight(SiteScope site, End natural, End end, Func<Vector2, float> ground, int most, RoadRules rules, out End resolved)
    {
        // A way priced in the search is laid at commit (or verified lazily once it lands).
        int steps = end.Flight is { Priced: true } ? end.WaySteps : end.Flight != null ? 0 : end.Steps;
        if (steps == 0 || (end.Flight is { Priced: true } && !site.Commit && !IsUnverifiedFlight(end))) { resolved = end; return true; }
        if (WayOf(site, natural, steps, site.Crossing, ground, most, rules) is DeckFlight flight)
        {
            resolved = new End(natural.Edge, natural.Up, natural.Height, 0, flight: flight);
            return true;
        }
        resolved = default;
        return false;
    }

    private static List<(End end, bool pad)> AsFlights(List<(End end, bool pad)> ways, End natural, Func<Vector2, float> ground, int most, RoadRules rules)
    {
        if (t_endSite is not SiteScope site || !natural.IsStructure) return ways;
        List<(End end, bool pad)>? flown = null;
        for (int w = 0; w < ways.Count; w++)
        {
            var (end, pad) = ways[w];
            if (!TryAsFlight(site, natural, end, ground, most, rules, out End resolved))
            {
                flown ??= ways.GetRange(0, w);
                continue;
            }
            if (resolved.Flight != end.Flight) flown ??= ways.GetRange(0, w);
            flown?.Add((resolved, pad));
        }
        return flown ?? ways;
    }

    /// <summary>
    /// A short end's way of steps (<paramref name="way"/>), up or down (<see cref="End.Climbs"/>, the direction a parameter), as the one
    /// deck flight route meets it (<see cref="AsFlights"/>): a deck flight the deck's width (BridgeLayout.EndStairsWidth) in the crossing's
    /// flight kit (<see cref="FlightKit"/>: kit-blind geometry, every kit's stair a run of 2 m and a rise of a metre), laid and finished as
    /// every deck flight is (<see cref="Laid"/>), standing for the steps its climb between the deck and where the road meets it takes
    /// (<see cref="DeckFlight.Short"/>, 1 to <paramref name="most"/>); null where it is not laid or its climb leaves that band.
    /// Up: the way's steps straight up off the deck's end edge to its top (<see cref="End.Meet"/>, the joint they reach, the height the
    /// way's road lands at, not the ground's there, which a search climbs to) and the top floors a road staircase's top is laid with.
    /// Down: the way's steps straight down off the deck's end edge, its top stair's high edge the deck's edge at the deck's surface (as
    /// RoadStairRuns.DeckFlight's first stair down carries straight on off it), laid as the climb from its foot a flight searched down is
    /// (StairLayout.LayFlight's down: its foot sunk as a road staircase's, StairLayout.BuildDown's), the road meeting its foot.
    /// </summary>
    private static DeckFlight? ShortFlight(End natural, End way, StairKit kit, WorldGenerator world, Func<StairPlan, StairKeepOut?> bodiesOf,
        Func<Vector2, float>? ground, int most, out string stage, RoadRules rules, bool priced = false)
    {
        bool climbs = way.Climbs;
        // The flight's heading as it climbs: off the deck up, onto it down.
        float heading = StairLayout.SnapHeading(StairLayout.Bearing(natural.Edge, natural.Edge + (climbs ? -natural.Up : natural.Up)));
        long started = DevBuild.Began;
        int n = way.StepCount;
        PricedScratch scratch = PricedScratch.Mine();
        List<float> headings = scratch.Headings;
        List<StairPieceKind> kinds = scratch.Kinds;
        headings.Clear();
        kinds.Clear();
        Func<float, float, float> latticeGround = RoadStairRuns.PlanningGround(world);
        // ShortFlight never reads plan.MaxFloat, so skipMark avoids StairSupport.Choose on every piece.
        // In priced verdict-only mode with no active zone cutoff, defer AddCuts/GuardEnds until BoundedClear cannot rule out
        // ShapedLimit or BeyondMet actually needs cuts.
        bool deferCuts = priced && !NetworkCutoff.AvoidsAny;
        StairPlan plan;
        if (climbs)
        {
            // The way's n stairs straight off the deck's edge, its first's back edge there at the deck's surface (as a flight up off the
            // row sets off, StairLayout.Build's after), then the top floors a road staircase's top is laid with (RoadStairRuns.TopLandings),
            // emitted by the one staircase emitter (StairLayout.LayFlight: its pieces, cuts and end guards as a searched layout's).
            for (int k = 0; k < n + RoadStairRuns.TopLandings; k++) { headings.Add(heading); kinds.Add(k < n ? StairPieceKind.Stair : StairPieceKind.Landing); }
            plan = StairLayout.LayFlight(natural.Edge, natural.Height, headings, kit, latticeGround, kinds, BridgeLayout.EndStairsWidth, skipMark: true, skipCuts: deferCuts);
        }
        else
        {
            // The way's n stairs from their foot, n runs out along the flight's line and n rises under the deck, up to the deck's edge.
            for (int k = 0; k < n; k++) { headings.Add(heading); kinds.Add(StairPieceKind.Stair); }
            Vector2 foot = natural.Edge - StairLayout.Forward(heading) * (n * StairLayout.PieceRun);
            plan = StairLayout.LayFlight(foot, natural.Height - n * StairLayout.PieceRise, headings, kit, latticeGround,
                kinds, BridgeLayout.EndStairsWidth, down: true, skipMark: true, skipCuts: deferCuts);
        }
        if (!priced) { DevBuild.Count(ref ShortFlightTicks, DevBuild.Began - started); DevBuild.Count(ref ShortFlightsSearched); }
        StairKeepOut? bodies = bodiesOf(plan);
        if (deferCuts && plan.Reached && (climbs ? !plan.Reversed : plan.Reversed && plan.Foot.HasValue) && OnTheDeck(plan, natural))
        {
            if (StairLayout.StraightFlightMayExceedCutCap(plan, kit, latticeGround, rules.ShapedLimit)
                || (bodies != null && bodies.MayMeetBeyond(plan, rules)))
            {
                StairLayout.EmitFlightCuts(plan, kit, latticeGround);
            }
        }
        DeckFlight? flight = Laid(natural, plan, climbs, kit, world, bodies, ground, out stage, out _, rules, verdictOnly: true, straight: true);
        if (flight == null) { CountShort(stage, priced); return null; }
        int steps = StairLayout.WholeStairs(flight.FootHeight - natural.Height, StairLayout.RiseRounding.Nearest) * (climbs ? 1 : -1);
        if (steps < 1 || steps > most) { stage = PastMost; DevBuild.Count(ref priced ? ref PricedPastMost : ref ShortFlightsPastMost); return null; }
        if (!priced) DevBuild.Count(ref ShortFlightsLaid);
        flight.Short = steps;
        return flight;
    }

    [System.Diagnostics.Conditional(DevBuild.Symbol)]
    private static void CountShort(string stage, bool priced) => DevBuild.Count(ref priced
        ? ref stage == NotReached ? ref PricedNotReached : ref stage == OffTheDeck ? ref PricedOffTheDeck : ref stage == BlockedStage ? ref PricedBlocked : ref PricedOverCap
        : ref stage == NotReached ? ref ShortFlightsNotReached : ref stage == OffTheDeck ? ref ShortFlightsOffTheDeck : ref stage == BlockedStage ? ref ShortFlightsBlocked : ref ShortFlightsOverCap);

    /// <summary>Log only (the [VEND] summary): short ends' ways up and down laid as deck flights (<see cref="ShortFlight"/>): searched, laid and
    /// taken, not reached, off the deck, blocked, cut past the cap, and laid but climbing past the structure's most (or under a step);
    /// the searches' time summed over threads (stopwatch ticks).</summary>
    internal static int ShortFlightsSearched, ShortFlightsLaid, ShortFlightsNotReached, ShortFlightsOffTheDeck, ShortFlightsBlocked, ShortFlightsOverCap, ShortFlightsPastMost;
    internal static long ShortFlightTicks;

    /// <summary>What a flight laid off a deck stands in, as the road asks of every staircase it lays (RoadStairRuns.Usable's
    /// RoadStairRuns.Blocked, with the same ground): its walked line out of water and of every location's footprint
    /// (RoadStairRuns.WalkedPieceBlocked), its bodies and cuts out of every location and every zone the network goes round
    /// (NetworkGround.StructureRefusal); null where it stands in none. A flight's own road's location is no exemption, as for
    /// any road staircase. Its walk out of <paramref name="keepOut"/>'s bodies too (StairKeepOut.ForFlight).
    /// <paramref name="ground"/>: the ground its walked line stands on where it is not the ground before roads (a flight down's foot on
    /// its road, <see cref="Laid"/>).</summary>
    /// <param name="verdictOnly">Whether only blocked or not is read (RoadStairRuns.Blocked's).</param>
    internal static string? FlightBlocked(StairPlan plan, WorldGenerator world, RoadRules rules, StairKeepOut? keepOut = null, Func<float, float, float>? ground = null,
        bool verdictOnly = false, bool straight = false) =>
        RoadStairRuns.Blocked(plan, world, out _, rules, ground: ground ?? RoadStairRuns.PlanningGround(world), keepOut: keepOut,
            verdictOnly: verdictOnly, straight: straight) is var hit && hit != "" ? hit : null;

    /// <summary>Whether <paramref name="plan"/> meets the deck at <paramref name="natural"/> as one piece of it: across the
    /// deck's end edge, each of the flight's lanes (BridgeLayout.EndStairsWidth, a piece's run each) has its walked piece there
    /// (its middle within a hand's breadth of a piece's middle off the edge, StepCentre and the lane), level with the deck at
    /// the edge within a step (StairLayout.StepUp): a stair down whose high edge is the deck's edge, a stair up whose low edge
    /// is, or a floor at the deck's surface.</summary>
    internal static bool OnTheDeck(StairPlan plan, End natural)
    {
        Vector2 first = StepCentre(natural.Edge, natural.Up, 0), across = new(-natural.Up.y, natural.Up.x);
        StairKit kit = StairKit.Of(plan.Kit);
        int lanes = StairLayout.Lanes(BridgeLayout.EndStairsWidth);
        for (int lane = 0; lane < lanes; lane++)
        {
            Vector2 centre = first + across * ((lane - (lanes - 1) * 0.5f) * StairLayout.PieceRun);
            bool met = false;
            foreach (StairPiece p in plan.Pieces)
            {
                if (p.Kind is not (StairPieceKind.Stair or StairPieceKind.Landing)) continue;
                if (Vector2.Distance(new Vector2(p.Position.x, p.Position.z), centre) > TopReach) continue;
                float y = p.Position.y;
                met = p.Kind == StairPieceKind.Landing
                    ? StairLayout.Walkable(y + kit.FloorTop, natural.Height)
                    : StairLayout.Walkable(y + StairLayout.PieceRise, natural.Height) || StairLayout.Walkable(y, natural.Height);
                if (met) break;
            }
            if (!met) return false;
        }
        return true;
    }

    /// <summary>Where the walks of <paramref name="plans"/> stand (x0, z0, x1, z1): every walking box they were laid with
    /// (StairPlan.Clearances, what a keep-out meets, StairKeepOut.FirstMet), each to the circle its corners turn in, and
    /// <paramref name="beyond"/> round them all. A bound from the layouts themselves, not a rule: a body outside it meets none of the
    /// walks. Round nothing where there is none.</summary>
    internal static (float, float, float, float) WalkRegion(IEnumerable<StairPlan> plans, float beyond = 0f)
    {
        float x0 = float.PositiveInfinity, z0 = float.PositiveInfinity, x1 = float.NegativeInfinity, z1 = float.NegativeInfinity;
        foreach (StairPlan plan in plans)
        foreach (StairClearance box in plan.Clearances)
        {
            float r = Mathf.Sqrt(box.Half.x * box.Half.x + box.Half.z * box.Half.z);
            x0 = Mathf.Min(x0, box.Centre.x - r); x1 = Mathf.Max(x1, box.Centre.x + r);
            z0 = Mathf.Min(z0, box.Centre.z - r); z1 = Mathf.Max(z1, box.Centre.z + r);
        }
        return (x0 - beyond, z0 - beyond, x1 + beyond, z1 + beyond);
    }

    private sealed class CutCellComparer : IEqualityComparer<(int, int)>
    {
        public static readonly CutCellComparer Instance = new();
        public bool Equals((int, int) a, (int, int) b) => a.Item1 == b.Item1 && a.Item2 == b.Item2;
        public int GetHashCode((int, int) k) => unchecked((k.Item1 * 397) ^ k.Item2);
    }

    private sealed class CutVolumeScratch : RoadNetworkGenerator.GenerationScratch
    {
        public readonly Dictionary<(int, int), float> Deepest = new(CutCellComparer.Instance);
        internal override void Clear() => Deepest.Clear();
    }

    [ThreadStatic] private static CutVolumeScratch? t_cutVolumeScratch;

    private static Dictionary<(int, int), float> CutVolumeMap()
    {
        CutVolumeScratch? s = t_cutVolumeScratch;
        if (s == null || s.Released) t_cutVolumeScratch = s = new CutVolumeScratch();
        s.Deepest.Clear();
        return s.Deepest;
    }

    /// <summary>The ground a plan's cuts take away: each cut point's depth under the ground before roads over the square its
    /// spacing gives it (StairLayout.CutSpacing), the deepest of the points within a spacing of one another counted once.</summary>
    internal static float CutVolumeOf(StairPlan plan, Func<Vector2, float> ground) => CutVolumeOf(plan.Cuts, ground);

    internal static float CutVolumeOf(List<Vector3> cuts, Func<Vector2, float> ground)
    {
        if (cuts.Count == 0) return 0f;
        Dictionary<(int, int), float> deepest = CutVolumeMap();
        float cell = StairLayout.CutSpacing;
        for (int i = 0; i < cuts.Count; i++)
        {
            Vector3 c = cuts[i];
            float depth = ground(new Vector2(c.x, c.z)) - c.y;
            if (depth <= 0f) continue;
            var key = (Mathf.FloorToInt(c.x / cell), Mathf.FloorToInt(c.z / cell));
            if (!deepest.TryGetValue(key, out float d) || depth > d) deepest[key] = depth;
        }
        float volume = 0f;
        foreach (float d in deepest.Values) volume += d * cell * cell;
        deepest.Clear();
        return volume;
    }

    /// <summary><see cref="CutVolumeOf(StairPlan, Func{Vector2, float})"/> of <paramref name="cuts"/> alone (a top's lip cuts,
    /// RoadStairRuns.LipCuts).</summary>
    internal static float CutVolumeOf(IEnumerable<Vector3> cuts, Func<Vector2, float> ground)
    {
        if (cuts is List<Vector3> list) return CutVolumeOf(list, ground);
        Dictionary<(int, int), float> deepest = CutVolumeMap();
        float cell = StairLayout.CutSpacing;
        foreach (Vector3 c in cuts)
        {
            float depth = ground(new Vector2(c.x, c.z)) - c.y;
            if (depth <= 0f) continue;
            var key = (Mathf.FloorToInt(c.x / cell), Mathf.FloorToInt(c.z / cell));
            if (!deepest.TryGetValue(key, out float d) || depth > d) deepest[key] = depth;
        }
        float volume = 0f;
        foreach (float d in deepest.Values) volume += d * cell * cell;
        deepest.Clear();
        return volume;
    }

    /// <summary>How far a flight's piece at the deck's edge may lie off where the edge puts it (<see cref="OnTheDeck"/>): a
    /// hand's breadth (a check, not a tolerance on any walk).</summary>
    private const float TopReach = 0.1f;
}
