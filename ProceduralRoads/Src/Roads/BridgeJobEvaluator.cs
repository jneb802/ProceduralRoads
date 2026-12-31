using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The shape of one piece's prefab as a bridge deck reads it, about the piece's origin, unturned: the box round its solid
/// colliders, and its walking surface, the plane of its top face a player stands on (<see cref="RoadRockPolicy.PlayerSlideAngle"/>),
/// none for a piece with no such face. A floor's surface is level at its top; a stair's or a pitched roof's rises across it.
/// </summary>
public readonly struct PieceShape
{
    public readonly Vector3 LocalMin;
    public readonly Vector3 LocalMax;
    public readonly bool Walkable;
    /// <summary>The walking surface's height over the origin at local (0, 0).</summary>
    public readonly float SurfaceY;
    /// <summary>How far the walking surface rises a metre along local x (<c>x</c>) and local z (<c>y</c>).</summary>
    public readonly Vector2 SurfaceSlope;

    public PieceShape(Vector3 localMin, Vector3 localMax, bool walkable, float surfaceY, Vector2 surfaceSlope)
    {
        LocalMin = localMin;
        LocalMax = localMax;
        Walkable = walkable;
        SurfaceY = surfaceY;
        SurfaceSlope = surfaceSlope;
    }

    /// <summary>A level piece walked on its top (a floor).</summary>
    public static PieceShape Flat(Vector3 localMin, Vector3 localMax) => new(localMin, localMax, true, localMax.y, default(Vector2));

    /// <summary>A piece nobody walks on (no face a player stands on): only in the way.</summary>
    public static PieceShape Solid(Vector3 localMin, Vector3 localMax) => new(localMin, localMax, false, localMax.y, default(Vector2));
}

/// <summary>
/// Pure geometry representation of one player-placed piece in a bridge job corridor,
/// decoupled from Unity scene objects so evaluation is fully unit-testable.
/// Supports both axis-aligned bounds and exact oriented boxes (OBB) so diagonal bridges
/// never suffer AABB inflation, and a walking surface that rises across the piece (<see cref="PieceShape"/>: a stair's ramp).
/// </summary>
public readonly struct PlayerBridgePiece
{
    public readonly Vector3 Min;
    public readonly Vector3 Max;
    public readonly bool IsWalkable;
    public readonly string Prefab;
    public readonly bool HasOrientedBox;
    public readonly Vector3 Position;
    public readonly Quaternion Rotation;
    public readonly Vector3 LocalMin;
    public readonly Vector3 LocalMax;
    /// <summary>The walking surface's height over <see cref="Position"/> at local (0, 0) (<see cref="PieceShape.SurfaceY"/>).</summary>
    public readonly float SurfaceY;
    /// <summary>The walking surface's rise a metre along local x and local z (<see cref="PieceShape.SurfaceSlope"/>).</summary>
    public readonly Vector2 SurfaceSlope;

    public PlayerBridgePiece(Vector3 min, Vector3 max, bool isWalkable = true, string prefab = "")
    {
        Min = min;
        Max = max;
        IsWalkable = isWalkable;
        Prefab = prefab ?? "";
        HasOrientedBox = false;
        Position = (min + max) * 0.5f;
        Rotation = Quaternion.identity;
        LocalMin = min - Position;
        LocalMax = max - Position;
        SurfaceY = LocalMax.y;
        SurfaceSlope = default(Vector2);
    }

    public PlayerBridgePiece(Vector3 position, Quaternion rotation, Vector3 localMin, Vector3 localMax, bool isWalkable = true, string prefab = "")
        : this(position, rotation, new PieceShape(localMin, localMax, isWalkable, localMax.y, default(Vector2)), prefab)
    {
    }

    public PlayerBridgePiece(Vector3 position, Quaternion rotation, PieceShape shape, string prefab = "")
    {
        BridgeJobEvaluator.TransformBox(position, rotation, shape.LocalMin, shape.LocalMax, out Min, out Max);
        IsWalkable = shape.Walkable;
        Prefab = prefab ?? "";
        HasOrientedBox = true;
        Position = position;
        Rotation = rotation;
        LocalMin = shape.LocalMin;
        LocalMax = shape.LocalMax;
        SurfaceY = shape.SurfaceY;
        SurfaceSlope = shape.SurfaceSlope;
    }

    /// <summary>The walking surface's plane at world point <paramref name="worldXZ"/>, not held to the piece's box.</summary>
    internal float PlaneAt(Vector2 worldXZ)
    {
        Vector3 local = Quaternion.Inverse(Rotation) * new Vector3(worldXZ.x - Position.x, 0f, worldXZ.y - Position.z);
        return Position.y + SurfaceY + SurfaceSlope.x * local.x + SurfaceSlope.y * local.z;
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
    /// <summary>World-space center of each failed slice or unwalkable step boundary.</summary>
    public readonly Vector3[] FailedPoints;
    /// <summary>Pairs <c>[start0, end0, start1, end1, ...]</c> marking each contiguous failed section in world space.</summary>
    public readonly Vector3[] MissingEndpoints;
    /// <summary>Bitmask of failed bridge rules (<see cref="BridgeJobEvaluator.RuleGap"/>, <see cref="BridgeJobEvaluator.RuleWidth"/>, <see cref="BridgeJobEvaluator.RuleAboveWater"/>, <see cref="BridgeJobEvaluator.RuleHeadroom"/>).</summary>
    public readonly int FailedRules;

    public BridgeEvaluationResult(
        bool meetsDefaultSpec,
        float spanCoverage,
        int playerPieceCount,
        float minDeckAboveWater,
        int coveredBuckets,
        int totalBuckets,
        bool continuousBankToBank,
        string summary,
        string[] sliceLines,
        Vector3[]? failedPoints = null,
        Vector3[]? missingEndpoints = null,
        int failedRules = 0)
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
        FailedPoints = failedPoints ?? Array.Empty<Vector3>();
        MissingEndpoints = missingEndpoints ?? Array.Empty<Vector3>();
        FailedRules = failedRules;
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
    /// <summary>Slice length along the span for coverage evaluation and its report lines.</summary>
    public const float BucketLength = 1.5f;
    /// <summary>Minimum continuous walkable width across a slice.</summary>
    public const float MinWalkableWidth = 1.8f;
    /// <summary>Minimum height of walkable deck above water level.</summary>
    public const float MinAboveWater = 0.3f;
    /// <summary>Failed-rule bit 0: gap or unwalkable step from bank to bank (a deck not meeting a bank's road included).</summary>
    public const int RuleGap = 1 << 0;
    /// <summary>Failed-rule bit 1: walkable floor width narrower than <see cref="MinWalkableWidth"/>.</summary>
    public const int RuleWidth = 1 << 1;
    /// <summary>Failed-rule bit 2: walkable floor sits below <c>WaterLevel + MinAboveWater</c>.</summary>
    public const int RuleAboveWater = 1 << 2;
    /// <summary>Failed-rule bit 3: clear headroom above walkable floor is less than <see cref="RoadRockPolicy.DeckHeadroom"/>.</summary>
    public const int RuleHeadroom = 1 << 3;
    /// <summary>The widest seam between snapped pieces read as no gap: the half-width of each cross-section's sample strip along
    /// the span, and the gap across it merged into one floor.</summary>
    private const float SeamTolerance = 0.05f;
    /// <summary>The farthest apart two cross-sections are sampled along the span: a hole the player's capsule fits in along it
    /// (its radius, <see cref="RoadRockPolicy.PlayerWidth"/> / 2) always takes in a whole sample strip.</summary>
    internal const float MaxSampleSpacing = RoadRockPolicy.PlayerWidth / 2f - 2f * SeamTolerance;
    /// <summary>Minimum 3D clearance around any surviving player piece when re-laying ruin pieces after a reopen.</summary>
    internal const float RuinPlayerClearance = 1.5f;
    /// <summary>How far a live Procedural Roads piece may stand from a planned piece of the same prefab and still be that piece.
    /// The one tolerance for matching live mod pieces to planned ones.</summary>
    internal const float ModPieceMatchTolerance = 0.35f;
    /// <summary>A restored procedural bridge still stands while at least this share of its deck pieces does.</summary>
    internal const float RestoredStandsDeckShare = 0.5f;
    /// <summary>The restored deck's footprint (<see cref="InTightCrossingSpan"/>): this far past each bank along the span.</summary>
    internal const float TightSpanBankMargin = 0.5f;
    /// <summary>The restored deck's footprint (<see cref="InTightCrossingSpan"/>): this far past the deck's half-width across it.</summary>
    internal const float TightSpanSideMargin = 1.5f;
    /// <summary>How far past the deck's half-width an open job's clear areas reach (<see cref="JobClearRadius"/>).</summary>
    internal const float JobClearMargin = 1f;
    /// <summary>The radius of each clear area along an open job's span (BridgeStructures.AddJobClearAreas).</summary>
    internal const float JobClearRadius = BridgeLayout.DeckHalfWidth + JobClearMargin;
    /// <summary>Pieces whose bottom sits no more than <see cref="RoadCrossingDetector.DeckClip"/> above the deck surface are treated as part of the deck/kerb, not overhead obstruction.</summary>
    private static float DeckSurfaceTolerance => RoadCrossingDetector.DeckClip;

    /// <summary>
    /// A crossing's frame from its banks: along the span from <see cref="From"/> (<see cref="Dir"/>) and across it
    /// (<see cref="Side"/>). The one owner of bridge-job corridor geometry (docs/OWNERS.md): the corridor
    /// (<see cref="IsInCorridor"/>), its zones, the evaluation's slices, the restored deck's footprint and the job's clear areas
    /// and walk all read it.
    /// </summary>
    internal readonly struct CrossingFrame
    {
        /// <summary>Banks closer than this have no span.</summary>
        private const float MinSpan = 1e-3f;
        public readonly Vector2 From, Dir, Side;
        public readonly float Span;

        private CrossingFrame(Vector2 from, Vector2 dir, float span)
        {
            From = from; Dir = dir; Side = new Vector2(-dir.y, dir.x); Span = span;
        }

        public static CrossingFrame Of(Vector2 from, Vector2 to)
        {
            Vector2 delta = to - from;
            float span = delta.magnitude;
            return new CrossingFrame(from, span > MinSpan ? delta * (1f / span) : new Vector2(1f, 0f), span);
        }

        public bool Valid => Span > MinSpan;
        public float Along(Vector2 p) => Vector2.Dot(p - From, Dir);
        public float Across(Vector2 p) => Vector2.Dot(p - From, Side);
        public Vector2 At(float along, float across) => From + Dir * along + Side * across;

        /// <summary>Whether <paramref name="p"/> lies within <paramref name="bankMargin"/> past either bank along the span and
        /// <paramref name="halfWidth"/> either side of it.</summary>
        public bool Contains(Vector2 p, float bankMargin, float halfWidth)
        {
            if (!Valid) return false;
            float along = Along(p);
            return along >= -bankMargin && along <= Span + bankMargin && FloatBits.Abs(Across(p)) <= halfWidth;
        }
    }

    /// <summary>Zones touched by the crossing's oriented corridor <c>[FromBank - 2 m .. ToBank + 2 m] x +-4 m</c>.</summary>
    public static HashSet<Vector2s> CorridorZones(Vector2 fromBank, Vector2 toBank)
    {
        var zones = new HashSet<Vector2s>();
        CrossingFrame f = CrossingFrame.Of(fromBank, toBank);
        Vector2 c0 = f.At(-CorridorBankMargin, -CorridorHalfWidth);
        Vector2 c1 = f.At(-CorridorBankMargin, CorridorHalfWidth);
        Vector2 c2 = f.At(f.Span + CorridorBankMargin, -CorridorHalfWidth);
        Vector2 c3 = f.At(f.Span + CorridorBankMargin, CorridorHalfWidth);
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
    /// <c>[from - (CorridorBankMargin + extraPadding) .. to + (CorridorBankMargin + extraPadding)] x +-(CorridorHalfWidth + extraPadding)</c>
    /// (<see cref="CrossingFrame"/>). The one owner of bridge-job corridor membership (docs/OWNERS.md).
    /// </summary>
    public static bool IsInCorridor(Vector2 from, Vector2 to, Vector2 point, float extraPadding = 0f)
    {
        float pad = extraPadding > 0f ? extraPadding : 0f;
        return CrossingFrame.Of(from, to).Contains(point, CorridorBankMargin + pad, CorridorHalfWidth + pad);
    }

    /// <summary>Whether world point <paramref name="worldXZ"/> lies inside the crossing's oriented corridor.</summary>
    public static bool InCorridor(Vector2 fromBank, Vector2 toBank, Vector2 worldXZ) =>
        IsInCorridor(fromBank, toBank, worldXZ, extraPadding: 0f);

    /// <summary>
    /// Pure geometry evaluation of player pieces across <paramref name="job"/>'s span.
    /// Reads oriented cross-sections no more than <see cref="MaxSampleSpacing"/> apart along the span, using exact
    /// oriented-box (OBB) footprints (zero diagonal inflation) and each piece's walking surface (<see cref="PieceShape"/>: a
    /// stair's ramp, a floor's level top); checks <see cref="MinWalkableWidth"/> continuous walkable width at least
    /// <see cref="MinAboveWater"/> over the water, <see cref="RoadRockPolicy.DeckHeadroom"/> clear over it, step continuity
    /// via <see cref="StairLayout.Walkable"/> from one cross-section to the next, and that the deck meets each bank's road (its
    /// recorded end height, <see cref="BridgeJobRecord.FromBank"/> and <see cref="BridgeJobRecord.ToBank"/>) within a step, on
    /// the deck itself or on the player's own pieces in the corridor past the bank. Reports in <see cref="BucketLength"/> slices.
    /// </summary>
    public static BridgeEvaluationResult Evaluate(BridgeJobRecord job, IReadOnlyList<PlayerBridgePiece> pieces)
    {
        CrossingFrame frame = CrossingFrame.Of(job.FromBank2D, job.ToBank2D);
        if (!frame.Valid)
        {
            return new BridgeEvaluationResult(false, 0f, 0, 0f, 0, 0, false, "invalid crossing span",
                Array.Empty<string>(), Array.Empty<Vector3>(), Array.Empty<Vector3>(), RuleGap);
        }

        float span = frame.Span;
        float minDeckY = job.WaterLevel + MinAboveWater;

        Vector3 WorldPointAt(float along)
        {
            float clamped = Mathf.Clamp(along, 0f, span);
            float t = clamped / span;
            Vector2 xz = frame.At(clamped, 0f);
            float y = Mathf.Max(minDeckY, Mathf.Lerp(job.FromBank.y, job.ToBank.y, t));
            return new Vector3(xz.x, y, xz.y);
        }

        // Project every piece's true oriented footprint and its walking surface into the crossing's (along, across) frame once.
        var inCorridor = new List<ProjectedPiece>(pieces.Count);
        for (int i = 0; i < pieces.Count; i++)
        {
            PlayerBridgePiece p = pieces[i];
            Vector2[] hull = BuildOrientedHull(p, frame, out float minAlong, out float maxAlong, out float minAcross, out float maxAcross);
            if (hull.Length < 3) continue;
            if (maxAlong < -CorridorBankMargin || minAlong > span + CorridorBankMargin) continue;
            if (maxAcross < -CorridorHalfWidth || minAcross > CorridorHalfWidth) continue;
            float h0 = p.PlaneAt(frame.At(0f, 0f));
            float ga = p.PlaneAt(frame.At(1f, 0f)) - h0;
            float gc = p.PlaneAt(frame.At(0f, 1f)) - h0;
            inCorridor.Add(new ProjectedPiece(hull, minAlong, maxAlong, p.Min.y, p.Max.y, p.IsWalkable, h0, ga, gc, inCorridor.Count));
        }
        var scratch = new SampleScratch(inCorridor.Count);

        int bucketCount = Math.Max(1, Mathf.CeilToInt(span / BucketLength));
        var bucketCovered = new bool[bucketCount];
        var bucketEntry = new Sample[bucketCount];
        var bucketExit = new Sample[bucketCount];
        var sliceLines = new string[bucketCount];
        var failedPoints = new List<Vector3>();
        int coveredCount = 0;
        int failedRules = 0;
        float minAboveWater = float.PositiveInfinity;

        for (int b = 0; b < bucketCount; b++)
        {
            float bStart = b * BucketLength;
            float bEnd = Math.Min(span, (b + 1) * BucketLength);
            float sliceLen = bEnd - bStart;
            int samples = Math.Max(1, Mathf.CeilToInt(sliceLen / MaxSampleSpacing));

            bool allPassed = true, anyHeadroom = false, anySubmerged = false, anyNarrow = false, anyEmpty = false;
            float narrowest = float.PositiveInfinity, lowestDeck = float.PositiveInfinity, widthOk = float.PositiveInfinity;
            Sample prev = default, stepFrom = default, stepTo = default;
            bool internalStepFail = false;
            for (int k = 0; k < samples; k++)
            {
                float along = bStart + (k + 0.5f) * sliceLen / samples;
                var s = new Sample(along, EvaluateCrossSection(inCorridor, along, minDeckY, scratch));
                SampleOutcome o = s.Outcome;
                if (k == 0) bucketEntry[b] = s;
                bucketExit[b] = s;
                if (o.Passed)
                {
                    lowestDeck = Mathf.Min(lowestDeck, o.DeckY);
                    widthOk = Mathf.Min(widthOk, o.Width);
                    if (k > 0 && prev.Outcome.Passed && !internalStepFail && !StepWalkable(prev, s))
                    {
                        internalStepFail = true;
                        stepFrom = prev;
                        stepTo = s;
                    }
                }
                else
                {
                    allPassed = false;
                    anyHeadroom |= o.HeadroomBlocked;
                    anySubmerged |= o.HasBelowWaterWalkable && !o.HasAboveWaterWalkable;
                    if (o.HasAboveWaterWalkable && !o.HeadroomBlocked)
                    {
                        anyNarrow = true;
                        narrowest = Mathf.Min(narrowest, o.Width);
                    }
                    anyEmpty |= !o.HasAboveWaterWalkable && !o.HasBelowWaterWalkable;
                }
                prev = s;
            }

            if (allPassed && !internalStepFail)
            {
                bucketCovered[b] = true;
                coveredCount++;
                minAboveWater = Mathf.Min(minAboveWater, lowestDeck - job.WaterLevel);
                sliceLines[b] = string.Format(CultureInfo.InvariantCulture,
                    "slice {0,2} [{1,4:F1}..{2,4:F1}m]: OK width={3:F2}m deckY={4:F2}m (+{5:F2}m water)",
                    b, bStart, bEnd, widthOk, lowestDeck, lowestDeck - job.WaterLevel);
                continue;
            }

            failedPoints.Add(WorldPointAt(bStart + sliceLen * 0.5f));
            if (anyEmpty || internalStepFail) failedRules |= RuleGap;
            if (anyNarrow) failedRules |= RuleWidth;
            if (anySubmerged) failedRules |= RuleAboveWater;
            if (anyHeadroom) failedRules |= RuleHeadroom;

            string why;
            if (allPassed)
                why = string.Format(CultureInfo.InvariantCulture, "unwalkable step ({0:F2}m -> {1:F2}m)",
                    stepFrom.Outcome.DeckY, stepTo.Outcome.DeckY);
            else if (anyHeadroom)
                why = string.Format(CultureInfo.InvariantCulture, "headroom < {0:0.0#}m", RoadRockPolicy.DeckHeadroom);
            else if (anyNarrow)
                why = string.Format(CultureInfo.InvariantCulture, "width {0:F2}m < {1:0.0#}m",
                    float.IsPositiveInfinity(narrowest) ? 0f : narrowest, MinWalkableWidth);
            else if (anySubmerged)
                why = string.Format(CultureInfo.InvariantCulture, "deck below water + {0:0.0#}m", MinAboveWater);
            else
                why = "no walkable deck above water";

            sliceLines[b] = string.Format(CultureInfo.InvariantCulture,
                "slice {0,2} [{1,4:F1}..{2,4:F1}m]: MISS ({3})", b, bStart, bEnd, why);
        }

        // Build contiguous failed-section endpoint pairs [start0, end0, start1, end1, ...] for sign/map highlights.
        var missingEndpoints = new List<Vector3>();
        int runStart = -1;
        for (int b = 0; b <= bucketCount; b++)
        {
            bool failed = b < bucketCount && !bucketCovered[b];
            if (failed && runStart < 0)
            {
                runStart = b;
            }
            else if (!failed && runStart >= 0)
            {
                float segStart = runStart * BucketLength;
                float segEnd = Math.Min(span, b * BucketLength);
                missingEndpoints.Add(WorldPointAt(segStart));
                missingEndpoints.Add(WorldPointAt(segEnd));
                runStart = -1;
            }
        }

        // Check the step rule between adjacent covered slices.
        bool allCovered = coveredCount == bucketCount;
        bool stepsWalkable = true;
        int firstStepFail = -1;
        for (int b = 0; b + 1 < bucketCount; b++)
        {
            if (!bucketCovered[b] || !bucketCovered[b + 1]) continue;
            if (!StepWalkable(bucketExit[b], bucketEntry[b + 1]))
            {
                stepsWalkable = false;
                failedRules |= RuleGap;
                if (firstStepFail < 0) firstStepFail = b;
                float seam = (b + 1) * BucketLength;
                failedPoints.Add(WorldPointAt(seam));
                missingEndpoints.Add(WorldPointAt(Mathf.Max(0f, seam - BucketLength / 3f)));
                missingEndpoints.Add(WorldPointAt(Mathf.Min(span, seam + BucketLength / 3f)));
            }
        }

        // The deck meets each bank's road within a step, on itself or on the player's pieces past the bank.
        bool fromReached = !bucketCovered[0]
            || ReachesBank(inCorridor, bucketEntry[0], 0f, -1f, job.FromBank.y, minDeckY, scratch);
        bool toReached = !bucketCovered[bucketCount - 1]
            || ReachesBank(inCorridor, bucketExit[bucketCount - 1], span, 1f, job.ToBank.y, minDeckY, scratch);
        if (!fromReached)
        {
            failedRules |= RuleGap;
            failedPoints.Add(WorldPointAt(0f));
            missingEndpoints.Add(WorldPointAt(0f));
            missingEndpoints.Add(WorldPointAt(bucketEntry[0].Along));
        }
        if (!toReached)
        {
            failedRules |= RuleGap;
            failedPoints.Add(WorldPointAt(span));
            missingEndpoints.Add(WorldPointAt(bucketExit[bucketCount - 1].Along));
            missingEndpoints.Add(WorldPointAt(span));
        }

        float coverage = coveredCount / (float)bucketCount;
        bool continuous = allCovered && stepsWalkable && fromReached && toReached;
        bool meets = continuous;
        float reportedMinAboveWater = float.IsPositiveInfinity(minAboveWater) ? 0f : minAboveWater;
        if (meets)
        {
            failedRules = 0;
            failedPoints.Clear();
            missingEndpoints.Clear();
        }
        else if (failedRules == 0)
        {
            failedRules = RuleGap;
        }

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
        else if (!stepsWalkable)
        {
            summary = string.Format(CultureInfo.InvariantCulture,
                "FAIL: unwalkable step between slice {0} (y={1:F2}) and {2} (y={3:F2}), {4} player piece(s)",
                firstStepFail, bucketExit[firstStepFail].Outcome.DeckY, firstStepFail + 1,
                bucketEntry[firstStepFail + 1].Outcome.DeckY, inCorridor.Count);
        }
        else
        {
            bool fromSide = !fromReached;
            Sample end = fromSide ? bucketEntry[0] : bucketExit[bucketCount - 1];
            summary = string.Format(CultureInfo.InvariantCulture,
                "FAIL: deck does not reach the {0} bank (deck y={1:F2}, bank road y={2:F2}), {3} player piece(s)",
                fromSide ? "from" : "to", end.Outcome.DeckY, fromSide ? job.FromBank.y : job.ToBank.y, inCorridor.Count);
        }

        return new BridgeEvaluationResult(meets, coverage, inCorridor.Count, reportedMinAboveWater,
            coveredCount, bucketCount, continuous, summary, sliceLines,
            failedPoints.ToArray(), missingEndpoints.ToArray(), failedRules);
    }

    /// <summary>One cross-section along the span and what it read.</summary>
    private readonly struct Sample
    {
        public readonly float Along;
        public readonly SampleOutcome Outcome;
        public Sample(float along, SampleOutcome outcome) { Along = along; Outcome = outcome; }

        /// <summary>The cross-section's deck surface carried along its own slope to <paramref name="along"/>.</summary>
        public float DeckAt(float along) => Outcome.DeckY + Outcome.DeckSlope * (along - Along);
    }

    /// <summary>Whether a player walks from one cross-section's deck to the next: each surface carried to the point midway
    /// between them, within a step (<see cref="StairLayout.Walkable"/>). A level floor is its height; a stair's ramp rises on
    /// along its own slope, so walking up it is no step.</summary>
    private static bool StepWalkable(Sample a, Sample b)
    {
        float mid = (a.Along + b.Along) * 0.5f;
        return StairLayout.Walkable(a.DeckAt(mid), b.DeckAt(mid));
    }

    /// <summary>
    /// Whether the deck at its end cross-section <paramref name="end"/> meets the bank's road at <paramref name="bankY"/>
    /// (at <paramref name="bankAlong"/> along the span) within a step: the deck carried to the bank, or a walkable cross-section
    /// on past the bank (<paramref name="outward"/> -1 before the span, +1 after it, within <see cref="CorridorBankMargin"/>),
    /// each a step from the one before (the player's own stairs down to the road), that stands within a step of the road.
    /// </summary>
    private static bool ReachesBank(List<ProjectedPiece> inCorridor, Sample end, float bankAlong, float outward, float bankY,
        float minDeckY, SampleScratch scratch)
    {
        if (StairLayout.Walkable(end.DeckAt(bankAlong), bankY)) return true;
        Sample prev = end;
        for (float past = 0f; past <= CorridorBankMargin; past += MaxSampleSpacing)
        {
            float along = bankAlong + outward * past;
            var s = new Sample(along, EvaluateCrossSection(inCorridor, along, minDeckY, scratch));
            if (!s.Outcome.Passed || !StepWalkable(prev, s)) return false;
            if (StairLayout.Walkable(s.Outcome.DeckY, bankY)) return true;
            prev = s;
        }
        return false;
    }

    private readonly struct SampleOutcome
    {
        public readonly bool Passed;
        public readonly float Width;
        public readonly float DeckY;
        /// <summary>How far the chosen deck surface rises a metre along the span (a stair's ramp; 0 for a level floor).</summary>
        public readonly float DeckSlope;
        public readonly bool HeadroomBlocked;
        public readonly bool HasAboveWaterWalkable;
        public readonly bool HasBelowWaterWalkable;

        public SampleOutcome(bool passed, float width, float deckY, float deckSlope, bool headroomBlocked, bool hasAboveWaterWalkable, bool hasBelowWaterWalkable)
        {
            Passed = passed; Width = width; DeckY = deckY; DeckSlope = deckSlope;
            HeadroomBlocked = headroomBlocked;
            HasAboveWaterWalkable = hasAboveWaterWalkable;
            HasBelowWaterWalkable = hasBelowWaterWalkable;
        }
    }

    /// <summary>One piece's walking surface in a cross-section: its interval across, its height and its rise along the span.</summary>
    private readonly struct Candidate
    {
        public readonly float MinAcross, MaxAcross, Y, SlopeAlong;
        public readonly int Piece;
        public Candidate(float minAcross, float maxAcross, float y, float slopeAlong, int piece)
        {
            MinAcross = minAcross; MaxAcross = maxAcross; Y = y; SlopeAlong = slopeAlong; Piece = piece;
        }
    }

    /// <summary>One piece standing in a cross-section: its interval across and the height it fills, bottom to top (a walked
    /// piece up to its walking surface there).</summary>
    private readonly struct Present
    {
        public readonly float MinAcross, MaxAcross, Bottom, Top;
        public readonly int Piece;
        public Present(float minAcross, float maxAcross, float bottom, float top, int piece)
        {
            MinAcross = minAcross; MaxAcross = maxAcross; Bottom = bottom; Top = top; Piece = piece;
        }
    }

    /// <summary>The lists one evaluation reuses from one cross-section to the next.</summary>
    private sealed class SampleScratch
    {
        public readonly List<Candidate> Candidates = new();
        public readonly List<Present> Present = new();
        public readonly List<(float a, float b)> Walkable = new();
        public readonly List<(float a, float b)> Blocked = new();
        /// <summary>Per piece, the level it was last counted in (<see cref="Level"/>), so a level's own floors are never in its way.</summary>
        public readonly int[] LevelOf;
        public int Level;
        public SampleScratch(int pieces) { LevelOf = new int[pieces]; }
    }

    private static SampleOutcome EvaluateCrossSection(List<ProjectedPiece> inCorridor, float sampleAlong, float minDeckY, SampleScratch scratch)
    {
        float sLow = sampleAlong - SeamTolerance;
        float sHigh = sampleAlong + SeamTolerance;

        List<Candidate> candidates = scratch.Candidates;
        List<Present> present = scratch.Present;
        candidates.Clear();
        present.Clear();
        bool hasBelowWaterWalkable = false;

        for (int i = 0; i < inCorridor.Count; i++)
        {
            ProjectedPiece pp = inCorridor[i];
            if (pp.MaxAlong < sLow || pp.MinAlong > sHigh) continue;
            if (!ClipConvexPolygonToAlongStrip(pp.Hull, sLow, sHigh, out float minAc, out float maxAc)) continue;
            minAc = Mathf.Max(-CorridorHalfWidth, minAc);
            maxAc = Mathf.Min(CorridorHalfWidth, maxAc);
            if (maxAc <= minAc + 1e-4f) continue;

            float top = pp.MaxY;
            if (pp.IsWalkable)
            {
                top = pp.SurfaceAt(sampleAlong, (minAc + maxAc) * 0.5f, out float slopeAlong);
                if (top >= minDeckY)
                    candidates.Add(new Candidate(minAc, maxAc, top, slopeAlong, pp.Index));
                else
                    hasBelowWaterWalkable = true;
            }
            present.Add(new Present(minAc, maxAc, pp.MinY, top, pp.Index));
        }

        if (candidates.Count == 0)
            return new SampleOutcome(false, 0f, float.NaN, 0f, false, false, hasBelowWaterWalkable);

        float bestWidth = 0f;
        float bestDeckY = float.NaN;
        float bestSlope = 0f;
        bool headroomBlocked = false;

        for (int i = 0; i < candidates.Count; i++)
        {
            float levelY = candidates[i].Y;
            int level = ++scratch.Level;
            List<(float a, float b)> walkable = scratch.Walkable;
            walkable.Clear();
            for (int j = 0; j < candidates.Count; j++)
            {
                if (!StairLayout.Walkable(candidates[j].Y, levelY)) continue;
                walkable.Add((candidates[j].MinAcross, candidates[j].MaxAcross));
                scratch.LevelOf[candidates[j].Piece] = level;
            }

            List<(float a, float b)> merged = MergeIntervals(walkable);
            float rawWidth = WidestInterval(merged);

            // In the way: any other piece filling the clear height over the level (a wall, a post or a chest standing on it,
            // or a roof over it), never the level's own floors.
            List<(float a, float b)> blocked = scratch.Blocked;
            blocked.Clear();
            for (int j = 0; j < present.Count; j++)
            {
                Present obs = present[j];
                if (scratch.LevelOf[obs.Piece] == level) continue;
                if (obs.Top > levelY + DeckSurfaceTolerance && obs.Bottom < levelY + RoadRockPolicy.DeckHeadroom)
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
                bestSlope = candidates[i].SlopeAlong;
            }
        }

        bool passed = bestWidth >= MinWalkableWidth && !float.IsNaN(bestDeckY);
        return new SampleOutcome(passed, bestWidth, bestDeckY, bestSlope, headroomBlocked && !passed, true, hasBelowWaterWalkable);
    }

    /// <summary>
    /// Live server evaluation of player pieces across <paramref name="job"/>'s span, over its cached corridor zones
    /// (<see cref="BridgeJobRegistry.GetCorridorZones"/>).
    /// Returns false ("crossing zone not loaded") unless every zone the corridor touches is loaded.
    /// </summary>
    public static bool TryEvaluateLive(
        BridgeJobRecord job,
        out BridgeEvaluationResult result,
        Func<Vector2s, bool>? isZoneLoaded = null)
    {
        result = default;
        Vector2s[] zones = BridgeJobRegistry.GetCorridorZones(job);
        Func<Vector2s, bool> loadedCheck = isZoneLoaded ?? IsZoneLoadedLive;
        for (int i = 0; i < zones.Length; i++)
        {
            if (!loadedCheck(zones[i]))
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
        var zdos = new List<ZDO>();
        var scratch = new HashSet<ZoneSystem.SectorIndex>();
        foreach (Vector2s zone in BridgeJobRegistry.GetCorridorZones(job))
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
    /// pieces of <see cref="BridgeStructures.RestoredPieces"/>.
    /// </summary>
    internal static bool TryRestoreBridgeLive(
        string? jobId,
        string? ownerModGuid,
        bool forceClear,
        out string reason,
        bool requireServer = true,
        bool admin = false)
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
        // Ownership before any piece is laid: the rule TryMarkRestored applies (BridgeJobRegistry.MayChange).
        if (!BridgeJobRegistry.MayChange(jobId, ownerModGuid, admin, out reason))
            return false;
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
            var condemned = new HashSet<ZDOID>();
            if (forceClear && CrossingOwnedPieces(job) is { } owned)
                StructurePlacement.ClearJobOwnedPieces(job.FromBank2D, job.ToBank2D, condemned, owned);

            List<StructurePiece> complete = BridgeStructures.RestoredPieces(crossing, world, world.GetSeed(), RoadRules.OfNetwork);
            if (complete.Count > 0)
            {
                List<StructurePiece> missing = FilterMissingPieces(complete, job, condemned);
                if (missing.Count > 0)
                    StructurePlacement.SpawnRestoredPieces(missing, pos => !IsZoneLoadedLive(ZoneSystem.GetZone(pos)));
            }
        }

        return BridgeJobRegistry.TryMarkRestored(jobId, ownerModGuid, out reason, requireServer: requireServer, admin: admin);
    }

    /// <summary>What one job's crossing is and what it lays, found once for the job's banks and kept until the jobs are set
    /// again (<see cref="ForgetCaches"/>): its crossing in the network, its restored deck's pieces and every piece it owns.</summary>
    private sealed class JobSite
    {
        public readonly Vector2 From, To;
        public readonly RoadCrossing Crossing;
        public List<StructurePiece>? ExpectedDeck;
        public List<StructurePiece>? Owned;
        public JobSite(Vector2 from, Vector2 to, RoadCrossing crossing) { From = from; To = to; Crossing = crossing; }
    }

    private static readonly Dictionary<string, JobSite> s_sites = new(StringComparer.Ordinal);
    private static readonly Dictionary<int, PieceShape?> s_shapes = new();

#if ROADS_TESTS
    /// <summary>How many times a job's site was looked up in the network or its pieces solved.</summary>
    internal static int SiteSolvesForTests { get; private set; }
    /// <summary>A prefab's shape where it is not measured (in game, read off its colliders): the tests' stand-in.</summary>
    internal static Func<int, PieceShape?>? PrefabShapeForTests;
#endif

    /// <summary>Forgets every job's site and every prefab's shape read (the jobs or the network were set again).</summary>
    internal static void ForgetCaches()
    {
        lock (s_sites)
        {
            s_sites.Clear();
            s_shapes.Clear();
#if ROADS_TESTS
            SiteSolvesForTests = 0;
#endif
        }
    }

    private static JobSite? SiteOf(BridgeJobRecord job)
    {
        lock (s_sites)
        {
            if (s_sites.TryGetValue(job.JobId, out JobSite? known) && known.From == job.FromBank2D && known.To == job.ToBank2D)
                return known;
        }
        RoadCrossing? crossing = null;
        // The registry's one rule matches a crossing to its job (BridgeJobRegistry.FindForCrossing).
        foreach (RoadCrossing c in RoadNetworkGenerator.GetRoadCrossings())
        {
            if (BridgeJobRegistry.FindForCrossing(c) is BridgeJobRecord found && found.JobId == job.JobId)
            {
                crossing = c;
                break;
            }
        }
#if ROADS_TESTS
        SiteSolvesForTests++;
#endif
        if (crossing == null) return null;
        var site = new JobSite(job.FromBank2D, job.ToBank2D, crossing);
        lock (s_sites) s_sites[job.JobId] = site;
        return site;
    }

    private static RoadCrossing? FindCrossingForJob(BridgeJobRecord job) => SiteOf(job)?.Crossing;

    /// <summary>Every piece <paramref name="job"/>'s crossing may have standing as Procedural Roads' own
    /// (<see cref="BridgeStructures.JobOwnedPieces"/>), solved once per job; null without its crossing or a world.</summary>
    internal static List<StructurePiece>? CrossingOwnedPieces(BridgeJobRecord job)
    {
        if (SiteOf(job) is not JobSite site || WorldGenerator.instance is not WorldGenerator world) return null;
        if (site.Owned != null) return site.Owned;
#if ROADS_TESTS
        SiteSolvesForTests++;
#endif
        return site.Owned = BridgeStructures.JobOwnedPieces(site.Crossing, world, world.GetSeed(), RoadRules.OfNetwork);
    }

    /// <summary>The deck pieces of <paramref name="job"/>'s restored bridge (every piece of it where it has no deck), solved
    /// once per job; null without its crossing or a world.</summary>
    private static List<StructurePiece>? ExpectedRestoredDeck(BridgeJobRecord job)
    {
        if (SiteOf(job) is not JobSite site || WorldGenerator.instance is not WorldGenerator world) return null;
        if (site.ExpectedDeck != null) return site.ExpectedDeck;
#if ROADS_TESTS
        SiteSolvesForTests++;
#endif
        List<StructurePiece> complete = BridgeStructures.RestoredPieces(site.Crossing, world, world.GetSeed(), RoadRules.OfNetwork);
        var deck = complete.FindAll(p => p.Kind is StructurePieceKind.Deck or StructurePieceKind.ViaductDeck);
        return site.ExpectedDeck = deck.Count > 0 ? deck : complete;
    }

    /// <summary>Returns the pieces of <paramref name="complete"/> that do not already stand as Procedural Roads pieces
    /// (<see cref="MatchesAnyExpectedPiece"/>).</summary>
    internal static List<StructurePiece> FilterMissingPieces(
        IReadOnlyList<StructurePiece> complete,
        BridgeJobRecord job,
        ICollection<ZDOID>? condemned = null)
    {
        var standing = new List<ZDO>();
        if (ZDOMan.instance != null)
        {
            var zdos = new List<ZDO>();
            var scratch = new HashSet<ZoneSystem.SectorIndex>();
            foreach (Vector2s zone in BridgeJobRegistry.GetCorridorZones(job))
            {
                zdos.Clear();
                scratch.Clear();
                ZDOMan.instance.FindObjects(zone, zdos, scratch);
                for (int i = 0; i < zdos.Count; i++)
                {
                    ZDO zdo = zdos[i];
                    if (zdo.GetInt(StructurePlans.MarkerHash) != 1) continue;
                    if (condemned != null && condemned.Contains(zdo.m_uid)) continue;
                    standing.Add(zdo);
                }
            }
        }

        var missing = new List<StructurePiece>();
        var one = new StructurePiece[1];
        for (int i = 0; i < complete.Count; i++)
        {
            one[0] = complete[i];
            if (!standing.Exists(zdo => MatchesAnyExpectedPiece(zdo, one))) missing.Add(complete[i]);
        }
        return missing;
    }

    /// <summary>Whether a live mod ZDO belongs to any laid staircase run near its position.</summary>
    internal static bool IsStaircaseZdo(ZDO zdo)
    {
        Vector3 pos = zdo.GetPosition();
        List<StructurePiece> nearStairs = StairStructures.PiecesNear(pos, ModPieceMatchTolerance * 2f);
        return nearStairs.Count > 0 && MatchesAnyExpectedPiece(zdo, nearStairs);
    }

    /// <summary>Whether a live mod ZDO is one of <paramref name="expected"/>: the same prefab within
    /// <see cref="ModPieceMatchTolerance"/>.</summary>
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

    /// <summary>Whether world point <paramref name="worldXZ"/> sits inside the crossing span's deck footprint (tighter than the
    /// player-build corridor): <see cref="TightSpanBankMargin"/> past the banks, the deck's half-width and
    /// <see cref="TightSpanSideMargin"/> across (<see cref="CrossingFrame"/>).</summary>
    internal static bool InTightCrossingSpan(Vector2 fromBank, Vector2 toBank, Vector2 worldXZ) =>
        CrossingFrame.Of(fromBank, toBank).Contains(worldXZ, TightSpanBankMargin, BridgeLayout.DeckHalfWidth + TightSpanSideMargin);

    /// <summary>
    /// Returns true if the restored procedural bridge for <paramref name="job"/> still has its own bridge deck pieces
    /// standing (<see cref="StructurePlans.MarkerHash"/> == 1, not a player piece, at least <see cref="RestoredStandsDeckShare"/>
    /// of its deck matched, never counting neighboring staircases or a lone surviving bank abutment after the deck is gone).
    /// The expected deck is solved once per job (<see cref="ExpectedRestoredDeck"/>).
    /// </summary>
    internal static bool HasLiveModBridgePiecesInSpan(BridgeJobRecord job, ICollection<ZDOID>? condemned = null)
    {
        if (ZDOMan.instance == null) return false;
        Vector2s[] zones = BridgeJobRegistry.GetCorridorZones(job);
        List<StructurePiece>? expectedDeck = ExpectedRestoredDeck(job);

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

                if (expectedDeck != null)
                {
                    if (MatchesAnyExpectedPiece(zdo, expectedDeck))
                        matchedDeck++;
                }
                else
                {
                    if (IsStaircaseZdo(zdo)) continue;
                    Vector3 pos = zdo.GetPosition();
                    if (InTightCrossingSpan(job.FromBank2D, job.ToBank2D, new Vector2(pos.x, pos.z)))
                        return true;
                }
            }
        }
        if (expectedDeck != null)
        {
            int requiredDeck = Math.Max(1, Mathf.CeilToInt(expectedDeck.Count * RestoredStandsDeckShare));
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
        var counts = new Dictionary<long, int>();
        var zdos = new List<ZDO>();
        var scratch = new HashSet<ZoneSystem.SectorIndex>();
        foreach (Vector2s zone in BridgeJobRegistry.GetCorridorZones(job))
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
    /// Re-lays missing ruin pieces for a reopened bridge job (respecting
    /// <see cref="BridgeJobRecord.LeaveAbutments"/>, and <see cref="PlayerChanges.IsPlayers"/> — never destroys
    /// surviving player pieces). Clears stale spawned markers on corridor zones that have no live mod pieces
    /// (and on <paramref name="skipZone"/>, which is about to be laid by <see cref="StructurePlacement.OnZoneSpawned"/>).
    /// </summary>
    internal static int RelayRuinPiecesLive(BridgeJobRecord job, RoadRules rules, Vector2s? skipZone = null)
    {
        Vector2s[] corridorZones = BridgeJobRegistry.GetCorridorZones(job);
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

    /// <summary>A piece a player placed: made by a player, carrying none of Procedural Roads' markers.</summary>
    internal static bool IsPlayerPieceZdo(ZDO zdo) =>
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

    /// <summary>The player pieces standing in <paramref name="job"/>'s corridor over <paramref name="zones"/>, each with its
    /// prefab's shape (<see cref="TryShapeOf"/>); a piece of a shape not known is left out: it is no deck.</summary>
    internal static List<PlayerBridgePiece> ScanLivePlayerPieces(BridgeJobRecord job, Vector2s[] zones)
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
                int prefab = zdo.GetPrefab();
                if (!TryShapeOf(prefab, out PieceShape shape)) continue;
                pieces.Add(new PlayerBridgePiece(pos, zdo.GetRotation(), shape));
            }
        }
        return pieces;
    }

    /// <summary>
    /// The shape of the prefab <paramref name="prefabHash"/> names, read once per prefab: a stair of the stair kits
    /// (<see cref="StairSupport.StairWalk"/>'s ramp), a measured piece (<see cref="BuriedPieces.DataOf"/>), else in game the
    /// prefab's own colliders. False for a prefab whose shape is not known: never counted as deck.
    /// </summary>
    internal static bool TryShapeOf(int prefabHash, out PieceShape shape)
    {
        PieceShape? known;
        bool cached;
        lock (s_sites) cached = s_shapes.TryGetValue(prefabHash, out known);
        if (!cached)
        {
            string name = ZNetScene.instance != null && ZNetScene.instance.GetPrefab(prefabHash) is GameObject prefab ? prefab.name : "";
            known = name.Length > 0 ? MeasuredShape(name) : null;
#if ROADS_TESTS
            known ??= PrefabShapeForTests?.Invoke(prefabHash);
#else
            known ??= ColliderShape(prefabHash);
#endif
            lock (s_sites) s_shapes[prefabHash] = known;
        }
        shape = known ?? default;
        return known.HasValue;
    }

    /// <summary>The shape of a piece the mod knows: a stair of the stair kits walked as its ramp (<see cref="StairSupport.StairWalk"/>,
    /// within its measured box), a measured piece's pitched box (<see cref="BuriedPieces.PitchedBox"/>) walked as its slope where a
    /// player stands on it, a measured level box walked on its top; a measured convex mesh only in the way. Null for any other.</summary>
    internal static PieceShape? MeasuredShape(string prefab)
    {
        bool measured = BuriedPieces.DataOf(prefab, out BuriedPieces.Measured data);
        if (IsKitStair(prefab))
        {
            var walk = StairSupport.StairWalk(new StructurePiece { Position = Vector3.zero, YawDegrees = 0f });
            float At(float x, float z) => walk.Walking(Vector2.Dot(new Vector2(x, z) - walk.Back, walk.Dir));
            float y0 = At(0f, 0f);
            Vector3 min = measured ? data.Min : new Vector3(-StairLayout.PieceRun / 2f, 0f, -StairLayout.PieceRun / 2f);
            Vector3 max = measured ? data.Max : new Vector3(StairLayout.PieceRun / 2f, StairLayout.PieceRise, StairLayout.PieceRun / 2f);
            return new PieceShape(min, max, true, y0, new Vector2(At(1f, 0f) - y0, At(0f, 1f) - y0));
        }
        if (!measured) return null;
        if (data.Pitched != null)
        {
            PieceShape? best = null;
            float bestArea = 0f;
            foreach (BuriedPieces.PitchedBox box in data.Pitched)
            {
                float rad = box.PitchDegrees * Mathf.Deg2Rad;
                Vector3 up = new(-Mathf.Sin(rad), Mathf.Cos(rad), 0f);
                if (up.y < 0f) up = up * -1f;
                float area = 2f * box.Half.x * up.y * 2f * box.Half.z;
                if (!StandsOn(up) || area <= bestArea) continue;
                Vector3 face = box.Centre + up * box.Half.y;
                bestArea = area;
                best = new PieceShape(data.Min, data.Max, true, face.y + up.x * face.x / up.y, new Vector2(-up.x / up.y, 0f));
            }
            return best ?? PieceShape.Solid(data.Min, data.Max);
        }
        return data.MeshCollider ? PieceShape.Solid(data.Min, data.Max) : PieceShape.Flat(data.Min, data.Max);
    }

    /// <summary>Whether a face whose upward normal is <paramref name="normal"/> is one a player stands on without sliding
    /// (<see cref="RoadRockPolicy.PlayerSlideAngle"/>).</summary>
    private static bool StandsOn(Vector3 normal) => normal.y >= Mathf.Cos(RoadRockPolicy.PlayerSlideAngle * Mathf.Deg2Rad);

    private static bool IsKitStair(string prefab)
    {
        foreach (StairKit kit in StairKit.All)
            if (kit.Stair == prefab) return true;
        foreach (StairKit kit in StairKit.Wooden)
            if (kit.Stair == prefab) return true;
        return false;
    }

#if !ROADS_TESTS
    /// <summary>
    /// A vanilla prefab's shape read off its own solid colliders (<see cref="ZNetScene"/>): its box round them
    /// (<see cref="PlacedLocationReader.LocalBox"/>), and its walking surface the plane of the largest face, seen from above,
    /// a player stands on (<see cref="StandsOn"/>): a box collider's top face, or an upward triangle of a readable mesh
    /// collider. Null for a prefab with no solid collider.
    /// </summary>
    private static PieceShape? ColliderShape(int prefabHash)
    {
        if (ZNetScene.instance == null || ZNetScene.instance.GetPrefab(prefabHash) is not GameObject prefab) return null;
        Bounds box = PlacedLocationReader.LocalBox(prefab);
        if (box.size == Vector3.zero) return null;
        Matrix4x4 toRoot = prefab.transform.worldToLocalMatrix;
        float bestArea = 0f;
        Vector3 bestPoint = default, bestNormal = Vector3.up;
        void Consider(Vector3 point, Vector3 normal, float area)
        {
            if (!StandsOn(normal) || area <= bestArea) return;
            bestArea = area;
            bestPoint = point;
            bestNormal = normal;
        }
        foreach (Collider collider in prefab.GetComponentsInChildren<Collider>(true))
        {
            if (collider.isTrigger) continue;
            Matrix4x4 m = toRoot * collider.transform.localToWorldMatrix;
            if (collider is BoxCollider b)
            {
                Vector3 centre = m.MultiplyPoint3x4(b.center);
                Vector3[] axes = { m.MultiplyVector(new Vector3(b.size.x / 2f, 0f, 0f)), m.MultiplyVector(new Vector3(0f, b.size.y / 2f, 0f)),
                    m.MultiplyVector(new Vector3(0f, 0f, b.size.z / 2f)) };
                int k = 0;
                for (int i = 1; i < 3; i++)
                    if (FloatBits.Abs(axes[i].normalized.y) > FloatBits.Abs(axes[k].normalized.y)) k = i;
                Vector3 normal = axes[k].normalized * (axes[k].y >= 0f ? 1f : -1f);
                Vector3 e1 = axes[(k + 1) % 3], e2 = axes[(k + 2) % 3];
                Consider(centre + normal * axes[k].magnitude, normal, 4f * Vector3.Cross(e1, e2).magnitude * normal.y);
            }
            else if (collider is MeshCollider mc && mc.sharedMesh != null && mc.sharedMesh.isReadable)
            {
                Vector3[] vertices = mc.sharedMesh.vertices;
                int[] triangles = mc.sharedMesh.triangles;
                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    Vector3 a = m.MultiplyPoint3x4(vertices[triangles[t]]);
                    Vector3 c = Vector3.Cross(m.MultiplyPoint3x4(vertices[triangles[t + 1]]) - a, m.MultiplyPoint3x4(vertices[triangles[t + 2]]) - a);
                    float twice = c.magnitude;
                    if (twice <= 0f) continue;
                    Vector3 normal = c / twice;
                    Consider(a, normal, 0.5f * twice * normal.y);
                }
            }
        }
        if (bestArea <= 0f) return PieceShape.Solid(box.min, box.max);
        // The face's plane: y = point.y - (n.x (x - point.x) + n.z (z - point.z)) / n.y.
        Vector2 slope = new(-bestNormal.x / bestNormal.y, -bestNormal.z / bestNormal.y);
        float y0 = bestPoint.y - slope.x * bestPoint.x - slope.y * bestPoint.z;
        return new PieceShape(box.min, box.max, true, y0, slope);
    }
#endif

    internal static void TransformBox(Vector3 pos, Quaternion rot, Vector3 localMin, Vector3 localMax, out Vector3 min, out Vector3 max)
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

    /// <summary>
    /// Projects a piece's true 3D oriented corners (or AABB XZ corners for axis-aligned test pieces) into the
    /// crossing's <c>(along, across)</c> frame and returns their counter-clockwise 2D convex hull.
    /// </summary>
    private static Vector2[] BuildOrientedHull(
        PlayerBridgePiece p, CrossingFrame frame,
        out float minAlong, out float maxAlong, out float minAcross, out float maxAcross)
    {
        minAlong = float.PositiveInfinity;
        maxAlong = float.NegativeInfinity;
        minAcross = float.PositiveInfinity;
        maxAcross = float.NegativeInfinity;

        Vector2[] pts;
        if (p.HasOrientedBox)
        {
            pts = new Vector2[8];
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 c = p.Position + p.Rotation * new Vector3(
                    (corner & 1) == 0 ? p.LocalMin.x : p.LocalMax.x,
                    (corner & 2) == 0 ? p.LocalMin.y : p.LocalMax.y,
                    (corner & 4) == 0 ? p.LocalMin.z : p.LocalMax.z);
                Vector2 xz = new(c.x, c.z);
                float along = frame.Along(xz);
                float across = frame.Across(xz);
                pts[corner] = new Vector2(along, across);
                if (along < minAlong) minAlong = along;
                if (along > maxAlong) maxAlong = along;
                if (across < minAcross) minAcross = across;
                if (across > maxAcross) maxAcross = across;
            }
        }
        else
        {
            pts = new Vector2[4];
            for (int i = 0; i < 4; i++)
            {
                Vector2 c = new((i & 1) == 0 ? p.Min.x : p.Max.x, (i & 2) == 0 ? p.Min.z : p.Max.z);
                float along = frame.Along(c);
                float across = frame.Across(c);
                pts[i] = new Vector2(along, across);
                if (along < minAlong) minAlong = along;
                if (along > maxAlong) maxAlong = along;
                if (across < minAcross) minAcross = across;
                if (across > maxAcross) maxAcross = across;
            }
        }

        return ConvexHull2D(pts);
    }

    private static Vector2[] ConvexHull2D(Vector2[] input)
    {
        Array.Sort(input, (a, b) =>
        {
            int c = a.x.CompareTo(b.x);
            return c != 0 ? c : a.y.CompareTo(b.y);
        });

        // Deduplicate coincident projected corners (e.g. top & bottom of an upright box).
        var unique = new List<Vector2>(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            if (unique.Count == 0 || (input[i] - unique[unique.Count - 1]).sqrMagnitude > 1e-8f)
                unique.Add(input[i]);
        }
        if (unique.Count <= 2) return unique.ToArray();

        var hull = new List<Vector2>(unique.Count * 2);
        for (int i = 0; i < unique.Count; i++)
        {
            while (hull.Count >= 2 && Cross2D(hull[hull.Count - 2], hull[hull.Count - 1], unique[i]) <= 1e-6f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(unique[i]);
        }
        int lowerCount = hull.Count + 1;
        for (int i = unique.Count - 2; i >= 0; i--)
        {
            while (hull.Count >= lowerCount && Cross2D(hull[hull.Count - 2], hull[hull.Count - 1], unique[i]) <= 1e-6f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(unique[i]);
        }
        hull.RemoveAt(hull.Count - 1);
        return hull.ToArray();
    }

    private static float Cross2D(Vector2 o, Vector2 a, Vector2 b) =>
        (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

    /// <summary>
    /// Computes the exact <c>[minAcross, maxAcross]</c> span of convex polygon <paramref name="hull"/> (in
    /// <c>(along, across)</c> coordinates) intersected with the vertical strip <c>along in [sLow, sHigh]</c>.
    /// </summary>
    private static bool ClipConvexPolygonToAlongStrip(Vector2[] hull, float sLow, float sHigh, out float minAcross, out float maxAcross)
    {
        minAcross = float.PositiveInfinity;
        maxAcross = float.NegativeInfinity;
        int n = hull.Length;
        for (int i = 0; i < n; i++)
        {
            Vector2 a = hull[i];
            Vector2 b = hull[(i + 1) % n];

            if (a.x >= sLow && a.x <= sHigh)
            {
                if (a.y < minAcross) minAcross = a.y;
                if (a.y > maxAcross) maxAcross = a.y;
            }

            float dx = b.x - a.x;
            if (FloatBits.Abs(dx) <= 1e-6f) continue;

            if ((a.x < sLow && b.x > sLow) || (b.x < sLow && a.x > sLow))
            {
                float y = a.y + ((sLow - a.x) / dx) * (b.y - a.y);
                if (y < minAcross) minAcross = y;
                if (y > maxAcross) maxAcross = y;
            }
            if ((a.x < sHigh && b.x > sHigh) || (b.x < sHigh && a.x > sHigh))
            {
                float y = a.y + ((sHigh - a.x) / dx) * (b.y - a.y);
                if (y < minAcross) minAcross = y;
                if (y > maxAcross) maxAcross = y;
            }
        }
        return minAcross < maxAcross;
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
            if (next.a <= curB + SeamTolerance)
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

    /// <summary>One piece in the crossing's frame: its footprint's hull, its height range and its walking surface as a plane
    /// over (along, across) (<see cref="H0"/> + <see cref="GAlong"/> along + <see cref="GAcross"/> across), held to its box.</summary>
    private readonly struct ProjectedPiece
    {
        public readonly Vector2[] Hull;
        public readonly float MinAlong, MaxAlong, MinY, MaxY;
        public readonly bool IsWalkable;
        public readonly float H0, GAlong, GAcross;
        public readonly int Index;

        public ProjectedPiece(Vector2[] hull, float minAlong, float maxAlong, float minY, float maxY, bool isWalkable,
            float h0, float gAlong, float gAcross, int index)
        {
            Hull = hull; MinAlong = minAlong; MaxAlong = maxAlong;
            MinY = minY; MaxY = maxY; IsWalkable = isWalkable;
            H0 = h0; GAlong = gAlong; GAcross = gAcross; Index = index;
        }

        /// <summary>The walking surface at (<paramref name="along"/>, <paramref name="across"/>), within the piece's box, and how
        /// far it rises a metre along the span there (none where the box holds it).</summary>
        public float SurfaceAt(float along, float across, out float slopeAlong)
        {
            float plane = H0 + GAlong * along + GAcross * across;
            float y = Mathf.Clamp(plane, MinY, MaxY);
            slopeAlong = y == plane ? GAlong : 0f;
            return y;
        }
    }
}
