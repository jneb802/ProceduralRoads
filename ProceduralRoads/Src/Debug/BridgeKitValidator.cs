using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Validation and kit-listing engine shared by offline unit tests and the in-game
/// <c>road_bridge_kits</c> / <c>road_bridge_validate</c> / <c>road_bridge_preview</c> commands (docs/OWNERS.md).
/// Solves any registered parametric bridge or viaduct kit (<see cref="ParametricBridgeKits"/>) on synthetic crossings
/// (single or multi-scenario suite) and runs <see cref="BuriedPieces.Omit"/>,
/// <see cref="ViaductSupport.Of(ViaductSupport.Grounding, IReadOnlyList{StructurePiece})"/> (<see cref="SupportGraph"/>),
/// and bridge contract checks (fairway intrusion, span bounds, walk-surface alignment, unmeasured prefab visibility,
/// mound telemetry, and diagonal-yaw support margin) before deploying to a live world.
/// </summary>
public static class BridgeKitValidator
{
    /// <summary>Minimum support share below which a marginal-headroom warning is emitted (diagonal crossingYaw sampling can shave ~5-10%).</summary>
    public const float LowSupportMarginWarn = 1.10f;

    /// <summary>Bridge-local <c>u</c> allowance past <c>[0, builtLength]</c> before warning about protruding pieces.</summary>
    public const float SpanBoundsMargin = 1.5f;

    /// <summary>Bridge-local <c>u</c> allowance past <c>[0, builtLength]</c> on viaducts and stair ends before failing protruding structural/parapet pieces.</summary>
    public const float EndProtrusionFailMargin = 0.5f;

    /// <summary>Maximum lateral outer extent (<c>|v|</c>, metres from centerline) for deck/pier pieces within 2 m of a viaduct or stair end before warning about jutting into 4 m angled approach roads/stairs (<c>EndStairsWidth = 4 m</c>).</summary>
    public const float EndWidthEnvelopeWarn = 2.6f;

    /// <summary>Fraction of <see cref="ParametricBridgeKits.MaxCustomPieces"/> (2200) above which a piece-budget warning is emitted (&gt; 95% = &gt; 2090 pieces).</summary>
    public const float PieceBudgetWarnFraction = 0.95f;

    /// <summary>Half the corridor across a deck a walker takes, checked for headroom (a dev check only): the walker's
    /// corridor over the whole deck (RockClearances.Corridor of BridgeLayout.DeckHalfWidth, 1.51 m). A kit's parapets stand
    /// at the deck's edge, outside it.</summary>
    public static float WalkwayCorridorHalfWidth => RockClearances.Corridor(BridgeLayout.DeckHalfWidth);

    /// <summary>The headroom a walk needs over its surface <paramref name="walk"/>: the one pass-under headroom
    /// (BridgeStructures.PassUnderTop, 2.00 m clear), as a road or a staircase passing under a deck needs.</summary>
    internal static float HeadroomOver(float walk) => BridgeStructures.PassUnderTop(walk) - walk;

    /// <summary>Default diagonal heading (degrees) exercised by the <c>diagonal</c> validation profile.</summary>
    public const float DefaultDiagonalYawDegrees = 37f;

    /// <summary>Default bank drop (metres) exercised by the <c>stairs</c> validation profile to trigger <c>nearEndHasStairs</c>.</summary>
    public const float DefaultStairBankDrop = 3.5f;

    /// <summary>Configurable synthetic crossing scenario for <see cref="Validate(string, ValidationScenario)"/>.</summary>
    public sealed class ValidationScenario
    {
        public string Name { get; set; } = "custom";
        public float Length { get; set; } = 36f;
        public float Clearance { get; set; } = 8f;
        public float NavGap { get; set; } = 0f;
        public float UnderDeckPierGap { get; set; } = 0f;
        public float? ShipWayCentre { get; set; } = null;
        public bool Weathered { get; set; } = false;
        public float NearBankDrop { get; set; } = 0f;
        public float FarBankDrop { get; set; } = 0f;
        public float CrossingYawDegrees { get; set; } = 0f;
        public float FloorSlopeDelta { get; set; } = 0f;
        public float CrossSlopePerMeter { get; set; } = 0f;
        public Func<float, float, float>? GroundAtUV { get; set; }
        public Func<string, bool>? PrefabExists { get; set; }
        public int Seed { get; set; } = 42;
    }

    /// <summary>Summary metadata of one registered custom parametric bridge or viaduct kit.</summary>
    public sealed class KitSummary
    {
        public string Id { get; }
        public string Role { get; }
        public bool IsViaduct { get; }
        public string Biomes { get; }
        public float MinSpan { get; }
        public float MaxSpan { get; }
        public float MinClearance { get; }
        public float MaxPierHeight { get; }
        public float Weight { get; }
        public string Source { get; }
        public bool HasFitGate { get; }

        public KitSummary(
            string id, string role, bool isViaduct, string biomes,
            float minSpan, float maxSpan, float minClearance, float maxPierHeight, float weight, string source,
            bool hasFitGate = false)
        {
            Id = id; Role = role; IsViaduct = isViaduct; Biomes = biomes;
            MinSpan = minSpan; MaxSpan = maxSpan; MinClearance = minClearance; MaxPierHeight = maxPierHeight;
            Weight = weight; Source = source; HasFitGate = hasFitGate;
        }
    }

    /// <summary>Result of validating a bridge or viaduct kit on a synthetic crossing.</summary>
    public sealed class ValidationReport
    {
        public string KitId { get; }
        public string ScenarioName { get; }
        public bool Passed { get; }
        public string? Error { get; }
        public int PieceCount { get; }
        public int BuriedOmittedCount { get; }
        public int MeasuredPieceCount { get; }
        public int UnmeasuredCount { get; }
        public int UnmeasuredStructuralCount { get; }
        public IReadOnlyList<string> UnmeasuredPrefabs { get; }
        public int MoundCount { get; }
        public bool MoundLiftedSurface { get; }
        public int FailingCount { get; }
        public int UnjudgedCount { get; }
        public int NavGapIntrusionCount { get; }
        public int OutOfSpanBoundsCount { get; }
        public int ProtrudingEndCount { get; }
        public int InvertedRoofCount { get; }
        public int DeckLipWarningCount { get; }
        public int StairSeamFailureCount { get; }
        public int HeadroomFailureCount { get; }
        public bool HasFitGate { get; }
        public bool FitAccepted { get; }
        public float MinSupportShare { get; }
        public string WeakestPrefab { get; }
        public IReadOnlyList<string> FailingPieces { get; }
        public IReadOnlyList<string> Warnings { get; }
        public IReadOnlyList<string> SummaryLines { get; }

        public ValidationReport(
            string kitId, string scenarioName, bool passed, string? error,
            int pieceCount, int buriedOmittedCount, int measuredPieceCount,
            int unmeasuredCount, int unmeasuredStructuralCount, IReadOnlyList<string> unmeasuredPrefabs,
            int moundCount, bool moundLiftedSurface,
            int failingCount, int unjudgedCount,
            int navGapIntrusionCount, int outOfSpanBoundsCount, int deckLipWarningCount,
            float minSupportShare, string weakestPrefab,
            IReadOnlyList<string> failingPieces, IReadOnlyList<string> warnings, IReadOnlyList<string> summaryLines,
            int protrudingEndCount = 0, int invertedRoofCount = 0,
            int stairSeamFailureCount = 0, int headroomFailureCount = 0,
            bool hasFitGate = false, bool fitAccepted = true)
        {
            KitId = kitId;
            ScenarioName = scenarioName;
            Passed = passed;
            Error = error;
            PieceCount = pieceCount;
            BuriedOmittedCount = buriedOmittedCount;
            MeasuredPieceCount = measuredPieceCount;
            UnmeasuredCount = unmeasuredCount;
            UnmeasuredStructuralCount = unmeasuredStructuralCount;
            UnmeasuredPrefabs = unmeasuredPrefabs;
            MoundCount = moundCount;
            MoundLiftedSurface = moundLiftedSurface;
            FailingCount = failingCount;
            UnjudgedCount = unjudgedCount;
            NavGapIntrusionCount = navGapIntrusionCount;
            OutOfSpanBoundsCount = outOfSpanBoundsCount;
            ProtrudingEndCount = protrudingEndCount;
            InvertedRoofCount = invertedRoofCount;
            DeckLipWarningCount = deckLipWarningCount;
            StairSeamFailureCount = stairSeamFailureCount;
            HeadroomFailureCount = headroomFailureCount;
            HasFitGate = hasFitGate;
            FitAccepted = fitAccepted;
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

    /// <summary>Lists all registered custom parametric bridge and viaduct kits (<see cref="ParametricBridgeKits"/>).</summary>
    public static List<KitSummary> ListAllKits()
    {
        IReadOnlyList<ParametricBridgeKits.RegisteredKit> customKits = ParametricBridgeKits.SnapshotKits();
        var list = new List<KitSummary>(customKits.Count);
        for (int i = 0; i < customKits.Count; i++)
        {
            ParametricBridgeKits.RegisteredKit k = customKits[i];
            list.Add(new KitSummary(
                k.Id,
                k.IsViaduct ? "Viaduct" : "Bridge",
                k.IsViaduct,
                k.Biomes.ToString(),
                k.MinSpan,
                k.MaxSpan,
                k.MinClearance,
                k.MaxPierHeight,
                k.Weight,
                k.Source,
                hasFitGate: HasFitGate(k)));
        }
        return list;
    }

    /// <summary>Whether a kit is asked more than its limits before it is chosen: a fit filter, a high arch'"'"'s watchtower ceiling or a least world radius
    /// (ParametricBridgeKits.TryEvaluateKitFit asks each).</summary>
    private static bool HasFitGate(ParametricBridgeKits.RegisteredKit k) => k.FitFilter != null || k.IsHighArch || k.LeastWorldRadius > 0f;

    /// <summary>Formats all registered custom kits as concise human-readable lines for <c>road_bridge_kits</c>.</summary>
    public static List<string> FormatKitList()
    {
        var kits = ListAllKits();
        var lines = new List<string>
        {
            $"Loaded parametric bridge & viaduct kits: {kits.Count}"
        };
        if (kits.Count == 0)
        {
            lines.Add("  (none loaded; enable Bridges.IncludeBuiltInBridgeKits in config)");
            return lines;
        }
        foreach (KitSummary k in kits)
        {
            lines.Add(FormattableString.Invariant(
                $"  {k.Id} | role={k.Role} | biomes={k.Biomes} | span={k.MinSpan:F0}..{k.MaxSpan:F0}m | minClr={k.MinClearance:F1}m | maxPier={k.MaxPierHeight:F1}m | w={k.Weight:F2}{(k.HasFitGate ? " | fit gate" : "")} | src={k.Source}"));
        }
        return lines;
    }

    /// <summary>
    /// Solves <paramref name="kitId"/> on a synthetic crossing of <paramref name="length"/> m span,
    /// <paramref name="clearance"/> m pier height / clearance, and optional <paramref name="navGap"/> m fairway,
    /// then runs <see cref="BuriedPieces.Omit"/>, <see cref="SupportGraph"/> (<see cref="ViaductSupport.Of(ViaductSupport.Grounding, IReadOnlyList{StructurePiece})"/>),
    /// and contract validation. Works identically offline in unit tests and in-game.
    /// </summary>
    public static ValidationReport Validate(
        string kitId,
        float length = 36f,
        float clearance = 8f,
        float navGap = 0f,
        Func<string, bool>? prefabExists = null) =>
        Validate(kitId, new ValidationScenario
        {
            Name = navGap > 0f ? "navgap" : "flat",
            Length = length,
            Clearance = clearance,
            NavGap = navGap,
            PrefabExists = prefabExists,
        });

    /// <summary>
    /// Solves <paramref name="kitId"/> on the configured <paramref name="scenario"/> (supporting custom <c>GroundAtUV</c>,
    /// weathered ruin mode, asymmetric bank drops for <c>nearEndHasStairs</c>/<c>farEndHasStairs</c>, sloped/cross-sloped
    /// terrain, diagonal <c>CrossingYawDegrees</c>, and navigation fairways) and runs full structural + contract checks.
    /// </summary>
    public static ValidationReport Validate(string kitId, ValidationScenario scenario)
    {
        if (scenario == null)
            return Fail(kitId ?? "", "custom", "scenario is required");
        string scenarioName = string.IsNullOrWhiteSpace(scenario.Name) ? "custom" : scenario.Name.Trim();
        float length = scenario.Length;
        float clearance = scenario.Clearance;
        float navGap = scenario.NavGap;

        if (string.IsNullOrWhiteSpace(kitId))
            return Fail(kitId ?? "", scenarioName, "kitId is required");
        if (!IsFinite(length) || length < ParametricBridgeKits.MinSpanMeters || length > ParametricBridgeKits.MaxSpanMeters)
            return Fail(kitId, scenarioName, FormattableString.Invariant($"length {length} outside [{ParametricBridgeKits.MinSpanMeters:F0}, {ParametricBridgeKits.MaxSpanMeters:F0}] m"));
        if (!IsFinite(clearance) || clearance < 0f || clearance > 60f)
            return Fail(kitId, scenarioName, $"invalid clearance {clearance}");
        if (!IsFinite(navGap) || navGap < 0f || navGap >= length)
            return Fail(kitId, scenarioName, $"invalid navGap {navGap}");
        float underDeckGap = scenario.UnderDeckPierGap;
        if (!IsFinite(underDeckGap) || underDeckGap < 0f || underDeckGap >= length)
            return Fail(kitId, scenarioName, $"invalid underDeckPierGap {underDeckGap}");
        if (scenario.ShipWayCentre.HasValue && (!IsFinite(scenario.ShipWayCentre.Value) || scenario.ShipWayCentre.Value < 0f || scenario.ShipWayCentre.Value > length))
            return Fail(kitId, scenarioName, $"invalid shipWayCentre {scenario.ShipWayCentre.Value}");
        if (!IsFinite(scenario.CrossingYawDegrees) || !IsFinite(scenario.NearBankDrop) || !IsFinite(scenario.FarBankDrop)
            || !IsFinite(scenario.FloorSlopeDelta) || !IsFinite(scenario.CrossSlopePerMeter))
            return Fail(kitId, scenarioName, "scenario contains non-finite terrain parameters");

        if (!ParametricBridgeKits.TryGetKit(kitId, out ParametricBridgeKits.RegisteredKit? customKit) || customKit == null)
            return Fail(kitId, scenarioName, $"kit '{kitId}' not found (run road_bridge_kits to list loaded kits)");

        bool isViaduct = customKit.IsViaduct;
        string resolvedId = customKit.Id;
        Heightmap.Biome testBiome = PickFirstBiome(customKit.Biomes);

        // Crossing frame: CrossingYawDegrees = 0 runs along +X from (-half, 0) to (+half, 0);
        // non-zero angles cut diagonally across the 1 m integer heightmap lattice.
        float half = length * 0.5f;
        float rad = scenario.CrossingYawDegrees * Mathf.Deg2Rad;
        Vector2 dir = new(Mathf.Cos(rad), Mathf.Sin(rad));
        Vector2 right = new(dir.y, -dir.x);
        Vector2 from = -dir * half;
        Vector2 to = dir * half;

        bool isUnderDeck = navGap <= 0f && underDeckGap > 0f;
        float water = RoadWater.Surface;
        float minDeck = BridgeLayout.MinDeck(water);
        float deckH = isViaduct || isUnderDeck ? Mathf.Max(minDeck, water + clearance) : minDeck;
        float bedH = deckH - clearance;
        float nearBankH = deckH - scenario.NearBankDrop;
        float farBankH = deckH - scenario.FarBankDrop;

        float SyntheticVertex(int x, int z)
        {
            Vector2 rel = new(x - from.x, z - from.y);
            float u = Vector2.Dot(rel, dir);
            float v = Vector2.Dot(rel, right);
            if (scenario.GroundAtUV != null)
                return scenario.GroundAtUV(u, v);

            float cross = scenario.CrossSlopePerMeter != 0f
                ? Mathf.Clamp(v * scenario.CrossSlopePerMeter, -3f, 3f)
                : 0f;
            if (u <= 0f) return nearBankH + cross;
            if (u >= length) return farBankH + cross;
            float t = u / length;
            float bankEdge = Mathf.Lerp(nearBankH, farBankH, t);
            float distFromEdge = Mathf.Min(u, length - u);
            float ramp = Mathf.Clamp01(distFromEdge / 4f);
            float localBed = bedH - scenario.FloorSlopeDelta * (t - 0.5f);
            return Mathf.Lerp(bankEdge, localBed, ramp) + cross;
        }
        Func<Vector2, float> groundAt = p => BuriedPieces.MeshHeight(p.x, p.y, SyntheticVertex);

        float lowestBed = bedH;
        if (scenario.GroundAtUV != null || scenario.FloorSlopeDelta != 0f || scenario.CrossSlopePerMeter != 0f)
        {
            float sampleLow = float.PositiveInfinity;
            int steps = Mathf.Max(8, Mathf.CeilToInt(length * 0.5f));
            for (int i = 0; i <= steps; i++)
            {
                float g = groundAt(from + dir * (length * i / steps));
                if (!float.IsNaN(g) && g < sampleLow) sampleLow = g;
            }
            if (!float.IsPositiveInfinity(sampleLow)) lowestBed = sampleLow;
        }

        var crossing = RoadCrossing.Between(from, to, lowestBed, new Vector2(0f, 0f), length, CrossingKind.Bridge);
        crossing.WaterLevel = water;
        crossing.ValleyJump = isViaduct && navGap <= 0f && !isUnderDeck;

        float builtLength = BridgeLayout.BuiltLength(crossing.Width);
        float shipWayCentre = scenario.ShipWayCentre ?? (builtLength * 0.5f);
        BridgeLayout.ShipWay? shipWay = navGap > 0f
            ? new BridgeLayout.ShipWay(shipWayCentre, navGap, navGap)
            : (isUnderDeck ? new BridgeLayout.ShipWay(shipWayCentre, deckWidth: 0f, pierWidth: underDeckGap) : null);

        Func<string, bool>? checkPrefab = scenario.PrefabExists ?? ParametricBridgeKits.LivePrefabChecker();

        List<StructurePiece> pieces = ParametricBridgeKits.SolveOnGround(
            customKit, crossing, seed: scenario.Seed, deckH, testBiome, groundAt, SyntheticVertex, shipWay,
            weathered: scenario.Weathered, openGap: navGap > 0f || isUnderDeck, out string? solveErr, out ParametricBridgeKits.BridgeKitContext builtCtx,
            prefabExists: checkPrefab, runBuriedOmit: false);
        if (solveErr != null || pieces.Count == 0)
            return Fail(resolvedId, scenarioName, solveErr ?? "solver returned 0 pieces");

        bool hasFitGate = HasFitGate(customKit);
        bool fitAccepted = !hasFitGate || ParametricBridgeKits.TryEvaluateKitFit(customKit, builtCtx);

        int rawPieceCount = pieces.Count;

        // Verify all prefabs exist (when a checker is available) and all coordinates are finite.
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

        // Run single-owner BuriedPieces.Omit + SupportGraph validation on the synthetic ground (with any emitted rock mounds lifting the grounding surface).
        // As a live solve leaves buried pieces out and the support check reads what stays (ParametricBridgeKits.OmitBuried,
        // ParametricBridgeKits.EvaluatePiecesSupport).
        Func<int, int, float> effectiveVertices = ParametricBridgeKits.WithMoundSurface(SyntheticVertex, pieces);
        List<StructurePiece> omitted = ParametricBridgeKits.OmitBuried(pieces, SyntheticVertex);
        List<ViaductSupport.Held> held = ParametricBridgeKits.EvaluatePiecesSupport(pieces, SyntheticVertex);

        void ToLocalUV(Vector3 pos, out float u, out float v)
        {
            Vector2 rel = new(pos.x - from.x, pos.z - from.y);
            u = Vector2.Dot(rel, dir);
            v = Vector2.Dot(rel, right);
        }

        // Mound telemetry: count mounds and check whether they actually raised the grounding surface under any pier/piece.
        int moundCount = 0;
        bool moundLiftedSurface = false;
        for (int i = 0; i < pieces.Count; i++)
        {
            if (!ParametricBridgeKits.IsNotMound(pieces[i]))
                moundCount++;
        }
        if (moundCount > 0)
        {
            for (int i = 0; i < pieces.Count && !moundLiftedSurface; i++)
            {
                StructurePiece p = pieces[i];
                if (!ParametricBridgeKits.IsNotMound(p)) continue;
                int vx = Mathf.RoundToInt(p.Position.x);
                int vz = Mathf.RoundToInt(p.Position.z);
                for (int dx = -1; dx <= 1 && !moundLiftedSurface; dx++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        float baseG = SyntheticVertex(vx + dx, vz + dz);
                        float effG = effectiveVertices(vx + dx, vz + dz);
                        if (!float.IsNaN(baseG) && !float.IsNaN(effG) && effG > baseG + 0.05f)
                        {
                            moundLiftedSurface = true;
                            break;
                        }
                    }
                }
            }
        }

        // SupportGraph verdicts + bridge-local (u, v, y) diagnostics.
        int failing = 0, unjudged = 0;
        float minShare = float.PositiveInfinity;
        string weakestPrefab = "";
        float weakestU = 0f, weakestV = 0f, weakestY = 0f;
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
                        $"{h.Piece.Prefab} [{h.Piece.Kind}] at u={u:F1}, v={v:F1}, y={h.Piece.Position.y:F1} reason=through-unread (touches unmeasured neighbour)"));
                }
                continue;
            }
            if (h.Share < minShare)
            {
                minShare = h.Share;
                weakestPrefab = h.Piece.Prefab;
                weakestU = u;
                weakestV = v;
                weakestY = h.Piece.Position.y;
            }
            if (h.Falls)
            {
                failing++;
                if (failingLines.Count < 12)
                {
                    string reason = h.Support <= 0.01f ? "ungrounded" : "support-fell";
                    failingLines.Add(FormattableString.Invariant(
                        $"{h.Piece.Prefab} [{h.Piece.Kind}] at u={u:F1}, v={v:F1}, y={h.Piece.Position.y:F1} (world {h.Piece.Position.x:F1}, {h.Piece.Position.y:F1}, {h.Piece.Position.z:F1}) reason={reason} support={h.Support:F1}/{h.Min:F0} (share={h.Share:F2})"));
                }
            }
        }

        // Explicit unmeasured piece accounting (never hide unmeasured pieces behind unjudged=0).
        int unmeasuredCount = 0;
        int unmeasuredStructuralCount = 0;
        var unmeasuredCountsByPrefab = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var unmeasuredStructuralByPrefab = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Contract checks across all surviving non-mound pieces.
        int navGapIntrusions = 0;
        int outOfSpanBounds = 0;
        int outOfSpanWarnCount = 0;
        int protrudingEndFails = 0;
        int invertedRoofs = 0;
        int deckLipWarnings = 0;
        int endWidthWarnings = 0;
        bool hasShipChannel = shipWay.HasValue;
        float channelCentre = shipWay?.Centre ?? shipWayCentre;
        Ships.Band[] shipBands = Ships.RiverShip.Bands;
        int spanWarnLines = 0;
        int lipWarnLines = 0;
        int widthWarnLines = 0;

        float actualNearBankY = groundAt(from);
        float actualFarBankY = groundAt(from + dir * builtLength);
        bool nearHasStairs = IsFinite(actualNearBankY) && !StairLayout.Walkable(deckH, actualNearBankY);
        bool farHasStairs = IsFinite(actualFarBankY) && !StairLayout.Walkable(deckH, actualFarBankY);
        bool hasInteriorStairs = false;
        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece sp = pieces[i];
            if (!ParametricBridgeKits.IsNotMound(sp)) continue;
            if (sp.Prefab.IndexOf("stair", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ToLocalUV(sp.Position, out float su, out _);
                if (su >= -0.01f && su <= builtLength + 0.01f)
                {
                    hasInteriorStairs = true;
                    break;
                }
            }
        }

        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece p = pieces[i];
            if (!ParametricBridgeKits.IsNotMound(p)) continue;

            ToLocalUV(p.Position, out float u, out float v);

            if (!measuredPieces.Contains(p))
            {
                unmeasuredCount++;
                unmeasuredCountsByPrefab[p.Prefab] = unmeasuredCountsByPrefab.TryGetValue(p.Prefab, out int c) ? c + 1 : 1;
                // A staircase's piece the game gives no support material is not read, as every kit's end stairs are not: no
                // unverified structure (StairSupport's reading of them).
                if (IsStructuralKind(p.Kind) && !IsUnreadStair(p.Prefab))
                {
                    unmeasuredStructuralCount++;
                    unmeasuredStructuralByPrefab[p.Prefab] = unmeasuredStructuralByPrefab.TryGetValue(p.Prefab, out int sc) ? sc + 1 : 1;
                }
            }

            // 1. 3D ship navigation clearance check against Ships.RiverShip.Bands (hull, mast, yardarm, masthead)
            //    using each piece's real measured collider box transformed into bridge-local (u, y).
            //    Pieces wholly above Ships.RiverShip.Top (11.0 m over water) cleanly clear all bands (high-arch over-ship bridges).
            if (hasShipChannel)
            {
                ParametricBridgeKits.ComputePieceUYBounds(p, u, dir, out float minU, out float maxU, out float bottomY, out float topY);
                float relBot = bottomY - water;
                float relTop = topY - water;

                if (ParametricBridgeKits.FindShipBandIntrusion(minU, maxU, relBot, relTop, channelCentre, out int bandIdx, out float bandLo, out float bandHi))
                {
                    Ships.Band band = shipBands[bandIdx];
                    navGapIntrusions++;
                    if (failingLines.Count < 16)
                    {
                        string bandName = ShipBandName(bandIdx, band);
                        string reasonTag = isUnderDeck ? "underdeck-pier-intrusion" : "nav-gap-intrusion";
                        failingLines.Add(FormattableString.Invariant(
                            $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason={reasonTag} ({bandName} {band.Bottom:F0}..{band.Top:F0}m, clear u={bandLo:F1}..{bandHi:F1}, piece u={minU:F1}..{maxU:F1} h={relBot:F1}..{relTop:F1}m)"));
                    }
                }
            }

            // 2. Protruding end-piece guard & span bounds check.
            //    Structural/deck/parapet pieces protruding > 0.5 m past [0, builtLength] on viaducts or stair ends
            //    overhang angled approach roads / StructureEnds stairs -> FAIL.
            //    Non-structural flair (or level non-viaduct bridge pieces past SpanBoundsMargin) -> WARN.
            bool isStructuralOrParapet = IsStructuralKind(p.Kind) || p.Railing;
            bool pastNearFail = u < -EndProtrusionFailMargin && (isViaduct || nearHasStairs);
            bool pastFarFail = u > builtLength + EndProtrusionFailMargin && (isViaduct || farHasStairs);
            if (isStructuralOrParapet && (pastNearFail || pastFarFail))
            {
                protrudingEndFails++;
                outOfSpanBounds++;
                if (failingLines.Count < 16)
                {
                    string endTag = pastNearFail ? "near" : "far";
                    string why = isViaduct ? "viaduct" : "stair-end";
                    failingLines.Add(FormattableString.Invariant(
                        $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason=protruding-end-piece ({endTag} {why}; outside [-{EndProtrusionFailMargin:F1}, {builtLength + EndProtrusionFailMargin:F1}]; approach roads & stairs belong to StructureEnds)"));
                }
            }
            else if (u < -SpanBoundsMargin || u > builtLength + SpanBoundsMargin)
            {
                outOfSpanBounds++;
                outOfSpanWarnCount++;
                if (spanWarnLines < 3)
                {
                    spanWarnLines++;
                    warnings.Add(FormattableString.Invariant(
                        $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason=out-of-span-bounds (outside [0, {builtLength:F1}]; approach stairs belong to StructureEnds)"));
                }
            }

            // 3. Walk-surface height alignment check on deck-role pieces.
            //    On flat bridges, every deck slab must match deckH; on arched/ramped bridges with interior stairs,
            //    bank entry tiles (within 2.5 m of either end) are still checked strictly against deckH.
            if ((p.Kind == StructurePieceKind.Deck || p.Kind == StructurePieceKind.ViaductDeck)
                && (!hasInteriorStairs || u <= 2.5f || u >= builtLength - 2.5f)
                && BuriedPieces.BoundsOf(p.Prefab, out _, out Vector3 bMax))
            {
                float topY = p.Position.y + bMax.y;
                float lip = Mathf.Abs(topY - deckH);
                // A lip a walker cannot step (StairLayout.Walkable, the 0.2 m step) between the slab and the deck's walk.
                if (!StairLayout.Walkable(topY, deckH))
                {
                    deckLipWarnings++;
                    if (lipWarnLines < 3)
                    {
                        lipWarnLines++;
                        warnings.Add(FormattableString.Invariant(
                            $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason=surface-lip (top={topY:F2} vs deckH={deckH:F2}, lip={lip:F2}m over a {StairLayout.StepUp:F1} m step; thick slabs with maxY=+0.5 belong at y=deckH-0.5)"));
                    }
                }
            }

            // 4. Pitched roof orientation check: Valheim pitched roof panels slope UP toward local -Z.
            //    An off-center panel (|v| >= 0.4 m) whose upslope points outward away from centerline forms an inverted V-trough -> FAIL.
            if (Mathf.Abs(v) >= 0.4f && IsPitchedRoofPrefab(p.Prefab))
            {
                Vector2 upslopeWorld = -StairLayout.Forward(p.YawDegrees);
                float upslopeV = Vector2.Dot(upslopeWorld, right);
                float inwardV = v > 0f ? -1f : 1f;
                if (upslopeV * inwardV < -0.5f)
                {
                    invertedRoofs++;
                    if (failingLines.Count < 16)
                    {
                        failingLines.Add(FormattableString.Invariant(
                            $"Inverted roof slope on {p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} faces outward instead of peaking toward centerline (use localYaw=-90 on v<0, localYaw=+90 on v>0)"));
                    }
                }
            }

            // 5. End-width envelope check: StructureEnds stairs & roads are 4 m wide (v = -2..+2).
            //    Deck or pier pieces extending past |v| > 2.6 m within 2 m of a viaduct or stair end jut into angled approach roads -> WARN.
            bool nearEndBand = u <= 2.01f && (isViaduct || nearHasStairs);
            bool farEndBand = u >= builtLength - 2.01f && (isViaduct || farHasStairs);
            bool isDeckOrPier = p.Kind is StructurePieceKind.Deck or StructurePieceKind.ViaductDeck or StructurePieceKind.Post or StructurePieceKind.ViaductPier;
            if (isDeckOrPier && (nearEndBand || farEndBand))
            {
                float maxAbsV = ComputePieceMaxAbsV(p, v, right);
                if (maxAbsV > EndWidthEnvelopeWarn)
                {
                    endWidthWarnings++;
                    if (widthWarnLines < 3)
                    {
                        widthWarnLines++;
                        warnings.Add(FormattableString.Invariant(
                            $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason=end-width-envelope (outer |v|={maxAbsV:F2}m > {EndWidthEnvelopeWarn:F1}m near span end; keep deck/pier pieces inside the 4 m roadway/stair envelope |v|<=2.0..2.25m)"));
                    }
                }
            }
        }

        // 6. A walker's headroom over the deck (HeadroomOver across WalkwayCorridorHalfWidth) on every kit, and the
        //    stair seams whenever interior stairs are present: each a failure.
        CheckWalkwayContinuityAndHeadroom(
            pieces, builtLength, from, dir, right, hasInteriorStairs, failingLines,
            out int stairSeamFails, out int headroomFails);

        string[] unmeasuredPrefabs = unmeasuredCountsByPrefab.Keys
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (unmeasuredStructuralCount > 0)
        {
            string breakdown = string.Join(", ", unmeasuredStructuralByPrefab
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}x{kv.Value}"));
            warnings.Add(
                $"{unmeasuredStructuralCount} structural piece(s) are UNMEASURED by SupportGraph ({breakdown}); stability is unverified for these prefabs (check ParametricBridgeKits.IsPrefabMeasured).");
        }

        if (outOfSpanWarnCount > spanWarnLines)
            warnings.Add($"... and {outOfSpanWarnCount - spanWarnLines} more out-of-span-bounds piece(s).");
        if (deckLipWarnings > lipWarnLines)
            warnings.Add($"... and {deckLipWarnings - lipWarnLines} more surface-lip piece(s).");
        if (endWidthWarnings > widthWarnLines)
            warnings.Add($"... and {endWidthWarnings - widthWarnLines} more end-width-envelope piece(s).");

        int pieceBudgetWarnThreshold = Mathf.FloorToInt(ParametricBridgeKits.MaxCustomPieces * PieceBudgetWarnFraction);
        if (rawPieceCount > pieceBudgetWarnThreshold)
        {
            float pct = 100f * rawPieceCount / ParametricBridgeKits.MaxCustomPieces;
            warnings.Add(FormattableString.Invariant(
                $"Piece budget high: {rawPieceCount}/{ParametricBridgeKits.MaxCustomPieces} ({pct:F0}% > {PieceBudgetWarnFraction * 100f:F0}% of MaxCustomPieces cap; {pieces.Count} after buried omission)."));
        }

        float reportedMinShare = float.IsPositiveInfinity(minShare) ? float.NaN : minShare;
        if (!float.IsNaN(reportedMinShare) && reportedMinShare >= 1f && reportedMinShare < LowSupportMarginWarn)
        {
            warnings.Add(FormattableString.Invariant(
                $"Low support margin {reportedMinShare:F2}x (< {LowSupportMarginWarn:F2}x on {weakestPrefab} at u={weakestU:F1}, v={weakestV:F1}, y={weakestY:F1}); diagonal crossingYaw heightmap sampling can shave ~5-10% off marginal EvaluateSupport scores."));
        }

        bool passed = pieces.Count > 0 && failing == 0 && navGapIntrusions == 0 && protrudingEndFails == 0 && invertedRoofs == 0
            && stairSeamFails == 0 && headroomFails == 0;
        string? errMsg = null;
        if (!passed)
        {
            var errParts = new List<string>();
            if (failing > 0) errParts.Add($"{failing} piece(s) fail Valheim support");
            if (navGapIntrusions > 0) errParts.Add($"{navGapIntrusions} piece(s) intrude into navigation fairway");
            if (protrudingEndFails > 0) errParts.Add($"{protrudingEndFails} structural/parapet piece(s) protrude past span end");
            if (invertedRoofs > 0) errParts.Add($"{invertedRoofs} pitched roof panel(s) face outward (inverted V-trough)");
            if (stairSeamFails > 0) errParts.Add($"{stairSeamFails} stair seam(s) jump more than a walker's step");
            if (headroomFails > 0) errParts.Add($"{headroomFails} piece(s) stand in a walker's headroom over the deck");
            errMsg = string.Join("; ", errParts);
        }

        string status = !passed ? "FAIL" : (warnings.Count > 0 ? "PASS (WARN)" : "PASS");
        string marginText = float.IsNaN(reportedMinShare)
            ? "unmeasured (no prefabs in BuriedPieces support table)"
            : FormattableString.Invariant($"{reportedMinShare:F2}x min ({weakestPrefab})");
        string moundText = moundCount > 0
            ? $" | mounds={moundCount} (lifted={(moundLiftedSurface ? "yes" : "no")})"
            : "";
        string unmeasText = unmeasuredCount > 0
            ? $" unmeasured={unmeasuredCount}({string.Join(",", unmeasuredPrefabs.Take(4))}{(unmeasuredPrefabs.Length > 4 ? ",..." : "")})"
            : " unmeasured=0";
        string extrasText = (scenario.Weathered ? " weathered" : "")
            + (isUnderDeck ? FormattableString.Invariant($" underDeckPierGap={underDeckGap:F1}m") : "")
            + (scenario.ShipWayCentre.HasValue ? FormattableString.Invariant($" shipCentre={shipWayCentre:F1}m") : "")
            + (Mathf.Abs(scenario.CrossingYawDegrees) > 0.01f ? FormattableString.Invariant($" yaw={scenario.CrossingYawDegrees:F0}deg") : "")
            + (scenario.NearBankDrop > 0.01f || scenario.FarBankDrop > 0.01f ? FormattableString.Invariant($" bankDrop={scenario.NearBankDrop:F1}/{scenario.FarBankDrop:F1}m") : "");

        var summary = new List<string>
        {
            FormattableString.Invariant(
                $"{status}: {resolvedId} ({scenarioName}) length={length:F0}m clearance={clearance:F1}m navGap={navGap:F0}m{extrasText} | pieces={pieces.Count} (buriedOmitted={omitted.Count}) | measured={held.Count}{unmeasText} failing={failing} unjudged={unjudged} navIntr={navGapIntrusions}{moundText} | minSupport={marginText}")
        };
        for (int i = 0; i < failingLines.Count; i++)
            summary.Add("  FAIL: " + failingLines[i]);
        int totalFails = failing + navGapIntrusions + protrudingEndFails + invertedRoofs + stairSeamFails + headroomFails;
        if (totalFails > failingLines.Count)
            summary.Add($"  ... and {totalFails - failingLines.Count} more failing piece(s)");
        for (int i = 0; i < warnings.Count; i++)
            summary.Add("  WARN: " + warnings[i]);

        return new ValidationReport(
            resolvedId, scenarioName, passed, errMsg,
            pieces.Count, omitted.Count, held.Count,
            unmeasuredCount, unmeasuredStructuralCount, unmeasuredPrefabs,
            moundCount, moundLiftedSurface,
            failing, unjudged,
            navGapIntrusions, outOfSpanBounds, deckLipWarnings,
            reportedMinShare, weakestPrefab,
            failingLines, warnings, summary,
            protrudingEndFails, invertedRoofs,
            stairSeamFails, headroomFails,
            hasFitGate, fitAccepted);
    }

    /// <summary>
    /// Builds a named validation profile (<c>flat</c>, <c>sloped</c>, <c>ruin</c>, <c>stairs</c>, <c>short_stairs</c>, <c>diagonal</c>,
    /// <c>navgap</c>, <c>offcenter</c>, <c>underdeck</c>, <c>deep</c>, or <c>maxspan</c>) adapted to the kit's declared span, clearance, and pier-height limits.
    /// </summary>
    public static bool TryBuildProfileScenario(
        string kitId,
        string profileName,
        out ValidationScenario scenario,
        out string? error,
        float? overrideLength = null,
        float? overrideClearance = null,
        float? overrideNavGap = null,
        Func<string, bool>? prefabExists = null)
    {
        scenario = new ValidationScenario();
        error = null;
        if (string.IsNullOrWhiteSpace(profileName))
        {
            error = "profile name is required (flat|sloped|ruin|stairs|short_stairs|diagonal|navgap|offcenter|underdeck|deep|maxspan)";
            return false;
        }

        KitSummary? summary = ListAllKits().FirstOrDefault(k => string.Equals(k.Id, kitId?.Trim(), StringComparison.OrdinalIgnoreCase));
        bool isViaduct = summary?.IsViaduct ?? false;
        float minSpan = summary?.MinSpan ?? ParametricBridgeKits.MinSpanMeters;
        float maxSpan = summary?.MaxSpan ?? ParametricBridgeKits.MaxSpanMeters;
        float minClr = summary?.MinClearance ?? 0f;
        float maxPier = summary?.MaxPierHeight ?? ParametricBridgeKits.WoodPierCeiling;

        float ClampSpan(float target) => Mathf.Clamp(target, minSpan, maxSpan);
        float ClampClr(float target)
        {
            float hi = Mathf.Max(minClr, maxPier - 2f);
            return Mathf.Clamp(target, minClr, hi);
        }

        string p = profileName.Trim().ToLowerInvariant();
        switch (p)
        {
            case "flat":
                scenario = new ValidationScenario
                {
                    Name = "flat",
                    Length = overrideLength ?? ClampSpan(36f),
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 12f : 6f),
                    NavGap = overrideNavGap ?? 0f,
                    PrefabExists = prefabExists,
                };
                return true;

            case "sloped":
                scenario = new ValidationScenario
                {
                    Name = "sloped",
                    Length = overrideLength ?? ClampSpan(44f),
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 14f : 7f),
                    NavGap = overrideNavGap ?? 0f,
                    FloorSlopeDelta = 4f,
                    CrossSlopePerMeter = 0.25f,
                    PrefabExists = prefabExists,
                };
                return true;

            case "ruin":
                scenario = new ValidationScenario
                {
                    Name = "ruin",
                    Length = overrideLength ?? ClampSpan(36f),
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 12f : 6f),
                    NavGap = overrideNavGap ?? 0f,
                    Weathered = true,
                    PrefabExists = prefabExists,
                };
                return true;

            case "stairs":
                scenario = new ValidationScenario
                {
                    Name = "stairs",
                    Length = overrideLength ?? ClampSpan(36f),
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 12f : 6f),
                    NavGap = overrideNavGap ?? 0f,
                    NearBankDrop = DefaultStairBankDrop,
                    FarBankDrop = 0f,
                    PrefabExists = prefabExists,
                };
                return true;

            case "short_stairs":
                scenario = new ValidationScenario
                {
                    Name = "short_stairs",
                    Length = overrideLength ?? ClampSpan(10f),
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 12f : 5f),
                    NavGap = overrideNavGap ?? 0f,
                    NearBankDrop = DefaultStairBankDrop,
                    FarBankDrop = DefaultStairBankDrop,
                    PrefabExists = prefabExists,
                };
                return true;

            case "diagonal":
                scenario = new ValidationScenario
                {
                    Name = "diagonal",
                    Length = overrideLength ?? ClampSpan(36f),
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 12f : 6f),
                    NavGap = overrideNavGap ?? 0f,
                    CrossingYawDegrees = DefaultDiagonalYawDegrees,
                    PrefabExists = prefabExists,
                };
                return true;

            case "navgap":
                float navLen = overrideLength ?? ClampSpan(52f);
                float defaultGap = Mathf.Min(14f, Mathf.Max(Ships.NarrowestWay, navLen * 0.25f));
                scenario = new ValidationScenario
                {
                    Name = "navgap",
                    Length = navLen,
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 12f : 6f),
                    NavGap = overrideNavGap ?? defaultGap,
                    PrefabExists = prefabExists,
                };
                return true;

            case "offcenter":
                float offLen = overrideLength ?? ClampSpan(52f);
                float offCentre = Mathf.Abs(offLen - 52f) < 0.01f
                    ? 16f
                    : Mathf.Clamp(Mathf.Round(offLen * (16f / 52f)), 10f, offLen - 10f);
                float defaultOffGap = Mathf.Min(14f, Mathf.Max(Ships.NarrowestWay, offLen * 0.25f));
                float offClr = overrideClearance ?? ClampClr(isViaduct ? 12f : 5.5f);
                float offWater = RoadWater.Surface;
                float offDeckH = isViaduct ? Mathf.Max(BridgeLayout.MinDeck(offWater), offWater + offClr) : BridgeLayout.MinDeck(offWater);
                float deepBed = overrideClearance.HasValue && !isViaduct ? offDeckH - offClr : offWater - 5f;
                float shoalBed = offWater - 0.5f;
                float deepStart = Mathf.Max(4f, offCentre - 10f);
                float deepEnd = Mathf.Min(offLen - 6f, offCentre + 10f);
                float shoalStart = Mathf.Min(offLen - 4f, deepEnd + 2f);
                float farRampStart = Mathf.Max(shoalStart, offLen - 2f);
                scenario = new ValidationScenario
                {
                    Name = "offcenter",
                    Length = offLen,
                    Clearance = offClr,
                    NavGap = overrideNavGap ?? defaultOffGap,
                    ShipWayCentre = offCentre,
                    GroundAtUV = (u, _) =>
                    {
                        if (u <= 0f || u >= offLen) return offDeckH;
                        if (u < deepStart) return Mathf.Lerp(offDeckH, deepBed, u / deepStart);
                        if (u <= deepEnd) return deepBed;
                        if (u < shoalStart) return Mathf.Lerp(deepBed, shoalBed, (u - deepEnd) / (shoalStart - deepEnd));
                        if (u <= farRampStart) return shoalBed;
                        return Mathf.Lerp(shoalBed, offDeckH, (u - farRampStart) / (offLen - farRampStart));
                    },
                    PrefabExists = prefabExists,
                };
                return true;

            case "underdeck":
                float underLen = overrideLength ?? ClampSpan(52f);
                float defaultPierGap = Mathf.Min(Ships.NarrowestWay, Mathf.Max(6f, underLen * 0.25f));
                scenario = new ValidationScenario
                {
                    Name = "underdeck",
                    Length = underLen,
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 14f : 13f),
                    NavGap = 0f,
                    UnderDeckPierGap = overrideNavGap ?? defaultPierGap,
                    PrefabExists = prefabExists,
                };
                return true;

            case "deep":
                float deepTarget = isViaduct && maxPier >= 31f
                    ? 29f
                    : Mathf.Max(minClr, Mathf.Min(29f, maxPier - 2f));
                scenario = new ValidationScenario
                {
                    Name = "deep",
                    Length = overrideLength ?? ClampSpan(56f),
                    Clearance = overrideClearance ?? Mathf.Clamp(deepTarget, minClr, maxPier),
                    NavGap = overrideNavGap ?? 0f,
                    PrefabExists = prefabExists,
                };
                return true;

            case "maxspan":
                float maxSpanLen = overrideLength ?? ClampSpan(Mathf.Min(maxSpan, 120f));
                float maxSpanGap = overrideNavGap ?? (!isViaduct && maxSpanLen >= 20f
                    ? Mathf.Min(14f, Mathf.Max(Ships.NarrowestWay, maxSpanLen * 0.25f))
                    : 0f);
                scenario = new ValidationScenario
                {
                    Name = "maxspan",
                    Length = maxSpanLen,
                    Clearance = overrideClearance ?? ClampClr(isViaduct ? 12f : 6f),
                    NavGap = maxSpanGap,
                    PrefabExists = prefabExists,
                };
                return true;

            default:
                error = $"unknown profile '{profileName}' (expected flat|sloped|ruin|stairs|short_stairs|diagonal|navgap|offcenter|underdeck|deep|maxspan)";
                return false;
        }
    }

    /// <summary>
    /// Runs a multi-scenario validation suite across <c>flat</c>, <c>sloped</c>, <c>ruin</c>, <c>stairs</c>, <c>short_stairs</c>,
    /// <c>diagonal</c>, <c>navgap</c>, <c>offcenter</c>, (for high bridges/viaducts) <c>underdeck</c>, <c>deep</c>, and
    /// <c>maxspan</c> profiles, returning a compact PASS/WARN/FAIL table (including piece-cap % and kit fit
    /// accept/decline status; note that <see cref="ValidateSuite"/> exercises every profile directly regardless of a declined fit).
    /// </summary>
    public static SuiteReport ValidateSuite(string kitId, Func<string, bool>? prefabExists = null)
    {
        if (string.IsNullOrWhiteSpace(kitId) || !ParametricBridgeKits.TryGetKit(kitId, out ParametricBridgeKits.RegisteredKit? customKit) || customKit == null)
        {
            ValidationReport miss = Fail(kitId ?? "", "suite", $"kit '{kitId}' not found (run road_bridge_kits to list loaded kits)");
            return new SuiteReport(kitId ?? "", allPassed: false, 0, 0, 1, new[] { miss }, miss.SummaryLines);
        }

        string resolvedId = customKit.Id;
        bool isViaduct = customKit.IsViaduct;
        float maxSpan = customKit.MaxSpan;
        float maxPier = customKit.MaxPierHeight;
        bool skipNavGap = maxSpan < 20f;

        var profileNames = new List<string> { "flat", "sloped", "ruin", "stairs", "short_stairs", "diagonal" };
        if (!skipNavGap)
        {
            profileNames.Add("navgap");
            profileNames.Add("offcenter");
        }
        if (!skipNavGap && (isViaduct || maxPier >= 20f)) profileNames.Add("underdeck");
        profileNames.Add("deep");
        profileNames.Add("maxspan");

        var reports = new List<ValidationReport>(profileNames.Count);
        int passed = 0, warned = 0, failed = 0;

        for (int i = 0; i < profileNames.Count; i++)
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
            "  Scenario     | Result | Pieces (%Cap) | Buried | Unmeas | Mounds | MinShare | Fit     | Notes"
        };

        for (int i = 0; i < reports.Count; i++)
        {
            ValidationReport r = reports[i];
            string res = !r.Passed ? "FAIL" : (r.Warnings.Count > 0 ? "WARN" : "PASS");
            int rawPcs = r.PieceCount + r.BuriedOmittedCount;
            int capPct = Mathf.RoundToInt(100f * rawPcs / ParametricBridgeKits.MaxCustomPieces);
            string pcsCol = FormattableString.Invariant($"{r.PieceCount,5} ({capPct,3}%)");
            string share = float.IsNaN(r.MinSupportShare)
                ? "  n/a "
                : FormattableString.Invariant($"{r.MinSupportShare,5:F2}x");
            string fitCol = !r.HasFitGate
                ? "   -   "
                : (r.FitAccepted ? " accept" : "decline");
            string note = !r.Passed
                ? (r.Error ?? "failed")
                : (r.Warnings.Count > 0
                    ? $"{r.Warnings.Count} warning(s): {r.Warnings[0]}"
                    : (r.MoundCount > 0 ? $"mounds={r.MoundCount} lifted={(r.MoundLiftedSurface ? "yes" : "no")}" : "ok"));
            table.Add(FormattableString.Invariant(
                $"  {r.ScenarioName,-12} | {res,-6} | {pcsCol,13} | {r.BuriedOmittedCount,6} | {r.UnmeasuredCount,6} | {r.MoundCount,6} | {share,8} | {fitCol,7} | {note}"));
        }

        if (HasFitGate(customKit))
            table.Add("  Note: ValidateSuite exercises all profiles directly regardless of a declined kit fit.");

        return new SuiteReport(resolvedId, allPassed, passed, warned, failed, reports, table);
    }

    /// <summary>Solves a specific custom parametric kit on an arbitrary world crossing (used by <c>road_bridge_preview</c>).</summary>
    internal static bool TrySolveForPreview(
        string? kitId,
        RoadCrossing? crossing,
        WorldGenerator? world,
        RoadRules rules,
        float deckH,
        out List<StructurePiece> pieces,
        out string? error)
    {
        pieces = new List<StructurePiece>();
        error = null;
        if (string.IsNullOrWhiteSpace(kitId) || crossing == null || world == null || !IsFinite(deckH))
        {
            error = "invalid preview arguments";
            return false;
        }
        if (ParametricBridgeKits.TryGetKit(kitId, out ParametricBridgeKits.RegisteredKit? customKit) && customKit != null)
        {
            pieces = ParametricBridgeKits.SolveSpecific(customKit, crossing, world, world.GetSeed(), weathered: false, openGap: false, rules, out error, overrideDeckHeight: deckH);
            return error == null && pieces.Count > 0;
        }
        error = $"kit '{kitId}' not found";
        return false;
    }

    private readonly struct StairStepInfo
    {
        public readonly StructurePiece Piece;
        public readonly float U, V, Y;
        public readonly bool ClimbsPlusU;
        public StairStepInfo(StructurePiece piece, float u, float v, float y, bool climbsPlusU)
        {
            Piece = piece; U = u; V = v; Y = y; ClimbsPlusU = climbsPlusU;
        }
    }

    private readonly struct WalkSurfaceSpan
    {
        public readonly float MinU, MaxU, V, StartY, EndY;
        public WalkSurfaceSpan(float minU, float maxU, float v, float startY, float endY)
        {
            MinU = minU; MaxU = maxU; V = v; StartY = startY; EndY = endY;
        }

        public float MaxYOver(float qMinU, float qMaxU)
        {
            float lo = Mathf.Max(MinU, qMinU);
            float hi = Mathf.Min(MaxU, qMaxU);
            if (hi < lo) return float.NegativeInfinity;
            float len = MaxU - MinU;
            if (len < 1e-4f) return Mathf.Max(StartY, EndY);
            float yLo = Mathf.Lerp(StartY, EndY, Mathf.Clamp01((lo - MinU) / len));
            float yHi = Mathf.Lerp(StartY, EndY, Mathf.Clamp01((hi - MinU) / len));
            return Mathf.Max(yLo, yHi);
        }
    }

    private static bool IsStairPrefab(string? prefab) =>
        !string.IsNullOrEmpty(prefab) && prefab!.IndexOf("stair", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>
    /// Fails where a piece stands in a walker's headroom over the deck (<see cref="HeadroomOver"/>, the one pass-under
    /// headroom, across the walker's corridor, <see cref="WalkwayCorridorHalfWidth"/>), on every kit, and, when
    /// <paramref name="checkStairContinuity"/> is true, where one stair or the deck does not go on from the next within a
    /// walker's step (StairLayout.Walkable).
    /// </summary>
    private static void CheckWalkwayContinuityAndHeadroom(
        List<StructurePiece> pieces,
        float builtLength,
        Vector2 from,
        Vector2 dir,
        Vector2 right,
        bool checkStairContinuity,
        List<string> failingLines,
        out int stairSeamFails,
        out int headroomFails)
    {
        stairSeamFails = 0;
        headroomFails = 0;
        int stairFailLines = 0;
        int headroomFailLines = 0;

        var stairs = new List<StairStepInfo>();
        var flatSlabs = new List<WalkSurfaceSpan>();
        var walkSpans = new List<WalkSurfaceSpan>();

        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece p = pieces[i];
            if (!ParametricBridgeKits.IsNotMound(p)) continue;
            Vector2 rel = new(p.Position.x - from.x, p.Position.z - from.y);
            float u = Vector2.Dot(rel, dir);
            float v = Vector2.Dot(rel, right);

            if (IsStairPrefab(p.Prefab) && u >= -0.01f && u <= builtLength + 0.01f)
            {
                bool climbsPlusU = Vector2.Dot(-StairLayout.Forward(p.YawDegrees), dir) >= 0f;
                stairs.Add(new StairStepInfo(p, u, v, p.Position.y, climbsPlusU));
                float startY = climbsPlusU ? p.Position.y : p.Position.y + StairLayout.PieceRise;
                float endY = climbsPlusU ? p.Position.y + StairLayout.PieceRise : p.Position.y;
                walkSpans.Add(new WalkSurfaceSpan(u - StairLayout.PieceRun * 0.5f, u + StairLayout.PieceRun * 0.5f, v, startY, endY));
            }
            else if (p.Kind is StructurePieceKind.Deck or StructurePieceKind.ViaductDeck)
            {
                ParametricBridgeKits.ComputePieceUYBounds(p, u, dir, out float minU, out float maxU, out _, out float topY);
                var span = new WalkSurfaceSpan(minU, maxU, v, topY, topY);
                flatSlabs.Add(span);
                walkSpans.Add(span);
            }
        }

        // A. Ramp stair-continuity check per lateral lane (when interior stairs exist).
        if (checkStairContinuity && stairs.Count > 0)
        {
            var lanes = new Dictionary<int, List<StairStepInfo>>();
            for (int i = 0; i < stairs.Count; i++)
            {
                int laneKey = Mathf.RoundToInt(stairs[i].V);
                if (!lanes.TryGetValue(laneKey, out List<StairStepInfo>? lane))
                    lanes[laneKey] = lane = new List<StairStepInfo>();
                lane.Add(stairs[i]);
            }

            foreach (List<StairStepInfo> lane in lanes.Values)
            {
                lane.Sort((a, b) => a.U.CompareTo(b.U));
                for (int i = 0; i < lane.Count - 1; i++)
                {
                    StairStepInfo a = lane[i];
                    StairStepInfo b = lane[i + 1];
                    if (b.U - a.U > 2.5f) continue;

                    float aPlusY = a.ClimbsPlusU ? a.Y + StairLayout.PieceRise : a.Y;
                    float bMinusY = b.ClimbsPlusU ? b.Y : b.Y + StairLayout.PieceRise;
                    float jump = Mathf.Abs(bMinusY - aPlusY);
                    // Where one stair leaves off the next must go on within a walker's step (StairLayout.Walkable).
                    if (!StairLayout.Walkable(aPlusY, bMinusY))
                    {
                        stairSeamFails++;
                        if (stairFailLines < 3)
                        {
                            stairFailLines++;
                            failingLines.Add(FormattableString.Invariant(
                                $"{b.Piece.Prefab} [{b.Piece.Kind}] at u={b.U:F1}, v={b.V:F1}, y={b.Y:F1} reason=stair-continuity (vertical jump {jump:F2}m > {StairLayout.StepUp:F2}m from previous step at u={a.U:F1}, y={a.Y:F1})"));
                        }
                    }
                }

                for (int i = 0; i < lane.Count; i++)
                {
                    StairStepInfo s = lane[i];
                    float lowU = s.ClimbsPlusU ? s.U - StairLayout.PieceRun * 0.5f : s.U + StairLayout.PieceRun * 0.5f;
                    float highU = s.ClimbsPlusU ? s.U + StairLayout.PieceRun * 0.5f : s.U - StairLayout.PieceRun * 0.5f;
                    for (int j = 0; j < flatSlabs.Count; j++)
                    {
                        WalkSurfaceSpan slab = flatSlabs[j];
                        if (Mathf.Abs(slab.V - s.V) > 1.0f) continue;
                        bool meetsLow = lowU >= slab.MinU - 0.25f && lowU <= slab.MaxU + 0.25f;
                        bool meetsHigh = highU >= slab.MinU - 0.25f && highU <= slab.MaxU + 0.25f;
                        if (meetsLow && !meetsHigh)
                        {
                            float diff = Mathf.Abs(slab.StartY - s.Y);
                            if (!StairLayout.Walkable(slab.StartY, s.Y))
                            {
                                stairSeamFails++;
                                if (stairFailLines < 3)
                                {
                                    stairFailLines++;
                                    failingLines.Add(FormattableString.Invariant(
                                        $"{s.Piece.Prefab} [{s.Piece.Kind}] at u={s.U:F1}, v={s.V:F1}, y={s.Y:F1} reason=stair-continuity (ramp-to-deck low transition jump {diff:F2}m > {StairLayout.StepUp:F2}m vs deck top={slab.StartY:F2})"));
                                }
                            }
                        }
                        else if (meetsHigh && !meetsLow)
                        {
                            float diff = Mathf.Abs(slab.StartY - (s.Y + StairLayout.PieceRise));
                            if (!StairLayout.Walkable(slab.StartY, s.Y + StairLayout.PieceRise))
                            {
                                stairSeamFails++;
                                if (stairFailLines < 3)
                                {
                                    stairFailLines++;
                                    failingLines.Add(FormattableString.Invariant(
                                        $"{s.Piece.Prefab} [{s.Piece.Kind}] at u={s.U:F1}, v={s.V:F1}, y={s.Y:F1} reason=stair-continuity (ramp-to-deck high transition jump {diff:F2}m > {StairLayout.StepUp:F2}m vs deck top={slab.StartY:F2})"));
                                }
                            }
                        }
                    }
                }
            }
        }

        // B. A walker's headroom (HeadroomOver) across the walker's corridor (WalkwayCorridorHalfWidth), on every kit.
        for (int i = 0; i < pieces.Count; i++)
        {
            StructurePiece p = pieces[i];
            if (!ParametricBridgeKits.IsNotMound(p)) continue;
            if (p.Kind is StructurePieceKind.Deck or StructurePieceKind.ViaductDeck || IsStairPrefab(p.Prefab))
                continue;

            Vector2 rel = new(p.Position.x - from.x, p.Position.z - from.y);
            float u = Vector2.Dot(rel, dir);
            float v = Vector2.Dot(rel, right);

            ComputePieceVBounds(p, v, right, out float minV, out float maxV);
            if (maxV <= -WalkwayCorridorHalfWidth + 0.05f || minV >= WalkwayCorridorHalfWidth - 0.05f)
                continue;

            ParametricBridgeKits.ComputePieceUYBounds(p, u, dir, out float minU, out float maxU, out float boxBotY, out float boxTopY);

            // Sample highest walking surface directly underneath this piece's [minU, maxU] footprint.
            float walkY = float.NegativeInfinity;
            for (int w = 0; w < walkSpans.Count; w++)
            {
                WalkSurfaceSpan ws = walkSpans[w];
                if (maxU <= ws.MinU + 0.05f || minU >= ws.MaxU - 0.05f) continue;
                float sy = ws.MaxYOver(minU + 0.05f, maxU - 0.05f);
                if (sy > walkY) walkY = sy;
            }
            if (float.IsNegativeInfinity(walkY)) continue;

            // Ignore under-deck structural pieces (piers, stringers, tie beams, under-deck braces).
            if (boxTopY <= walkY + 0.35f) continue;

            // For pitched braces/arches with measured PitchedBox colliders, evaluate the lowest underside inside the corridor.
            float effectiveBotY = ComputeCorridorBottomY(p, v, right, boxBotY);
            if (float.IsPositiveInfinity(effectiveBotY)) continue;

            float clearance = effectiveBotY - walkY;
            float needed = HeadroomOver(walkY);
            if (clearance < needed - 0.01f)
            {
                headroomFails++;
                if (headroomFailLines < 3)
                {
                    headroomFailLines++;
                    failingLines.Add(FormattableString.Invariant(
                        $"{p.Prefab} [{p.Kind}] at u={u:F1}, v={v:F1}, y={p.Position.y:F1} reason=low-headroom (clearance={clearance:F2}m < {needed:F1}m over walkway surface y={walkY:F2}, v=[{minV:F2},{maxV:F2}])"));
                }
            }
        }
    }

    private static void ComputePieceVBounds(StructurePiece p, float originV, Vector2 crossingRight, out float minV, out float maxV)
    {
        if (!BuriedPieces.DataOf(p.Prefab, out BuriedPieces.Measured data))
        {
            minV = originV;
            maxV = originV;
            return;
        }
        Vector2 pieceRight = StairLayout.Right(p.YawDegrees);
        Vector2 pieceFwd = StairLayout.Forward(p.YawDegrees);
        float dxV = Vector2.Dot(pieceRight, crossingRight);
        float dzV = Vector2.Dot(pieceFwd, crossingRight);
        float cX0 = dxV * data.Min.x, cX1 = dxV * data.Max.x;
        float cZ0 = dzV * data.Min.z, cZ1 = dzV * data.Max.z;
        minV = originV + Mathf.Min(cX0, cX1) + Mathf.Min(cZ0, cZ1);
        maxV = originV + Mathf.Max(cX0, cX1) + Mathf.Max(cZ0, cZ1);
    }

    private static float ComputeCorridorBottomY(StructurePiece p, float originV, Vector2 crossingRight, float fallbackBottomY)
    {
        if (Mathf.Abs(p.PitchDegrees) > 0.01f || Mathf.Abs(p.RollDegrees) > 0.01f)
            return fallbackBottomY;
        if (!BuriedPieces.DataOf(p.Prefab, out BuriedPieces.Measured data) || data.Pitched == null || data.Pitched.Length == 0)
            return fallbackBottomY;

        Vector2 pieceRight = StairLayout.Right(p.YawDegrees);
        Vector2 pieceFwd = StairLayout.Forward(p.YawDegrees);
        float dxV = Vector2.Dot(pieceRight, crossingRight);
        float dzV = Vector2.Dot(pieceFwd, crossingRight);

        float lowest = float.PositiveInfinity;
        for (int b = 0; b < data.Pitched.Length; b++)
        {
            BuriedPieces.PitchedBox pb = data.Pitched[b];
            float rad = pb.PitchDegrees * Mathf.Deg2Rad;
            float cos = Mathf.Cos(rad);
            float sin = Mathf.Sin(rad);
            float halfYProj = Mathf.Abs(cos) * pb.Half.y;
            float halfVPerp = Mathf.Abs(dxV * sin) * pb.Half.y + Mathf.Abs(dzV) * pb.Half.z;

            // Sample along the pitched box's local length axis [-Half.x, +Half.x] and inspect only points within |v| < WalkwayCorridorHalfWidth.
            const int Samples = 8;
            for (int s = 0; s <= Samples; s++)
            {
                float t = -pb.Half.x + (2f * pb.Half.x * s / Samples);
                float lx = pb.Centre.x + cos * t;
                float ly = pb.Centre.y + sin * t;
                float lz = pb.Centre.z;
                float sv = originV + dxV * lx + dzV * lz;
                if (Mathf.Abs(sv) - halfVPerp >= WalkwayCorridorHalfWidth)
                    continue;
                float by = p.Position.y + ly - halfYProj;
                if (by < lowest) lowest = by;
            }
        }
        return lowest;
    }

    private static string ShipBandName(int bandIndex, in Ships.Band band) => bandIndex switch
    {
        0 => "hull",
        1 => "mast",
        2 => "yardarm",
        3 => "masthead",
        _ => FormattableString.Invariant($"band{bandIndex}({band.Bottom:F0}..{band.Top:F0}m)"),
    };

    private static float ComputePieceMaxAbsV(StructurePiece p, float originV, Vector2 crossingRight)
    {
        if (!BuriedPieces.DataOf(p.Prefab, out BuriedPieces.Measured data))
            return Mathf.Abs(originV);
        Vector2 pieceRight = StairLayout.Right(p.YawDegrees);
        Vector2 pieceFwd = StairLayout.Forward(p.YawDegrees);
        float dxV = Vector2.Dot(pieceRight, crossingRight);
        float dzV = Vector2.Dot(pieceFwd, crossingRight);
        float cX0 = dxV * data.Min.x, cX1 = dxV * data.Max.x;
        float cZ0 = dzV * data.Min.z, cZ1 = dzV * data.Max.z;
        float minV = originV + Mathf.Min(cX0, cX1) + Mathf.Min(cZ0, cZ1);
        float maxV = originV + Mathf.Max(cX0, cX1) + Mathf.Max(cZ0, cZ1);
        return Mathf.Max(Mathf.Abs(minV), Mathf.Abs(maxV));
    }

    private static bool IsPitchedRoofPrefab(string prefab)
    {
        if (string.IsNullOrWhiteSpace(prefab)) return false;
        string lower = prefab.Trim().ToLowerInvariant();
        if (lower.Contains("_top") || lower.Contains("_icorner") || lower.Contains("_ocorner") || lower.Contains("_corner"))
            return false;
        return lower is "wood_roof" or "wood_roof_45" or "wood_roof_67"
            or "darkwood_roof" or "darkwood_roof_45" or "darkwood_roof_67"
            or "piece_grausten_roof_45" or "piece_grausten_roof_45_arch"
            || lower.StartsWith("stave_roof", StringComparison.Ordinal);
    }

    /// <summary>Whether a piece is a staircase's the support rule does not read: measured, with no material (wood_stair).</summary>
    private static bool IsUnreadStair(string prefab) =>
        prefab.IndexOf("stair", StringComparison.OrdinalIgnoreCase) >= 0
        && BuriedPieces.DataOf(prefab, out BuriedPieces.Measured data) && !data.Material.HasValue;

    private static bool IsStructuralKind(StructurePieceKind kind) => kind switch
    {
        StructurePieceKind.Deck => true,
        StructurePieceKind.ViaductDeck => true,
        StructurePieceKind.Post => true,
        StructurePieceKind.ViaductPier => true,
        StructurePieceKind.Beam => true,
        StructurePieceKind.ViaductParapet => true,
        _ => false,
    };

    private static ValidationReport Fail(string kitId, string scenarioName, string reason) =>
        new(
            kitId, scenarioName, passed: false, reason,
            pieceCount: 0, buriedOmittedCount: 0, measuredPieceCount: 0,
            unmeasuredCount: 0, unmeasuredStructuralCount: 0, unmeasuredPrefabs: Array.Empty<string>(),
            moundCount: 0, moundLiftedSurface: false,
            failingCount: 0, unjudgedCount: 0,
            navGapIntrusionCount: 0, outOfSpanBoundsCount: 0, deckLipWarningCount: 0,
            minSupportShare: float.NaN, weakestPrefab: "",
            failingPieces: Array.Empty<string>(), warnings: Array.Empty<string>(),
            summaryLines: new[] { $"FAIL: {kitId} ({scenarioName}) - {reason}" });

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    private static Heightmap.Biome PickFirstBiome(Heightmap.Biome mask) => RoadBiome.FirstLandBiome(mask);
}
