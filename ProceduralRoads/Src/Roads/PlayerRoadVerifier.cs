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
    public const int FormatVersion = 2;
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
    /// <summary>The steps of <see cref="CoarsePath"/> the search chose to climb on stairs: the planner lays stairs on no other.</summary>
    public List<(Vector2 from, Vector2 to)> StairSteps { get; init; } = new();
    public bool UseConstructionYard { get; init; }
    public bool ConfirmOwnZones { get; init; }
    public Vector2? YardPosition { get; init; }
    /// <summary>The <see cref="ZDOID"/> of the Road Yard piece placed by <see cref="Player.PlacePiece"/> on the client (<see cref="ZDOID.None"/> when none was pre-placed).</summary>
    public ZDOID YardZdoId { get; init; } = ZDOID.None;
    /// <summary>Server-internal flag requesting preview dots even when <see cref="UseConstructionYard"/> is false (e.g. auto-replan of a standing yard).</summary>
    internal bool BuildDots { get; init; }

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
        w.Write(YardZdoId.UserID);
        w.Write(YardZdoId.ID);
        int markCount = Math.Min(GuideMarks.Count, MaxGuideMarksPayload);
        w.Write(markCount);
        for (int i = 0; i < markCount; i++) { w.Write(GuideMarks[i].x); w.Write(GuideMarks[i].y); }
        int pathCount = Math.Min(CoarsePath.Count, MaxCoarsePathPoints);
        w.Write(pathCount);
        for (int i = 0; i < pathCount; i++) { w.Write(CoarsePath[i].x); w.Write(CoarsePath[i].y); }
        int stepCount = Math.Min(StairSteps.Count, MaxCoarsePathPoints);
        w.Write(stepCount);
        for (int i = 0; i < stepCount; i++)
        {
            w.Write(StairSteps[i].from.x); w.Write(StairSteps[i].from.y);
            w.Write(StairSteps[i].to.x); w.Write(StairSteps[i].to.y);
        }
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
        var yardZdoId = new ZDOID(r.ReadInt64(), r.ReadUInt32());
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
        int stepCount = r.ReadInt32();
        if (stepCount < 0 || stepCount > MaxCoarsePathPoints)
            throw new InvalidDataException($"Invalid stair step count {stepCount}");
        var steps = new List<(Vector2 from, Vector2 to)>(stepCount);
        for (int i = 0; i < stepCount; i++)
            steps.Add((new Vector2(r.ReadSingle(), r.ReadSingle()), new Vector2(r.ReadSingle(), r.ReadSingle())));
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
            StairSteps = steps,
            UseConstructionYard = useYard,
            ConfirmOwnZones = confirmOwn,
            YardPosition = yardPos,
            YardZdoId = yardZdoId,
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
    /// <summary>The rest of what the survey's panel says of a refusal: its own headline and what stands under it, and how far off its spot is, which way.</summary>
    internal string RefusalTitle { get; init; } = string.Empty;
    internal string RefusalUnder { get; init; } = string.Empty;
    internal float RefusalDistance { get; init; }
    internal string RefusalDirection { get; init; } = string.Empty;
    public string ExtensionId { get; init; } = string.Empty;
    public string CostSummary { get; init; } = string.Empty;
    public float LengthMeters { get; init; }
    public int BridgeCount { get; init; }
    public int StairCount { get; init; }

    /// <summary>The answer that tells <paramref name="refusal"/>.</summary>
    internal static PlayerRoadCommitResponse Refused(RoadExtensionRefusal refusal, int requestId) => new()
    {
        RequestId = requestId, RefusalCode = refusal.Code, Message = refusal.Message, RefusalPoint = refusal.RefusalPoint,
        RefusalTitle = refusal.Title, RefusalUnder = refusal.Under, RefusalDistance = refusal.DistanceMeters, RefusalDirection = refusal.CompassDirection,
    };

    /// <summary>The refusal it tells, as whoever refused said it.</summary>
    internal RoadExtensionRefusal Refusal => new(RefusalCode, Message, RefusalPoint, RefusalDistance, RefusalDirection) { Title = RefusalTitle, Under = RefusalUnder };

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
        w.Write(RefusalTitle);
        w.Write(RefusalUnder);
        w.Write(RefusalDistance);
        w.Write(RefusalDirection);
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
        string title = r.ReadString(), under = r.ReadString();
        float distance = r.ReadSingle();
        string direction = r.ReadString();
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
            RefusalTitle = title,
            RefusalUnder = under,
            RefusalDistance = distance,
            RefusalDirection = direction,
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
    /// <summary>Zones left untouched for pre-network terrain edits (distinct from foreign player builds/wards).</summary>
    public HashSet<Vector2s> ProtectedTerrainZones { get; init; } = new();
    public HashSet<Vector2s> OwnChangedZones { get; init; } = new();
    /// <summary>2D world positions of this player's own non-refund structures within request bounds for proximity confirmation.</summary>
    public List<Vector2> OwnStructurePositions { get; init; } = new();
    public List<AnonymousWardCircle> ForeignWards { get; init; } = new();
    public int ExpectedNetworkVersion { get; init; }
    /// <summary>The world it was asked in (ManualRoads.WorldEpoch): taken as this is made, on the main thread.</summary>
    internal readonly int WorldEpoch = ManualRoads.WorldEpoch;
    public long NowUnixUtc { get; init; }
}

/// <summary>Result of authoritative server verification of a player road commit request.</summary>
public sealed class PlayerRoadVerificationResult
{
    public bool Accepted { get; init; }
    public RoadExtensionRefusal? Refusal { get; init; }
    public float LengthMeters { get; init; }
    public int BridgeCount { get; init; }
    public int StairCount { get; init; }
    public PlayerRoadCostBreakdown? Cost { get; init; }
    public ManualRoads.Plan? Plan { get; init; }
    /// <summary>The road's dots, as the survey shows them, where it is asked for with a Construction Yard, which keeps them (<see cref="RouteDots"/>).</summary>
    internal List<PreviewDot>? Dots { get; init; }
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

    /// <summary>Tight staircase layout expansion caps during fast server verification.</summary>
    public const int VerifyStairLegExpansions = 400;
    public const int VerifyStairTotalExpansions = 1200;
    public const int VerifyStairStall = 150;

    /// <summary>Horizontal proximity radius (metres) around the verified road centerline/crossings/stairs within which the player's own structures trigger an <see cref="RoadExtensionRefusalCode.OwnBuildConfirmation"/> prompt.</summary>
    public const float OwnBuildProximityMeters = 12f;

    /// <summary>Maximum horizontal distance (metres) allowed between the last guide mark and the nearest endpoint of <see cref="PlayerRoadCommitRequest.CoarsePath"/> when setting up Road Supplies.</summary>
    internal const float MaxYardEndpointDistanceMeters = 20f;

    /// <summary>
    /// Prefab hashes excluded from a player's own-building proximity confirmation (<see cref="OwnBuildProximityMeters"/>):
    /// temporary crafting stations required to place Road Supplies (<c>piece_stonecutter</c>, <c>piece_workbench</c>)
    /// and every vanilla material pile in <see cref="RoadSuppliesLayout.Materials"/>.
    /// Foreign players' structures are never excluded.
    /// </summary>
    private static readonly HashSet<int> s_ownWarningIgnoredPrefabs = BuildOwnWarningIgnoredPrefabs();

    private static HashSet<int> BuildOwnWarningIgnoredPrefabs()
    {
        var set = new HashSet<int>
        {
            PlayerRoadSettings.RequiredCraftingStationPrefab.GetStableHashCode(),
            "piece_workbench".GetStableHashCode(),
        };
        foreach (int pileHash in RoadSuppliesLayout.AllPilePrefabHashes())
            set.Add(pileHash);
        return set;
    }

    /// <summary>True when <paramref name="prefabHash"/> is a temporary road-building station or material pile excluded from own-building proximity warnings.</summary>
    internal static bool IsOwnWarningIgnoredPrefab(int prefabHash) => s_ownWarningIgnoredPrefabs.Contains(prefabHash);

    /// <summary>Whether an object is something a player built to stay (<see cref="PlayerChanges.IsBuild"/>).</summary>
    internal static bool IsBuild(ZDO zdo) => PlayerChanges.IsBuild(zdo);

    /// <summary>
    /// Classifies a ZDO during player-road zone/proximity collection: ignores Road Supplies sites, marks the requesting player's structures as own,
    /// distinguishes other players' structures (<paramref name="isForeignBuild"/>) from pre-network untouched terrain compilers (<paramref name="isProtectedTerrain"/>).
    /// </summary>
    internal static void ClassifyPlayerBuildZdo(
        ZDO zdo,
        long requesterCreatorUid,
        int constructionYardPrefabHash,
        int terrainCompilerPrefabHash,
        Func<bool> isProtectedTerrainCompiler,
        out bool isOwnStructure,
        out bool isForeignBuild,
        out bool isProtectedTerrain)
    {
        isOwnStructure = false;
        isForeignBuild = false;
        isProtectedTerrain = false;
        if (zdo == null) return;

        int prefab = zdo.GetPrefab();
        if (prefab == constructionYardPrefabHash) return;

        if (prefab == terrainCompilerPrefabHash)
        {
            if (isProtectedTerrainCompiler())
                isProtectedTerrain = true;
            return;
        }

        if (!PlayerChanges.IsBuild(zdo)) return;
        long creator = zdo.GetLong(ZDOVars.s_creator, 0L);
        if (requesterCreatorUid != 0L && creator == requesterCreatorUid)
            isOwnStructure = true;
        else
            isForeignBuild = true;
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
        if (request.UseConstructionYard && request.YardPosition == null)
        {
            refusal = RoadExtensionMessages.YardNotPlaced("Road Supplies need a place to stand.");
            return false;
        }
        if (request.YardPosition is Vector2 yardPos
            && (!ManualRoadDraft.IsFinite(yardPos.x) || !ManualRoadDraft.IsFinite(yardPos.y) || !RoadConstants.InWorld(yardPos)))
        {
            refusal = RoadExtensionMessages.OutOfWorld();
            return false;
        }
        if (request.UseConstructionYard && request.YardPosition is Vector2 checkedYardPos)
        {
            if (request.GuideMarks == null || request.GuideMarks.Count == 0
                || Vector2.Distance(checkedYardPos, request.GuideMarks[request.GuideMarks.Count - 1]) > 2.5f)
            {
                refusal = RoadExtensionMessages.YardNotPlaced("Road Supplies must stand at the last survey stake.");
                return false;
            }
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
        refusal = PlayerRoadPolicy.CheckCoarsePath(clean, request.AnchorPoint, request.CoarsePath);
        if (refusal != null) return false;
        if (request.UseConstructionYard && request.GuideMarks != null && request.GuideMarks.Count > 0)
        {
            Vector2 lastMark = request.GuideMarks[request.GuideMarks.Count - 1];
            float dStart = Vector2.Distance(lastMark, request.CoarsePath[0]);
            float dEnd = Vector2.Distance(lastMark, request.CoarsePath[request.CoarsePath.Count - 1]);
            if (Mathf.Min(dStart, dEnd) > MaxYardEndpointDistanceMeters)
            {
                refusal = RoadExtensionMessages.YardNotPlaced("Road Supplies must stand at an end of the road.");
                return false;
            }
        }
        return true;
    }

    /// <summary>A road as it would be built, judged against the limits and priced (<see cref="JudgeBuilt"/>). <see cref="Refusal"/> null
    /// where nothing of it is refused; its price is worked out either way.</summary>
    internal sealed class BuiltRoad
    {
        internal readonly List<Vector2> Line = new();
        internal readonly List<float> BridgeSpans = new();
        internal float Length;
        internal PlayerRoadCostBreakdown Cost = null!;
        internal RoadExtensionRefusal? Refusal;
    }

    /// <summary>
    /// The one judgement of a planned road against the player's limits, and its price, other mods' refusals and costs in both: the survey
    /// shows a road as one to build by it, and the server builds by it.
    /// </summary>
    internal static BuiltRoad JudgeBuilt(PlayerRoadSettings settings, RoadNetworkGenerator.WrittenRoad written, List<RoadStairSpan> newStairs,
        IReadOnlyList<Vector2> coarsePath, Vector2 anchor, string playerId, Vector2 reference, WorldGenerator world, RoadRules rules,
        IReadOnlyList<(RoadCrossing site, List<StructurePiece> pieces)>? solvedBridges = null)
    {
        var road = new BuiltRoad { Length = PlayerRoadCost.MeasureRouteLength(written.Own, written.Stored, newStairs) };
        foreach (RoadSpatialGrid.PlannedPath path in written.Own) road.Line.AddRange(path.Points);
        foreach (RoadCrossing c in written.Stored)
            if (!c.Invalid && BridgeStructures.HasDeck(c)) road.BridgeSpans.Add(Vector2.Distance(c.FromBank, c.ToBank));
        Vector2 start = road.Line[0], end = road.Line[road.Line.Count - 1];
        road.Refusal = PlayerRoadPolicy.CheckPlannedRoute(settings, road.Line, road.Length, road.BridgeSpans,
                PlayerRoadPolicy.HasRoadWithin, reference)
            ?? PlayerRoadPolicy.CheckCoarsePath(settings, anchor, coarsePath);
        if (road.Refusal == null && RoadExtensionApi.EvaluateAuthorizers(playerId, start, end, road.Length, road.BridgeSpans.Count, newStairs.Count) is string refused)
            road.Refusal = RoadExtensionMessages.AuthorizerRefused(refused, end);
        List<string> extraCosts = RoadExtensionApi.EvaluateExtraCostProviders(playerId, start, end, road.Length, road.BridgeSpans.Count, newStairs.Count);
        if (solvedBridges == null && written.Stored.Count > 0)
        {
            using (RoadNetworkGenerator.AsWritten(written.Footprint))
                road.Cost = PlayerRoadCost.ComputeFromPlan(written.Own, written.Stored, newStairs, world, settings.CostMultiplier, extraCosts, rules);
        }
        else
        {
            road.Cost = PlayerRoadCost.ComputeFromPlan(written.Own, written.Stored, newStairs, world, settings.CostMultiplier, extraCosts, rules, solvedBridges);
        }
        if (road.Refusal == null && !road.Cost.IsFree
            && RoadSuppliesLayout.ChestRows(road.Cost.Items.ToDictionary(i => i.PrefabName, i => i.Count), PlayerRoadFunding.StackSize) > RoadSuppliesLayout.MostChestRows)
            road.Refusal = RoadExtensionMessages.AuthorizerRefused(RoadSuppliesLayout.TooMuchForAYard, end);
        return road;
    }

    /// <summary>The rules a path is planned on: a quick lay of its staircases, or (<paramref name="fullEffort"/>) the network's own.</summary>
    public static RoadRules BoundedVerifyRules(RoadRules networkRules, bool fullEffort = false) => WithEffort(networkRules, 1000, fullEffort);

    /// <summary>The network's rules, a search held to <paramref name="iterations"/> steps, its staircases laid quickly or with
    /// the effort a generated road's are.</summary>
    internal static RoadRules WithEffort(RoadRules networkRules, int iterations, bool fullEffort) => fullEffort
        ? networkRules with { PathfindingMaxIterations = iterations }
        : networkRules with
        {
            PathfindingMaxIterations = iterations,
            StairLegExpansions = Math.Min(networkRules.StairLegExpansions, VerifyStairLegExpansions),
            StairTotalExpansions = Math.Min(networkRules.StairTotalExpansions, VerifyStairTotalExpansions),
            StairStall = Math.Min(networkRules.StairStall, VerifyStairStall),
        };

    /// <summary>
    /// A coarse path, with the steps of it climbed on stairs, planned as the road it would be built as, and its refusal: quickly first, then, where that refused the road
    /// and <paramref name="fullEffort"/> is asked, with the effort a generated road gets, from either end. The one way the preview and the server
    /// both judge a path, so a road shown is a road built. <paramref name="stairsOnly"/>: from its other end only where a staircase would not
    /// lay, for a quick answer; a road refused with its staircases laid may still do from there, as a thorough search and the server ask.
    /// turned: the road is planned from the path's other end, all its pieces and structures running from there to the path's start.
    /// </summary>
    internal static (RoadNetworkGenerator.RoadPlan planned, RoadNetworkGenerator.Refusal? refusal, RoadNetworkGenerator.WrittenRoad? written, RoadRules rules, bool turned) PlanPath(
        List<Vector2> path, IReadOnlyList<(Vector2 from, Vector2 to)> stairSteps, WorldGenerator world, RoadRules networkRules, bool fullEffort, bool stairsOnly = false)
    {
        // Refused for the road itself: not for the zones it would write into, nor for want of a road to build.
        static bool RoadRefused(RoadNetworkGenerator.RoadPlan planned, RoadNetworkGenerator.Refusal? refusal) =>
            planned.Stop == RoadNetworkGenerator.PlanStop.Staircase
            || planned.Stop == RoadNetworkGenerator.PlanStop.Planned && (planned.Plans == null || planned.Plans.Count == 0)
            || refusal != null && refusal.Zones.Count == 0;
        var quick = PlanPathOn(path, stairSteps, world, BoundedVerifyRules(networkRules));
        if (!fullEffort || !RoadRefused(quick.planned, quick.refusal)) return quick;
        RoadRules full = BoundedVerifyRules(networkRules, fullEffort: true);
        var hard = PlanPathOn(path, stairSteps, world, full);
        if (!RoadRefused(hard.planned, hard.refusal) || stairsOnly && hard.planned.Stop != RoadNetworkGenerator.PlanStop.Staircase) return hard;
        // The same path from its other end, as the search that found it may have come: a staircase that does not lay up from its
        // foot may lay down from its top. Refused so too, the first refusal stands.
        string? why = RoadSpatialGrid.LastRefusal;
        PlannerRefusalKind whyKind = RoadSpatialGrid.LastRefusalKind;
        Vector2? at = RoadSpatialGrid.SaidAt;
        var back = new List<Vector2>(path);
        back.Reverse();
        var turned = PlanPathOn(back, stairSteps, world, full);
        if (turned.planned.Stop == RoadNetworkGenerator.PlanStop.Planned && turned.planned.Plans is { Count: > 0 } && turned.refusal == null) return turned with { turned = true };
        RoadSpatialGrid.SetRefusal(why, whyKind);
        RoadSpatialGrid.RefusedAt = at;
        return hard;
    }

    private static (RoadNetworkGenerator.RoadPlan planned, RoadNetworkGenerator.Refusal? refusal, RoadNetworkGenerator.WrittenRoad? written, RoadRules rules, bool turned) PlanPathOn(
        List<Vector2> path, IReadOnlyList<(Vector2 from, Vector2 to)> stairSteps, WorldGenerator world, RoadRules rules)
    {
        float width = RoadConstants.RoadWidth;
        var finder = RoadNetworkGenerator.NewFinder(world, RoadLocationProtection.Clearance(width), rules);
        finder.TakeViaductsFrom(path);
        finder.LastStairSteps.AddRange(stairSteps);
        var (planned, refusal, written) = RoadNetworkGenerator.PlanAndCheckSearchedPath(finder, new List<Vector2>(path), width, rules, marks: null);
        return (planned, refusal, written, rules, false);
    }

    [ThreadStatic] private static CancellationToken t_stop;

    /// <summary>The searches this thread runs stop as <paramref name="ct"/> is cancelled, until disposed.</summary>
    internal static IDisposable StopsWith(CancellationToken ct)
    {
        CancellationToken before = t_stop;
        t_stop = ct;
        return new StopScope(before);
    }

    private sealed class StopScope : IDisposable
    {
        private readonly CancellationToken m_before;
        internal StopScope(CancellationToken before) => m_before = before;
        public void Dispose() => t_stop = m_before;
    }

    /// <summary>Throws on a thread whose player road was asked to stop (RoadLifecycleManager.ThrowIfCancellationRequested).</summary>
    internal static void ThrowIfStopped() => t_stop.ThrowIfCancellationRequested();

    /// <summary><paramref name="networkRules"/> for a player's road: a manual road's (<see cref="RoadRules.OfAManualRoad"/>), with
    /// <see cref="RoadRules.Weathered"/> set to <paramref name="weathered"/>.</summary>
    internal static RoadRules PlayersRules(RoadRules networkRules, bool weathered)
    {
        networkRules = networkRules.OfAManualRoad();
        if (networkRules.Weathered == weathered) return networkRules;
        return networkRules with { Weathered = weathered };
    }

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
        long began = DevBuild.Began;
        long ElapsedMsNow() => DevBuild.Built
            ? (long)((Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency)
            : 0L;
        ct.ThrowIfCancellationRequested();
        PlayerRoadSettings settings = input.Settings.Sanitized();
        Vector2 reference = request.AnchorPoint;

        PlayerRoadVerificationResult Fail(RoadExtensionRefusal refusal) => new()
        {
            Accepted = false,
            Refusal = refusal,
            ElapsedMs = ElapsedMsNow(),
        };

        if (!settings.Enabled)
            return Fail(RoadExtensionMessages.Disabled());

        if (input.World == null || input.ExpectedNetworkVersion == 0)
            return Fail(RoadExtensionMessages.NetworkNotReady());

        if (request.NetworkVersion != input.ExpectedNetworkVersion)
            return Fail(RoadExtensionMessages.NetworkChanged());

        RoadExtensionRefusal? pre = PlayerRoadPolicy.CheckPreconditions(
            settings,
            request.Mode,
            request.AnchorPoint,
            request.GuideMarks,
            input.IslandHasNetwork,
            input.IslandIsStaging,
            PlayerRoadPolicy.HasRoadWithin);
        if (pre != null) return Fail(pre);

        if (PlayerRoadPolicy.CheckCoarsePath(settings, request.AnchorPoint, request.CoarsePath) is { } badPath) return Fail(badPath);
        var cleanedPath = new List<Vector2>(request.CoarsePath.Count);
        foreach (Vector2 p in request.CoarsePath)
            if (cleanedPath.Count == 0 || Vector2.Distance(cleanedPath[cleanedPath.Count - 1], p) >= 0.05f) cleanedPath.Add(p);

        if (cleanedPath.Count < 2)
            return Fail(RoadExtensionMessages.InvalidPath());

        cleanedPath = EnsureMinPlanningPoints(cleanedPath, (a, b) => IsWholeStep(a, b, request.StairSteps, input.World, input.Rules));

        // Non-isolation check on coarse path endpoints BEFORE invoking the planner.
        if (!PlayerRoadPolicy.IsOnRoad(cleanedPath[0]) && !PlayerRoadPolicy.IsOnRoad(cleanedPath[cleanedPath.Count - 1]))
            return Fail(RoadExtensionMessages.CannotConnectToNetwork(settings.MaxExtensionLength, reference, cleanedPath[cleanedPath.Count - 1]));

        // Check endpoints on walkable dry land (water crossings in the middle are handled by crossing detection).
        if (!RoadWater.Walked(input.World, cleanedPath[0], input.Rules.OfAManualRoad()))
            return Fail(RoadExtensionMessages.NotWalked(input.World, reference, cleanedPath[0]));
        if (!RoadWater.Walked(input.World, cleanedPath[cleanedPath.Count - 1], input.Rules.OfAManualRoad()))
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
                if (PlayerRoadSnapshot.HitsWard(prev, p, input.ForeignWards, out Vector2 wardHit))
                    return Fail(RoadExtensionMessages.ForeignBuildOrWard(reference, wardHit));
            }
        }

        // Run authoritative bounded PlanSearchedPath (which executes SnapToNetwork + PlanFromPath + RoadRefusal).
        RoadRules commitRules = PlayersRules(input.Rules, PlayerRoadSettings.Weathered);
        float width = RoadConstants.RoadWidth;
        // Checked on the network as it stands, whatever a survey here has kept of it.
        IslandMemos.End(0);
        BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(input.World);
        try
        {
            return RoadNetworkGenerator.GenerationScratch.ForWorker(() =>
            {
                ct.ThrowIfCancellationRequested();
                using IDisposable stops = StopsWith(ct);
                HashSet<Vector2s> avoidedZones = input.ProtectedTerrainZones.Count == 0
                    ? input.ForeignAvoidedZones
                    : new HashSet<Vector2s>(input.ForeignAvoidedZones.Concat(input.ProtectedTerrainZones));
                using IDisposable avoiding = NetworkCutoff.AvoidWhilePlanning(avoidedZones, RoadSpatialGrid.ZoneReach(width));
                using IDisposable prefilter = RoadNetworkGenerator.UsePlannedStructurePrefilter();
                var (planned, roadRefusal, written, boundedRules, turned) = PlanPath(cleanedPath, request.StairSteps, input.World, commitRules, fullEffort: true);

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
                    DevBuild.Say(
                        $"[PlayerRoadVerifier] PlanSearchedPath returned no plans: raw='{RoadSpatialGrid.LastRefusal}' at {RoadSpatialGrid.SaidAt}");
                    return Fail(RoadExtensionMessages.TranslatePlannerRefusal(
                        RoadSpatialGrid.LastRefusalKind,
                        RoadSpatialGrid.SaidAt,
                        reference,
                        RoadConstants.MaxBridgeSpan,
                        rawDetail: RoadSpatialGrid.LastRefusal));
                }

                if (roadRefusal != null)
                {
                    DevBuild.Say(
                        $"[PlayerRoadVerifier] RoadRefusal: raw='{roadRefusal.Said}' at {roadRefusal.At} zones={roadRefusal.Zones.Count} [{(roadRefusal.Zones.Count > 0 ? string.Join(",", roadRefusal.Zones.Select(z => $"({z.x},{z.y})")) : "none")}]");
                    if (roadRefusal.Zones.Count > 0)
                    {
                        bool hitForeign = false;
                        for (int i = 0; i < roadRefusal.Zones.Count; i++)
                        {
                            if (input.ForeignAvoidedZones.Contains(roadRefusal.Zones[i]))
                            {
                                hitForeign = true;
                                break;
                            }
                        }
                        return Fail(hitForeign
                            ? RoadExtensionMessages.ForeignBuildOrWard(reference, roadRefusal.At)
                            : RoadExtensionMessages.ProtectedZone(reference, roadRefusal.At));
                    }
                    return Fail(RoadExtensionMessages.TranslatePlannerRefusal(
                        roadRefusal.Kind, roadRefusal.At, reference, RoadConstants.MaxBridgeSpan, rawDetail: roadRefusal.Said));
                }

                if (written == null || written.Own.Count == 0)
                    return Fail(RoadExtensionMessages.AlreadyConnected(cleanedPath[0]));

                List<RoadSpatialGrid.PlannedPath> ownPaths = written.Own;
                List<RoadCrossing> storedCrossings = written.Stored;
                List<RoadStairSpan> newStairs = planned.Stairs.FindAll(st => !st.Existing);
                var denseLine = new List<Vector2>();
                for (int p = 0; p < ownPaths.Count; p++)
                    denseLine.AddRange(ownPaths[p].Points);

                // Final foreign ward check on the shaped dense road.
                for (int i = 1; i < denseLine.Count; i++)
                {
                    if (PlayerRoadSnapshot.HitsWard(denseLine[i - 1], denseLine[i], input.ForeignWards, out Vector2 wardHit))
                        return Fail(RoadExtensionMessages.ForeignBuildOrWard(reference, wardHit));
                }

                // Check foreign-zone protection (whole-zone, unchanged) and 2D proximity to this player's own structures.
                HashSet<Vector2s> reachedZones = ManualRoads.ZonesReached(written.Footprint, storedCrossings, boundedRules);
                var ownZonesTouched = new List<Vector2s>();
                foreach (Vector2s z in reachedZones)
                {
                    if (input.ForeignAvoidedZones.Contains(z))
                        return Fail(RoadExtensionMessages.ForeignBuildOrWard(reference, ZoneCenter2D(z)));
                    if (input.ProtectedTerrainZones.Contains(z))
                        return Fail(RoadExtensionMessages.ProtectedZone(reference, ZoneCenter2D(z)));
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
                    return Fail(RoadExtensionMessages.OwnBuildConfirmation(reference, nearestOwnStructure));
                }

                Vector2 startPt = denseLine[0];
                Vector2 endPt = denseLine[denseLine.Count - 1];

                ct.ThrowIfCancellationRequested();

                // Pre-solve bridges and settle + dress staircases (including deck flights) ONCE on this background
                // verification thread (on the exact written ground + network rules) so both cost pricing and commit
                // reuse the exact same solve without solving any bridge twice.
                IReadOnlyList<(RoadCrossing site, List<StructurePiece> pieces)>? solvedBridges =
                    RoadNetworkGenerator.SolveAhead(written.Footprint, ownPaths, storedCrossings, input.ExpectedNetworkVersion, commitRules, input.World);

                BuiltRoad road = JudgeBuilt(settings, written, newStairs, request.CoarsePath, request.AnchorPoint,
                    request.PlayerId, reference, input.World, commitRules, solvedBridges);
                if (road.Refusal != null) return Fail(road.Refusal);

                var plan = new ManualRoads.Plan
                {
                    Epoch = input.WorldEpoch,
                    Version = input.ExpectedNetworkVersion,
                    Start = startPt,
                    End = endPt,
                    Paths = ownPaths,
                    Crossings = storedCrossings,
                    Stairs = newStairs,
                    Append = written.Footprint,
                    PlayerZones = ownZonesTouched,
                };

                return new PlayerRoadVerificationResult
                {
                    Accepted = true,
                    LengthMeters = road.Length,
                    BridgeCount = road.BridgeSpans.Count,
                    StairCount = newStairs.Count,
                    Cost = road.Cost,
                    Plan = plan,
                    Dots = (request.UseConstructionYard || request.BuildDots) ? PlayerRoadClientPlanner.BuildPreviewDots(written, newStairs, input.World, commitRules, turned) : null,
                    ElapsedMs = ElapsedMsNow(),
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
            PlannerRefusalKind kind = ex is RoadRefusalException rre ? rre.Kind : PlannerRefusalKind.Unknown;
            return Fail(RoadExtensionMessages.TranslatePlannerRefusal(kind, null, reference, RoadConstants.MaxBridgeSpan, rawDetail: ex.Message));
        }
        finally
        {
            IslandMemos.End(0);
            BiomeBlendedHeight.EndHeights(heights);
        }
    }

    /// <summary>
    /// Atomically commits a verified player road plan on the server main thread through the single admission owner
    /// (<see cref="ManualRoads.Commit(ManualRoads.Plan, RoadRules, string?, string?, Action{int}?)"/>, holding <see cref="ManualRoads.Busy"/> across the write and rollback
    /// interval). Re-validates network version and staged-island reach before mutating the network. True once the road has joined the network, though what
    /// follows from that failed (it is logged; <paramref name="record"/> may then be null).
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
        string paidMaterials = "",
        PlayerRoadUndoSnapshot? undoSnapshot = null)
    {
        record = null;
        refusal = null;
        affectedZones = new HashSet<Vector2s>();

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

        RoadRules commitRules = PlayersRules(rules, PlayerRoadSettings.Weathered);
        HashSet<Vector2s> zones = ManualRoads.ZonesReached(verified.Plan.Append, verified.Plan.Crossings, commitRules);
        if (StagedIslands.ManualRoadRefusalReaching(zones) != null)
        {
            refusal = RoadExtensionMessages.IslandStaging(verified.Plan.End);
            return false;
        }

        PlayerExtensionRecord? recordedAs = null;
        int before = RoadSpatialGrid.RoadNetworkVersion;
        void Record(int commitId) => recordedAs = PlayerRoadLedger.RecordCommit(
            creatorId,
            islandKey,
            verified.Plan.Start,
            verified.Plan.End,
            verified.LengthMeters,
            verified.BridgeCount,
            verified.StairCount,
            nowUnixUtc,
            commitId,
            paidMaterials,
            undoSnapshot);
        try
        {
            ManualRoads.Commit(verified.Plan, commitRules, creatorId, PlayerRoadLedger.PeekNextExtensionId(), Record);
            record = recordedAs;
            affectedZones = zones;
            return true;
        }
        // The road joined the network, whatever failed after: it is built, and is paid for, recorded and laid as one.
        catch (Exception ex) when (ex is not OutOfMemoryException && RoadSpatialGrid.RoadNetworkVersion != before)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadVerifier] The road is built, but something failed after it was: {ex}");
            try
            {
                if (recordedAs == null && RoadNetworkCommitLog.LatestRevertibleManualCommit() is { } built && built.ParentVersion == before) Record(built.CommitId);
                ManualRoadApplication.Joined(zones);
            }
            catch (Exception again) when (again is not OutOfMemoryException) { ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadVerifier] Nor could that be made good: {again}"); }
            record = recordedAs;
            affectedZones = zones;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadVerifier] Atomic commit failed: {ex.Message}");
            PlannerRefusalKind kind = ex is RoadRefusalException rre ? rre.Kind : PlannerRefusalKind.Unknown;
            refusal = RoadExtensionMessages.TranslatePlannerRefusal(kind, verified.Plan.End, verified.Plan.Start, rawDetail: ex.Message);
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
                        float candidate = (pt - Geometry2D.NearestOnSegment(pt, pts[i - 1], pts[i])).sqrMagnitude;
                        if (candidate < dSq) dSq = candidate;
                    }
                }
            }

            for (int c = 0; c < crossings.Count; c++)
            {
                RoadCrossing cr = crossings[c];
                if (cr.Invalid) continue;
                float candidate = (pt - Geometry2D.NearestOnSegment(pt, cr.FromBank, cr.ToBank)).sqrMagnitude;
                if (candidate < dSq) dSq = candidate;
            }

            for (int st = 0; st < stairs.Count; st++)
            {
                RoadStairSpan span = stairs[st];
                if (span.Existing) continue;
                float spanDist = (pt - Geometry2D.NearestOnSegment(pt, span.FromPoint, span.ToPoint)).sqrMagnitude;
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

    /// <summary>
    /// Ensures short 2- or 3-point player road polylines (at least 4 m long) have at least 4 control points
    /// so <see cref="RoadNetworkGenerator.PlanSearchedPath"/>'s zero-radius endpoint trim preserves them without
    /// altering core world-generation trimming semantics. A step that is one structure (<paramref name="isWhole"/>) stays whole.
    /// </summary>
    internal static List<Vector2> EnsureMinPlanningPoints(List<Vector2> path, Func<Vector2, Vector2, bool>? isWhole = null)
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
            if (isWhole?.Invoke(a, b) == true) return path;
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
            if (isWhole?.Invoke(path[i - 1], path[i]) != true)
                bisected.Add(Vector2.Lerp(path[i - 1], path[i], 0.5f));
            bisected.Add(path[i]);
        }
        return bisected;
    }

    /// <summary>Whether a step of a coarse path is one structure, kept whole: a staircase's step or a viaduct.</summary>
    internal static bool IsWholeStep(Vector2 from, Vector2 to, IReadOnlyList<(Vector2 from, Vector2 to)> stairSteps, WorldGenerator world, RoadRules rules)
    {
        for (int i = 0; i < stairSteps.Count; i++)
            if (DvergrViaduct.SameJump(from, to, stairSteps[i].from, stairSteps[i].to)) return true;
        return IsViaductStep(from, to, world, rules);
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
                Exception? baseEx = running.task.Exception?.GetBaseException();
                PlannerRefusalKind kind = baseEx is RoadRefusalException rre ? rre.Kind : PlannerRefusalKind.Unknown;
                result = new PlayerRoadVerificationResult
                {
                    Accepted = false,
                    Refusal = RoadExtensionMessages.TranslatePlannerRefusal(kind, null, running.item.Request.AnchorPoint, rawDetail: baseEx?.Message),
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
        var task = RoadParallel.BehindTheGame(() => PlayerRoadVerifier.VerifyCoarsePath(next.Request, next.Input, ct), ct);
        _active = (next, task, cts);
    }
}
