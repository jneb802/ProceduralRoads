using System;
using System.Collections.Generic;
using System.Linq;
using ProceduralRoads;
using ProceduralRoads.BridgeKits;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;
using static ProceduralRoads.ParametricBridgeKits;

namespace ProceduralRoads.Tests;

/// <summary>
/// Full validation suite covering all 26 built-in custom parametric bridge &amp; viaduct kits
/// (17 Nordic Biome Bridge kits + 9 Community Bridge kits inspired by Val-Con 2026 Showcase,
/// NineByte Adventure Map / RPGWorld, and Vanillaheim 2026 Season 1), verifying 0 FAIL, 0 WARN,
/// 0 UnmeasuredStructural, 0 NavGapIntrusions, 0 InvertedRoofs, 0 ProtrudingEnds, 0 Headroom warnings
/// (unconditionally across ALL 26 kits), 100% live kit reachability, AshLands fire-safety,
/// High-Arch deep-river pier-ceiling safety, strict 3-ring biome-era progression, and off-by-default isolation.
/// </summary>
public sealed class BuiltInCustomBridgeKitsTests : IDisposable
{
    private readonly ITestOutputHelper _output;

    public BuiltInCustomBridgeKitsTests(ITestOutputHelper output)
    {
        _output = output;
        ParametricBridgeKits.ResetForTests();
    }

    public void Dispose()
    {
        ParametricBridgeKits.ResetForTests();
    }

    public static IEnumerable<object[]> AllBuiltInKitIds()
    {
        foreach (string id in BuiltInCustomBridgeKits.AllKitIds)
            yield return new object[] { id };
    }

    [Fact]
    public void ResetForTestsStartsEmptyAndRegistrationLifecycleIsCleanAndIdempotent()
    {
        // Off by default: DefaultEnabled is false, so a world without the setting registers no built-in kit.
        Assert.False(BuiltInCustomBridgeKits.DefaultEnabled);

        // Isolation: ResetForTests leaves 0 kits and EnsureRegistered is disabled by default.
        Assert.Empty(ParametricBridgeKits.ListKits());
        Assert.Equal(0, BuiltInCustomBridgeKits.EnsureRegistered());
        Assert.Empty(ParametricBridgeKits.ListKits());

        // Enabling allows EnsureRegistered to register all 26 kits once atomically (idempotent on second call).
        BuiltInCustomBridgeKits.Enabled = true;
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.EnsureRegistered());
        Assert.Equal(0, BuiltInCustomBridgeKits.EnsureRegistered());
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, ParametricBridgeKits.ListKits().Length);
        Assert.Equal(17, BuiltInCustomBridgeKits.NordicKitIds.Count);
        Assert.Equal(9, BuiltInCustomBridgeKits.CommunityKitIds.Count);

        // Each kit stands in the biomes RoadRules' overrides list it in, and nowhere else.
        foreach (string kitId in BuiltInCustomBridgeKits.AllKitIds)
        {
            Assert.True(ParametricBridgeKits.TryGetKit(kitId, out RegisteredKit? listed) && listed != null);
            foreach (Heightmap.Biome b in RoadBiome.LandBiomes)
            {
                bool inRules = false;
                foreach (RoadRules.CustomBridgeKit entry in RoadRules.For(b).CustomBridgeKits)
                    inRules |= string.Equals(entry.Id, kitId, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(inRules, (listed!.Biomes & b) != 0);
            }
        }

        // UnregisterAll cleanly removes all 26 kits in a single batch.
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.UnregisterAll());
        Assert.Empty(ParametricBridgeKits.ListKits());

        // RegisterAll registers all 26 kits explicitly regardless of Enabled.
        BuiltInCustomBridgeKits.Enabled = false;
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, ParametricBridgeKits.ListKits().Length);

        // ResetForTests clears all kits back to 0.
        ParametricBridgeKits.ResetForTests();
        Assert.Empty(ParametricBridgeKits.ListKits());
    }

    [Fact]
    public void OffByDefaultRegistersNoKitAndCrossingsKeepTheirBuiltInKits()
    {
        using var scope = new ValheimWorldScope().WithZdos().WithZoneSystem();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        ParametricBridgeKits.ResetForTests();

        // With IncludeBuiltInBridgeKits disabled (DefaultEnabled == false), EnsureRegistered registers 0 kits.
        Assert.False(BuiltInCustomBridgeKits.DefaultEnabled);
        Assert.Equal(0, BuiltInCustomBridgeKits.EnsureRegistered());
        Assert.False(ParametricBridgeKits.HasAny);

        // A bridge and a Mistlands viaduct crossing never select Kit.Custom or Kit.CustomViaduct.
        var meadowsWorld = new ReachabilityWorld(Heightmap.Biome.Meadows, originX: 1200f, span: 24f, bedBelowWater: 4f, bankOverWater: 2f, sailable: true);
        scope.WithWorld(meadowsWorld);
        RoadCrossing meadowsCrossing = MakeReachCrossing(meadowsWorld, originX: 1200f, span: 24f, valleyJump: false);
        Assert.False(BridgeStructures.Fits(BridgeStructures.Kit.Custom, meadowsCrossing, meadowsWorld, RoadRules.Plain));
        BridgeStructures.Kit? mKit = BridgeStructures.KitFor(meadowsCrossing, meadowsWorld, RoadRules.Plain);
        Assert.True(mKit is BridgeStructures.Kit.WoodRail or BridgeStructures.Kit.WoodBraced, $"Unexpected kit {mKit}");

        var mistWorld = new ReachabilityWorld(Heightmap.Biome.Mistlands, originX: 6500f, span: 36f, bedBelowWater: -2f, bankOverWater: 16f, sailable: false);
        scope.WithWorld(mistWorld);
        RoadCrossing mistViaduct = MakeReachCrossing(mistWorld, originX: 6500f, span: 36f, valleyJump: true);
        mistViaduct.Kit = BridgeStructures.Kit.DvergrViaduct;
        Assert.False(ParametricBridgeKits.FitsViaduct(mistViaduct, mistWorld, RoadRules.Plain));
        Assert.Equal(BridgeStructures.Kit.DvergrViaduct, BridgeStructures.KitFor(mistViaduct, mistWorld, RoadRules.Plain));

        // The rules writer keeps its format when the built-in bridge kits are off.
        byte[] writerBytes = RoadRules.SerializeWriter(RoadRules.Default);
        Assert.True(writerBytes.Length > 0);
        Assert.Equal(1, writerBytes[0]);
    }

    [Theory]
    [MemberData(nameof(AllBuiltInKitIds))]
    public void BuiltInCustomBridgeKitPassesFullValidationSuiteWithZeroFailuresAndZeroWarnings(string kitId)
    {
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());

        BridgeKitValidator.SuiteReport suite = BridgeKitValidator.ValidateSuite(kitId);
        foreach (string line in suite.TableLines)
            _output.WriteLine(line);

        Assert.True(suite.Scenarios.Count >= 8, $"Expected at least 8 scenarios for {kitId}, got {suite.Scenarios.Count}");

        var diagnostics = new List<string>();
        foreach (BridgeKitValidator.ValidationReport r in suite.Scenarios)
        {
            if (!r.Passed || r.Warnings.Count > 0 || r.UnmeasuredStructuralCount > 0
                || r.NavGapIntrusionCount > 0 || r.InvertedRoofCount > 0 || r.ProtrudingEndCount > 0)
            {
                diagnostics.AddRange(r.SummaryLines);
            }
        }

        string detail = diagnostics.Count > 0 ? "\n" + string.Join("\n", diagnostics) : "";
        Assert.True(suite.AllPassed, $"Kit '{kitId}' had {suite.FailedCount} failing scenario(s).{detail}");
        Assert.Equal(0, suite.FailedCount);
        Assert.True(suite.WarnedCount == 0, $"Kit '{kitId}' had {suite.WarnedCount} warned scenario(s).{detail}");

        foreach (BridgeKitValidator.ValidationReport r in suite.Scenarios)
        {
            Assert.Equal(0, r.FailingCount);
            Assert.Equal(0, r.UnmeasuredStructuralCount);
            Assert.Equal(0, r.NavGapIntrusionCount);
            Assert.Equal(0, r.InvertedRoofCount);
            Assert.Equal(0, r.ProtrudingEndCount);
            Assert.Equal(0, r.DeckLipWarningCount);
            Assert.Equal(0, r.StairSeamFailureCount);
            Assert.Equal(0, r.HeadroomFailureCount);
        }
    }

    [Fact]
    public void All26BuiltInKitsAreReachableThroughBridgeStructuresKitForAndChooseViaductKit()
    {
        using var scope = new ValheimWorldScope().WithZdos().WithZoneSystem();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());

        var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string kitId in BuiltInCustomBridgeKits.AllKitIds)
        {
            Assert.True(ParametricBridgeKits.TryGetKit(kitId, out RegisteredKit? kit) && kit != null);
            Heightmap.Biome biome = ParseDeclaredBiomes(kit!)[0];

            // Build a live world crossing that exercises real BridgeStructures.KitFor / ChooseViaductKit / ParametricBridgeKits.TryMatch.
            float originX = kit.LeastWorldRadius > 0f ? kit.LeastWorldRadius + 500f : 3500f;
            float span = kit.IsHighArch
                ? Math.Max(kit.MinSpan, 72f)
                : (kit.IsViaduct ? 48f : Math.Max(kit.MinSpan, Math.Min(kit.MaxSpan, 24f)));
            bool valleyJump = kit.IsViaduct;
            float bankOver = valleyJump ? 18f : 2f;
            float bedBelow = valleyJump ? -2f : 4f;
            bool sailable = !valleyJump && (kit.IsHighArch || span >= 20f);

            var world = new ReachabilityWorld(biome, originX, span, bedBelow, bankOver, sailable);
            scope.WithWorld(world);
            RoadCrossing crossing = MakeReachCrossing(world, originX, span, valleyJump);

            // 1. Live BridgeStructures.IsViaduct agrees with kit.IsViaduct (non-Mistlands never become valley viaducts!).
            Assert.Equal(kit.IsViaduct, BridgeStructures.IsViaduct(crossing, world, RoadRules.Plain));

            // 2. Live BridgeStructures.KitAmong / ChooseViaductKit reaches Kit.Custom or Kit.CustomViaduct across seeds!
            if (kit.IsViaduct)
            {
                bool sawCustomViaduct = false;
                for (int seed = 1; seed <= 64; seed++)
                {
                    world.Seed = seed;
                    crossing.Kit = BridgeStructures.Kit.DvergrViaduct;
                    if (BridgeStructures.KitFor(crossing, world, RoadRules.Plain) == BridgeStructures.Kit.CustomViaduct)
                    {
                        sawCustomViaduct = true;
                        break;
                    }
                }
                Assert.True(sawCustomViaduct, $"Viaduct kit '{kitId}' was never chosen by live BridgeStructures.KitFor / ChooseViaductKit.");
            }
            else
            {
                Assert.True(BridgeStructures.Fits(BridgeStructures.Kit.Custom, crossing, world, RoadRules.Plain),
                    $"Bridge kit '{kitId}' should make BridgeStructures.Fits(Kit.Custom) true on its representative crossing.");
                BridgeStructures.Kit? picked = BridgeStructures.KitAmong(
                    crossing, world, new[] { BridgeStructures.Kit.Custom }, RoadRules.Plain, say: false);
                Assert.Equal(BridgeStructures.Kit.Custom, picked);
            }

            // 3. Across deterministic seeds, TryMatch actually selects THIS exact kitId (proving 0 dead/shadowed kits)!
            bool matchedExact = false;
            for (int seed = 1; seed <= 128; seed++)
            {
                world.Seed = seed;
                if (ParametricBridgeKits.TryMatch(crossing, world, RoadRules.Plain, kit.IsViaduct, out RegisteredKit? chosen)
                    && chosen != null
                    && string.Equals(chosen.Id, kitId, StringComparison.OrdinalIgnoreCase))
                {
                    matchedExact = true;
                    break;
                }
            }
            Assert.True(matchedExact, $"Built-in kit '{kitId}' was NEVER selected by live ParametricBridgeKits.TryMatch across 128 seeds!");
            reachable.Add(kitId);
        }

        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, reachable.Count);
        _output.WriteLine($"Verified 100% live reachability ({reachable.Count}/{BuiltInCustomBridgeKits.TotalKitCount}) through BridgeStructures.KitFor / ChooseViaductKit.");
    }

    [Fact]
    public void AshLandsEligibleBridgeKitsContainZeroFlammableWoodOrMistlandsRockPrefabs()
    {
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());

        // ValconRainbowArchBridge MUST be strictly Plains-only (flammable timber + banners).
        Assert.True(ParametricBridgeKits.TryGetKit("valcon_rainbow_arch_bridge", out RegisteredKit? rainbow) && rainbow != null);
        Assert.Equal(Heightmap.Biome.Plains, rainbow.Biomes);

        var ashlandsKits = new List<RegisteredKit>();
        foreach (string kitId in BuiltInCustomBridgeKits.AllKitIds)
        {
            Assert.True(ParametricBridgeKits.TryGetKit(kitId, out RegisteredKit? kit) && kit != null);
            if ((kit!.Biomes & Heightmap.Biome.AshLands) != 0)
                ashlandsKits.Add(kit);
        }

        Assert.NotEmpty(ashlandsKits);
        var violations = new List<string>();

        foreach (RegisteredKit kit in ashlandsKits)
        {
            foreach (bool weathered in new[] { false, true })
            {
                BridgeKitContext ctx = BuildProgressionContext(kit, Heightmap.Biome.AshLands, originX: 3500f, originZ: 0f);
                ctx.Weathered = weathered;
                float len = ctx.BuiltLength;
                float deckH = ctx.DeckHeight;
                float bedY = deckH - Math.Min(kit.MaxPierHeight - 2f, 22f);
                Func<float, float, float> groundAtUV = (u, _) => u <= 2f || u >= len - 2f ? deckH : bedY;

                IReadOnlyList<BridgePieceSpec> pieces = kit.Solver(ctx, groundAtUV);
                Assert.NotEmpty(pieces);

                foreach (string prefab in ExtractPrefabNames(pieces))
                {
                    string lower = prefab.ToLowerInvariant();
                    if (lower == "cliff_mistlands2")
                        violations.Add($"{kit.Id} (weathered={weathered}): emits Mistlands rock mound '{prefab}' in AshLands");

                    bool flammable = lower.StartsWith("wood_", StringComparison.Ordinal)
                        || lower.StartsWith("woodiron_", StringComparison.Ordinal)
                        || lower.StartsWith("darkwood_", StringComparison.Ordinal)
                        || lower.StartsWith("stave_", StringComparison.Ordinal)
                        || lower.StartsWith("scale_", StringComparison.Ordinal)
                        || lower.StartsWith("goblin_", StringComparison.Ordinal)
                        || lower.StartsWith("dvergrprops_wood_", StringComparison.Ordinal)
                        || lower.StartsWith("piece_banner", StringComparison.Ordinal)
                        || lower == "piece_groundtorch_wood";
                    if (flammable)
                        violations.Add($"{kit.Id} (weathered={weathered}): emits flammable prefab '{prefab}' in AshLands");
                }
            }
        }

        _output.WriteLine($"Audited {ashlandsKits.Count} AshLands-eligible kit(s): {string.Join(", ", ashlandsKits.Select(k => k.Id))}.");
        Assert.Empty(violations);
    }

    [Fact]
    public void DeepSailableRiverHighArchNeverExceedsIronPierCeiling()
    {
        using var scope = new ValheimWorldScope().WithZdos().WithZoneSystem();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());

        // Deep sailable Plains river: water=30, deckH=32, riverbed=14 -> flat pierDepth=18 <= 20,
        // BUT High-Arch raised crown topY=44 -> watchtower piers would be 30 m > IronPierCeiling (27 m)!
        var deepWorld = new ReachabilityWorld(Heightmap.Biome.Plains, originX: 4000f, span: 72f, bedBelowWater: 16f, bankOverWater: 2f, sailable: true);
        scope.WithWorld(deepWorld);
        RoadCrossing crossing = MakeReachCrossing(deepWorld, originX: 4000f, span: 72f, valleyJump: false);

        // High-Arch kits MUST decline in TryMatch (never attempting a 30 m watchtower pier over IronPierCeiling).
        Assert.True(ParametricBridgeKits.TryGetKit("nordic_plains_high_arch", out RegisteredKit? haKit) && haKit != null);
        Assert.True(haKit!.IsHighArch);
        BridgeKitContext deepCtx = BuildProgressionContext(haKit, Heightmap.Biome.Plains, originX: 4000f, originZ: 0f);
        deepCtx.PierDepth = 18f;
        deepCtx.DeckHeight = 32f;
        deepCtx.WaterLevel = 30f;
        Assert.False(ParametricBridgeKits.TryEvaluateKitFit(haKit, deepCtx),
            "High-Arch kit must decline when raised crown pier height (30 m) exceeds IronPierCeiling (27 m).");

        // And even if invoked directly, TryComputeHighArchPlan detects flank riverbed depth > IronPierCeiling
        // and falls back cleanly to the flat split bridge (whose piers stop at deckH <= 18 m and HOLD under SupportGraph!).
        var report = BridgeKitValidator.Validate("nordic_plains_high_arch", new BridgeKitValidator.ValidationScenario
        {
            Name = "deep_sailable_river",
            Length = 72f,
            Clearance = 18f,
            NavGap = 14f,
        });
        Assert.True(report.Passed, string.Join("\n", report.SummaryLines));
        Assert.Equal(0, report.FailingCount);
        Assert.Equal(0, report.NavGapIntrusionCount);
    }

    [Fact]
    public void All26KitsEnforceStrictValheimBiomeEraProgressionAcrossAllDistanceRings()
    {
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());

        var violations = new List<string>();
        int checkedPairs = 0;

        (float dist, string label)[] rings =
        {
            (300f, "Ring1(300m)"),
            (1000f, "Ring2(1000m)"),
            (3500f, "Ring4(3500m)"),
        };

        foreach (string kitId in BuiltInCustomBridgeKits.AllKitIds)
        {
            Assert.True(ParametricBridgeKits.TryGetKit(kitId, out RegisteredKit? kit) && kit != null,
                $"Expected kit '{kitId}' to be registered.");

            List<Heightmap.Biome> declaredBiomes = ParseDeclaredBiomes(kit!);
            Assert.NotEmpty(declaredBiomes);

            bool isRing2MeadowsKit =
                string.Equals(kitId, "nordic_meadows_bridge", StringComparison.OrdinalIgnoreCase);
            bool isRing4EarlyHighArch =
                string.Equals(kitId, "nordic_meadows_high_arch", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kitId, "nordic_blackforest_high_arch", StringComparison.OrdinalIgnoreCase);

            foreach (Heightmap.Biome biome in declaredBiomes)
            {
                int biomeTier = BiomeTier(biome);

                foreach ((float dist, string ringLabel) in rings)
                {
                    BridgeKitContext ctx = BuildProgressionContext(kit, biome, originX: dist, originZ: 0f);
                    bool accepted = ParametricBridgeKits.TryEvaluateKitFit(kit, ctx);

                    bool shouldDecline =
                        (isRing2MeadowsKit && dist < RoadRules.CustomKitCoreWoodRing)
                        || (isRing4EarlyHighArch && dist < RoadRules.CustomKitIronRing);

                    if (shouldDecline)
                    {
                        Assert.False(accepted,
                            $"Distance-gated kit '{kitId}' MUST decline crossing at {ringLabel} in {biome}.");
                        continue;
                    }

                    Assert.True(accepted,
                        $"Kit '{kitId}' MUST accept representative crossing at {ringLabel} in {biome}.");

                    bool allowCoreWoodInMeadows = biome == Heightmap.Biome.Meadows && dist >= RoadRules.CustomKitCoreWoodRing;
                    bool allowRing4EarlyHighArch = isRing4EarlyHighArch && dist >= RoadRules.CustomKitIronRing;

                    AuditKitPrefabsForBiome(
                        kit, biome, biomeTier, ctx,
                        allowCoreWoodInMeadows: allowCoreWoodInMeadows,
                        allowHiddenWoodIron: allowRing4EarlyHighArch,
                        allowFineWoodInOuterMeadows: allowRing4EarlyHighArch && biome == Heightmap.Biome.Meadows,
                        ringLabel: ringLabel,
                        violations: violations);
                    checkedPairs++;
                }
            }
        }

        _output.WriteLine($"Audited {checkedPairs} (kit, biome, ring) combinations across all 26 kits (Ring 1 / Ring 2 / Ring 4): {violations.Count} violation(s).");
        if (violations.Count > 0)
            _output.WriteLine(string.Join("\n", violations));
        Assert.Empty(violations);
    }

    [Fact]
    public void NordicMeadowsBridgeDeclinesRing1Within600mAndAcceptsRing2AtOrBeyond600m()
    {
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());
        Assert.True(ParametricBridgeKits.TryGetKit("nordic_meadows_bridge", out RegisteredKit? kit) && kit != null);

        // Its least distance from the world's centre in the Meadows is RoadRules' core-wood ring.
        Assert.Equal(RoadRules.CustomKitCoreWoodRing, kit!.MinWorldRadiusIn(Heightmap.Biome.Meadows));

        foreach (float ring1Dist in new[] { 0f, 300f, 599f })
        {
            BridgeKitContext ctx = BuildProgressionContext(kit, Heightmap.Biome.Meadows, originX: ring1Dist, originZ: 0f);
            Assert.False(ParametricBridgeKits.TryEvaluateKitFit(kit, ctx),
                $"Expected 'nordic_meadows_bridge' to decline Ring 1 crossing at dist={ring1Dist}m (< 600m).");
        }

        foreach ((float x, float z) in new[] { (600f, 0f), (0f, -600f), (450f, 450f), (1000f, 0f), (3500f, 0f) })
        {
            BridgeKitContext ctx = BuildProgressionContext(kit, Heightmap.Biome.Meadows, originX: x, originZ: z);
            Assert.True(ParametricBridgeKits.TryEvaluateKitFit(kit, ctx),
                $"Expected 'nordic_meadows_bridge' to accept Ring 2+ crossing at ({x}, {z}) (dist >= 600m).");
        }

        // The Nordic core-wood palette (zero stone, zero iron, zero darkwood).
        BridgeKitContext r2Ctx = BuildProgressionContext(kit, Heightmap.Biome.Meadows, originX: 1000f, originZ: 0f);
        Func<float, float, float> groundAtUV = (u, _) => u <= 2f || u >= 34f ? 32f : 26f;
        HashSet<string> prefabs = ExtractPrefabNames(kit.Solver(r2Ctx, groundAtUV));
        Assert.Contains("wood_pole_log_4", prefabs);
        Assert.Contains("wood_wall_log", prefabs);
        Assert.DoesNotContain(prefabs, p => p.StartsWith("stone_", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(prefabs, p => p.StartsWith("woodiron_", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(prefabs, p => p.StartsWith("darkwood_", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("nordic_meadows_high_arch", Heightmap.Biome.Meadows)]
    [InlineData("nordic_blackforest_high_arch", Heightmap.Biome.BlackForest)]
    public void EarlyBiomeHighArchKitsDeclineWithin3000mAndAcceptAtOrBeyond3000m(string kitId, Heightmap.Biome biome)
    {
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());
        Assert.True(ParametricBridgeKits.TryGetKit(kitId, out RegisteredKit? kit) && kit != null);
        Assert.Equal(RoadRules.CustomKitIronRing, kit!.MinWorldRadiusIn(biome));

        foreach (float innerDist in new[] { 0f, 300f, 1000f, 2000f, 2999f })
        {
            BridgeKitContext ctx = BuildProgressionContext(kit, biome, originX: innerDist, originZ: 0f);
            Assert.False(ParametricBridgeKits.TryEvaluateKitFit(kit, ctx),
                $"Expected '{kitId}' to decline at dist={innerDist}m (< 3000m).");
        }

        foreach ((float x, float z) in new[] { (3000f, 0f), (0f, -3000f), (2200f, 2200f), (3500f, 0f) })
        {
            BridgeKitContext ctx = BuildProgressionContext(kit, biome, originX: x, originZ: z);
            Assert.True(ParametricBridgeKits.TryEvaluateKitFit(kit, ctx),
                $"Expected '{kitId}' to accept at ({x}, {z}) (dist >= 3000m).");
        }
    }

    [Fact]
    public void CommunityAndDeepNorthKitsLayTheirOwnPalettes()
    {
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());

        // 1. rpgworld_covered_stone_pier_bridge: its NineByte RPGWorld palette, strictly Plains.
        Assert.True(ParametricBridgeKits.TryGetKit("rpgworld_covered_stone_pier_bridge", out RegisteredKit? rpgKit) && rpgKit != null);
        Assert.Equal(Heightmap.Biome.Plains, rpgKit!.Biomes);
        BridgeKitContext plCtx = BuildProgressionContext(rpgKit, Heightmap.Biome.Plains, originX: 3500f, originZ: 0f);
        Func<float, float, float> rpgGround = (u, _) => u <= 2f || u >= 34f ? 32f : 26f;
        HashSet<string> plPrefabs = ExtractPrefabNames(rpgKit.Solver(plCtx, rpgGround));
        Assert.Contains("darkwood_roof_45", plPrefabs);
        Assert.Contains("darkwood_roof_top_45", plPrefabs);
        Assert.Contains("stone_pillar", plPrefabs);
        Assert.Contains("stone_arch", plPrefabs);
        Assert.Contains("woodiron_beam", plPrefabs);
        Assert.DoesNotContain("wood_roof_45", plPrefabs);

        // 2. valcon_stone_arch_footbridge: its Val-Con 2026 woodiron + stone_arch palette, strictly Swamp,Mountain,Plains.
        Assert.True(ParametricBridgeKits.TryGetKit("valcon_stone_arch_footbridge", out RegisteredKit? valconKit) && valconKit != null);
        Assert.Equal(Heightmap.Biome.Swamp | Heightmap.Biome.Mountain | Heightmap.Biome.Plains, valconKit!.Biomes);
        BridgeKitContext swCtx = BuildProgressionContext(valconKit, Heightmap.Biome.Swamp, originX: 2500f, originZ: 0f);
        float valconLen = swCtx.BuiltLength;
        Func<float, float, float> valconGround = (u, _) => u <= 2f || u >= valconLen - 2f ? 32f : 26f;
        HashSet<string> valconPrefabs = ExtractPrefabNames(valconKit.Solver(swCtx, valconGround));
        Assert.Contains("woodiron_beam", valconPrefabs);
        Assert.Contains("stone_arch", valconPrefabs);
        Assert.Contains("stone_wall_4x2", valconPrefabs);
        Assert.Contains("stone_wall_2x1", valconPrefabs);

        // 3. Deep North kits: use live WearNTear-stable frost-blue torches (piece_snowlantern breaks when elevated off terrain).
        foreach (string dnKitId in new[] { "nordic_deepnorth_bridge", "nordic_deepnorth_high_arch" })
        {
            Assert.True(ParametricBridgeKits.TryGetKit(dnKitId, out RegisteredKit? dnKit) && dnKit != null);
            Assert.Equal(Heightmap.Biome.DeepNorth, dnKit!.Biomes);
            BridgeKitContext dnCtx = BuildProgressionContext(dnKit, Heightmap.Biome.DeepNorth, originX: 3500f, originZ: 0f);
            float dnLen = dnCtx.BuiltLength;
            Func<float, float, float> dnGround = (u, _) => u <= 2f || u >= dnLen - 2f ? 32f : 26f;
            HashSet<string> dnPrefabs = ExtractPrefabNames(dnKit.Solver(dnCtx, dnGround));
            Assert.DoesNotContain("piece_snowlantern", dnPrefabs);
            Assert.Contains("piece_groundtorch_blue", dnPrefabs);
        }
    }

    [Theory]
    [InlineData(41f)]
    [InlineData(30f)]
    public void OffCenterHighArchSeatsBothWatchtowersCleanlyOnFlatCrownWithZeroValidatorWarnings(float shipWayCentre)
    {
        Assert.Equal(BuiltInCustomBridgeKits.TotalKitCount, BuiltInCustomBridgeKits.RegisterAll());

        var ctx = new BridgeKitContext
        {
            BuiltLength = 72f,
            DeckHeight = 34f,
            WaterLevel = 30f,
            NavGapStart = shipWayCentre - 7f,
            NavGapEnd = shipWayCentre + 7f,
            OpenGap = true,
            ShipWayCentre = shipWayCentre,
            ShipWayDeckWidth = 14f,
            ShipWayPierWidth = 14f,
        };

        Func<float, float, float> groundAtUV = (u, _) => u <= 2f || u >= 70f ? 34f : 26f;
        var crossingParams = new BridgeKitHelpers.CrossingParams(ctx);
        bool ok = BridgeKitHelpers.TryComputeHighArchPlan(crossingParams, groundAtUV, out BridgeKitHelpers.HighArchPlan plan, out bool needsSplit);

        Assert.True(ok, $"Expected continuous HighArchPlan on 72 m span with ShipWayCentre={shipWayCentre}m (needsSplit={needsSplit}).");
        Assert.False(needsSplit);
        Assert.True(plan.NearRampStart >= 2f && plan.NearRampStart < plan.NearRampEnd);
        Assert.True(plan.FarRampStart < plan.FarRampEnd && plan.FarRampEnd <= plan.Length - 2f);
        Assert.True(plan.LeftFlank >= plan.NearRampEnd && plan.LeftFlank <= plan.FarRampStart);
        Assert.True(plan.RightFlank >= plan.NearRampEnd && plan.RightFlank <= plan.FarRampStart);
        Assert.Equal(plan.TopY, plan.SurfaceAt(plan.LeftFlank));
        Assert.Equal(plan.TopY, plan.SurfaceAt(plan.RightFlank));
        Assert.True(ParametricBridgeKits.TryCheckShipClearance(plan.LeftFlank - 1.25f, plan.LeftFlank + 1.25f, 0f, plan.TopY - plan.WaterLevel, shipWayCentre));
        Assert.True(ParametricBridgeKits.TryCheckShipClearance(plan.RightFlank - 1.25f, plan.RightFlank + 1.25f, 0f, plan.TopY - plan.WaterLevel, shipWayCentre));

        string[] highArchKitIds =
        {
            "nordic_meadows_high_arch",
            "nordic_blackforest_high_arch",
            "nordic_swamp_high_arch",
            "nordic_mountain_high_arch",
            "nordic_plains_high_arch",
            "nordic_mistlands_high_arch",
            "nordic_ashlands_high_arch",
            "nordic_deepnorth_high_arch",
            "valcon_rainbow_arch_bridge",
        };

        foreach (string kitId in highArchKitIds)
        {
            BridgeKitValidator.ValidationReport underReport = BridgeKitValidator.Validate(kitId, new BridgeKitValidator.ValidationScenario
            {
                Name = $"offcenter_crown_u{shipWayCentre:F0}",
                Length = 72f,
                Clearance = 13f,
                NavGap = 0f,
                UnderDeckPierGap = 12f,
                ShipWayCentre = shipWayCentre,
            });
            Assert.True(underReport.Passed && underReport.Warnings.Count == 0,
                $"Kit '{kitId}' off-center underdeck u={shipWayCentre}m failed/warned:\n{string.Join("\n", underReport.SummaryLines)}");
            Assert.Equal(0, underReport.NavGapIntrusionCount);
            Assert.Equal(0, underReport.StairSeamFailureCount);
            Assert.Equal(0, underReport.HeadroomFailureCount);

            BridgeKitValidator.ValidationReport navReport = BridgeKitValidator.Validate(kitId, new BridgeKitValidator.ValidationScenario
            {
                Name = $"offcenter_nav_u{shipWayCentre:F0}",
                Length = 72f,
                Clearance = 6f,
                NavGap = 14f,
                ShipWayCentre = shipWayCentre,
            });
            Assert.True(navReport.Passed && navReport.Warnings.Count == 0,
                $"Kit '{kitId}' off-center navgap u={shipWayCentre}m failed/warned:\n{string.Join("\n", navReport.SummaryLines)}");
            Assert.Equal(0, navReport.NavGapIntrusionCount);
            Assert.Equal(0, navReport.StairSeamFailureCount);
            Assert.Equal(0, navReport.HeadroomFailureCount);
        }
    }

    private static void AuditKitPrefabsForBiome(
        RegisteredKit kit,
        Heightmap.Biome biome,
        int biomeTier,
        in BridgeKitContext ctx,
        bool allowCoreWoodInMeadows,
        bool allowHiddenWoodIron,
        bool allowFineWoodInOuterMeadows,
        string ringLabel,
        List<string> violations)
    {
        float len = ctx.BuiltLength;
        float deckH = ctx.DeckHeight;
        float bedY = deckH - Math.Min(kit.MaxPierHeight - 2f, kit.IsViaduct ? 22f : 6f);
        Func<float, float, float> groundAtUV = (u, _) => u <= 2f || u >= len - 2f ? deckH : bedY;

        IReadOnlyList<BridgePieceSpec> pieces = kit.Solver(ctx, groundAtUV);
        Assert.NotEmpty(pieces);

        foreach (string prefab in ExtractPrefabNames(pieces))
        {
            int tier = ClassifyPrefabMinBiomeTier(prefab);
            if (tier < 0)
            {
                violations.Add($"{kit.Id} [{biome} @ {ringLabel}]: unclassified prefab '{prefab}'");
                continue;
            }
            if (allowCoreWoodInMeadows && IsCoreWoodPrefab(prefab))
                continue;
            if (allowHiddenWoodIron && IsHiddenWoodIronCore(prefab))
                continue;
            if (allowFineWoodInOuterMeadows && string.Equals(prefab, "wood_dragon1", StringComparison.OrdinalIgnoreCase))
                continue;
            if (tier > biomeTier)
                violations.Add($"{kit.Id} [{biome} (Tier {biomeTier}) @ {ringLabel}]: out-of-era prefab '{prefab}' (requires Tier {tier})");
        }
    }

    private static BridgeKitContext BuildProgressionContext(RegisteredKit kit, Heightmap.Biome biome, float originX, float originZ)
    {
        float len = Math.Max(kit.MinSpan, Math.Min(kit.MaxSpan, kit.MinSpan >= 56f ? 72f : (kit.IsViaduct ? 48f : Math.Min(kit.MaxSpan, 36f))));
        len = (float)Math.Floor(len / 2f) * 2f;
        float water = 30f;
        float pierDepth = kit.IsViaduct ? Math.Min(kit.MaxPierHeight - 2f, 22f) : Math.Min(kit.MaxPierHeight - 2f, 6f);
        float deckH = kit.IsViaduct ? water + pierDepth : water + 2f;
        bool openNav = len >= 56f && !kit.IsViaduct;

        return new BridgeKitContext
        {
            BuiltLength = len,
            DeckHeight = deckH,
            WaterLevel = water,
            Biome = biome,
            CrossingSeed = 42,
            RuinSeed = 42,
            NavGapStart = openNav ? len * 0.5f - 7f : -1f,
            NavGapEnd = openNav ? len * 0.5f + 7f : -1f,
            IsViaduct = kit.IsViaduct,
            MaxPierHeight = kit.MaxPierHeight,
            Weathered = false,
            OpenGap = openNav,
            PierDepth = pierDepth,
            Clearance = kit.IsViaduct ? pierDepth : deckH - water,
            NearBankY = deckH,
            FarBankY = deckH,
            OverWater = true,
            FromBankX = originX,
            FromBankZ = originZ,
            CrossingWidth = len,
            RiverbedHeight = deckH - pierDepth,
            ShipWayCentre = openNav ? len * 0.5f : -1f,
            ShipWayDeckWidth = openNav ? 12f : -1f,
            ShipWayPierWidth = openNav ? 12f : -1f,
        };
    }

    private static List<Heightmap.Biome> ParseDeclaredBiomes(RegisteredKit kit)
    {
        var list = new List<Heightmap.Biome>();
        foreach (Heightmap.Biome b in RoadBiome.LandBiomes)
            if ((kit.Biomes & b) != 0) list.Add(b);
        return list;
    }

    private static HashSet<string> ExtractPrefabNames(IReadOnlyList<BridgePieceSpec> pieces)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < pieces.Count; i++)
            set.Add(pieces[i].Prefab);
        return set;
    }

    private static bool IsCoreWoodPrefab(string prefab) =>
        prefab.StartsWith("wood_pole_log", StringComparison.OrdinalIgnoreCase)
        || prefab.StartsWith("wood_wall_log", StringComparison.OrdinalIgnoreCase)
        || prefab.StartsWith("wood_log_", StringComparison.OrdinalIgnoreCase);

    private static bool IsHiddenWoodIronCore(string prefab) =>
        string.Equals(prefab, "woodiron_pole", StringComparison.OrdinalIgnoreCase)
        || string.Equals(prefab, "woodiron_beam", StringComparison.OrdinalIgnoreCase);

    private static int BiomeTier(Heightmap.Biome biome) => biome switch
    {
        Heightmap.Biome.Meadows => 0,
        Heightmap.Biome.BlackForest => 1,
        Heightmap.Biome.Swamp => 2,
        Heightmap.Biome.Mountain => 3,
        Heightmap.Biome.Plains => 4,
        Heightmap.Biome.Mistlands => 5,
        Heightmap.Biome.AshLands => 6,
        Heightmap.Biome.DeepNorth => 7,
        _ => throw new ArgumentOutOfRangeException(nameof(biome), biome, "Unexpected biome"),
    };

    /// <summary>
    /// Classifies a vanilla Valheim 1.0.32 prefab into its minimum unlock biome tier
    /// (0=Meadows, 1=BlackForest, 2=Swamp, 3=Mountain, 4=Plains, 5=Mistlands, 6=AshLands, 7=DeepNorth),
    /// or -1 if unrecognized.
    /// </summary>
    private static int ClassifyPrefabMinBiomeTier(string prefab)
    {
        string lower = prefab.ToLowerInvariant();

        // Tier 7: Deep North (Timberwood stave/scale, ice blocks, Deep North standing lanterns, snow lanterns)
        if (lower.StartsWith("stave_", StringComparison.Ordinal)
            || lower.StartsWith("scale_", StringComparison.Ordinal)
            || lower == "piece_icecube"
            || lower == "deepnorth_lantern_standing"
            || lower == "piece_snowlantern")
            return 7;

        // Tier 6: AshLands (Grausten, Flametal, Ashwood, Lava Lantern, Ashlands Brazier)
        if (lower.StartsWith("piece_grausten_", StringComparison.Ordinal)
            || lower.StartsWith("piece_flametal_", StringComparison.Ordinal)
            || lower.StartsWith("ashwood_", StringComparison.Ordinal)
            || lower == "piece_lavalantern"
            || lower == "piece_brazierfloor02")
            return 6;

        // Tier 5: Mistlands (Black Marble, Dvergr pieces, Mist torch, cliff_mistlands2 rock mound)
        if (lower.StartsWith("blackmarble_", StringComparison.Ordinal)
            || lower.StartsWith("piece_dvergr_", StringComparison.Ordinal)
            || lower.StartsWith("dvergrprops_", StringComparison.Ordinal)
            || lower == "piece_groundtorch_mist"
            || lower == "cliff_mistlands2")
            return 5;

        // Tier 4: Plains (Darkwood/Tar, hanging brazier, goblin fence, late banners 08..11)
        if (lower.StartsWith("darkwood_", StringComparison.Ordinal)
            || lower.StartsWith("goblin_", StringComparison.Ordinal)
            || lower == "piece_brazierceiling01"
            || lower is "piece_banner08" or "piece_banner09" or "piece_banner10" or "piece_banner11")
            return 4;

        // Tier 3: Mountain (Standing brazier, Stone Golem crystal wall)
        if (lower == "piece_brazierfloor01" || lower.StartsWith("crystal_wall", StringComparison.Ordinal))
            return 3;

        // Tier 2: Swamp (Wood-iron, Iron grates/floors, Iron standing torches, Swamp-dye banners 04/05/07)
        if (lower.StartsWith("woodiron_", StringComparison.Ordinal)
            || lower.StartsWith("iron_", StringComparison.Ordinal)
            || lower == "piece_groundtorch"
            || lower == "piece_groundtorch_green"
            || lower == "piece_groundtorch_blue"
            || lower is "piece_banner04" or "piece_banner05" or "piece_banner07")
            return 2;

        // Tier 1: Black Forest (Core wood logs, FineWood dragon finials, rough Stone masonry, BF banners 01/02/03/06)
        if (lower.StartsWith("wood_pole_log", StringComparison.Ordinal)
            || lower.StartsWith("wood_wall_log", StringComparison.Ordinal)
            || lower.StartsWith("wood_log_", StringComparison.Ordinal)
            || lower == "wood_dragon1"
            || lower.StartsWith("stone_", StringComparison.Ordinal)
            || lower is "piece_banner01" or "piece_banner02" or "piece_banner03" or "piece_banner06")
            return 1;

        // Tier 0: Meadows (Pure regular wood & wood torch)
        if (lower.StartsWith("wood_", StringComparison.Ordinal)
            || lower == "piece_groundtorch_wood")
            return 0;

        return -1;
    }

    private static RoadCrossing MakeReachCrossing(ReachabilityWorld w, float originX, float span, bool valleyJump)
    {
        Vector2 from = new(originX, 0f);
        Vector2 to = new(originX + span, 0f);
        var c = RoadCrossing.Between(from, to, w.Water - w.BedBelowWater, new Vector2(originX + span * 0.5f, 0f), span, CrossingKind.Bridge);
        c.WaterLevel = w.Water;
        c.ValleyJump = valleyJump;
        return c;
    }

    private sealed class ReachabilityWorld : WorldGenerator
    {
        public readonly float Water = RoadWater.Surface;
        public readonly float OriginX;
        public readonly float Span;
        public readonly float BedBelowWater;
        public readonly float BankOverWater;
        public readonly Heightmap.Biome BiomeKind;
        public readonly bool Sailable;
        public int Seed = 1337;

        public ReachabilityWorld(Heightmap.Biome biome, float originX, float span, float bedBelowWater, float bankOverWater, bool sailable)
        {
            BiomeKind = biome;
            OriginX = originX;
            Span = span;
            BedBelowWater = bedBelowWater;
            BankOverWater = bankOverWater;
            Sailable = sailable;
        }

        public override int GetSeed() => Seed;

        public override float GetHeight(float x, float z)
        {
            float u = x - OriginX;
            if (u <= 0f || u >= Span) return Water + BankOverWater;
            float distEdge = Mathf.Min(u, Span - u);
            float t = Mathf.Clamp01(distEdge / 4f);
            return Mathf.Lerp(Water + BankOverWater, Water - BedBelowWater, t);
        }

        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => BiomeKind;

        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            if (!Sailable) { weight = 0f; width = 0f; return; }
            float mid = OriginX + Span * 0.5f;
            float half = Span * 0.5f + 12f;
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx - mid) / half);
            width = weight > 0f ? half * 2f : 0f;
        }
    }
}
