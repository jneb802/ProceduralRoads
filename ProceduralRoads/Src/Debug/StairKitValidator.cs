using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Creator validation and kit-listing engine shared by offline unit tests and the in-game
/// <c>pr_stair_kits</c> / <c>pr_stair_validate</c> / <c>pr_stair_preview</c> commands (docs/OWNERS.md).
/// Solves any registered custom staircase kit (<see cref="StairKitApi"/>) on synthetic terrain scenarios
/// (single or multi-scenario suite) and runs <see cref="BuriedPieces.Omit"/>,
/// <see cref="StairSupport.Holding(IReadOnlyList{StructurePiece}, Func{int, int, float})"/> (<see cref="SupportGraph"/>),
/// tread continuity, landing alignment, railing coverage, and overhead headroom clearance checks before deploying to a live world.
/// </summary>
public static class StairKitValidator
{
    /// <summary>Walking-surface vertical alignment mismatch (metres) above which a landing lip warning is emitted.</summary>
    public const float SurfaceLipWarn = 0.25f;

    /// <summary>Minimum support share below which a marginal-headroom warning is emitted.</summary>
    public const float LowSupportMarginWarn = 1.10f;

    /// <summary>Default diagonal heading (degrees) exercised when testing off-axis heightmap sampling.</summary>
    public const float DefaultDiagonalHeading = 22.5f;

    /// <summary>Configurable synthetic staircase scenario for <see cref="Validate(string, ValidationScenario)"/>.</summary>
    public sealed class ValidationScenario
    {
        public string Name { get; set; } = "custom";
        public int Steps { get; set; } = 8;
        public float Rise { get; set; } = 8f;
        public float DeckWidth { get; set; } = StairWidth.TwoStairsMetres;
        public bool HasLanding { get; set; } = false;
        public int LandingStartStep { get; set; } = -1;
        public float LandingLength { get; set; } = 0f;
        public bool HasTopLanding { get; set; } = true;
        public float TopLandingLength { get; set; } = StairLayout.PieceRun;
        public bool Weathered { get; set; } = false;
        public bool NearConnectsToBridge { get; set; } = false;
        public bool FarConnectsToBridge { get; set; } = false;
        public float HeadingYawDegrees { get; set; } = 0f;
        /// <summary>Extra drop (metres) of ground beneath the nominal staircase slope at mid-flight.</summary>
        public float MidGroundDrop { get; set; } = 0.5f;
        /// <summary>Lateral terrain slope across <c>v</c> (metres of elevation rise per metre of <c>+v</c>).</summary>
        public float CrossSlopePerMeter { get; set; } = 0f;
        public Func<float, float, float>? GroundAtUV { get; set; }
        public Func<string, bool>? PrefabExists { get; set; }
        public int Seed { get; set; } = 42;
    }

    /// <summary>Summary metadata of one registered custom parametric staircase kit.</summary>
    public sealed class KitSummary
    {
        public string Id { get; }
        public string Biomes { get; }
        public float MinRise { get; }
        public float MaxRise { get; }
        public float MaxPierHeight { get; }
        public float Weight { get; }
        public string Source { get; }
        public bool HasPricer { get; }

        public KitSummary(
            string id, string biomes, float minRise, float maxRise,
            float maxPierHeight, float weight, string source, bool hasPricer = false)
        {
            Id = id; Biomes = biomes; MinRise = minRise; MaxRise = maxRise;
            MaxPierHeight = maxPierHeight; Weight = weight; Source = source; HasPricer = hasPricer;
        }
    }

    /// <summary>Result of validating a staircase kit on a synthetic scenario.</summary>
    public sealed class ValidationReport
    {
        public string KitId { get; }
        public string ScenarioName { get; }
        public bool Passed { get; }
        public string? Error { get; }
        public int PieceCount { get; }
        public int StepPieceCount { get; }
        public int LandingPieceCount { get; }
        public int SupportPieceCount { get; }
        public int RailingPieceCount { get; }
        public int BuriedOmittedCount { get; }
        public int MeasuredPieceCount { get; }
        public int UnmeasuredCount { get; }
        public int UnmeasuredStructuralCount { get; }
        public IReadOnlyList<string> UnmeasuredPrefabs { get; }
        public int FailingCount { get; }
        public int UnjudgedCount { get; }
        public int TreadGapCount { get; }
        public int OverheadIntrusionCount { get; }
        public int CorridorIntrusionCount { get; }
        public int SurfaceLipWarningCount { get; }
        public float MinSupportShare { get; }
        public string WeakestPrefab { get; }
        public IReadOnlyList<string> FailingPieces { get; }
        public IReadOnlyList<string> Warnings { get; }
        public IReadOnlyList<string> SummaryLines { get; }

        public ValidationReport(
            string kitId, string scenarioName, bool passed, string? error,
            int pieceCount, int stepPieceCount, int landingPieceCount, int supportPieceCount, int railingPieceCount,
            int buriedOmittedCount, int measuredPieceCount,
            int unmeasuredCount, int unmeasuredStructuralCount, IReadOnlyList<string> unmeasuredPrefabs,
            int failingCount, int unjudgedCount,
            int treadGapCount, int overheadIntrusionCount, int corridorIntrusionCount, int surfaceLipWarningCount,
            float minSupportShare, string weakestPrefab,
            IReadOnlyList<string> failingPieces, IReadOnlyList<string> warnings, IReadOnlyList<string> summaryLines)
        {
            KitId = kitId;
            ScenarioName = scenarioName;
            Passed = passed;
            Error = error;
            PieceCount = pieceCount;
            StepPieceCount = stepPieceCount;
            LandingPieceCount = landingPieceCount;
            SupportPieceCount = supportPieceCount;
            RailingPieceCount = railingPieceCount;
            BuriedOmittedCount = buriedOmittedCount;
            MeasuredPieceCount = measuredPieceCount;
            UnmeasuredCount = unmeasuredCount;
            UnmeasuredStructuralCount = unmeasuredStructuralCount;
            UnmeasuredPrefabs = unmeasuredPrefabs;
            FailingCount = failingCount;
            UnjudgedCount = unjudgedCount;
            TreadGapCount = treadGapCount;
            OverheadIntrusionCount = overheadIntrusionCount;
            CorridorIntrusionCount = corridorIntrusionCount;
            SurfaceLipWarningCount = surfaceLipWarningCount;
            MinSupportShare = minSupportShare;
            WeakestPrefab = weakestPrefab;
            FailingPieces = failingPieces;
            Warnings = warnings;
            SummaryLines = summaryLines;
        }
    }

    /// <summary>Aggregated multi-scenario validation suite result for <see cref="ValidateSuite"/>.</summary>
    public sealed class SuiteReport
    {
        public string KitId { get; }
        public bool AllPassed { get; }
        public int PassedCount { get; }
        public int WarnedCount { get; }
        public int FailedCount { get; }
        public IReadOnlyList<ValidationReport> Scenarios { get; }
        public IReadOnlyList<string> TableLines { get; }

        public SuiteReport(
            string kitId, bool allPassed, int passedCount, int warnedCount, int failedCount,
            IReadOnlyList<ValidationReport> scenarios, IReadOnlyList<string> tableLines)
        {
            KitId = kitId;
            AllPassed = allPassed;
            PassedCount = passedCount;
            WarnedCount = warnedCount;
            FailedCount = failedCount;
            Scenarios = scenarios;
            TableLines = tableLines;
        }
    }

    /// <summary>Lists all registered custom parametric staircase kits (<see cref="StairKitApi"/>).</summary>
    public static List<KitSummary> ListAllKits()
    {
        IReadOnlyList<StairKitApi.RegisteredKit> customKits = StairKitApi.SnapshotKits();
        var list = new List<KitSummary>(customKits.Count);
        for (int i = 0; i < customKits.Count; i++)
        {
            StairKitApi.RegisteredKit k = customKits[i];
            list.Add(new KitSummary(
                k.Id,
                k.BiomesCsv,
                k.MinRise,
                k.MaxRise,
                k.MaxPierHeight,
                k.Weight,
                k.Source,
                hasPricer: k.Pricer != null));
        }
        return list;
    }

    /// <summary>Formats all registered custom staircase kits as concise human-readable lines for <c>pr_stair_kits</c>.</summary>
    public static List<string> FormatKitList()
    {
        var kits = ListAllKits();
        var lines = new List<string>
        {
            $"Loaded custom staircase kits: {kits.Count} (ApiVersion={StairKitApi.ApiVersion})"
        };
        if (kits.Count == 0)
        {
            lines.Add("  (none loaded; register custom parametric kits via StairKitApi or [ProceduralRoadsStairKit])");
            return lines;
        }
        foreach (KitSummary k in kits)
        {
            lines.Add(FormattableString.Invariant(
                $"  {k.Id} | biomes={k.Biomes} | rise={k.MinRise:F0}..{k.MaxRise:F0}m | maxPier={k.MaxPierHeight:F1}m | w={k.Weight:F2}{(k.HasPricer ? " | pricer" : "")} | src={k.Source}"));
        }
        return lines;
    }

    /// <summary>
    /// Solves <paramref name="kitId"/> on a synthetic staircase of <paramref name="steps"/> steps and <paramref name="rise"/> m climb,
    /// then runs <see cref="BuriedPieces.Omit"/>, <see cref="StairSupport.Holding(IReadOnlyList{StructurePiece}, Func{int, int, float})"/>,
    /// tread continuity, railing coverage, and overhead clearance checks.
    /// </summary>
    public static ValidationReport Validate(
        string kitId,
        int steps = 8,
        float rise = 8f,
        Func<string, bool>? prefabExists = null) =>
        Validate(kitId, new ValidationScenario
        {
            Name = "custom",
            Steps = steps,
            Rise = rise,
            PrefabExists = prefabExists,
        });

    /// <summary>
    /// Solves <paramref name="kitId"/> on the configured <paramref name="scenario"/> and runs full structural,
    /// tread-continuity, railing, and overhead-clearance checks.
    /// </summary>
    public static ValidationReport Validate(string kitId, ValidationScenario scenario)
    {
        if (scenario == null)
            return Fail(kitId ?? "", "custom", "scenario is required");
        string scenarioName = string.IsNullOrWhiteSpace(scenario.Name) ? "custom" : scenario.Name.Trim();

        if (string.IsNullOrWhiteSpace(kitId))
            return Fail(kitId ?? "", scenarioName, "kitId is required");
        if (scenario.Steps < 1 || scenario.Steps > 80)
            return Fail(kitId, scenarioName, $"steps {scenario.Steps} outside [1, 80]");
        if (!IsFinite(scenario.Rise) || scenario.Rise < StairKitApi.MinRiseMeters || scenario.Rise > StairKitApi.MaxRiseMeters)
            return Fail(kitId, scenarioName, FormattableString.Invariant($"rise {scenario.Rise} outside [{StairKitApi.MinRiseMeters:F0}, {StairKitApi.MaxRiseMeters:F0}] m"));
        if (!IsFinite(scenario.DeckWidth) || scenario.DeckWidth < StairLayout.PieceRun || scenario.DeckWidth > 12f)
            return Fail(kitId, scenarioName, $"invalid deckWidth {scenario.DeckWidth}");
        if (!IsFinite(scenario.MidGroundDrop) || !IsFinite(scenario.CrossSlopePerMeter) || !IsFinite(scenario.HeadingYawDegrees))
            return Fail(kitId, scenarioName, "scenario contains non-finite terrain parameters");

        if (!StairKitApi.TryGetKit(kitId, out StairKitApi.RegisteredKit? customKit) || customKit == null)
            return Fail(kitId, scenarioName, $"kit '{kitId}' not found (run pr_stair_kits to list loaded kits)");

        string resolvedId = customKit.Id;
        Heightmap.Biome testBiome = RoadBiome.FirstLandBiome(customKit.Biomes);

        int steps = scenario.Steps;
        float stepRun = StairLayout.PieceRun;
        float stepRise = scenario.Rise / steps;
        bool hasLanding = scenario.HasLanding && scenario.LandingStartStep > 0 && scenario.LandingStartStep < steps && scenario.LandingLength > 0.1f;
        int landingStart = hasLanding ? scenario.LandingStartStep : -1;
        float landingLen = hasLanding ? scenario.LandingLength : 0f;
        bool hasTopLanding = scenario.HasTopLanding && scenario.TopLandingLength > 0.1f;
        float topLandingLen = hasTopLanding ? scenario.TopLandingLength : 0f;
        float runLength = steps * stepRun + landingLen + topLandingLen;

        float startHeight = RoadWater.Surface + 10f;
        float endHeight = startHeight + scenario.Rise;
        float headingYaw = StairLayout.Wrap(scenario.HeadingYawDegrees);
        Vector2 dir = StairLayout.Forward(headingYaw);
        Vector2 right = StairLayout.Right(headingYaw);
        Vector2 origin = new(0f, 0f);

        float ExpectedSurfaceAtU(float u)
        {
            if (u <= 0f) return startHeight;
            if (hasLanding)
            {
                float beforeLen = landingStart * stepRun;
                if (u <= beforeLen)
                    return startHeight + (u / stepRun) * stepRise;
                float landingY = startHeight + landingStart * stepRise;
                if (u <= beforeLen + landingLen)
                    return landingY;
                float afterU = u - (beforeLen + landingLen);
                float afterStepsLen = (steps - landingStart) * stepRun;
                if (afterU <= afterStepsLen)
                    return landingY + (afterU / stepRun) * stepRise;
                return endHeight;
            }
            float flightLen = steps * stepRun;
            if (u <= flightLen)
                return startHeight + (u / stepRun) * stepRise;
            return endHeight;
        }

        float SyntheticVertex(int x, int z)
        {
            Vector2 rel = new(x - origin.x, z - origin.y);
            float u = Vector2.Dot(rel, dir);
            float v = Vector2.Dot(rel, right);
            if (scenario.GroundAtUV != null)
                return scenario.GroundAtUV(u, v);

            float nominal = ExpectedSurfaceAtU(Mathf.Clamp(u, 0f, runLength));
            float t = runLength > 0.01f ? Mathf.Clamp01(u / runLength) : 0f;
            float archBell = Mathf.Sin(t * Mathf.PI);
            float drop = scenario.MidGroundDrop * archBell;
            float cross = scenario.CrossSlopePerMeter != 0f
                ? Mathf.Clamp(v * scenario.CrossSlopePerMeter, -3f, 3f)
                : 0f;
            return nominal - drop + cross;
        }
        Func<Vector2, float> groundAt = p => BuriedPieces.MeshHeight(p.x, p.y, SyntheticVertex);

        float maxGroundDrop = 0f;
        int samples = Mathf.Max(8, Mathf.CeilToInt(runLength));
        for (int i = 0; i <= samples; i++)
        {
            float u = runLength * i / samples;
            float g = groundAt(origin + dir * u);
            if (!float.IsNaN(g))
            {
                float d = ExpectedSurfaceAtU(u) - g;
                if (d > maxGroundDrop) maxGroundDrop = d;
            }
        }

        int ruinSeed = StairKitApi.ComputeRunSeed(origin, origin + dir * runLength) ^ scenario.Seed;
        float[] ctx = StairKitApi.BuildContext(
            runLength, scenario.Rise, steps, stepRun, stepRise, scenario.DeckWidth,
            startHeight, endHeight, testBiome, scenario.Weathered, ruinSeed, scenario.Seed,
            scenario.NearConnectsToBridge, scenario.FarConnectsToBridge, customKit.MaxPierHeight,
            hasLanding, landingStart, landingLen, hasTopLanding, topLandingLen,
            origin, headingYaw, maxGroundDrop);

        Func<string, bool>? checkPrefab = scenario.PrefabExists ?? StairKitApi.LivePrefabChecker();

        List<StructurePiece> pieces = StairKitApi.SolveOnGround(
            customKit, ctx, origin, dir, right, headingYaw, groundAt, SyntheticVertex,
            scenario.Weathered, out string? solveErr, prefabExists: checkPrefab, runBuriedOmit: false);
        if (solveErr != null || pieces.Count == 0)
            return Fail(resolvedId, scenarioName, solveErr ?? "solver returned 0 pieces");

        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece p = pieces[i];
            if (string.IsNullOrWhiteSpace(p.Prefab))
                return Fail(resolvedId, scenarioName, $"piece[{i}] has empty prefab name");
            if (checkPrefab != null && !checkPrefab(p.Prefab))
                return Fail(resolvedId, scenarioName, $"piece[{i}] references missing prefab '{p.Prefab}'");
            if (!IsFinite(p.Position.x) || !IsFinite(p.Position.y) || !IsFinite(p.Position.z))
                return Fail(resolvedId, scenarioName, $"piece[{i}] '{p.Prefab}' has non-finite position");
        }

        List<StructurePiece> omitted = BuriedPieces.Omit(pieces, SyntheticVertex, list => StairSupport.Holding(list, SyntheticVertex));
        List<ViaductSupport.Held> held = StairSupport.Holding(pieces, SyntheticVertex);

        void ToLocalUV(Vector3 pos, out float u, out float v)
        {
            Vector2 rel = new(pos.x - origin.x, pos.z - origin.y);
            u = Vector2.Dot(rel, dir);
            v = Vector2.Dot(rel, right);
        }

        int failing = 0, unjudged = 0;
        float minShare = float.PositiveInfinity;
        string weakestPrefab = "";
        var failingLines = new List<string>();
        var warnings = new List<string>();
        var measuredPieces = new HashSet<StructurePiece>();

        for (int i = 0; i < held.Count; i++)
        {
            ViaductSupport.Held h = held[i];
            measuredPieces.Add(h.Piece);
            ToLocalUV(h.Piece.Position, out float u, out float v);
            if (h.Falls && h.ThroughUnread)
            {
                unjudged++;
                if (warnings.Count < 8)
                {
                    warnings.Add(FormattableString.Invariant(
                        $"{h.Piece.Prefab} [{h.Piece.Kind}] at u={u:F1}, v={v:F1}, y={h.Piece.Position.y:F1} reason=through-unread"));
                }
                continue;
            }
            if (h.Share < minShare) { minShare = h.Share; weakestPrefab = h.Piece.Prefab; }
            if (h.Falls)
            {
                failing++;
                if (failingLines.Count < 12)
                {
                    string reason = h.Support <= 0.01f ? "ungrounded" : "support-fell";
                    failingLines.Add(FormattableString.Invariant(
                        $"{h.Piece.Prefab} [{h.Piece.Kind}] at u={u:F1}, v={v:F1}, y={h.Piece.Position.y:F1} reason={reason} support={h.Support:F1}/{h.Min:F0} (share={h.Share:F2})"));
                }
            }
        }

        int stepPieces = 0, landingPieces = 0, supportPieces = 0, railingPieces = 0;
        int unmeasuredCount = 0, unmeasuredStructuralCount = 0;
        var unmeasuredByPrefab = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var unmeasuredStructuralByPrefab = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        int surfaceLipWarnings = 0, lipWarnLines = 0;
        int overheadIntrusions = 0, corridorIntrusions = 0;
        float halfDeck = scenario.DeckWidth * 0.5f;
        float innerCorridorHalf = Mathf.Max(0.4f, halfDeck - 0.45f);

        // Track walked coverage along u in stepRun/2 buckets to verify tread continuity.
        int bucketCount = Mathf.Max(1, Mathf.RoundToInt(runLength / stepRun));
        var bucketCovered = new bool[bucketCount];
        var bucketMaxY = new float[bucketCount];
        var bucketMinY = new float[bucketCount];
        for (int b = 0; b < bucketCount; b++)
        {
            bucketMaxY[b] = float.NegativeInfinity;
            bucketMinY[b] = float.PositiveInfinity;
        }

        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece p = pieces[i];
            ToLocalUV(p.Position, out float u, out float v);

            if (p.Kind == StructurePieceKind.StairStep) stepPieces++;
            else if (p.Kind is StructurePieceKind.StairFloor or StructurePieceKind.StairFiller) landingPieces++;
            else if (p.Kind == StructurePieceKind.StairSupport) supportPieces++;
            if (p.Railing) railingPieces++;

            if (!measuredPieces.Contains(p))
            {
                unmeasuredCount++;
                unmeasuredByPrefab[p.Prefab] = unmeasuredByPrefab.TryGetValue(p.Prefab, out int c) ? c + 1 : 1;
                // wood_stair / dvergrprops_wood_stair are intentionally unmeasured in SupportGraph (preserved built-in parity).
                bool isKnownWoodenStair = string.Equals(p.Prefab, BridgeLayout.StairPrefab, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.Prefab, DvergrWoodBridge.StairPrefab, StringComparison.OrdinalIgnoreCase);
                if (IsStructuralKind(p.Kind) && !isKnownWoodenStair)
                {
                    unmeasuredStructuralCount++;
                    unmeasuredStructuralByPrefab[p.Prefab] = unmeasuredStructuralByPrefab.TryGetValue(p.Prefab, out int sc) ? sc + 1 : 1;
                }
            }

            // Record tread & landing coverage + lip check.
            if (p.Walked)
            {
                int bucket = Mathf.Clamp(Mathf.FloorToInt(u / stepRun), 0, bucketCount - 1);
                bucketCovered[bucket] = true;
                float surfLow, surfHigh;
                if (p.Kind == StructurePieceKind.StairStep)
                {
                    surfLow = p.Position.y;
                    surfHigh = p.Position.y + stepRise;
                }
                else
                {
                    float topOffset = BuriedPieces.BoundsOf(p.Prefab, out _, out Vector3 bMax) ? bMax.y : StairKit.FloorTopOf(p.Prefab);
                    surfLow = surfHigh = p.Position.y + topOffset;
                    float expectedY = ExpectedSurfaceAtU(Mathf.Clamp(u, 0f, runLength));
                    float lip = Mathf.Abs(surfHigh - expectedY);
                    if (lip > SurfaceLipWarn)
                    {
                        surfaceLipWarnings++;
                        if (lipWarnLines < 3)
                        {
                            lipWarnLines++;
                            warnings.Add(FormattableString.Invariant(
                                $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason=surface-lip (top={surfHigh:F2} vs expected={expectedY:F2}, lip={lip:F2}m)"));
                        }
                    }
                }
                if (surfLow < bucketMinY[bucket]) bucketMinY[bucket] = surfLow;
                if (surfHigh > bucketMaxY[bucket]) bucketMaxY[bucket] = surfHigh;
            }
            else if (p.Kind != StructurePieceKind.Flair && p.Kind != StructurePieceKind.Debris)
            {
                // Overhead headroom & walking corridor clearance check for non-walked pieces inside [0, runLength].
                if (u >= 0.1f && u <= runLength - 0.1f && BuriedPieces.DataOf(p.Prefab, out BuriedPieces.Measured data))
                {
                    ComputePieceUVYBounds(p, u, v, dir, right, data, out float minU, out float maxU, out float minV, out float maxV, out float botY, out float topY);
                    if (maxV > -innerCorridorHalf && minV < innerCorridorHalf && maxU > 0.15f && minU < runLength - 0.15f)
                    {
                        float sampleU = Mathf.Clamp((minU + maxU) * 0.5f, 0f, runLength);
                        float walkY = ExpectedSurfaceAtU(sampleU);
                        float headBot = walkY + RoadRockPolicy.ClearanceLift + 0.05f;
                        float headTop = walkY + RoadRockPolicy.ClearanceHeight - 0.05f;
                        if (topY > headBot && botY < headTop)
                        {
                            if (p.Railing)
                            {
                                corridorIntrusions++;
                                if (failingLines.Count < 16)
                                    failingLines.Add(FormattableString.Invariant(
                                        $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason=railing-in-walk (v={minV:F2}..{maxV:F2} intrudes into corridor |v|<{innerCorridorHalf:F2})"));
                            }
                            else
                            {
                                overheadIntrusions++;
                                if (failingLines.Count < 16)
                                    failingLines.Add(FormattableString.Invariant(
                                        $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason=overhead-clearance (y={botY:F2}..{topY:F2} intrudes into walk headroom {headBot:F2}..{headTop:F2})"));
                            }
                        }
                    }
                }
            }
        }

        // Tread continuity check: every bucket along the flight must be covered and vertical transitions must be walkable.
        int treadGaps = 0;
        for (int b = 0; b < bucketCount; b++)
        {
            if (!bucketCovered[b])
            {
                treadGaps++;
                if (failingLines.Count < 16)
                    failingLines.Add(FormattableString.Invariant(
                        $"Tread gap at u={b * stepRun:F1}..{(b + 1) * stepRun:F1}m (no walked StairStep or StairFloor piece covers this row)"));
                continue;
            }
            if (b > 0 && bucketCovered[b - 1])
            {
                float jump = Mathf.Abs(bucketMinY[b] - bucketMaxY[b - 1]);
                if (jump > stepRise + StairLayout.StepUp + 0.05f)
                {
                    treadGaps++;
                    if (failingLines.Count < 16)
                        failingLines.Add(FormattableString.Invariant(
                            $"Unwalkable tread transition at u={b * stepRun:F1}m (vertical jump {jump:F2}m between rows {b - 1} and {b})"));
                }
            }
        }

        // Railing coverage warning when flight has > 2 steps and emits zero railings.
        if (steps >= 3 && railingPieces == 0)
            warnings.Add($"No railing pieces emitted for {steps}-step staircase (set role={StairKitApi.RoleRail}/{StairKitApi.RoleRailingPost}/{StairKitApi.RoleParapet} for cheek railings or parapets).");

        string[] unmeasuredPrefabs = unmeasuredByPrefab.Keys
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (unmeasuredStructuralCount > 0)
        {
            string breakdown = string.Join(", ", unmeasuredStructuralByPrefab
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}x{kv.Value}"));
            warnings.Add($"{unmeasuredStructuralCount} structural piece(s) are UNMEASURED by SupportGraph ({breakdown}).");
        }

        float reportedMinShare = float.IsPositiveInfinity(minShare) ? float.NaN : minShare;
        if (!float.IsNaN(reportedMinShare) && reportedMinShare >= 1f && reportedMinShare < LowSupportMarginWarn)
        {
            warnings.Add(FormattableString.Invariant(
                $"Low support margin {reportedMinShare:F2}x (< {LowSupportMarginWarn:F2}x on {weakestPrefab})."));
        }

        bool passed = pieces.Count > 0 && stepPieces > 0 && failing == 0 && treadGaps == 0 && overheadIntrusions == 0 && corridorIntrusions == 0;
        string? errMsg = null;
        if (!passed)
        {
            var errParts = new List<string>();
            if (stepPieces == 0) errParts.Add("no StairStep pieces emitted");
            if (failing > 0) errParts.Add($"{failing} piece(s) fail Valheim support");
            if (treadGaps > 0) errParts.Add($"{treadGaps} tread continuity gap(s)");
            if (overheadIntrusions > 0) errParts.Add($"{overheadIntrusions} overhead clearance intrusion(s)");
            if (corridorIntrusions > 0) errParts.Add($"{corridorIntrusions} railing corridor intrusion(s)");
            errMsg = string.Join("; ", errParts);
        }

        string status = !passed ? "FAIL" : (warnings.Count > 0 ? "PASS (WARN)" : "PASS");
        string marginText = float.IsNaN(reportedMinShare)
            ? "unmeasured"
            : FormattableString.Invariant($"{reportedMinShare:F2}x min ({weakestPrefab})");
        string extras = (scenario.Weathered ? " weathered" : "")
            + (hasLanding ? FormattableString.Invariant($" landing@{landingStart}({landingLen:F0}m)") : "")
            + (scenario.FarConnectsToBridge ? " bridgeEnd" : "")
            + (Mathf.Abs(scenario.CrossSlopePerMeter) > 0.01f ? FormattableString.Invariant($" cross={scenario.CrossSlopePerMeter:F2}") : "");

        var summary = new List<string>
        {
            FormattableString.Invariant(
                $"{status}: {resolvedId} ({scenarioName}) steps={steps} rise={scenario.Rise:F1}m{extras} | pieces={pieces.Count} (steps={stepPieces} land={landingPieces} supp={supportPieces} rail={railingPieces} buried={omitted.Count}) | measured={held.Count} failing={failing} gaps={treadGaps} clrHit={overheadIntrusions + corridorIntrusions} | minSupport={marginText}")
        };
        for (int i = 0; i < failingLines.Count; i++)
            summary.Add("  FAIL: " + failingLines[i]);
        for (int i = 0; i < warnings.Count; i++)
            summary.Add("  WARN: " + warnings[i]);

        return new ValidationReport(
            resolvedId, scenarioName, passed, errMsg,
            pieces.Count, stepPieces, landingPieces, supportPieces, railingPieces,
            omitted.Count, held.Count,
            unmeasuredCount, unmeasuredStructuralCount, unmeasuredPrefabs,
            failing, unjudged,
            treadGaps, overheadIntrusions, corridorIntrusions, surfaceLipWarnings,
            reportedMinShare, weakestPrefab,
            failingLines, warnings, summary);
    }

    /// <summary>
    /// Builds a named validation profile (<c>flat</c>, <c>steep</c>, <c>sloped</c>, <c>ruin</c>, <c>tall</c>, or <c>short</c>)
    /// adapted to the kit's declared rise and pier-height limits.
    /// </summary>
    public static bool TryBuildProfileScenario(
        string kitId,
        string profileName,
        out ValidationScenario scenario,
        out string? error,
        int? overrideSteps = null,
        float? overrideRise = null,
        Func<string, bool>? prefabExists = null)
    {
        scenario = new ValidationScenario();
        error = null;
        if (string.IsNullOrWhiteSpace(profileName))
        {
            error = "profile name is required (flat|steep|sloped|ruin|tall|short)";
            return false;
        }

        KitSummary? summary = ListAllKits().FirstOrDefault(k => string.Equals(k.Id, kitId?.Trim(), StringComparison.OrdinalIgnoreCase));
        float minRise = summary?.MinRise ?? StairKitApi.MinRiseMeters;
        float maxRise = summary?.MaxRise ?? StairKitApi.MaxRiseMeters;
        float maxPier = summary?.MaxPierHeight ?? StairKitApi.WoodPierCeiling;

        int ClampSteps(int target)
        {
            int lo = Mathf.Max(1, Mathf.CeilToInt(minRise));
            int hi = Mathf.Max(lo, Mathf.FloorToInt(maxRise));
            return Mathf.Clamp(target, lo, hi);
        }

        string p = profileName.Trim().ToLowerInvariant();
        switch (p)
        {
            case "flat":
            {
                int st = overrideSteps ?? ClampSteps(8);
                scenario = new ValidationScenario
                {
                    Name = "flat",
                    Steps = st,
                    Rise = overrideRise ?? st * StairLayout.PieceRise,
                    MidGroundDrop = 0.5f,
                    HasTopLanding = true,
                    TopLandingLength = StairLayout.PieceRun,
                    PrefabExists = prefabExists,
                };
                return true;
            }
            case "steep":
            {
                int st = overrideSteps ?? ClampSteps(12);
                bool hasMid = st >= 6;
                scenario = new ValidationScenario
                {
                    Name = "steep",
                    Steps = st,
                    Rise = overrideRise ?? st * StairLayout.PieceRise,
                    MidGroundDrop = Mathf.Min(3.5f, Mathf.Max(1f, maxPier - 1.5f)),
                    HasLanding = hasMid,
                    LandingStartStep = hasMid ? st / 2 : -1,
                    LandingLength = hasMid ? StairLayout.PieceRun : 0f,
                    HasTopLanding = true,
                    TopLandingLength = StairLayout.PieceRun,
                    PrefabExists = prefabExists,
                };
                return true;
            }
            case "sloped":
            {
                int st = overrideSteps ?? ClampSteps(10);
                scenario = new ValidationScenario
                {
                    Name = "sloped",
                    Steps = st,
                    Rise = overrideRise ?? st * StairLayout.PieceRise,
                    MidGroundDrop = Mathf.Min(2.5f, Mathf.Max(1f, maxPier - 1.5f)),
                    CrossSlopePerMeter = 0.45f,
                    HeadingYawDegrees = DefaultDiagonalHeading,
                    HasTopLanding = true,
                    TopLandingLength = StairLayout.PieceRun,
                    PrefabExists = prefabExists,
                };
                return true;
            }
            case "ruin":
            {
                int st = overrideSteps ?? ClampSteps(8);
                scenario = new ValidationScenario
                {
                    Name = "ruin",
                    Steps = st,
                    Rise = overrideRise ?? st * StairLayout.PieceRise,
                    MidGroundDrop = 1.5f,
                    Weathered = true,
                    HasTopLanding = true,
                    TopLandingLength = StairLayout.PieceRun,
                    PrefabExists = prefabExists,
                };
                return true;
            }
            case "tall":
            {
                int st = overrideSteps ?? ClampSteps(16);
                bool hasMid = st >= 8;
                scenario = new ValidationScenario
                {
                    Name = "tall",
                    Steps = st,
                    Rise = overrideRise ?? st * StairLayout.PieceRise,
                    MidGroundDrop = Mathf.Min(4.0f, Mathf.Max(1.5f, maxPier - 1.5f)),
                    HasLanding = hasMid,
                    LandingStartStep = hasMid ? st / 2 : -1,
                    LandingLength = hasMid ? StairLayout.PieceRun * 2f : 0f,
                    HasTopLanding = true,
                    TopLandingLength = StairLayout.PieceRun,
                    PrefabExists = prefabExists,
                };
                return true;
            }
            case "short":
            {
                int st = overrideSteps ?? ClampSteps(3);
                scenario = new ValidationScenario
                {
                    Name = "short",
                    Steps = st,
                    Rise = overrideRise ?? st * StairLayout.PieceRise,
                    MidGroundDrop = 0.5f,
                    FarConnectsToBridge = true,
                    HasTopLanding = false,
                    TopLandingLength = 0f,
                    PrefabExists = prefabExists,
                };
                return true;
            }
            default:
                error = $"unknown profile '{profileName}' (expected flat|steep|sloped|ruin|tall|short)";
                return false;
        }
    }

    /// <summary>
    /// Runs the full 6-scenario validation suite (<c>flat</c>, <c>steep</c>, <c>sloped</c>, <c>ruin</c>, <c>tall</c>, <c>short</c>)
    /// and returns a compact PASS/WARN/FAIL table.
    /// </summary>
    public static SuiteReport ValidateSuite(string kitId, Func<string, bool>? prefabExists = null)
    {
        if (string.IsNullOrWhiteSpace(kitId) || !StairKitApi.TryGetKit(kitId, out StairKitApi.RegisteredKit? customKit) || customKit == null)
        {
            ValidationReport miss = Fail(kitId ?? "", "suite", $"kit '{kitId}' not found (run pr_stair_kits to list loaded kits)");
            return new SuiteReport(kitId ?? "", allPassed: false, 0, 0, 1, new[] { miss }, miss.SummaryLines);
        }

        string resolvedId = customKit.Id;
        string[] profileNames = { "flat", "steep", "sloped", "ruin", "tall", "short" };
        var reports = new List<ValidationReport>(profileNames.Length);
        int passed = 0, warned = 0, failed = 0;

        for (int i = 0; i < profileNames.Length; i++)
        {
            TryBuildProfileScenario(resolvedId, profileNames[i], out ValidationScenario sc, out _, prefabExists: prefabExists);
            ValidationReport rep = Validate(resolvedId, sc);
            reports.Add(rep);
            if (!rep.Passed) failed++;
            else
            {
                passed++;
                if (rep.Warnings.Count > 0) warned++;
            }
        }

        bool allPassed = failed == 0 && reports.Count > 0;
        var table = new List<string>
        {
            FormattableString.Invariant(
                $"SUITE [{(allPassed ? (warned > 0 ? "PASS/WARN" : "PASS") : "FAIL")}] {resolvedId} — {passed}/{reports.Count} passed ({warned} warned, {failed} failed)"),
            "  Scenario | Result | Pieces | Steps | Rails | Buried | MinShare | Notes"
        };

        for (int i = 0; i < reports.Count; i++)
        {
            ValidationReport r = reports[i];
            string res = !r.Passed ? "FAIL" : (r.Warnings.Count > 0 ? "WARN" : "PASS");
            string share = float.IsNaN(r.MinSupportShare)
                ? "  n/a "
                : FormattableString.Invariant($"{r.MinSupportShare,5:F2}x");
            string note = !r.Passed
                ? (r.Error ?? "failed")
                : (r.Warnings.Count > 0 ? $"{r.Warnings.Count} warning(s): {r.Warnings[0]}" : "ok");
            table.Add(FormattableString.Invariant(
                $"  {r.ScenarioName,-8} | {res,-6} | {r.PieceCount,6} | {r.StepPieceCount,5} | {r.RailingPieceCount,5} | {r.BuriedOmittedCount,6} | {share,8} | {note}"));
        }

        return new SuiteReport(resolvedId, allPassed, passed, warned, failed, reports, table);
    }

    /// <summary>Solves a specific custom parametric staircase kit on live world terrain for <c>pr_stair_preview</c>.</summary>
    internal static bool TrySolveForPreview(
        string? kitId,
        Vector2 origin,
        float headingYaw,
        int steps,
        WorldGenerator? world,
        out List<StructurePiece> pieces,
        out string? error)
    {
        pieces = new List<StructurePiece>();
        error = null;
        if (string.IsNullOrWhiteSpace(kitId) || world == null || steps < 1 || steps > 60)
        {
            error = "invalid preview arguments";
            return false;
        }
        if (!StairKitApi.TryGetKit(kitId, out StairKitApi.RegisteredKit? customKit) || customKit == null)
        {
            error = $"kit '{kitId}' not found";
            return false;
        }

        float snappedYaw = StairLayout.SnapHeading(headingYaw);
        Vector2 dir = StairLayout.Forward(snappedYaw);
        Vector2 right = StairLayout.Right(snappedYaw);
        float stepRun = StairLayout.PieceRun;
        float stepRise = StairLayout.PieceRise;
        bool hasMid = steps >= 8;
        int landingStart = hasMid ? steps / 2 : -1;
        float landingLen = hasMid ? stepRun : 0f;
        float topLandingLen = stepRun;
        float runLength = steps * stepRun + landingLen + topLandingLen;
        float totalRise = steps * stepRise;

        Func<Vector2, float> groundAt = p => RoadNetworkGenerator.GroundBeforeRoads(p.x, p.y, world);
        Func<int, int, float> vertices = (x, z) => RoadNetworkGenerator.GroundBeforeRoads(x, z, world);

        float startHeight = groundAt(origin);
        float endHeight = startHeight + totalRise;
        float maxDrop = 0f;
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            float u = runLength * t;
            float g = groundAt(origin + dir * u);
            if (!float.IsNaN(g))
                maxDrop = Mathf.Max(maxDrop, Mathf.Lerp(startHeight, endHeight, t) - g);
        }

        Heightmap.Biome biome = RoadBiome.At(world, origin + dir * (runLength * 0.5f));
        int seed = world.GetSeed();
        int ruinSeed = StairKitApi.ComputeRunSeed(origin, origin + dir * runLength) ^ seed;
        float[] ctx = StairKitApi.BuildContext(
            runLength, totalRise, steps, stepRun, stepRise, StairWidth.TwoStairsMetres,
            startHeight, endHeight, biome, weathered: false, ruinSeed, seed,
            nearConnectsToBridge: false, farConnectsToBridge: false, customKit.MaxPierHeight,
            hasMid, landingStart, landingLen, hasTopLanding: true, topLandingLen,
            origin, snappedYaw, maxDrop);

        pieces = StairKitApi.SolveOnGround(
            customKit, ctx, origin, dir, right, snappedYaw, groundAt, vertices,
            weathered: false, out error, prefabExists: null, runBuriedOmit: true);
        return error == null && pieces.Count > 0;
    }

    private static void ComputePieceUVYBounds(
        StructurePiece p,
        float originU,
        float originV,
        Vector2 dir,
        Vector2 right,
        in BuriedPieces.Measured data,
        out float minU, out float maxU,
        out float minV, out float maxV,
        out float botY, out float topY)
    {
        Vector2 pieceRight = StairLayout.Right(p.YawDegrees);
        Vector2 pieceFwd = StairLayout.Forward(p.YawDegrees);
        float dxU = Vector2.Dot(pieceRight, dir), dzU = Vector2.Dot(pieceFwd, dir);
        float dxV = Vector2.Dot(pieceRight, right), dzV = Vector2.Dot(pieceFwd, right);

        float uX0 = dxU * data.Min.x, uX1 = dxU * data.Max.x;
        float uZ0 = dzU * data.Min.z, uZ1 = dzU * data.Max.z;
        minU = originU + Mathf.Min(uX0, uX1) + Mathf.Min(uZ0, uZ1);
        maxU = originU + Mathf.Max(uX0, uX1) + Mathf.Max(uZ0, uZ1);

        float vX0 = dxV * data.Min.x, vX1 = dxV * data.Max.x;
        float vZ0 = dzV * data.Min.z, vZ1 = dzV * data.Max.z;
        minV = originV + Mathf.Min(vX0, vX1) + Mathf.Min(vZ0, vZ1);
        maxV = originV + Mathf.Max(vX0, vX1) + Mathf.Max(vZ0, vZ1);

        botY = p.Position.y + data.Min.y;
        topY = p.Position.y + data.Max.y;
    }

    private static bool IsStructuralKind(StructurePieceKind kind) => kind switch
    {
        StructurePieceKind.StairStep => true,
        StructurePieceKind.StairFloor => true,
        StructurePieceKind.StairFiller => true,
        StructurePieceKind.StairSupport => true,
        StructurePieceKind.Post => true,
        StructurePieceKind.Beam => true,
        _ => false,
    };

    private static ValidationReport Fail(string kitId, string scenarioName, string reason) =>
        new(
            kitId, scenarioName, passed: false, reason,
            pieceCount: 0, stepPieceCount: 0, landingPieceCount: 0, supportPieceCount: 0, railingPieceCount: 0,
            buriedOmittedCount: 0, measuredPieceCount: 0,
            unmeasuredCount: 0, unmeasuredStructuralCount: 0, unmeasuredPrefabs: Array.Empty<string>(),
            failingCount: 0, unjudgedCount: 0,
            treadGapCount: 0, overheadIntrusionCount: 0, corridorIntrusionCount: 0, surfaceLipWarningCount: 0,
            minSupportShare: float.NaN, weakestPrefab: "",
            failingPieces: Array.Empty<string>(), warnings: Array.Empty<string>(),
            summaryLines: new[] { $"FAIL: {kitId} ({scenarioName}) - {reason}" });

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
}
