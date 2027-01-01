using System;
using System.Collections.Generic;
using System.Linq;
using ProceduralRoads;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using static ProceduralRoads.ParametricBridgeKits;

namespace ProceduralRoads.Tests;

public sealed class CustomBridgeKitsTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithZdos().WithZoneSystem();

    public CustomBridgeKitsTests()
    {
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        ParametricBridgeKits.ResetForTests();
        RoadRules.AmbientForTests = RoadRules.Plain;
    }

    public void Dispose()
    {
        ParametricBridgeKits.ResetForTests();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private sealed class SyntheticChannelWorld : WorldGenerator
    {
        public readonly float Water = RoadWater.Surface;
        public readonly float HalfWidth;
        public readonly float Depth;
        public readonly float BankOver;
        public readonly Heightmap.Biome BiomeKind;
        /// <summary>The biome by x where it is not one biome throughout; null for <see cref="BiomeKind"/> everywhere.</summary>
        public Func<float, Heightmap.Biome>? BiomeAtX;

        public SyntheticChannelWorld(float width, float depth, float bankOver = 2.0f, Heightmap.Biome biome = Heightmap.Biome.Meadows)
        {
            HalfWidth = width * 0.5f;
            Depth = depth;
            BankOver = bankOver;
            BiomeKind = biome;
        }

        public override float GetHeight(float x, float z)
        {
            float ax = Mathf.Abs(x);
            if (ax >= HalfWidth) return Water + BankOver;
            float t = Mathf.Clamp01((HalfWidth - ax) / 4f);
            return Mathf.Lerp(Water + BankOver, Water - Depth, t);
        }

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            BiomeAtX?.Invoke(wx) ?? BiomeKind;

        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / (HalfWidth + 16f));
            width = weight > 0f ? (HalfWidth + 16f) * 2f : 0f;
        }
    }

    private static RoadCrossing MakeCrossing(SyntheticChannelWorld w, float width, bool valleyJump = false, CrossingKind kind = CrossingKind.Bridge)
    {
        Vector2 from = new(-width * 0.5f, 0f), to = new(width * 0.5f, 0f);
        var c = RoadCrossing.Between(from, to, w.Water - w.Depth, new Vector2(0f, 0f), width, kind);
        c.WaterLevel = w.Water;
        c.ValleyJump = valleyJump;
        if (valleyJump) c.Kit = BridgeStructures.Kit.DvergrViaduct;
        return c;
    }

    /// <summary>Builds a structurally valid grounded wooden pier+stringer+deck bridge in bridge-local coordinates.</summary>
    internal static IReadOnlyList<BridgePieceSpec> BuildGroundedWoodBridgePieces(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        float length = ctx.BuiltLength;
        float deckH = ctx.DeckHeight;
        float navStart = ctx.NavGapStart;
        float navEnd = ctx.NavGapEnd;
        bool openGap = ctx.HasOpenNavGap;

        var list = new List<BridgePieceSpec>();
        for (float u = 0f; u <= length + 0.01f; u += 2f)
        {
            if (openGap && u > navStart && u < navEnd) continue;
            // Its posts clear of the ship's pier way (the engine refuses a kit whose pieces stand in the ship's bands).
            if (openGap && ctx.ShipWayPierWidth > 0f && Math.Abs(u - ctx.ShipWayCentre) < ctx.ShipWayPierWidth * 0.5f + BridgeLayout.FairwayClearance + 0.2f) continue;
            foreach (float v in new[] { -1.5f, 1.5f })
            {
                float g = groundAtUV(u, v);
                if (float.IsNaN(g)) g = deckH - 4f;
                for (float y = deckH - 1f; y >= g - 1.5f; y -= 2f)
                    list.Add(new BridgePieceSpec("wood_pole2", u, v, y, 0f, RolePost));
            }
        }
        for (float u = 1f; u < length; u += 2f)
        {
            if (openGap && u > navStart && u < navEnd) continue;
            list.Add(new BridgePieceSpec("wood_beam", u, -1.5f, deckH - 0.1f, 90f, RoleBeam));
            list.Add(new BridgePieceSpec("wood_beam", u, 1.5f, deckH - 0.1f, 90f, RoleBeam));
            list.Add(new BridgePieceSpec("wood_beam", u, 0f, deckH - 0.1f, 0f, RoleBeam));
            list.Add(new BridgePieceSpec("wood_floor", u, -1.0f, deckH, 0f, RoleDeck));
            list.Add(new BridgePieceSpec("wood_floor", u, 1.0f, deckH, 0f, RoleDeck));
        }
        return list;
    }

    /// <summary>Builds a structurally valid grounded iron-reinforced Black Marble viaduct in bridge-local coordinates.</summary>
    internal static IReadOnlyList<BridgePieceSpec> BuildGroundedMarbleViaductPieces(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        float length = ctx.BuiltLength;
        float deckH = ctx.DeckHeight;
        var list = new List<BridgePieceSpec>();

        for (float u = 0f; u <= length + 0.01f; u += 4f)
        {
            foreach (float v in new[] { -2f, 0f, 2f })
            {
                float g = groundAtUV(u, v);
                if (float.IsNaN(g)) g = deckH - 8f;
                for (float y = deckH - 1f; y >= g - 1.5f; y -= 2f)
                    list.Add(new BridgePieceSpec("iron_wall_2x2", u, v, y, 0f, RolePost));
            }
        }
        for (float u = 1f; u < length; u += 2f)
        {
            foreach (float v in new[] { -2f, 0f, 2f })
                list.Add(new BridgePieceSpec("iron_floor_2x2", u, v, deckH, 0f, RoleDeck));
        }
        return list;
    }

    /// <summary><see cref="BuildGroundedMarbleViaductPieces"/> holding the ship's way: no pier in its pier way, no deck in its
    /// deck gap (the engine refuses a kit whose pieces stand in the ship's bands).</summary>
    internal static IReadOnlyList<BridgePieceSpec> BuildLaneKeepingMarbleViaductPieces(in BridgeKitContext ctx, Func<float, float, float> groundAtUV)
    {
        float centre = ctx.ShipWayCentre;
        float pierClear = ctx.ShipWayPierWidth * 0.5f + BridgeLayout.FairwayClearance + 1f;
        float deckClear = ctx.ShipWayDeckWidth * 0.5f + BridgeLayout.FairwayClearance + 1f;
        var list = new List<BridgePieceSpec>();
        foreach (BridgePieceSpec s in BuildGroundedMarbleViaductPieces(ctx, groundAtUV))
        {
            bool inWay = centre >= 0f && (s.Role == RolePost
                ? ctx.ShipWayPierWidth > 0f && Math.Abs(s.U - centre) < pierClear
                : ctx.ShipWayDeckWidth > 0f && Math.Abs(s.U - centre) < deckClear);
            if (!inWay) list.Add(s);
        }
        return list;
    }

    // ==================== INTERNAL PARAMETRIC ENGINE TESTS ====================

    [Fact]
    public void DirectRegistrationMatchesSolvesChecksSupportAndUnregistersForBridgeAndViaduct()
    {
        Assert.True(ParametricBridgeKits.RegisterKit(
            "internal_meadows_kit",
            "Meadows",
            isViaduct: false,
            minSpan: 8f,
            maxSpan: 80f,
            minClearance: 0f,
            maxPierHeight: 16f,
            weight: 1.0f,
            BuildGroundedWoodBridgePieces));

        Assert.Contains("internal_meadows_kit", ParametricBridgeKits.ListKits());

        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);

        Assert.True(BridgeStructures.Fits(BridgeStructures.Kit.Custom, crossing, world, RoadRules.Plain));
        Assert.Contains(BridgeStructures.Kit.Custom, BridgeStructures.KitsThatFit(crossing, world, RoadRules.Plain));

        var supportCheck = BridgeStructures.CheckSupport(crossing, world, BridgeStructures.Kit.Custom, RoadRules.Plain);
        Assert.True(supportCheck.FullRead);
        Assert.True(supportCheck.Holds, $"Expected grounded parametric wood bridge to hold (falling={supportCheck.Falling}, weakest={supportCheck.Weakest:F2} {supportCheck.WeakestPrefab})");

        var solved = ParametricBridgeKits.Solve(crossing, world, 17, weathered: false, openGap: false, RoadRules.Plain);
        Assert.NotEmpty(solved);
        Assert.Contains(solved, p => p.Kind == StructurePieceKind.Deck && p.Prefab == "wood_floor");
        Assert.Contains(solved, p => p.Kind == StructurePieceKind.Post && p.Prefab == "wood_pole2");

        Assert.True(ParametricBridgeKits.UnregisterKit("internal_meadows_kit"));
        Assert.False(BridgeStructures.Fits(BridgeStructures.Kit.Custom, crossing, world, RoadRules.Plain));

        Assert.True(ParametricBridgeKits.RegisterKit(
            "internal_mistlands_viaduct",
            "Mistlands",
            isViaduct: true,
            minSpan: 12f,
            maxSpan: 100f,
            minClearance: 2f,
            maxPierHeight: 22f,
            weight: 1.0f,
            BuildLaneKeepingMarbleViaductPieces));

        var valley = new SyntheticChannelWorld(width: 32f, depth: 2f, bankOver: 10f, biome: Heightmap.Biome.Mistlands);
        _scope.WithWorld(valley);
        var cValley = MakeCrossing(valley, 32f, valleyJump: true);
        Assert.True(ParametricBridgeKits.FitsViaduct(cValley, valley, RoadRules.Plain));

        var vCheck = BridgeStructures.CheckSupport(cValley, valley, BridgeStructures.Kit.CustomViaduct, RoadRules.Plain);
        Assert.True(vCheck.FullRead && vCheck.Holds, $"Expected parametric marble/iron viaduct to hold (falling={vCheck.Falling}, weakest={vCheck.Weakest:F2})");
        Assert.True(ParametricBridgeKits.UnregisterKit("internal_mistlands_viaduct"));
    }

    [Fact]
    public void RejectsCollapsingThrowingInvalidPrefabAndNaNKitsAndFallsBackToBuiltIn()
    {
        var world = new SyntheticChannelWorld(width: 24f, depth: 4f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);

        Assert.True(ParametricBridgeKits.RegisterKit("floating_fail", "Meadows", false, 4f, 80f, 0f, 18f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> _) => new[]
            {
                new BridgePieceSpec("wood_floor", 12f, 0f, ctx.DeckHeight + 5f, 0f, RoleDeck),
            }));

        var checkFloating = BridgeStructures.CheckSupport(crossing, world, BridgeStructures.Kit.Custom, RoadRules.Plain);
        Assert.True(checkFloating.Breaks, "Floating piece must be rejected by SupportGraph");

        var picked = BridgeStructures.KitAmong(crossing, world, new[] { BridgeStructures.Kit.Custom, BridgeStructures.Kit.WoodRail }, RoadRules.Plain, say: false);
        Assert.Equal(BridgeStructures.Kit.WoodRail, picked);
        ParametricBridgeKits.UnregisterKit("floating_fail");

        Assert.True(ParametricBridgeKits.RegisterKit("throws_fail", "Meadows", false, 4f, 80f, 0f, 18f, 1f,
            (in BridgeKitContext _, Func<float, float, float> _) => throw new InvalidOperationException("boom")));
        Assert.Empty(ParametricBridgeKits.Solve(crossing, world, 1, false, false, RoadRules.Plain));
        Assert.Equal(BridgeStructures.Kit.WoodRail,
            BridgeStructures.KitAmong(crossing, world, new[] { BridgeStructures.Kit.Custom, BridgeStructures.Kit.WoodRail }, RoadRules.Plain, say: false));
        ParametricBridgeKits.UnregisterKit("throws_fail");

        Assert.True(ParametricBridgeKits.RegisterKit("nan_fail", "Meadows", false, 4f, 80f, 0f, 18f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> _) => new[] { new BridgePieceSpec("wood_floor", float.NaN, 0f, ctx.DeckHeight) }));
        Assert.Empty(ParametricBridgeKits.Solve(crossing, world, 1, false, false, RoadRules.Plain));
        ParametricBridgeKits.UnregisterKit("nan_fail");

        ParametricBridgeKits.PrefabExistsForTests = name => name != "NonExistent_Custom_Prefab";
        Assert.True(ParametricBridgeKits.RegisterKit("missing_prefab_fail", "Meadows", false, 4f, 80f, 0f, 18f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> _) => new[] { new BridgePieceSpec("NonExistent_Custom_Prefab", 2f, 0f, ctx.DeckHeight) }));
        Assert.Empty(ParametricBridgeKits.Solve(crossing, world, 1, false, false, RoadRules.Plain));
        ParametricBridgeKits.UnregisterKit("missing_prefab_fail");
    }

    // ==================== VALIDATOR TESTS ====================

    [Fact]
    public void OfflineValidatorPassesSoundKitAndFailsFloatingKitAndListsRegisteredKits()
    {
        Assert.True(ParametricBridgeKits.RegisterKit("good_wood_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f, BuildGroundedWoodBridgePieces));
        Assert.True(ParametricBridgeKits.RegisterKit("bad_floating_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> _) => new[] { new BridgePieceSpec("wood_floor", 18f, 0f, ctx.DeckHeight + 6f) }));

        var all = BridgeKitValidator.ListAllKits();
        Assert.Contains(all, k => k.Role == "Bridge" && k.Id == "good_wood_kit");
        Assert.Contains(all, k => k.Role == "Bridge" && k.Id == "bad_floating_kit");
        Assert.NotEmpty(BridgeKitValidator.FormatKitList());

        var passReport = BridgeKitValidator.Validate("good_wood_kit", length: 24f, clearance: 6f, navGap: 0f);
        Assert.True(passReport.Passed, string.Join("\n", passReport.SummaryLines));
        Assert.True(passReport.PieceCount > 0);
        Assert.Equal(0, passReport.FailingCount);
        Assert.True(passReport.MinSupportShare >= 1f);
        Assert.Contains("PASS:", passReport.SummaryLines[0]);

        var failReport = BridgeKitValidator.Validate("bad_floating_kit", length: 24f, clearance: 6f, navGap: 0f);
        Assert.False(failReport.Passed);
        Assert.True(failReport.FailingCount > 0);
        Assert.NotEmpty(failReport.FailingPieces);
        Assert.Contains("FAIL:", failReport.SummaryLines[0]);
    }

    [Fact]
    public void FlatBridgeLowHeadroomGateIsCaughtUnconditionallyByValidator()
    {
        Assert.True(ParametricBridgeKits.RegisterKit("flat_low_gate_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                var pcs = new List<BridgePieceSpec>(BuildGroundedWoodBridgePieces(ctx, g));
                float deckH = ctx.DeckHeight;
                // Flat bridge (zero interior stairs) with a low lintel at deckH + 1.6 m blocking players!
                pcs.Add(new BridgePieceSpec("wood_pole2", 12f, -1.5f, deckH + 1.0f, 0f, RoleRailingPost));
                pcs.Add(new BridgePieceSpec("wood_pole2", 12f, 1.5f, deckH + 1.0f, 0f, RoleRailingPost));
                pcs.Add(new BridgePieceSpec("wood_beam", 12f, -0.75f, deckH + 1.6f, 0f, RoleParapet));
                pcs.Add(new BridgePieceSpec("wood_beam", 12f, 0.75f, deckH + 1.6f, 0f, RoleParapet));
                return pcs;
            }));

        var rep = BridgeKitValidator.Validate("flat_low_gate_kit", length: 24f, clearance: 6f, navGap: 0f);
        Assert.True(rep.HeadroomFailureCount > 0, "Flat bridge low-headroom gate must be flagged unconditionally!");
        Assert.False(rep.Passed);
        Assert.Contains(rep.FailingPieces, w => w.Contains("reason=low-headroom"));
    }

    [Fact]
    public void ValidatorReadsHeadroomAndDeckLipsByTheWalkersOwnRules()
    {
        // wood_floor's top stands 0.097 m over its origin (BuriedPieces): the walk over a deck laid at deckH.
        const float floorTop = 0.097f;
        static IReadOnlyList<BridgePieceSpec> With(in BridgeKitContext ctx, Func<float, float, float> g, BridgePieceSpec extra)
        {
            var pcs = new List<BridgePieceSpec>(BuildGroundedWoodBridgePieces(ctx, g)) { extra };
            return pcs;
        }
        // A lintel whose underside stands 2.05 m over the walk: clear by the one pass-under headroom (2.00 m).
        Assert.True(ParametricBridgeKits.RegisterKit("lintel_over_headroom", "Meadows", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
                With(ctx, g, new BridgePieceSpec("wood_beam", 12f, 0f, ctx.DeckHeight + floorTop + 2.05f + 0.2f, 0f, RoleParapet))));
        // A slab laid 0.15 m proud: its top 0.247 m over the deck's walk, more than a walker's 0.2 m step.
        Assert.True(ParametricBridgeKits.RegisterKit("proud_slab", "Meadows", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
                With(ctx, g, new BridgePieceSpec("wood_floor", 1f, -1f, ctx.DeckHeight + 0.15f, 0f, RoleDeck))));

        var lintel = BridgeKitValidator.Validate("lintel_over_headroom", length: 24f, clearance: 6f, navGap: 0f);
        Assert.True(lintel.HeadroomFailureCount == 0, string.Join("\n", lintel.SummaryLines));
        var slab = BridgeKitValidator.Validate("proud_slab", length: 24f, clearance: 6f, navGap: 0f);
        Assert.True(slab.DeckLipWarningCount > 0, string.Join("\n", slab.SummaryLines));
    }

    // ==================== VIADUCT-GRADE CAPABILITIES (MOUNDS, SUPPORT PROBE, PRICING HOOKS) ====================

    [Fact]
    public void RockMoundsGroundDeepPiersSurviveBuriedOmitAndPersistAndNonMoundScalesAreRejected()
    {
        const float span = 24f;
        const float canyonDepth = 24f;
        var valley = new SyntheticChannelWorld(width: span, depth: -2f, bankOver: canyonDepth + 2f, biome: Heightmap.Biome.Mistlands);
        _scope.WithWorld(valley);
        var crossing = MakeCrossing(valley, span, valleyJump: true);
        float deckH = DvergrViaduct.DeckHeight(crossing, valley, RoadRules.Plain);

        IReadOnlyList<BridgePieceSpec> BuildDeepViaduct(in BridgeKitContext ctx, Func<float, float, float> groundAtUV, bool withRockMound)
        {
            float length = ctx.BuiltLength;
            float dH = ctx.DeckHeight;
            var list = new List<BridgePieceSpec>();

            float midU = length * 0.5f;
            float floorY = groundAtUV(midU, 0f);

            float rockScale = 1.0f;
            float pierFootY = floorY;
            if (withRockMound)
            {
                float moundRootY = floorY - 0.5f;
                list.Add(new BridgePieceSpec(BuriedPieces.PierRockPrefab, midU - 1f, -2f, moundRootY, 0f, RoleMound, 1f, 0f, 0f, rockScale));
                float domeLift = ParametricBridgeKits.SamplePierRockTop(2f, 1f, rockScale);
                Assert.True(!float.IsNaN(domeLift) && domeLift > 8f);
                pierFootY = moundRootY + domeLift - 0.5f;
            }

            for (float y = dH - 1f; y >= pierFootY - 0.5f; y -= 2f)
                list.Add(new BridgePieceSpec("blackmarble_2x2x2", midU, 0f, y, 0f, RolePost));

            list.Add(new BridgePieceSpec("blackmarble_2x2x2", midU, 0f, dH - 1f, 0f, RoleDeck));
            list.Add(new BridgePieceSpec("blackmarble_floor", midU, 0f, dH + 0.4f, 0f, RoleDeck));
            list.Add(new BridgePieceSpec("dverger_demister", 1f, -2f, dH + 1f, 0f, RoleFlair));
            return list;
        }

        Assert.True(ParametricBridgeKits.RegisterKit("deep_no_mound", "Mistlands", true, 8f, 100f, 0f, 35f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) => BuildDeepViaduct(ctx, g, withRockMound: false)));
        var failCheck = BridgeStructures.CheckSupport(crossing, valley, BridgeStructures.Kit.CustomViaduct, RoadRules.Plain);
        Assert.True(failCheck.Breaks, "24 m pure-marble pier without rock mound should exceed Valheim marble ceiling and break");
        var failVal = BridgeKitValidator.Validate("deep_no_mound", length: span, clearance: canyonDepth, navGap: 0f);
        Assert.False(failVal.Passed);
        ParametricBridgeKits.UnregisterKit("deep_no_mound");

        Assert.True(ParametricBridgeKits.RegisterKit("deep_with_mound", "Mistlands", true, 8f, 100f, 0f, 35f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) => BuildDeepViaduct(ctx, g, withRockMound: true)));

        var solved = ParametricBridgeKits.SolveViaduct(crossing, valley, 42, weathered: false, openGap: false, RoadRules.Plain);
        StructurePiece rock = Assert.Single(solved, p => p.Kind == StructurePieceKind.ViaductRock);
        Assert.Equal(BuriedPieces.PierRockPrefab, rock.Prefab);
        Assert.Equal(1.0f, rock.Scale);

        StructurePiece prop = Assert.Single(solved, p => p.Prefab == "dverger_demister");
        Assert.Equal(1.0f, prop.Scale);

        var passCheck = BridgeStructures.CheckSupport(crossing, valley, BridgeStructures.Kit.CustomViaduct, RoadRules.Plain);
        Assert.True(passCheck.FullRead && passCheck.Holds,
            $"24 m marble viaduct standing on emitted cliff_mistlands2 rock mound should hold (falling={passCheck.Falling}, weakest={passCheck.Weakest:F2} {passCheck.WeakestPrefab})");

        var passVal = BridgeKitValidator.Validate("deep_with_mound", length: span, clearance: canyonDepth, navGap: 0f);
        Assert.True(passVal.Passed, string.Join("\n", passVal.SummaryLines));
        Assert.Equal(0, passVal.FailingCount);

        var scaledRock = new StructurePiece
        {
            Kind = StructurePieceKind.ViaductRock,
            Prefab = BuriedPieces.PierRockPrefab,
            Position = new Vector3(10f, 32f, 20f),
            YawDegrees = 90f,
            Scale = 1.25f,
        };
        BuiltBridges.Reset();
        try
        {
            Assert.NotNull(BuiltBridges.Store.Keep(crossing.FromBank, crossing.ToBank, (int)BridgeStructures.Kit.CustomViaduct + 1,
                new List<StructurePiece> { scaledRock }, Array.Empty<GroundPin>()));
            byte[] saved = BuiltBridges.Serialize();
            BuiltBridges.Load(saved);
            StructurePiece back = Assert.Single(Assert.Single(BuiltBridges.Sites).Pieces);
            Assert.Equal(1.25f, back.Scale);
            Assert.Equal(StructurePieceKind.ViaductRock, back.Kind);
        }
        finally { BuiltBridges.Reset(); }

        StructureAppendQueue.Reset();
        try
        {
            Vector2s zone = ZoneSystem.GetZone(scaledRock.Position);
            StructureAppendQueue.Enqueue(new Dictionary<Vector2s, List<StructurePiece>> { [zone] = new() { scaledRock } });
            StructureAppendQueue.Load(StructureAppendQueue.Serialize());
            StructurePiece back = Assert.Single(StructureAppendQueue.ForZone(zone)!);
            Assert.Equal(1.25f, back.Scale);
        }
        finally { StructureAppendQueue.Reset(); }

        ParametricBridgeKits.UnregisterKit("deep_with_mound");

        // Case-insensitive cliff_mistlands2 normalization + auto-classification + strict scale/rotation rejection
        Assert.True(ParametricBridgeKits.RegisterKit("auto_mound_case", "Mistlands", true, 8f, 100f, 0f, 35f, 1f,
            (in BridgeKitContext _, Func<float, float, float> _) => new[]
            {
                new BridgePieceSpec("Cliff_Mistlands2", 6f, 0f, deckH - 10f, 45f, RoleAuto, 1f, 0f, 0f, 0.65f),
            }));
        var autoSolved = ParametricBridgeKits.SolveViaduct(crossing, valley, 1, false, false, RoadRules.Plain);
        var autoRock = Assert.Single(autoSolved);
        Assert.Equal(BuriedPieces.PierRockPrefab, autoRock.Prefab);
        Assert.Equal(StructurePieceKind.ViaductRock, autoRock.Kind);
        Assert.Equal(0.65f, autoRock.Scale, 3);
        ParametricBridgeKits.UnregisterKit("auto_mound_case");

        Assert.True(ParametricBridgeKits.RegisterKit("bad_non_mound_scale", "Mistlands", true, 8f, 100f, 0f, 35f, 1f,
            (in BridgeKitContext _, Func<float, float, float> _) => new[] { new BridgePieceSpec("dverger_demister", 6f, 2f, deckH + 1f, 0f, RoleFlair, 1f, 0f, 0f, 1.5f) }));
        Assert.Empty(ParametricBridgeKits.SolveViaduct(crossing, valley, 1, false, false, RoadRules.Plain));
        ParametricBridgeKits.UnregisterKit("bad_non_mound_scale");

        Assert.True(ParametricBridgeKits.RegisterKit("bad_tilted_mound", "Mistlands", true, 8f, 100f, 0f, 35f, 1f,
            (in BridgeKitContext _, Func<float, float, float> _) => new[] { new BridgePieceSpec(BuriedPieces.PierRockPrefab, 6f, 0f, deckH - 5f, 0f, RoleMound, 1f, 15f, 0f, 1f) }));
        Assert.Empty(ParametricBridgeKits.SolveViaduct(crossing, valley, 1, false, false, RoadRules.Plain));
        ParametricBridgeKits.UnregisterKit("bad_tilted_mound");

        Assert.True(ParametricBridgeKits.RegisterKit("bad_scale", "Mistlands", true, 8f, 100f, 0f, 35f, 1f,
            (in BridgeKitContext _, Func<float, float, float> _) => new[] { new BridgePieceSpec(BuriedPieces.PierRockPrefab, 6f, 0f, deckH - 5f, 0f, RoleMound, 1f, 0f, 0f, 3.0f) }));
        Assert.Empty(ParametricBridgeKits.SolveViaduct(crossing, valley, 1, false, false, RoadRules.Plain));
        ParametricBridgeKits.UnregisterKit("bad_scale");
    }

    [Fact]
    public void EvaluateSupportAndSamplePierRockTopEnableFlexingBayViaducts()
    {
        Assert.Equal(BuriedPieces.PierRockTop(2f, 1f), ParametricBridgeKits.SamplePierRockTop(2f, 1f, 1f), 4);
        Assert.Equal(BuriedPieces.PierRockTop(2f, 1f) * 0.5f, ParametricBridgeKits.SamplePierRockTop(1f, 0.5f, 0.5f), 4);
        Assert.True(float.IsNaN(ParametricBridgeKits.SamplePierRockTop(100f, 100f, 1f)));
        Assert.True(float.IsNaN(ParametricBridgeKits.SamplePierRockTop(2f, 1f, 0f)));

        const float deckH = 40f;
        const float groundY = 34f;
        Func<float, float, float> flatGround = (_, _) => groundY;
        var ctx = new BridgeKitContext { DeckHeight = deckH, IsViaduct = true };

        BridgePieceSpec[] floating =
        {
            new("blackmarble_2x2x2", 4f, 0f, deckH - 1f, 90f, RoleDeck),
            new("blackmarble_2x2x2", 6f, 0f, deckH - 1f, 90f, RoleDeck),
        };
        float[] floatingScores = ParametricBridgeKits.EvaluateSupport(floating, ctx, flatGround, out _, out _, omitBuried: true);
        Assert.Equal(2, floatingScores.Length);
        Assert.All(floatingScores, s => Assert.True(!float.IsNaN(s) && s < 1f, $"Expected floating piece to fail (<1), got {s}"));

        const float deepGroundY = 9f;
        Func<float, float, float> deepGround = (_, _) => deepGroundY;
        var moundLayout = new List<BridgePieceSpec>();
        float moundRootY = deepGroundY - 0.5f;
        moundLayout.Add(new BridgePieceSpec(BuriedPieces.PierRockPrefab, 4f - 1f, -2f, moundRootY, 0f, RoleMound, 1f, 0f, 0f, 1.0f));
        float footY = moundRootY + ParametricBridgeKits.SamplePierRockTop(2f, 1f, 1.0f) - 0.5f;
        for (float y = deckH - 1f; y >= footY - 0.5f; y -= 2f)
            moundLayout.Add(new BridgePieceSpec("iron_wall_2x2", 4f, 0f, y, 0f, RolePost));
        moundLayout.Add(new BridgePieceSpec("iron_floor_2x2", 4f, 0f, deckH, 0f, RoleDeck));

        float[] moundScores = ParametricBridgeKits.EvaluateSupport(moundLayout, ctx, deepGround, out _, out _, omitBuried: true);
        Assert.Equal(moundLayout.Count, moundScores.Length);
        Assert.True(float.IsNaN(moundScores[0]), "Rock mound piece should report NaN (non-structural ground surface)");
        Assert.True(moundScores[moundScores.Length - 1] >= 1f, $"Deck atop rock-mounded pier should hold, got {moundScores[moundScores.Length - 1]}");
        Assert.DoesNotContain(moundScores, s => !float.IsNaN(s) && s < 1f);
    }

    [Fact]
    public void AFitFilterDecidesACustomKitsFitOnItsCrossingsContextAndTheSearchNeverPricesOne()
    {
        var valley = new SyntheticChannelWorld(width: 32f, depth: -2f, bankOver: 18f, biome: Heightmap.Biome.Mistlands);
        _scope.WithWorld(valley);
        var cValley = MakeCrossing(valley, 32f, valleyJump: true);
        var grade = new DvergrViaduct.GradeDeck(cValley, valley, RoadRules.Plain);
        var pathfinder = new RoadPathfinder(valley, RoadRules.Plain);
        float baselineViaductPrice = pathfinder.ViaductPrice(grade);
        Assert.True(baselineViaductPrice > 0f);

        BridgeKitContext capturedCtx = default;
        bool hasCaptured = false;
        Assert.True(ParametricBridgeKits.RegisterKit("fit_viaduct", "Mistlands", true, 8f, 100f, 0f, 30f, 1f, BuildGroundedMarbleViaductPieces,
            fitFilter: (in BridgeKitContext ctx) => { capturedCtx = ctx; hasCaptured = true; return true; }));
        Assert.True(ParametricBridgeKits.FitsViaduct(cValley, valley, RoadRules.Plain));
        Assert.True(hasCaptured);
        Assert.True(capturedCtx.PierDepth >= 12f);
        Assert.True(capturedCtx.IsViaduct);
        Assert.Equal(Heightmap.Biome.Mistlands, capturedCtx.Biome);
        Assert.False(float.IsNaN(capturedCtx.NearBankY));
        Assert.False(float.IsNaN(capturedCtx.FarBankY));
        // The search has one price for a viaduct, whatever kit fits it.
        Assert.Equal(baselineViaductPrice, pathfinder.ViaductPrice(grade));
        var summary = BridgeKitValidator.ListAllKits().First(k => k.Id == "fit_viaduct");
        Assert.True(summary.HasFitGate);
        Assert.Contains("| fit gate", string.Join("\n", BridgeKitValidator.FormatKitList()));

        foreach (BridgeKitFitFilter declining in new BridgeKitFitFilter[]
        {
            (in BridgeKitContext _) => false,
            (in BridgeKitContext _) => throw new InvalidOperationException("fit boom"),
        })
        {
            Assert.True(ParametricBridgeKits.RegisterKit("fit_viaduct", "Mistlands", true, 8f, 100f, 0f, 30f, 1f, BuildGroundedMarbleViaductPieces,
                fitFilter: declining));
            Assert.False(ParametricBridgeKits.FitsViaduct(cValley, valley, RoadRules.Plain));
            Assert.Equal(BridgeStructures.Kit.DvergrViaduct, BridgeStructures.KitFor(cValley, valley, RoadRules.Plain));
        }
        ParametricBridgeKits.UnregisterKit("fit_viaduct");

        var river = new SyntheticChannelWorld(width: 24f, depth: 4f, bankOver: 2f, biome: Heightmap.Biome.Meadows);

        BridgeKitContext solveCtx = default;
        bool sawSolveCtx = false;
        ParametricBridgeKits.ResetForTests();
        Assert.True(ParametricBridgeKits.RegisterKit("end_info_kit", "Meadows", false, 8f, 100f, 0f, 18f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) => { solveCtx = ctx; sawSolveCtx = true; return BuildGroundedWoodBridgePieces(ctx, g); }));
        _scope.WithWorld(river);
        var cWithEnds = MakeCrossing(river, 24f);
        float cDeckH = BridgeLayout.WoodDeckHeight(cWithEnds, river);
        cWithEnds.FromEnd = new StructureEnds.End(cWithEnds.FromBank, cWithEnds.Direction, cDeckH, steps: 0);
        cWithEnds.ToEnd = new StructureEnds.End(cWithEnds.ToBank, -cWithEnds.Direction, cDeckH, steps: 2);
        Assert.NotEmpty(ParametricBridgeKits.Solve(cWithEnds, river, 7, false, false, RoadRules.Plain));
        Assert.True(sawSolveCtx);
        Assert.False(solveCtx.NearEndHasStairs);
        Assert.True(solveCtx.FarEndHasStairs);
        Assert.True(solveCtx.OverWater);
    }

    // ==================== ENGINE HELPERS & VALIDATOR CONTRACT TESTS ====================

    [Fact]
    public void PrefabMeasurementBoundsAndPierRockPeakHelpersReturnAccurateData()
    {
        Assert.True(ParametricBridgeKits.IsPrefabMeasured("iron_wall_2x2"));
        Assert.True(ParametricBridgeKits.IsPrefabMeasured("iron_floor_2x2"));
        Assert.True(ParametricBridgeKits.IsPrefabMeasured("blackmarble_floor"));
        Assert.True(ParametricBridgeKits.IsPrefabMeasured("wood_floor"));
        Assert.True(ParametricBridgeKits.IsPrefabMeasured("woodiron_pole"));
        Assert.True(ParametricBridgeKits.IsPrefabMeasured("Piece_grausten_floor_2x2"));
        Assert.True(ParametricBridgeKits.IsPrefabMeasured("stave_pole_4m"));
        Assert.True(ParametricBridgeKits.IsPrefabMeasured("piece_icecube"));
        Assert.False(ParametricBridgeKits.IsPrefabMeasured("dverger_demister"));
        Assert.False(ParametricBridgeKits.IsPrefabMeasured("wood_stair"));
        Assert.False(ParametricBridgeKits.IsPrefabMeasured("dvergrprops_wood_stair"));
        Assert.False(ParametricBridgeKits.IsPrefabMeasured("piece_groundtorch_mist"));
        Assert.False(ParametricBridgeKits.IsPrefabMeasured("custom_unmeasured_mod_prefab"));
        Assert.False(ParametricBridgeKits.IsPrefabMeasured(""));

        Assert.True(ParametricBridgeKits.TryGetPrefabBounds("blackmarble_floor", out Vector3 mMin, out Vector3 mMax));
        Assert.Equal(new Vector3(-1f, -0.5f, -1f), mMin);
        Assert.Equal(new Vector3(1f, 0.5f, 1f), mMax);
        Assert.True(ParametricBridgeKits.TryGetPrefabBounds("blackmarble_column_3", out Vector3 cMin, out Vector3 cMax));
        Assert.Equal(new Vector3(-1f, -4f, -1f), cMin);
        Assert.Equal(new Vector3(1f, 4f, 1f), cMax);
        Assert.True(ParametricBridgeKits.TryGetPrefabBounds("woodiron_pole", out Vector3 pMin, out Vector3 pMax));
        Assert.Equal(-1f, pMin.y, 3);
        Assert.Equal(1f, pMax.y, 3);
        Assert.False(ParametricBridgeKits.TryGetPrefabBounds("nonexistent_prefab", out _, out _));

        foreach (float scale in new[] { 0.5f, 1.0f, 1.5f })
        {
            Assert.True(ParametricBridgeKits.TryGetPierRockPeakOffset(scale, out float lx, out float lz, out float topY));
            Assert.True(topY > 8.0f * scale, $"Expected dome peak > 8m*scale, got {topY}");
            float sampled = ParametricBridgeKits.SamplePierRockTop(lx, lz, scale);
            Assert.Equal(topY, sampled, 4);
        }
        Assert.False(ParametricBridgeKits.TryGetPierRockPeakOffset(0f, out _, out _, out _));
        Assert.False(ParametricBridgeKits.TryGetPierRockPeakOffset(-1f, out _, out _, out _));
        Assert.False(ParametricBridgeKits.TryGetPierRockPeakOffset(float.NaN, out _, out _, out _));
        Assert.False(ParametricBridgeKits.TryGetPierRockPeakOffset(10f, out _, out _, out _));
    }

    [Fact]
    public void EvaluateSupportReportsAllStatusCodesAndExactDecodeErrors()
    {
        const float deckH = 40f;
        const float groundY = 34f;
        Func<float, float, float> flatGround = (_, _) => groundY;
        var ctx = new BridgeKitContext { DeckHeight = deckH, IsViaduct = true };

        Assert.True(ParametricBridgeKits.TryGetPierRockPeakOffset(0.5f, out float peakX, out float peakZ, out _));
        BridgePieceSpec[] pieces =
        {
            new(BuriedPieces.PierRockPrefab, 4f - peakZ, -peakX, groundY - 1f, 0f, RoleMound, 1f, 0f, 0f, 0.5f),
            new("blackmarble_2x2x2", 20f, 0f, groundY - 5f, 0f, RolePost),
            new("blackmarble_2x2x2", 12f, 0f, groundY + 0.5f, 0f, RolePost),
            new("blackmarble_2x2x2", 28f, 0f, deckH + 8f, 0f, RoleDeck),
            new("piece_groundtorch_mist", 28f, 0f, deckH + 9.05f, 0f, RoleFlair),
        };

        float[] scores = ParametricBridgeKits.EvaluateSupport(pieces, ctx, flatGround, out int[] statuses, out string? err);
        Assert.Null(err);
        Assert.Equal(pieces.Length, scores.Length);
        Assert.Equal(pieces.Length, statuses.Length);

        Assert.Equal(SupportStatusMound, statuses[0]);
        Assert.True(float.IsNaN(scores[0]));
        Assert.Equal(SupportStatusBuriedPruned, statuses[1]);
        Assert.True(float.IsNaN(scores[1]));
        Assert.Equal(SupportStatusHeld, statuses[2]);
        Assert.True(scores[2] >= 1f);
        Assert.Equal(SupportStatusFalls, statuses[3]);
        Assert.True(scores[3] < 1f);
        Assert.Equal(SupportStatusUnmeasured, statuses[4]);
        Assert.True(float.IsNaN(scores[4]));

        BridgePieceSpec[] badPieces =
        {
            new("wood_floor", 2f, 0f, deckH),
            new("wood_floor", float.NaN, 0f, deckH),
        };
        float[] badScores = ParametricBridgeKits.EvaluateSupport(badPieces, ctx, flatGround, out int[] badStatuses, out string? badErr);
        Assert.Empty(badScores);
        Assert.Equal(2, badStatuses.Length);
        Assert.Equal(SupportStatusInvalid, badStatuses[1]);
        Assert.NotNull(badErr);
        Assert.Contains("piece[1]", badErr!);
    }

    [Fact]
    public void ValidatorContractChecksDetectNavGapIntrusionDeckLipOutOfBoundsUnmeasuredAndLowMargin()
    {
        Assert.True(ParametricBridgeKits.RegisterKit("ignores_navgap", "Meadows", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                BridgeKitContext noGap = ctx;
                noGap.OpenGap = false;
                return BuildGroundedWoodBridgePieces(noGap, g);
            }));
        var navFail = BridgeKitValidator.Validate("ignores_navgap", length: 36f, clearance: 6f, navGap: 12f);
        Assert.False(navFail.Passed);
        Assert.True(navFail.NavGapIntrusionCount > 0, "Expected nav-gap intrusion to be caught");
        Assert.Contains(navFail.FailingPieces, line => line.Contains("nav-gap-intrusion") && line.Contains("u="));
        ParametricBridgeKits.UnregisterKit("ignores_navgap");

        Assert.True(ParametricBridgeKits.RegisterKit("contract_warnings_kit", "Mistlands", true, 8f, 80f, 0f, 24f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                float length = ctx.BuiltLength;
                float deckH = ctx.DeckHeight;
                var list = new List<BridgePieceSpec>();
                for (float u = 1f; u < length; u += 4f)
                {
                    float gy = g(u, 0f);
                    for (float y = deckH - 1f; y >= gy - 1f; y -= 2f)
                        list.Add(new BridgePieceSpec("iron_wall_2x2", u, 0f, y, 0f, RolePost));
                }
                for (float u = 1f; u < length; u += 2f)
                {
                    list.Add(new BridgePieceSpec("iron_floor_2x2", u, 0f, deckH - 0.5f, 0f, RoleBeam));
                    list.Add(new BridgePieceSpec("blackmarble_floor", u, 0f, deckH, 0f, RoleDeck));
                }
                list.Add(new BridgePieceSpec("blackmarble_2x2x2", length + 4f, 0f, deckH - 1f, 0f, RoleBeam));
                list.Add(new BridgePieceSpec("piece_groundtorch_mist", length + 4f, 1.5f, deckH + 1f, 0f, RoleFlair));
                list.Add(new BridgePieceSpec("mod_unmeasured_pillar", 5f, 1.5f, deckH - 1f, 0f, RolePost));
                return list;
            }));

        var warnReport = BridgeKitValidator.Validate("contract_warnings_kit", length: 24f, clearance: 8f, navGap: 0f);
        Assert.False(warnReport.Passed);
        Assert.True(warnReport.ProtrudingEndCount > 0);
        Assert.Contains(warnReport.FailingPieces, f => f.Contains("protruding-end-piece"));
        Assert.True(warnReport.DeckLipWarningCount > 0);
        Assert.True(warnReport.OutOfSpanBoundsCount > 0);
        Assert.True(warnReport.UnmeasuredCount > 0);
        Assert.True(warnReport.UnmeasuredStructuralCount > 0);
        Assert.Contains("mod_unmeasured_pillar", warnReport.UnmeasuredPrefabs);
        Assert.Contains(warnReport.Warnings, w => w.Contains("surface-lip"));
        Assert.Contains(warnReport.Warnings, w => w.Contains("out-of-span-bounds"));
        Assert.Contains(warnReport.Warnings, w => w.Contains("UNMEASURED") && w.Contains("mod_unmeasured_pillar"));
        ParametricBridgeKits.UnregisterKit("contract_warnings_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("floating_diag_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> _) => new[] { new BridgePieceSpec("wood_floor", 14f, 2f, ctx.DeckHeight + 6f, 0f, RoleDeck) }));
        var floatDiag = BridgeKitValidator.Validate("floating_diag_kit", new BridgeKitValidator.ValidationScenario
        {
            Name = "diag_yaw",
            Length = 24f,
            Clearance = 6f,
            CrossingYawDegrees = 37f,
        });
        Assert.False(floatDiag.Passed);
        Assert.Single(floatDiag.FailingPieces);
        Assert.Contains("u=14.0", floatDiag.FailingPieces[0]);
        Assert.Contains("v=2.0", floatDiag.FailingPieces[0]);
        Assert.Contains("[Deck]", floatDiag.FailingPieces[0]);
        Assert.Contains("reason=ungrounded", floatDiag.FailingPieces[0]);
        ParametricBridgeKits.UnregisterKit("floating_diag_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("suite_wood_kit", "Meadows", false, 8f, 80f, 0f, 14f, 1f, BuildGroundedWoodBridgePieces));
        BridgeKitValidator.SuiteReport suite = BridgeKitValidator.ValidateSuite("suite_wood_kit");
        Assert.True(suite.AllPassed, string.Join("\n", suite.TableLines));
        Assert.Equal(10, suite.Scenarios.Count);
        Assert.Contains("SUITE [PASS]", suite.TableLines[0]);
        ParametricBridgeKits.UnregisterKit("suite_wood_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("suite_underdeck_viaduct", "Mistlands", true, 12f, 100f, 2f, 26f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                float length = ctx.BuiltLength;
                float deckH = ctx.DeckHeight;
                float water = ctx.WaterLevel;
                float navStart = ctx.NavGapStart;
                float navEnd = ctx.NavGapEnd;
                bool openDeck = ctx.HasOpenNavGap;
                float swCentre = ctx.ShipWayCentre;
                float swDeckW = ctx.ShipWayDeckWidth;
                float swPierW = ctx.ShipWayPierWidth;
                bool underDeck = !openDeck && swCentre >= 0f && swDeckW == 0f && swPierW > 0f;
                float underHalf = underDeck
                    ? Mathf.Max(swPierW, ParametricBridgeKits.ComputeShipGapWidth(0f, deckH - water).PierGap) * 0.5f + BridgeLayout.FairwayClearance + 0.1f
                    : 0f;
                var list = new List<BridgePieceSpec>();
                for (float u = 0f; u <= length + 0.01f; u += 4f)
                {
                    if (openDeck && u > navStart - 0.01f && u < navEnd + 0.01f) continue;
                    if (underDeck && Mathf.Abs(u - swCentre) < underHalf) continue;
                    float gy = g(u, 0f);
                    for (float y = deckH - 1f; y >= gy - 1.5f; y -= 2f)
                        list.Add(new BridgePieceSpec("iron_wall_2x2", u, 0f, y, 0f, RolePost));
                }
                for (float u = 1f; u < length; u += 2f)
                {
                    if (openDeck && u > navStart - 0.01f && u < navEnd + 0.01f) continue;
                    list.Add(new BridgePieceSpec("iron_floor_2x2", u, 0f, deckH, 0f, RoleDeck));
                }
                return list;
            }));
        BridgeKitValidator.SuiteReport vSuite = BridgeKitValidator.ValidateSuite("suite_underdeck_viaduct");
        Assert.True(vSuite.AllPassed, string.Join("\n", vSuite.TableLines));
        Assert.Equal(11, vSuite.Scenarios.Count);
        ParametricBridgeKits.UnregisterKit("suite_underdeck_viaduct");

        Assert.True(ParametricBridgeKits.RegisterKit("ignores_underdeck_kit", "Mistlands", true, 12f, 100f, 2f, 26f, 1f, BuildGroundedMarbleViaductPieces));
        Assert.True(BridgeKitValidator.TryBuildProfileScenario("ignores_underdeck_kit", "underdeck", out var underSc, out _));
        var underFail = BridgeKitValidator.Validate("ignores_underdeck_kit", underSc);
        Assert.False(underFail.Passed);
        Assert.True(underFail.NavGapIntrusionCount > 0);
        Assert.Contains(underFail.FailingPieces, line => line.Contains("underdeck-pier-intrusion"));
        ParametricBridgeKits.UnregisterKit("ignores_underdeck_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("marginal_wood_kit", "Meadows", false, 8f, 80f, 0f, 18f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                float deckH = ctx.DeckHeight;
                float gy = g(12f, 0f);
                var list = new List<BridgePieceSpec>();
                for (float y = deckH - 1f; y >= gy - 1.5f; y -= 2f)
                    list.Add(new BridgePieceSpec("wood_pole2", 12f, 0f, y, 0f, RolePost));
                list.Add(new BridgePieceSpec("wood_beam", 12f, 0f, deckH - 0.1f, 90f, RoleBeam));
                list.Add(new BridgePieceSpec("wood_beam", 14f, 0f, deckH - 0.1f, 90f, RoleBeam));
                return list;
            }));
        BridgeKitValidator.ValidationReport? lowMarginReport = null;
        foreach (float clr in new[] { 10f, 11f, 12f, 13f, 14f, 15f })
        {
            var rep = BridgeKitValidator.Validate("marginal_wood_kit", length: 24f, clearance: clr, navGap: 0f);
            if (rep.Passed && rep.MinSupportShare >= 1f && rep.MinSupportShare < BridgeKitValidator.LowSupportMarginWarn)
            {
                lowMarginReport = rep;
                break;
            }
        }
        Assert.NotNull(lowMarginReport);
        Assert.Contains(lowMarginReport!.Warnings, w => w.Contains("Low support margin") && w.Contains("at u=") && w.Contains(", v=") && w.Contains(", y="));
        ParametricBridgeKits.UnregisterKit("marginal_wood_kit");
    }

    // ==================== REVIEW FIX REGRESSION TESTS ====================

    [Fact]
    public void CustomViaductWalkOfReturnsWalkForBlackMarbleFloor()
    {
        const float deckH = 44f;
        var customViaductSlab = new StructurePiece
        {
            Kind = StructurePieceKind.ViaductDeck,
            Prefab = "blackmarble_floor",
            Position = new Vector3(10f, deckH - 0.5f, 20f),
            YawDegrees = 90f,
            Kit = BridgeStructures.Kit.CustomViaduct,
        };

        StairSupport.Walk? walk = BridgeStructures.WalkOf(customViaductSlab, float.NaN);
        Assert.NotNull(walk);
        Assert.Equal(deckH, walk!.Value.Walking(0f), 3);
        Assert.Equal(2f, walk.Value.Depth, 3);
        Assert.Equal(2f, walk.Value.Across, 3);
    }

    [Fact]
    public void EveryLayItMayCoversCustomViaductWhenStoredKitIsDvergrViaductAndNotYetBuilt()
    {
        var valley = new SyntheticChannelWorld(width: 32f, depth: -2f, bankOver: 14f, biome: Heightmap.Biome.Mistlands);
        _scope.WithWorld(valley);
        var crossing = MakeCrossing(valley, 32f, valleyJump: true);
        Assert.Equal(BridgeStructures.Kit.DvergrViaduct, crossing.Kit);
        Assert.Null(BuiltBridges.Of(crossing));

        Assert.True(ParametricBridgeKits.RegisterKit("custom_viaduct_lay_check", "Mistlands", isViaduct: true,
            8f, 100f, 0f, 30f, 1f, BuildGroundedMarbleViaductPieces));

        var kitsSeen = BridgeStructures.EveryLayItMay(crossing, valley, RoadRules.Plain)
            .Select(entry => entry.kit)
            .Distinct()
            .ToList();

        Assert.Contains(BridgeStructures.Kit.DvergrViaduct, kitsSeen);
        Assert.Contains(BridgeStructures.Kit.CustomViaduct, kitsSeen);
    }

    [Fact]
    public void MultiKitFallbackFallsThroughFailingHighWeightKitToValidSecondCustomKit()
    {
        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);

        Assert.True(ParametricBridgeKits.RegisterKit("aaa_floating_kit", "Meadows", false, 4f, 80f, 0f, 18f, 10000f,
            (in BridgeKitContext ctx, Func<float, float, float> _) => new[] { new BridgePieceSpec("wood_floor", 12f, 0f, ctx.DeckHeight + 8f, 0f, RoleDeck) }));
        Assert.True(ParametricBridgeKits.RegisterKit("zzz_grounded_kit", "Meadows", false, 4f, 80f, 0f, 18f, 0.01f,
            BuildGroundedWoodBridgePieces));

        var check = BridgeStructures.CheckSupport(crossing, world, BridgeStructures.Kit.Custom, RoadRules.Plain);
        Assert.True(check.FullRead && check.Holds, $"Expected fallback to valid second custom kit (falling={check.Falling})");

        List<StructurePiece> solved = ParametricBridgeKits.Solve(crossing, world, world.GetSeed(), weathered: false, openGap: true, RoadRules.Plain);
        Assert.NotEmpty(solved);
        Assert.Contains(solved, p => p.Prefab == "wood_pole2");

        ParametricBridgeKits.UnregisterKit("aaa_floating_kit");
        Assert.True(ParametricBridgeKits.RegisterKit("aaa_throwing_kit", "Meadows", false, 4f, 80f, 0f, 18f, 10000f,
            (in BridgeKitContext _, Func<float, float, float> _) => throw new InvalidOperationException("kit A failed")));

        var check2 = BridgeStructures.CheckSupport(crossing, world, BridgeStructures.Kit.Custom, RoadRules.Plain);
        Assert.True(check2.FullRead && check2.Holds);
        Assert.NotEmpty(ParametricBridgeKits.Solve(crossing, world, world.GetSeed(), weathered: false, openGap: true, RoadRules.Plain));
    }

    [Fact]
    public void ACustomKitDrawnAmongTheKitsThatFitIsAnyOfTheMatchingCustomKits()
    {
        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        Assert.True(ParametricBridgeKits.RegisterKit("draw_kit_a", "Meadows", false, 4f, 80f, 0f, 18f, 1f, BuildGroundedWoodBridgePieces));
        Assert.True(ParametricBridgeKits.RegisterKit("draw_kit_b", "Meadows", false, 4f, 80f, 0f, 18f, 1f, BuildGroundedWoodBridgePieces));

        var chosen = new HashSet<string>();
        int drawnCustom = 0;
        for (int i = 0; i < 400 && chosen.Count < 2; i++)
        {
            float z = i * 7f;
            var crossing = RoadCrossing.Between(new Vector2(-12f, z), new Vector2(12f, z), world.Water - world.Depth, new Vector2(0f, z), 24f, CrossingKind.Bridge);
            crossing.WaterLevel = world.Water;
            if (BridgeStructures.Drawn(crossing, world, RoadRules.Plain) != BridgeStructures.Kit.Custom) continue;
            drawnCustom++;
            Assert.True(ParametricBridgeKits.TryMatch(crossing, world, RoadRules.Plain, isViaduct: false, out RegisteredKit? kit));
            chosen.Add(kit!.Id);
        }
        Assert.True(drawnCustom > 0);
        Assert.Equal(new[] { "draw_kit_a", "draw_kit_b" }, chosen.OrderBy(id => id));
    }

    [Fact]
    public void AGenerationStartRegistersTheBuiltInKitsAsTheSettingSaysOnOrOff()
    {
        BridgeKits.BuiltInCustomBridgeKits.Enabled = true;
        ParametricBridgeKits.PrepareForGeneration();
        Assert.Equal(BridgeKits.BuiltInCustomBridgeKits.TotalKitCount, ParametricBridgeKits.ListKits().Length);

        // Turned off while a generation runs: its kits stay until the next generation starts.
        BridgeKits.BuiltInCustomBridgeKits.Enabled = false;
        Assert.Equal(BridgeKits.BuiltInCustomBridgeKits.TotalKitCount, ParametricBridgeKits.ListKits().Length);
        ParametricBridgeKits.PrepareForGeneration();
        Assert.Empty(ParametricBridgeKits.ListKits());

        BridgeKits.BuiltInCustomBridgeKits.Enabled = true;
        ParametricBridgeKits.PrepareForGeneration();
        BridgeKits.BuiltInCustomBridgeKits.Enabled = false;
        ParametricBridgeKits.ResetWorldState();
        Assert.Empty(ParametricBridgeKits.ListKits());
    }

    [Fact]
    public void CtxNavGapContractRespectsUnderDeckSailingAndFairwayClearance()
    {
        var world = new SyntheticChannelWorld(width: 36f, depth: 4f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 36f);
        float deckH = BridgeLayout.WoodDeckHeight(crossing, world);
        Func<Vector2, float> groundAt = p => world.GetHeight(p.x, p.y);
        Func<int, int, float> verts = (x, z) => world.GetHeight(x, z);

        BridgeKitContext capturedUnderDeck = default;
        BridgeKitContext capturedOpenDeck = default;
        bool sawUnder = false, sawOpen = false;

        Assert.True(ParametricBridgeKits.RegisterKit("nav_probe", "Meadows", false, 4f, 80f, 0f, 18f, 1f, (in BridgeKitContext ctx, Func<float, float, float> g) =>
        {
            if (ctx.ShipWayDeckWidth == 0f) { capturedUnderDeck = ctx; sawUnder = true; }
            else { capturedOpenDeck = ctx; sawOpen = true; }
            return BuildGroundedWoodBridgePieces(ctx, g);
        }));
        Assert.True(ParametricBridgeKits.TryGetKit("nav_probe", out var kit));

        var underDeckWay = new BridgeLayout.ShipWay(18f, deckWidth: 0f, pierWidth: 10f);
        ParametricBridgeKits.SolveOnGround(kit!, crossing, 1, deckH, Heightmap.Biome.Meadows, groundAt, verts, underDeckWay,
            weathered: false, openGap: true, out _);
        Assert.True(sawUnder);
        Assert.Equal(-1f, capturedUnderDeck.NavGapStart);
        Assert.Equal(-1f, capturedUnderDeck.NavGapEnd);
        Assert.Equal(0f, capturedUnderDeck.ShipWayDeckWidth);
        Assert.Equal(10f, capturedUnderDeck.ShipWayPierWidth);

        var openDeckWay = new BridgeLayout.ShipWay(18f, deckWidth: 8f, pierWidth: 10f);
        ParametricBridgeKits.SolveOnGround(kit!, crossing, 1, deckH, Heightmap.Biome.Meadows, groundAt, verts, openDeckWay,
            weathered: false, openGap: true, out _);
        Assert.True(sawOpen);
        float expectedHalf = 8f * 0.5f + BridgeLayout.FairwayClearance;
        Assert.Equal(18f - expectedHalf, capturedOpenDeck.NavGapStart, 4);
        Assert.Equal(18f + expectedHalf, capturedOpenDeck.NavGapEnd, 4);
    }

    [Fact]
    public void NullGuardsFitFilterIsolationAndSymmetricBiomeMatchingHold()
    {
        Assert.False(ParametricBridgeKits.TryGetKit(null, out var nullKit));
        Assert.Null(nullKit);
        Assert.False(ParametricBridgeKits.TryGetKit("   ", out _));
        Assert.False(BridgeKitValidator.TrySolveForPreview(null, null, null, RoadRules.Plain, 30f, out _, out string? prevErr));
        Assert.NotNull(prevErr);

        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);
        float seenBySecond = float.NaN;
        Assert.True(ParametricBridgeKits.RegisterKit("fit_mutator_1", "Meadows", false, 4f, 80f, 0f, 18f, 1f,
            BuildGroundedWoodBridgePieces, fitFilter: (in BridgeKitContext ctx) => ctx.MaxPierHeight > 0f));
        Assert.True(ParametricBridgeKits.RegisterKit("fit_observer_2", "Meadows", false, 4f, 80f, 0f, 18f, 1f,
            BuildGroundedWoodBridgePieces, fitFilter: (in BridgeKitContext ctx) => { seenBySecond = ctx.BuiltLength; return true; }));
        Assert.True(ParametricBridgeKits.Fits(crossing, world, RoadRules.Plain));
        Assert.Equal(BridgeLayout.BuiltLength(crossing.Width), seenBySecond, 3);

        ParametricBridgeKits.ResetForTests();
        Assert.True(ParametricBridgeKits.RegisterKit("bf_only", "BlackForest", false, 4f, 80f, 0f, 18f, 1f, BuildGroundedWoodBridgePieces));
        var borderWorld = new BorderBiomeWorld();
        _scope.WithWorld(borderWorld);
        var cForward = RoadCrossing.Between(new Vector2(-12f, 0f), new Vector2(12f, 0f), RoadWater.Surface - 2f, new Vector2(0f, 0f), 24f, CrossingKind.Bridge);
        cForward.WaterLevel = RoadWater.Surface;
        var cReverse = RoadCrossing.Between(new Vector2(12f, 0f), new Vector2(-12f, 0f), RoadWater.Surface - 2f, new Vector2(0f, 0f), 24f, CrossingKind.Bridge);
        cReverse.WaterLevel = RoadWater.Surface;
        Assert.Equal(
            ParametricBridgeKits.Fits(cForward, borderWorld, RoadRules.Plain),
            ParametricBridgeKits.Fits(cReverse, borderWorld, RoadRules.Plain));
        Assert.True(ParametricBridgeKits.Fits(cForward, borderWorld, RoadRules.Plain));
    }

    [Fact]
    public void ValidatorChecks3DShipBandsForTallTowersOverheadCatwalksAndOffCenterChannels()
    {
        Func<float, BridgeKitSolver> makeTowerKit = towerHalfOffset => (in BridgeKitContext ctx, Func<float, float, float> g) =>
        {
            float length = ctx.BuiltLength;
            float water = ctx.WaterLevel;
            float centre = ctx.ShipWayCentre >= 0f ? ctx.ShipWayCentre : length * 0.5f;
            float leftTower = centre - towerHalfOffset;
            float rightTower = centre + towerHalfOffset;
            var list = new List<BridgePieceSpec>();

            foreach (float tu in new[] { leftTower, rightTower })
            {
                float gy = g(tu, 0f);
                for (float y = water + 7.5f; y >= gy - 1.5f; y -= 2f)
                    list.Add(new BridgePieceSpec("woodiron_pole", tu, 0f, y, 0f, RolePost));
            }
            return list;
        };

        var narrowTowerScenario = new BridgeKitValidator.ValidationScenario
        {
            Name = "yardarm_check",
            Length = 40f,
            Clearance = 6f,
            NavGap = Ships.NarrowestWay,
        };

        Assert.True(ParametricBridgeKits.RegisterKit("narrow_tower_kit", "Meadows", false, 8f, 80f, 0f, 20f, 1f, makeTowerKit(6.2f)));
        var yardFail = BridgeKitValidator.Validate("narrow_tower_kit", narrowTowerScenario);
        Assert.False(yardFail.Passed);
        Assert.True(yardFail.NavGapIntrusionCount > 0);
        Assert.Contains(yardFail.FailingPieces, line => line.Contains("yardarm") && line.Contains("nav-gap-intrusion"));
        ParametricBridgeKits.UnregisterKit("narrow_tower_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("wide_tower_kit", "Meadows", false, 8f, 80f, 0f, 20f, 1f, makeTowerKit(8.2f)));
        var yardPass = BridgeKitValidator.Validate("wide_tower_kit", narrowTowerScenario);
        Assert.True(yardPass.Passed, string.Join("\n", yardPass.SummaryLines));
        Assert.Equal(0, yardPass.NavGapIntrusionCount);
        ParametricBridgeKits.UnregisterKit("wide_tower_kit");

        Func<float, BridgeKitSolver> makeCatwalkKit = catwalkOverWater => (in BridgeKitContext ctx, Func<float, float, float> g) =>
        {
            float length = ctx.BuiltLength;
            float water = ctx.WaterLevel;
            float centre = ctx.ShipWayCentre >= 0f ? ctx.ShipWayCentre : length * 0.5f;
            float catY = water + catwalkOverWater;
            float leftU = centre - 8f;
            float rightU = centre + 8f;
            var list = new List<BridgePieceSpec>();

            foreach (float tu in new[] { leftU, rightU })
            {
                float gy = g(tu, 0f);
                for (float y = catY - 1f; y >= gy - 1.5f; y -= 2f)
                    list.Add(new BridgePieceSpec("woodiron_pole", tu, 0f, y, 0f, RolePost));
            }
            for (float u = leftU + 1f; u < rightU; u += 2f)
                list.Add(new BridgePieceSpec("woodiron_beam", u, 0f, catY, 90f, RoleBeam));
            return list;
        };

        Assert.True(ParametricBridgeKits.RegisterKit("low_catwalk_kit", "Meadows", false, 8f, 80f, 0f, 24f, 1f, makeCatwalkKit(9.5f)));
        var mastFail = BridgeKitValidator.Validate("low_catwalk_kit", narrowTowerScenario);
        Assert.False(mastFail.Passed);
        Assert.True(mastFail.NavGapIntrusionCount > 0);
        Assert.Contains(mastFail.FailingPieces, line => line.Contains("masthead"));
        ParametricBridgeKits.UnregisterKit("low_catwalk_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("high_catwalk_kit", "Meadows", false, 8f, 80f, 0f, 24f, 1f, makeCatwalkKit(11.5f)));
        var mastPass = BridgeKitValidator.Validate("high_catwalk_kit", narrowTowerScenario);
        Assert.True(mastPass.Passed, string.Join("\n", mastPass.SummaryLines));
        Assert.Equal(0, mastPass.NavGapIntrusionCount);
        ParametricBridgeKits.UnregisterKit("high_catwalk_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("hardcoded_center_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                BridgeKitContext forged = ctx;
                float halfGap = (ctx.NavGapEnd - ctx.NavGapStart) * 0.5f;
                if (halfGap > 0f)
                {
                    forged.NavGapStart = ctx.BuiltLength * 0.5f - halfGap;
                    forged.NavGapEnd = ctx.BuiltLength * 0.5f + halfGap;
                }
                return BuildGroundedWoodBridgePieces(forged, g);
            }));
        Assert.True(BridgeKitValidator.TryBuildProfileScenario("hardcoded_center_kit", "offcenter", out var offSc, out string? offErr), offErr);
        Assert.Equal(16f, offSc.ShipWayCentre);
        var offFail = BridgeKitValidator.Validate("hardcoded_center_kit", offSc);
        Assert.False(offFail.Passed);
        Assert.True(offFail.NavGapIntrusionCount > 0);
        Assert.Contains(offFail.FailingPieces, line => line.Contains("hull"));
        ParametricBridgeKits.UnregisterKit("hardcoded_center_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("aligned_offcenter_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f, BuildGroundedWoodBridgePieces));
        Assert.True(BridgeKitValidator.TryBuildProfileScenario("aligned_offcenter_kit", "offcenter", out var offSc2, out _));
        var offPass = BridgeKitValidator.Validate("aligned_offcenter_kit", offSc2);
        Assert.True(offPass.Passed, string.Join("\n", offPass.SummaryLines));
        Assert.Equal(0, offPass.NavGapIntrusionCount);
        ParametricBridgeKits.UnregisterKit("aligned_offcenter_kit");
    }

    [Fact]
    public void CustomAndCustomViaduct_AlignToNearAndFarEdges_AndMateCleanlyWithDeckFlightStairs()
    {
        var valley = new SyntheticChannelWorld(width: 48f, depth: -2f, bankOver: 18f, biome: Heightmap.Biome.Mistlands);
        _scope.WithWorld(valley);
        var cViaduct = MakeCrossing(valley, 48f, valleyJump: true);
        var (vNearEdge, vFarEdge) = DvergrViaduct.EdgesOf(cViaduct, valley);
        float vNearAlong = cViaduct.Along(vNearEdge);
        float vFarAlong = cViaduct.Along(vFarEdge);
        Assert.Equal(-1f, vNearAlong, 3);
        Assert.Equal(49f, vFarAlong, 3);

        float vDeckH = DvergrViaduct.DeckHeight(cViaduct, valley, RoadRules.Plain);
        cViaduct.FromEnd = new StructureEnds.End(vNearEdge, cViaduct.Direction, vDeckH, steps: 0);
        cViaduct.ToEnd = new StructureEnds.End(vFarEdge, -cViaduct.Direction, vDeckH, steps: 2);

        BridgeKitContext viaductCtx = default;
        bool sawViaductCtx = false;
        Assert.True(ParametricBridgeKits.RegisterKit("aligned_viaduct_kit", "Mistlands", isViaduct: true, 8f, 120f, 0f, 26f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                viaductCtx = ctx;
                sawViaductCtx = true;
                return BuildGroundedMarbleViaductPieces(ctx, g);
            }));

        List<StructurePiece> vPieces = ParametricBridgeKits.SolveViaduct(cViaduct, valley, 101, weathered: false, openGap: false, RoadRules.Plain);
        Assert.NotEmpty(vPieces);
        Assert.True(sawViaductCtx);
        Assert.Equal(50f, viaductCtx.BuiltLength, 3);
        Assert.Equal(0f, viaductCtx.NearEdgeAlong, 3);
        Assert.Equal(50f, viaductCtx.FarEdgeAlong, 3);
        Assert.False(viaductCtx.NearEndHasStairs);
        Assert.True(viaductCtx.FarEndHasStairs);

        var vDecks = vPieces.Where(p => p.Kind == StructurePieceKind.ViaductDeck).ToList();
        Assert.NotEmpty(vDecks);
        float minDeckEdge = vDecks.Min(p => cViaduct.Along(new Vector2(p.Position.x, p.Position.z)) - 1f);
        float maxDeckEdge = vDecks.Max(p => cViaduct.Along(new Vector2(p.Position.x, p.Position.z)) + 1f);
        Assert.Equal(vNearAlong, minDeckEdge, 3);
        Assert.Equal(vFarAlong, maxDeckEdge, 3);

        var vCheck = BridgeStructures.CheckSupport(cViaduct, valley, BridgeStructures.Kit.CustomViaduct, RoadRules.Plain);
        Assert.True(vCheck.FullRead && vCheck.Holds, $"CustomViaduct failed support: falling={vCheck.Falling} weakest={vCheck.Weakest:F2}");

        var asymWorld = new AsymBankChannelWorld(width: 24f, depth: 3f, nearBankOver: 3.0f, farBankOver: 1.0f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(asymWorld);
        var cBridge = RoadCrossing.Between(new Vector2(-12f, 0f), new Vector2(12f, 0f), asymWorld.Water - 3f, new Vector2(0f, 0f), 24f, CrossingKind.Bridge);
        cBridge.WaterLevel = asymWorld.Water;
        cBridge.FromIndex = 1;
        cBridge.ToIndex = 2;
        var path = new List<Vector2> { new(-48f, 0f), cBridge.FromBank, cBridge.ToBank, new(48f, 0f) };
        Assert.Null(StructureEnds.MeetEnds(path, new List<RoadCrossing> { cBridge }, asymWorld, RoadConstants.TerrainDeltaMax, RoadRules.Plain, null));

        Assert.True(cBridge.FromEnd is StructureEnds.End bNear && bNear.IsStructure);
        Assert.True(cBridge.ToEnd is StructureEnds.End bFar && bFar.IsStructure);
        Assert.NotNull(cBridge.ToEnd!.Value.Flight);
        Assert.Contains(cBridge.ToEnd.Value.Flight!.Plan.Pieces, p => p.Kind == StairPieceKind.Stair);

        var flightRuns = RoadNetworkGenerator.DeckFlightRuns(new[] { cBridge }, Array.Empty<RoadSpatialGrid.PlannedPath>());
        Assert.NotEmpty(flightRuns);
        foreach (var fr in flightRuns)
            StairStructures.Add(fr.run);

        BridgeKitContext bridgeCtxLive = default;
        bool sawBridgeLive = false;
        Assert.True(ParametricBridgeKits.RegisterKit("aligned_bridge_kit", "Meadows", isViaduct: false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                bridgeCtxLive = ctx;
                sawBridgeLive = true;
                return BuildGroundedWoodBridgePieces(ctx, g);
            }));

        List<StructurePiece> bPieces = ParametricBridgeKits.Solve(cBridge, asymWorld, 202, weathered: false, openGap: false, RoadRules.Plain);
        Assert.NotEmpty(bPieces);
        Assert.True(sawBridgeLive);
        Assert.True(bridgeCtxLive.FarEndHasStairs);

        var bDecks = bPieces.Where(p => p.Kind == StructurePieceKind.Deck).ToList();
        float bMinEdge = bDecks.Min(p => cBridge.Along(new Vector2(p.Position.x, p.Position.z)) - 1f);
        float bMaxEdge = bDecks.Max(p => cBridge.Along(new Vector2(p.Position.x, p.Position.z)) + 1f);
        Assert.Equal(cBridge.Along(cBridge.FromEnd!.Value.Edge), bMinEdge, 3);
        Assert.Equal(cBridge.Along(cBridge.ToEnd!.Value.Edge), bMaxEdge, 3);

        var bCheck = BridgeStructures.CheckSupport(cBridge, asymWorld, BridgeStructures.Kit.Custom, RoadRules.Plain);
        Assert.True(bCheck.FullRead && bCheck.Holds);

        StructureEnds.End reloadedFar = new(cBridge.ToEnd.Value.Edge, cBridge.ToEnd.Value.Up, cBridge.ToEnd.Value.Height, steps: 0);
        cBridge.ToEnd = reloadedFar;
        BridgeKitContext bridgeCtxReloaded = default;
        bool sawBridgeReloaded = false;
        Assert.True(ParametricBridgeKits.RegisterKit("aligned_bridge_kit", "Meadows", isViaduct: false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                bridgeCtxReloaded = ctx;
                sawBridgeReloaded = true;
                return BuildGroundedWoodBridgePieces(ctx, g);
            }));
        Assert.NotEmpty(ParametricBridgeKits.Solve(cBridge, asymWorld, 202, weathered: false, openGap: false, RoadRules.Plain));
        Assert.True(sawBridgeReloaded);
        Assert.True(bridgeCtxReloaded.FarEndHasStairs);
    }

    [Fact]
    public void CtxRowStairsFlagsDistinguishStraightOutStairsFromSideExitRowStairs()
    {
        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);
        float deckH = BridgeLayout.WoodDeckHeight(crossing, world);

        crossing.FromEnd = new StructureEnds.End(crossing.FromBank, crossing.Direction, deckH, steps: 2, rowStairs: false);
        crossing.ToEnd = new StructureEnds.End(crossing.ToBank, -crossing.Direction, deckH, steps: 0, rowStairs: true);

        BridgeKitContext captured = default;
        bool sawCaptured = false;
        Assert.True(ParametricBridgeKits.RegisterKit("row_stairs_probe", "Meadows", false, 8f, 80f, 0f, 16f, 1f, (in BridgeKitContext ctx, Func<float, float, float> g) =>
        {
            captured = ctx;
            sawCaptured = true;
            return BuildGroundedWoodBridgePieces(ctx, g);
        }));

        Assert.NotEmpty(ParametricBridgeKits.Solve(crossing, world, 11, weathered: false, openGap: false, RoadRules.Plain));
        Assert.True(sawCaptured);
        Assert.True(captured.NearEndHasStairs);
        Assert.False(captured.NearEndRowStairs);
        Assert.True(captured.FarEndHasStairs);
        Assert.True(captured.FarEndRowStairs);
    }

    [Fact]
    public void ValidatorGuardsProtrudingEndPiecesInvertedRoofsAndAcceptsHighArchOverShipBridge()
    {
        Assert.True(ParametricBridgeKits.RegisterKit("protruding_stair_parapet", "Meadows", false, 8f, 80f, 0f, 16f, 1f, (in BridgeKitContext ctx, Func<float, float, float> g) =>
        {
            var pcs = new List<BridgePieceSpec>(BuildGroundedWoodBridgePieces(ctx, g));
            pcs.Add(new BridgePieceSpec("wood_beam", -0.8f, -1.5f, ctx.DeckHeight + 0.5f, 90f, RoleParapet));
            return pcs;
        }));
        Assert.True(BridgeKitValidator.TryBuildProfileScenario("protruding_stair_parapet", "stairs", out var stairSc, out _));
        var protFail = BridgeKitValidator.Validate("protruding_stair_parapet", stairSc);
        Assert.False(protFail.Passed);
        Assert.True(protFail.ProtrudingEndCount > 0);
        Assert.Contains(protFail.FailingPieces, line => line.Contains("protruding-end-piece"));
        ParametricBridgeKits.UnregisterKit("protruding_stair_parapet");

        Assert.True(ParametricBridgeKits.RegisterKit("inverted_roof_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f, (in BridgeKitContext ctx, Func<float, float, float> g) =>
        {
            var pcs = new List<BridgePieceSpec>(BuildGroundedWoodBridgePieces(ctx, g));
            float deckH = ctx.DeckHeight;
            pcs.Add(new BridgePieceSpec("wood_roof_45", 10f, -2.0f, deckH + 3.0f, 90f, RoleFlair));
            pcs.Add(new BridgePieceSpec("darkwood_roof_45", 10f, 2.0f, deckH + 3.0f, -90f, RoleFlair));
            pcs.Add(new BridgePieceSpec("piece_grausten_roof_45", 14f, -2.0f, deckH + 3.0f, 90f, RoleFlair));
            return pcs;
        }));
        var invRep = BridgeKitValidator.Validate("inverted_roof_kit", new BridgeKitValidator.ValidationScenario
        {
            Name = "inverted_roof_diag",
            Length = 24f,
            Clearance = 6f,
            CrossingYawDegrees = 37f,
        });
        Assert.False(invRep.Passed);
        Assert.Equal(3, invRep.InvertedRoofCount);
        Assert.Contains(invRep.FailingPieces, line => line.Contains("Inverted roof slope"));
        ParametricBridgeKits.UnregisterKit("inverted_roof_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("peaked_roof_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f, (in BridgeKitContext ctx, Func<float, float, float> g) =>
        {
            var pcs = new List<BridgePieceSpec>(BuildGroundedWoodBridgePieces(ctx, g));
            float deckH = ctx.DeckHeight;
            pcs.Add(new BridgePieceSpec("wood_pole2", 10f, -2f, deckH + 1.0f, 0f, RoleRailingPost));
            pcs.Add(new BridgePieceSpec("wood_pole2", 10f, 2f, deckH + 1.0f, 0f, RoleRailingPost));
            pcs.Add(new BridgePieceSpec("wood_pole2", 10f, -2f, deckH + 3.0f, 0f, RoleRailingPost));
            pcs.Add(new BridgePieceSpec("wood_pole2", 10f, 2f, deckH + 3.0f, 0f, RoleRailingPost));
            pcs.Add(new BridgePieceSpec("wood_beam", 10f, -2f, deckH + 3.8f, 0f, RoleParapet));
            pcs.Add(new BridgePieceSpec("wood_beam", 10f, 2f, deckH + 3.8f, 0f, RoleParapet));
            pcs.Add(new BridgePieceSpec("wood_roof_45", 10f, -2.0f, deckH + 3.8f, -90f, RoleFlair));
            pcs.Add(new BridgePieceSpec("wood_roof_45", 10f, 2.0f, deckH + 3.8f, 90f, RoleFlair));
            pcs.Add(new BridgePieceSpec("wood_roof_top_45", 10f, 0.0f, deckH + 4.8f, 90f, RoleFlair));
            return pcs;
        }));
        var peakRep = BridgeKitValidator.Validate("peaked_roof_kit", new BridgeKitValidator.ValidationScenario
        {
            Name = "peaked_roof_diag",
            Length = 24f,
            Clearance = 6f,
            CrossingYawDegrees = 37f,
        });
        Assert.True(peakRep.Passed, string.Join("\n", peakRep.SummaryLines));
        Assert.Equal(0, peakRep.InvertedRoofCount);
        Assert.Equal(0, peakRep.HeadroomFailureCount);
        ParametricBridgeKits.UnregisterKit("peaked_roof_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("synthetic_high_arch", "Meadows", false, 64f, 120f, 0f, 20f, 1f, (in BridgeKitContext ctx, Func<float, float, float> g) =>
        {
            float length = ctx.BuiltLength;
            float deckH = ctx.DeckHeight;
            float water = ctx.WaterLevel;
            int steps = Mathf.CeilToInt(Mathf.Max(4f, water + 13.5f - deckH));
            float topY = deckH + steps;
            var list = new List<BridgePieceSpec>();

            void AddIronPier(float pu, float topPierY)
            {
                foreach (float v in new[] { -1.5f, 1.5f })
                {
                    float gy = g(pu, v);
                    if (float.IsNaN(gy)) gy = deckH - 6f;
                    for (float y = topPierY - 1.0f; y >= gy - 1.5f; y -= 2f)
                        list.Add(new BridgePieceSpec("woodiron_pole", pu, v, y, 0f, RolePost));
                }
                list.Add(new BridgePieceSpec("woodiron_beam", pu, -0.75f, topPierY - 0.15f, 0f, RoleBeam));
                list.Add(new BridgePieceSpec("woodiron_beam", pu, 0.75f, topPierY - 0.15f, 0f, RoleBeam));
            }

            AddIronPier(0f, deckH);
            AddIronPier(length, deckH);
            foreach (float u in new[] { 1f, length - 1f })
            {
                list.Add(new BridgePieceSpec("woodiron_beam", u, -1.5f, deckH - 0.15f, 90f, RoleBeam));
                list.Add(new BridgePieceSpec("woodiron_beam", u, 1.5f, deckH - 0.15f, 90f, RoleBeam));
                list.Add(new BridgePieceSpec("wood_floor", u, -1.0f, deckH, 0f, RoleDeck));
                list.Add(new BridgePieceSpec("wood_floor", u, 1.0f, deckH, 0f, RoleDeck));
            }

            float nearRampEnd = 2f + 2f * steps;
            float farRampStart = length - 2f - 2f * steps;
            for (int k = 0; k < steps; k++)
            {
                float stepY = deckH + k;
                float uNear = 3f + 2f * k;
                float uFar = length - 3f - 2f * k;

                float jointNear = 2f + 2f * k;
                float jointFar = length - 2f - 2f * k;
                if (k % 2 == 0 && jointNear <= length * 0.5f - 10f) AddIronPier(jointNear, stepY);
                if (k % 2 == 0 && jointFar >= length * 0.5f + 10f) AddIronPier(jointFar, stepY);

                foreach (float v in new[] { -2f, -1.0f, 1.0f, 2f })
                {
                    list.Add(new BridgePieceSpec("woodiron_beam", uNear, v, stepY - 0.15f, 90f, RoleBeam));
                    list.Add(new BridgePieceSpec("woodiron_beam", uFar, v, stepY - 0.15f, 90f, RoleBeam));
                }
                foreach (float v in new[] { -2f, 2f })
                {
                    list.Add(new BridgePieceSpec("woodiron_pole", uNear + 1f, v, stepY + 0.5f, 0f, RolePost));
                    list.Add(new BridgePieceSpec("woodiron_pole", uFar - 1f, v, stepY + 0.5f, 0f, RolePost));
                }
                list.Add(new BridgePieceSpec("stone_stair", uNear, -1.0f, stepY, 180f, RoleDeck));
                list.Add(new BridgePieceSpec("stone_stair", uNear, 1.0f, stepY, 180f, RoleDeck));
                list.Add(new BridgePieceSpec("stone_stair", uFar, -1.0f, stepY, 0f, RoleDeck));
                list.Add(new BridgePieceSpec("stone_stair", uFar, 1.0f, stepY, 0f, RoleDeck));
            }

            for (float u = nearRampEnd + 1f; u < farRampStart; u += 2f)
            {
                foreach (float v in new[] { -1.5f, -1.0f, 1.0f, 1.5f })
                    list.Add(new BridgePieceSpec("woodiron_beam", u, v, topY - 0.15f, 90f, RoleBeam));
                list.Add(new BridgePieceSpec("wood_floor", u, -1.0f, topY, 0f, RoleDeck));
                list.Add(new BridgePieceSpec("wood_floor", u, 1.0f, topY, 0f, RoleDeck));
            }
            return list;
        }, isHighArch: true));
        Assert.True(BridgeKitValidator.TryBuildProfileScenario("synthetic_high_arch", "navgap", out var archNavSc, out _));
        var archRep = BridgeKitValidator.Validate("synthetic_high_arch", archNavSc);
        Assert.True(archRep.Passed, string.Join("\n", archRep.SummaryLines));
        Assert.Equal(0, archRep.NavGapIntrusionCount);
        Assert.Equal(0, archRep.DeckLipWarningCount);
        Assert.Equal(0, archRep.FailingCount);
        Assert.Empty(archRep.Warnings);
        ParametricBridgeKits.UnregisterKit("synthetic_high_arch");
    }

    [Fact]
    public void EngineUpgrades_ComOffsetShipBandsWoodStairAndValidatorGuards()
    {
        Assert.True(ParametricBridgeKits.TryGetPrefabComOffset("Piece_flametal_pillar", out Vector3 flamCom));
        Assert.Equal(new Vector3(0f, 1f, 0f), flamCom);
        Assert.True(ParametricBridgeKits.TryGetPrefabComOffset("stave_pole_4m", out Vector3 staveCom));
        Assert.Equal(Vector3.zero, staveCom);
        Assert.True(ParametricBridgeKits.TryGetPrefabComOffset("stone_arch", out Vector3 archCom));
        Assert.Equal(new Vector3(0.6f, 0f, 0f), archCom);
        Assert.True(ParametricBridgeKits.TryGetPrefabComOffset("wood_stair", out Vector3 stairCom));
        Assert.Equal(new Vector3(0f, 0.5f, 0f), stairCom);
        Assert.True(ParametricBridgeKits.TryGetPrefabComOffset("piece_brazierfloor01", out _));
        Assert.False(ParametricBridgeKits.TryGetPrefabComOffset("no_such_prefab", out _));
        Assert.False(ParametricBridgeKits.TryGetPrefabComOffset("", out _));

        float[] bands = ParametricBridgeKits.GetShipBands();
        Assert.Equal(Ships.RiverShip.Bands.Length * 3, bands.Length);
        Assert.Equal(-1f, bands[0], 3);
        Assert.Equal(4f, bands[1], 3);
        Assert.Equal(5.9f, bands[2], 3);
        Assert.Equal(8f, bands[6], 3);
        Assert.Equal(9f, bands[7], 3);
        Assert.Equal(7.6f, bands[8], 3);

        Assert.False(ParametricBridgeKits.TryCheckShipClearance(25f, 27f, 8.2f, 8.8f, 32f));
        Assert.True(ParametricBridgeKits.TryCheckShipClearance(22f, 24f, 8.2f, 8.8f, 32f));
        Assert.True(ParametricBridgeKits.TryCheckShipClearance(28f, 36f, 12.5f, 13.5f, 32f));
        Assert.False(ParametricBridgeKits.TryCheckShipClearance(35f, 30f, 12f, 13f, 32f));
        Assert.False(ParametricBridgeKits.TryCheckShipClearance(float.NaN, 30f, 12f, 13f, 32f));

        Assert.True(BuriedPieces.DataOf("wood_stair", out BuriedPieces.Measured coreWs) && !coreWs.Material.HasValue);
        Assert.False(ParametricBridgeKits.IsPrefabMeasured("wood_stair"));
        Assert.False(ParametricBridgeKits.IsPrefabMeasured("dvergrprops_wood_stair"));

        var evalCtx = new BridgeKitContext { DeckHeight = 32f };
        BridgePieceSpec[] woodStairProbe =
        {
            new("wood_stair", 4f, 0f, 30f, 180f, RoleDeck),
            new("wood_stair", 14f, 0f, 40f, 180f, RoleDeck),
        };
        float[] wsScores = ParametricBridgeKits.EvaluateSupport(woodStairProbe, evalCtx, (_, _) => 30f, out int[] wsStatuses, out string? wsErr);
        Assert.Null(wsErr);
        // A staircase piece is not read by the support rule, as every kit's end stairs are not.
        Assert.Equal(SupportStatusUnmeasured, wsStatuses[0]);
        Assert.Equal(SupportStatusUnmeasured, wsStatuses[1]);

        IReadOnlyList<BridgePieceSpec> BuildTestRampedWoodBridge(in BridgeKitContext ctx, Func<float, float, float> g, bool brokenJump, float lintelOffsetY)
        {
            float deckH = ctx.DeckHeight;
            var list = new List<BridgePieceSpec>();
            for (float u = 0f; u <= 20f; u += 4f)
            {
                float surf = u <= 2f || u >= 18f ? deckH : (u <= 6f ? deckH + (u - 2f) * 0.5f : (u >= 14f ? deckH + (18f - u) * 0.5f : deckH + 2f));
                for (float v = -1.5f; v <= 1.5f; v += 3f)
                {
                    float gy = g(u, v);
                    for (float y = surf - 1f; y >= gy - 1.5f; y -= 2f)
                        list.Add(new BridgePieceSpec("woodiron_pole", u, v, y, 0f, RolePost));
                }
                list.Add(new BridgePieceSpec("woodiron_beam", u, -1f, surf - 0.15f, 0f, RoleBeam));
                list.Add(new BridgePieceSpec("woodiron_beam", u, 1f, surf - 0.15f, 0f, RoleBeam));
            }
            foreach (float u in new[] { 1f, 19f })
            {
                list.Add(new BridgePieceSpec("woodiron_beam", u, -1.5f, deckH - 0.15f, 90f, RoleBeam));
                list.Add(new BridgePieceSpec("woodiron_beam", u, 1.5f, deckH - 0.15f, 90f, RoleBeam));
                list.Add(new BridgePieceSpec("wood_floor", u, -1f, deckH, 0f, RoleDeck));
                list.Add(new BridgePieceSpec("wood_floor", u, 1f, deckH, 0f, RoleDeck));
            }
            for (int k = 0; k < 2; k++)
            {
                float sy = deckH + k + (brokenJump && k == 1 ? 1.5f : 0f);
                float uN = 3f + 2f * k;
                float uF = 17f - 2f * k;
                foreach (float uu in new[] { uN, uF })
                {
                    list.Add(new BridgePieceSpec("woodiron_beam", uu, -1.5f, sy - 0.15f, 90f, RoleBeam));
                    list.Add(new BridgePieceSpec("woodiron_beam", uu, 1.5f, sy - 0.15f, 90f, RoleBeam));
                    list.Add(new BridgePieceSpec("woodiron_beam", uu, -1f, sy - 0.15f, 0f, RoleBeam));
                    list.Add(new BridgePieceSpec("woodiron_beam", uu, 1f, sy - 0.15f, 0f, RoleBeam));
                }
                list.Add(new BridgePieceSpec("wood_stair", uN, -1f, sy, 180f, RoleDeck));
                list.Add(new BridgePieceSpec("wood_stair", uN, 1f, sy, 180f, RoleDeck));
                list.Add(new BridgePieceSpec("wood_stair", uF, -1f, deckH + k, 0f, RoleDeck));
                list.Add(new BridgePieceSpec("wood_stair", uF, 1f, deckH + k, 0f, RoleDeck));
            }
            float topY = deckH + 2f;
            for (float u = 7f; u < 14f; u += 2f)
            {
                list.Add(new BridgePieceSpec("woodiron_beam", u, -1.5f, topY - 0.15f, 90f, RoleBeam));
                list.Add(new BridgePieceSpec("woodiron_beam", u, 1.5f, topY - 0.15f, 90f, RoleBeam));
                list.Add(new BridgePieceSpec("wood_floor", u, -1f, topY, 0f, RoleDeck));
                list.Add(new BridgePieceSpec("wood_floor", u, 1f, topY, 0f, RoleDeck));
            }
            list.Add(new BridgePieceSpec("woodiron_pole", 8f, -2f, topY + 1f, 0f, RoleRailingPost));
            list.Add(new BridgePieceSpec("woodiron_pole", 8f, 2f, topY + 1f, 0f, RoleRailingPost));
            list.Add(new BridgePieceSpec("woodiron_pole", 8f, -2f, topY + 3f, 0f, RoleRailingPost));
            list.Add(new BridgePieceSpec("woodiron_pole", 8f, 2f, topY + 3f, 0f, RoleRailingPost));
            list.Add(new BridgePieceSpec("woodiron_beam", 8f, -0.75f, topY + lintelOffsetY, 0f, RoleParapet));
            list.Add(new BridgePieceSpec("woodiron_beam", 8f, 0.75f, topY + lintelOffsetY, 0f, RoleParapet));
            return list;
        }

        Assert.True(ParametricBridgeKits.RegisterKit("clean_wood_stair_ramp", "Meadows", false, 20f, 20f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) => BuildTestRampedWoodBridge(ctx, g, brokenJump: false, lintelOffsetY: 3.5f)));
        var cleanRamp = BridgeKitValidator.Validate("clean_wood_stair_ramp", length: 20f, clearance: 6f, navGap: 0f);
        Assert.True(cleanRamp.Passed, string.Join("\n", cleanRamp.SummaryLines));
        Assert.Equal(0, cleanRamp.UnmeasuredStructuralCount);
        Assert.Equal(0, cleanRamp.StairSeamFailureCount);
        Assert.Equal(0, cleanRamp.HeadroomFailureCount);
        Assert.Empty(cleanRamp.Warnings);
        ParametricBridgeKits.UnregisterKit("clean_wood_stair_ramp");

        Assert.True(ParametricBridgeKits.RegisterKit("bad_ramp_headroom_kit", "Meadows", false, 20f, 20f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) => BuildTestRampedWoodBridge(ctx, g, brokenJump: true, lintelOffsetY: 1.8f)));
        var badRamp = BridgeKitValidator.Validate("bad_ramp_headroom_kit", length: 20f, clearance: 6f, navGap: 0f);
        Assert.True(badRamp.StairSeamFailureCount > 0);
        Assert.True(badRamp.HeadroomFailureCount > 0);
        Assert.False(badRamp.Passed);
        Assert.Contains(badRamp.FailingPieces, w => w.Contains("reason=stair-continuity"));
        Assert.Contains(badRamp.FailingPieces, w => w.Contains("reason=low-headroom"));
        ParametricBridgeKits.UnregisterKit("bad_ramp_headroom_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("fit_suite_kit", "Meadows", false, 8f, 80f, 0f, 14f, 1f,
            BuildGroundedWoodBridgePieces,
            fitFilter: (in BridgeKitContext ctx) => ctx.NavGapStart >= 0f));
        var fitSuite = BridgeKitValidator.ValidateSuite("fit_suite_kit");
        Assert.True(fitSuite.AllPassed, string.Join("\n", fitSuite.TableLines));
        Assert.Contains(fitSuite.Scenarios, s => s.ScenarioName == "flat" && s.HasFitGate && !s.FitAccepted);
        Assert.Contains(fitSuite.Scenarios, s => s.ScenarioName == "navgap" && s.HasFitGate && s.FitAccepted);
        Assert.Contains(fitSuite.Scenarios, s => s.ScenarioName == "maxspan" && s.Passed);
        string suiteText = string.Join("\n", fitSuite.TableLines);
        Assert.Contains("Fit", suiteText);
        Assert.Contains("decline", suiteText);
        Assert.Contains("accept", suiteText);
        Assert.Contains("regardless of a declined kit fit", suiteText);
        ParametricBridgeKits.UnregisterKit("fit_suite_kit");

        Assert.True(ParametricBridgeKits.RegisterKit("near_cap_budget_kit", "Meadows", false, 8f, 24f, 0f, 14f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                var list = new List<BridgePieceSpec>(BuildGroundedWoodBridgePieces(ctx, g));
                float deckH = ctx.DeckHeight;
                int idx = 0;
                while (list.Count < 2120)
                {
                    float u = 1f + (idx % 20);
                    list.Add(new BridgePieceSpec("wood_floor", u, 0f, deckH, 0f, RoleDeck));
                    idx++;
                }
                return list;
            }));
        var capRep = BridgeKitValidator.Validate("near_cap_budget_kit", length: 24f, clearance: 6f, navGap: 0f);
        Assert.True(capRep.Passed, string.Join("\n", capRep.SummaryLines));
        Assert.Contains(capRep.Warnings, w => w.Contains("Piece budget high"));
        ParametricBridgeKits.UnregisterKit("near_cap_budget_kit");
    }

    private sealed class AsymBankChannelWorld : WorldGenerator
    {
        public readonly float Water = RoadWater.Surface;
        private readonly float _halfWidth, _depth, _nearOver, _farOver;
        private readonly Heightmap.Biome _biome;

        public AsymBankChannelWorld(float width, float depth, float nearBankOver, float farBankOver, Heightmap.Biome biome)
        {
            _halfWidth = width * 0.5f;
            _depth = depth;
            _nearOver = nearBankOver;
            _farOver = farBankOver;
            _biome = biome;
        }

        public override float GetHeight(float x, float z)
        {
            if (x <= -_halfWidth) return Water + _nearOver;
            if (x >= _halfWidth) return Water + _farOver;
            float bank = x < 0f ? Water + _nearOver : Water + _farOver;
            float t = Mathf.Clamp01((_halfWidth - Mathf.Abs(x)) / 4f);
            return Mathf.Lerp(bank, Water - _depth, t);
        }

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => _biome;
    }

    [Fact]
    public void AKitThatStandsInTheShipsWayIsRefusedInGameAsAnyKitThatCannotHoldTheLane()
    {
        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);
        Assert.True(ParametricBridgeKits.RegisterKit("lane_blocker", "Meadows", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) =>
            {
                BridgeKitContext noGap = ctx;
                noGap.OpenGap = false;
                noGap.ShipWayPierWidth = 0f;
                return BuildGroundedWoodBridgePieces(noGap, g);
            }));
        Assert.True(ParametricBridgeKits.TryGetKit("lane_blocker", out RegisteredKit? kit) && kit != null);
        Assert.True(ParametricBridgeKits.ShipWayFor(kit!, crossing, world, isFreeSpan: false).HasValue);

        List<StructurePiece> open = ParametricBridgeKits.SolveSpecific(kit!, crossing, world, 7, weathered: false, openGap: true, RoadRules.Plain, out string? err);
        Assert.Empty(open);
        Assert.Contains("stands in the ship's way", err);
        // Laid whole, its gap filled for repair, it is no lane to keep.
        Assert.NotEmpty(ParametricBridgeKits.SolveSpecific(kit!, crossing, world, 7, weathered: false, openGap: false, RoadRules.Plain, out _));
        Assert.False(BridgeStructures.CheckSupport(crossing, world, BridgeStructures.Kit.Custom, RoadRules.Plain).Holds);
    }

    [Fact]
    public void AKitIsHandedTheBiomeItMatchedInNotTheCrossingsMiddleOne()
    {
        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Mountain)
        {
            BiomeAtX = x => Mathf.Abs(x) < 2f ? Heightmap.Biome.Swamp : Heightmap.Biome.Mountain,
        };
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);
        Assert.Equal(Heightmap.Biome.Swamp, RoadBiome.OfCrossing(crossing.FromBank, crossing.ToBank, world));
        Heightmap.Biome seen = Heightmap.Biome.None;
        Assert.True(ParametricBridgeKits.RegisterKit("two_biome_kit", "Swamp,Mountain", false, 8f, 80f, 0f, 16f, 1f,
            (in BridgeKitContext ctx, Func<float, float, float> g) => { seen = ctx.Biome; return BuildGroundedWoodBridgePieces(ctx, g); }));
        Assert.NotEmpty(ParametricBridgeKits.Solve(crossing, world, 7, false, true, RoadRules.Plain));
        Assert.Equal(Heightmap.Biome.Mountain, seen);
    }

    [Fact]
    public void AKitsOwnDeckDepthAndTopAreWhatItsGroundCutAndShipsWayRead()
    {
        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);
        Assert.True(ParametricBridgeKits.RegisterKit("railed_depth_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f, BuildGroundedWoodBridgePieces));
        Assert.Equal(BridgeLayout.DeckDepth, BridgeStructures.DeckDepth(BridgeStructures.Kit.Custom, crossing, world, RoadRules.Plain), 4);
        Assert.True(ParametricBridgeKits.RegisterKit("deep_tall_kit", "Meadows", false, 8f, 80f, 0f, 16f, 1f, BuildGroundedWoodBridgePieces,
            topOverDeck: 9f, deckDepth: 3.5f));
        // The deepest deck of the kits that match (the envelope its ground is cut to).
        Assert.Equal(3.5f, BridgeStructures.DeckDepth(BridgeStructures.Kit.Custom, crossing, world, RoadRules.Plain), 4);

        Assert.True(ParametricBridgeKits.TryGetKit("railed_depth_kit", out RegisteredKit? railed) && railed != null);
        Assert.True(ParametricBridgeKits.TryGetKit("deep_tall_kit", out RegisteredKit? tall) && tall != null);
        BridgeLayout.ShipWay? railedWay = ParametricBridgeKits.ShipWayFor(railed!, crossing, world, isFreeSpan: false);
        BridgeLayout.ShipWay? tallWay = ParametricBridgeKits.ShipWayFor(tall!, crossing, world, isFreeSpan: false);
        Assert.True(railedWay.HasValue && tallWay.HasValue);
        Assert.Equal(BridgeLayout.NavigationGap(crossing, world)!.Value.PierWidth, railedWay!.Value.PierWidth, 4);
        Assert.True(tallWay!.Value.PierWidth > railedWay.Value.PierWidth,
            $"A kit standing 9 m over its deck asks a wider way ({tallWay.Value.PierWidth} vs {railedWay.Value.PierWidth})");
    }

    [Fact]
    public void ACrossingsSolveReusesThePiecesItsSupportCheckFoundHolding()
    {
        var world = new SyntheticChannelWorld(width: 24f, depth: 3f, bankOver: 2f, biome: Heightmap.Biome.Meadows);
        _scope.WithWorld(world);
        var crossing = MakeCrossing(world, 24f);
        int solves = 0;
        foreach (string id in new[] { "counted_a", "counted_b" })
            Assert.True(ParametricBridgeKits.RegisterKit(id, "Meadows", false, 8f, 80f, 0f, 16f, 1f,
                (in BridgeKitContext ctx, Func<float, float, float> g) => { solves++; return BuildGroundedWoodBridgePieces(ctx, g); }));
        bool wearOn = StructureWear.Enabled(RoadRules.Plain);
        using (ParametricBridgeKits.Remember(crossing, world, RoadRules.Plain))
        {
            ParametricBridgeKits.CheckSupport(crossing, world, RoadRules.Plain, isViaduct: false, out bool fits, out _, out _,
                out List<StructurePiece> whole, out List<StructurePiece> built, out _);
            Assert.True(fits);
            Assert.Equal(2, solves);
            List<StructurePiece> laid = ParametricBridgeKits.Solve(crossing, world, world.GetSeed(), wearOn, openGap: true, RoadRules.Plain);
            List<StructurePiece> repairable = ParametricBridgeKits.Solve(crossing, world, world.GetSeed(), weathered: false, openGap: false, RoadRules.Plain);
            // Its pieces as the check read them, the check's own lists untouched: no kit solved or checked again.
            Assert.Equal(2, solves);
            Assert.Equal(built.Count, laid.Count);
            Assert.Equal(whole.Count, repairable.Count);
            Assert.DoesNotContain(laid, p => built.Contains(p));
        }
        ParametricBridgeKits.Solve(crossing, world, world.GetSeed(), wearOn, openGap: true, RoadRules.Plain);
        Assert.True(solves > 2, "Outside a crossing's solve nothing is remembered.");
    }

    private sealed class BorderBiomeWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => Mathf.Abs(x) >= 12f ? RoadWater.Surface + 2f : RoadWater.Surface - 2f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx >= 0f ? Heightmap.Biome.BlackForest : Heightmap.Biome.Meadows;
    }
}
