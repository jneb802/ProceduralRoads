using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Pure geometry representation of one player-placed piece in a bridge job corridor,
/// decoupled from Unity scene objects so evaluation is fully unit-testable.
/// </summary>
public readonly struct PlayerBridgePiece
{
    public readonly Vector3 Min;
    public readonly Vector3 Max;
    public readonly bool IsWalkable;
    public readonly string Prefab;

    public PlayerBridgePiece(Vector3 min, Vector3 max, bool isWalkable = true, string prefab = "")
    {
        Min = min;
        Max = max;
        IsWalkable = isWalkable;
        Prefab = prefab ?? "";
    }
}

/// <summary>
/// Detailed slice-by-slice result of <see cref="BridgeJobEvaluator.Evaluate"/>.
/// </summary>
public readonly struct BridgeEvaluationResult
{
    public readonly bool MeetsDefaultSpec;
    public readonly float SpanCoverage;
    public readonly int PlayerPieceCount;
    public readonly float MinDeckAboveWater;
    public readonly int CoveredBuckets;
    public readonly int TotalBuckets;
    public readonly bool ContinuousBankToBank;
    public readonly string Summary;
    public readonly string[] SliceLines;

    public BridgeEvaluationResult(
        bool meetsDefaultSpec,
        float spanCoverage,
        int playerPieceCount,
        float minDeckAboveWater,
        int coveredBuckets,
        int totalBuckets,
        bool continuousBankToBank,
        string summary,
        string[] sliceLines)
    {
        MeetsDefaultSpec = meetsDefaultSpec;
        SpanCoverage = spanCoverage;
        PlayerPieceCount = playerPieceCount;
        MinDeckAboveWater = minDeckAboveWater;
        CoveredBuckets = coveredBuckets;
        TotalBuckets = totalBuckets;
        ContinuousBankToBank = continuousBankToBank;
        Summary = summary;
        SliceLines = sliceLines;
    }
}

/// <summary>
/// Evaluates player-built bridges across a bridge job span and restores procedural bridges while respecting
/// player-placed pieces (<see cref="PlayerChanges.IsPlayers"/>).
/// The one owner of player-bridge evaluation and bridge-job restoration (docs/OWNERS.md).
/// </summary>
public static class BridgeJobEvaluator
{
    /// <summary>Corridor extension past each bank along the crossing axis.</summary>
    public const float CorridorBankMargin = 2f;
    /// <summary>Corridor half-width across the crossing axis.</summary>
    public const float CorridorHalfWidth = 4f;
    /// <summary>Slice length along the span for coverage evaluation.</summary>
    public const float BucketLength = 1.5f;
    /// <summary>Minimum continuous walkable width across a slice.</summary>
    public const float MinWalkableWidth = 1.8f;
    /// <summary>Minimum height of walkable deck above water level.</summary>
    public const float MinAboveWater = 0.3f;
    /// <summary>Minimum vertical headroom above a walkable deck slice.</summary>
    public const float MinHeadroom = 2.2f;
    /// <summary>Default span coverage fraction required to pass.</summary>
    public const float DefaultCoverageThreshold = 0.95f;
    /// <summary>Minimum 3D clearance around any surviving player piece when re-laying ruin pieces after a reopen.</summary>
    internal const float RuinPlayerClearance = 1.5f;
    /// <summary>Position match tolerance (metres) when matching live mod structure ZDOs to a crossing's planned pieces.</summary>
    internal const float ModPieceMatchTolerance = 0.35f;
    /// <summary>Pieces whose bottom sits no more than <see cref="RoadCrossingDetector.DeckClip"/> above the deck surface are treated as part of the deck/kerb, not overhead obstruction.</summary>
    private static float DeckSurfaceTolerance => RoadCrossingDetector.DeckClip;
    /// <summary>Fallback piece half-extents when prefab bounds are not measured.</summary>
    private static readonly Vector3 FallbackHalfExtents = new(1f, 0.25f, 1f);

    /// <summary>Zones touched by the crossing's oriented corridor <c>[FromBank - 2 m .. ToBank + 2 m] x +-4 m</c>.</summary>
    public static HashSet<Vector2s> CorridorZones(Vector2 fromBank, Vector2 toBank)
    {
        var zones = new HashSet<Vector2s>();
        Vector2 delta = toBank - fromBank;
        float span = delta.magnitude;
        Vector2 dir = span > 1e-4f ? delta * (1f / span) : new Vector2(1f, 0f);
        Vector2 side = new(-dir.y, dir.x);
        Vector2 a = fromBank - dir * CorridorBankMargin;
        Vector2 b = toBank + dir * CorridorBankMargin;
        Vector2 c0 = a - side * CorridorHalfWidth;
        Vector2 c1 = a + side * CorridorHalfWidth;
        Vector2 c2 = b - side * CorridorHalfWidth;
        Vector2 c3 = b + side * CorridorHalfWidth;
        Vector2 low = new(
            Mathf.Min(Mathf.Min(c0.x, c1.x), Mathf.Min(c2.x, c3.x)),
            Mathf.Min(Mathf.Min(c0.y, c1.y), Mathf.Min(c2.y, c3.y)));
        Vector2 high = new(
            Mathf.Max(Mathf.Max(c0.x, c1.x), Mathf.Max(c2.x, c3.x)),
            Mathf.Max(Mathf.Max(c0.y, c1.y), Mathf.Max(c2.y, c3.y)));
        NetworkCutoff.ZonesOver(low, high, zones);
        return zones;
    }

    /// <summary>
    /// Whether world point <paramref name="point"/> lies inside the oriented crossing corridor
    /// <c>[from - (CorridorBankMargin + extraPadding) .. to + (CorridorBankMargin + extraPadding)] x +-(CorridorHalfWidth + extraPadding)</c>.
    /// The one owner of bridge-job corridor geometry (docs/OWNERS.md).
    /// </summary>
    public static bool IsInCorridor(Vector2 from, Vector2 to, Vector2 point, float extraPadding = 0f)
    {
        Vector2 delta = to - from;
        float span = delta.magnitude;
        if (span < 1e-4f) return false;
        float pad = extraPadding > 0f ? extraPadding : 0f;
        Vector2 dir = delta * (1f / span);
        Vector2 side = new(-dir.y, dir.x);
        Vector2 rel = point - from;
        float along = Vector2.Dot(rel, dir);
        float across = FloatBits.Abs(Vector2.Dot(rel, side));
        return along >= -(CorridorBankMargin + pad)
            && along <= span + CorridorBankMargin + pad
            && across <= CorridorHalfWidth + pad;
    }

    /// <summary>Whether world point <paramref name="worldXZ"/> lies inside the crossing's oriented corridor.</summary>
    public static bool InCorridor(Vector2 fromBank, Vector2 toBank, Vector2 worldXZ) =>
        IsInCorridor(fromBank, toBank, worldXZ, extraPadding: 0f);

    /// <summary>
    /// Pure geometry evaluation of player pieces across <paramref name="job"/>'s span.
    /// Slices the span into 1.5 m buckets; checks >= 1.8 m continuous walkable width above water + 0.3 m,
    /// >= 2.2 m headroom, and bank-to-bank step continuity via <see cref="StairLayout.Walkable"/>.
    /// </summary>
    public static BridgeEvaluationResult Evaluate(BridgeJobRecord job, IReadOnlyList<PlayerBridgePiece> pieces)
    {
        Vector2 from = job.FromBank2D;
        Vector2 to = job.ToBank2D;
        Vector2 delta = to - from;
        float span = delta.magnitude;
        if (span < 1e-3f)
        {
            return new BridgeEvaluationResult(false, 0f, 0, 0f, 0, 0, false, "invalid crossing span", Array.Empty<string>());
        }

        Vector2 dir = delta * (1f / span);
        Vector2 side = new(-dir.y, dir.x);
        float minDeckY = job.WaterLevel + MinAboveWater;

        // Project all pieces into the oriented corridor frame once.
        var inCorridor = new List<ProjectedPiece>();
        for (int i = 0; i < pieces.Count; i++)
        {
            PlayerBridgePiece p = pieces[i];
            ProjectBounds(p.Min, p.Max, from, dir, side, out float minAlong, out float maxAlong, out float minAcross, out float maxAcross);
            if (maxAlong < -CorridorBankMargin || minAlong > span + CorridorBankMargin) continue;
            if (maxAcross < -CorridorHalfWidth || minAcross > CorridorHalfWidth) continue;
            inCorridor.Add(new ProjectedPiece(minAlong, maxAlong,
                Mathf.Max(-CorridorHalfWidth, minAcross), Mathf.Min(CorridorHalfWidth, maxAcross),
                p.Min.y, p.Max.y, p.IsWalkable));
        }

        int bucketCount = Math.Max(1, Mathf.CeilToInt(span / BucketLength));
        var bucketCovered = new bool[bucketCount];
        var bucketDeckY = new float[bucketCount];
        var sliceLines = new string[bucketCount];
        int coveredCount = 0;
        float minAboveWater = float.PositiveInfinity;

        for (int b = 0; b < bucketCount; b++)
        {
            float bStart = b * BucketLength;
            float bEnd = Math.Min(span, (b + 1) * BucketLength);

            // Gather walkable pieces overlapping this bucket above minDeckY.
            var candidates = new List<ProjectedPiece>();
            var allInBucket = new List<ProjectedPiece>();
            for (int i = 0; i < inCorridor.Count; i++)
            {
                ProjectedPiece pp = inCorridor[i];
                if (pp.MaxAlong <= bStart + 1e-4f || pp.MinAlong >= bEnd - 1e-4f) continue;
                allInBucket.Add(pp);
                if (pp.IsWalkable && pp.MaxY >= minDeckY)
                    candidates.Add(pp);
            }

            float bestWidth = 0f;
            float bestDeckY = float.NaN;
            bool headroomBlocked = false;

            // Evaluate each distinct candidate elevation level (grouped by StairLayout.Walkable).
            for (int i = 0; i < candidates.Count; i++)
            {
                float levelY = candidates[i].MaxY;
                var walkableIntervals = new List<(float a, float b)>();
                for (int j = 0; j < candidates.Count; j++)
                {
                    if (StairLayout.Walkable(candidates[j].MaxY, levelY))
                        walkableIntervals.Add((candidates[j].MinAcross, candidates[j].MaxAcross));
                }

                List<(float a, float b)> merged = MergeIntervals(walkableIntervals);
                float rawWidth = WidestInterval(merged);

                // Subtract any overhead obstruction within (levelY + DeckSurfaceTolerance, levelY + MinHeadroom).
                var blocked = new List<(float a, float b)>();
                for (int j = 0; j < allInBucket.Count; j++)
                {
                    ProjectedPiece obs = allInBucket[j];
                    if (obs.MinY > levelY + DeckSurfaceTolerance && obs.MinY < levelY + MinHeadroom)
                        blocked.Add((obs.MinAcross, obs.MaxAcross));
                }

                List<(float a, float b)> clear = blocked.Count > 0 ? SubtractIntervals(merged, MergeIntervals(blocked)) : merged;
                float clearWidth = WidestInterval(clear);
                if (rawWidth >= MinWalkableWidth && clearWidth < MinWalkableWidth)
                    headroomBlocked = true;

                if (clearWidth > bestWidth)
                {
                    bestWidth = clearWidth;
                    bestDeckY = levelY;
                }
            }

            if (bestWidth >= MinWalkableWidth && !float.IsNaN(bestDeckY))
            {
                bucketCovered[b] = true;
                bucketDeckY[b] = bestDeckY;
                coveredCount++;
                minAboveWater = Mathf.Min(minAboveWater, bestDeckY - job.WaterLevel);
                sliceLines[b] = string.Format(CultureInfo.InvariantCulture,
                    "slice {0,2} [{1,4:F1}..{2,4:F1}m]: OK width={3:F2}m deckY={4:F2}m (+{5:F2}m water)",
                    b, bStart, bEnd, bestWidth, bestDeckY, bestDeckY - job.WaterLevel);
            }
            else
            {
                string why = candidates.Count == 0
                    ? "no walkable deck above water"
                    : headroomBlocked ? "headroom < 2.2m" : string.Format(CultureInfo.InvariantCulture, "width {0:F2}m < 1.8m", bestWidth);
                sliceLines[b] = string.Format(CultureInfo.InvariantCulture,
                    "slice {0,2} [{1,4:F1}..{2,4:F1}m]: MISS ({3})", b, bStart, bEnd, why);
            }
        }

        // Check bank-to-bank continuity and step rule between adjacent covered buckets.
        bool allCovered = coveredCount == bucketCount;
        bool stepsWalkable = true;
        int firstStepFail = -1;
        for (int b = 0; b + 1 < bucketCount; b++)
        {
            if (!bucketCovered[b] || !bucketCovered[b + 1]) continue;
            if (!StairLayout.Walkable(bucketDeckY[b], bucketDeckY[b + 1]))
            {
                stepsWalkable = false;
                if (firstStepFail < 0) firstStepFail = b;
            }
        }

        float coverage = coveredCount / (float)bucketCount;
        bool continuous = allCovered && stepsWalkable;
        bool meets = coverage >= DefaultCoverageThreshold && continuous;
        float reportedMinAboveWater = float.IsPositiveInfinity(minAboveWater) ? 0f : minAboveWater;

        string summary;
        if (meets)
        {
            summary = string.Format(CultureInfo.InvariantCulture,
                "PASS: {0}/{1} slices ({2:P0}), {3} player piece(s), min deck +{4:F2}m above water",
                coveredCount, bucketCount, coverage, inCorridor.Count, reportedMinAboveWater);
        }
        else if (!allCovered)
        {
            summary = string.Format(CultureInfo.InvariantCulture,
                "FAIL: gap in bridge ({0}/{1} slices covered, {2:P0}), {3} player piece(s)",
                coveredCount, bucketCount, coverage, inCorridor.Count);
        }
        else
        {
            summary = string.Format(CultureInfo.InvariantCulture,
                "FAIL: unwalkable step between slice {0} (y={1:F2}) and {2} (y={3:F2}), {4} player piece(s)",
                firstStepFail, bucketDeckY[firstStepFail], firstStepFail + 1, bucketDeckY[firstStepFail + 1], inCorridor.Count);
        }

        return new BridgeEvaluationResult(meets, coverage, inCorridor.Count, reportedMinAboveWater,
            coveredCount, bucketCount, continuous, summary, sliceLines);
    }

    /// <summary>
    /// Live server evaluation of player pieces across <paramref name="job"/>'s span.
    /// Returns false ("crossing zone not loaded") unless every zone the corridor touches is loaded.
    /// </summary>
    public static bool TryEvaluateLive(
        BridgeJobRecord job,
        out BridgeEvaluationResult result,
        Func<Vector2s, bool>? isZoneLoaded = null)
    {
        result = default;
        HashSet<Vector2s> zones = CorridorZones(job.FromBank2D, job.ToBank2D);
        Func<Vector2s, bool> loadedCheck = isZoneLoaded ?? IsZoneLoadedLive;
        foreach (Vector2s zone in zones)
        {
            if (!loadedCheck(zone))
            {
                result = new BridgeEvaluationResult(false, 0f, 0, 0f, 0, 0, false,
                    "crossing zone not loaded", Array.Empty<string>());
                return false;
            }
        }

        List<PlayerBridgePiece> pieces = ScanLivePlayerPieces(job, zones);
        result = Evaluate(job, pieces);
        return true;
    }

    /// <summary>
    /// Conservative player-piece guard: returns true if any ZDO with <see cref="PlayerChanges.IsPlayers"/>
    /// (and without Procedural Roads' marker) stands in the job's crossing corridor.
    /// Works on both loaded and ghost/unloaded zones via <see cref="ZDOMan"/>.
    /// </summary>
    public static bool HasPlayerPiecesInSpan(BridgeJobRecord job)
    {
        if (ZDOMan.instance == null) return false;
        HashSet<Vector2s> zones = CorridorZones(job.FromBank2D, job.ToBank2D);
        var zdos = new List<ZDO>();
        var scratch = new HashSet<ZoneSystem.SectorIndex>();
        foreach (Vector2s zone in zones)
        {
            zdos.Clear();
            scratch.Clear();
            ZDOMan.instance.FindObjects(zone, zdos, scratch);
            for (int i = 0; i < zdos.Count; i++)
            {
                ZDO zdo = zdos[i];
                if (!IsPlayerPieceZdo(zdo)) continue;
                Vector3 pos = zdo.GetPosition();
                if (InCorridor(job.FromBank2D, job.ToBank2D, new Vector2(pos.x, pos.z)))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Restores Procedural Roads' complete bridge for <paramref name="job"/>:
    /// refuses when player pieces stand in the span unless <paramref name="forceClear"/> is true,
    /// NEVER removes any player piece (<see cref="PlayerChanges.IsPlayers"/>), and spawns only the missing
    /// pieces from <see cref="BridgeStructures.SolveComplete"/>.
    /// </summary>
    internal static bool TryRestoreBridgeLive(
        string? jobId,
        string? ownerModGuid,
        bool forceClear,
        out string reason,
        bool requireServer = true)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job restoration is server-only";
            return false;
        }
        if (!BridgeJobRegistry.TryGet(jobId, out BridgeJobRecord? job) || job == null)
        {
            reason = $"unknown bridge job '{jobId}'";
            return false;
        }
        if (!job.IsUncompleted)
        {
            reason = $"bridge job '{jobId}' is already {BridgeJobRegistry.StatusToken(job.Status)}";
            return false;
        }
        if (!forceClear && HasPlayerPiecesInSpan(job))
        {
            reason = $"player pieces stand in the span of bridge job '{jobId}'; clear them or pass forceClear=true";
            return false;
        }

        RoadCrossing? crossing = FindCrossingForJob(job);
        if (crossing == null)
        {
            reason = $"no crossing found in current network for bridge job '{jobId}'";
            return false;
        }

        WorldGenerator? world = WorldGenerator.instance;
        if (world != null && ZDOMan.instance != null && ZNetScene.instance != null)
        {
            RoadRules rules = RoadRules.OfNetwork;
            int seed = world.GetSeed();
            List<StructurePiece> complete = BridgeStructures.SolveComplete(crossing, world, seed, rules);
            var condemned = new HashSet<ZDOID>();
            if (forceClear)
            {
                List<StructurePiece> ownedCandidates = CollectCrossingOwnedPieces(crossing, complete, world, seed, rules);
                StructurePlacement.ClearJobOwnedPieces(job.FromBank2D, job.ToBank2D, condemned, ownedCandidates);
            }

            if (complete.Count > 0)
            {
                BridgeStructures.Kit? kit = BridgeStructures.KitFor(crossing, world, rules);
                foreach (StructurePiece p in complete)
                {
                    p.Crossing = crossing;
                    p.Kit = kit;
                    p.HealthFraction = 1f;
                }
                List<StructurePiece> missing = FilterMissingPieces(complete, job, condemned);
                if (missing.Count > 0)
                    StructurePlacement.SpawnRestoredPieces(missing, pos => !IsZoneLoadedLive(ZoneSystem.GetZone(pos)));
            }
        }

        return BridgeJobRegistry.TryMarkRestored(jobId, ownerModGuid, out reason, requireServer: requireServer);
    }

    private static RoadCrossing? FindCrossingForJob(BridgeJobRecord job)
    {
        List<RoadCrossing> sites = BridgeLayout.DistinctSites(RoadNetworkGenerator.GetRoadCrossings());
        for (int i = 0; i < sites.Count; i++)
            if (job.MatchesCrossing(sites[i], RoadCrossing.SharedBankRadius))
                return sites[i];
        return null;
    }

    /// <summary>Returns the pieces of <paramref name="complete"/> that do not already stand as Procedural Roads pieces.</summary>
    internal static List<StructurePiece> FilterMissingPieces(
        IReadOnlyList<StructurePiece> complete,
        BridgeJobRecord job,
        ICollection<ZDOID>? condemned = null)
    {
        var standing = new List<(int prefabHash, Vector3 pos)>();
        if (ZDOMan.instance != null)
        {
            HashSet<Vector2s> zones = CorridorZones(job.FromBank2D, job.ToBank2D);
            var zdos = new List<ZDO>();
            var scratch = new HashSet<ZoneSystem.SectorIndex>();
            foreach (Vector2s zone in zones)
            {
                zdos.Clear();
                scratch.Clear();
                ZDOMan.instance.FindObjects(zone, zdos, scratch);
                for (int i = 0; i < zdos.Count; i++)
                {
                    ZDO zdo = zdos[i];
                    if (zdo.GetInt(StructurePlans.MarkerHash) != 1) continue;
                    if (condemned != null && condemned.Contains(zdo.m_uid)) continue;
                    standing.Add((zdo.GetPrefab(), zdo.GetPosition()));
                }
            }
        }

        var missing = new List<StructurePiece>();
        for (int i = 0; i < complete.Count; i++)
        {
            StructurePiece piece = complete[i];
            int hash = piece.Prefab.GetStableHashCode();
            bool present = false;
            for (int j = 0; j < standing.Count; j++)
            {
                if (standing[j].prefabHash == hash && Vector3.Distance(standing[j].pos, piece.Position) < 0.05f)
                {
                    present = true;
                    break;
                }
            }
            if (!present) missing.Add(piece);
        }
        return missing;
    }

    private static List<StructurePiece> CollectCrossingOwnedPieces(
        RoadCrossing crossing,
        List<StructurePiece> complete,
        WorldGenerator world,
        int seed,
        RoadRules rules)
    {
        var all = new List<StructurePiece>(complete.Count + 16);
        all.AddRange(complete);
        List<StructurePiece> ruin = BridgeStructures.PiecesOf(crossing, world, seed, rules);
        if (ruin.Count > 0) all.AddRange(ruin);
        if (BuiltBridges.Of(crossing) is BuiltBridge built)
        {
            List<StructurePiece> saved = built.PiecesFor(crossing);
            if (saved.Count > 0) all.AddRange(saved);
        }
        return all;
    }

    /// <summary>Whether a live mod ZDO belongs to any laid staircase run near its position.</summary>
    internal static bool IsStaircaseZdo(ZDO zdo)
    {
        Vector3 pos = zdo.GetPosition();
        List<StructurePiece> nearStairs = StairStructures.PiecesNear(pos, ModPieceMatchTolerance * 2f);
        if (nearStairs.Count == 0) return false;
        int prefab = zdo.GetPrefab();
        for (int i = 0; i < nearStairs.Count; i++)
        {
            if (nearStairs[i].Prefab.GetStableHashCode() == prefab
                && Vector3.Distance(nearStairs[i].Position, pos) <= ModPieceMatchTolerance)
                return true;
        }
        return false;
    }

    /// <summary>Whether a live mod ZDO matches one of the planned/expected pieces of this crossing.</summary>
    internal static bool MatchesAnyExpectedPiece(ZDO zdo, IReadOnlyList<StructurePiece> expected)
    {
        int prefab = zdo.GetPrefab();
        Vector3 pos = zdo.GetPosition();
        for (int i = 0; i < expected.Count; i++)
        {
            if (expected[i].Prefab.GetStableHashCode() == prefab
                && Vector3.Distance(expected[i].Position, pos) <= ModPieceMatchTolerance)
                return true;
        }
        return false;
    }

    /// <summary>Whether world point <paramref name="worldXZ"/> sits strictly inside the crossing span's deck footprint (tighter than the player-build corridor).</summary>
    internal static bool InTightCrossingSpan(Vector2 fromBank, Vector2 toBank, Vector2 worldXZ)
    {
        Vector2 delta = toBank - fromBank;
        float span = delta.magnitude;
        if (span < 1e-4f) return false;
        Vector2 dir = delta * (1f / span);
        Vector2 side = new(-dir.y, dir.x);
        Vector2 rel = worldXZ - fromBank;
        float along = Vector2.Dot(rel, dir);
        float across = FloatBits.Abs(Vector2.Dot(rel, side));
        return along >= -0.5f && along <= span + 0.5f && across <= BridgeLayout.DeckHalfWidth + 1.5f;
    }

    /// <summary>
    /// Returns true if the restored procedural bridge for <paramref name="job"/> still has its own bridge deck pieces
    /// standing (<see cref="StructurePlans.MarkerHash"/> == 1, not a player piece, and never counting neighboring staircases
    /// or a lone surviving bank abutment after the deck is gone).
    /// </summary>
    internal static bool HasLiveModBridgePiecesInSpan(BridgeJobRecord job, ICollection<ZDOID>? condemned = null)
    {
        if (ZDOMan.instance == null) return false;
        Vector2s[] zones = BridgeJobRegistry.GetCorridorZones(job);
        RoadCrossing? crossing = FindCrossingForJob(job);
        List<StructurePiece>? expectedDeck = null;
        if (crossing != null && WorldGenerator.instance is WorldGenerator world)
        {
            List<StructurePiece> complete = BridgeStructures.SolveComplete(crossing, world, world.GetSeed(), RoadRules.OfNetwork);
            if (complete.Count > 0)
            {
                expectedDeck = new List<StructurePiece>();
                for (int i = 0; i < complete.Count; i++)
                {
                    if (complete[i].Kind is StructurePieceKind.Deck or StructurePieceKind.ViaductDeck)
                        expectedDeck.Add(complete[i]);
                }
                if (expectedDeck.Count == 0)
                    expectedDeck = complete;
            }
        }

        var zdos = new List<ZDO>();
        var scratch = new HashSet<ZoneSystem.SectorIndex>();
        int matchedDeck = 0;
        foreach (Vector2s zone in zones)
        {
            zdos.Clear();
            scratch.Clear();
            ZDOMan.instance.FindObjects(zone, zdos, scratch);
            for (int i = 0; i < zdos.Count; i++)
            {
                ZDO zdo = zdos[i];
                if (condemned != null && condemned.Contains(zdo.m_uid)) continue;
                if (zdo.GetInt(StructurePlans.MarkerHash) != 1 || PlayerChanges.IsPlayers(zdo)) continue;
                if (IsStaircaseZdo(zdo)) continue;

                if (expectedDeck != null)
                {
                    if (MatchesAnyExpectedPiece(zdo, expectedDeck))
                        matchedDeck++;
                }
                else
                {
                    Vector3 pos = zdo.GetPosition();
                    if (InTightCrossingSpan(job.FromBank2D, job.ToBank2D, new Vector2(pos.x, pos.z)))
                        return true;
                }
            }
        }
        if (expectedDeck != null)
        {
            int requiredDeck = Math.Max(1, Mathf.CeilToInt(expectedDeck.Count * 0.5f));
            return matchedDeck >= requiredDeck;
        }
        return false;
    }

    /// <summary>
    /// Returns the most frequent non-zero player creator ID among player-placed pieces in the job's corridor,
    /// or <c>"auto"</c> when unavailable.
    /// </summary>
    internal static string ResolveAutoCompleterId(BridgeJobRecord job)
    {
        if (ZDOMan.instance == null) return "auto";
        HashSet<Vector2s> zones = CorridorZones(job.FromBank2D, job.ToBank2D);
        var counts = new Dictionary<long, int>();
        var zdos = new List<ZDO>();
        var scratch = new HashSet<ZoneSystem.SectorIndex>();
        foreach (Vector2s zone in zones)
        {
            zdos.Clear();
            scratch.Clear();
            ZDOMan.instance.FindObjects(zone, zdos, scratch);
            for (int i = 0; i < zdos.Count; i++)
            {
                ZDO zdo = zdos[i];
                if (!IsPlayerPieceZdo(zdo)) continue;
                Vector3 pos = zdo.GetPosition();
                if (!InCorridor(job.FromBank2D, job.ToBank2D, new Vector2(pos.x, pos.z))) continue;
                long creator = zdo.GetLong(ZDOVars.s_creator, 0L);
                if (creator == 0L) continue;
                counts.TryGetValue(creator, out int c);
                counts[creator] = c + 1;
            }
        }
        long bestCreator = 0L;
        int bestCount = 0;
        foreach (var kv in counts)
        {
            if (kv.Value > bestCount || (kv.Value == bestCount && kv.Key < bestCreator))
            {
                bestCreator = kv.Key;
                bestCount = kv.Value;
            }
        }
        return bestCreator != 0L ? bestCreator.ToString(CultureInfo.InvariantCulture) : "auto";
    }

    /// <summary>
    /// Re-lays missing ruin pieces for a reopened bridge job (respecting <see cref="BridgeJobRecord.RuinTier"/>,
    /// <see cref="BridgeJobRecord.LeaveAbutments"/>, and <see cref="PlayerChanges.IsPlayers"/> — never destroys
    /// surviving player pieces). Clears stale spawned markers on corridor zones that have no live mod pieces
    /// (and on <paramref name="skipZone"/>, which is about to be laid by <see cref="StructurePlacement.OnZoneSpawned"/>).
    /// </summary>
    internal static int RelayRuinPiecesLive(BridgeJobRecord job, RoadRules rules, Vector2s? skipZone = null)
    {
        HashSet<Vector2s> corridorZones = CorridorZones(job.FromBank2D, job.ToBank2D);
        foreach (Vector2s zone in corridorZones)
        {
            if (skipZone is Vector2s skip && zone == skip)
            {
                StructurePlans.ForgetSpawned(zone);
                continue;
            }
            if (ZDOMan.instance != null && !StructurePlans.ZoneHasLivePieces(zone, laidByPlan: false))
                StructurePlans.ForgetSpawned(zone);
        }

        if (!RoadLifecycleManager.HoldsTheNetwork || WorldGenerator.instance == null
            || ZDOMan.instance == null || ZNetScene.instance == null)
            return 0;

        RoadCrossing? crossing = FindCrossingForJob(job);
        if (crossing == null) return 0;

        WorldGenerator world = WorldGenerator.instance;
        List<StructurePiece> ruin = BridgeStructures.PiecesOf(crossing, world, world.GetSeed(), rules);
        if (ruin.Count == 0) return 0;

        List<StructurePiece> missing = FilterMissingPieces(ruin, job);
        if (missing.Count == 0) return 0;

        // Collect surviving player piece positions in the corridor so ruins never spawn inside/through player pieces.
        var playerPositions = new List<Vector3>();
        var zdos = new List<ZDO>();
        var scratch = new HashSet<ZoneSystem.SectorIndex>();
        foreach (Vector2s zone in corridorZones)
        {
            zdos.Clear();
            scratch.Clear();
            ZDOMan.instance.FindObjects(zone, zdos, scratch);
            for (int i = 0; i < zdos.Count; i++)
            {
                ZDO zdo = zdos[i];
                if (!IsPlayerPieceZdo(zdo)) continue;
                Vector3 p = zdo.GetPosition();
                if (InCorridor(job.FromBank2D, job.ToBank2D, new Vector2(p.x, p.z)))
                    playerPositions.Add(p);
            }
        }

        var toSpawn = new List<StructurePiece>(missing.Count);
        for (int i = 0; i < missing.Count; i++)
        {
            StructurePiece piece = missing[i];
            Vector2s zone = ZoneSystem.GetZone(piece.Position);
            if (skipZone is Vector2s skip && zone == skip) continue;
            if (NetworkCutoff.Excludes(zone)) continue;
            if (ZoneSystem.instance != null && !ZoneSystem.instance.IsZoneGenerated(zone)) continue;
            bool blockedByPlayer = false;
            for (int j = 0; j < playerPositions.Count; j++)
            {
                if (Vector3.Distance(piece.Position, playerPositions[j]) < RuinPlayerClearance)
                {
                    blockedByPlayer = true;
                    break;
                }
            }
            if (blockedByPlayer) continue;
            toSpawn.Add(piece);
        }
        if (toSpawn.Count == 0) return 0;

        return StructurePlacement.SpawnRestoredPieces(toSpawn, pos => !IsZoneLoadedLive(ZoneSystem.GetZone(pos)));
    }

    private static bool IsPlayerPieceZdo(ZDO zdo) =>
        PlayerChanges.IsPlayers(zdo)
        && zdo.GetInt(StructurePlans.MarkerHash) == 0
        && zdo.GetString(StructurePlans.AppendKeyHash, "").Length == 0;

    internal static bool IsZoneLoadedLive(Vector2s zone) =>
        ZoneSystem.instance != null && ZoneSystem.instance.IsZoneGenerated(zone) && IsZoneActive(zone);

    private static bool IsZoneActive(Vector2s zone)
    {
        if (Heightmap.GetAllHeightmaps() is { } maps)
        {
            foreach (Heightmap hm in maps)
                if (hm != null && ZoneSystem.GetZone(hm.transform.position) == zone)
                    return true;
        }
#if !ROADS_TESTS
        if (ZNet.instance != null && ZDOMan.instance != null)
        {
            Vector3 zonePos = ZoneSystem.GetZonePos(zone);
            foreach (ZNetPeer peer in ZNet.instance.GetPeers())
            {
                if (peer != null && ZDOMan.instance.IsInPeerActiveArea(zonePos, peer.m_uid))
                    return true;
            }
        }
#endif
        return false;
    }

    internal static List<PlayerBridgePiece> ScanLivePlayerPieces(BridgeJobRecord job, HashSet<Vector2s> zones)
    {
        var pieces = new List<PlayerBridgePiece>();
        if (ZDOMan.instance == null) return pieces;
        var zdos = new List<ZDO>();
        var scratch = new HashSet<ZoneSystem.SectorIndex>();
        foreach (Vector2s zone in zones)
        {
            zdos.Clear();
            scratch.Clear();
            ZDOMan.instance.FindObjects(zone, zdos, scratch);
            for (int i = 0; i < zdos.Count; i++)
            {
                ZDO zdo = zdos[i];
                if (!IsPlayerPieceZdo(zdo)) continue;
                Vector3 pos = zdo.GetPosition();
                if (!InCorridor(job.FromBank2D, job.ToBank2D, new Vector2(pos.x, pos.z))) continue;

                string prefabName = ResolvePrefabName(zdo.GetPrefab());
                ComputeWorldBounds(zdo, prefabName, out Vector3 min, out Vector3 max);
                bool walkable = IsWalkableBounds(min, max, prefabName);
                pieces.Add(new PlayerBridgePiece(min, max, walkable, prefabName));
            }
        }
        return pieces;
    }

    private static string ResolvePrefabName(int prefabHash)
    {
        if (ZNetScene.instance != null && ZNetScene.instance.GetPrefab(prefabHash) is GameObject prefab)
            return prefab.name;
        return "";
    }

    private static void ComputeWorldBounds(ZDO zdo, string prefabName, out Vector3 min, out Vector3 max)
    {
        Vector3 pos = zdo.GetPosition();
        Quaternion rot = zdo.GetRotation();
        if (prefabName.Length > 0 && BuriedPieces.BoundsOf(prefabName, out Vector3 localMin, out Vector3 localMax))
        {
            TransformBox(pos, rot, localMin, localMax, out min, out max);
            return;
        }
        TransformBox(pos, rot, new Vector3(-FallbackHalfExtents.x, -FallbackHalfExtents.y, -FallbackHalfExtents.z), FallbackHalfExtents, out min, out max);
    }

    private static void TransformBox(Vector3 pos, Quaternion rot, Vector3 localMin, Vector3 localMax, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 c = pos + rot * new Vector3(
                (corner & 1) == 0 ? localMin.x : localMax.x,
                (corner & 2) == 0 ? localMin.y : localMax.y,
                (corner & 4) == 0 ? localMin.z : localMax.z);
            min = new Vector3(Mathf.Min(min.x, c.x), Mathf.Min(min.y, c.y), Mathf.Min(min.z, c.z));
            max = new Vector3(Mathf.Max(max.x, c.x), Mathf.Max(max.y, c.y), Mathf.Max(max.z, c.z));
        }
    }

    private static bool IsWalkableBounds(Vector3 min, Vector3 max, string prefabName)
    {
        float wx = max.x - min.x;
        float wz = max.z - min.z;
        float h = max.y - min.y;
        // Narrow vertical poles/walls alone are not deck surfaces; floors, stairs, beams, slabs are.
        if (prefabName.IndexOf("floor", StringComparison.OrdinalIgnoreCase) >= 0
            || prefabName.IndexOf("stair", StringComparison.OrdinalIgnoreCase) >= 0
            || prefabName.IndexOf("roof", StringComparison.OrdinalIgnoreCase) >= 0
            || prefabName.IndexOf("plank", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        return Math.Max(wx, wz) >= 0.8f && Math.Min(wx, wz) >= 0.4f && h <= 2.5f;
    }

    private static void ProjectBounds(
        Vector3 min, Vector3 max, Vector2 origin, Vector2 dir, Vector2 side,
        out float minAlong, out float maxAlong, out float minAcross, out float maxAcross)
    {
        minAlong = float.PositiveInfinity;
        maxAlong = float.NegativeInfinity;
        minAcross = float.PositiveInfinity;
        maxAcross = float.NegativeInfinity;
        for (int i = 0; i < 4; i++)
        {
            Vector2 c = new((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.z : max.z);
            Vector2 rel = c - origin;
            float along = Vector2.Dot(rel, dir);
            float across = Vector2.Dot(rel, side);
            if (along < minAlong) minAlong = along;
            if (along > maxAlong) maxAlong = along;
            if (across < minAcross) minAcross = across;
            if (across > maxAcross) maxAcross = across;
        }
    }

    private static List<(float a, float b)> MergeIntervals(List<(float a, float b)> intervals)
    {
        var merged = new List<(float a, float b)>();
        if (intervals.Count == 0) return merged;
        intervals.Sort((x, y) => x.a.CompareTo(y.a));
        (float curA, float curB) = intervals[0];
        for (int i = 1; i < intervals.Count; i++)
        {
            var next = intervals[i];
            if (next.a <= curB + 0.05f)
                curB = Mathf.Max(curB, next.b);
            else
            {
                merged.Add((curA, curB));
                curA = next.a;
                curB = next.b;
            }
        }
        merged.Add((curA, curB));
        return merged;
    }

    private static List<(float a, float b)> SubtractIntervals(List<(float a, float b)> source, List<(float a, float b)> subtract)
    {
        var current = new List<(float a, float b)>(source);
        foreach (var (subA, subB) in subtract)
        {
            var next = new List<(float a, float b)>();
            foreach (var (a, b) in current)
            {
                if (subB <= a || subA >= b)
                {
                    next.Add((a, b));
                    continue;
                }
                if (subA > a) next.Add((a, subA));
                if (subB < b) next.Add((subB, b));
            }
            current = next;
        }
        return current;
    }

    private static float WidestInterval(List<(float a, float b)> intervals)
    {
        float best = 0f;
        for (int i = 0; i < intervals.Count; i++)
        {
            float w = intervals[i].b - intervals[i].a;
            if (w > best) best = w;
        }
        return best;
    }

    private readonly struct ProjectedPiece
    {
        public readonly float MinAlong, MaxAlong, MinAcross, MaxAcross, MinY, MaxY;
        public readonly bool IsWalkable;

        public ProjectedPiece(float minAlong, float maxAlong, float minAcross, float maxAcross, float minY, float maxY, bool isWalkable)
        {
            MinAlong = minAlong; MaxAlong = maxAlong; MinAcross = minAcross; MaxAcross = maxAcross;
            MinY = minY; MaxY = maxY; IsWalkable = isWalkable;
        }
    }
}
