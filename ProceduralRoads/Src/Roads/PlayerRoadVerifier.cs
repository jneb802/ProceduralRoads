using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Compact client-to-server commit request (<c>ProceduralRoads.Extend.Commit1</c>).</summary>
public sealed class PlayerRoadCommitRequest
{
    public const int FormatVersion = 1;
    public const int MaxCoarsePathPoints = 256;
    public const int MaxGuideMarksPayload = 16;

    public string PlayerId { get; init; } = string.Empty;
    public long PeerId { get; init; }
    public int RequestId { get; init; }
    public int NetworkVersion { get; init; }
    public PlayerRoadMode Mode { get; init; }
    public Vector2 AnchorPoint { get; init; }
    public List<Vector2> GuideMarks { get; init; } = new();
    public List<Vector2> CoarsePath { get; init; } = new();
    public bool UseConstructionYard { get; init; }
    public bool ConfirmOwnZones { get; init; }
    public Vector2? YardPosition { get; init; }

    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(FormatVersion);
        w.Write(RequestId);
        w.Write(NetworkVersion);
        w.Write((byte)Mode);
        w.Write(AnchorPoint.x);
        w.Write(AnchorPoint.y);
        w.Write(UseConstructionYard);
        w.Write(ConfirmOwnZones);
        w.Write(YardPosition.HasValue);
        if (YardPosition.HasValue) { w.Write(YardPosition.Value.x); w.Write(YardPosition.Value.y); }
        int markCount = Math.Min(GuideMarks.Count, MaxGuideMarksPayload);
        w.Write(markCount);
        for (int i = 0; i < markCount; i++) { w.Write(GuideMarks[i].x); w.Write(GuideMarks[i].y); }
        int pathCount = Math.Min(CoarsePath.Count, MaxCoarsePathPoints);
        w.Write(pathCount);
        for (int i = 0; i < pathCount; i++) { w.Write(CoarsePath[i].x); w.Write(CoarsePath[i].y); }
        return ms.ToArray();
    }

    public static PlayerRoadCommitRequest Deserialize(byte[] data, string playerId, long peerId)
    {
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        int format = r.ReadInt32();
        if (format != FormatVersion)
            throw new InvalidDataException($"Unknown PlayerRoadCommitRequest format {format}");
        int requestId = r.ReadInt32();
        int netVer = r.ReadInt32();
        var mode = (PlayerRoadMode)r.ReadByte();
        Vector2 anchor = new(r.ReadSingle(), r.ReadSingle());
        bool useYard = r.ReadBoolean();
        bool confirmOwn = r.ReadBoolean();
        bool hasYardPos = r.ReadBoolean();
        Vector2? yardPos = hasYardPos ? new Vector2(r.ReadSingle(), r.ReadSingle()) : null;
        int markCount = r.ReadInt32();
        if (markCount < 0 || markCount > MaxGuideMarksPayload)
            throw new InvalidDataException($"Invalid guide mark count {markCount}");
        var marks = new List<Vector2>(markCount);
        for (int i = 0; i < markCount; i++) marks.Add(new Vector2(r.ReadSingle(), r.ReadSingle()));
        int pathCount = r.ReadInt32();
        if (pathCount < 0 || pathCount > MaxCoarsePathPoints)
            throw new InvalidDataException($"Invalid coarse path point count {pathCount}");
        var path = new List<Vector2>(pathCount);
        for (int i = 0; i < pathCount; i++) path.Add(new Vector2(r.ReadSingle(), r.ReadSingle()));
        if (ms.Position != ms.Length)
            throw new InvalidDataException("Trailing bytes in PlayerRoadCommitRequest");

        return new PlayerRoadCommitRequest
        {
            PlayerId = playerId,
            PeerId = peerId,
            RequestId = requestId,
            NetworkVersion = netVer,
            Mode = mode,
            AnchorPoint = anchor,
            GuideMarks = marks,
            CoarsePath = path,
            UseConstructionYard = useYard,
            ConfirmOwnZones = confirmOwn,
            YardPosition = yardPos,
        };
    }
}

/// <summary>Server-to-client response for a commit request.</summary>
public sealed class PlayerRoadCommitResponse
{
    public const int FormatVersion = 1;

    public int RequestId { get; init; }
    public bool Accepted { get; init; }
    public bool ConstructionYardPlaced { get; init; }
    public RoadExtensionRefusalCode RefusalCode { get; init; }
    public string Message { get; init; } = string.Empty;
    public Vector2? RefusalPoint { get; init; }
    public string ExtensionId { get; init; } = string.Empty;
    public string CostSummary { get; init; } = string.Empty;
    public float LengthMeters { get; init; }
    public int BridgeCount { get; init; }
    public int StairCount { get; init; }

    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(FormatVersion);
        w.Write(RequestId);
        w.Write(Accepted);
        w.Write(ConstructionYardPlaced);
        w.Write((int)RefusalCode);
        w.Write(Message ?? string.Empty);
        w.Write(RefusalPoint.HasValue);
        if (RefusalPoint.HasValue) { w.Write(RefusalPoint.Value.x); w.Write(RefusalPoint.Value.y); }
        w.Write(ExtensionId ?? string.Empty);
        w.Write(CostSummary ?? string.Empty);
        w.Write(LengthMeters);
        w.Write(BridgeCount);
        w.Write(StairCount);
        return ms.ToArray();
    }

    public static PlayerRoadCommitResponse Deserialize(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        int format = r.ReadInt32();
        if (format != FormatVersion)
            throw new InvalidDataException($"Unknown PlayerRoadCommitResponse format {format}");
        int requestId = r.ReadInt32();
        bool accepted = r.ReadBoolean();
        bool yardPlaced = r.ReadBoolean();
        var code = (RoadExtensionRefusalCode)r.ReadInt32();
        string msg = r.ReadString();
        bool hasPt = r.ReadBoolean();
        Vector2? pt = hasPt ? new Vector2(r.ReadSingle(), r.ReadSingle()) : null;
        string extId = r.ReadString();
        string cost = r.ReadString();
        float len = r.ReadSingle();
        int bridges = r.ReadInt32();
        int stairs = r.ReadInt32();
        return new PlayerRoadCommitResponse
        {
            RequestId = requestId,
            Accepted = accepted,
            ConstructionYardPlaced = yardPlaced,
            RefusalCode = code,
            Message = msg,
            RefusalPoint = pt,
            ExtensionId = extId,
            CostSummary = cost,
            LengthMeters = len,
            BridgeCount = bridges,
            StairCount = stairs,
        };
    }
}

/// <summary>Main-thread snapshot of authoritative server state handed to the single background verification worker.</summary>
public sealed class PlayerRoadVerificationInput
{
    public WorldGenerator World { get; init; } = null!;
    public RoadRules Rules { get; init; } = RoadRules.Default;
    public PlayerRoadSettings Settings { get; init; } = PlayerRoadSettings.Default;
    public Island? Island { get; init; }
    public string IslandKey { get; init; } = "island:none";
    public bool IslandHasNetwork { get; init; }
    public bool IslandIsStaging { get; init; }
    public HashSet<Vector2s> ForeignAvoidedZones { get; init; } = new();
    public HashSet<Vector2s> OwnChangedZones { get; init; } = new();
    /// <summary>2D world positions of this player's own non-refund structures within request bounds for proximity confirmation.</summary>
    public List<Vector2> OwnStructurePositions { get; init; } = new();
    public List<AnonymousWardCircle> ForeignWards { get; init; } = new();
    public int ExpectedNetworkVersion { get; init; }
    public long NowUnixUtc { get; init; }
    /// <summary>Optional custom distance-to-generated-road override for unit tests.</summary>
    public Func<Vector2, float?>? DistanceToGeneratedOverride { get; init; }
}

/// <summary>Result of authoritative server verification of a player road commit request.</summary>
public sealed class PlayerRoadVerificationResult
{
    public bool Accepted { get; init; }
    public RoadExtensionRefusal? Refusal { get; init; }
    public float LengthMeters { get; init; }
    public int BridgeCount { get; init; }
    public int StairCount { get; init; }
    public string VerifiedIslandKey { get; init; } = "island:none";
    public PlayerRoadCostBreakdown? Cost { get; init; }
    public ManualRoads.Plan? Plan { get; init; }
    public long ElapsedMs { get; init; }
}

/// <summary>
/// Bounded, authoritative server verification engine for player road extensions.
/// Feeds the client's <c>CoarsePath[]</c> directly into <see cref="RoadNetworkGenerator.PlanSearchedPath"/>
/// (and <see cref="RoadNetworkGenerator.PlanFromPath"/>) with tight server stair budgets and NO open-ended A*
/// and NO <see cref="RoadLifecycleManager.HoldsTheWorld"/> world freeze.
/// The one owner of server-side player road verification and bounded commit queuing (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadVerifier
{
    /// <summary>Maximum queued player commit verifications at once before refusing with ServerBusy.</summary>
    public const int MaxPendingCommits = 4;

    /// <summary>Maximum step distance (metres) permitted between consecutive client CoarsePath points.</summary>
    public const float MaxCoarseStepMeters = 36f;

    /// <summary>Tight staircase layout expansion caps during fast server verification.</summary>
    public const int VerifyStairLegExpansions = 400;
    public const int VerifyStairTotalExpansions = 1200;
    public const int VerifyStairStall = 150;

    /// <summary>Hard upper bound (metres) on coarse-path bounding extent even when <see cref="PlayerRoadSettings.MaxExtensionLength"/> is 0 (Free Build), preventing giant main-thread zone scans.</summary>
    public const float MaxBoundedRequestExtentMeters = 2000f;

    /// <summary>Horizontal proximity radius (metres) around the verified road centerline/crossings/stairs within which the player's own structures trigger an <see cref="RoadExtensionRefusalCode.OwnBuildConfirmation"/> prompt.</summary>
    public const float OwnBuildProximityMeters = 12f;

    /// <summary>ZDO bool key tagging vanilla material piles refunded by a cancelled/expired Construction Yard so they never trigger own-structure warnings.</summary>
    internal static readonly int YardRefundPileHash = "PR_YardRefundPile".GetStableHashCode();

    /// <summary>Returns true if <paramref name="zdo"/> is a vanilla material pile spawned by a cancelled or expired Construction Yard.</summary>
    internal static bool IsYardRefundPile(ZDO? zdo) => zdo != null && zdo.GetBool(YardRefundPileHash, false);

    /// <summary>
    /// Classifies a ZDO during player-road zone/proximity collection: ignores Construction Yards and the requesting
    /// player's own refunded material piles (<c>PR_YardRefundPile</c>), marks the player's other structures as own,
    /// and preserves foreign build/terrain protection unchanged.
    /// </summary>
    internal static void ClassifyPlayerBuildZdo(
        ZDO zdo,
        long requesterCreatorUid,
        int constructionYardPrefabHash,
        int terrainCompilerPrefabHash,
        Func<bool> isForeignTerrainCompiler,
        out bool isOwnStructure,
        out bool isForeignBuild)
    {
        isOwnStructure = false;
        isForeignBuild = false;
        if (zdo == null) return;

        int prefab = zdo.GetPrefab();
        if (prefab == constructionYardPrefabHash) return;

        if (prefab == terrainCompilerPrefabHash)
        {
            if (isForeignTerrainCompiler())
                isForeignBuild = true;
            return;
        }

        long creator = zdo.GetLong(ZDOVars.s_creator, 0L);
        if (creator == 0L) return;

        if (requesterCreatorUid != 0L && creator == requesterCreatorUid)
        {
            if (IsYardRefundPile(zdo)) return;
            isOwnStructure = true;
        }
        else
        {
            isForeignBuild = true;
        }
    }

    /// <summary>
    /// Fast O(1) pre-validation of client-submitted coordinates, counts, and bounding extent run on the server
    /// main thread BEFORE any zone enumeration or verification queue admission.
    /// </summary>
    public static bool PreValidateRequestBounds(
        PlayerRoadCommitRequest request,
        PlayerRoadSettings settings,
        out RoadExtensionRefusal? refusal)
    {
        refusal = null;
        PlayerRoadSettings clean = settings.Sanitized();
        if (!clean.Enabled)
        {
            refusal = RoadExtensionMessages.Disabled();
            return false;
        }
        if (request == null || !ManualRoadDraft.IsFinite(request.AnchorPoint.x) || !ManualRoadDraft.IsFinite(request.AnchorPoint.y) || !RoadConstants.InWorld(request.AnchorPoint))
        {
            refusal = RoadExtensionMessages.OutOfWorld();
            return false;
        }
        if (request.YardPosition is Vector2 yardPos
            && (!ManualRoadDraft.IsFinite(yardPos.x) || !ManualRoadDraft.IsFinite(yardPos.y) || !RoadConstants.InWorld(yardPos)))
        {
            refusal = RoadExtensionMessages.OutOfWorld();
            return false;
        }
        if (request.GuideMarks != null)
        {
            if (request.GuideMarks.Count > clean.MaxGuideMarks)
            {
                refusal = RoadExtensionMessages.TooManyGuideMarks(clean.MaxGuideMarks);
                return false;
            }
            for (int i = 0; i < request.GuideMarks.Count; i++)
            {
                Vector2 m = request.GuideMarks[i];
                if (!ManualRoadDraft.IsFinite(m.x) || !ManualRoadDraft.IsFinite(m.y) || !RoadConstants.InWorld(m))
                {
                    refusal = RoadExtensionMessages.OutOfWorld();
                    return false;
                }
            }
        }
        if (request.CoarsePath == null || request.CoarsePath.Count < 2 || request.CoarsePath.Count > PlayerRoadCommitRequest.MaxCoarsePathPoints)
        {
            refusal = RoadExtensionMessages.InvalidPath();
            return false;
        }

        float maxTotalLen = clean.MaxExtensionLength > 0f
            ? clean.MaxExtensionLength * 1.5f
            : MaxBoundedRequestExtentMeters * 1.5f;
        float maxExtent = clean.MaxExtensionLength > 0f
            ? Math.Min(RoadConstants.WorldRadius * 2f, clean.MaxExtensionLength * 1.5f + 64f)
            : MaxBoundedRequestExtentMeters;

        float minX = request.AnchorPoint.x, maxX = request.AnchorPoint.x;
        float minZ = request.AnchorPoint.y, maxZ = request.AnchorPoint.y;
        float totalLen = 0f;
        for (int i = 0; i < request.CoarsePath.Count; i++)
        {
            Vector2 p = request.CoarsePath[i];
            if (!ManualRoadDraft.IsFinite(p.x) || !ManualRoadDraft.IsFinite(p.y) || !RoadConstants.InWorld(p))
            {
                refusal = RoadExtensionMessages.OutOfWorld();
                return false;
            }
            if (p.x < minX) minX = p.x;
            if (p.x > maxX) maxX = p.x;
            if (p.y < minZ) minZ = p.y;
            if (p.y > maxZ) maxZ = p.y;
            if (maxX - minX > maxExtent || maxZ - minZ > maxExtent)
            {
                refusal = clean.MaxExtensionLength > 0f
                    ? RoadExtensionMessages.ExceedsMaxLength(Math.Max(maxX - minX, maxZ - minZ), clean.MaxExtensionLength, p)
                    : RoadExtensionMessages.InvalidPath();
                return false;
            }
            if (i > 0)
            {
                totalLen += Vector2.Distance(request.CoarsePath[i - 1], p);
                if (totalLen > maxTotalLen)
                {
                    refusal = clean.MaxExtensionLength > 0f
                        ? RoadExtensionMessages.ExceedsMaxLength(totalLen, clean.MaxExtensionLength, p)
                        : RoadExtensionMessages.InvalidPath();
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Builds bounded verification rules from the network's rules.</summary>
    public static RoadRules BoundedVerifyRules(RoadRules networkRules) => CloneRulesWithCaps(
        networkRules,
        maxIter: 1000,
        stairLeg: Math.Min(networkRules.StairLegExpansions, VerifyStairLegExpansions),
        stairTotal: Math.Min(networkRules.StairTotalExpansions, VerifyStairTotalExpansions),
        stairStall: Math.Min(networkRules.StairStall, VerifyStairStall));

    /// <summary>A copy of <paramref name="networkRules"/> with <see cref="RoadRules.Weathered"/> set to <paramref name="weathered"/>.</summary>
    internal static RoadRules WithWeathered(RoadRules networkRules, bool weathered)
    {
        if (networkRules.Weathered == weathered) return networkRules;
        return networkRules with { Weathered = weathered };
    }

    internal static RoadRules CloneRulesWithCaps(RoadRules src, int maxIter, int stairLeg, int stairTotal, int stairStall) =>
        src with
        {
            PathfindingMaxIterations = maxIter, StairLegExpansions = stairLeg, StairTotalExpansions = stairTotal,
            StairStall = stairStall,
        };

    /// <summary>
    /// Verifies a client-submitted <paramref name="request"/> against authoritative server world, road grid,
    /// POI protection, foreign wards/zones, policy limits, and computes authoritative material cost.
    /// Safe to execute on a single background verification worker without holding the world.
    /// </summary>
    public static PlayerRoadVerificationResult VerifyCoarsePath(
        PlayerRoadCommitRequest request,
        PlayerRoadVerificationInput input,
        CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        ct.ThrowIfCancellationRequested();
        PlayerRoadSettings settings = input.Settings.Sanitized();
        Vector2 reference = request.AnchorPoint;

        PlayerRoadVerificationResult Fail(RoadExtensionRefusal refusal) => new()
        {
            Accepted = false,
            Refusal = refusal,
            ElapsedMs = clock.ElapsedMilliseconds,
        };

        if (!settings.Enabled)
            return Fail(RoadExtensionMessages.Disabled());

        if (input.World == null || input.ExpectedNetworkVersion == 0)
            return Fail(RoadExtensionMessages.NetworkNotReady());

        if (request.NetworkVersion != input.ExpectedNetworkVersion)
            return Fail(RoadExtensionMessages.NetworkChanged());

        bool HasRoadWithin(Vector2 p, float reach) =>
            RoadSpatialGrid.TryGetRoadHeightWithin(p, reach, out _);

        RoadExtensionRefusal? pre = PlayerRoadPolicy.CheckPreconditions(
            settings,
            request.Mode,
            request.AnchorPoint,
            request.GuideMarks,
            input.IslandHasNetwork,
            input.IslandIsStaging,
            HasRoadWithin,
            request.PlayerId,
            input.NowUnixUtc);
        if (pre != null) return Fail(pre);

        // Validate coarse polyline integrity (reject forged, discontinuous, NaN, out-of-world, or over-length polylines early).
        if (request.CoarsePath == null || request.CoarsePath.Count < 2 || request.CoarsePath.Count > PlayerRoadCommitRequest.MaxCoarsePathPoints)
            return Fail(RoadExtensionMessages.InvalidPath());

        var cleanedPath = new List<Vector2>(request.CoarsePath.Count);
        float maxStep = Math.Max(MaxCoarseStepMeters, RoadConstants.MaxBridgeSpan + 24f);
        float coarseLen = 0f;
        for (int i = 0; i < request.CoarsePath.Count; i++)
        {
            Vector2 p = request.CoarsePath[i];
            if (!ManualRoadDraft.IsFinite(p.x) || !ManualRoadDraft.IsFinite(p.y) || !RoadConstants.InWorld(p))
                return Fail(RoadExtensionMessages.OutOfWorld());
            if (cleanedPath.Count > 0)
            {
                float seg = Vector2.Distance(cleanedPath[cleanedPath.Count - 1], p);
                if (seg < 0.05f) continue;
                if (seg > maxStep)
                    return Fail(RoadExtensionMessages.PathVerificationFailed(reference, p));
                coarseLen += seg;
                if (settings.MaxExtensionLength > 0f && coarseLen > settings.MaxExtensionLength * 1.35f)
                    return Fail(RoadExtensionMessages.ExceedsMaxLength(coarseLen, settings.MaxExtensionLength, p));
            }
            cleanedPath.Add(p);
        }

        if (cleanedPath.Count < 2)
            return Fail(RoadExtensionMessages.InvalidPath());

        cleanedPath = EnsureMinPlanningPoints(cleanedPath, (a, b) => IsViaductStep(a, b, input.World, input.Rules));

        // Non-isolation check on coarse path endpoints BEFORE invoking the planner.
        if (!HasRoadWithin(cleanedPath[0], PlayerRoadPolicy.AnchorSnapRadius)
            && !HasRoadWithin(cleanedPath[cleanedPath.Count - 1], PlayerRoadPolicy.AnchorSnapRadius))
            return Fail(RoadExtensionMessages.CannotConnectToNetwork(settings.MaxExtensionLength, reference, cleanedPath[cleanedPath.Count - 1]));

        // Check endpoints on walkable dry land (water crossings in the middle are handled by crossing detection).
        if (!RoadWater.Walked(input.World, cleanedPath[0]))
            return Fail(RoadExtensionMessages.NotWalked(input.World, reference, cleanedPath[0]));
        if (!RoadWater.Walked(input.World, cleanedPath[cleanedPath.Count - 1]))
            return Fail(RoadExtensionMessages.NotWalked(input.World, reference, cleanedPath[cleanedPath.Count - 1]));

        // Check foreign wards & POI clearance along coarse path before heavy planning.
        float poiClearance = RoadLocationProtection.Clearance(RoadConstants.RoadWidth);
        for (int i = 0; i < cleanedPath.Count; i++)
        {
            Vector2 p = cleanedPath[i];
            if (RoadLocationProtection.BlocksSegment(p, p, poiClearance, default))
                return Fail(RoadExtensionMessages.ProtectedLandmark(reference, p));
            if (i > 0)
            {
                Vector2 prev = cleanedPath[i - 1];
                if (RoadLocationProtection.BlocksSegment(prev, p, poiClearance, default))
                    return Fail(RoadExtensionMessages.ProtectedLandmark(reference, (prev + p) * 0.5f));
                if (HitsForeignWard(prev, p, input.ForeignWards, out Vector2 wardHit))
                    return Fail(RoadExtensionMessages.ForeignBuildOrWard(reference, wardHit));
            }
        }

        // Run authoritative bounded PlanSearchedPath (which executes SnapToNetwork + PlanFromPath + RoadRefusal).
        RoadRules commitRules = WithWeathered(input.Rules, PlayerRoadSettings.Weathered);
        RoadRules boundedRules = BoundedVerifyRules(commitRules);
        float width = RoadConstants.RoadWidth;
        BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(input.World);
        try
        {
            return RoadNetworkGenerator.GenerationScratch.ForManualSearch(() =>
            {
                ct.ThrowIfCancellationRequested();
                using IDisposable avoiding = NetworkCutoff.AvoidWhilePlanning(input.ForeignAvoidedZones, RoadSpatialGrid.ZoneReach(width));
                using IDisposable prefilter = RoadNetworkGenerator.UsePlannedStructurePrefilter();
                var finder = RoadNetworkGenerator.NewFinder(input.World, poiClearance, boundedRules);
                finder.TakeViaductsFrom(cleanedPath);
                LocationLevelling.BeginRoad();

                RoadNetworkGenerator.RoadPlan planned = RoadNetworkGenerator.PlanSearchedPath(
                    finder,
                    new List<Vector2>(cleanedPath),
                    cleanedPath[0], 0f,
                    cleanedPath[cleanedPath.Count - 1], 0f,
                    startPlaced: false, endPlaced: false,
                    startReached: false, endReached: false,
                    width,
                    default,
                    boundedRules,
                    marks: null);

                switch (planned.Stop)
                {
                    case RoadNetworkGenerator.PlanStop.Staircase:
                        Vector2 stairAt = cleanedPath[cleanedPath.Count / 2];
                        return Fail(RoadExtensionMessages.TooSteep(reference, stairAt));
                    case RoadNetworkGenerator.PlanStop.Preparation:
                        return Fail(RoadExtensionMessages.NetworkNotReady());
                    case RoadNetworkGenerator.PlanStop.NothingBetween:
                        return Fail(RoadExtensionMessages.AlreadyConnected(cleanedPath[0]));
                }

                if (planned.Plans == null || planned.Plans.Count == 0)
                {
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                        $"[PlayerRoadVerifier] PlanSearchedPath returned no plans: raw='{RoadSpatialGrid.LastRefusal}' at {RoadSpatialGrid.SaidAt}");
                    return Fail(RoadExtensionMessages.TranslatePlannerRefusal(
                        RoadSpatialGrid.LastRefusal,
                        RoadSpatialGrid.SaidAt,
                        reference,
                        RoadConstants.MaxBridgeSpan));
                }

                var candidate = new RoadNetworkGenerator.PlannedRoad
                {
                    Path = planned.Path,
                    Plans = planned.Plans,
                    Crossings = planned.Crossings,
                    Stairs = planned.Stairs,
                };
                RoadNetworkGenerator.Refusal? roadRefusal = RoadNetworkGenerator.RoadRefusal(
                    candidate, out RoadNetworkGenerator.WrittenRoad? written, boundedRules);

                if (roadRefusal != null)
                {
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                        $"[PlayerRoadVerifier] RoadRefusal: raw='{roadRefusal.Said}' at {roadRefusal.At} zones={roadRefusal.Zones.Count}");
                    if (roadRefusal.Zones.Count > 0)
                        return Fail(RoadExtensionMessages.ForeignBuildOrWard(reference, roadRefusal.At));
                    return Fail(RoadExtensionMessages.TranslatePlannerRefusal(
                        roadRefusal.Said, roadRefusal.At, reference, RoadConstants.MaxBridgeSpan));
                }

                if (written == null || written.Own.Count == 0)
                    return Fail(RoadExtensionMessages.AlreadyConnected(cleanedPath[0]));

                List<RoadSpatialGrid.PlannedPath> ownPaths = written.Own;
                List<RoadCrossing> storedCrossings = written.Stored;
                List<RoadStairSpan> newStairs = planned.Stairs.FindAll(st => !st.Existing);
                float verifiedLength = PlayerRoadCost.MeasureRouteLength(ownPaths, storedCrossings, newStairs);

                // Collect bridge spans and full dense polyline for policy checks.
                var bridgeSpans = new List<float>();
                for (int i = 0; i < storedCrossings.Count; i++)
                {
                    if (!storedCrossings[i].Invalid && BridgeStructures.HasDeck(storedCrossings[i]))
                        bridgeSpans.Add(Vector2.Distance(storedCrossings[i].FromBank, storedCrossings[i].ToBank));
                }

                var denseLine = new List<Vector2>();
                for (int p = 0; p < ownPaths.Count; p++)
                    denseLine.AddRange(ownPaths[p].Points);

                // Final foreign ward check on the shaped dense road.
                for (int i = 1; i < denseLine.Count; i++)
                {
                    if (HitsForeignWard(denseLine[i - 1], denseLine[i], input.ForeignWards, out Vector2 wardHit))
                        return Fail(RoadExtensionMessages.ForeignBuildOrWard(reference, wardHit));
                }

                // Check foreign-zone protection (whole-zone, unchanged) and 2D proximity to this player's own structures.
                HashSet<Vector2s> reachedZones = ManualRoads.ZonesReached(written.Footprint, storedCrossings, boundedRules);
                var ownZonesTouched = new List<Vector2s>();
                foreach (Vector2s z in reachedZones)
                {
                    if (input.ForeignAvoidedZones.Contains(z))
                        return Fail(RoadExtensionMessages.ForeignBuildOrWard(reference, ZoneCenter2D(z)));
                    if (input.OwnChangedZones.Contains(z))
                        ownZonesTouched.Add(z);
                }
                if (!request.ConfirmOwnZones
                    && TryFindNearOwnStructure(
                        input.OwnStructurePositions,
                        ownPaths,
                        storedCrossings,
                        newStairs,
                        OwnBuildProximityMeters,
                        out Vector2 nearestOwnStructure))
                {
                    return Fail(RoadExtensionMessages.OwnBuildConfirmation(
                        reference,
                        nearestOwnStructure,
                        useConstructionYard: request.UseConstructionYard));
                }

                Vector2 startPt = denseLine[0];
                Vector2 endPt = denseLine[denseLine.Count - 1];

                // Derive charged island from verified built route geometry (never raw client anchor),
                // fast-pathing when input.Island already contains every built land path.
                string verifiedIslandKey = input.Island != null || WorldGenerator.instance != null
                    ? PlayerRoadPolicy.ResolveRouteIslandKey(input.Rules, ownPaths, startPt, knownIsland: input.Island)
                    : input.IslandKey;
                if (string.Equals(verifiedIslandKey, "island:none", StringComparison.Ordinal) && !string.Equals(input.IslandKey, "island:none", StringComparison.Ordinal))
                    verifiedIslandKey = input.IslandKey;

                Func<Vector2, float?> distToGenerated = input.DistanceToGeneratedOverride ?? (pt =>
                    RoadSpatialGrid.TryDistanceToGeneratedRoad(pt, out float d) ? d : (float?)null);

                RoadExtensionRefusal? policyRefusal = PlayerRoadPolicy.CheckPlannedRoute(
                    settings,
                    denseLine,
                    verifiedLength,
                    bridgeSpans,
                    newStairs.Count,
                    HasRoadWithin,
                    distToGenerated,
                    request.PlayerId,
                    verifiedIslandKey,
                    reference,
                    input.NowUnixUtc);
                if (policyRefusal != null) return Fail(policyRefusal);

                ct.ThrowIfCancellationRequested();

                string? authRefusal = RoadExtensionApi.EvaluateAuthorizers(
                    request.PlayerId, startPt, endPt, verifiedLength, bridgeSpans.Count, newStairs.Count);
                if (authRefusal != null)
                    return Fail(RoadExtensionMessages.AuthorizerRefused(authRefusal, endPt));

                List<string> extraCosts = RoadExtensionApi.EvaluateExtraCostProviders(
                    request.PlayerId, startPt, endPt, verifiedLength, bridgeSpans.Count, newStairs.Count);
                PlayerRoadCostBreakdown cost = PlayerRoadCost.ComputeFromPlan(
                    ownPaths, storedCrossings, newStairs, input.World, settings.CostMultiplier, extraCosts, commitRules);

                var plan = new ManualRoads.Plan
                {
                    Version = input.ExpectedNetworkVersion,
                    Start = startPt,
                    End = endPt,
                    Paths = ownPaths,
                    Crossings = storedCrossings,
                    Stairs = newStairs,
                    Append = written.Footprint,
                    PlayerZones = ownZonesTouched,
                };

                ct.ThrowIfCancellationRequested();

                // Pre-solve bridges and settle + dress staircases (including deck flights) on this background
                // verification thread (on the exact written ground + network rules) so the server main thread
                // does not stall solving or dressing structures during commit.
                if (storedCrossings.Count > 0 || written.Footprint.Runs.Count > 0)
                {
                    RoadNetworkGenerator.PreSolveManualStructures(
                        written.Footprint,
                        ownPaths,
                        storedCrossings,
                        input.ExpectedNetworkVersion,
                        commitRules,
                        input.World);
                }

                return new PlayerRoadVerificationResult
                {
                    Accepted = true,
                    LengthMeters = verifiedLength,
                    BridgeCount = bridgeSpans.Count,
                    StairCount = newStairs.Count,
                    VerifiedIslandKey = verifiedIslandKey,
                    Cost = cost,
                    Plan = plan,
                    ElapsedMs = clock.ElapsedMilliseconds,
                };
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadVerifier] Verification failed: {ex.Message}");
            return Fail(RoadExtensionMessages.TranslatePlannerRefusal(ex.Message, null, reference, RoadConstants.MaxBridgeSpan));
        }
        finally
        {
            BiomeBlendedHeight.EndHeights(heights);
        }
    }

    /// <summary>
    /// Atomically commits a verified player road plan on the server main thread through the single admission owner
    /// (<see cref="ManualRoads.TryRunAdmitted"/>, holding <see cref="ManualRoads.Busy"/> across the write and rollback
    /// interval). Re-validates network version and staged-island reach before mutating the network.
    /// </summary>
    public static bool CommitVerifiedPlan(
        PlayerRoadVerificationResult verified,
        string creatorId,
        string islandKey,
        long nowUnixUtc,
        RoadRules rules,
        out PlayerExtensionRecord? record,
        out RoadExtensionRefusal? refusal,
        out HashSet<Vector2s> affectedZones,
        string paidMaterials = "") =>
        CommitVerifiedPlan(verified, creatorId, islandKey, nowUnixUtc, rules,
            out record, out refusal, out affectedZones, out _, out _, paidMaterials);

    internal static bool CommitVerifiedPlan(
        PlayerRoadVerificationResult verified,
        string creatorId,
        string islandKey,
        long nowUnixUtc,
        RoadRules rules,
        out PlayerExtensionRecord? record,
        out RoadExtensionRefusal? refusal,
        out HashSet<Vector2s> affectedZones,
        out long appendMs,
        out long publishMs,
        string paidMaterials = "")
    {
        record = null;
        refusal = null;
        affectedZones = new HashSet<Vector2s>();
        appendMs = 0;
        publishMs = 0;

        if (!verified.Accepted || verified.Plan == null || verified.Plan.Append == null)
        {
            refusal = verified.Refusal ?? RoadExtensionMessages.InvalidPath();
            return false;
        }

        if (!ManualRoads.Admits || CrossIslandReads.AnyHidden)
        {
            refusal = RoadNetworkGenerator.IsGenerating || ManualRoads.Busy
                ? RoadExtensionMessages.ServerBusy()
                : RoadExtensionMessages.IslandStaging(verified.Plan.End);
            return false;
        }

        if (RoadSpatialGrid.RoadNetworkVersion != verified.Plan.Version)
        {
            refusal = RoadExtensionMessages.NetworkChanged();
            return false;
        }

        RoadRules commitRules = WithWeathered(rules, PlayerRoadSettings.Weathered);
        HashSet<Vector2s> zones = ManualRoads.ZonesReached(verified.Plan.Append, verified.Plan.Crossings, commitRules);
        if (StagedIslands.ManualRoadRefusalReaching(zones) != null)
        {
            refusal = RoadExtensionMessages.IslandStaging(verified.Plan.End);
            return false;
        }

        string effectiveIslandKey = !string.IsNullOrWhiteSpace(verified.VerifiedIslandKey)
            && !string.Equals(verified.VerifiedIslandKey, "island:none", StringComparison.Ordinal)
            ? verified.VerifiedIslandKey
            : islandKey;

        PlayerExtensionRecord? localRecord = null;
        long localAppendMs = 0;
        try
        {
            bool admitted = ManualRoads.TryRunAdmitted(() =>
            {
                var sw = Stopwatch.StartNew();
                string nextExtensionId = PlayerRoadLedger.PeekNextExtensionId();
                RoadNetworkGenerator.AppendManualRoad(
                    verified.Plan.Paths,
                    verified.Plan.Crossings,
                    verified.Plan.Stairs,
                    verified.Plan.Start,
                    verified.Plan.Version,
                    commitRules,
                    verified.Plan.Append,
                    creatorId,
                    nextExtensionId,
                    out int commitId);
                localAppendMs = sw.ElapsedMilliseconds;

                localRecord = PlayerRoadLedger.RecordCommit(
                    creatorId,
                    effectiveIslandKey,
                    verified.Plan.Start,
                    verified.Plan.End,
                    verified.LengthMeters,
                    verified.BridgeCount,
                    verified.StairCount,
                    nowUnixUtc,
                    commitId,
                    paidMaterials);
            }, out string? admitRefusal);

            if (!admitted)
            {
                refusal = RoadNetworkGenerator.IsGenerating || ManualRoads.Busy
                    ? RoadExtensionMessages.ServerBusy()
                    : RoadExtensionMessages.IslandStaging(verified.Plan.End);
                return false;
            }

            appendMs = localAppendMs;
            record = localRecord;
            affectedZones = zones;
            var pubSw = Stopwatch.StartNew();
            RoadNetworkSync.PublishAsync();
            publishMs = pubSw.ElapsedMilliseconds;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadVerifier] Atomic commit failed: {ex.Message}");
            refusal = RoadExtensionMessages.TranslatePlannerRefusal(ex.Message, verified.Plan.End, verified.Plan.Start);
            return false;
        }
    }

    internal static bool TryFindNearOwnStructure(
        IReadOnlyList<Vector2>? ownStructures,
        IReadOnlyList<RoadSpatialGrid.PlannedPath> ownPaths,
        IReadOnlyList<RoadCrossing> crossings,
        IReadOnlyList<RoadStairSpan> stairs,
        float proximityMeters,
        out Vector2 nearestStructure)
    {
        nearestStructure = default;
        if (ownStructures == null || ownStructures.Count == 0 || proximityMeters <= 0f)
            return false;

        float maxDistSq = proximityMeters * proximityMeters;
        float bestDistSq = float.PositiveInfinity;
        bool found = false;

        static float DistPointToSegmentSq(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            float t = lenSq < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            Vector2 proj = a + ab * t;
            return (p - proj).sqrMagnitude;
        }

        for (int s = 0; s < ownStructures.Count; s++)
        {
            Vector2 pt = ownStructures[s];
            if (!ManualRoadDraft.IsFinite(pt.x) || !ManualRoadDraft.IsFinite(pt.y)) continue;

            float dSq = float.PositiveInfinity;

            for (int p = 0; p < ownPaths.Count; p++)
            {
                List<Vector2> pts = ownPaths[p].Points;
                if (pts.Count == 1)
                {
                    float candidate = (pt - pts[0]).sqrMagnitude;
                    if (candidate < dSq) dSq = candidate;
                }
                else
                {
                    for (int i = 1; i < pts.Count; i++)
                    {
                        float candidate = DistPointToSegmentSq(pt, pts[i - 1], pts[i]);
                        if (candidate < dSq) dSq = candidate;
                    }
                }
            }

            for (int c = 0; c < crossings.Count; c++)
            {
                RoadCrossing cr = crossings[c];
                if (cr.Invalid) continue;
                float candidate = DistPointToSegmentSq(pt, cr.FromBank, cr.ToBank);
                if (candidate < dSq) dSq = candidate;
            }

            for (int st = 0; st < stairs.Count; st++)
            {
                RoadStairSpan span = stairs[st];
                if (span.Existing) continue;
                float spanDist = DistPointToSegmentSq(pt, span.FromPoint, span.ToPoint);
                if (spanDist < dSq) dSq = spanDist;
                List<StairPiece>? pieces = span.Plan?.Pieces;
                if (pieces != null)
                {
                    for (int k = 0; k < pieces.Count; k++)
                    {
                        if (!pieces[k].Walked) continue;
                        var piecePt = new Vector2(pieces[k].Position.x, pieces[k].Position.z);
                        float pieceDist = (pt - piecePt).sqrMagnitude;
                        if (pieceDist < dSq) dSq = pieceDist;
                    }
                }
            }

            if (dSq <= maxDistSq && dSq < bestDistSq)
            {
                bestDistSq = dSq;
                nearestStructure = pt;
                found = true;
            }
        }

        return found;
    }

    private static bool HitsForeignWard(Vector2 a, Vector2 b, IReadOnlyList<AnonymousWardCircle> wards, out Vector2 hit)
    {
        hit = default;
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        for (int i = 0; i < wards.Count; i++)
        {
            AnonymousWardCircle w = wards[i];
            Vector2 c = new(w.X, w.Z);
            float t = lenSq < 0.0001f ? 0f : Mathf.Clamp01(Vector2.Dot(c - a, ab) / lenSq);
            Vector2 nearest = a + ab * t;
            if ((c - nearest).sqrMagnitude <= w.Radius * w.Radius)
            {
                hit = nearest;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Ensures short 2- or 3-point player road polylines (at least 4 m long) have at least 4 control points
    /// so <see cref="RoadNetworkGenerator.PlanSearchedPath"/>'s zero-radius endpoint trim preserves them without
    /// altering core world-generation trimming semantics. A step that is a viaduct (<paramref name="isViaduct"/>) stays whole.
    /// </summary>
    internal static List<Vector2> EnsureMinPlanningPoints(List<Vector2> path, Func<Vector2, Vector2, bool>? isViaduct = null)
    {
        if (path.Count < 2 || path.Count >= 4)
            return path;

        float totalLen = 0f;
        for (int i = 1; i < path.Count; i++)
            totalLen += Vector2.Distance(path[i - 1], path[i]);
        if (totalLen < 4f)
            return path;

        if (path.Count == 2)
        {
            Vector2 a = path[0];
            Vector2 b = path[1];
            return new List<Vector2>(4)
            {
                a,
                Vector2.Lerp(a, b, 1f / 3f),
                Vector2.Lerp(a, b, 2f / 3f),
                b,
            };
        }

        // path.Count == 3: preserve exact turn vertex path[1] by bisecting both legs into 5 points.
        var bisected = new List<Vector2>(5) { path[0] };
        for (int i = 1; i < path.Count; i++)
        {
            if (isViaduct?.Invoke(path[i - 1], path[i]) != true)
                bisected.Add(Vector2.Lerp(path[i - 1], path[i], 0.5f));
            bisected.Add(path[i]);
        }
        return bisected;
    }

    /// <summary>Whether a step of a coarse path is a Dvergr viaduct's deck line, bank to bank: the search leaves a viaduct as one
    /// step between its banks, and the viaduct's own rule (<see cref="DvergrViaduct.ValleyCrossing(Vector2, Vector2, WorldGenerator, out string, RoadRules)"/>)
    /// says which steps are one.</summary>
    internal static bool IsViaductStep(Vector2 from, Vector2 to, WorldGenerator world, RoadRules rules) =>
        rules.Viaducts && DvergrViaduct.ValleyCrossing(from, to, world, out _, rules) != null;

    private static Vector2 ZoneCenter2D(Vector2s zone)
    {
        Vector3 p = ZoneSystem.GetZonePos(zone);
        return new Vector2(p.x, p.z);
    }
}

/// <summary>
/// Single-worker serialized FIFO verification queue bounded to <see cref="PlayerRoadVerifier.MaxPendingCommits"/>.
/// Runs verification off the main thread without ever freezing or holding the world.
/// </summary>
public sealed class PlayerRoadVerificationQueue
{
    private sealed class WorkItem
    {
        public readonly PlayerRoadCommitRequest Request;
        public readonly PlayerRoadVerificationInput Input;
        public readonly Action<PlayerRoadVerificationResult> OnComplete;
        public WorkItem(PlayerRoadCommitRequest request, PlayerRoadVerificationInput input, Action<PlayerRoadVerificationResult> onComplete)
        { Request = request; Input = input; OnComplete = onComplete; }
    }

    private readonly Queue<WorkItem> _pending = new();
    private (WorkItem item, Task<PlayerRoadVerificationResult> task, CancellationTokenSource cts)? _active;

    /// <summary>Number of queued + active verification jobs.</summary>
    public int Count => _pending.Count + (_active.HasValue ? 1 : 0);

    /// <summary>
    /// Enqueues a commit verification job. Returns false (without queuing) if the queue is at capacity
    /// (<see cref="PlayerRoadVerifier.MaxPendingCommits"/>). Main thread only.
    /// </summary>
    public bool TryEnqueue(
        PlayerRoadCommitRequest request,
        PlayerRoadVerificationInput input,
        Action<PlayerRoadVerificationResult> onComplete)
    {
        if (Count >= PlayerRoadVerifier.MaxPendingCommits)
            return false;
        _pending.Enqueue(new WorkItem(request, input, onComplete));
        TryStartNext();
        return true;
    }

    /// <summary>Polls active worker completion and dispatches completion callbacks on the main thread.</summary>
    public void Tick()
    {
        if (_active is { } running)
        {
            if (!running.task.IsCompleted) return;
            _active = null;
            running.cts.Dispose();
            PlayerRoadVerificationResult result;
            if (running.task.IsFaulted || running.task.IsCanceled)
            {
                string msg = running.task.Exception?.GetBaseException().Message ?? "Verification cancelled";
                result = new PlayerRoadVerificationResult
                {
                    Accepted = false,
                    Refusal = RoadExtensionMessages.TranslatePlannerRefusal(msg, null, running.item.Request.AnchorPoint),
                };
            }
            else
            {
                result = running.task.Result;
            }
            try { running.item.OnComplete(result); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadVerificationQueue] Completion callback failed: {ex.Message}");
            }
        }
        TryStartNext();
    }

    /// <summary>Cancels and drains the active worker and clears pending jobs on world unload.</summary>
    public void Reset()
    {
        _pending.Clear();
        if (_active is { } running)
        {
            _active = null;
            try { running.cts.Cancel(); } catch { }
            try { running.task.Wait(2000); } catch { }
            running.cts.Dispose();
        }
    }

    private void TryStartNext()
    {
        if (_active.HasValue || _pending.Count == 0) return;
        WorkItem next = _pending.Dequeue();
        var cts = new CancellationTokenSource();
        CancellationToken ct = cts.Token;
        var task = Task.Run(() => PlayerRoadVerifier.VerifyCoarsePath(next.Request, next.Input, ct), ct);
        _active = (next, task, cts);
    }
}
