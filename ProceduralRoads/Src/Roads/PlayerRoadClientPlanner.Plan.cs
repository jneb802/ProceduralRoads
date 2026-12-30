using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Lifecycle state of the client-side Hoe Road Surveyor planner.</summary>
public enum ClientPlanState
{
    Idle = 0,
    RequestingSnapshot = 1,
    Planning = 2,
    Ready = 3,
    Refused = 4,
    Submitting = 5,
    Committed = 6,
}

/// <summary>Visual kind of a 3D floating preview dot above a planned player road.</summary>
public enum PreviewDotKind : byte
{
    Standard = 0,
    HeavyEarthwork = 1,
    Bridge = 2,
    Stair = 3,
    Refused = 4,
}

/// <summary>What a dot of the route hovers over: the ground, a bridge's deck, a staircase, or a staircase's corner point, where a flight
/// starts or ends or its way turns by the line's own shape (<see cref="StairWalkLine"/>).</summary>
public enum PreviewDotStand : byte { Ground, Deck, Stairs, StairCorner }

/// <summary>One floating luminous preview marker along the planned road route.</summary>
/// <param name="Apart">The road does not run to it from the dot before: another road lies between, or dots left out.</param>
/// <param name="Along">The metres of the road up to it, as its length is measured (<see cref="PlayerRoadCost.MeasureRouteLength"/>).</param>
public readonly record struct PreviewDot(Vector3 Position, PreviewDotKind Kind, bool IsLiveTail = false, bool Apart = false, PreviewDotStand Stand = PreviewDotStand.Ground,
    float Along = 0f);

/// <summary>How a player's road is searched. <see cref="Quick"/> first; where that finds none, <see cref="Full"/>: far, and with a generated
/// road's effort on its staircases, several ways at once, the first road found taken; and, on the threads those ways leave, the same ways on
/// a finer grid (<see cref="PlayerRoadClientPlanner.CloserCell"/>). A road found there first is given at once, and the others go on
/// as <see cref="Better"/> does, those on the network's own grid till one has a road.
/// <see cref="Better"/>: for a while, a road better than the one shown (PlayerRoadCost.IsBetter): every way goes on until it has a road or none,
/// and the best of those found is taken, not the first.</summary>
public enum PlayerRoadTry { Quick, Full, Better }

public static partial class PlayerRoadClientPlanner
{
    /// <summary>Steps of a quick road search.</summary>
    public const int ClientSearchBudget = 12_000;

    /// <summary>Steps of a search with full effort: twice a generated road's, more than one that finds a road takes. A search that goes on over a
    /// whole continent finds none, and holds more memory with each step.</summary>
    internal const int FullSearchBudget = 2 * RoadConstants.PathfindingMaxIterations;

    /// <summary>Steps of the search that goes on from a road found before. The next bit of a road takes a few; one that takes this many
    /// has water or a face in its way, and the road is searched afresh without keeping the player waiting.</summary>
    internal const int OnwardSearchBudget = 1_000;

    /// <summary>The player's aim rests once it has stayed within <see cref="RestMoveMeters"/> for <see cref="RestSeconds"/>: a road shown
    /// that was planned <see cref="RestOffMeters"/> or more off it is planned again to that very spot.</summary>
    internal const float RestMoveMeters = 0.3f, RestSeconds = 0.4f, RestOffMeters = 0.6f;

    /// <summary>Whether a survey is planned again as the roads there are turn to others: one with stakes, one with a road to the player's aim, and one refused there, for which there may be roads now.</summary>
    internal static bool PlansOnAnotherNetwork(int stakes, bool liveTail, ClientPlanState state, bool aims) =>
        stakes > 0 || liveTail || state == ClientPlanState.Refused && aims;

    /// <summary>Whether the road shown is planned again to where the aim rests: <paramref name="off"/> metres from where it was planned to,
    /// <paramref name="rested"/> seconds. Never while a search runs, nor for want of a road, which is searched for already.</summary>
    internal static bool PlansWhereItRests(float off, float rested, bool searching, bool roadShown) =>
        roadShown && !searching && rested >= RestSeconds && off >= RestOffMeters;

    /// <summary>Whether other settings, or Free Build turned on or off, have an open survey planned again: one with stakes or a road shown, and one
    /// that is searched, or refused, to the player's aim alone. A road built stays built.</summary>
    internal static bool PlansAgain(ClientPlanState state, int stakes, bool roadShown) => state switch
    {
        ClientPlanState.Submitting or ClientPlanState.Committed => false,
        ClientPlanState.Idle => stakes > 0 || roadShown,
        _ => true,
    };

    /// <summary>Whether a road shown as free is so no longer, and is planned again for its price: not while a search runs, other settings have yet to rest or the
    /// server's answer or the world's islands are <paramref name="awaited"/>, each of which has it planned by itself.</summary>
    internal static bool IsFreeNoMore(bool shownFree, float meters, bool freeBuild, float costMultiplier, bool searching, bool resting, bool awaited) =>
        shownFree && meters > 1f && !freeBuild && costMultiplier > 0f && !searching && !resting && !awaited;

    /// <summary>Spacing (metres) between floating 3D preview dots.</summary>
    public const float PreviewDotSpacing = 3f;

    /// <summary>Height offset (metres) above finished road height for floating preview dots.</summary>
    public const float PreviewDotHoverHeight = 0.6f;

    /// <summary>Coarse polyline resampling spacing (metres) sent to server verification.</summary>
    public const float CoarsePathStepMeters = 8f;

    /// <summary>The cells (metres a side) a hard aim is searched on beside the network's own (RoadPathfinder.CellSize), which may hold no road to it: a
    /// way between two rocks or along a ledge narrower than those. The road found is checked, laid and built as any other.</summary>
    internal const float CloserCell = RoadPathfinder.CellSize / 2f;

    /// <summary>Steps of a search on those cells: the ground a generated road's search covers in its own, four of them to each of
    /// the network's. It bounds what a search with no road to find holds in memory.</summary>
    internal const int CloserSearchBudget = 4 * RoadConstants.PathfindingMaxIterations;


    private readonly struct LearnedAvoidSpot
    {
        public readonly Vector2 Center;
        public readonly float Radius;
        public LearnedAvoidSpot(Vector2 center, float radius) { Center = center; Radius = radius; }
    }
    private readonly struct LearnedBannedJump
    {
        public readonly Vector2 From;
        public readonly Vector2 To;
        /// <summary>A Dvergr viaduct, banned as the one jump it is; else a crossing, banned with its neighbours a cell away.</summary>
        public readonly bool Viaduct;
        public LearnedBannedJump(Vector2 from, Vector2 to, bool viaduct) { From = from; To = to; Viaduct = viaduct; }
        public bool Same(LearnedBannedJump other) => Viaduct == other.Viaduct && (Viaduct
            ? DvergrViaduct.SameJump(From, To, other.From, other.To)
            : ((From - other.From).sqrMagnitude <= 9f && (To - other.To).sqrMagnitude <= 9f)
                || ((From - other.To).sqrMagnitude <= 9f && (To - other.From).sqrMagnitude <= 9f));
        public void Ban(RoadPathfinder finder)
        {
            if (Viaduct) finder.BanViaduct(From, To);
            else finder.BanJump(From, To);
        }
    }

    private const int MaxLearnedAvoidSpots = 24;
    private const int MaxLearnedBannedJumps = 16;
    private const float LearnedSpotRangeMeters = 260f;
    private const float AvoidSpotRadiusMeters = 10f;
    /// <summary>How far round a spot that refused a road a way that comes back without one keeps, where the ground lets it: its own detour
    /// close round the spot is mostly the same road again.</summary>
    private const float WideDetourMeters = 40f;
    private const int MaxLearnedClimbs = 12;
    /// <summary>A climb refused this near one opened to stairs already is that one, and is gone round.</summary>
    private const float SameClimbMeters = 16f;
    private const int MaxDetourRetries = 2;
    /// <summary>How long a quick way goes on trying round what refused it. A search with full effort has no such limit: which road it finds
    /// is not for the machine's speed to say.</summary>
    private const long DetourRetryTimeBudgetMs = 260;

    /// <summary>What refused plans taught: the climbs too steep for a road, for the next plan to take on stairs, and the spots no road was
    /// built at and the crossings that did not do, for it to go round. The quick plans share one (<see cref="s_lessons"/>); a search with full effort learns its own, from nothing.</summary>
    private sealed class Lessons
    {
        private readonly List<LearnedAvoidSpot> m_spots = new();
        private readonly List<LearnedBannedJump> m_jumps = new();
        private readonly List<Vector2> m_climbs = new();
        private int m_netVersion = -1;

        /// <summary>Counts each spot or crossing newly learned or widened: a refused plan that raised it left another way to try. Once
        /// the lists are full, or a spot is at its widest, it rises no more.</summary>
        internal int Revision { get { lock (this) return m_revision; } }
        private int m_revision;
        internal int Spots { get { lock (this) return m_spots.Count; } }
        internal int Jumps { get { lock (this) return m_jumps.Count; } }

        internal void Forget()
        {
            lock (this)
            {
                m_spots.Clear();
                m_jumps.Clear();
                m_climbs.Clear();
                m_netVersion = -1;
            }
        }

        private void On(int netVersion)
        {
            if (m_netVersion == netVersion) return;
            m_spots.Clear();
            m_jumps.Clear();
            m_climbs.Clear();
            m_netVersion = netVersion;
        }

        internal void Near(int netVersion, IReadOnlyList<Vector2> marks, List<LearnedAvoidSpot> spotsOut, List<LearnedBannedJump> jumpsOut,
            List<Vector2> climbsOut)
        {
            spotsOut.Clear();
            jumpsOut.Clear();
            climbsOut.Clear();
            lock (this)
            {
                On(netVersion);
                float rangeSq = LearnedSpotRangeMeters * LearnedSpotRangeMeters;
                foreach (LearnedAvoidSpot spot in m_spots)
                {
                    bool withinRange = false, blocksMark = false;
                    float markGuard = spot.Radius + 8f;
                    for (int m = 0; m < marks.Count && !blocksMark; m++)
                    {
                        float dSq = (marks[m] - spot.Center).sqrMagnitude;
                        withinRange |= dSq <= rangeSq;
                        blocksMark = dSq <= markGuard * markGuard;
                    }
                    if (withinRange && !blocksMark) spotsOut.Add(spot);
                }
                foreach (LearnedBannedJump jump in m_jumps)
                    if (marks.Any(m => (m - (jump.From + jump.To) * 0.5f).sqrMagnitude <= rangeSq)) jumpsOut.Add(jump);
                foreach (Vector2 climb in m_climbs)
                    if (marks.Any(m => (m - climb).sqrMagnitude <= rangeSq)) climbsOut.Add(climb);
            }
        }

        /// <summary>A climb a road was refused on, to be taken on stairs from now on; false where one was opened there already.</summary>
        internal bool Climb(int netVersion, Vector2 at)
        {
            lock (this)
            {
                On(netVersion);
                if (m_climbs.Exists(c => (c - at).sqrMagnitude <= SameClimbMeters * SameClimbMeters)) return false;
                if (m_climbs.Count >= MaxLearnedClimbs) m_climbs.RemoveAt(0);
                else m_revision++;
                m_climbs.Add(at);
                return true;
            }
        }

        internal void Avoid(int netVersion, Vector2 center, float radius)
        {
            lock (this)
            {
                On(netVersion);
                for (int i = 0; i < m_spots.Count; i++)
                {
                    if ((m_spots[i].Center - center).sqrMagnitude > 25f) continue;
                    // Refresh recency and slightly widen if the same spot failed again.
                    float widened = Mathf.Min(16f, Mathf.Max(m_spots[i].Radius, radius) + 2f);
                    if (widened > m_spots[i].Radius) m_revision++;
                    m_spots.RemoveAt(i);
                    m_spots.Add(new LearnedAvoidSpot(center, widened));
                    return;
                }
                if (m_spots.Count >= MaxLearnedAvoidSpots) m_spots.RemoveAt(0);
                else m_revision++;
                m_spots.Add(new LearnedAvoidSpot(center, radius));
            }
        }

        internal void Ban(int netVersion, LearnedBannedJump jump)
        {
            lock (this)
            {
                On(netVersion);
                if (m_jumps.Exists(jump.Same)) return;
                if (m_jumps.Count >= MaxLearnedBannedJumps) m_jumps.RemoveAt(0);
                else m_revision++;
                m_jumps.Add(jump);
            }
        }
    }

    private static readonly Lessons s_lessons = new();
    internal static int LearnedRevision => s_lessons.Revision;
    internal static void ForgetLearned() => s_lessons.Forget();

    private static bool IsRetryableMidRouteSpot(Vector2 spot, IReadOnlyList<Vector2> marks)
    {
        if (!ManualRoadDraft.IsFinite(spot.x) || !ManualRoadDraft.IsFinite(spot.y)) return false;
        float guardSq = (AvoidSpotRadiusMeters + 8f) * (AvoidSpotRadiusMeters + 8f);
        for (int i = 0; i < marks.Count; i++)
            if ((marks[i] - spot).sqrMagnitude <= guardSq) return false;
        return true;
    }

    internal static List<Vector2> BuildNearbyHints(Vector2 connectStart, List<Vector2> targets, float reach)
    {
        const float cellSize = 16f;
        const int maxLocalHints = 192;
        float reachSq = reach * reach;
        var buckets = new Dictionary<(int cx, int cz), (Vector2 pt, float distSq)>();
        for (int i = 0; i < targets.Count; i++)
        {
            Vector2 p = targets[i];
            float dSq = (p - connectStart).sqrMagnitude;
            if (dSq > reachSq) continue;
            var key = (Mathf.FloorToInt(p.x / cellSize), Mathf.FloorToInt(p.y / cellSize));
            if (!buckets.TryGetValue(key, out var cur) || dSq < cur.distSq)
                buckets[key] = (p, dSq);
        }
        if (buckets.Count > 0)
        {
            var local = new List<(Vector2 pt, float distSq)>(buckets.Values);
            local.Sort((a, b) => a.distSq.CompareTo(b.distSq));
            int count = Math.Min(local.Count, maxLocalHints);
            var hints = new List<Vector2>(count);
            for (int i = 0; i < count; i++)
                hints.Add(local[i].pt);
            return hints;
        }
        int stride = Math.Max(1, targets.Count / 128);
        return targets.Where((_, idx) => idx % stride == 0).Take(129).ToList();
    }

    internal sealed class ClientPlanOutcome
    {
        public bool Success;
        public RoadExtensionRefusal? Refusal;
        public List<PreviewDot> Dots = new();
        /// <summary>What must be clear of rock for a walker once it is built (<see cref="RockClearances.Planned"/>), and the zones it writes.</summary>
        public List<RockClearance> Clearances = new();
        public HashSet<Vector2s>? Zones;
        public List<Vector2> CoarsePath = new();
        /// <summary>The steps of <see cref="CoarsePath"/> climbed on stairs.</summary>
        public List<(Vector2 from, Vector2 to)> StairSteps = new();
        public List<Vector2> PlannedMarks = new();
        public PlayerRoadCostBreakdown? Cost;
        public float LengthMeters;
        /// <summary>The stub it leaves of the road it sets off from, and that road's loose end (<see cref="RoadSpatialGrid.StubPast"/>).</summary>
        public float StubMeters;
        public Vector2 LooseEnd;
        /// <summary>Its length as two roads are compared by it (<see cref="PlayerRoadCost.IsBetter"/>).</summary>
        internal float RankedMeters => LengthMeters + StubMeters;
        public float PinnedLengthMeters;
        public bool HasLiveTail;
        /// <summary>Whether it goes on from a road found before (RunClientPlan's onwardRoute), not searched afresh.</summary>
        public bool Onward;
        /// <summary>The way of the search that made it.</summary>
        public SearchLine Line;
        /// <summary>Whether that way searched on the finer grid (<see cref="CloserCell"/>).</summary>
        public bool Closer;
        /// <summary>Of a quick search that found no road: its staircases, still being laid, for the thorough search to go on with.</summary>
        public UnfinishedWay? Unfinished;
        public int BridgeCount;
        public int StairCount;
        public int NetworkVersion;

        /// <summary>Whether it is refused on the way to the aim with no road of its own to show: the road staked stays shown (<see cref="DotsShown"/>).</summary>
        internal bool LeavesStaked => !Success && HasLiveTail && Dots.Count == 0;

        /// <summary>This road, planned to where the player aimed, as that through all of <paramref name="stakes"/>, the last placed at its end:
        /// the same road, none of it past them. Null where it is no such road, or not of the network of <paramref name="version"/>.</summary>
        internal ClientPlanOutcome? StakedAt(IReadOnlyList<Vector2> stakes, int version)
        {
            if (!Success || !HasLiveTail || NetworkVersion != version || PlannedMarks.Count != stakes.Count) return null;
            var staked = (ClientPlanOutcome)MemberwiseClone();
            staked.PlannedMarks = new List<Vector2>(stakes);
            staked.Dots = Dots.ConvertAll(dot => dot with { IsLiveTail = false });
            staked.PinnedLengthMeters = LengthMeters;
            staked.HasLiveTail = false;
            return staked;
        }
    }

    /// <summary>Plans the road through <paramref name="marks"/>, the first <paramref name="pinnedCount"/> of them stakes.
    /// <paramref name="savedRoute"/>: the working route through those stakes (<see cref="PlayerRoadSavedRoutes"/>), kept as it is;
    /// only what comes after them is searched. With nothing after them it is checked again, and searched afresh where it no longer holds.
    /// <paramref name="onwardRoute"/>: a road found before that ends near where the player aims now, stakes included: gone on from
    /// first, and the road searched afresh only where that finds none. <paramref name="search"/>: how hard. <paramref name="handsOn"/>:
    /// a quick search answers after <see cref="QuickAnswerSeconds"/> with its staircases still being laid
    /// (<see cref="ClientPlanOutcome.Unfinished"/>), for the search with full effort to go on with (<paramref name="unfinished"/>).
    /// <paramref name="aimed"/>: cancelled once the player aims elsewhere: a search with full effort may go on, but looks no closer.
    /// <paramref name="early"/>: given the road found on the finer grid before any other, as the search goes on for a better one.
    /// <paramref name="learnsAlone"/>: a quick search beside another, that takes nothing from what the player's own learn and adds nothing to it.</summary>
    internal static ClientPlanOutcome RunClientPlan(
        WorldGenerator world,
        RoadRules networkRules,
        PlayerRoadSnapshot snapshot,
        Island? island,
        List<Vector2> marks,
        PlayerRoadMode mode,
        int netVersion,
        string playerId,
        long nowUnix,
        CancellationToken ct,
        int pinnedCount = -1,
        bool freeBuild = false,
        PlayerRoadRoute? savedRoute = null,
        PlayerRoadRoute? onwardRoute = null,
        PlayerRoadTry search = PlayerRoadTry.Quick,
        bool handsOn = false,
        UnfinishedWay? unfinished = null,
        (float Meters, float Effort) shown = default,
        Action<ClientPlanOutcome>? soFar = null,
        CancellationToken aimed = default,
        Action<ClientPlanOutcome>? early = null,
        bool learnsAlone = false,
        bool serverReplan = false)
    {
        var report = new PlayerRoadSearchReport(search, marks[marks.Count - 1], onwardRoute?.End, trackGlobal: !serverReplan);
        ClientPlanOutcome? offered = null;
        try
        {
            return offered = Search(world, networkRules, snapshot, island, marks, mode, netVersion, playerId, nowUnix, ct, pinnedCount, freeBuild,
                savedRoute, onwardRoute, search, report, handsOn, unfinished, shown, soFar, aimed, early, learnsAlone ? new Lessons() : s_lessons);
        }
        finally
        {
            if (!serverReplan && search != PlayerRoadTry.Quick) IslandMemos.End(0);
            report.End(offered);
            if (DevBuild.Built)
            {
                string surveySummary = report.Said(offered);
                DevBuild.Say(surveySummary);
            }
        }
    }

    private static ClientPlanOutcome Search(
        WorldGenerator world,
        RoadRules networkRules,
        PlayerRoadSnapshot snapshot,
        Island? island,
        List<Vector2> marks,
        PlayerRoadMode mode,
        int netVersion,
        string playerId,
        long nowUnix,
        CancellationToken ct,
        int pinnedCount,
        bool freeBuild,
        PlayerRoadRoute? savedRoute,
        PlayerRoadRoute? onwardRoute,
        PlayerRoadTry search,
        PlayerRoadSearchReport report,
        bool handsOn,
        UnfinishedWay? unfinished,
        (float Meters, float Effort) shown,
        Action<ClientPlanOutcome>? soFar,
        CancellationToken aimed,
        Action<ClientPlanOutcome>? early,
        Lessons learned)
    {
        using IDisposable stops = PlayerRoadVerifier.StopsWith(ct);
        var answerGate = new object();
        bool answerExpired = false;
        ManualResetEvent? answerDue = null;
        using IDisposable? answers = search == PlayerRoadTry.Quick ? Later(QuickAnswerSeconds, () =>
        {
            lock (answerGate)
            {
                answerExpired = true;
                try { answerDue?.Set(); } catch (ObjectDisposedException) { }
            }
        }) : null;
        if (onwardRoute != null)
        {
            ClientPlanOutcome onward = PlanOnce(world, networkRules, snapshot, island, marks, mode, netVersion, playerId, nowUnix, ct,
                pinnedCount, freeBuild, savedRoute, onwardRoute, SearchLine.Onward, learned, report.On(SearchLine.Onward));
            onward.Onward = true;
            if (onward.Success) return onward;
        }
        ClientPlanOutcome Plan(SearchLine line, Lessons lessons, CancellationToken stop, bool closer = false)
        {
            ClientPlanOutcome Once(Lessons its, Vector2? fromEnd = null) => PlanOnce(world, networkRules, snapshot, island, marks, mode,
                netVersion, playerId, nowUnix, stop, pinnedCount, freeBuild, savedRoute, null, line, its, report.On(line, closer), closer, fromEnd);
            ClientPlanOutcome found = Once(lessons);
            // Joined a little before a loose end: on from that end instead, where that is no longer than this road and the stub it leaves.
            if (!found.Success || found.StubMeters <= 0f || savedRoute != null || mode == PlayerRoadMode.OutwardFromRoad) return found;
            ClientPlanOutcome on = Once(new Lessons(), found.LooseEnd);
            return on.Success && on.LengthMeters <= found.RankedMeters ? on : found;
        }
        bool first = search != PlayerRoadTry.Better;
        if (search == PlayerRoadTry.Quick)
        {
            ClientPlanOutcome quick = Plan(SearchLine.Quick, learned, ct);
            if (quick.Success || quick.Refusal?.Code is not (RoadExtensionRefusalCode.TooSteep or RoadExtensionRefusalCode.EarthworkTooDeep
                or RoadExtensionRefusalCode.AnotherRoadInTheWay)) return quick;
            // Too steep, or a road in the way: up it on stairs, and round it with none, each on its own thread so neither waits for the other.
            return OnStairsOrRound(quick);
        }
        SearchLine[] ways = { SearchLine.Full, SearchLine.NoStairs, SearchLine.OnStairs, SearchLine.OtherNoStairs, SearchLine.NoBridges, SearchLine.Generated, SearchLine.OtherWay };
        return AllWays();

        ClientPlanOutcome OnStairsOrRound(ClientPlanOutcome quick)
        {
            using var round = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var stairs = new UnfinishedWay(report.On(SearchLine.QuickStairs), stop => Plan(SearchLine.QuickStairs, new Lessons(), stop), found => round.Cancel());
            using CancellationTokenRegistration withThePlayer = ct.Register(stairs.Stop);
            try
            {
                ClientPlanOutcome plain;
                using (PlayerRoadVerifier.StopsWith(round.Token))
                {
                    var lessons = new Lessons();
                    int known;
                    do
                    {
                        known = lessons.Revision;
                        plain = Plan(SearchLine.QuickPlain, lessons, round.Token);
                    }
                    while (!plain.Success && lessons.Revision != known && !Volatile.Read(ref answerExpired));
                }
                if (plain.Success)
                {
                    stairs.Stop();
                    stairs.Wait();
                    return plain;
                }
            }
            // Stopped by a road found on stairs, or by the player.
            catch (OperationCanceledException) when (round.IsCancellationRequested) { }
            ManualResetEvent? waitHandle = null;
            if (handsOn)
            {
                lock (answerGate)
                {
                    if (!answerExpired) waitHandle = answerDue = new ManualResetEvent(false);
                }
            }
            bool waited = waitHandle != null
                ? stairs.Wait(unless: waitHandle)
                : (handsOn ? !stairs.AtWork : stairs.Wait());
            if (waitHandle != null)
            {
                lock (answerGate) { answerDue = null; }
                waitHandle.Dispose();
            }
            if (!waited && !ct.IsCancellationRequested)
            {
                quick.Unfinished = stairs;
                return quick;
            }
            stairs.Wait();
            ct.ThrowIfCancellationRequested();
            return stairs.Found ?? quick;
        }

        // Each way a turn at a time, as many at once as the machine has to spare (RoadParallel.PlayerWays): one refused that learned
        // something new goes to the back, so none waits for another that goes on learning. A thread none of them waits for looks closer.
        ClientPlanOutcome AllWays()
        {
            using var done = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var closerDone = CancellationTokenSource.CreateLinkedTokenSource(done.Token, aimed);
            var turns = new System.Collections.Concurrent.ConcurrentQueue<(SearchLine way, Lessons lessons)>();
            var closerTurns = new System.Collections.Concurrent.ConcurrentQueue<(SearchLine way, Lessons lessons)>();
            foreach (SearchLine way in ways) turns.Enqueue((way, new Lessons()));
            if (first) foreach (SearchLine way in ways) closerTurns.Enqueue((way, new Lessons()));
            int most = turns.Count + closerTurns.Count;
            var ended = new System.Collections.Concurrent.ConcurrentDictionary<(SearchLine way, bool closer), ClientPlanOutcome>();
            var gate = new object();
            ClientPlanOutcome? given = null;
            bool offered = false, due = false, late = false, over = false;
            var timers = new List<IDisposable>();
            bool TakeTurns()
            {
                while (!done.IsCancellationRequested)
                {
                    bool closer = false;
                    if (!turns.TryDequeue(out var turn))
                    {
                        if (closerDone.IsCancellationRequested || !closerTurns.TryDequeue(out turn)) break;
                        closer = true;
                    }
                    CancellationToken stop = closer ? closerDone.Token : done.Token;
                    int known = turn.lessons.Revision;
                    ClientPlanOutcome found;
                    using (PlayerRoadVerifier.StopsWith(stop))
                    {
                        try { found = Plan(turn.way, turn.lessons, stop, closer); }
                        // Stopped by another's road, or by the player (below).
                        catch (OperationCanceledException) when (stop.IsCancellationRequested) { continue; }
                    }
                    // Of a way's refusals its first stands, of the most direct road.
                    if (found.Success) ended[(turn.way, closer)] = found;
                    else ended.TryAdd((turn.way, closer), found);
                    if (found.Success) Found(found);
                    else if (turn.lessons.Revision != known) (closer ? closerTurns : turns).Enqueue(turn);
                }
                return true;
            }
            // The first road ends the search, but one found closer that the player aims at: it is given, and the other ways go on.
            void Found(ClientPlanOutcome road)
            {
                lock (gate)
                {
                    if (!first || given != null)
                    {
                        if (late && !road.Closer) done.Cancel();
                        else if (due) Offer();
                        return;
                    }
                    if (!road.Closer || early == null || !road.HasLiveTail) { done.Cancel(); return; }
                    given = road;
                    GoOnForBetter();
                }
                early(road);
            }
            // For a while, as for any road shown. But a way on the network's own grid may need longer for a road shorter than the one given:
            // where none has one by then, those go on for as long as the player aims there, till the first of them has.
            void GoOnForBetter()
            {
                After(BetterSoFarSeconds, () => { due = true; Offer(); });
                After(BetterSeconds, () =>
                {
                    late = true;
                    if (given == null || ended.Any(e => !e.Key.closer && e.Value.Success)) done.Cancel();
                    else closerDone.Cancel();
                });
            }
            void After(float seconds, Action act) => timers.Add(Later(seconds, () => { lock (gate) if (!over) act(); }));
            void Offer()
            {
                if (offered || soFar == null || done.IsCancellationRequested || Better() is not { } road) return;
                offered = true;
                soFar(road);
            }
            // The best of the roads found, in one order whichever came first.
            ClientPlanOutcome? Better()
            {
                (float Meters, float Effort) than = given != null ? (given.RankedMeters, given.Cost!.Effort) : shown;
                ClientPlanOutcome? better = null;
                foreach (bool closer in new[] { false, true })
                    foreach (SearchLine way in ways.Append(SearchLine.QuickStairs))
                        if (ended.TryGetValue((way, closer), out ClientPlanOutcome? road) && IsBetter(road, better == null ? than : (better.RankedMeters, better.Cost!.Effort))) better = road;
                return better;
            }
            try
            {
                if (!first) lock (gate) GoOnForBetter();
                if (unfinished != null) report.Adopt(unfinished.Work);
                unfinished?.WhenFound(road => { ended[(SearchLine.QuickStairs, false)] = road; Found(road); });
                using CancellationTokenRegistration withThis = ct.Register(() => unfinished?.Stop());
                var others = new Task<bool>[RoadParallel.PlayerWays(most) - 1];
                for (int i = 0; i < others.Length; i++) others[i] = RoadParallel.BehindTheGame(TakeTurns, done.Token);
                try { TakeTurns(); }
                finally { foreach (Task<bool> other in others) other.GetAwaiter().GetResult(); }
                if (unfinished != null)
                {
                    if (done.IsCancellationRequested || given != null) unfinished.Stop();
                    unfinished.Wait();
                }
            }
            finally
            {
                lock (gate) over = true;
                foreach (IDisposable timer in timers) timer.Dispose();
            }
            ct.ThrowIfCancellationRequested();
            if (given != null) return Better() ?? given;
            if (!first)
                return Better() ?? new ClientPlanOutcome { PlannedMarks = new List<Vector2>(marks), NetworkVersion = netVersion, Line = ways[0] };
            // None found: the refusal on the network's own grid stands, of the most direct road.
            ClientPlanOutcome? best = null;
            foreach (bool closer in new[] { false, true })
                foreach (SearchLine way in ways.Append(SearchLine.QuickStairs))
                    if (ended.TryGetValue((way, closer), out ClientPlanOutcome? one) && (best == null || one.Success && (!best.Success || one.RankedMeters < best.RankedMeters))) best = one;
            return best!;
        }
    }

    /// <summary>What a road that sets off from the network, its points from there on, leaves behind (<see cref="RoadSpatialGrid.StubPast"/>):
    /// told where it leaves the road there, which it may ride first.</summary>
    private static float StubLeftBy(IReadOnlyList<Vector2> road, out Vector2 looseEnd)
    {
        looseEnd = road[0];
        int last = 0;
        while (last + 1 < road.Count && RoadSpatialGrid.AnyRoadAt(road[last + 1].x, road[last + 1].y)) last++;
        return RoadSpatialGrid.TryGetRoadWithin(road[last], PlayerRoadPolicy.AnchorSnapRadius, out Vector2 from) ? RoadSpatialGrid.StubPast(from, out looseEnd) : 0f;
    }

    /// <summary>How long a quick search holds the player's first answer for staircases still being laid.</summary>
    internal const float QuickAnswerSeconds = 2.5f;

    /// <summary>A road better than the one shown is looked for once the player's aim has held for <see cref="BetterAfterSeconds"/>, for
    /// <see cref="BetterSeconds"/>; the best found by <see cref="BetterSoFarSeconds"/>, else the next found, is shown then, and the best of all at
    /// the end.</summary>
    internal const float BetterAfterSeconds = 1f, BetterSoFarSeconds = 3f, BetterSeconds = 10f;

    /// <summary>Does something once after so many seconds, unless disposed of before: a search's own clock.</summary>
    internal static Func<float, Action, IDisposable> Later = OnAClock;
    internal static IDisposable OnAClock(float seconds, Action act) => new System.Threading.Timer(_ => act(), null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan);

    /// <summary>Whether a road found is better than one of this length and effort (PlayerRoadCost.IsBetter).</summary>
    internal static bool IsBetter(ClientPlanOutcome found, (float Meters, float Effort) shown) =>
        found is { Success: true, Cost: { } cost } && PlayerRoadCost.IsBetter(found.RankedMeters, cost.Effort, shown.Meters, shown.Effort);

    /// <summary>Whether a way goes round what is steep rather than up it.</summary>
    internal static bool GoesRound(SearchLine line) => line is SearchLine.QuickPlain or SearchLine.NoStairs or SearchLine.OtherNoStairs or SearchLine.NoBridges;

    /// <summary>A way at work on a thread of its own that may outlast the search that began it, and end in the next one, its work kept:
    /// a quick search's staircases. It ends by itself, as a road is found, or as it is stopped.</summary>
    internal sealed class UnfinishedWay
    {
        private readonly CancellationTokenSource m_stop = new();
        private readonly Task<ClientPlanOutcome> m_task;
        private int m_disposed;
        internal readonly PlayerRoadSearchReport.Way Work;

        /// <param name="found">Called with the road it finds, on its thread.</param>
        internal UnfinishedWay(PlayerRoadSearchReport.Way work, Func<CancellationToken, ClientPlanOutcome> plan, Action<ClientPlanOutcome> found)
        {
            Work = work;
            CancellationToken token = m_stop.Token;
            m_task = RoadParallel.BehindTheGame(() =>
            {
                using IDisposable stops = PlayerRoadVerifier.StopsWith(token);
                return plan(token);
            }, token);
            WhenFound(found);
            m_task.ContinueWith(_ => DisposeStop(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private void DisposeStop()
        {
            if (Interlocked.Exchange(ref m_disposed, 1) == 0)
                m_stop.Dispose();
        }

        /// <summary>The road it found; null where it found none, was stopped, or is still at work.</summary>
        internal ClientPlanOutcome? Found => m_task.Status == TaskStatus.RanToCompletion && m_task.Result.Success ? m_task.Result : null;
        internal void Stop()
        {
            if (Volatile.Read(ref m_disposed) != 0) return;
            try { m_stop.Cancel(); } catch (ObjectDisposedException) { }
        }
        /// <summary>Until it ended, or <paramref name="unless"/> comes first. Whether it ended.</summary>
        internal bool Wait(WaitHandle? unless = null, int timeoutMs = Timeout.Infinite)
        {
            WaitHandle ended = ((IAsyncResult)m_task).AsyncWaitHandle;
            return unless == null ? ended.WaitOne(timeoutMs) : WaitHandle.WaitAny(new[] { ended, unless }, timeoutMs) == 0;
        }
        /// <summary>Whether it is still at work.</summary>
        internal bool AtWork => !m_task.IsCompleted;
        internal void WhenFound(Action<ClientPlanOutcome> found) => m_task.ContinueWith(
            done => { if (Found is { } road) try { found(road); } catch (ObjectDisposedException) { } }, TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>The ways a road is searched: on from a road found before; quickly; where that is too steep, quickly on stairs laid as hard as a generated road's, and
    /// quickly with none; with full effort; so from its far end (a viaduct's banks and a staircase's foot
    /// are found from the side the search comes from); and as the generator joins a place to the network, with every search again
    /// it makes round what refuses its road (RoadNetworkGenerator.JoinTo, GenerateRoad); on stairs wherever the ground is
    /// steep enough for them, with no price to start one; and as road all the way, where a staircase looks the better way and none can be laid,
    /// from either end, and with no bridge either, where a crossing looks the better way and none can be built.
    /// Refused, a way comes back while it learns something new; with no stairs, and from the far end, it then goes wide round what refused it
    /// (<see cref="WideDetourMeters"/>), so the ways look in different places.</summary>
    internal enum SearchLine { Onward, Quick, QuickStairs, QuickPlain, Full, OtherWay, Generated, OnStairs, NoStairs, OtherNoStairs, NoBridges }

    private static ClientPlanOutcome PlanOnce(
        WorldGenerator world,
        RoadRules networkRules,
        PlayerRoadSnapshot snapshot,
        Island? island,
        List<Vector2> marks,
        PlayerRoadMode mode,
        int netVersion,
        string playerId,
        long nowUnix,
        CancellationToken ct,
        int pinnedCount,
        bool freeBuild,
        PlayerRoadRoute? savedRoute,
        PlayerRoadRoute? onwardRoute,
        SearchLine line,
        Lessons lessons,
        PlayerRoadSearchReport.Way work,
        bool closer = false,
        Vector2? fromEnd = null)
    {
        using PlayerRoadSearchReport.Way.Doing turn = work.Turn();
        using BiomeBlendedHeight.KeptScope ground = BiomeBlendedHeight.ReadingKeptGround();
        bool fullEffort = line is not (SearchLine.Onward or SearchLine.Quick or SearchLine.QuickStairs or SearchLine.QuickPlain), otherWay = line is SearchLine.OtherWay or SearchLine.OtherNoStairs || fromEnd != null,
            withoutStairs = GoesRound(line);
        // Where the player aims now, from which a refused spot is told.
        Vector2 reference = marks[marks.Count - 1];
        PlayerRoadSettings settings = snapshot.Policy.Sanitized();
        if (freeBuild) settings = settings.ForFreeBuild();
        int effectivePinned = pinnedCount < 0 ? marks.Count : Mathf.Clamp(pinnedCount, 0, marks.Count);
        bool hasLiveTail = effectivePinned < marks.Count;

        ClientPlanOutcome Fail(RoadExtensionRefusal refusal, List<PreviewDot>? refusedDots = null, float lengthMeters = 0f, PlayerRoadCostBreakdown? cost = null) => new()
        {
            Success = false,
            Refusal = refusal,
            Dots = refusedDots ?? new List<PreviewDot>(),
            LengthMeters = lengthMeters,
            Cost = cost,
            PlannedMarks = new List<Vector2>(marks),
            HasLiveTail = hasLiveTail,
            NetworkVersion = netVersion,
            Line = line,
            Closer = closer,
        };

        RoadExtensionRefusal? pre = PlayerRoadPolicy.CheckPreconditions(
            settings, mode, marks[0], marks, snapshot.IslandHasNetwork, snapshot.IslandIsStaging,
            PlayerRoadPolicy.HasRoadWithin);
        if (pre != null) return Fail(pre);

        // Quick check marks against anonymous POI circles & foreign wards in snapshot.
        for (int i = 0; i < marks.Count; i++)
        {
            if (snapshot.BlocksPoint(marks[i], out RoadExtensionRefusalCode blockCode, out Vector2? hit))
            {
                return Fail(RoadExtensionMessages.Blocked(blockCode, reference, hit));
            }
        }

        // Searched, planned and priced as the server builds it: with a player's road's own wear.
        networkRules = PlayerRoadVerifier.PlayersRules(networkRules, PlayerRoadSettings.Weathered);
        RoadRules clientRules = PlayerRoadVerifier.WithEffort(networkRules, closer ? CloserSearchBudget : fullEffort ? FullSearchBudget : onwardRoute != null ? OnwardSearchBudget : ClientSearchBudget, fullEffort);

        float width = RoadConstants.RoadWidth;
        float clearance = RoadLocationProtection.Clearance(width);
        var foreignZoneSet = new HashSet<Vector2s>(snapshot.ForeignProtectedZones);
        HashSet<Vector2s> avoidedZoneSet = snapshot.ProtectedTerrainZones.Count == 0
            ? foreignZoneSet
            : new HashSet<Vector2s>(foreignZoneSet.Concat(snapshot.ProtectedTerrainZones));

        BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(world);
        try
        {
            return RoadNetworkGenerator.GenerationScratch.ForWorker(() =>
            {
                ct.ThrowIfCancellationRequested();
                float zoneReach = RoadSpatialGrid.ZoneReach(width);
                using IDisposable avoiding = NetworkCutoff.AvoidWhilePlanning(avoidedZoneSet, zoneReach);
                for (int i = 0; i < marks.Count; i++)
                {
                    if (NetworkCutoff.AvoidsSegment(marks[i], marks[i], null, null))
                    {
                        RoadExtensionRefusalCode markCode = snapshot.BlocksPointWithMargin(marks[i], zoneReach, out RoadExtensionRefusalCode hitCode, out _)
                            ? hitCode
                            : RoadExtensionRefusalCode.ProtectedZone;
                        return Fail(RoadExtensionMessages.Blocked(markCode, reference, marks[i]));
                    }
                }
                using IDisposable prefilter = RoadNetworkGenerator.UsePlannedStructurePrefilter();
                List<RoadLocationProtection.Footprint> baseKeepOuts = BuildKeepOutOverlay(snapshot, clearance);
                using IDisposable existingStairs = StairStructures.UsePlanningOverlay(snapshot.ExistingStairRuns);
                using IDisposable existingWalkOns = WalkOn.UsePlanningOverlay(snapshot.ExistingWalkOns);
                using IDisposable looseEnds = RoadSpatialGrid.UseLooseEnds(snapshot.LooseEnds);

                var activeAvoidSpots = new List<LearnedAvoidSpot>();
                var activeBannedJumps = new List<LearnedBannedJump>();
                var activeOpenStairSpots = new List<Vector2>();
                lessons.Near(netVersion, marks, activeAvoidSpots, activeBannedJumps, activeOpenStairSpots);
                // Back with what an earlier turn learned.
                bool wide = activeAvoidSpots.Count > 0 && (withoutStairs || otherWay);
                bool opened = false;
                // The generator gives such a road up for another place; a player aims at this one, so it is climbed on stairs first. A way
                // with none goes round it.
                void OpenToStairs(Vector2 at)
                {
                    if (withoutStairs || !lessons.Climb(netVersion, at)) return;
                    activeOpenStairSpots.Add(at);
                    opened = true;
                }

                var retrySw = System.Diagnostics.Stopwatch.StartNew();
                ClientPlanOutcome? firstFailure = null;
                List<Vector2> fullPath = new();
                int pinnedEndFullPathIdx = 0;
                float pinnedLengthApprox = 0f;
                List<Vector2> coarse = new();
                var stairSteps = new List<(Vector2 from, Vector2 to)>();
                // The steps the finder's last search climbs on stairs, along the road, not the search.
                void TakeStairs(RoadPathfinder from, bool backwards)
                {
                    foreach (var (a, b) in from.LastStairSteps) stairSteps.Add(backwards ? (b, a) : (a, b));
                }
                RoadNetworkGenerator.RoadPlan planned = default!;
                RoadNetworkGenerator.WrittenRoad? written = null;
                bool turned = false;

                for (int attempt = 0; attempt <= MaxDetourRetries; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    work.Tries++;
                    opened = false;
                    // The saved route as it is; alone and refused, the next attempt searches it afresh.
                    PlayerRoadRoute? saved = attempt == 0 || hasLiveTail ? savedRoute : null;
                    bool savedAlone = saved != null && !hasLiveTail;
                    int firstLeg = saved != null ? effectivePinned : 1;
                    if (onwardRoute != null)
                    {
                        saved = onwardRoute;
                        firstLeg = marks.Count - 1;
                    }

                    List<RoadLocationProtection.Footprint> coarseKeepOuts = BuildSearchKeepOutOverlay(snapshot, clearance, marks, activeAvoidSpots);

                    fullPath = new List<Vector2>();
                    stairSteps.Clear();
                    if (saved != null) stairSteps.AddRange(saved.Stairs);
                    pinnedEndFullPathIdx = 0;
                    pinnedLengthApprox = 0f;

                    using (RoadLocationProtection.UseKeepOutOverlay(coarseKeepOuts, baseKeepOuts))
                    using (RoadNetworkGenerator.UseCrossingOverlay(snapshot.ExistingCrossings))
                    {
                        var finder = RoadNetworkGenerator.NewFinder(world, clearance, clientRules, closer ? CloserCell : RoadPathfinder.CellSize);
                        if (withoutStairs) finder.Stairs = false;
                        if (line == SearchLine.NoBridges) (finder.Bridges, finder.Viaducts) = (false, false);
                        if (wide)
                            foreach (LearnedAvoidSpot spot in activeAvoidSpots) finder.PenalizeAround(spot.Center, WideDetourMeters);
                        if (line == SearchLine.OnStairs) (finder.StairCostFixed, finder.StairCostPerMeterClimbed) = (0f, finder.StairCostPerMeterClimbed * RoadPathfinder.OpenStairPrice);
                        for (int j = 0; j < activeBannedJumps.Count; j++)
                            activeBannedJumps[j].Ban(finder);
                        if (activeOpenStairSpots.Count > 0)
                            finder.OpenToStairs(activeOpenStairSpots, RoadNetworkGenerator.TightTurnStairReachCells);

                        // The road the generator plans to a place from another, or from the network where none is given: the path it
                        // was planned from, that place last.
                        List<Vector2>? Generated(Vector2? from, Vector2 to, List<Vector2> hints, Func<Vector2, bool>? allowed)
                        {
                            var capture = new RoadNetworkGenerator.RoadCapture();
                            finder.StopsAtItsGoal = false;
                            using (RoadNetworkGenerator.PlanningWith(finder, capture, fromAPoint: true))
                                _ = from is Vector2 start
                                    ? RoadNetworkGenerator.GenerateRoad(start, 0f, to, 0f, width, clientRules, "a player's road")
                                    : RoadNetworkGenerator.JoinTo(finder, to, hints, "a player's road", new Vector3(to.x, 0f, to.y), 0f, allowed,
                                        () => PlayerRoadPolicy.IsOnRoad(to), null, clientRules);
                            if (capture.Road == null || capture.Searched is not List<Vector2> path || path.Count < 2) return null;
                            stairSteps.AddRange(capture.SearchedStairs);
                            if ((path[0] - to).sqrMagnitude < (path[path.Count - 1] - to).sqrMagnitude) path.Reverse();
                            return path;
                        }

                        // The road on from each mark to the next; false where one has none.
                        bool TryLegs(out ClientPlanOutcome? refused)
                        {
                            refused = null;
                            finder.StopsAtItsGoal = true;
                            for (int i = firstLeg; i < marks.Count; i++)
                            {
                                ct.ThrowIfCancellationRequested();
                                Vector2 from = saved != null && i == firstLeg ? saved.End : marks[i - 1];
                                List<Vector2>? leg;
                                if (line == SearchLine.Generated) leg = work.Searching(finder, () => Generated(from, marks[i], new List<Vector2>(), null));
                                else
                                {
                                    leg = work.Searching(finder, () => otherWay ? finder.FindPath(marks[i], from) : finder.FindPath(from, marks[i]));
                                    TakeStairs(finder, otherWay);
                                    if (otherWay) leg?.Reverse();
                                }
                                if (leg == null || leg.Count < 2)
                                {
                                    refused = firstFailure ?? Fail(RoadExtensionMessages.TranslatePlannerRefusal(
                                        RoadSpatialGrid.LastRefusalKind, marks[i], reference, RoadConstants.MaxBridgeSpan, finder.LastSearchRanOut, RoadSpatialGrid.LastRefusal));
                                    return false;
                                }
                                if (fullPath.Count > 0) leg.RemoveAt(0);
                                fullPath.AddRange(leg);
                                if (i == effectivePinned - 1)
                                    pinnedEndFullPathIdx = fullPath.Count - 1;
                            }
                            return true;
                        }

                        if (mode == PlayerRoadMode.OutwardFromRoad)
                        {
                            if (saved != null)
                            {
                                fullPath.AddRange(saved.Points);
                                pinnedEndFullPathIdx = fullPath.Count - 1;
                            }
                            if (!TryLegs(out ClientPlanOutcome? refused)) return refused!;
                        }
                        else
                        {
                            // AutoConnectToRoad: first connect marks[0] to the nearest existing road (oriented Road -> marks[0]),
                            // then continue through any subsequent pinned checkpoints and live tether tip:
                            // Nearest Road -> marks[0] -> marks[1] -> ... -> liveTarget.
                            Vector2 connectStart = marks[0];
                            List<Vector2>? joinLeg;
                            if (saved != null)
                            {
                                joinLeg = new List<Vector2>(saved.Points);
                            }
                            else
                            {
                                float reach = (settings.MaxExtensionLength > 0f ? settings.MaxExtensionLength : 1500f) + 64f;
                                float reachSq = reach * reach;
                                float bridgeReach = PlayerRoadPolicy.CrossIslandBridgeReach();
                                float bridgeReachSq = bridgeReach * bridgeReach;
                                bool OnIsland(Vector2 p) => island != null
                                    ? (PlayerRoadPolicy.ContainsPointWithCoastMargin(island, p)
                                        || (p - connectStart).sqrMagnitude <= bridgeReachSq)
                                    : (p - connectStart).sqrMagnitude <= reachSq;
                                bool InActiveAvoidSpot(Vector2 p)
                                {
                                    for (int a = 0; a < activeAvoidSpots.Count; a++)
                                    {
                                        float r = activeAvoidSpots[a].Radius;
                                        if ((p - activeAvoidSpots[a].Center).sqrMagnitude <= r * r) return true;
                                    }
                                    return false;
                                }
                                bool TargetAllowed(Vector2 p) => OnIsland(p)
                                    && !IsOnSnapshotStructureSpan(p, snapshot, width * 0.5f)
                                    && !snapshot.BlocksPoint(p, out _, out _)
                                    && !InActiveAvoidSpot(p);
                                List<Vector2> targets = RoadSpatialGrid.RoadTargets(TargetAllowed);
                                if (targets.Count == 0)
                                    return firstFailure ?? Fail(RoadExtensionMessages.NoNetworkOnIsland(connectStart));

                                List<Vector2> hints = BuildNearbyHints(connectStart, targets, reach);
                                finder.StopsAtItsGoal = otherWay;
                                ct.ThrowIfCancellationRequested();
                                joinLeg = work.Searching(finder, () => line == SearchLine.Generated && fromEnd == null ? Generated(null, connectStart, hints, TargetAllowed)
                                    : otherWay
                                    ? finder.FindPathBetween(fromEnd is Vector2 from ? new[] { (from, 0f) } : hints.ConvertAll(h => (h, 0f)).ToArray(), new[] { (connectStart, 0f) }, null, connectStart)
                                    : finder.FindPathToNetwork(
                                    connectStart,
                                    PlayerRoadPolicy.AnchorSnapRadius,
                                    () => PlayerRoadPolicy.IsOnRoad(connectStart),
                                    hints,
                                    TargetAllowed));
                                if (joinLeg == null || joinLeg.Count < 2)
                                {
                                    if (PlayerRoadPolicy.IsOnRoad(connectStart))
                                        return firstFailure ?? Fail(RoadExtensionMessages.AlreadyConnected(connectStart));
                                    return firstFailure ?? Fail(RoadExtensionMessages.CannotConnectToNetwork(settings.MaxExtensionLength, reference, connectStart));
                                }
                                // Orient from existing road -> marks[0] so chaining outward continues naturally from marks[0].
                                if (line != SearchLine.Generated || fromEnd != null)
                                {
                                    TakeStairs(finder, !otherWay);
                                    if (!otherWay) joinLeg.Reverse();
                                }
                            }
                            fullPath.AddRange(joinLeg);
                            if (effectivePinned == firstLeg)
                                pinnedEndFullPathIdx = fullPath.Count - 1;

                            if (!TryLegs(out ClientPlanOutcome? refused)) return refused!;
                        }
                    }

                    if (onwardRoute != null)
                        pinnedEndFullPathIdx = effectivePinned > 0 && savedRoute != null ? savedRoute.Points.Count - 1 : 0;

                    // Sub-grid final 1-2 step finish ONLY at the route's final endpoint (leaving intermediate guide
                    // stakes on their smooth 8 m nearby path): closes the < 8 m grid gap straight to the exact stake.
                    if (!savedAlone && fullPath.Count >= 2 && marks.Count > 0)
                        TryRefineFinalSubGridEnd(fullPath, marks[marks.Count - 1], world, snapshot, clientRules);

                    if (!hasLiveTail)
                        pinnedEndFullPathIdx = Math.Max(0, fullPath.Count - 1);
                    pinnedLengthApprox = 0f;
                    for (int i = 1; i <= pinnedEndFullPathIdx && i < fullPath.Count; i++)
                        pinnedLengthApprox += Vector2.Distance(fullPath[i - 1], fullPath[i]);

                    ct.ThrowIfCancellationRequested();

                    // Resample CoarsePath FIRST and run PlanSearchedPath + RoadRefusal on the EXACT same CoarsePath
                    // and BoundedVerifyRules (with ONLY real keep-outs, never synthetic learned-avoid circles) so
                    // client acceptance matches server verification 1:1.
                    coarse = ResampleCoarse(fullPath, CoarsePathStepMeters, (a, b) => PlayerRoadVerifier.IsWholeStep(a, b, stairSteps, world, networkRules));
                    if (coarse.Count < 2)
                        return firstFailure ?? Fail(RoadExtensionMessages.InvalidPath());

                    // Check for fine-planning / snapshot keep-out failure and attempt a self-healing detour around the refused spot.
                    Vector2? retrySpot = null;
                    ClientPlanOutcome? attemptFailure = null;
                    planned = default!;
                    written = null;
                    turned = false;

                    // Verify snapshot anonymous POIs & foreign wards along the exact coarse path sent to server.
                    for (int i = 1; i < coarse.Count; i++)
                    {
                        if (snapshot.BlocksSegment(coarse[i - 1], coarse[i], out RoadExtensionRefusalCode blockCode, out Vector2? hit))
                        {
                            attemptFailure = Fail(RoadExtensionMessages.Blocked(blockCode, reference, hit));
                            retrySpot = hit;
                            break;
                        }
                    }

                    if (attemptFailure == null)
                    {
                        RoadNetworkGenerator.Refusal? roadRefusal;
                        using (RoadLocationProtection.UseKeepOutOverlay(baseKeepOuts))
                        using (RoadNetworkGenerator.UseCrossingOverlay(snapshot.ExistingCrossings))
                            (planned, roadRefusal, written, _, turned) = work.Checking(() => PlayerRoadVerifier.PlanPath(
                                coarse, stairSteps, world, networkRules, fullEffort || line == SearchLine.QuickStairs && stairSteps.Count > 0,
                                stairsOnly: !fullEffort));

                        if (planned.Stop == RoadNetworkGenerator.PlanStop.NothingBetween)
                        {
                            bool nearRoad = PlayerRoadPolicy.HasRoadWithin(marks[marks.Count - 1], PlayerRoadPolicy.NearRoadRetryRadius);
                            DevBuild.Say(
                                $"[PlayerRoadClientPlanner] PlanStop=NothingBetween coarse={coarse.Count} nearRoad={nearRoad} start={coarse[0]} end={coarse[coarse.Count - 1]}");
                            attemptFailure = Fail(nearRoad
                                ? RoadExtensionMessages.AlreadyConnected(marks[0])
                                : RoadExtensionMessages.CannotConnectToNetwork(settings.MaxExtensionLength, reference, marks[marks.Count - 1]));
                        }
                        else if (planned.Stop == RoadNetworkGenerator.PlanStop.Staircase)
                        {
                            Vector2 stairAt = RoadSpatialGrid.SaidAt ?? fullPath[fullPath.Count / 2];
                            retrySpot = stairAt;
                            attemptFailure = Fail(RoadExtensionMessages.TooSteep(reference, stairAt));
                        }
                        else if (planned.Plans == null || planned.Plans.Count == 0)
                        {
                            string? rawEmpty = RoadSpatialGrid.LastRefusal;
                            Vector2? switchbackAt = string.Equals(rawEmpty, SwitchbackRefusal.TurnsTooClose, StringComparison.Ordinal)
                                ? RoadSwitchbacks.LastRefusalAt
                                : null;
                            Vector2? saidAt = switchbackAt ?? RoadSpatialGrid.SaidAt ?? planned.Unmet?.Center;
                            DevBuild.Say(
                                $"[PlayerRoadClientPlanner] Plans empty attempt={attempt} raw='{rawEmpty}' at={saidAt} unmet={planned.Unmet?.Center} coarse={coarse.Count} start={coarse[0]} end={coarse[coarse.Count - 1]}");
                            retrySpot = saidAt;
                            attemptFailure = Fail(RoadExtensionMessages.TranslatePlannerRefusal(
                                RoadSpatialGrid.LastRefusalKind, saidAt, reference, RoadConstants.MaxBridgeSpan, rawDetail: rawEmpty));
                        }
                        else if (roadRefusal != null)
                        {
                            if (DevBuild.Built)
                            {
                                string refusedZones = roadRefusal.Zones.Count > 0
                                    ? string.Join(",", roadRefusal.Zones.Select(z => $"({z.x},{z.y})"))
                                    : "none";
                                DevBuild.Say(
                                    $"[PlayerRoadClientPlanner] RoadRefusal attempt={attempt} raw='{roadRefusal.Said}' at={roadRefusal.At} zones={roadRefusal.Zones.Count} [{refusedZones}] coarse={coarse.Count} start={coarse[0]} end={coarse[coarse.Count - 1]}");
                            }
                            List<PreviewDot> refusedDots = BuildPreviewDots(
                                planned.Plans,
                                planned.Crossings.FindAll(c => !c.Invalid && !c.Shared),
                                planned.Stairs.FindAll(s => !s.Existing),
                                world,
                                networkRules,
                                turned);
                            if (hasLiveTail)
                                TagLiveTailDots(refusedDots, fullPath, effectivePinned == 0 ? -1 : pinnedEndFullPathIdx);
                            MarkRefusedDots(refusedDots, 0f);
                            float refusedLen = planned.Plans.Sum(p => p.TotalLength);
                            RoadExtensionRefusal translated;
                            if (roadRefusal.Zones.Count > 0)
                            {
                                bool hitForeign = false;
                                for (int i = 0; i < roadRefusal.Zones.Count; i++)
                                {
                                    if (foreignZoneSet.Contains(roadRefusal.Zones[i]))
                                    {
                                        hitForeign = true;
                                        break;
                                    }
                                }
                                translated = hitForeign
                                    ? RoadExtensionMessages.ForeignBuildOrWard(reference, roadRefusal.At)
                                    : RoadExtensionMessages.ProtectedZone(reference, roadRefusal.At);
                            }
                            else
                            {
                                translated = RoadExtensionMessages.TranslatePlannerRefusal(roadRefusal.Kind, roadRefusal.At, reference, RoadConstants.MaxBridgeSpan, rawDetail: roadRefusal.Said);
                            }
                            attemptFailure = Fail(translated, refusedDots, refusedLen);
                            if (roadRefusal.Zones.Count == 0) retrySpot = roadRefusal.At;
                        }
                        else if (written == null || written.Own.Count == 0)
                        {
                            bool nearRoad = PlayerRoadPolicy.HasRoadWithin(marks[marks.Count - 1], PlayerRoadPolicy.NearRoadRetryRadius);
                            DevBuild.Say(
                                $"[PlayerRoadClientPlanner] written.Own empty coarse={coarse.Count} nearRoad={nearRoad} start={coarse[0]} end={coarse[coarse.Count - 1]}");
                            attemptFailure = Fail(nearRoad
                                ? RoadExtensionMessages.AlreadyConnected(marks[0])
                                : RoadExtensionMessages.CannotConnectToNetwork(settings.MaxExtensionLength, reference, marks[marks.Count - 1]));
                        }
                        else
                        {
                            // Final parity check on the shaped dense road and new stair walked pieces against snapshot POIs & foreign wards.
                            List<RoadSpatialGrid.PlannedPath> shapedOwn = written.Own;
                            for (int p = 0; p < shapedOwn.Count && attemptFailure == null; p++)
                            {
                                List<Vector2> pts = shapedOwn[p].Points;
                                for (int i = 1; i < pts.Count; i++)
                                {
                                    if (snapshot.BlocksSegment(pts[i - 1], pts[i], out RoadExtensionRefusalCode blockCode, out Vector2? hit))
                                    {
                                        attemptFailure = Fail(RoadExtensionMessages.Blocked(blockCode, reference, hit));
                                        retrySpot = hit;
                                        break;
                                    }
                                }
                            }
                            if (attemptFailure == null)
                            {
                                List<RoadStairSpan> shapedStairs = planned.Stairs.FindAll(s => !s.Existing);
                                for (int s = 0; s < shapedStairs.Count && attemptFailure == null; s++)
                                {
                                    StairPlan? stairPlan = shapedStairs[s].Plan;
                                    if (stairPlan == null) continue;
                                    for (int k = 0; k < stairPlan.Pieces.Count; k++)
                                    {
                                        StairPiece piece = stairPlan.Pieces[k];
                                        if (!piece.Walked) continue;
                                        var pt2 = new Vector2(piece.Position.x, piece.Position.z);
                                        if (snapshot.BlocksPoint(pt2, out RoadExtensionRefusalCode blockCode, out Vector2? hit))
                                        {
                                            attemptFailure = Fail(RoadExtensionMessages.Blocked(blockCode, reference, hit));
                                            retrySpot = hit;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (attemptFailure == null)
                        break;

                    firstFailure ??= attemptFailure;
                    // Going on from a road found before did not do: nothing to learn, the road is searched afresh next.
                    if (onwardRoute != null) return firstFailure;
                    // The generator has searched round what refuses its road already.
                    if (line == SearchLine.Generated) return firstFailure;

                    // A staircase that would not lay there is not asked for again: gone round.
                    if (planned != null && planned.Stop != RoadNetworkGenerator.PlanStop.Staircase
                        && attemptFailure?.Refusal?.Code is RoadExtensionRefusalCode.TooSteep or RoadExtensionRefusalCode.EarthworkTooDeep)
                        OpenToStairs(retrySpot ?? coarse[coarse.Count / 2]);
                    bool learnedNew = savedAlone || opened;
                    void Learn(RoadCrossing c)
                    {
                        void Add(Vector2 from, Vector2 to)
                        {
                            var jump = new LearnedBannedJump(from, to, c.ValleyJump);
                            lessons.Ban(netVersion, jump);
                            activeBannedJumps.Add(jump);
                        }
                        Add(c.FromBank, c.ToBank);
                        if (c.Searched != null)
                            foreach (var (from, to) in c.Searched) Add(from, to);
                        learnedNew = true;
                    }
                    if (planned != null && planned.Unmet != null)
                        Learn(planned.Unmet);
                    if (retrySpot.HasValue)
                    {
                        Vector2 spot = retrySpot.Value;
                        // If the refusal landed on or near a planned crossing, ban that jump specifically.
                        if (planned != null && planned.Crossings != null)
                        {
                            for (int cIdx = 0; cIdx < planned.Crossings.Count; cIdx++)
                            {
                                RoadCrossing c = planned.Crossings[cIdx];
                                if ((c.Center - spot).sqrMagnitude <= 400f
                                    || (c.FromBank - spot).sqrMagnitude <= 400f
                                    || (c.ToBank - spot).sqrMagnitude <= 400f)
                                    Learn(c);
                            }
                        }

                        if (!opened && IsRetryableMidRouteSpot(spot, marks))
                        {
                            lessons.Avoid(netVersion, spot, AvoidSpotRadiusMeters);
                            activeAvoidSpots.Add(new LearnedAvoidSpot(spot, AvoidSpotRadiusMeters));
                            learnedNew = true;
                        }
                    }

                    if (!learnedNew || attempt >= MaxDetourRetries || !savedAlone && !opened && !withoutStairs && !fullEffort && retrySw.ElapsedMilliseconds >= DetourRetryTimeBudgetMs)
                        return firstFailure;
                }

                if (written == null || written.Own.Count == 0 || planned == null)
                    return firstFailure ?? Fail(RoadExtensionMessages.AlreadyConnected(marks[0]));

                List<RoadSpatialGrid.PlannedPath> ownPaths = written.Own;
                List<RoadCrossing> crossings = OwnCrossings(written);
                List<RoadStairSpan> newStairs = planned.Stairs.FindAll(s => !s.Existing);

                List<PreviewDot> dots = BuildPreviewDots(written, newStairs, world, networkRules, turned);
                if (hasLiveTail)
                    TagLiveTailDots(dots, fullPath, effectivePinned == 0 ? -1 : pinnedEndFullPathIdx);
                List<RockClearance> clearances = RockClearances.Planned(written, world, networkRules);
                HashSet<Vector2s> zones = ManualRoads.ZonesReached(written.Footprint, crossings, networkRules);
                // Judged and priced as the server will (JudgeBuilt), keeping red preview dots visible so
                // players can see where the over-limit/refused route went (like Factorio rails).
                PlayerRoadVerifier.BuiltRoad road = PlayerRoadVerifier.JudgeBuilt(settings, written, newStairs, coarse, marks[0], playerId, reference, world, networkRules);
                (float totalLength, PlayerRoadCostBreakdown cost) = (road.Length, road.Cost);
                if (road.Refusal != null)
                {
                    MarkRefusedDots(dots, road.Refusal.Code == RoadExtensionRefusalCode.ExceedsMaxLength ? settings.MaxExtensionLength : 0f);
                    ClientPlanOutcome refused = Fail(road.Refusal, dots, totalLength, cost);
                    (refused.Clearances, refused.Zones) = (clearances, zones);
                    return refused;
                }

                return new ClientPlanOutcome
                {
                    Success = true,
                    Dots = dots,
                    Clearances = clearances,
                    Zones = zones,
                    CoarsePath = coarse,
                    StairSteps = stairSteps,
                    PlannedMarks = new List<Vector2>(marks),
                    Cost = cost,
                    LengthMeters = totalLength,
                    StubMeters = StubLeftBy(coarse, out Vector2 looseEnd),
                    LooseEnd = looseEnd,
                    PinnedLengthMeters = hasLiveTail ? Mathf.Min(totalLength, pinnedLengthApprox) : totalLength,
                    HasLiveTail = hasLiveTail,
                    BridgeCount = road.BridgeSpans.Count,
                    StairCount = newStairs.Count,
                    NetworkVersion = netVersion,
                    Line = line,
                    Closer = closer,
                };
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadClientPlanner] RunClientPlan exception: {ex}");
            return Fail(RoadExtensionMessages.PathVerificationFailed(reference, null));
        }
        finally
        {
            BiomeBlendedHeight.EndHeights(heights);
        }
    }

    private static List<RoadLocationProtection.Footprint> BuildKeepOutOverlay(PlayerRoadSnapshot snapshot, float clearance)
    {
        const float minOverlayRadius = 0.05f;
        var list = new List<RoadLocationProtection.Footprint>(snapshot.AnonymousPoiCircles.Count + snapshot.ForeignWardCircles.Count);
        for (int i = 0; i < snapshot.AnonymousPoiCircles.Count; i++)
        {
            AnonymousPoiCircle poi = snapshot.AnonymousPoiCircles[i];
            if (poi.ClearanceRadius > 0f && ManualRoadDraft.IsFinite(poi.X) && ManualRoadDraft.IsFinite(poi.Z) && ManualRoadDraft.IsFinite(poi.ClearanceRadius))
                list.Add(new RoadLocationProtection.Footprint(new Vector2(poi.X, poi.Z), Mathf.Max(minOverlayRadius, poi.ClearanceRadius - clearance)));
        }
        for (int i = 0; i < snapshot.ForeignWardCircles.Count; i++)
        {
            AnonymousWardCircle ward = snapshot.ForeignWardCircles[i];
            if (ward.Radius > 0f && ManualRoadDraft.IsFinite(ward.X) && ManualRoadDraft.IsFinite(ward.Z) && ManualRoadDraft.IsFinite(ward.Radius))
                list.Add(new RoadLocationProtection.Footprint(new Vector2(ward.X, ward.Z), Mathf.Max(minOverlayRadius, ward.Radius - clearance)));
        }
        return list;
    }

    private static List<RoadLocationProtection.Footprint> BuildSearchKeepOutOverlay(
        PlayerRoadSnapshot snapshot,
        float clearance,
        IReadOnlyList<Vector2> marks,
        IReadOnlyList<LearnedAvoidSpot> activeAvoidSpots)
    {
        const float minOverlayRadius = 0.05f;
        const float searchRimPad = 0.75f;
        const float markClearMargin = 1.25f;

        bool AllMarksClearOf(Vector2 center, float radius)
        {
            float guard = radius + markClearMargin;
            float guardSq = guard * guard;
            for (int m = 0; m < marks.Count; m++)
                if ((marks[m] - center).sqrMagnitude <= guardSq) return false;
            return true;
        }

        var list = new List<RoadLocationProtection.Footprint>(
            snapshot.AnonymousPoiCircles.Count + snapshot.ForeignWardCircles.Count + activeAvoidSpots.Count);
        for (int i = 0; i < snapshot.AnonymousPoiCircles.Count; i++)
        {
            AnonymousPoiCircle poi = snapshot.AnonymousPoiCircles[i];
            if (poi.ClearanceRadius > 0f && ManualRoadDraft.IsFinite(poi.X) && ManualRoadDraft.IsFinite(poi.Z) && ManualRoadDraft.IsFinite(poi.ClearanceRadius))
            {
                var c = new Vector2(poi.X, poi.Z);
                float pad = AllMarksClearOf(c, poi.ClearanceRadius) ? searchRimPad : 0f;
                list.Add(new RoadLocationProtection.Footprint(c, Mathf.Max(minOverlayRadius, poi.ClearanceRadius + pad - clearance)));
            }
        }
        for (int i = 0; i < snapshot.ForeignWardCircles.Count; i++)
        {
            AnonymousWardCircle ward = snapshot.ForeignWardCircles[i];
            if (ward.Radius > 0f && ManualRoadDraft.IsFinite(ward.X) && ManualRoadDraft.IsFinite(ward.Z) && ManualRoadDraft.IsFinite(ward.Radius))
            {
                var c = new Vector2(ward.X, ward.Z);
                float pad = AllMarksClearOf(c, ward.Radius) ? searchRimPad : 0f;
                list.Add(new RoadLocationProtection.Footprint(c, Mathf.Max(minOverlayRadius, ward.Radius + pad - clearance)));
            }
        }
        for (int a = 0; a < activeAvoidSpots.Count; a++)
        {
            LearnedAvoidSpot spot = activeAvoidSpots[a];
            list.Add(new RoadLocationProtection.Footprint(spot.Center, Mathf.Max(0.5f, spot.Radius - clearance)));
        }
        return list;
    }

    private static List<RoadCrossing> OwnCrossings(RoadNetworkGenerator.WrittenRoad written) => written.Stored.FindAll(c => !c.Invalid && !c.Shared);

    /// <summary>The dots of a road as it would be built, with its <paramref name="newStairs"/>: what the survey shows, and what the server keeps with the road's yard.</summary>
    internal static List<PreviewDot> BuildPreviewDots(RoadNetworkGenerator.WrittenRoad written, List<RoadStairSpan> newStairs, WorldGenerator world, RoadRules rules, bool turned) =>
        BuildPreviewDots(written.Own, OwnCrossings(written), newStairs, world, rules, turned);

    /// <summary>A planned road's dots, in the order it is walked (<see cref="AlongTheRoute"/>), from where it leaves the network: the other way
    /// round for a road planned from its far end (<paramref name="turned"/>, PlayerRoadVerifier.PlanPath).</summary>
    internal static List<PreviewDot> BuildPreviewDots(
        List<RoadSpatialGrid.PlannedPath> paths,
        List<RoadCrossing> crossings,
        List<RoadStairSpan> stairs,
        WorldGenerator world,
        RoadRules rules,
        bool turned = false)
    {
        var dots = new List<PreviewDot>();
        float along = 0f;
        foreach (var (road, bridge, stair, apart) in AlongTheRoute(paths, crossings, stairs))
        {
            int first = dots.Count;
            if (road != null) AppendRoadDots(road, dots, world);
            else if (bridge != null)
                AppendBridgeDots(dots, bridge.FromBank, bridge.ToBank, BridgeStructures.DeckHeight(bridge, world, rules));
            else AppendStairDots(stair!, dots);
            if (apart && dots.Count > first) dots[first] = dots[first] with { Apart = true };
            float length = road != null ? PlayerRoadCost.LengthOf(road) : bridge != null ? PlayerRoadCost.LengthOf(bridge) : PlayerRoadCost.LengthOf(stair!);
            Measure(dots, first, along, length);
            along += length;
        }
        if (!turned) return dots;
        // What parts a dot from the one before it parts, the other way round, that one from it.
        var walked = new List<PreviewDot>(dots.Count);
        for (int i = dots.Count - 1; i >= 0; i--)
            walked.Add(dots[i] with { Along = along - dots[i].Along, Apart = i + 1 < dots.Count && dots[i + 1].Apart });
        return walked;
    }

    /// <summary>Gives the dots of one part of the road, from <paramref name="first"/> on, their <see cref="PreviewDot.Along"/>: the part starts at
    /// <paramref name="from"/> and counts for <paramref name="length"/>, shared out by the way over its dots.</summary>
    private static void Measure(List<PreviewDot> dots, int first, float from, float length)
    {
        float way = 0f;
        for (int i = first; i < dots.Count; i++)
        {
            if (i > first) way += Flat(dots[i - 1].Position, dots[i].Position);
            dots[i] = dots[i] with { Along = way };
        }
        for (int i = first; i < dots.Count; i++) dots[i] = dots[i] with { Along = from + (way > 0f ? length * (dots[i].Along / way) : 0f) };
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

    /// <summary>A planned road's own pieces, its bridges and its staircases in the order they are walked, each from the end the road comes
    /// to. The structures lie in the order the road's path is cut at them (RoadCrossing.FromIndex, RoadStairSpan.FromIndex, as
    /// RoadNetworkGenerator.PlanPieces cuts it), each past the piece planned to it and ahead of the piece planned on from it
    /// (RoadSpatialGrid.PlannedPath's marks at its ends); one whose neighbours lost their marks, where the road by it runs on a road laid
    /// before, where the least way lies between it and the pieces. Apart: what is between it and the one before is no part of this road.</summary>
    internal static List<(RoadSpatialGrid.PlannedPath? road, RoadCrossing? bridge, RoadStairSpan? stair, bool apart)> AlongTheRoute(
        List<RoadSpatialGrid.PlannedPath> paths, List<RoadCrossing> crossings, List<RoadStairSpan> stairs)
    {
        List<RoadSpatialGrid.PlannedPath> pieces = paths.FindAll(p => p.Points.Count > 0);
        var structures = crossings.Where(c => !c.Invalid && BridgeStructures.HasDeck(c))
            .Select(c => (at: c.FromIndex, from: c.FromBank, to: c.ToBank, bridge: (RoadCrossing?)c, stair: (RoadStairSpan?)null))
            .Concat(stairs.Select(s => (at: s.FromIndex, from: s.FromPoint, to: s.ToPoint, bridge: (RoadCrossing?)null, stair: (RoadStairSpan?)s)))
            .OrderBy(s => s.at).ToList();
        bool Meets(int s, int piece, bool atStart)
        {
            RoadSpatialGrid.PlannedPath p = pieces[piece];
            return structures[s].bridge is RoadCrossing c
                ? ReferenceEquals(atStart ? p.CrossingAtStart : p.CrossingAtEnd, c)
                : ReferenceEquals((atStart ? p.StairAtStart : p.StairAtEnd)?.Stair, structures[s].stair);
        }
        static Vector2 Last(RoadSpatialGrid.PlannedPath p) => p.Points[p.Points.Count - 1];

        // The piece each structure lies ahead of.
        var ahead = new int[structures.Count];
        for (int s = 0; s < ahead.Length; s++)
        {
            ahead[s] = -1;
            for (int p = pieces.Count - 1; p >= 0 && ahead[s] < 0; p--) if (Meets(s, p, atStart: false)) ahead[s] = p + 1;
            for (int p = 0; p < pieces.Count && ahead[s] < 0; p++) if (Meets(s, p, atStart: true)) ahead[s] = p;
        }
        for (int s = 0; s < ahead.Length; s++)
        {
            int least = s > 0 ? ahead[s - 1] : 0;
            if (ahead[s] >= 0) { ahead[s] = Math.Max(ahead[s], least); continue; }
            int most = pieces.Count;
            for (int n = s + 1; n < ahead.Length; n++) if (ahead[n] >= 0) { most = Math.Max(least, ahead[n]); break; }
            float way = float.PositiveInfinity;
            for (int p = least; p <= most; p++)
            {
                float before = p > 0 ? Vector2.Distance(Last(pieces[p - 1]), structures[s].from) : 0f;
                if (s > 0 && ahead[s - 1] == p) before = Vector2.Distance(structures[s - 1].to, structures[s].from);
                float after = p < pieces.Count ? Vector2.Distance(structures[s].to, pieces[p].Points[0]) : 0f;
                if (before + after < way) (way, ahead[s]) = (before + after, p);
            }
        }

        var along = new List<(RoadSpatialGrid.PlannedPath?, RoadCrossing?, RoadStairSpan?, bool)>(pieces.Count + structures.Count);
        Vector2? end = null;
        int laid = 0;
        for (int p = 0; p <= pieces.Count; p++)
        {
            for (; laid < ahead.Length && ahead[laid] == p; laid++)
            {
                var (_, from, to, bridge, stair) = structures[laid];
                bool met = p > 0 && Meets(laid, p - 1, atStart: false);
                along.Add((null, bridge, stair, !met && end is Vector2 e && Vector2.Distance(e, from) > RoadRidges.Link));
                end = to;
            }
            if (p == pieces.Count) break;
            bool on = laid > 0 && ahead[laid - 1] == p && Meets(laid - 1, p, atStart: true);
            along.Add((pieces[p], null, null, !on && end is Vector2 before && Vector2.Distance(before, pieces[p].Points[0]) > RoadRidges.Link));
            end = Last(pieces[p]);
        }
        return along;
    }

    private static void AppendRoadDots(RoadSpatialGrid.PlannedPath path, List<PreviewDot> dots, WorldGenerator world)
    {
        float accum = 0f;
        for (int i = 0; i < path.Points.Count; i++)
        {
            Vector2 pt = path.Points[i];
            if (i > 0) accum += Vector2.Distance(path.Points[i - 1], pt);
            if (accum < PreviewDotSpacing && i != 0 && i != path.Points.Count - 1) continue;
            accum = 0f;

            float natH = RoadNetworkGenerator.GroundBeforeRoads(pt.x, pt.y, world);
            float roadH = i < path.Heights.Count ? path.Heights[i] : natH;
            PreviewDotKind kind = Mathf.Abs(roadH - natH) > PlayerRoadCost.HeavyEarthworkThreshold
                ? PreviewDotKind.HeavyEarthwork
                : PreviewDotKind.Standard;
            dots.Add(new PreviewDot(new Vector3(pt.x, roadH + PreviewDotHoverHeight, pt.y), kind));
        }
    }

    /// <summary>A bridge's dots, straight from <paramref name="from"/> to <paramref name="to"/> on its deck.</summary>
    private static void AppendBridgeDots(List<PreviewDot> dots, Vector2 from, Vector2 to, float height)
    {
        int steps = Math.Max(2, Mathf.CeilToInt(Vector2.Distance(from, to) / PreviewDotSpacing));
        for (int s = 0; s <= steps; s++)
        {
            Vector2 pt = Vector2.Lerp(from, to, s / (float)steps);
            dots.Add(new PreviewDot(new Vector3(pt.x, height + PreviewDotHoverHeight, pt.y), PreviewDotKind.Bridge, Stand: PreviewDotStand.Deck));
        }
    }

    /// <summary>A staircase's dots along the line it is walked (<see cref="StairWalkLine"/>), one at each of its points and between them
    /// about a stair's run apart.</summary>
    private static void AppendStairDots(RoadStairSpan st, List<PreviewDot> dots)
    {
        List<Vector3> corners = StairWalkLine.Of(st);
        HashSet<int> kept = StairWalkLine.Kept(corners);
        for (int c = 0; c < corners.Count; c++)
        {
            int steps = c == 0 ? 1 : Math.Max(1, Mathf.RoundToInt(Vector3.Distance(corners[c - 1], corners[c]) / StairLayout.PieceRun));
            for (int s = 1; s <= steps; s++)
                dots.Add(new PreviewDot((c == 0 ? corners[0] : Vector3.Lerp(corners[c - 1], corners[c], s / (float)steps)) + Vector3.up * PreviewDotHoverHeight,
                    PreviewDotKind.Stair, Stand: s == steps && kept.Contains(c) ? PreviewDotStand.StairCorner : PreviewDotStand.Stairs));
        }
    }

    /// <summary>Marks what of a road is refused: all past its first <paramref name="validPrefixMeters"/>, the whole of it for none.</summary>
    internal static void MarkRefusedDots(List<PreviewDot> dots, float validPrefixMeters)
    {
        for (int i = 0; i < dots.Count; i++)
            if (validPrefixMeters <= 0f || dots[i].Along > validPrefixMeters) dots[i] = dots[i] with { Kind = PreviewDotKind.Refused };
    }

    /// <summary>The dots shown of <paramref name="outcome"/>, copied, as a plan kept is shown again as it was made: its own, or where it
    /// <see cref="ClientPlanOutcome.LeavesStaked"/> those of the road <paramref name="staked"/>, or with no plan kept of that, of the part of it among
    /// those <paramref name="shown"/> before.</summary>
    internal static List<PreviewDot> DotsShown(ClientPlanOutcome outcome, ClientPlanOutcome? staked, IEnumerable<PreviewDot> shown) =>
        outcome.LeavesStaked && staked == null ? StakedDots(shown) : new List<PreviewDot>((outcome.LeavesStaked ? staked! : outcome).Dots);

    /// <summary>The dots of the staked road among <paramref name="dots"/>: none past the last stake's road.</summary>
    internal static List<PreviewDot> StakedDots(IEnumerable<PreviewDot> dots)
    {
        var staked = new List<PreviewDot>();
        bool left = false;
        foreach (PreviewDot dot in dots)
        {
            if (!dot.IsLiveTail) staked.Add(left && staked.Count > 0 ? dot with { Apart = true } : dot);
            left = dot.IsLiveTail;
        }
        return staked;
    }

    private static void TagLiveTailDots(List<PreviewDot> dots, List<Vector2> fullPath, int pinnedEndIdx)
    {
        if (pinnedEndIdx < 0 || fullPath.Count == 0)
        {
            for (int i = 0; i < dots.Count; i++)
                dots[i] = dots[i] with { IsLiveTail = true };
            return;
        }
        for (int i = 0; i < dots.Count; i++)
        {
            Vector2 p = new(dots[i].Position.x, dots[i].Position.z);
            int bestIdx = 0;
            float bestDistSq = float.MaxValue;
            for (int j = 0; j < fullPath.Count; j++)
            {
                float dSq = (fullPath[j] - p).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = j;
                }
            }
            if (bestIdx > pinnedEndIdx)
                dots[i] = dots[i] with { IsLiveTail = true };
        }
    }

    private static bool IsOnSnapshotStructureSpan(Vector2 p, PlayerRoadSnapshot snapshot, float halfWidth)
    {
        for (int i = 0; i < snapshot.ExistingCrossings.Count; i++)
        {
            SnapshotSpan s = snapshot.ExistingCrossings[i];
            float r = Mathf.Max(halfWidth, s.Width * 0.5f);
            if (Geometry2D.WithinSegment(p, new Vector2(s.FromX, s.FromZ), new Vector2(s.ToX, s.ToZ), r, r * r)) return true;
        }
        for (int i = 0; i < snapshot.ExistingStairRuns.Count; i++)
        {
            SnapshotSpan s = snapshot.ExistingStairRuns[i];
            float r = Mathf.Max(halfWidth, s.Width * 0.5f);
            if (Geometry2D.WithinSegment(p, new Vector2(s.FromX, s.FromZ), new Vector2(s.ToX, s.ToZ), r, r * r)) return true;
        }
        return false;
    }

    internal static int LearnedAvoidSpotCount => s_lessons.Spots;

    internal static int LearnedBannedJumpCount => s_lessons.Jumps;

    /// <summary>
    /// Refines the final sub-grid steps at the route's terminal endpoint so a road whose 8 m search cell landed up to
    /// 13.5 m away finishes cleanly at the exact aim/stake position across walkable ground.
    /// Intermediate pinned stakes remain untouched ("nearby" smooth 8 m grid guidance).
    /// </summary>
    private static void TryRefineFinalSubGridEnd(
        List<Vector2> fullPath,
        Vector2 exactEnd,
        WorldGenerator world,
        PlayerRoadSnapshot snapshot,
        RoadRules rules)
    {
        int n = fullPath.Count;
        if (n < 2) return;

        Vector2 last = fullPath[n - 1];
        float dist = Vector2.Distance(last, exactEnd);
        if (dist < 0.4f || dist > 13.5f) return;

        if (!RoadWater.Walked(world, exactEnd, rules)) return;

        Vector2 prev = fullPath[n - 2];
        Vector2 seg = last - prev;
        float segLen = seg.magnitude;

        // If exactEnd actually sits slightly behind the final 8 m grid cell along the incoming segment, replace
        // fullPath[n-1] directly instead of overshooting past it and doubling back.
        bool replaceLast = segLen > 1.0f
            && Vector2.Dot(exactEnd - last, seg * (1f / segLen)) < -0.35f * dist
            && Vector2.Distance(prev, exactEnd) < segLen
            && Vector2.Distance(prev, exactEnd) >= 1.5f;

        Vector2 fromPt = replaceLast ? prev : last;
        float span = Vector2.Distance(fromPt, exactEnd);
        if (span < 0.4f) return;

        if (snapshot.BlocksSegment(fromPt, exactEnd, out _, out _)) return;

        // Verify sub-steps (<= 3.5 m each) along the final tail stay on walkable land with roadable grade.
        int steps = Math.Max(1, Mathf.CeilToInt(span / 3.5f));
        float stepSpan = Math.Max(0.5f, span / steps);
        Vector2 prevStep = fromPt;
        float prevH = RoadNetworkGenerator.GroundBeforeRoads(prevStep.x, prevStep.y, world);
        var added = new List<Vector2>(steps);
        for (int s = 1; s <= steps; s++)
        {
            Vector2 nextStep = s == steps ? exactEnd : Vector2.Lerp(fromPt, exactEnd, (float)s / steps);
            if (!RoadWater.Walked(world, nextStep, rules)) return;
            float nextH = RoadNetworkGenerator.GroundBeforeRoads(nextStep.x, nextStep.y, world);
            if (Mathf.Abs(nextH - prevH) / stepSpan > 0.48f)
                return;
            added.Add(nextStep);
            prevStep = nextStep;
            prevH = nextH;
        }

        if (replaceLast)
            fullPath.RemoveAt(n - 1);
        for (int i = 0; i < added.Count; i++)
            fullPath.Add(added[i]);
    }

    private static List<Vector2> ResampleCoarse(List<Vector2> path, float stepMeters, Func<Vector2, Vector2, bool> isWhole)
    {
        if (path.Count <= 2) return PlayerRoadVerifier.EnsureMinPlanningPoints(new List<Vector2>(path), isWhole);

        // Preserve the exact RoadPathfinder polyline (every turn vertex and crossing bank) whenever it already
        // fits inside the commit payload cap; only drop near-duplicate points (< 0.5 m).
        var deduped = new List<Vector2>(path.Count) { path[0] };
        Vector2 last = path[0];
        for (int i = 1; i < path.Count - 1; i++)
        {
            if (Vector2.Distance(last, path[i]) >= 0.5f)
            {
                deduped.Add(path[i]);
                last = path[i];
            }
        }
        Vector2 end = path[path.Count - 1];
        if (Vector2.Distance(last, end) > 0.1f)
            deduped.Add(end);
        else if (deduped.Count >= 2)
            deduped[deduped.Count - 1] = end;

        if (deduped.Count <= PlayerRoadCommitRequest.MaxCoarsePathPoints)
            return PlayerRoadVerifier.EnsureMinPlanningPoints(deduped, isWhole);

        var result = new List<Vector2> { deduped[0] };
        Vector2 lastKept = deduped[0];
        for (int i = 1; i < deduped.Count - 1; i++)
        {
            // A viaduct is one step between its two banks, a staircase one from its foot: both ends are kept.
            bool structure = isWhole(deduped[i - 1], deduped[i]) || isWhole(deduped[i], deduped[i + 1]);
            if ((structure || Vector2.Distance(lastKept, deduped[i]) >= stepMeters) && result.Count < PlayerRoadCommitRequest.MaxCoarsePathPoints - 1)
            {
                result.Add(deduped[i]);
                lastKept = deduped[i];
            }
        }
        if (Vector2.Distance(lastKept, end) > 0.1f)
            result.Add(end);
        return PlayerRoadVerifier.EnsureMinPlanningPoints(result, isWhole);
    }

    /// <summary>Encodes placed stake coordinates into a compact, culture-invariant string for player custom data.</summary>
    internal static string SerializeStakes(IReadOnlyList<Vector2> marks)
    {
        if (marks == null || marks.Count == 0) return string.Empty;
        var sb = new System.Text.StringBuilder(marks.Count * 18);
        for (int i = 0; i < marks.Count; i++)
        {
            if (i > 0) sb.Append(';');
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{0:R},{1:R}", marks[i].x, marks[i].y);
        }
        return sb.ToString();
    }

    /// <summary>Decodes stake coordinates persisted by <see cref="SerializeStakes"/>, skipping invalid/out-of-world entries and capping at <paramref name="maxMarks"/>.</summary>
    internal static List<Vector2> DeserializeStakes(string? raw, int maxMarks)
    {
        var list = new List<Vector2>();
        if (string.IsNullOrWhiteSpace(raw) || maxMarks <= 0) return list;
        string[] parts = raw!.Split(';');
        for (int i = 0; i < parts.Length && list.Count < maxMarks; i++)
        {
            string[] xy = parts[i].Split(',');
            if (xy.Length != 2) continue;
            if (!float.TryParse(xy[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)
                || !float.TryParse(xy[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
                continue;
            var pt = new Vector2(x, z);
            if (!ManualRoadDraft.IsFinite(x) || !ManualRoadDraft.IsFinite(z) || !RoadConstants.InWorld(pt)) continue;
            list.Add(pt);
        }
        return list;
    }
}
