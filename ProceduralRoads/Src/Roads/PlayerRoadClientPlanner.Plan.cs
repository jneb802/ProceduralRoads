using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Visual kind of a 3D floating preview dot above a planned player road.</summary>
public enum PreviewDotKind : byte
{
    Standard = 0,
    HeavyEarthwork = 1,
    Bridge = 2,
    Stair = 3,
    Refused = 4,
}

/// <summary>One floating luminous preview marker along the planned road route.</summary>
public readonly record struct PreviewDot(Vector3 Position, PreviewDotKind Kind, bool IsLiveTail = false);

public static partial class PlayerRoadClientPlanner
{
    /// <summary>Extension-tuned client A* search budget (iterations).</summary>
    public const int ClientSearchBudget = 12_000;

    /// <summary>Spacing (metres) between floating 3D preview dots.</summary>
    public const float PreviewDotSpacing = 3f;

    /// <summary>Height offset (metres) above finished road height for floating preview dots.</summary>
    public const float PreviewDotHoverHeight = 0.6f;

    /// <summary>Coarse polyline resampling spacing (metres) sent to server verification.</summary>
    public const float CoarsePathStepMeters = 8f;

    private static volatile RoadPathfinder? s_activeFinder;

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
    private const int MaxDetourRetries = 2;
    private const long DetourRetryTimeBudgetMs = 260;

    private static readonly object s_learnedGate = new();
    private static List<LearnedAvoidSpot>? s_learnedAvoidSpots;
    private static List<LearnedBannedJump>? s_learnedBannedJumps;
    private static int s_learnedNetVersion = -1;

    /// <summary>Counts each spot or crossing newly learned or widened: a refused plan that raised it left another way to try. Once
    /// the lists are full, or a spot is at its widest, it rises no more.</summary>
    private static int s_learnedRevision;
    internal static int LearnedRevision { get { lock (s_learnedGate) return s_learnedRevision; } }

    internal static void ForgetLearned()
    {
        lock (s_learnedGate)
        {
            s_learnedAvoidSpots?.Clear();
            s_learnedBannedJumps?.Clear();
            s_learnedNetVersion = -1;
        }
    }

    private static void SnapshotLearnedAvoidances(
        int netVersion,
        IReadOnlyList<Vector2> marks,
        List<LearnedAvoidSpot> spotsOut,
        List<LearnedBannedJump> jumpsOut)
    {
        spotsOut.Clear();
        jumpsOut.Clear();
        lock (s_learnedGate)
        {
            if (s_learnedNetVersion != netVersion)
            {
                s_learnedAvoidSpots?.Clear();
                s_learnedBannedJumps?.Clear();
                s_learnedNetVersion = netVersion;
                return;
            }
            if (s_learnedAvoidSpots != null)
            {
                float rangeSq = LearnedSpotRangeMeters * LearnedSpotRangeMeters;
                for (int i = 0; i < s_learnedAvoidSpots.Count; i++)
                {
                    LearnedAvoidSpot spot = s_learnedAvoidSpots[i];
                    bool withinRange = false;
                    bool blocksMark = false;
                    float markGuard = spot.Radius + 8f;
                    float markGuardSq = markGuard * markGuard;
                    for (int m = 0; m < marks.Count; m++)
                    {
                        float dSq = (marks[m] - spot.Center).sqrMagnitude;
                        if (dSq <= rangeSq) withinRange = true;
                        if (dSq <= markGuardSq) { blocksMark = true; break; }
                    }
                    if (withinRange && !blocksMark)
                        spotsOut.Add(spot);
                }
            }
            if (s_learnedBannedJumps != null)
            {
                float rangeSq = LearnedSpotRangeMeters * LearnedSpotRangeMeters;
                for (int i = 0; i < s_learnedBannedJumps.Count; i++)
                {
                    LearnedBannedJump jump = s_learnedBannedJumps[i];
                    Vector2 mid = (jump.From + jump.To) * 0.5f;
                    for (int m = 0; m < marks.Count; m++)
                    {
                        if ((marks[m] - mid).sqrMagnitude <= rangeSq)
                        {
                            jumpsOut.Add(jump);
                            break;
                        }
                    }
                }
            }
        }
    }

    private static void RecordLearnedAvoidSpot(int netVersion, Vector2 center, float radius)
    {
        lock (s_learnedGate)
        {
            if (s_learnedNetVersion != netVersion)
            {
                s_learnedAvoidSpots?.Clear();
                s_learnedBannedJumps?.Clear();
                s_learnedNetVersion = netVersion;
            }
            s_learnedAvoidSpots ??= new List<LearnedAvoidSpot>();
            for (int i = 0; i < s_learnedAvoidSpots.Count; i++)
            {
                if ((s_learnedAvoidSpots[i].Center - center).sqrMagnitude <= 25f)
                {
                    // Refresh recency and slightly widen if the same spot failed again.
                    float widened = Mathf.Min(16f, Mathf.Max(s_learnedAvoidSpots[i].Radius, radius) + 2f);
                    if (widened > s_learnedAvoidSpots[i].Radius) s_learnedRevision++;
                    s_learnedAvoidSpots.RemoveAt(i);
                    s_learnedAvoidSpots.Add(new LearnedAvoidSpot(center, widened));
                    return;
                }
            }
            if (s_learnedAvoidSpots.Count >= MaxLearnedAvoidSpots)
                s_learnedAvoidSpots.RemoveAt(0);
            else
                s_learnedRevision++;
            s_learnedAvoidSpots.Add(new LearnedAvoidSpot(center, radius));
        }
    }

    private static void RecordLearnedBannedJump(int netVersion, LearnedBannedJump jump)
    {
        lock (s_learnedGate)
        {
            if (s_learnedNetVersion != netVersion)
            {
                s_learnedAvoidSpots?.Clear();
                s_learnedBannedJumps?.Clear();
                s_learnedNetVersion = netVersion;
            }
            s_learnedBannedJumps ??= new List<LearnedBannedJump>();
            for (int i = 0; i < s_learnedBannedJumps.Count; i++)
            {
                if (jump.Same(s_learnedBannedJumps[i])) return;
            }
            if (s_learnedBannedJumps.Count >= MaxLearnedBannedJumps)
                s_learnedBannedJumps.RemoveAt(0);
            else
                s_learnedRevision++;
            s_learnedBannedJumps.Add(jump);
        }
    }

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
        public List<Vector2> CoarsePath = new();
        public List<Vector2> PlannedMarks = new();
        public PlayerRoadCostBreakdown? Cost;
        public float LengthMeters;
        public float PinnedLengthMeters;
        public bool HasLiveTail;
        public int BridgeCount;
        public int StairCount;
        public int NetworkVersion;
    }

    /// <summary>Plans the road through <paramref name="marks"/>, the first <paramref name="pinnedCount"/> of them stakes.
    /// <paramref name="savedRoute"/>: the working route through those stakes (<see cref="PlayerRoadSavedRoutes"/>), kept as it is;
    /// only what comes after them is searched. With nothing after them it is checked again, and searched afresh where it no longer holds.</summary>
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
        List<Vector2>? savedRoute = null)
    {
        Vector2 reference = marks[0];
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
        };

        bool HasRoadWithin(Vector2 p, float reach) => RoadSpatialGrid.TryGetRoadHeightWithin(p, reach, out _);

        RoadExtensionRefusal? pre = PlayerRoadPolicy.CheckPreconditions(
            settings, mode, marks[0], marks, snapshot.IslandHasNetwork, snapshot.IslandIsStaging,
            HasRoadWithin, playerId, nowUnix);
        if (pre != null) return Fail(pre);

        // Quick check marks against anonymous POI circles & foreign wards in snapshot.
        for (int i = 0; i < marks.Count; i++)
        {
            if (snapshot.BlocksPoint(marks[i], out RoadExtensionRefusalCode blockCode, out Vector2? hit))
            {
                return Fail(blockCode == RoadExtensionRefusalCode.ProtectedLandmark
                    ? RoadExtensionMessages.ProtectedLandmark(reference, hit)
                    : RoadExtensionMessages.ForeignBuildOrWard(reference, hit));
            }
        }

        // Extension-tuned rules for fast client planning.
        RoadRules clientRules = PlayerRoadVerifier.CloneRulesWithCaps(
            networkRules,
            maxIter: ClientSearchBudget,
            stairLeg: Math.Min(networkRules.StairLegExpansions, PlayerRoadVerifier.VerifyStairLegExpansions),
            stairTotal: Math.Min(networkRules.StairTotalExpansions, PlayerRoadVerifier.VerifyStairTotalExpansions),
            stairStall: Math.Min(networkRules.StairStall, PlayerRoadVerifier.VerifyStairStall));

        float width = RoadConstants.RoadWidth;
        float clearance = RoadLocationProtection.Clearance(width);
        var foreignZoneSet = new HashSet<Vector2s>(snapshot.ForeignProtectedZones);

        BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(world);
        try
        {
            return RoadNetworkGenerator.GenerationScratch.ForManualSearch(() =>
            {
                ct.ThrowIfCancellationRequested();
                using IDisposable avoiding = NetworkCutoff.AvoidWhilePlanning(foreignZoneSet, RoadSpatialGrid.ZoneReach(width));
                using IDisposable prefilter = RoadNetworkGenerator.UsePlannedStructurePrefilter();
                List<RoadLocationProtection.Footprint> baseKeepOuts = BuildKeepOutOverlay(snapshot, clearance);
                using IDisposable existingStairs = StairStructures.UsePlanningOverlay(snapshot.ExistingStairRuns);
                using IDisposable existingWalkOns = WalkOn.UsePlanningOverlay(snapshot.ExistingWalkOns);

                var activeAvoidSpots = new List<LearnedAvoidSpot>();
                var activeBannedJumps = new List<LearnedBannedJump>();
                var activeOpenStairSpots = new List<Vector2>();
                SnapshotLearnedAvoidances(netVersion, marks, activeAvoidSpots, activeBannedJumps);

                var retrySw = System.Diagnostics.Stopwatch.StartNew();
                ClientPlanOutcome? firstFailure = null;
                List<Vector2> fullPath = new();
                int pinnedEndFullPathIdx = 0;
                float pinnedLengthApprox = 0f;
                List<Vector2> coarse = new();
                RoadRules verifyRules = PlayerRoadVerifier.BoundedVerifyRules(
                    PlayerRoadVerifier.WithWeathered(networkRules, PlayerRoadSettings.Weathered));
                RoadNetworkGenerator.RoadPlan planned = default!;
                RoadNetworkGenerator.WrittenRoad? written = null;

                for (int attempt = 0; attempt <= MaxDetourRetries; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    // The saved route as it is; alone and refused, the next attempt searches it afresh.
                    List<Vector2>? saved = attempt == 0 || hasLiveTail ? savedRoute : null;
                    bool savedAlone = saved != null && !hasLiveTail;
                    int firstLeg = saved != null ? effectivePinned : 1;

                    List<RoadLocationProtection.Footprint> coarseKeepOuts = BuildSearchKeepOutOverlay(snapshot, clearance, marks, activeAvoidSpots);

                    fullPath = new List<Vector2>();
                    pinnedEndFullPathIdx = 0;
                    pinnedLengthApprox = 0f;

                    using (RoadLocationProtection.UseKeepOutOverlay(coarseKeepOuts))
                    using (RoadNetworkGenerator.UseCrossingOverlay(snapshot.ExistingCrossings))
                    {
                        var finder = RoadNetworkGenerator.NewFinder(world, clearance, clientRules);
                        for (int j = 0; j < activeBannedJumps.Count; j++)
                            activeBannedJumps[j].Ban(finder);
                        if (activeOpenStairSpots.Count > 0)
                            finder.OpenToStairs(activeOpenStairSpots, RoadNetworkGenerator.TightTurnStairReachCells);
                        s_activeFinder = finder;

                        // The road on from each mark to the next; false where one has none.
                        bool TryLegs(out ClientPlanOutcome? refused)
                        {
                            refused = null;
                            finder.StopsAtItsGoal = true;
                            for (int i = firstLeg; i < marks.Count; i++)
                            {
                                ct.ThrowIfCancellationRequested();
                                List<Vector2>? leg = finder.FindPath(marks[i - 1], marks[i]);
                                if (leg == null || leg.Count < 2)
                                {
                                    refused = firstFailure ?? Fail(RoadExtensionMessages.TranslatePlannerRefusal(
                                        RoadSpatialGrid.LastRefusal, marks[i], reference, RoadConstants.MaxBridgeSpan, finder.LastSearchRanOut));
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
                                fullPath.AddRange(saved);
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
                                joinLeg = new List<Vector2>(saved);
                            }
                            else
                            {
                                float reach = (settings.MaxExtensionLength > 0f ? settings.MaxExtensionLength : 1500f) + 64f;
                                float reachSq = reach * reach;
                                float bridgeReach = PlayerRoadPolicy.CrossIslandBridgeReach(settings);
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
                                finder.StopsAtItsGoal = false;
                                ct.ThrowIfCancellationRequested();
                                joinLeg = finder.FindPathToNetwork(
                                    connectStart,
                                    PlayerRoadPolicy.AnchorSnapRadius,
                                    () => HasRoadWithin(connectStart, PlayerRoadPolicy.AnchorSnapRadius),
                                    hints,
                                    TargetAllowed);
                                if (joinLeg == null || joinLeg.Count < 2)
                                {
                                    if (HasRoadWithin(connectStart, PlayerRoadPolicy.AnchorSnapRadius))
                                        return firstFailure ?? Fail(RoadExtensionMessages.AlreadyConnected(connectStart));
                                    return firstFailure ?? Fail(RoadExtensionMessages.CannotConnectToNetwork(settings.MaxExtensionLength, reference, connectStart));
                                }
                                // Orient from existing road -> marks[0] so chaining outward continues naturally from marks[0].
                                joinLeg.Reverse();
                            }
                            fullPath.AddRange(joinLeg);
                            if (effectivePinned == firstLeg)
                                pinnedEndFullPathIdx = fullPath.Count - 1;

                            if (!TryLegs(out ClientPlanOutcome? refused)) return refused!;
                        }
                    }

                    // Sub-grid final 1-2 step finish ONLY at the route's final endpoint (leaving intermediate guide
                    // stakes on their smooth 8 m nearby path): closes the < 8 m grid gap straight to the exact stake.
                    if (!savedAlone && fullPath.Count >= 2 && marks.Count > 0)
                        TryRefineFinalSubGridEnd(fullPath, marks[marks.Count - 1], world, snapshot);

                    if (!hasLiveTail)
                        pinnedEndFullPathIdx = Math.Max(0, fullPath.Count - 1);
                    pinnedLengthApprox = 0f;
                    for (int i = 1; i <= pinnedEndFullPathIdx && i < fullPath.Count; i++)
                        pinnedLengthApprox += Vector2.Distance(fullPath[i - 1], fullPath[i]);

                    ct.ThrowIfCancellationRequested();

                    // Resample CoarsePath FIRST and run PlanSearchedPath + RoadRefusal on the EXACT same CoarsePath
                    // and BoundedVerifyRules (with ONLY real keep-outs, never synthetic learned-avoid circles) so
                    // client acceptance matches server verification 1:1.
                    coarse = ResampleCoarse(fullPath, CoarsePathStepMeters, (a, b) => PlayerRoadVerifier.IsViaductStep(a, b, world, networkRules));
                    if (coarse.Count < 2)
                        return firstFailure ?? Fail(RoadExtensionMessages.InvalidPath());

                    // Check for fine-planning / snapshot keep-out failure and attempt a self-healing detour around the refused spot.
                    Vector2? retrySpot = null;
                    ClientPlanOutcome? attemptFailure = null;
                    planned = default!;
                    written = null;

                    // Verify snapshot anonymous POIs & foreign wards along the exact coarse path sent to server.
                    for (int i = 1; i < coarse.Count; i++)
                    {
                        if (snapshot.BlocksSegment(coarse[i - 1], coarse[i], out RoadExtensionRefusalCode blockCode, out Vector2? hit))
                        {
                            attemptFailure = Fail(blockCode == RoadExtensionRefusalCode.ProtectedLandmark
                                ? RoadExtensionMessages.ProtectedLandmark(reference, hit)
                                : RoadExtensionMessages.ForeignBuildOrWard(reference, hit));
                            retrySpot = hit;
                            break;
                        }
                    }

                    if (attemptFailure == null)
                    {
                        RoadNetworkGenerator.Refusal? roadRefusal;
                        using (RoadLocationProtection.UseKeepOutOverlay(baseKeepOuts))
                        using (RoadNetworkGenerator.UseCrossingOverlay(snapshot.ExistingCrossings))
                        {
                            var verifyFinder = RoadNetworkGenerator.NewFinder(world, clearance, verifyRules);
                            verifyFinder.TakeViaductsFrom(coarse);
                            LocationLevelling.BeginRoad();

                            planned = RoadNetworkGenerator.PlanSearchedPath(
                                verifyFinder,
                                new List<Vector2>(coarse),
                                coarse[0], 0f,
                                coarse[coarse.Count - 1], 0f,
                                startPlaced: false, endPlaced: false,
                                startReached: false, endReached: false,
                                width,
                                default,
                                verifyRules,
                                marks: null);

                            roadRefusal = null;
                            written = null;
                            if (planned.Stop == RoadNetworkGenerator.PlanStop.Planned && planned.Plans != null && planned.Plans.Count > 0)
                            {
                                var candidate = new RoadNetworkGenerator.PlannedRoad
                                {
                                    Path = planned.Path,
                                    Plans = planned.Plans,
                                    Crossings = planned.Crossings,
                                    Stairs = planned.Stairs,
                                };
                                roadRefusal = RoadNetworkGenerator.RoadRefusal(candidate, out written, verifyRules);
                            }
                        }

                        if (planned.Stop == RoadNetworkGenerator.PlanStop.NothingBetween)
                        {
                            bool nearRoad = HasRoadWithin(marks[marks.Count - 1], PlayerRoadPolicy.AnchorSnapRadius + 6f);
                            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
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
                                || (rawEmpty != null && rawEmpty.IndexOf("switchback", StringComparison.OrdinalIgnoreCase) >= 0)
                                ? RoadSwitchbacks.LastRefusalAt
                                : null;
                            Vector2? saidAt = switchbackAt ?? RoadSpatialGrid.SaidAt ?? planned.Unmet?.Center;
                            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
                                $"[PlayerRoadClientPlanner] Plans empty attempt={attempt} raw='{rawEmpty}' at={saidAt} unmet={planned.Unmet?.Center} coarse={coarse.Count} start={coarse[0]} end={coarse[coarse.Count - 1]}");
                            retrySpot = saidAt;
                            if (switchbackAt.HasValue)
                            {
                                activeOpenStairSpots.Add(switchbackAt.Value);
                            }
                            else if (rawEmpty != null && rawEmpty.IndexOf("switchback", StringComparison.OrdinalIgnoreCase) >= 0 && coarse.Count >= 2)
                            {
                                activeOpenStairSpots.Add(coarse[coarse.Count / 2]);
                            }
                            attemptFailure = Fail(RoadExtensionMessages.TranslatePlannerRefusal(
                                rawEmpty, saidAt, reference, RoadConstants.MaxBridgeSpan));
                        }
                        else if (roadRefusal != null)
                        {
                            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
                                $"[PlayerRoadClientPlanner] RoadRefusal attempt={attempt} raw='{roadRefusal.Said}' at={roadRefusal.At} zones={roadRefusal.Zones.Count} coarse={coarse.Count} start={coarse[0]} end={coarse[coarse.Count - 1]}");
                            List<PreviewDot> refusedDots = BuildPreviewDots(
                                planned.Plans,
                                planned.Crossings.FindAll(c => !c.Invalid && !c.Shared),
                                planned.Stairs.FindAll(s => !s.Existing),
                                world,
                                networkRules);
                            if (hasLiveTail)
                                TagLiveTailDots(refusedDots, fullPath, effectivePinned == 0 ? -1 : pinnedEndFullPathIdx);
                            MarkRefusedDots(refusedDots, 0f);
                            float refusedLen = planned.Plans.Sum(p => p.TotalLength);
                            RoadExtensionRefusal translated = roadRefusal.Zones.Count > 0
                                ? RoadExtensionMessages.ForeignBuildOrWard(reference, roadRefusal.At)
                                : RoadExtensionMessages.TranslatePlannerRefusal(roadRefusal.Said, roadRefusal.At, reference, RoadConstants.MaxBridgeSpan);
                            attemptFailure = Fail(translated, refusedDots, refusedLen);
                            if (roadRefusal.Zones.Count == 0)
                            {
                                retrySpot = roadRefusal.At;
                                if (roadRefusal.Said is string refusalText
                                    && (refusalText.IndexOf("ridge", StringComparison.OrdinalIgnoreCase) >= 0
                                        || refusalText.IndexOf("trench", StringComparison.OrdinalIgnoreCase) >= 0
                                        || refusalText.IndexOf("earthwork", StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    activeOpenStairSpots.Add(roadRefusal.At);
                                }
                            }
                        }
                        else if (written == null || written.Own.Count == 0)
                        {
                            bool nearRoad = HasRoadWithin(marks[marks.Count - 1], PlayerRoadPolicy.AnchorSnapRadius + 6f);
                            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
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
                                        attemptFailure = Fail(blockCode == RoadExtensionRefusalCode.ProtectedLandmark
                                            ? RoadExtensionMessages.ProtectedLandmark(reference, hit)
                                            : RoadExtensionMessages.ForeignBuildOrWard(reference, hit));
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
                                            attemptFailure = Fail(blockCode == RoadExtensionRefusalCode.ProtectedLandmark
                                                ? RoadExtensionMessages.ProtectedLandmark(reference, hit)
                                                : RoadExtensionMessages.ForeignBuildOrWard(reference, hit));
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

                    bool learnedNew = savedAlone || activeOpenStairSpots.Count > 0 && attempt == 0;
                    void Learn(RoadCrossing c)
                    {
                        void Add(Vector2 from, Vector2 to)
                        {
                            var jump = new LearnedBannedJump(from, to, c.ValleyJump);
                            RecordLearnedBannedJump(netVersion, jump);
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

                        if (IsRetryableMidRouteSpot(spot, marks))
                        {
                            RecordLearnedAvoidSpot(netVersion, spot, AvoidSpotRadiusMeters);
                            activeAvoidSpots.Add(new LearnedAvoidSpot(spot, AvoidSpotRadiusMeters));
                            learnedNew = true;
                        }
                    }

                    if (!learnedNew || attempt >= MaxDetourRetries || !savedAlone && retrySw.ElapsedMilliseconds >= DetourRetryTimeBudgetMs)
                        return firstFailure;
                }

                if (written == null || written.Own.Count == 0 || planned == null)
                    return firstFailure ?? Fail(RoadExtensionMessages.AlreadyConnected(marks[0]));

                List<RoadSpatialGrid.PlannedPath> ownPaths = written.Own;
                List<RoadCrossing> crossings = written.Stored.FindAll(c => !c.Invalid && !c.Shared);
                List<RoadStairSpan> newStairs = planned.Stairs.FindAll(s => !s.Existing);

                float totalLength = PlayerRoadCost.MeasureRouteLength(ownPaths, crossings, newStairs);
                var bridgeSpans = crossings.Where(c => !c.Invalid && BridgeStructures.HasDeck(c))
                    .Select(c => Vector2.Distance(c.FromBank, c.ToBank)).ToList();

                var dense = new List<Vector2>();
                for (int p = 0; p < ownPaths.Count; p++) dense.AddRange(ownPaths[p].Points);

                List<PreviewDot> dots = BuildPreviewDots(ownPaths, crossings, newStairs, world, networkRules);
                if (hasLiveTail)
                    TagLiveTailDots(dots, fullPath, effectivePinned == 0 ? -1 : pinnedEndFullPathIdx);
                PlayerRoadCostBreakdown cost = PlayerRoadCost.ComputeFromPlan(
                    ownPaths, crossings, newStairs, world, settings.CostMultiplier, extraCostSpecs: null, rules: networkRules);

                // Check policy caps (using snapshot remaining meters on client), keeping red preview dots visible so
                // players can see where the over-limit/refused route went (like Factorio rails).
                RoadExtensionRefusal? policyRef = PlayerRoadPolicy.CheckPlannedRoute(
                    settings,
                    dense,
                    totalLength,
                    bridgeSpans,
                    newStairs.Count,
                    HasRoadWithin,
                    pt => RoadSpatialGrid.TryDistanceToGeneratedRoad(pt, out float d) ? d : (float?)null,
                    playerId,
                    snapshot.IslandKey,
                    reference,
                    nowUnix);
                if (policyRef != null)
                {
                    MarkRefusedDots(dots, policyRef.Code == RoadExtensionRefusalCode.ExceedsMaxLength ? settings.MaxExtensionLength : 0f);
                    return Fail(policyRef, dots, totalLength, cost);
                }

                if (!freeBuild && snapshot.RemainingPlayerMeters >= 0f && totalLength > snapshot.RemainingPlayerMeters)
                {
                    MarkRefusedDots(dots, snapshot.RemainingPlayerMeters);
                    return Fail(RoadExtensionMessages.QuotaPlayerExceeded(
                        Mathf.Max(0f, settings.MaxMetersPerPlayer - snapshot.RemainingPlayerMeters),
                        settings.MaxMetersPerPlayer, totalLength), dots, totalLength, cost);
                }
                if (!freeBuild && snapshot.RemainingIslandMeters >= 0f && totalLength > snapshot.RemainingIslandMeters)
                {
                    MarkRefusedDots(dots, snapshot.RemainingIslandMeters);
                    return Fail(RoadExtensionMessages.QuotaIslandExceeded(
                        Mathf.Max(0f, settings.MaxMetersPerIsland - snapshot.RemainingIslandMeters),
                        settings.MaxMetersPerIsland, totalLength), dots, totalLength, cost);
                }

                return new ClientPlanOutcome
                {
                    Success = true,
                    Dots = dots,
                    CoarsePath = coarse,
                    PlannedMarks = new List<Vector2>(marks),
                    Cost = cost,
                    LengthMeters = totalLength,
                    PinnedLengthMeters = hasLiveTail ? Mathf.Min(totalLength, pinnedLengthApprox) : totalLength,
                    HasLiveTail = hasLiveTail,
                    BridgeCount = bridgeSpans.Count,
                    StairCount = newStairs.Count,
                    NetworkVersion = netVersion,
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

    internal static List<PreviewDot> BuildPreviewDots(
        List<RoadSpatialGrid.PlannedPath> paths,
        List<RoadCrossing> crossings,
        List<RoadStairSpan> stairs,
        WorldGenerator world,
        RoadRules rules)
    {
        var dots = new List<PreviewDot>();
        float accum = PreviewDotSpacing;
        for (int p = 0; p < paths.Count; p++)
        {
            RoadSpatialGrid.PlannedPath path = paths[p];
            for (int i = 0; i < path.Points.Count; i++)
            {
                Vector2 pt = path.Points[i];
                if (i > 0) accum += Vector2.Distance(path.Points[i - 1], pt);
                if (accum < PreviewDotSpacing && i != 0 && i != path.Points.Count - 1) continue;
                accum = 0f;

                float roadH = i < path.Heights.Count ? path.Heights[i] : RoadNetworkGenerator.GroundBeforeRoads(pt.x, pt.y, world);
                float natH = RoadNetworkGenerator.GroundBeforeRoads(pt.x, pt.y, world);
                PreviewDotKind kind = Mathf.Abs(roadH - natH) > PlayerRoadCost.HeavyEarthworkThreshold
                    ? PreviewDotKind.HeavyEarthwork
                    : PreviewDotKind.Standard;
                dots.Add(new PreviewDot(new Vector3(pt.x, roadH + PreviewDotHoverHeight, pt.y), kind));
            }
        }

        // Cyan dots along bridge crossings.
        for (int i = 0; i < crossings.Count; i++)
        {
            RoadCrossing c = crossings[i];
            if (c.Invalid || !BridgeStructures.HasDeck(c)) continue;
            float span = Vector2.Distance(c.FromBank, c.ToBank);
            int steps = Math.Max(2, Mathf.CeilToInt(span / PreviewDotSpacing));
            float deckY = BridgeStructures.DeckHeight(c, world, rules) + PreviewDotHoverHeight;
            for (int s = 0; s <= steps; s++)
            {
                float t = s / (float)steps;
                Vector2 pt = Vector2.Lerp(c.FromBank, c.ToBank, t);
                dots.Add(new PreviewDot(new Vector3(pt.x, deckY, pt.y), PreviewDotKind.Bridge));
            }
        }

        // Violet dots along staircase runs: trace actual planned walking pieces (e.g. switchback turns) when populated,
        // falling back to a straight FromPoint -> ToPoint line otherwise.
        for (int i = 0; i < stairs.Count; i++)
        {
            RoadStairSpan st = stairs[i];
            if (TryAppendFineStairDots(st, dots)) continue;

            float span = Vector2.Distance(st.FromPoint, st.ToPoint);
            int steps = Math.Max(2, Mathf.CeilToInt(span / PreviewDotSpacing));
            for (int s = 0; s <= steps; s++)
            {
                float t = s / (float)steps;
                Vector2 pt = Vector2.Lerp(st.FromPoint, st.ToPoint, t);
                float h = Mathf.Lerp(st.FromHeight, st.ToHeight, t);
                dots.Add(new PreviewDot(new Vector3(pt.x, h + PreviewDotHoverHeight, pt.y), PreviewDotKind.Stair));
            }
        }

        return dots;
    }

    private static bool TryAppendFineStairDots(RoadStairSpan st, List<PreviewDot> dots)
    {
        List<StairPiece>? pieces = st.Plan?.Pieces;
        if (pieces == null || pieces.Count == 0) return false;

        // Collect centreline points of walked pieces, pairing consecutive twin-lane row pieces (4 m stairs) onto their centre.
        var centres = new List<Vector3>();
        for (int k = 0; k < pieces.Count; k++)
        {
            StairPiece p = pieces[k];
            if (!p.Walked) continue;

            float surfaceY = RoadStairRuns.Surface(StairRun.LaidPiece(p));
            Vector3 pos = new(p.Position.x, surfaceY + PreviewDotHoverHeight, p.Position.z);

            if (k + 1 < pieces.Count)
            {
                StairPiece next = pieces[k + 1];
                if (next.Walked && next.Kind == p.Kind && Mathf.Abs(next.Position.y - p.Position.y) < 0.05f)
                {
                    float dx = next.Position.x - p.Position.x;
                    float dz = next.Position.z - p.Position.z;
                    if (dx * dx + dz * dz <= 6.25f) // <= 2.5 m twin-lane row pair
                    {
                        float nextY = RoadStairRuns.Surface(StairRun.LaidPiece(next));
                        pos = new Vector3((p.Position.x + next.Position.x) * 0.5f, (surfaceY + nextY) * 0.5f + PreviewDotHoverHeight, (p.Position.z + next.Position.z) * 0.5f);
                        k++;
                    }
                }
            }
            centres.Add(pos);
        }

        if (centres.Count == 0) return false;

        const float minStairDotSpacing = 2.0f;
        Vector3 lastEmitted = centres[0];
        dots.Add(new PreviewDot(lastEmitted, PreviewDotKind.Stair));
        for (int c = 1; c < centres.Count; c++)
        {
            Vector3 cur = centres[c];
            bool isLast = c == centres.Count - 1;
            if (Vector3.Distance(lastEmitted, cur) >= minStairDotSpacing || (isLast && Vector3.Distance(lastEmitted, cur) > 0.5f))
            {
                dots.Add(new PreviewDot(cur, PreviewDotKind.Stair));
                lastEmitted = cur;
            }
        }
        return true;
    }

    private static void MarkRefusedDots(List<PreviewDot> dots, float validPrefixMeters)
    {
        if (dots.Count == 0) return;
        if (validPrefixMeters <= 0f)
        {
            for (int i = 0; i < dots.Count; i++)
                dots[i] = new PreviewDot(dots[i].Position, PreviewDotKind.Refused, dots[i].IsLiveTail);
            return;
        }
        float accum = 0f;
        for (int i = 0; i < dots.Count; i++)
        {
            if (i > 0)
            {
                Vector3 prev = dots[i - 1].Position;
                Vector3 cur = dots[i].Position;
                float dx = cur.x - prev.x;
                float dz = cur.z - prev.z;
                accum += Mathf.Sqrt(dx * dx + dz * dz);
            }
            if (accum > validPrefixMeters)
                dots[i] = new PreviewDot(dots[i].Position, PreviewDotKind.Refused, dots[i].IsLiveTail);
        }
    }

    private static void TagLiveTailDots(List<PreviewDot> dots, List<Vector2> fullPath, int pinnedEndIdx)
    {
        if (pinnedEndIdx < 0 || fullPath.Count == 0)
        {
            for (int i = 0; i < dots.Count; i++)
                dots[i] = new PreviewDot(dots[i].Position, dots[i].Kind, IsLiveTail: true);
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
                dots[i] = new PreviewDot(dots[i].Position, dots[i].Kind, IsLiveTail: true);
        }
    }

    private static bool IsOnSnapshotStructureSpan(Vector2 p, PlayerRoadSnapshot snapshot, float halfWidth)
    {
        float marginSq = halfWidth * halfWidth;
        for (int i = 0; i < snapshot.ExistingCrossings.Count; i++)
        {
            SnapshotSpan s = snapshot.ExistingCrossings[i];
            float r = Mathf.Max(halfWidth, s.Width * 0.5f);
            if (DistancePointToSpanSq(p, s) <= r * r) return true;
        }
        for (int i = 0; i < snapshot.ExistingStairRuns.Count; i++)
        {
            SnapshotSpan s = snapshot.ExistingStairRuns[i];
            float r = Mathf.Max(halfWidth, s.Width * 0.5f);
            if (DistancePointToSpanSq(p, s) <= r * r) return true;
        }
        return false;
    }

    private static float DistancePointToSpanSq(Vector2 p, SnapshotSpan s)
    {
        Vector2 a = new(s.FromX, s.FromZ);
        Vector2 b = new(s.ToX, s.ToZ);
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        float t = lenSq < 1e-4f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
        Vector2 proj = a + ab * t;
        return (p - proj).sqrMagnitude;
    }

    internal static int LearnedAvoidSpotCount
    {
        get { lock (s_learnedGate) return s_learnedAvoidSpots?.Count ?? 0; }
    }

    internal static int LearnedBannedJumpCount
    {
        get { lock (s_learnedGate) return s_learnedBannedJumps?.Count ?? 0; }
    }

    /// <summary>
    /// Refines only the final 1–2 sub-grid steps at the route's terminal endpoint so a road ending inside an 8 m
    /// pathfinder cell finishes cleanly at the exact stake position without snapping up to ~5.6 m away.
    /// Intermediate pinned stakes remain untouched ("nearby" smooth 8 m grid guidance).
    /// </summary>
    private static void TryRefineFinalSubGridEnd(
        List<Vector2> fullPath,
        Vector2 exactEnd,
        WorldGenerator world,
        PlayerRoadSnapshot snapshot)
    {
        int n = fullPath.Count;
        if (n < 2) return;

        Vector2 last = fullPath[n - 1];
        float dist = Vector2.Distance(last, exactEnd);
        if (dist < 0.4f || dist > 7.8f) return;

        if (!RoadWater.Walked(world, exactEnd)) return;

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

        // Verify 2 sub-steps along the final tail stay on land with gentle roadable grade (no cliff jump).
        Vector2 mid = Vector2.Lerp(fromPt, exactEnd, 0.5f);
        if (!RoadWater.Walked(world, mid)) return;

        float h0 = RoadNetworkGenerator.GroundBeforeRoads(fromPt.x, fromPt.y, world);
        float hMid = RoadNetworkGenerator.GroundBeforeRoads(mid.x, mid.y, world);
        float h1 = RoadNetworkGenerator.GroundBeforeRoads(exactEnd.x, exactEnd.y, world);
        float halfSpan = Math.Max(0.5f, span * 0.5f);
        if (Mathf.Abs(hMid - h0) / halfSpan > 0.42f || Mathf.Abs(h1 - hMid) / halfSpan > 0.42f)
            return;

        if (replaceLast)
        {
            fullPath[n - 1] = exactEnd;
        }
        else if (span > 4.0f)
        {
            fullPath.Add(mid);
            fullPath.Add(exactEnd);
        }
        else
        {
            fullPath.Add(exactEnd);
        }
    }

    private static List<Vector2> ResampleCoarse(List<Vector2> path, float stepMeters, Func<Vector2, Vector2, bool> isViaduct)
    {
        if (path.Count <= 2) return PlayerRoadVerifier.EnsureMinPlanningPoints(new List<Vector2>(path), isViaduct);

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
            return PlayerRoadVerifier.EnsureMinPlanningPoints(deduped, isViaduct);

        var result = new List<Vector2> { deduped[0] };
        Vector2 lastKept = deduped[0];
        for (int i = 1; i < deduped.Count - 1; i++)
        {
            // A viaduct is one step between its two banks: both are kept.
            bool bank = isViaduct(deduped[i - 1], deduped[i]) || isViaduct(deduped[i], deduped[i + 1]);
            if ((bank || Vector2.Distance(lastKept, deduped[i]) >= stepMeters) && result.Count < PlayerRoadCommitRequest.MaxCoarsePathPoints - 1)
            {
                result.Add(deduped[i]);
                lastKept = deduped[i];
            }
        }
        if (Vector2.Distance(lastKept, end) > 0.1f)
            result.Add(end);
        return PlayerRoadVerifier.EnsureMinPlanningPoints(result, isViaduct);
    }
}
