using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Comprehensive tests for RoadClutter (Phase 1 built-in vanilla rules):
/// planner invariance, zero-impact defaults, audited inert vanilla prefab allowlist/blocklist,
/// deterministic cross-zone stability &amp; island-order independence, blank intersection signposts,
/// Mistlands Dvergr bridge-entry lamps, over-road arch headroom/straightness, hard exclusions
/// (corridor, bridges, stairs, uncompleted bridge jobs, locations, water, slopes, zone boundaries),
/// separate ZDO ownership &amp; interruption reconciliation, zones_reset re-emission, PRC1 binary persistence,
/// mob-aggro/PlayerBase guard, and the bridge jobs link (RoadClutterBridgeJobs).
/// </summary>
[Collection("RoadStatics")]
public sealed class RoadClutterTests : IDisposable
{
    private readonly RoadRules? _previousAmbient = RoadRules.AmbientForTests;

    public RoadClutterTests()
    {
        RoadClutterBridgeJobs.Use(null);
        RoadClutterCatalog.ResetAllForTests();
        RoadClutterManager.Reset();
    }

    public void Dispose()
    {
        RoadRules.AmbientForTests = _previousAmbient;
        RoadClutterBridgeJobs.Use(null);
        RoadClutterCatalog.ResetAllForTests();
        RoadClutterManager.Reset();
    }

    private static RoadSpatialGrid.LaidRoadRead StraightRoad(int id, Vector2 from, Vector2 to, float height = 35f, float step = 2f)
    {
        float len = Vector2.Distance(from, to);
        int n = Mathf.Max(2, Mathf.CeilToInt(len / step) + 1);
        var pts = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            Vector2 p = Vector2.Lerp(from, to, i / (float)(n - 1));
            pts[i] = new Vector3(p.x, height, p.y);
        }
        return new RoadSpatialGrid.LaidRoadRead(id, $"road-{id}", new[] { pts }, manual: false, length: len);
    }

    private static RoadSpatialGrid.LaidRoadRead CurvedRoad(int id, Vector2 center, float radius, float startDeg, float endDeg, float height = 35f)
    {
        int n = 40;
        var pts = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            float rad = Mathf.Lerp(startDeg, endDeg, i / (float)(n - 1)) * Mathf.Deg2Rad;
            pts[i] = new Vector3(center.x + Mathf.Cos(rad) * radius, height, center.y + Mathf.Sin(rad) * radius);
        }
        return new RoadSpatialGrid.LaidRoadRead(id, $"curve-{id}", new[] { pts }, manual: false, length: 60f);
    }

    private sealed class FlatMeadowsWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 220f || Mathf.Abs(wy) > 120f) return 20f;
            float ax = Mathf.Abs(wx);
            if (ax <= 10f) return 26f;
            if (ax >= 14f) return 34f;
            return Mathf.Lerp(26f, 34f, (ax - 10f) / 4f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / 24f);
            width = weight > 0f ? 48f : 0f;
        }
    }

    // --------------------------------------------------------- 1. Planner Invariance & Zero-Impact Default

    [Fact]
    public void EnablingRoadClutterProducesBitIdenticalRoadsStairsAndCrossings()
    {
        byte[] RunAndCapture(bool enableClutter, out byte[] stairsBytes, out List<(Vector2 from, Vector2 to, CrossingKind kind, float width)> crossings)
        {
            using var world = new ValheimWorldScope()
                .WithWorld(new FlatMeadowsWorld())
                .WithZdos()
                .WithZoneSystem()
                .WithScene()
                .AsServer();
            RoadNetworkGenerator.Reset();
            RoadTerrainModifier.ResetForWorld();
            RoadNetworkGenerator.MarkLocationsReady();
            RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());

            RoadRules rules = RoadRules.Plain with
            {
                GradeCap = RoadConstants.DefaultMaxRoadGrade,
                Clutter = RoadClutterConfig.Default with
                {
                    Enabled = enableClutter,
                    Density = ClutterDensity.Rich,
                    AllowArches = enableClutter,
                    AllowLights = enableClutter,
                    AllowSigns = enableClutter,
                },
            };
            RoadRules.AmbientForTests = rules;

            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-128, -48), Max = new Vector2(128, 48) };
            for (int x = -16; x <= 16; x++)
                for (int z = -6; z <= 6; z++)
                    island.Cells.Add(new Vector2Int(x, z));

            ManualRoads.Commit(ManualRoads.Prepare(rules, new[] { new Vector2(-112, 0), new Vector2(112, 0) }, false, new[] { island }), rules);
            if (enableClutter)
            {
                RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
                RoadClutterManager.EnsureIndex(rules, WorldGenerator.instance);
                for (int zx = -2; zx <= 2; zx++)
                    RoadClutterManager.ReserveForNewZone(new Vector2s(zx, 0), rules);
                Assert.True(RoadClutterState.DecidedZoneCount >= 5);
                // The road is a manual one: clutter stands only beside the generated network
                // (RoadClutterTests.AManualRoadGetsNoClutterAndKeepsItsCorridorClear).
                Assert.Equal(0, RoadClutterState.TotalGroupCount);
            }

            byte[] roadBytes = RoadSpatialGrid.SerializeAllRoadPoints()!;
            stairsBytes = StairStructures.Serialize();
            crossings = RoadNetworkGenerator.GetRoadCrossings()
                .Select(c => (c.FromBank, c.ToBank, c.Kind, c.Width))
                .ToList();
            RoadNetworkGenerator.Reset();
            return roadBytes;
        }

        byte[] offRoads = RunAndCapture(false, out byte[] offStairs, out var offCrossings);
        byte[] onRoads = RunAndCapture(true, out byte[] onStairs, out var onCrossings);

        Assert.NotEmpty(offCrossings);
        Assert.Equal(offRoads, onRoads);
        Assert.Equal(offStairs, onStairs);
        Assert.Equal(offCrossings, onCrossings);
    }

    [Fact]
    public void DefaultConfigIsOffAndSkipsIndexingAndPlanning()
    {
        Assert.False(RoadClutterConfig.Default.Enabled);
        Assert.False(RoadClutterConfig.Default.IsActive);
        Assert.Equal(ClutterDensity.Off, RoadClutterConfig.Default.EffectiveDensity);

        RoadClutterIndex? idx = RoadClutterManager.EnsureIndex(RoadRules.Default);
        Assert.Null(idx);
        Assert.Null(RoadClutterManager.CurrentIndex);
    }

    // --------------------------------------------------------- 2. Prefab Allowlist, DisabledIds & Missing-Prefab Handling

    [Fact]
    public void PrefabAllowlistBlocksFunctionalObjectsAndDisabledIdsSkipsConfiguredRules()
    {
        // Functional/gameplay objects and unknown prefabs are rejected by the allowlist.
        Assert.False(RoadClutterCatalog.IsAllowedPrefab("piece_chest_wood", out string chestErr));
        Assert.Contains("excluded", chestErr);
        Assert.False(RoadClutterCatalog.IsAllowedPrefab("dverger_demister_large", out string demisterErr));
        Assert.Contains("excluded", demisterErr);
        Assert.False(RoadClutterCatalog.IsAllowedPrefab("dvergrprops_crate_long", out string crateErr));
        Assert.Contains("excluded", crateErr);
        Assert.False(RoadClutterCatalog.IsAllowedPrefab("MWL_Road_MooringPost", out string customErr));
        Assert.Contains("allowlist", customErr);
        Assert.True(RoadClutterCatalog.IsAllowedPrefab("wood_pole", out string okErr), okErr);

        // Missing optional prefabs are omitted while keeping the rule; missing mandatory prefabs skip the rule.
        RoadClutterCatalog.PrefabExistsOverride = name => name != "wood_beam_1";
        var cfg = RoadClutterConfig.Default with { Enabled = true, AllowLights = true, AllowArches = true, AllowSigns = true };
        IReadOnlyList<ClutterRuleSpec> active = RoadClutterCatalog.ResolveForWorld(cfg);
        ClutterRuleSpec milepost = Assert.Single(active, r => r.Id == "vanilla.milepost_wood");
        Assert.Single(milepost.Pieces); // Optional cross-beam wood_beam_1 omitted cleanly!
        Assert.Equal("wood_pole2", milepost.Pieces[0].Prefab);

        // DisabledIds disables individual rules (by Id or FullId) or the whole built-in pack without editing code.
        RoadClutterCatalog.ResetWorldResolution();
        IReadOnlyList<ClutterRuleSpec> afterRuleDisable = RoadClutterCatalog.ResolveForWorld(
            cfg with { DisabledIds = "vanilla.milepost_wood,vanilla.stone_cairn" });
        Assert.DoesNotContain(afterRuleDisable, r => r.Id == "vanilla.milepost_wood");
        Assert.DoesNotContain(afterRuleDisable, r => r.Id == "vanilla.stone_cairn");

        RoadClutterCatalog.ResetWorldResolution();
        IReadOnlyList<ClutterRuleSpec> afterPackDisable = RoadClutterCatalog.ResolveForWorld(
            cfg with { DisabledIds = RoadClutterCatalog.BuiltInPackGuid });
        Assert.Empty(afterPackDisable);
    }

    // --------------------------------------------------------- 3. Deterministic Cross-Zone & Order Independence

    [Fact]
    public void CrossZonePlanningIsIdenticalAcrossReversedZoneOrderAndReversedRoadDirection()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var cfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich, AllowArches = false, AllowLights = false };
        IReadOnlyList<ClutterRuleSpec> rules = RoadClutterCatalog.ResolveForWorld(cfg);

        // Road spanning across zones (-2, 0), (-1, 0), (0, 0), (1, 0), (2, 0).
        var forwardRoad = StraightRoad(0, new Vector2(-150f, 0f), new Vector2(150f, 0f), height: 35f);
        var reversedRoad = StraightRoad(0, new Vector2(150f, 0f), new Vector2(-150f, 0f), height: 35f);

        RoadClutterIndex idxForward = RoadClutterIndex.Build(1, 0, new[] { forwardRoad }, null, null, null, buildForks: false);
        RoadClutterIndex idxReversed = RoadClutterIndex.Build(1, 0, new[] { reversedRoad }, null, null, null, buildForks: false);

        RoadClutterPlanner.PlanContext MakeCtx(RoadClutterIndex idx) => new()
        {
            WorldSeed = 424242,
            Config = cfg,
            Index = idx,
            ActiveRules = rules,
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };

        Vector2s[] zones = { new(-2, 0), new(-1, 0), new(0, 0), new(1, 0), new(2, 0) };

        // Plan zones left-to-right on forward road.
        var forwardGroups = new List<ClutterGroupPlan>();
        foreach (Vector2s z in zones)
            forwardGroups.AddRange(RoadClutterPlanner.PlanZone(z, MakeCtx(idxForward)));

        // Plan zones right-to-left on reversed road.
        var reverseGroups = new List<ClutterGroupPlan>();
        foreach (Vector2s z in zones.Reverse())
            reverseGroups.AddRange(RoadClutterPlanner.PlanZone(z, MakeCtx(idxReversed)));

        Assert.NotEmpty(forwardGroups);
        forwardGroups.Sort((a, b) => string.CompareOrdinal(a.GroupId, b.GroupId));
        reverseGroups.Sort((a, b) => string.CompareOrdinal(a.GroupId, b.GroupId));

        Assert.Equal(forwardGroups.Count, reverseGroups.Count);
        for (int i = 0; i < forwardGroups.Count; i++)
        {
            ClutterGroupPlan a = forwardGroups[i], b = reverseGroups[i];
            Assert.Equal(a.GroupId, b.GroupId);
            Assert.Equal(a.RuleId, b.RuleId);
            Assert.Equal(a.OwnerZone, b.OwnerZone);
            Assert.Equal(a.Anchor.x, b.Anchor.x, 3);
            Assert.Equal(a.Anchor.z, b.Anchor.z, 3);
            Assert.Equal(a.Pieces.Count, b.Pieces.Count);
            for (int p = 0; p < a.Pieces.Count; p++)
            {
                Assert.Equal(a.Pieces[p].PieceKey, b.Pieces[p].PieceKey);
                Assert.Equal(a.Pieces[p].Position.x, b.Pieces[p].Position.x, 3);
                Assert.Equal(a.Pieces[p].Position.z, b.Pieces[p].Position.z, 3);
            }
        }
    }

    [Fact]
    public void NonFiniteHeightGapsBreakRoadSectionsInsteadOfBridging()
    {
        var pts = new[]
        {
            new Vector3(0f, 35f, 0f),
            new Vector3(10f, 35f, 0f),
            new Vector3(20f, float.NaN, 0f),
            new Vector3(30f, 35f, 0f),
            new Vector3(40f, 35f, 0f),
        };
        var road = new RoadSpatialGrid.LaidRoadRead(0, "gapped", new[] { pts });
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, buildForks: false);

        Assert.Equal(2, idx.Sections.Count);
        Assert.All(idx.Sections, s => Assert.True(s.TotalLength <= 10.1f));
    }

    // --------------------------------------------------------- 4. Intersections, Lights, Arches & BridgeJob Thresholds

    [Fact]
    public void IntersectionSignpostsOrientAlongForkBranchesAndAlwaysSpawnBlank()
    {
        // 3-way T-junction at (0, 0) with West, East, and North branches.
        var roads = new[]
        {
            StraightRoad(0, new Vector2(-100f, 0f), new Vector2(120f, 0f), height: 35f),
            StraightRoad(1, new Vector2(0f, 0f), new Vector2(0f, 90f), height: 35f),
        };

        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, roads, null, null, null, buildForks: true);
        RoadClutterIndex.ForkCluster fork = Assert.Single(idx.Forks);
        Assert.Equal(3, fork.BranchDirections.Count);

        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var signCfg = RoadClutterConfig.Default with { Enabled = true, AllowSigns = true, AllowLights = false };
        ClutterRuleSpec signRule = Assert.Single(RoadClutterCatalog.ResolveForWorld(signCfg), r => r.Id == "vanilla.fork_signpost");

        // Try a few deterministic seeds (signpost is intentionally selective at 35% of forks).
        ClutterGroupPlan? signGroup = null;
        for (int seed = 1; seed <= 30 && signGroup == null; seed++)
        {
            var ctx = new RoadClutterPlanner.PlanContext
            {
                WorldSeed = seed,
                Config = signCfg,
                Index = idx,
                ActiveRules = new[] { signRule },
                FinishedGroundAt = (_, _) => 35f,
                BiomeAt = (_, _) => Heightmap.Biome.Meadows,
            };
            var groups = RoadClutterPlanner.PlanZone(ZoneSystem.GetZone(Vector3.zero), ctx);
            signGroup = groups.FirstOrDefault(g => g.Category == ClutterCategory.Sign);
        }

        Assert.NotNull(signGroup);
        var signArms = signGroup!.Pieces.Where(p => p.Role == ClutterPieceRole.SignArm).ToList();
        Assert.NotEmpty(signArms);
        Assert.All(signArms, arm => Assert.Equal("", arm.SignText));
    }

    [Fact]
    public void MistlandsDvergrLampPlacesAtBridgeEntryWhenAllowLightsIsOnAndBlocksWhenOff()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var westBank = StraightRoad(0, new Vector2(-100f, 0f), new Vector2(-10f, 0f), height: 35f);
        var eastBank = StraightRoad(1, new Vector2(10f, 0f), new Vector2(100f, 0f), height: 35f);
        var crossing = RoadCrossing.Between(new Vector2(-10f, 0f), new Vector2(10f, 0f), RoadWater.Surface - 2f,
            new Vector2(0f, 0f), 8f, CrossingKind.Bridge, FordStyle.None);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { westBank, eastBank }, new[] { crossing }, null, null, buildForks: false);

        // With AllowLights = false, zero light rules resolve!
        var offCfg = RoadClutterConfig.Default with { Enabled = true, AllowLights = false };
        IReadOnlyList<ClutterRuleSpec> offRules = RoadClutterCatalog.ResolveForWorld(offCfg);
        Assert.DoesNotContain(offRules, r => r.Category == ClutterCategory.Light);

        // With AllowLights = true, Dvergr approach lamp activates at Mistlands BridgeEntry thresholds!
        RoadClutterCatalog.ResetWorldResolution();
        var onCfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich, AllowLights = true };
        IReadOnlyList<ClutterRuleSpec> onRules = RoadClutterCatalog.ResolveForWorld(onCfg);
        ClutterRuleSpec lampRule = Assert.Single(onRules, r => r.Id == "vanilla.dvergr_approach_lamp");

        var ctx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 777,
            Config = onCfg,
            Index = idx,
            ActiveRules = new[] { lampRule },
            Crossings = new[] { crossing },
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (_, _) => Heightmap.Biome.Mistlands,
        };

        var placed = new List<ClutterGroupPlan>();
        foreach (Vector2s z in new[] { new Vector2s(-1, 0), new Vector2s(0, 0), new Vector2s(1, 0) })
            placed.AddRange(RoadClutterPlanner.PlanZone(z, ctx));

        Assert.Contains(placed, g => g.SlotType == ClutterSlotType.BridgeEntry && g.RuleId == "vanilla.dvergr_approach_lamp");
    }

    [Fact]
    public void OverRoadArchRequiresAllowArchesStraightRoadAndFullHeadroomClearance()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var archCfg = RoadClutterConfig.Default with { Enabled = true, AllowArches = true };
        IReadOnlyList<ClutterRuleSpec> activeRules = RoadClutterCatalog.ResolveForWorld(archCfg);
        ClutterRuleSpec archRule = Assert.Single(activeRules, r => r.Id == "vanilla.stone_gateway_arch");
        var archOnly = new[] { archRule };

        // 1. Straight flat road: arch succeeds with >= 4.2 m headroom above corridor!
        var straight = StraightRoad(0, new Vector2(-100f, 0f), new Vector2(100f, 0f), height: 35f);
        RoadClutterIndex idxStraight = RoadClutterIndex.Build(1, 0, new[] { straight }, null, null, null, buildForks: false);
        var ctxStraight = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 1001,
            Config = archCfg,
            Index = idxStraight,
            ActiveRules = archOnly,
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (_, _) => Heightmap.Biome.BlackForest,
        };
        var placedArches = new List<ClutterGroupPlan>();
        foreach (Vector2s z in new[] { new Vector2s(-1, 0), new Vector2s(0, 0), new Vector2s(1, 0) })
            placedArches.AddRange(RoadClutterPlanner.PlanZone(z, ctxStraight));
        Assert.NotEmpty(placedArches);
        Assert.All(placedArches, g =>
        {
            Assert.Equal(ClutterCategory.Arch, g.Category);
            foreach (ClutterPiecePlan p in g.Pieces.Where(x => x.Role == ClutterPieceRole.OverheadSpan))
                Assert.True(p.Position.y + RoadClutterCatalog.PieceMinLocalY(p.Prefab) >= 35f + 4.2f - 0.01f);
        });

        // 2. Tight curve (> 10° heading change in 12 m): arch is rejected!
        var curved = CurvedRoad(0, new Vector2(0f, 0f), radius: 18f, startDeg: 0f, endDeg: 180f, height: 35f);
        RoadClutterIndex idxCurved = RoadClutterIndex.Build(1, 0, new[] { curved }, null, null, null, buildForks: false);
        var ctxCurved = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 1001,
            Config = archCfg,
            Index = idxCurved,
            ActiveRules = archOnly,
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (_, _) => Heightmap.Biome.BlackForest,
        };
        Assert.Empty(RoadClutterPlanner.PlanZone(new Vector2s(0, 0), ctxCurved));

        // 3. Low headroom check directly on PassesHardExclusions: span only 2.5 m above road fails!
        var lowPieces = new[]
        {
            new ClutterPiecePlan("g:span", "span", "stone_arch", ClutterPieceRole.OverheadSpan, new Vector3(0f, 37.5f, 0f), 0f, 0f, 0f, 1f, 0f, "", 1.1f),
        };
        Assert.False(RoadClutterPlanner.PassesHardExclusions(archRule, new Vector2s(0, 0), new Vector3(0f, 35f, 0f), 3.5f, lowPieces, idxStraight.Sections, ctxStraight));
    }

    // --------------------------------------------------------- 5. Hard Safety & Exclusion Checks

    [Fact]
    public void HardExclusionsRejectCorridorWaterLocationBridgeStairAndBridgeJobCorridor()
    {
        var road = StraightRoad(0, new Vector2(-80f, 0f), new Vector2(80f, 0f), height: 35f);
        var crossing = RoadCrossing.Between(new Vector2(20f, 0f), new Vector2(40f, 0f), RoadWater.Surface - 2f, new Vector2(30f, 0f), 8f, CrossingKind.Bridge, FordStyle.None);
        var bridgeJob = new ClutterBridgeJobInfo(
            "bj_test", new Vector3(-30f, 35f, 0f), new Vector3(-10f, 35f, 0f), isUncompleted: true);
        RoadClutterBridgeJobs.Use(new FakeBridgeJobs(bridgeJob));

        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, new[] { crossing }, null, new[] { bridgeJob }, buildForks: false);
        var rule = RoadClutterCatalog.BuildBuiltInVanillaPack().Rules.First(r => r.Id == "vanilla.milepost_wood");

        RoadClutterPlanner.PlanContext BaseCtx(Func<float, float, float>? ground = null, Func<Vector2, float, bool>? loc = null) => new()
        {
            WorldSeed = 1,
            Config = RoadClutterConfig.Default with { Enabled = true },
            Index = idx,
            ActiveRules = new[] { rule },
            Crossings = new[] { crossing },
            FinishedGroundAt = ground ?? ((_, _) => 35f),
            BiomeAt = (_, _) => Heightmap.Biome.Meadows,
            OverlapsLocation = loc ?? ((_, _) => false),
        };

        ClutterPiecePlan[] PieceAt(float x, float z) => new[]
        {
            new ClutterPiecePlan("g:p", "p", "wood_pole2", ClutterPieceRole.Prop, new Vector3(x, 35.9f, z), 0f, 0f, 0f, 1f, 0f, "", 0.4f),
        };

        // Safe roadside position (x = 0, z = 4.5 m -> 2.0 m clear outside 2.5 m corridor) PASSES.
        Assert.True(RoadClutterPlanner.PassesHardExclusions(rule, new Vector2s(0, 0), new Vector3(0f, 35f, 4.5f), 0.5f, PieceAt(0f, 4.5f), idx.Sections, BaseCtx()));

        // Inside road driving corridor (z = 1.0 m) REJECTED!
        Assert.False(RoadClutterPlanner.PassesHardExclusions(rule, new Vector2s(0, 0), new Vector3(0f, 35f, 1.0f), 0.5f, PieceAt(0f, 1.0f), idx.Sections, BaseCtx()));

        // Inside crossing bridge envelope (x = 30, z = 4.0 m) REJECTED!
        Assert.False(RoadClutterPlanner.PassesHardExclusions(rule, new Vector2s(0, 0), new Vector3(30f, 35f, 4.0f), 0.5f, PieceAt(30f, 4.0f), idx.Sections, BaseCtx()));

        // Inside uncompleted BridgeJob build corridor (x = -20, z = 3.5 m) REJECTED!
        Assert.False(RoadClutterPlanner.PassesHardExclusions(rule, new Vector2s(0, 0), new Vector3(-20f, 35f, 3.5f), 0.5f, PieceAt(-20f, 3.5f), idx.Sections, BaseCtx()));

        // In water (ground = 29.5 m <= ShallowWaterHeight) REJECTED!
        Assert.False(RoadClutterPlanner.PassesHardExclusions(rule, new Vector2s(0, 0), new Vector3(0f, 29.5f, 4.5f), 0.5f, PieceAt(0f, 4.5f), idx.Sections, BaseCtx(ground: (_, _) => 29.5f)));

        // Inside protected location footprint REJECTED!
        Assert.False(RoadClutterPlanner.PassesHardExclusions(rule, new Vector2s(0, 0), new Vector3(0f, 35f, 4.5f), 0.5f, PieceAt(0f, 4.5f), idx.Sections, BaseCtx(loc: (_, _) => true)));

        // Crossing zone boundary (x = 31.8 m with 0.5 m radius spills into zone (1, 0)) REJECTED!
        Assert.False(RoadClutterPlanner.PassesHardExclusions(rule, new Vector2s(0, 0), new Vector3(31.8f, 35f, 4.5f), 0.5f, PieceAt(31.8f, 4.5f), idx.Sections, BaseCtx()));
    }

    // --------------------------------------------------------- 6. Persistence, Separate ZDO Ownership & Interruption Reconciliation

    [Fact]
    public void StateBinaryPersistenceRoundTripsDecidedZonesAndGroupsAndRejectsCorruptData()
    {
        var zoneEmpty = new Vector2s(3, -4);
        var zoneWithGroup = new Vector2s(0, 0);
        var piece = new ClutterPiecePlan("rc_abc:post", "post", "wood_pole2", ClutterPieceRole.Prop,
            new Vector3(5f, 35.9f, 4.5f), 90f, 2f, -1f, 0.72f, 4f, "→ 180 m", 0.45f);
        var group = new ClutterGroupPlan(
            "rc_abc", RoadClutterCatalog.BuiltInPackGuid, "vanilla.milepost_wood",
            ClutterCategory.Marker, ClutterSlotType.Roadside, ClutterPriority.Low, 0x123456789ABCDEFUL,
            zoneWithGroup, new Vector3(5f, 35f, 4.5f), 1.25f, 90f, 45f, 24f, "", new[] { piece }, completed: true);

        RoadClutterState.RecordZoneDecision(zoneEmpty, Array.Empty<ClutterGroupPlan>());
        RoadClutterState.RecordZoneDecision(zoneWithGroup, new[] { group });

        byte[] bytes = RoadClutterState.Serialize();
        RoadClutterState.Reset();
        Assert.Equal(0, RoadClutterState.DecidedZoneCount);

        RoadClutterState.Load(bytes);
        Assert.True(RoadClutterState.IsZoneDecided(zoneEmpty));
        Assert.True(RoadClutterState.IsZoneDecided(zoneWithGroup));
        Assert.Equal(2, RoadClutterState.DecidedZoneCount);

        ClutterGroupPlan restored = Assert.Single(RoadClutterState.GetGroupsInZone(zoneWithGroup));
        Assert.Equal("rc_abc", restored.GroupId);
        Assert.True(restored.Completed);
        Assert.Equal(1.25f, restored.FootprintRadius, 3);
        ClutterPiecePlan rp = Assert.Single(restored.Pieces);
        Assert.Equal("rc_abc:post", rp.PieceKey);
        Assert.Equal("→ 180 m", rp.SignText);
        Assert.Equal(4f, rp.InitialFuel, 3);

        // Read-only clear-areas lookup returns exact committed footprint.
        var clearAreas = RoadClutterState.GetClearAreas(zoneWithGroup);
        var area = Assert.Single(clearAreas);
        Assert.Equal(1.25f, area.radius, 3);

        // Corrupt bytes throw cleanly (handled by RoadNetworkPersistence.ReadOrKeep).
        byte[] bad = (byte[])bytes.Clone();
        bad[0] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => RoadClutterState.Load(bad));
    }

    [Fact]
    public void ClutterUsesSeparateZdoIdentityReconcilesInterruptedSpawnsAndRespectsPlayerBuilds()
    {
        using var world = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        // Register dummy prefabs in test ZNetScene.
        ZNetScene.instance!.AddPrefab("wood_pole2");
        ZNetScene.instance.AddPrefab("sign");

        var zone = new Vector2s(0, 0);
        var p1 = new ClutterPiecePlan("rc_g1:base", "base", "wood_pole2", ClutterPieceRole.Prop,
            new Vector3(4f, 35.9f, 4.5f), 0f, 0f, 0f, 0.7f, 0f, "", 0.4f);
        var p2 = new ClutterPiecePlan("rc_g1:arm", "arm", "sign", ClutterPieceRole.SignArm,
            new Vector3(4f, 36.7f, 4.5f), 90f, 0f, 0f, 0.7f, 0f, "← 240 m", 0.5f);
        var group = new ClutterGroupPlan(
            "rc_g1", "test.pack", "rule.sign", ClutterCategory.Sign, ClutterSlotType.Intersection,
            ClutterPriority.High, 1234UL, zone, new Vector3(4f, 35f, 4.5f), 1.1f, 50f, 50f, 10f, "",
            new[] { p1, p2 }, completed: false);

        RoadClutterState.RecordZoneDecision(zone, new[] { group });

        // Simulate an interrupted prior spawn where p1 already exists as a ZDO with ClutterPieceHash.
        ZDO preExisting = ZDOMan.instance!.CreateNewZDO(p1.Position, p1.Prefab.GetStableHashCode());
        preExisting.Set(RoadClutterState.ClutterMarkerHash, 1);
        preExisting.Set(RoadClutterState.ClutterGroupHash, group.GroupId);
        preExisting.Set(RoadClutterState.ClutterPieceHash, p1.PieceKey);
        preExisting.Set(RoadClutterState.ClutterPackHash, group.PackGuid);

        // Also place a player-owned piece in the same zone far from the clutter group so we verify cleanup never touches it!
        ZDO playerWall = ZDOMan.instance.CreateNewZDO(new Vector3(20f, 35f, 20f), "wood_wall".GetStableHashCode());
        playerWall.Set(ZDOVars.s_creator, 99999L);

        // OnZoneSpawned finishes ONLY p2 (reconciling p1 without duplication!), marks group completed, and NEVER sets StructurePlans.MarkerHash!
        int spawned = RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Ghost, RoadRules.Default);
        Assert.Equal(1, spawned);
        Assert.True(RoadClutterState.GetGroupsInZone(zone)[0].Completed);
        Assert.False(StructurePlans.ZoneHasLivePieces(zone)); // Separate ownership!

        // Calling OnZoneSpawned again spawns 0 (no prop farming after completion!).
        Assert.Equal(0, RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Ghost, RoadRules.Default));

        // Scoped pack cleanup destroys ONLY test.pack clutter ZDOs and preserves playerWall!
        int cleared = RoadClutterPlacement.ClearClutterPieces("test.pack");
        Assert.Equal(2, cleared);
        Assert.True(ZDOMan.instance.m_objectsByID.ContainsKey(playerWall.m_uid));
    }

    [Fact]
    public void PlayerPieceInsidePendingClutterFootprintVetoesAndRetiresGroup()
    {
        using var world = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        ZNetScene.instance!.AddPrefab("wood_pole2");
        var zone = new Vector2s(0, 0);
        var p1 = new ClutterPiecePlan("rc_v1:post", "post", "wood_pole2", ClutterPieceRole.Prop,
            new Vector3(6f, 35.9f, 6f), 0f, 0f, 0f, 0.8f, 0f, "", 0.5f);
        var group = new ClutterGroupPlan(
            "rc_v1", "test.pack", "rule.post", ClutterCategory.Marker, ClutterSlotType.Roadside,
            ClutterPriority.Low, 999UL, zone, new Vector3(6f, 35f, 6f), 0.8f, 50f, 30f, 15f, "",
            new[] { p1 }, completed: false);
        RoadClutterState.RecordZoneDecision(zone, new[] { group });

        // Player builds right on top of the pending clutter site before spawn.
        ZDO playerBuild = ZDOMan.instance!.CreateNewZDO(new Vector3(6.2f, 35f, 6.1f), "wood_wall".GetStableHashCode());
        playerBuild.Set(ZDOVars.s_creator, 123456L);

        int spawned = RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Ghost, RoadRules.Default);
        Assert.Equal(0, spawned);
        Assert.Empty(RoadClutterState.GetGroupsInZone(zone)); // Retired cleanly!
        Assert.True(ZDOMan.instance.m_objectsByID.ContainsKey(playerBuild.m_uid));
    }

    [Fact]
    public void DensityTiersScaleOpenRoadBudgetAndLeaveWildernessPredominantlyEmpty()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var longRoad = StraightRoad(0, new Vector2(-600f, 0f), new Vector2(600f, 0f), height: 35f);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { longRoad }, null, null, null, buildForks: false);

        int CountFor(ClutterDensity density)
        {
            RoadClutterCatalog.ResetWorldResolution();
            RoadClutterState.Reset();
            var cfg = RoadClutterConfig.Default with { Enabled = true, Density = density, AllowArches = false, AllowLights = false };
            IReadOnlyList<ClutterRuleSpec> rules = RoadClutterCatalog.ResolveForWorld(cfg);
            int count = 0;
            for (int zx = -10; zx <= 10; zx++)
            {
                var zone = new Vector2s(zx, 0);
                var ctx = new RoadClutterPlanner.PlanContext
                {
                    WorldSeed = 5150,
                    Config = cfg,
                    Index = idx,
                    ActiveRules = rules,
                    WorldRuleCounts = RoadClutterState.CountActiveGroupsByRule(),
                    FinishedGroundAt = (_, _) => 35f,
                    BiomeAt = (_, _) => Heightmap.Biome.Meadows,
                };
                List<ClutterGroupPlan> placed = RoadClutterPlanner.PlanZone(zone, ctx);
                RoadClutterState.RecordZoneDecision(zone, placed);
                count += placed.Count;
            }
            return count;
        }

        int sparse = CountFor(ClutterDensity.Sparse);
        int normal = CountFor(ClutterDensity.Normal);
        int rich = CountFor(ClutterDensity.Rich);

        Assert.True(sparse >= 1, "Sparse should still place at least 1 vignette across 1.2 km");
        Assert.True(sparse <= normal, $"Expected sparse ({sparse}) <= normal ({normal})");
        Assert.True(normal <= rich, $"Expected normal ({normal}) <= rich ({rich})");
        // Over 1200 m of wild road, Normal budget (90 m window) keeps vignettes measured (~10-15 groups max) while Rich scales noticeably denser.
        Assert.True(normal <= 16, $"Normal density should stay measured across 1.2 km, got {normal} groups");
        Assert.True(rich > normal, $"Rich density ({rich}) should place more groups than Normal ({normal}) across 1.2 km");
    }

    [Fact]
    public void ResetZoneRegeneratedFreshReEmitsClutterOnceWhileClientReloadAndPlayerPiecesDoNot()
    {
        using var world = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        ZNetScene.instance!.AddPrefab("wood_pole2");
        ZNetScene.instance.AddPrefab("sign");

        var zone = new Vector2s(0, 0);
        var p1 = new ClutterPiecePlan("rc_zr1:base", "base", "wood_pole2", ClutterPieceRole.Prop,
            new Vector3(4f, 35.9f, 4.5f), 0f, 0f, 0f, 0.7f, 0f, "", 0.4f);
        var p2 = new ClutterPiecePlan("rc_zr1:arm", "arm", "sign", ClutterPieceRole.SignArm,
            new Vector3(4f, 36.7f, 4.5f), 90f, 0f, 0f, 0.7f, 0f, "← 240 m", 0.5f);
        var group = new ClutterGroupPlan(
            "rc_zr1", "test.pack", "rule.sign", ClutterCategory.Sign, ClutterSlotType.Intersection,
            ClutterPriority.High, 4321UL, zone, new Vector3(4f, 35f, 4.5f), 1.1f, 50f, 50f, 10f, "",
            new[] { p1, p2 }, completed: false);

        RoadClutterState.RecordZoneDecision(zone, new[] { group });

        int CountLiveClutter()
        {
            var zdos = new List<ZDO>();
            ZDOMan.instance!.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
            return zdos.Count(z => z.GetInt(RoadClutterState.ClutterMarkerHash) == 1);
        }

        void WipeClutterZdos()
        {
            ZDOMan.instance!.Zdos.RemoveAll(z => z.GetSector() == zone && z.GetInt(RoadClutterState.ClutterMarkerHash) == 1);
        }

        // 1. Initial fresh spawn emits both pieces and marks the group Completed.
        Assert.Equal(2, RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Full, RoadRules.Default));
        Assert.True(RoadClutterState.IsZoneDecided(zone));
        Assert.True(RoadClutterState.GetGroupsInZone(zone)[0].Completed);
        Assert.Equal(2, CountLiveClutter());

        // 2. Wiping clutter ZDOs + normal SpawnMode.Client reload must NOT re-spawn (no prop farming!).
        WipeClutterZdos();
        Assert.Equal(0, CountLiveClutter());
        Assert.Equal(0, RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Client, RoadRules.Default));
        Assert.Equal(0, CountLiveClutter());
        Assert.True(RoadClutterState.GetGroupsInZone(zone)[0].Completed);

        // 3. Wiping clutter ZDOs + fresh SpawnMode.Full (Upgrade World zones_reset, no player pieces) re-emits once!
        Assert.Equal(2, RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Full, RoadRules.Default));
        Assert.Equal(2, CountLiveClutter());
        Assert.True(RoadClutterState.GetGroupsInZone(zone)[0].Completed);

        // Calling SpawnMode.Full again while live clutter ZDOs stand must NOT duplicate.
        Assert.Equal(0, RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Full, RoadRules.Default));
        Assert.Equal(2, CountLiveClutter());

        // 4. Wiping clutter ZDOs + player piece present + SpawnMode.Full must NOT re-emit!
        WipeClutterZdos();
        Assert.Equal(0, CountLiveClutter());
        ZDO playerPiece = ZDOMan.instance!.CreateNewZDO(new Vector3(20f, 35f, 20f), "wood_wall".GetStableHashCode());
        playerPiece.Set(ZDOVars.s_creator, 99999L);

        Assert.Equal(0, RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Full, RoadRules.Default));
        Assert.Equal(0, CountLiveClutter());
        Assert.True(RoadClutterState.GetGroupsInZone(zone)[0].Completed);
    }

    [Fact]
    public void CompletingBridgeJobRetiresItsTemporaryWarningClutter()
    {
        using var world = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        ZNetScene.instance!.AddPrefab("wood_pole");
        var crossing = RoadCrossing.Between(new Vector2(-10f, 0f), new Vector2(10f, 0f), RoadWater.Surface - 2f,
            new Vector2(0f, 0f), 8f, CrossingKind.Bridge, FordStyle.None);

        // When Bridge Jobs is absent: optional reflection helper safely reports empty/false/0.
        Assert.Equal(0, RoadClutterBridgeJobs.LinkRevision);
        Assert.Empty(RoadClutterBridgeJobs.UncompletedSnapshot());
        Assert.False(RoadClutterBridgeJobs.BlocksTopologyLink(crossing, RoadClutterBridgeJobs.UncompletedSnapshot()));
        Assert.False(RoadClutterBridgeJobs.IsJobUncompleted("bj_standalone"));

        const string jobId = "bj_standalone";
        var zone = new Vector2s(0, 0);
        var warnPiece = new ClutterPiecePlan("rc_bj:post", "post", "wood_pole", ClutterPieceRole.Prop,
            new Vector3(-14f, 35.45f, 4f), 0f, 0f, 0f, 0.7f, 0f, "", 0.35f);
        var warnGroup = new ClutterGroupPlan(
            "rc_bj", RoadClutterCatalog.BuiltInPackGuid, "vanilla.bridge_job_warning",
            ClutterCategory.Marker, ClutterSlotType.BridgeJob, ClutterPriority.High, 555UL, zone,
            new Vector3(-14f, 35f, 4f), 0.6f, 16f, 12f, 8f, jobId, new[] { warnPiece }, completed: false);
        RoadClutterState.RecordZoneDecision(zone, new[] { warnGroup });
        Assert.Equal(1, RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Ghost, RoadRules.Default));
        Assert.Single(RoadClutterState.GetGroupsInZone(zone));

        // Retiring the bridge job's temporary BridgeJob warning clutter destroys its ZDO and retires the group cleanly.
        Assert.Equal(1, RoadClutterManager.RetireBridgeJobClutter(jobId));
        Assert.Empty(RoadClutterState.GetGroupsInZone(zone));
    }

    // --------------------------------------------------------- 7. Delta Sync, Topology Deltas & Manual Road Appends

    private static RoadSpatialGrid.PlannedPath MakePlannedSegment(Vector2 from, Vector2 to, float height = 35f, float width = 4f)
    {
        var pts = new List<Vector2>();
        var hs = new List<float>();
        float len = Vector2.Distance(from, to);
        int steps = Math.Max(1, Mathf.CeilToInt(len));
        for (int i = 0; i <= steps; i++)
        {
            pts.Add(Vector2.Lerp(from, to, i / (float)steps));
            hs.Add(height);
        }
        return new RoadSpatialGrid.PlannedPath(pts, hs, width, len, false);
    }

    [Fact]
    public void AManualRoadAppendedBesideClutterRetiresTheGroupsInItsCorridorAndKeepsPlayerPieces()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);

        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkSync.Reset();
        RoadTopologyService.PublishForTests(null);
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();

        try
        {
            ZNetScene.instance!.AddPrefab("wood_pole");
            ZNetScene.instance.AddPrefab("wood_pole2");
            ZNetScene.instance.AddPrefab("sign");
            ZNetScene.instance.AddPrefab("wood_wall");

            var clutterRules = RoadRules.Plain with
            {
                Clutter = RoadClutterConfig.Default with
                {
                    Enabled = true,
                    Density = ClutterDensity.Normal,
                    AllowSigns = true,
                    AllowArches = true,
                    AllowLights = true,
                }
            };

            // 1. Seed base road along z = 0 (-40..40) inside zone (0, 0) and record its laid road.
            RoadNetworkGenerator.MarkLocationsReady();
            RoadSpatialGrid.PlannedPath baseRoad = MakePlannedSegment(new Vector2(-40f, 0f), new Vector2(40f, 0f), height: 35f);
            RoadSpatialGrid.Commit(baseRoad);
            RoadSpatialGrid.RecordLaid(new[] { baseRoad }, "Base road", manual: false, committed: baseRoad.TotalLength);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();
            RoadNetworkPersistence.NetworkGenerated(clutterRules);
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

            int v0 = RoadSpatialGrid.RoadNetworkVersion;
            RoadClutterIndex? idxV0 = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(idxV0);
            Assert.Equal(v0, idxV0!.NetworkVersion);
            Assert.Single(idxV0.Sections);

            // 2. Append a manual branch road north from (0, 2) to (0, 80) into zone (0, 1).
            RoadSpatialGrid.PlannedPath branch = MakePlannedSegment(new Vector2(0f, 2f), new Vector2(0f, 80f), height: 35f);
            RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
                branch.Points[0], v0, clutterRules);

            int v1 = RoadSpatialGrid.RoadNetworkVersion;
            Assert.NotEqual(v0, v1);

            // Append reconciled/invalidated stale index; EnsureIndex now indexes BOTH base + appended branch!
            RoadClutterIndex? idxV1 = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(idxV1);
            Assert.Equal(v1, idxV1!.NetworkVersion);
            Assert.Equal(2, idxV1.Sections.Count);

            var zone00 = new Vector2s(0, 0);
            var zone01 = new Vector2s(0, 1);
            Assert.NotEmpty(RoadClearAreaManager.GetOrCreateClearAreas(zone01));

            // 3. Emit clutter across BOTH zones:
            //    - survivingGroup: beside base road at (-28, 35, 3) in zone (0, 0)
            //    - junctionSignGroup: fork signpost at (3, 35, 3) in zone (0, 0) at the branch junction
            //    - branchOrphanGroup: roadside post at (3, 35, 64) in zone (0, 1) beside the manual branch
            //    - playerPiece: player-built ZDO at (3, 35, 64) in zone (0, 1), never touched though it carries the clutter marker
            var survivingGroup = new ClutterGroupPlan(
                "rc_survive", RoadClutterCatalog.BuiltInPackGuid, "vanilla.milepost", ClutterCategory.Marker,
                ClutterSlotType.Roadside, ClutterPriority.Normal, 1001UL, zone00,
                new Vector3(-28f, 35f, 3f), 0.9f, 40f, 30f, 10f, "",
                new[] { new ClutterPiecePlan("rc_survive:p", "p", "wood_pole", ClutterPieceRole.Prop,
                    new Vector3(-28f, 35.45f, 3f), 0f, 0f, 0f, 1f, 0f, "", 0.4f) },
                completed: false);

            var junctionSignGroup = new ClutterGroupPlan(
                "rc_junc_sign", RoadClutterCatalog.BuiltInPackGuid, "vanilla.fork_sign", ClutterCategory.Sign,
                ClutterSlotType.Intersection, ClutterPriority.High, 1002UL, zone00,
                new Vector3(3f, 35f, 3f), 1.0f, 50f, 50f, 10f, "",
                new[] { new ClutterPiecePlan("rc_junc_sign:s", "s", "sign", ClutterPieceRole.SignArm,
                    new Vector3(3f, 36.2f, 3f), 0f, 0f, 0f, 1f, 0f, "→ 80 m", 0.5f) },
                completed: false);

            var branchOrphanGroup = new ClutterGroupPlan(
                "rc_branch_orphan", RoadClutterCatalog.BuiltInPackGuid, "vanilla.milepost", ClutterCategory.Marker,
                ClutterSlotType.Roadside, ClutterPriority.Normal, 1003UL, zone01,
                new Vector3(3f, 35f, 64f), 0.9f, 40f, 30f, 10f, "",
                new[] { new ClutterPiecePlan("rc_branch_orphan:p", "p", "wood_pole2", ClutterPieceRole.Prop,
                    new Vector3(3f, 35.45f, 64f), 0f, 0f, 0f, 1f, 0f, "", 1.0f) },
                completed: false);

            RoadClutterState.RecordZoneDecision(zone00, new[] { survivingGroup, junctionSignGroup });
            RoadClutterState.RecordZoneDecision(zone01, new[] { branchOrphanGroup });

            Assert.Equal(2, RoadClutterPlacement.OnZoneSpawned(zone00, ZoneSystem.SpawnMode.Ghost, clutterRules));
            Assert.Equal(1, RoadClutterPlacement.OnZoneSpawned(zone01, ZoneSystem.SpawnMode.Ghost, clutterRules));

            ZDO playerPiece = ZDOMan.instance!.CreateNewZDO(new Vector3(3f, 35.45f, 64f), "wood_wall".GetStableHashCode());
            playerPiece.Set(ZDOVars.s_creator, 777777L);
            playerPiece.Set(RoadClutterState.ClutterMarkerHash, 1);

            Assert.Equal(2, RoadClutterState.GetClearAreas(zone00).Count);
            Assert.Single(RoadClutterState.GetClearAreas(zone01));

            // 4. A second manual road laid beside the branch's roadside post: the post now stands inside the new road's
            //    corridor (the planner's clearance, RoadClutterPlanner.CorridorClearance: 2 m + 0.25 m + its 1 m radius), so the
            //    append's reconcile retires its group and destroys its piece; the player's piece and the base road's groups stay.
            RoadSpatialGrid.PlannedPath beside = MakePlannedSegment(new Vector2(4f, 67f), new Vector2(40f, 67f), height: 35f);
            RoadNetworkGenerator.AppendManualRoad(new[] { beside }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
                beside.Points[0], v1, clutterRules);
            ZDOMan.instance.ProcessDestroyed();

            Assert.Empty(RoadClutterState.GetGroupsInZone(zone01));
            Assert.Equal(2, RoadClutterState.GetGroupsInZone(zone00).Count);
            Assert.NotNull(ZDOMan.instance.GetZDO(playerPiece.m_uid));
            var z01Zdos = new List<ZDO>();
            ZDOMan.instance.FindObjects(zone01, z01Zdos, new HashSet<ZoneSystem.SectorIndex>());
            Assert.DoesNotContain(z01Zdos, z => z.GetInt(RoadClutterState.ClutterMarkerHash) == 1 && !PlayerChanges.IsPlayers(z));

            // The append invalidated the index: the next build reads all three roads.
            RoadClutterIndex? idxV2 = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(idxV2);
            Assert.Equal(RoadSpatialGrid.RoadNetworkVersion, idxV2!.NetworkVersion);
            Assert.Equal(3, idxV2.Sections.Count);
        }
        finally
        {
            RoadTopologyService.PublishForTests(null);
            RoadNetworkSync.Reset();
            RoadTerrainModifier.ResetForWorld();
            RoadNetworkGenerator.Reset();
            NetworkCutoff.Forget();
        }
    }

    [Fact]
    public void TheClutterIndexIsKeptWhileOnlyTheTopologyChanges()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);

        RoadNetworkGenerator.Reset();
        RoadTopologyService.PublishForTests(null);

        try
        {
            var clutterRules = RoadRules.Plain with
            {
                Clutter = RoadClutterConfig.Default with
                {
                    Enabled = true,
                    Density = ClutterDensity.Normal,
                    AllowSigns = true,
                }
            };

            RoadSpatialGrid.PlannedPath westBank = MakePlannedSegment(new Vector2(0f, 0f), new Vector2(40f, 0f), height: 35f);
            RoadSpatialGrid.PlannedPath eastBank = MakePlannedSegment(new Vector2(60f, 0f), new Vector2(100f, 0f), height: 35f);
            RoadSpatialGrid.Commit(westBank);
            RoadSpatialGrid.Commit(eastBank);
            RoadSpatialGrid.RecordLaid(new[] { westBank }, "West bank", manual: false, committed: westBank.TotalLength);
            RoadSpatialGrid.RecordLaid(new[] { eastBank }, "East bank", manual: false, committed: eastBank.TotalLength);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.NetworkGenerated(clutterRules);
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

            var bridgeCrossing = RoadCrossing.Between(new Vector2(40f, 0f), new Vector2(60f, 0f), 30f,
                new Vector2(50f, 0f), 20f, CrossingKind.Bridge, FordStyle.None);
            RoadNetworkGenerator.CrossingRegistry.Add(bridgeCrossing);

            var topoPoints = new List<RoadTopology.SourcePoint>();
            foreach (RoadSpatialGrid.RoadPoint rp in RoadSpatialGrid.SnapshotAllRoadPoints())
                if (!rp.cutOnly) topoPoints.Add(new RoadTopology.SourcePoint(rp.p, rp.h, rp.w, rp.IsRoad));

            int netVer = RoadSpatialGrid.RoadNetworkVersion;
            RoadTopology topoV1 = RoadTopology.Build(netVer, RoadRide.Reach, topoPoints,
                new[] { new RoadTopology.SourceLink(new Vector2(40f, 0f), new Vector2(60f, 0f)) },
                Array.Empty<RoadTopology.SourceLocation>());
            RoadTopologyService.PublishForTests(topoV1);

            RoadClutterIndex? idxV1 = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(idxV1);
            Assert.Equal(2, idxV1!.Thresholds.Count);

            var addedPts = new List<RoadTopology.SourcePoint> { new(new Vector2(101f, 0f), 35f, 4f, walked: true) };
            RoadTopology topoV2 = RoadTopology.Build(netVer + 1, RoadRide.Reach, topoPoints.Concat(addedPts),
                new[] { new RoadTopology.SourceLink(new Vector2(40f, 0f), new Vector2(60f, 0f)) },
                Array.Empty<RoadTopology.SourceLocation>());
            RoadTopologyService.PublishForTests(topoV2);

            RoadClutterIndex? idxV2 = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            // The index reads no topology: a new topology keeps it.
            Assert.Same(idxV1, idxV2);
        }
        finally
        {
            RoadTopologyService.PublishForTests(null);
            RoadNetworkGenerator.Reset();
        }
    }

    // --------------------------------------------------------- 9. Reload Persistence, Live BridgeJobs Subscription, Pack Rules & Cross-Window Spacing

    [Fact]
    public void ClutterSettingsSurviveSaveAndReloadAndReserveNewZones()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);

        RoadNetworkGenerator.Reset();
        RoadNetworkPersistence.Reset();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();

        try
        {
            RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
            var savedRules = RoadRules.Plain with
            {
                Clutter = RoadClutterConfig.Default with
                {
                    Enabled = true,
                    Density = ClutterDensity.Rich,
                    AllowArches = true,
                    AllowLights = true,
                    AllowSigns = true,
                    DisabledIds = "vanilla.stone_cairn",
                },
            };

            RoadSpatialGrid.PlannedPath road = MakePlannedSegment(new Vector2(-120f, 0f), new Vector2(120f, 0f), height: 34f);
            RoadSpatialGrid.Commit(road);
            RoadSpatialGrid.RecordLaid(new[] { road }, "Reload road", manual: false, committed: road.TotalLength);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();
            RoadNetworkPersistence.NetworkGenerated(savedRules);
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

            RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());

            // Simulate full server restart with Ambient clutter turned OFF.
            RoadClutterManager.Reset();
            RoadNetworkGenerator.Reset();
            RoadNetworkPersistence.Reset();
            RoadRules.AmbientForTests = RoadRules.Plain with { Clutter = RoadClutterConfig.Default };

            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), RoadSpatialGrid.LastReadRefusal);
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            Assert.Empty(RoadNetworkPersistence.KeptRecords);

            RoadClutterConfig loaded = RoadRules.OfNetwork.Clutter;
            Assert.True(loaded.Enabled);
            Assert.Equal(ClutterDensity.Rich, loaded.Density);
            Assert.True(loaded.AllowArches);
            Assert.True(loaded.AllowLights);
            Assert.True(loaded.AllowSigns);
            Assert.Equal("vanilla.stone_cairn", loaded.DisabledIds);
            Assert.True(RoadClutterManager.Ready);

            // Pre-warm the index synchronously before direct ReserveForNewZone calls.
            Assert.NotNull(RoadClutterManager.EnsureIndex(RoadRules.OfNetwork, WorldGenerator.instance));

            // Newly generated zones after reload still reserve clutter groups!
            RoadClutterManager.ReserveForNewZone(new Vector2s(-1, 0), RoadRules.OfNetwork);
            RoadClutterManager.ReserveForNewZone(new Vector2s(0, 0), RoadRules.OfNetwork);
            RoadClutterManager.ReserveForNewZone(new Vector2s(1, 0), RoadRules.OfNetwork);
            Assert.True(RoadClutterState.TotalGroupCount > 0, "Expected clutter groups to be reserved after world reload");
        }
        finally
        {
            RoadNetworkGenerator.Reset();
            RoadNetworkPersistence.Reset();
            NetworkCutoff.Forget();
        }
    }

    /// <summary>A bridge jobs owner for the tests: its jobs, a corridor of each job's banks grown 2 m along and 4 m across, and
    /// the count of corridor questions asked.</summary>
    internal sealed class FakeBridgeJobs : IClutterBridgeJobs
    {
        public readonly List<ClutterBridgeJobInfo> Jobs;
        public int CorridorQueries;
        public int Revision { get; private set; } = 1;
        public event Action? Changed;

        public FakeBridgeJobs(params ClutterBridgeJobInfo[] jobs) => Jobs = new List<ClutterBridgeJobInfo>(jobs);

        public IReadOnlyList<ClutterBridgeJobInfo> Uncompleted() => Jobs;

        public bool InUncompletedCorridor(Vector3 position, float padding)
        {
            CorridorQueries++;
            var p = new Vector2(position.x, position.z);
            foreach (ClutterBridgeJobInfo job in Jobs)
            {
                Vector2 along = (job.ToBank2D - job.FromBank2D).normalized;
                float span = Vector2.Distance(job.FromBank2D, job.ToBank2D);
                Vector2 rel = p - job.FromBank2D;
                float a = Vector2.Dot(rel, along);
                float across = Mathf.Abs(rel.x * -along.y + rel.y * along.x);
                if (a >= -(2f + padding) && a <= span + 2f + padding && across <= 4f + padding) return true;
            }
            return false;
        }

        public void Close(string jobId)
        {
            Jobs.RemoveAll(j => j.JobId == jobId);
            Revision++;
            Changed?.Invoke();
        }
    }

    [Fact]
    public void BridgeJobsLinkRetiresWarningClutterOnCloseAndAsksTheOwnerForCorridors()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        var jobs = new FakeBridgeJobs(new ClutterBridgeJobInfo("bj_live_1", new Vector3(-10f, 35f, 0f), new Vector3(10f, 35f, 0f)));
        RoadClutterBridgeJobs.Use(jobs);
        ZNetScene.instance!.AddPrefab("wood_pole");

        Assert.Equal(1, RoadClutterBridgeJobs.LinkRevision);
        Assert.Single(RoadClutterBridgeJobs.UncompletedSnapshot());
        Assert.True(RoadClutterBridgeJobs.IsJobUncompleted("bj_live_1"));

        // The corridor is the owner's answer.
        Assert.True(RoadClutterBridgeJobs.IsPointInUncompletedJobCorridor(new Vector3(0f, 35f, 3.0f), 0.5f));
        Assert.False(RoadClutterBridgeJobs.IsPointInUncompletedJobCorridor(new Vector3(0f, 35f, 10.0f), 0.5f));
        Assert.Equal(2, jobs.CorridorQueries);

        var zone = new Vector2s(0, 0);
        var warnPiece = new ClutterPiecePlan("rc_bj_live:post", "post", "wood_pole", ClutterPieceRole.Prop,
            new Vector3(-14f, 35.45f, 4f), 0f, 0f, 0f, 0.7f, 0f, "", 0.35f);
        var warnGroup = new ClutterGroupPlan(
            "rc_bj_live", RoadClutterCatalog.BuiltInPackGuid, "vanilla.bridge_job_warning",
            ClutterCategory.Marker, ClutterSlotType.BridgeJob, ClutterPriority.High, 777UL, zone,
            new Vector3(-14f, 35f, 4f), 0.6f, 16f, 12f, 8f, "bj_live_1", new[] { warnPiece }, completed: false);
        RoadClutterState.RecordZoneDecision(zone, new[] { warnGroup });
        Assert.Equal(1, RoadClutterPlacement.OnZoneSpawned(zone, ZoneSystem.SpawnMode.Ghost, RoadRules.Default));
        Assert.Single(RoadClutterState.GetGroupsInZone(zone));

        // A cached clutter index, so the close is seen to drop it.
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var activeRules = RoadRules.Plain with { Clutter = RoadClutterConfig.Default with { Enabled = true } };
        Assert.NotNull(RoadClutterManager.EnsureIndex(activeRules, WorldGenerator.instance));

        // The job closes: its warning clutter retires, its piece is destroyed, the index is dropped.
        jobs.Close("bj_live_1");

        Assert.Empty(RoadClutterState.GetGroupsInZone(zone));
        Assert.Null(RoadClutterManager.CurrentIndex);
        ZDOMan.instance!.ProcessDestroyed();
        var remainingZdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(zone, remainingZdos, new HashSet<ZoneSystem.SectorIndex>());
        Assert.DoesNotContain(remainingZdos, z => z.GetInt(RoadClutterState.ClutterMarkerHash) == 1);

        // Unlinked, the owner's changes reach clutter no more.
        RoadClutterBridgeJobs.Use(null);
        Assert.Equal(0, RoadClutterBridgeJobs.LinkRevision);
        Assert.False(RoadClutterBridgeJobs.IsPointInUncompletedJobCorridor(new Vector3(0f, 35f, 3.0f), 0.5f));
    }

    // --------------------------------------------------------- 11. The Saved Clutter Record and When Clutter May Be Planned

    private const string ClutterKey = "ProceduralRoads_Clutter";

    private static ClutterGroupPlan OneGroup(string id, Vector2s owner) => new(
        id, RoadClutterCatalog.BuiltInPackGuid, "vanilla.milepost_wood", ClutterCategory.Marker, ClutterSlotType.Roadside,
        ClutterPriority.Low, 1UL, owner, new Vector3(5f, 35f, 4.5f), 1f, 90f, 45f, 24f, "",
        new[] { new ClutterPiecePlan(id + ":post", "post", "wood_pole2", ClutterPieceRole.Prop, new Vector3(5f, 35.9f, 4.5f), 0f, 0f, 0f, 1f, 0f, "", 0.45f) });

    private static byte[] RecordHead(int format, int zones)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(0x31435250);
            w.Write(format);
            w.Write(zones);
            w.Write(0);
        }
        return ms.ToArray();
    }

    [Fact]
    public void AClutterRecordOfAnotherFormatIsRefused()
    {
        Assert.Throws<InvalidDataException>(() => RoadClutterState.Load(RecordHead(RoadClutterState.FormatVersion - 1, 0)));
        Assert.Throws<InvalidDataException>(() => RoadClutterState.Load(RecordHead(RoadClutterState.FormatVersion + 1, 0)));
        RoadClutterState.Load(RecordHead(RoadClutterState.FormatVersion, 0));
    }

    [Fact]
    public void AClutterRecordWhoseCountsItsBytesCannotHoldOrWhoseGroupsRepeatIsRefused()
    {
        Assert.Throws<InvalidDataException>(() => RoadClutterState.Load(RecordHead(RoadClutterState.FormatVersion, 400_000)));

        RoadClutterState.RecordZoneDecision(new Vector2s(0, 0), new[] { OneGroup("rc_a", new Vector2s(0, 0)), OneGroup("rc_b", new Vector2s(0, 0)) });
        byte[] bytes = RoadClutterState.Serialize();
        // Latin-1 keeps every byte: the second group's id (and its piece's key) renamed to the first's.
        var latin1 = System.Text.Encoding.GetEncoding("ISO-8859-1");
        byte[] repeated = latin1.GetBytes(latin1.GetString(bytes).Replace("rc_b", "rc_a"));
        Assert.Throws<InvalidDataException>(() => RoadClutterState.Load(repeated));
    }

    [Fact]
    public void AZoneDecidedEmptyHoldsNoGroupsAndAGroupIsTrackedUnderItsOwningZoneAsALoadTracksIt()
    {
        RoadClutterState.RecordZoneDecision(new Vector2s(3, -4), Array.Empty<ClutterGroupPlan>());
        Assert.False(RoadClutterState.HasAnyGroups);

        var owner = new Vector2s(0, 0);
        RoadClutterState.RecordZoneDecision(new Vector2s(1, 0), new[] { OneGroup("rc_a", owner) });
        Assert.Single(RoadClutterState.GetGroupsInZone(owner));
        Assert.Empty(RoadClutterState.GetGroupsInZone(new Vector2s(1, 0)));

        RoadClutterState.Load(RoadClutterState.Serialize());
        Assert.Single(RoadClutterState.GetGroupsInZone(owner));
        Assert.True(RoadClutterState.IsZoneDecided(new Vector2s(1, 0)));
        Assert.True(RoadClutterState.IsZoneDecided(new Vector2s(3, -4)));
    }

    /// <summary>A server world with one straight road, generated this session under <paramref name="rules"/>.</summary>
    private static ValheimWorldScope SavedClutterWorld(RoadRules rules)
    {
        var scope = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        RoadNetworkPersistence.Reset();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        RoadSpatialGrid.PlannedPath road = MakePlannedSegment(new Vector2(-120f, 0f), new Vector2(120f, 0f), height: 34f);
        RoadSpatialGrid.Commit(road);
        RoadSpatialGrid.RecordLaid(new[] { road }, "Clutter road", manual: false, committed: road.TotalLength);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadNetworkPersistence.NetworkGenerated(rules);
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        return scope;
    }

    private static void SaveWorld() =>
        RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());

    private static void ReloadWorld()
    {
        RoadClutterManager.Reset();
        RoadNetworkGenerator.Reset();
        RoadNetworkPersistence.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData(), RoadSpatialGrid.LastReadRefusal);
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    private static void ForgetWorld()
    {
        RoadNetworkGenerator.Reset();
        RoadNetworkPersistence.Reset();
        NetworkCutoff.Forget();
    }

    [Fact]
    public void AWorldSavesNoClutterRecordUntilItHasClutterAndThenSavesItsStateEmptiedOnesIncluded()
    {
        using var scope = SavedClutterWorld(RoadRules.Plain);
        try
        {
            SaveWorld();
            Assert.Null(RoadNetworkPersistence.SavedRecord(ClutterKey));

            var zone = new Vector2s(4, 4);
            RoadClutterState.RecordZoneDecision(zone, Array.Empty<ClutterGroupPlan>());
            SaveWorld();
            Assert.NotNull(RoadNetworkPersistence.SavedRecord(ClutterKey));

            // A network generated again forgets its clutter state: the save writes it emptied.
            RoadClutterManager.Reset();
            SaveWorld();
            RoadClutterState.Load(RoadNetworkPersistence.SavedRecord(ClutterKey));
            Assert.False(RoadClutterState.IsZoneDecided(zone));
        }
        finally
        {
            ForgetWorld();
        }
    }

    [Fact]
    public void NoClutterIsPlannedWhileTheSavedClutterRecordCannotBeRead()
    {
        var clutterOn = RoadRules.Plain with { Clutter = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich } };
        using var scope = SavedClutterWorld(clutterOn);
        try
        {
            SaveWorld();
            byte[] damaged = { 99, 1, 2, 3, 4, 5, 6 };
            RoadNetworkPersistence.SetSavedRecord(ClutterKey, damaged);
            ReloadWorld();
            Assert.Contains("road clutter", RoadNetworkPersistence.KeptRecords);
            Assert.True(RoadClutterManager.Ready);

            RoadClutterManager.ReserveForNewZone(new Vector2s(0, 0), RoadRules.OfNetwork);
            Assert.False(RoadClutterState.IsZoneDecided(new Vector2s(0, 0)));
            SaveWorld();
            Assert.Equal(damaged, RoadNetworkPersistence.SavedRecord(ClutterKey));
        }
        finally
        {
            ForgetWorld();
        }
    }

    [Fact]
    public void TheStagedQueueRecordNamesRoadClutterOnlyWhileItIsOn()
    {
        static StagedQueueRecord Run(RoadRules rules) =>
            new(1, rules, 0, new List<StagedQueueRecord.Waiting>(), new List<int>(), new List<Vector2s>());

        byte[] off = Run(RoadRules.Plain).Serialize();
        Assert.DoesNotContain(nameof(RoadRules.Clutter), System.Text.Encoding.UTF8.GetString(off));
        Assert.Equal(RoadClutterConfig.Default, StagedQueueRecord.Read(off)!.Rules.Clutter);

        var on = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich, DisabledIds = "vanilla.stone_cairn" };
        Assert.Equal(on, StagedQueueRecord.Read(Run(RoadRules.Plain with { Clutter = on }).Serialize())!.Rules.Clutter);
    }

    [Fact]
    public void MinShoulderWidthAndVineChanceChangePlannerOutput()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var road = StraightRoad(0, new Vector2(-80f, 0f), new Vector2(80f, 0f), height: 35f);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, buildForks: false);

        // Flat corridor (|z| <= 2.5 m) + 2.5 m flat shoulder (|z| <= 5.0 m), then steep cliff beyond 5.0 m.
        // Anchor is at |z| = 3.3 m so SampleCrossSlope (1.8..4.8 m) is 0 for both rules; ONLY MinShoulderWidth differentiates them.
        float NarrowShoulderGround(float x, float z)
        {
            float az = Mathf.Abs(z);
            return az <= 5.0f ? 35f : 35f - (az - 5.0f) * 3.0f;
        }

        ClutterRuleSpec MakeRule(string id, float minShoulder, float vineChance) => new()
        {
            Id = id,
            PackGuid = "test.contract",
            Category = ClutterCategory.Marker,
            Slots = new[] { ClutterSlotType.Roadside },
            Priority = ClutterPriority.Normal,
            Weight = 1f,
            Spacing = new ClutterSpacingSpec { Same = 30f, Category = 20f, Any = 10f },
            Placement = new ClutterPlacementSpec
            {
                Side = ClutterSideRule.Either,
                EdgeOffset = 0.8f,
                MaxGrade = 0.15f,
                MaxCrossSlope = 0.15f,
                MaxGroundStep = 0.50f,
                MinShoulderWidth = minShoulder,
            },
            RuinProfile = new ClutterRuinProfile { MinHealth = 0.5f, MaxHealth = 0.9f, VineChance = vineChance },
            Pieces = new[]
            {
                new ClutterPieceSpec { Id = "post", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Y = 0.9f },
            },
        };

        var cfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich };
        var narrowRule = MakeRule("narrow_ok", minShoulder: 1.5f, vineChance: 0f);
        var wideRule = MakeRule("wide_rejected", minShoulder: 3.5f, vineChance: 0f);

        var ctxNarrow = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 42, Config = cfg, Index = idx, ActiveRules = new[] { narrowRule },
            FinishedGroundAt = NarrowShoulderGround, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };
        var ctxWide = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 42, Config = cfg, Index = idx, ActiveRules = new[] { wideRule },
            FinishedGroundAt = NarrowShoulderGround, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };

        var narrowGroups = new List<ClutterGroupPlan>();
        var wideGroups = new List<ClutterGroupPlan>();
        for (int zx = -1; zx <= 1; zx++)
        {
            narrowGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), ctxNarrow));
            wideGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), ctxWide));
        }
        Assert.NotEmpty(narrowGroups);
        Assert.Empty(wideGroups);

        // VineChance = 0 vs VineChance = 1 deterministically omits vs adds decorative Vines piece.
        var noVineRule = MakeRule("no_vines", minShoulder: 1.0f, vineChance: 0f);
        var fullVineRule = MakeRule("always_vines", minShoulder: 1.0f, vineChance: 1f);

        var noVineGroups = new List<ClutterGroupPlan>();
        var fullVineGroups = new List<ClutterGroupPlan>();
        var noVineCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 42, Config = cfg, Index = idx, ActiveRules = new[] { noVineRule },
            FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };
        var fullVineCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 42, Config = cfg, Index = idx, ActiveRules = new[] { fullVineRule },
            FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };
        for (int zx = -1; zx <= 1; zx++)
        {
            noVineGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), noVineCtx));
            fullVineGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), fullVineCtx));
        }

        Assert.NotEmpty(noVineGroups);
        Assert.NotEmpty(fullVineGroups);
        Assert.All(noVineGroups, g => Assert.DoesNotContain(g.Pieces, p => p.Prefab == "vines"));
        Assert.All(fullVineGroups, g => Assert.Contains(g.Pieces, p => p.Prefab == "vines"));
    }

    [Fact]
    public void CrossWindowArchSpacingAndOpenRoadBudgetEnforcedAcrossDistantZones()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var cfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Normal, AllowArches = true };
        IReadOnlyList<ClutterRuleSpec> allRules = RoadClutterCatalog.ResolveForWorld(cfg);
        ClutterRuleSpec archRule = Assert.Single(allRules, r => r.Id == "vanilla.stone_gateway_arch");
        ClutterRuleSpec milepostRule = Assert.Single(allRules, r => r.Id == "vanilla.milepost_wood");

        // Long 1.9 km straight road spanning zones (-1, 0) through (29, 0), every zone along it planned.
        var road = StraightRoad(0, new Vector2(-64f, 0f), new Vector2(1900f, 0f), height: 35f);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, buildForks: false);

        List<ClutterGroupPlan> PlanAlong(ClutterRuleSpec rule)
        {
            var ctx = new RoadClutterPlanner.PlanContext
            {
                WorldSeed = 2026,
                Config = cfg,
                Index = idx,
                ActiveRules = new[] { rule },
                FinishedGroundAt = (_, _) => 35f,
                BiomeAt = (_, _) => Heightmap.Biome.BlackForest,
            };
            var placed = new List<ClutterGroupPlan>();
            for (int zx = -1; zx <= 29; zx++)
                placed.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), ctx));
            return placed;
        }

        void AssertApart(List<ClutterGroupPlan> placed, float spacing)
        {
            Assert.NotEmpty(placed);
            for (int i = 0; i < placed.Count; i++)
                for (int k = i + 1; k < placed.Count; k++)
                    Assert.True(Vector2.Distance(placed[i].Anchor2D, placed[k].Anchor2D) >= spacing - 0.1f,
                        $"{placed[i].RuleId} at {placed[i].Anchor} and {placed[k].Anchor} stand closer than {spacing} m");
        }

        // 1. Arches keep the arch spacing (550 m at Normal), across zones far past any neighbour's.
        AssertApart(PlanAlong(archRule), cfg.ArchSpacingMeters);

        // 2. Roadside cadence vignettes keep the open-road window across zones.
        AssertApart(PlanAlong(milepostRule), cfg.OpenRoadBudgetWindowMeters);
    }

    [Fact]
    public void CrossBorderPlayerPieceVetoesPendingClutter()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        ZNetScene.instance!.AddPrefab("wood_pole2");
        var zone00 = new Vector2s(0, 0);

        // Pending clutter piece near east edge of zone (0, 0) at x = 31.2 m (clear radius 0.5 + 1.5 = 2.0 m reaches x = 33.2 m in zone (1, 0)).
        var edgePiece = new ClutterPiecePlan("rc_edge:p", "p", "wood_pole2", ClutterPieceRole.Prop,
            new Vector3(31.2f, 35.9f, 0f), 0f, 0f, 0f, 0.8f, 0f, "", 0.5f);
        var edgeGroup = new ClutterGroupPlan(
            "rc_edge", "test.pack", "rule.edge", ClutterCategory.Marker, ClutterSlotType.Roadside,
            ClutterPriority.Low, 111UL, zone00, new Vector3(31.2f, 35f, 0f), 0.6f, 40f, 30f, 10f, "",
            new[] { edgePiece }, completed: false);
        RoadClutterState.RecordZoneDecision(zone00, new[] { edgeGroup });

        // Player builds just across the zone boundary in zone (1, 0) at x = 32.3 m (distance 1.1 m < 2.0 m).
        ZDO neighborPlayerBuild = ZDOMan.instance!.CreateNewZDO(new Vector3(32.3f, 35f, 0f), "wood_wall".GetStableHashCode());
        neighborPlayerBuild.Set(ZDOVars.s_creator, 55555L);
        Assert.Equal(new Vector2s(1, 0), neighborPlayerBuild.GetSector());

        Assert.Equal(0, RoadClutterPlacement.OnZoneSpawned(zone00, ZoneSystem.SpawnMode.Ghost, RoadRules.Default));
        Assert.Empty(RoadClutterState.GetGroupsInZone(zone00));
        Assert.True(RoadClutterState.Dirty);
    }

    // --------------------------------------------------------- 10. Valheim 1.0.32 Prefab Audit, P1 Security Guard, P2 Schema & Extracted Templates

    /// <summary>
    /// Verified Valheim 1.0.32 inert prefab names cross-checked against live ZNetScene vanilla_pieces.json (WearNTear pieces)
    /// and Jotunn's Valheim 1.0.32 prefab table (inert world/statue/flora prefabs). Exact case-sensitive names.
    /// </summary>
    private static readonly HashSet<string> VerifiedValheim1032InertPrefabs = new(StringComparer.Ordinal)
    {
        // Verified in Valheim 1.0.32 vanilla_pieces.json
        "wood_pole", "wood_pole2", "wood_beam", "wood_beam_1", "wood_beam_26", "wood_beam_45",
        "wood_wall_roof_top", "wood_wall_roof_top_45", "wood_wall_half", "woodwall", "wood_floor", "wood_fence", "stake_wall", "piece_sharpstakes",
        "woodiron_pole", "woodiron_beam", "wood_pole_log", "wood_pole_log_4", "wood_wall_log", "wood_wall_log_4x0.5",
        "wood_log_26", "wood_log_45", "wood_roof", "wood_roof_top", "wood_roof_45", "wood_roof_top_45", "iron_wall_1x1", "iron_floor_2x2", "sign",
        "darkwood_pole", "darkwood_pole4", "darkwood_beam", "darkwood_beam4x4", "darkwood_beam_26", "darkwood_beam_45",
        "darkwood_arch", "darkwood_roof", "darkwood_roof_45", "darkwood_roof_top_45",
        "piece_bench01", "piece_logbench01", "piece_blackmarble_bench", "piece_blackwood_bench01", "piece_table", "piece_chair02",
        "stone_pillar", "stone_wall_1x1", "stone_wall_2x1", "stone_wall_4x2", "stone_wall_1x1_ruin", "stone_wall_2x1_ruin", "stone_wall_ruin", "stone_wall_ruin_2", "stone_arch", "stone_floor", "stone_floor_2x2",
        "iron_wall_1x1_rusty",
        "blackmarble_column_1", "blackmarble_column_2", "blackmarble_column_3", "blackmarble_1x1", "blackmarble_2x1x1", "blackmarble_2x2x2",
        "blackmarble_arch", "blackmarble_base_1", "blackmarble_out_1", "blackmarble_floor", "blackmarble_floor_large", "blackmarble_slope_1x2",
        "blackmarble_head01", "blackmarble_head02", "blackmarble_head_big01", "blackmarble_head_big02", "blackmarble_tip", "dverger_demister_broken",
        "Piece_grausten_pillarbase_medium", "Piece_grausten_pillarbase_small", "Piece_grausten_pillarbeam_small",
        "Piece_grausten_floor_2x2", "Piece_grausten_wall_1x2", "Piece_grausten_wall_2x2", "Piece_grausten_wall_4x2", "piece_grausten_roof_45",
        "Piece_flametal_pillar", "Piece_flametal_beam",
        "stave_pole_4m", "stave_deco_wall_2x2", "stave_beam_2m", "piece_icecube", "Ice_ship_2",
        "dvergrprops_wood_pole", "dvergrprops_wood_beam", "dvergrprops_crate", "dvergrprops_banner", "dvergrprops_hooknchain",
        "wood_stack", "wood_core_stack", "stone_pile", "bone_stack", "skull_pile",
        "shipwreck_karve_dragonhead", "shipwreck_karve_sternpost",
        "placeable_bigrock_01", "placeable_bigrock_02",
        "piece_banner01", "piece_banner02", "piece_banner03", "piece_banner04", "piece_banner05", "piece_banner06",
        "piece_banner07", "piece_banner08", "piece_banner09", "piece_banner10", "piece_banner11",
        "wood_dragon1", "darkwood_raven", "ashland_pot1_red", "ashland_pot2_green", "ashland_pot3_red", "asksvin_carrion2", "goblin_banner",
        "goblin_pole", "goblin_pole_small", "goblin_fence", "goblin_woodwall_2m_ribs", "lox_ribs",
        "Ashlands_Pillar4", "Ashlands_Pillar4_tip", "Ashlands_Ruins_Wall_Broken3_4x6", "Ashlands_Ruins_Wall_Broken4_4x6", "CharredBanner1", "CharredBanner3", "Morkhalla_Banner1", "vines",
        "piece_groundtorch_wood", "piece_groundtorch", "piece_groundtorch_mist", "piece_groundtorch_blue", "piece_groundtorch_green",
        "CastleKit_groundtorch", "CastleKit_groundtorch_green", "CastleKit_groundtorch_blue",
        "piece_walltorch", "piece_hoodedlantern", "piece_brazierfloor01", "piece_brazierfloor02", "piece_brazierceiling01",
        "piece_dvergr_lantern_pole", "piece_dvergr_lantern", "dvergrprops_lantern",
        "dvergrprops_lantern_standing", "fire_pit", "fire_pit_iron", "bonfire", "piece_FairylightGarland",
        "piece_snowlantern", "piece_Lavalantern", "deepnorth_lantern_standing", "Morkhalla_coal_pile_memorial",
        // Verified in Valheim 1.0.32 ZNetScene (non-WearNTear world/statue/flora prefabs)
        "StatueDeer", "StatueEvil", "StatueFreya", "StatueThor", "StatueSeed", "StatueHare",
        "trader_wagon_destructable", "marker01", "marker02", "MemorialStone_Medium", "MemorialStone_Small", "FirTree_oldLog", "FireFlies",
        "Skull1", "Skull2", "Candle_resin_bogwitch",
        "MountainGraveStone01", "caverock_ice_stalagmite",
        "highstone", "goblin_strawpile",
        "blackmarble_post01", "blackmarble_altar_crystal", "dvergrtown_arch", "dvergrtown_wood_stake", "dvergrprops_barrel",
        "GraveStone_CharredFaderLocation", "FernAshlands",
        "Morkhalla_StatuePieceSword", "Morkhalla_giant_railing_torch", "FrozenSkeleton_Pose1", "FrozenGD",
        "shrub_2", "shrub_2_heath", "Bush01", "Rock_3", "Rock_4", "FirTree_small",
    };

    [Fact]
    public void EveryAllowlistAndBuiltInPrefabExistsInValheim1032AndFunctionalPrefabsStayBlocked()
    {
        // 1. Every prefab on s_vanillaAllowlist must exist in Valheim 1.0.32 (zero typos) and never collide with the blocklist.
        Assert.True(RoadClutterCatalog.VanillaAllowlistPrefabs.Count >= 90);
        foreach (string prefab in RoadClutterCatalog.VanillaAllowlistPrefabs)
        {
            Assert.Contains(prefab, VerifiedValheim1032InertPrefabs);
            Assert.False(RoadClutterCatalog.IsBlockedPrefab(prefab), $"Allowlist prefab '{prefab}' should not be blocked");
            Assert.True(RoadClutterCatalog.IsAllowedPrefab(prefab, out string err), err);
        }

        // 2. The 4 previously broken prefab names are permanently removed and their real Valheim 1.0.32 replacements exist.
        foreach (string broken in new[] { "wood_bench", "wood_log_bench", "wood_stake", "Vines" })
            Assert.False(RoadClutterCatalog.IsVanillaAllowedPrefab(broken), $"Broken prefab '{broken}' must not be on allowlist");
        foreach (string fixedName in new[] { "piece_bench01", "piece_logbench01", "piece_sharpstakes", "vines" })
            Assert.True(RoadClutterCatalog.IsVanillaAllowedPrefab(fixedName), $"Fixed prefab '{fixedName}' must be on allowlist");

        // 3. Every functional, lootable, or progression-breaking prefab stays strictly blocked (including Container piece_pot*, Extractor-dropping dvergrprops_crate_long, and oversized/ruin demisters!).
        string[] mustBlock =
        {
            "piece_chest", "piece_chest_wood", "piece_chest_barrel", "TreasureChest_meadows", "Cart",
            "piece_pot1", "piece_pot3_red", "piece_pot3_cracked",
            "piece_workbench", "forge", "blackforge", "piece_artisanstation", "piece_stonecutter", "piece_galdrtable",
            "portal_wood", "guard_stone", "bed", "piece_bed02",
            "Pickable_Thistle", "Pickable_Mushroom_yellow", "itemstand", "itemstandh",
            "dverger_demister_large", "dverger_demister_ruins", "dvergrprops_crate_long", "Spawner_DraugrPile", "GreydwarfNest",
        };
        foreach (string blocked in mustBlock)
        {
            Assert.True(RoadClutterCatalog.IsBlockedPrefab(blocked), $"Functional prefab '{blocked}' must be blocked");
            Assert.False(RoadClutterCatalog.IsAllowedPrefab(blocked, out _), $"Functional prefab '{blocked}' must not be allowed");
        }
        // Audited exact exemptions: ashland_pot3_red (no Container) and dverger_demister_broken (no Demister, zero drops).
        Assert.True(RoadClutterCatalog.IsAllowedPrefab("ashland_pot3_red", out _));
        // A working mistlight (Demister), a pickable bush and a door are functional: never clutter.
        foreach (string functional in new[] { "dverger_demister", "RaspberryBush", "wood_door" })
            Assert.False(RoadClutterCatalog.IsAllowedPrefab(functional, out _), $"Functional prefab '{functional}' must not be allowed");
        Assert.True(RoadClutterCatalog.IsAllowedPrefab("dverger_demister_broken", out _));
        Assert.False(RoadClutterCatalog.IsLightPrefab("dverger_demister_broken"));

        // 4. Every prefab referenced by every built-in rule exists in Valheim 1.0.32 and resolves with all 70 rules active.
        ClutterPackSpec builtIn = RoadClutterCatalog.BuildBuiltInVanillaPack();
        Assert.Equal(70, builtIn.Rules.Count);
        Assert.DoesNotContain(builtIn.Rules, r => r.Id == "vanilla.mossy_watch_wall_torch");
        Assert.DoesNotContain(builtIn.Rules, r => r.Id == "vanilla.swamp_crypt_gate_ruin");
        Assert.DoesNotContain(builtIn.Rules, r => r.Id == "vanilla.mountain_cultist_brazier_overlook");
        Assert.DoesNotContain(builtIn.Rules, r => r.Id == "vanilla.plains_darkwood_wolf_post");
        Assert.DoesNotContain(builtIn.Rules, r => r.Id == "vanilla.mistlands_jotun_remnant");
        Assert.DoesNotContain(builtIn.Rules, r => r.Id == "vanilla.rare_crystal_altar");
        Assert.DoesNotContain(builtIn.Rules, r => r.Id == "vanilla.abandoned_merchant_camp");
        Assert.False(RoadClutterCatalog.IsVanillaAllowedPrefab("blackmarble_altar_crystal"));
        Assert.False(RoadClutterCatalog.IsVanillaAllowedPrefab("trader_wagon_destructable"));

        ClutterRuleSpec roadpostDark = Assert.Single(builtIn.Rules, r => r.Id == "vanilla.mistlands_roadpost");
        Assert.Equal(ClutterCategory.Marker, roadpostDark.Category);
        Assert.Contains(roadpostDark.Pieces, p => p.Prefab == "dverger_demister_broken" && Mathf.Abs(p.Along) < 0.01f && Mathf.Abs(p.Across - 0.40f) < 0.01f && Mathf.Abs(p.Y - 3.40f) < 0.01f);
        Assert.DoesNotContain(roadpostDark.Pieces, p => p.Prefab == "blackmarble_1x1");


        ClutterRuleSpec statueGroup = Assert.Single(builtIn.Rules, r => r.Id == "vanilla.rare_mistlands_statue_group");
        Assert.Equal(ClutterRarity.Rare, statueGroup.Rarity);
        Assert.Equal(31, statueGroup.Pieces.Count);
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.mistlands_statue_1");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.mistlands_statue_2");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.memorial_stone_small");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.memorial_stone_pair");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.weathered_ruin_wall");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.waymarker_cairn");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.swamp_evil_statue");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.meadows_lean_to_camp");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.meadows_fenced_garden");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.meadows_wayside_shack");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.plains_fuling_fence");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.plains_standing_boulders");
        Assert.Single(builtIn.Rules, r => r.Id == "vanilla.wayside_campfire");

        ClutterRuleSpec hareShrine = Assert.Single(builtIn.Rules, r => r.Id == "vanilla.mistlands_hare_shrine");
        Assert.Equal(ClutterRarity.Rare, hareShrine.Rarity);
        Assert.Equal(2, hareShrine.MaxPerWorld);
        Assert.Contains(hareShrine.Pieces, p => p.Prefab == "StatueHare");
        Assert.DoesNotContain(hareShrine.Pieces, p => p.Prefab == "giant_arm");

        ClutterRuleSpec dvergrCheckpoint = Assert.Single(builtIn.Rules, r => r.Id == "vanilla.mistlands_dvergr_checkpoint");
        Assert.Contains(dvergrCheckpoint.Pieces, p => p.Prefab == "dvergrprops_barrel");
        Assert.DoesNotContain(dvergrCheckpoint.Pieces, p => p.Prefab == "dvergrprops_crate_long");

        foreach (ClutterRuleSpec rule in builtIn.Rules)
        {
            Assert.True(rule.Pieces.Count <= RoadClutterPlanner.MaxPiecesPerRule, $"Rule '{rule.Id}' exceeds MaxPiecesPerRule");
            foreach (ClutterPieceSpec piece in rule.Pieces)
            {
                Assert.Contains(piece.Prefab, VerifiedValheim1032InertPrefabs);
                Assert.True(RoadClutterCatalog.IsAllowedPrefab(piece.Prefab, out string allowErr), $"Rule '{rule.Id}' piece '{piece.Id}': {allowErr}");
            }
        }

        // Authentic Deep North snow lantern is on the light allowlist, used ONLY in Deep North (vanilla.deepnorth_cairn_lantern), and gated by AllowLights.
        Assert.True(RoadClutterCatalog.IsLightPrefab("piece_snowlantern"));
        ClutterRuleSpec dnCairn = Assert.Single(builtIn.Rules, r => r.Id == "vanilla.deepnorth_cairn_lantern");
        Assert.Contains(dnCairn.Pieces, p => p.Prefab == "piece_snowlantern");
        Assert.Equal(Heightmap.Biome.DeepNorth, dnCairn.Biomes);

        RoadClutterCatalog.PrefabExistsOverride = p => VerifiedValheim1032InertPrefabs.Contains(p);
        IReadOnlyList<ClutterRuleSpec> noLights = RoadClutterCatalog.ResolveForWorld(RoadClutterConfig.Default with
        {
            Enabled = true,
            AllowArches = true,
            AllowLights = false,
            AllowSigns = true,
        });
        Assert.Contains(noLights, r => r.Id == "vanilla.mistlands_roadpost");
        ClutterRuleSpec cairnNoLights = Assert.Single(noLights, r => r.Id == "vanilla.deepnorth_cairn_lantern");
        Assert.DoesNotContain(cairnNoLights.Pieces, p => p.Prefab == "piece_snowlantern");

        RoadClutterCatalog.ResetWorldResolution();
        IReadOnlyList<ClutterRuleSpec> resolved = RoadClutterCatalog.ResolveForWorld(RoadClutterConfig.Default with
        {
            Enabled = true,
            AllowArches = true,
            AllowLights = true,
            AllowSigns = true,
        });
        Assert.Equal(builtIn.Rules.Count, resolved.Count);
        ClutterRuleSpec cairnWithLights = Assert.Single(resolved, r => r.Id == "vanilla.deepnorth_cairn_lantern");
        Assert.Contains(cairnWithLights.Pieces, p => p.Prefab == "piece_snowlantern");
    }

    [Fact]
    public void AnchorYModeGroupAnchorPreventsVerticalShearOnSlopedShoulders()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;

        ClutterRuleSpec MakeRule(string id, ClutterAnchorYMode mode) => new()
        {
            Id = id,
            PackGuid = "test.anchory",
            Category = ClutterCategory.Marker,
            Slots = new[] { ClutterSlotType.Roadside },
            Spacing = new ClutterSpacingSpec { Same = 32f, Category = 16f, Any = 10f },
            Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.5f, MaxCrossSlope = 0.25f, MaxGroundStep = 1.0f, AnchorYMode = mode },
            RuinProfile = new ClutterRuinProfile { TiltJitterDegrees = 0f, VineChance = 0f },
            Pieces = new[]
            {
                new ClutterPieceSpec { Id = "base", Prefab = "stone_pillar", Along = 0f, Across = 0f, Y = 1.0f },
                new ClutterPieceSpec { Id = "arm", Prefab = "woodiron_pole", Along = 0f, Across = 1.5f, Y = 3.0f },
            },
        };

        ClutterRuleSpec terrainRule = MakeRule("lamp_terrain", ClutterAnchorYMode.Terrain);
        ClutterRuleSpec groupRule = MakeRule("lamp_group", ClutterAnchorYMode.GroupAnchor);

        // 15% cross-slope across Z so Across = +1.5 m changes terrain height by ~0.225 m!
        var road = StraightRoad(0, new Vector2(-80f, 0f), new Vector2(80f, 0f), height: 35f);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, buildForks: false);
        Func<float, float, float> slopedGround = (_, wz) => 35f + 0.15f * wz;

        var terrainCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 501, Config = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich },
            Index = idx, ActiveRules = new[] { terrainRule },
            FinishedGroundAt = slopedGround, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };
        var groupCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 501, Config = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich },
            Index = idx, ActiveRules = new[] { groupRule },
            FinishedGroundAt = slopedGround, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };

        var terrainGroups = new List<ClutterGroupPlan>();
        var groupGroups = new List<ClutterGroupPlan>();
        for (int zx = -1; zx <= 1; zx++)
        {
            terrainGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), terrainCtx));
            groupGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), groupCtx));
        }
        Assert.NotEmpty(terrainGroups);
        Assert.NotEmpty(groupGroups);

        // Terrain mode shears vertically by ~0.225 m across the 1.5 m cantilever.
        ClutterPiecePlan tBase = terrainGroups[0].Pieces.Single(p => p.PieceId == "base");
        ClutterPiecePlan tArm = terrainGroups[0].Pieces.Single(p => p.PieceId == "arm");
        Assert.True(Mathf.Abs((tArm.Position.y - tBase.Position.y) - 2.0f) > 0.15f,
            $"Expected vertical shear in Terrain mode, got dy={tArm.Position.y - tBase.Position.y:F3}");

        // GroupAnchor mode preserves exact rigid delta Y = 2.000 m with zero shear!
        ClutterPiecePlan gBase = groupGroups[0].Pieces.Single(p => p.PieceId == "base");
        ClutterPiecePlan gArm = groupGroups[0].Pieces.Single(p => p.PieceId == "arm");
        Assert.InRange(gArm.Position.y - gBase.Position.y, 1.999f, 2.001f);
    }

    [Fact]
    public void DoubleSidedSignArmEmitsBlankBackFaceAndWorksOnIntersectionBridgeAndBiomeBorder()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;

        var signRule = new ClutterRuleSpec
        {
            Id = "two_way_sign",
            PackGuid = "test.doublesign",
            Category = ClutterCategory.Sign,
            Slots = new[] { ClutterSlotType.Intersection, ClutterSlotType.BridgeEntry, ClutterSlotType.BiomeBorder },
            Priority = ClutterPriority.High,
            Spacing = new ClutterSpacingSpec { Same = 20f, Category = 20f, Any = 10f },
            Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.3f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
            RuinProfile = new ClutterRuinProfile { TiltJitterDegrees = 0f, VineChance = 0f },
            Pieces = new[]
            {
                new ClutterPieceSpec { Id = "post", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Y = 1.0f },
                new ClutterPieceSpec { Id = "arm1", Prefab = "sign", Role = ClutterPieceRole.SignArm, Y = 1.8f, DoubleSided = true },
            },
        };
        IReadOnlyList<ClutterRuleSpec> rules = new[] { signRule };

        // 1. Intersection fork: emits blank front arm + 180-deg blank back arm!
        var west = StraightRoad(0, new Vector2(-120f, 0f), new Vector2(0f, 0f), height: 35f);
        var east = StraightRoad(1, new Vector2(0f, 0f), new Vector2(180f, 0f), height: 35f);
        var north = StraightRoad(2, new Vector2(0f, 0f), new Vector2(0f, 160f), height: 35f);
        RoadClutterIndex forkIdx = RoadClutterIndex.Build(1, 0, new[] { west, east, north }, null, null, null, buildForks: true);

        ClutterGroupPlan? forkGroup = null;
        for (int seed = 1; seed <= 40 && forkGroup == null; seed++)
        {
            var ctx = new RoadClutterPlanner.PlanContext
            {
                WorldSeed = seed, Config = RoadClutterConfig.Default with { Enabled = true, AllowSigns = true, Density = ClutterDensity.Rich },
                Index = forkIdx, ActiveRules = rules,
                FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
            };
            forkGroup = RoadClutterPlanner.PlanZone(new Vector2s(0, 0), ctx).FirstOrDefault(g => g.SlotType == ClutterSlotType.Intersection);
        }
        Assert.NotNull(forkGroup);
        ClutterPiecePlan front = Assert.Single(forkGroup!.Pieces, p => p.PieceId == "arm1");
        ClutterPiecePlan back = Assert.Single(forkGroup.Pieces, p => p.PieceId == "arm1_back");
        float yawDelta = Mathf.Abs(Mathf.DeltaAngle(front.YawDegrees, back.YawDegrees));
        Assert.InRange(yawDelta, 179.9f, 180.1f);
        // Front and back planks are offset +/-0.22 m along their +Z outward text normal so their outer text faces sit cleanly proud of the 0.20 m half-width post!
        Assert.InRange(Vector3.Distance(front.Position, back.Position), 0.42f, 0.46f);
        float frontYawRad = front.YawDegrees * Mathf.Deg2Rad;
        Vector3 expectedOutward = new(Mathf.Sin(frontYawRad), 0f, Mathf.Cos(frontYawRad));
        Vector3 frontMinusBack = front.Position - back.Position;
        float outwardProj = frontMinusBack.x * expectedOutward.x + frontMinusBack.z * expectedOutward.z;
        Assert.InRange(outwardProj, 0.42f, 0.46f);
        Assert.Equal("", front.SignText);
        Assert.Equal("", back.SignText);

        // 2. BiomeBorder & BridgeEntry waymarkers also emit blank front + back SignArm pairs!
        var westBank = StraightRoad(0, new Vector2(-80f, 0f), new Vector2(40f, 0f), height: 35f);
        var eastBank = StraightRoad(1, new Vector2(60f, 0f), new Vector2(140f, 0f), height: 35f);
        var bridge = RoadCrossing.Between(new Vector2(40f, 0f), new Vector2(60f, 0f), 30f, new Vector2(50f, 0f), 20f, CrossingKind.Bridge, FordStyle.None);
        RoadClutterIndex borderIdx = RoadClutterIndex.Build(2, 0, new[] { westBank, eastBank }, new[] { bridge }, null, null, buildForks: false);

        var borderCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 77, Config = RoadClutterConfig.Default with { Enabled = true, AllowSigns = true, Density = ClutterDensity.Rich },
            Index = borderIdx, ActiveRules = rules,
            Crossings = new[] { bridge },
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (wx, _) => wx < -8f ? Heightmap.Biome.Meadows : Heightmap.Biome.BlackForest,
        };
        List<ClutterGroupPlan> borderGroups = new();
        for (int zx = -1; zx <= 2; zx++)
            borderGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), borderCtx));

        Assert.Contains(borderGroups, g => g.SlotType == ClutterSlotType.BiomeBorder && g.Pieces.Count == 3);
        Assert.Contains(borderGroups, g => g.SlotType == ClutterSlotType.BridgeEntry && g.Pieces.Count == 3);
        Assert.All(borderGroups.SelectMany(g => g.Pieces), p => Assert.Equal("", p.SignText));
    }

    [Fact]
    public void GroupTiltDegreesTiltsClusterRigidlyAroundAnchorAndClampsOutOfRangeValues()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;

        ClutterRuleSpec MakeTiltRule(string id, float tiltDegrees) => new()
        {
            Id = id,
            PackGuid = "test.tilt",
            Category = ClutterCategory.Marker,
            Slots = new[] { ClutterSlotType.Roadside },
            Spacing = new ClutterSpacingSpec { Same = 40f, Category = 20f, Any = 10f },
            Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.5f, AnchorYMode = ClutterAnchorYMode.GroupAnchor, GroupTiltDegrees = tiltDegrees },
            RuinProfile = new ClutterRuinProfile { TiltJitterDegrees = 0f, VineChance = 0f },
            Pieces = new[]
            {
                new ClutterPieceSpec { Id = "low", Prefab = "stone_pillar", Along = 0f, Across = 0f, Y = 1.0f },
                new ClutterPieceSpec { Id = "high", Prefab = "woodiron_pole", Along = 0f, Across = 0f, Y = 3.0f },
            },
        };

        var road = StraightRoad(0, new Vector2(-80f, 0f), new Vector2(80f, 0f), height: 35f);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, buildForks: false);

        var ctx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 314, Config = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich },
            Index = idx, ActiveRules = new[] { MakeTiltRule("tilted_post", 15f) },
            FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Mountain,
        };
        var groups = new List<ClutterGroupPlan>();
        for (int zx = -1; zx <= 1; zx++)
            groups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), ctx));
        Assert.NotEmpty(groups);

        ClutterGroupPlan g = groups[0];
        ClutterPiecePlan low = g.Pieces.Single(p => p.PieceId == "low");
        ClutterPiecePlan high = g.Pieces.Single(p => p.PieceId == "high");

        // Inter-piece 3D distance remains rigidly preserved at exactly 2.0 m!
        Assert.InRange(Vector3.Distance(low.Position, high.Position), 1.999f, 2.001f);

        // Vector from anchor pivot to high piece is tilted 15 degrees from vertical (dy = 3 * cos(15), dx = 3 * sin(15)).
        Vector3 offsetHigh = high.Position - g.Anchor;
        float expectedDy = 3.0f * Mathf.Cos(15f * Mathf.Deg2Rad);
        float expectedHoriz = 3.0f * Mathf.Sin(15f * Mathf.Deg2Rad);
        float actualHoriz = Mathf.Sqrt(offsetHigh.x * offsetHigh.x + offsetHigh.z * offsetHigh.z);
        Assert.InRange(offsetHigh.y, expectedDy - 0.01f, expectedDy + 0.01f);
        Assert.InRange(actualHoriz, expectedHoriz - 0.01f, expectedHoriz + 0.01f);

        // Collinearity: low and high share the exact same tilted ray direction from the anchor pivot!
        Vector3 dirLow = Vector3.Normalize(low.Position - g.Anchor);
        Vector3 dirHigh = Vector3.Normalize(high.Position - g.Anchor);
        float rayDot = dirLow.x * dirHigh.x + dirLow.y * dirHigh.y + dirLow.z * dirHigh.z;
        Assert.True(rayDot > 0.9999f);

        // Out-of-range tilt (45 deg) is clamped to MaxGroupTiltDegrees (20 deg).
        var clampedCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 314, Config = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich },
            Index = idx, ActiveRules = new[] { MakeTiltRule("over_tilted", 45f) },
            FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Mountain,
        };
        ClutterGroupPlan clampedGroup = RoadClutterPlanner.PlanZone(g.OwnerZone, clampedCtx).First();
        ClutterPiecePlan clampedHigh = clampedGroup.Pieces.Single(p => p.PieceId == "high");
        float clampedDy = (clampedHigh.Position - clampedGroup.Anchor).y;
        Assert.InRange(clampedDy, 3.0f * Mathf.Cos(RoadClutterPlanner.MaxGroupTiltDegrees * Mathf.Deg2Rad) - 0.01f,
            3.0f * Mathf.Cos(RoadClutterPlanner.MaxGroupTiltDegrees * Mathf.Deg2Rad) + 0.01f);
    }

    [Fact]
    public void RareSetPieceMaxPerWorldAndCadenceSeparationAreDeterministicAcrossReloads()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;

        IReadOnlyList<ClutterRuleSpec> rules = new[]
        {
            new ClutterRuleSpec
            {
                Id = "cadence_post",
                PackGuid = "test.rare",
                Category = ClutterCategory.Marker,
                Rarity = ClutterRarity.Cadence,
                Slots = new[] { ClutterSlotType.Roadside },
                Priority = ClutterPriority.Normal,
                Weight = 20.0f,
                Spacing = new ClutterSpacingSpec { Same = 32f, Category = 24f, Any = 12f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.2f },
                Pieces = new[] { new ClutterPieceSpec { Id = "p", Prefab = "wood_pole2", Y = 0.9f } },
            },
            new ClutterRuleSpec
            {
                Id = "rare_shrine",
                PackGuid = "test.rare",
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.Roadside },
                Priority = ClutterPriority.High,
                Weight = 0.5f,
                Spacing = new ClutterSpacingSpec { Same = 120f, Category = 120f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                Pieces = new[] { new ClutterPieceSpec { Id = "s", Prefab = "StatueDeer", Y = 0.4f } },
            },
        };

        RoadClutterConfig cfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich };

        var longRoad = StraightRoad(0, new Vector2(-450f, 0f), new Vector2(450f, 0f), height: 35f);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { longRoad }, null, null, null, buildForks: false);

        List<ClutterGroupPlan> RunSequential(bool midReload)
        {
            RoadClutterState.Reset();
            var allPlanned = new List<ClutterGroupPlan>();
            for (int zx = -6; zx <= 6; zx++)
            {
                if (midReload && zx == 1)
                {
                    // Simulate save + server restart mid-world!
                    byte[] saved = RoadClutterState.Serialize();
                    RoadClutterState.Reset();
                    RoadClutterState.Load(saved);
                }
                var zone = new Vector2s(zx, 0);

                var ctx = new RoadClutterPlanner.PlanContext
                {
                    WorldSeed = 2026, Config = cfg, Index = idx, ActiveRules = rules,
                    WorldRuleCounts = RoadClutterState.CountActiveGroupsByRule(),
                    FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
                };
                List<ClutterGroupPlan> zoneGroups = RoadClutterPlanner.PlanZone(zone, ctx);
                RoadClutterState.RecordZoneDecision(zone, zoneGroups);
                allPlanned.AddRange(zoneGroups);
            }
            return allPlanned;
        }

        List<ClutterGroupPlan> runNoReload = RunSequential(midReload: false);
        List<ClutterGroupPlan> runWithReload = RunSequential(midReload: true);

        int rareCountA = runNoReload.Count(g => g.RuleId == "rare_shrine");
        int cadenceCountA = runNoReload.Count(g => g.RuleId == "cadence_post");
        Assert.Equal(2, rareCountA); // Rare tier never starved behind weight-20 cadence posts AND capped strictly at MaxPerWorld=2!
        Assert.True(cadenceCountA >= 2, $"Expected cadence posts alongside rare shrines, got {cadenceCountA}");

        // Determinism: continuous run and mid-world PRC1 save/reload produce identical groups and preserve Rarity/MaxPerWorld!
        Assert.Equal(runNoReload.Count, runWithReload.Count);
        for (int i = 0; i < runNoReload.Count; i++)
        {
            Assert.Equal(runNoReload[i].GroupId, runWithReload[i].GroupId);
            Assert.Equal(runNoReload[i].Anchor, runWithReload[i].Anchor);
            Assert.Equal(runNoReload[i].Rarity, runWithReload[i].Rarity);
            Assert.Equal(runNoReload[i].MaxPerWorld, runWithReload[i].MaxPerWorld);
        }
    }

    [Fact]
    public void BuiltInExtractedTemplatesCoverAllSideRulesAndPassHardExclusions()
    {
        RoadClutterCatalog.PrefabExistsOverride = p => VerifiedValheim1032InertPrefabs.Contains(p);
        RoadClutterConfig fullCfg = RoadClutterConfig.Default with
        {
            Enabled = true, Density = ClutterDensity.Rich, AllowArches = true, AllowLights = true, AllowSigns = true,
        };
        IReadOnlyList<ClutterRuleSpec> rules = RoadClutterCatalog.ResolveForWorld(fullCfg);

        // 1. All 5 ClutterSideRule modes, AnchorYMode.GroupAnchor, DoubleSided, GroupTiltDegrees, and Rare MaxPerWorld are exercised in built-in rules!
        Assert.Contains(rules, r => r.Placement.Side == ClutterSideRule.Either);
        Assert.Contains(rules, r => r.Placement.Side == ClutterSideRule.DownhillOnly);
        Assert.Contains(rules, r => r.Placement.Side == ClutterSideRule.UphillOnly);
        Assert.Contains(rules, r => r.Placement.Side == ClutterSideRule.PairedBothSides);
        Assert.Contains(rules, r => r.Placement.Side == ClutterSideRule.SpanRoad);
        Assert.Contains(rules, r => r.Placement.AnchorYMode == ClutterAnchorYMode.GroupAnchor);
        Assert.Contains(rules, r => r.Placement.GroupTiltDegrees > 0f);
        Assert.Contains(rules, r => r.Pieces.Any(p => p.DoubleSided));
        Assert.Contains(rules, r => r.Rarity == ClutterRarity.Rare && r.MaxPerWorld > 0);

        // 2. DownhillOnly curb places ONLY on downhill side (z < 0); UphillOnly bivouac places ONLY on uphill side (z > 0).
        ClutterRuleSpec downhillCurb = Assert.Single(rules, r => r.Id == "vanilla.embankment_retaining_curb");
        ClutterRuleSpec uphillBivouac = Assert.Single(rules, r => r.Id == "vanilla.uphill_wayside_bivouac");
        var slopedRoad = StraightRoad(0, new Vector2(-100f, 0f), new Vector2(100f, 0f), height: 35f);
        RoadClutterIndex slopedIdx = RoadClutterIndex.Build(1, 0, new[] { slopedRoad }, null, null, null, buildForks: false);
        Func<float, float, float> northUphill = (_, wz) => 35f + 0.10f * wz;

        var downhillPlaced = new List<ClutterGroupPlan>();
        var downhillCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 99, Config = fullCfg, Index = slopedIdx, ActiveRules = new[] { downhillCurb },
            FinishedGroundAt = northUphill, BiomeAt = (_, _) => Heightmap.Biome.BlackForest,
        };
        for (int zx = -1; zx <= 1; zx++)
            downhillPlaced.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), downhillCtx));
        Assert.NotEmpty(downhillPlaced);
        Assert.All(downhillPlaced, g => Assert.True(g.Anchor.z < 0f, $"DownhillOnly placed uphill at z={g.Anchor.z}"));

        var uphillPlaced = new List<ClutterGroupPlan>();
        var uphillCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 99, Config = fullCfg, Index = slopedIdx, ActiveRules = new[] { uphillBivouac },
            FinishedGroundAt = northUphill, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };
        for (int zx = -1; zx <= 1; zx++)
            uphillPlaced.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), uphillCtx));
        Assert.NotEmpty(uphillPlaced);
        Assert.All(uphillPlaced, g => Assert.True(g.Anchor.z > 0f, $"UphillOnly placed downhill at z={g.Anchor.z}"));

        // 3. Every built-in Roadside/RestLanding/OverRoadArch rule passes hard exclusions cleanly when evaluated solo in a matching biome.
        var flatRoad = StraightRoad(0, new Vector2(-120f, 0f), new Vector2(120f, 0f), height: 35f);
        RoadClutterIndex flatIdx = RoadClutterIndex.Build(2, 0, new[] { flatRoad }, null, null, null, buildForks: false);
        foreach (ClutterRuleSpec rule in rules)
        {
            if (!rule.SupportsSlot(ClutterSlotType.Roadside)
                && !rule.SupportsSlot(ClutterSlotType.RestLanding)
                && !rule.SupportsSlot(ClutterSlotType.OverRoadArch))
                continue;

            Heightmap.Biome matchingBiome = PickFirstBiome(rule.Biomes);
            var ctx = new RoadClutterPlanner.PlanContext
            {
                WorldSeed = 1234, Config = fullCfg, Index = flatIdx, ActiveRules = new[] { rule },
                FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => matchingBiome,
            };
            var placed = new List<ClutterGroupPlan>();
            for (int zx = -1; zx <= 1; zx++)
                placed.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), ctx));
            Assert.True(placed.Count > 0, $"Built-in rule '{rule.Id}' failed to place on a flat {matchingBiome} road!");
        }
    }

    [Fact]
    public void ShouldStripClutterMobAggroMatchesOnlyNonPlayerClutterPieces()
    {
        Assert.False(RoadClutterPlacement.ShouldStripClutterMobAggro(null, isPlacedByPlayer: false));

        var unmarked = new ZDO(Vector3.zero, 0);
        Assert.False(RoadClutterPlacement.ShouldStripClutterMobAggro(unmarked, isPlacedByPlayer: false));

        // Bridge/stair structure pieces are intentionally out of scope for the clutter guard.
        var structureZdo = new ZDO(Vector3.zero, 0);
        structureZdo.Set(StructurePlans.MarkerHash, 1);
        Assert.False(RoadClutterPlacement.ShouldStripClutterMobAggro(structureZdo, isPlacedByPlayer: false));

        // Procedural clutter pieces with no player creator are guarded.
        var clutterZdo = new ZDO(Vector3.zero, 0);
        clutterZdo.Set(RoadClutterState.ClutterMarkerHash, 1);
        Assert.True(RoadClutterPlacement.ShouldStripClutterMobAggro(clutterZdo, isPlacedByPlayer: false));

        // Player-built pieces are never stripped, even if a marker were somehow present.
        Assert.False(RoadClutterPlacement.ShouldStripClutterMobAggro(clutterZdo, isPlacedByPlayer: true));
    }

    [Fact]
    public void FollowRoadCurveKeepsLinearRulesHuggingCurvedRoad()
    {
        // Build a 90-degree gentle arc of radius 45 m centered at (0, 0).
        RoadSpatialGrid.LaidRoadRead curvedRoad = CurvedRoad(1, new Vector2(0f, 0f), radius: 45f, startDeg: 0f, endDeg: 90f, height: 35f);
        RoadClutterIndex curvedIdx = RoadClutterIndex.Build(3, 0, new[] { curvedRoad }, null, null, null, buildForks: false);

        RoadClutterConfig fullCfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich };
        IReadOnlyList<ClutterRuleSpec> rules = RoadClutterCatalog.ResolveForWorld(fullCfg);
        ClutterRuleSpec boulders = rules.Single(r => r.Id == "vanilla.plains_standing_boulders");
        ClutterRuleSpec statues = rules.Single(r => r.Id == "vanilla.rare_mistlands_statue_group");
        Assert.True(boulders.Placement.FollowRoadCurve);
        Assert.True(statues.Placement.FollowRoadCurve);

        // 1. Boulders follow the arc: every rock stays at ~constant radial distance from the arc centerline.
        var boulderGroups = new List<ClutterGroupPlan>();
        var boulderCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 777, Config = fullCfg, Index = curvedIdx, ActiveRules = new[] { boulders },
            FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Plains,
        };
        for (int zx = 0; zx <= 1; zx++)
            for (int zz = 0; zz <= 1; zz++)
                boulderGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, zz), boulderCtx));

        Assert.NotEmpty(boulderGroups);
        ClutterGroupPlan bg = boulderGroups[0];
        List<ClutterPiecePlan> rocks = bg.Pieces.Where(p => p.Prefab == "Rock_3").ToList();
        Assert.True(rocks.Count >= 3);
        float minRadial = rocks.Min(p => new Vector2(p.Position.x, p.Position.z).magnitude);
        float maxRadial = rocks.Max(p => new Vector2(p.Position.x, p.Position.z).magnitude);
        // Across ~8 m along a 45 m radius arc, a straight tangent line drifts >0.6 m radially; curved placement keeps rocks within 0.35 m of target shoulder band.
        Assert.True(maxRadial - minRadial <= 0.40f, $"Curved boulder row drifted radially: min={minRadial:F2}, max={maxRadial:F2}");

        // 2. Mistlands 5-pillar statue group follows the arc while keeping each pillar's head aligned with its own column.
        var statueGroups = new List<ClutterGroupPlan>();
        var statueCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 777, Config = fullCfg, Index = curvedIdx, ActiveRules = new[] { statues },
            FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Mistlands,
        };
        for (int zx = 0; zx <= 1; zx++)
            for (int zz = 0; zz <= 1; zz++)
                statueGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, zz), statueCtx));

        Assert.NotEmpty(statueGroups);
        ClutterGroupPlan sg = statueGroups[0];
        List<ClutterPiecePlan> cols = sg.Pieces.Where(p => p.Prefab == "blackmarble_column_3").ToList();
        Assert.Equal(5, cols.Count);
        float colMinR = cols.Min(p => new Vector2(p.Position.x, p.Position.z).magnitude);
        float colMaxR = cols.Max(p => new Vector2(p.Position.x, p.Position.z).magnitude);
        // Across an 18 m chord on R=45 m, straight tangent placement drifts ~0.90 m radially; curved placement stays within 0.15 m!
        Assert.True(colMaxR - colMinR <= 0.15f, $"Curved statue colonnade drifted radially: min={colMinR:F2}, max={colMaxR:F2}");
        // Outer pillars must have noticeably different yaw along the 90 deg arc (~22 deg across 18 m).
        float yawSpread = Mathf.Abs(Mathf.DeltaAngle(cols[0].YawDegrees, cols[cols.Count - 1].YawDegrees));
        Assert.True(yawSpread >= 15f, $"Expected curved colonnade pillars to rotate along arc, got delta={yawSpread:F1} deg");
    }

    [Fact]
    public void ColdCampfires_NonSignIntersections_FlushVines()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;

        // 1. The clutter settings in the network's record: SaveRulesTests.TheClutterSettingsAreSavedOnlyWhileClutterIsOn.

        // 2. Cold burnt-out fire_pit scenes (vanilla.wayside_campfire) stay active when AllowLights = false,
        //    and every planned piece spawns with 0 fuel (burnt-out / abandoned).
        RoadClutterConfig noLightsCfg = RoadClutterConfig.Default with { Enabled = true, AllowLights = false, AllowSigns = false };
        IReadOnlyList<ClutterRuleSpec> noLightsRules = RoadClutterCatalog.ResolveForWorld(noLightsCfg);
        Assert.Contains(noLightsRules, r => r.Id == "vanilla.wayside_campfire");
        Assert.DoesNotContain(noLightsRules, r => r.Category == ClutterCategory.Light);

        // 3. With AllowSigns = false, non-Sign intersection markers (cairns / Mistlands roadposts) still place at forks!
        var branchA = StraightRoad(1, new Vector2(-40f, 0f), new Vector2(0f, 0f), height: 35f);
        var branchB = StraightRoad(2, new Vector2(0f, 0f), new Vector2(40f, 0f), height: 35f);
        var branchC = StraightRoad(3, new Vector2(0f, 0f), new Vector2(0f, 40f), height: 35f);
        RoadClutterIndex forkIdx = RoadClutterIndex.Build(4, 0, new[] { branchA, branchB, branchC }, null, null, null, buildForks: true);
        ClutterRuleSpec cairnRule = Assert.Single(noLightsRules, r => r.Id == "vanilla.waymarker_cairn");
        ClutterRuleSpec forkOnlyCairn = new()
        {
            Id = cairnRule.Id, PackGuid = cairnRule.PackGuid, Category = cairnRule.Category,
            Slots = new[] { ClutterSlotType.Intersection },
            Biomes = cairnRule.Biomes, Priority = cairnRule.Priority, Weight = cairnRule.Weight,
            Spacing = cairnRule.Spacing, Placement = cairnRule.Placement, RuinProfile = cairnRule.RuinProfile,
            Pieces = cairnRule.Pieces,
        };
        var forkCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 55, Config = noLightsCfg, Index = forkIdx, ActiveRules = new[] { forkOnlyCairn },
            FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };
        List<ClutterGroupPlan> forkGroups = RoadClutterPlanner.PlanZone(new Vector2s(0, 0), forkCtx);
        Assert.Contains(forkGroups, g => g.SlotType == ClutterSlotType.Intersection && g.RuleId == "vanilla.waymarker_cairn");

        // 4. All fueled light/fire pieces spawn with InitialFuel == 0f (burnt-out), and auto-vines hang flush with Roll == Vines.Hanging.
        RoadClutterConfig allOnCfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich, AllowLights = true, AllowArches = true, AllowSigns = true };
        IReadOnlyList<ClutterRuleSpec> allOnRules = RoadClutterCatalog.ResolveForWorld(allOnCfg);
        var flatRoad = StraightRoad(10, new Vector2(-120f, 0f), new Vector2(120f, 0f), height: 35f);
        RoadClutterIndex flatIdx = RoadClutterIndex.Build(5, 0, new[] { flatRoad }, null, null, null, buildForks: false);
        ClutterRuleSpec wallRule = Assert.Single(allOnRules, r => r.Id == "vanilla.ruined_wall_stub");
        var wallCtx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 123, Config = allOnCfg, Index = flatIdx,
            ActiveRules = new[] { new ClutterRuleSpec
            {
                Id = wallRule.Id, PackGuid = wallRule.PackGuid, Category = wallRule.Category, Slots = wallRule.Slots,
                Biomes = wallRule.Biomes, Priority = wallRule.Priority, Weight = wallRule.Weight,
                Spacing = wallRule.Spacing, Placement = wallRule.Placement, Pieces = wallRule.Pieces,
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.5f, MaxHealth = 0.8f, TiltJitterDegrees = 0f, VineChance = 1f },
            } },
            FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.BlackForest,
        };
        var wallGroups = new List<ClutterGroupPlan>();
        for (int zx = -1; zx <= 1; zx++)
            wallGroups.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), wallCtx));
        Assert.NotEmpty(wallGroups);
        foreach (ClutterGroupPlan g in wallGroups)
        {
            Assert.All(g.Pieces, p => Assert.Equal(0f, p.InitialFuel));
            ClutterPiecePlan vine = Assert.Single(g.Pieces, p => Vines.Is(p.Prefab));
            Assert.Equal(Vines.Hanging, vine.RollDegrees);
            // Road runs along +X (yaw = 90); wall runs along +X so its road-facing normal is +-Z -> vine yaw must be 0 or 180 (flat against wall, never 90/270 edge-on!).
            float normYaw = ((vine.YawDegrees % 180f) + 180f) % 180f;
            Assert.True(normYaw < 10f || normYaw > 170f, $"Auto-vine yaw {vine.YawDegrees:F1} deg is not flush with road-parallel wall!");
        }
    }

    private static Heightmap.Biome PickFirstBiome(Heightmap.Biome mask)
    {
        if (mask == Heightmap.Biome.None) return Heightmap.Biome.Meadows;
        Heightmap.Biome[] candidates =
        {
            Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp,
            Heightmap.Biome.Mountain, Heightmap.Biome.Plains, Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth,
        };
        foreach (Heightmap.Biome b in candidates)
            if ((mask & b) != 0) return b;
        return Heightmap.Biome.Meadows;
    }

    // --------------------------------------------------------- 11. Planner border band, reconcile scope, one spawn path

    [Fact]
    public void ANeighboursCandidateBesideTheBorderCompetesInTheZonesPlan()
    {
        // One rule whose spacing lets a single group stand on a short road across the border of zones (0, 0) and (1, 0):
        // each zone planned alone weighs every candidate, its neighbour's beside the border included, so one group wins.
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var cfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich, AllowArches = false, AllowLights = false };
        ClutterRuleSpec milepost = Assert.Single(RoadClutterCatalog.ResolveForWorld(cfg), r => r.Id == "vanilla.milepost_wood");
        var loneRule = new ClutterRuleSpec
        {
            Id = milepost.Id, PackGuid = milepost.PackGuid, Category = milepost.Category, Slots = milepost.Slots,
            Biomes = milepost.Biomes, Priority = milepost.Priority, Weight = milepost.Weight, Rarity = milepost.Rarity,
            Spacing = new ClutterSpacingSpec { Same = 200f, Category = 200f, Any = 200f },
            Placement = milepost.Placement, Pieces = milepost.Pieces, RuinProfile = milepost.RuinProfile,
        };
        var road = StraightRoad(0, new Vector2(10f, 5f), new Vector2(60f, 5f), height: 35f);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, buildForks: false);

        var overplaced = new List<int>();
        int placedSeeds = 0;
        for (int seed = 1; seed <= 64; seed++)
        {
            var ctx = new RoadClutterPlanner.PlanContext
            {
                WorldSeed = seed,
                Config = cfg,
                Index = idx,
                ActiveRules = new[] { loneRule },
                FinishedGroundAt = (_, _) => 35f,
                BiomeAt = (_, _) => Heightmap.Biome.Meadows,
            };
            int placed = RoadClutterPlanner.PlanZone(new Vector2s(0, 0), ctx).Count + RoadClutterPlanner.PlanZone(new Vector2s(1, 0), ctx).Count;
            if (placed > 1) overplaced.Add(seed);
            if (placed > 0) placedSeeds++;
        }
        Assert.True(placedSeeds > 0);
        Assert.Empty(overplaced);
    }

    [Fact]
    public void EveryExplorationOrderGivesEveryZoneTheSameClutter()
    {
        // A long road with a fork-free run of zones, the built-in pack at each density: the zones planned west to east and
        // east to west give the same groups, over several world seeds. Rules capped per world are left out (their cap is
        // counted as zones are decided).
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var road = StraightRoad(0, new Vector2(-700f, 6f), new Vector2(700f, 6f), height: 35f);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, buildForks: false);
        var zones = new List<Vector2s>();
        for (int zx = -11; zx <= 11; zx++) zones.Add(new Vector2s(zx, 0));

        List<string> PlanInOrder(IEnumerable<Vector2s> order, int seed, RoadClutterConfig cfg, IReadOnlyList<ClutterRuleSpec> rules)
        {
            RoadClutterState.Reset();
            var placed = new List<string>();
            foreach (Vector2s zone in order)
            {
                List<ClutterGroupPlan> planned = RoadClutterPlanner.PlanZone(zone, PlanOrderCtx(zone, seed, cfg, rules, idx));
                RoadClutterState.RecordZoneDecision(zone, planned);
                foreach (ClutterGroupPlan g in planned) placed.Add($"{g.GroupId}@{g.Anchor.x:F2},{g.Anchor.z:F2}");
            }
            placed.Sort(StringComparer.Ordinal);
            return placed;
        }

        var differing = new List<string>();
        int groups = 0;
        foreach (ClutterDensity density in new[] { ClutterDensity.Sparse, ClutterDensity.Normal, ClutterDensity.Rich })
        {
            RoadClutterCatalog.ResetWorldResolution();
            var cfg = RoadClutterConfig.Default with { Enabled = true, Density = density, AllowArches = true, AllowLights = true };
            List<ClutterRuleSpec> rules = RoadClutterCatalog.ResolveForWorld(cfg).Where(r => r.MaxPerWorld == 0).ToList();
            for (int seed = 1; seed <= 6; seed++)
            {
                List<string> westEast = PlanInOrder(zones, seed, cfg, rules);
                List<string> eastWest = PlanInOrder(Enumerable.Reverse(zones), seed, cfg, rules);
                groups += westEast.Count;
                if (!westEast.SequenceEqual(eastWest)) differing.Add($"{density} seed {seed}: {westEast.Count} vs {eastWest.Count}");
            }
        }
        Assert.True(groups > 0);
        Assert.Empty(differing);
    }

    private static RoadClutterPlanner.PlanContext PlanOrderCtx(Vector2s zone, int seed, RoadClutterConfig cfg, IReadOnlyList<ClutterRuleSpec> rules, RoadClutterIndex idx)
    {
        return new RoadClutterPlanner.PlanContext
        {
            WorldSeed = seed,
            Config = cfg,
            Index = idx,
            ActiveRules = rules,
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (_, _) => Heightmap.Biome.Meadows,
        };
    }

    [Fact]
    public void AManualRoadGetsNoClutterAndKeepsItsCorridorClear()
    {
        // The same road as a generated and as a manual one: clutter stands beside the generated one only. A manual road
        // across a generated one keeps the generated road's clutter out of its corridor.
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var cfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich, AllowArches = false, AllowLights = false };
        IReadOnlyList<ClutterRuleSpec> rules = RoadClutterCatalog.ResolveForWorld(cfg);
        RoadSpatialGrid.LaidRoadRead generated = StraightRoad(0, new Vector2(-300f, 6f), new Vector2(300f, 6f), height: 35f);
        RoadSpatialGrid.LaidRoadRead AsManual(RoadSpatialGrid.LaidRoadRead r) =>
            new(r.Road, "Manual road 1", r.Pieces, manual: true, length: r.Length);

        List<ClutterGroupPlan> PlanAll(RoadClutterIndex idx)
        {
            var ctx = new RoadClutterPlanner.PlanContext
            {
                WorldSeed = 77, Config = cfg, Index = idx, ActiveRules = rules,
                FinishedGroundAt = (_, _) => 35f, BiomeAt = (_, _) => Heightmap.Biome.Meadows,
            };
            var placed = new List<ClutterGroupPlan>();
            for (int zx = -5; zx <= 5; zx++)
                for (int zz = -2; zz <= 2; zz++)
                    placed.AddRange(RoadClutterPlanner.PlanZone(new Vector2s(zx, zz), ctx));
            return placed;
        }

        Assert.NotEmpty(PlanAll(RoadClutterIndex.Build(1, 0, new[] { generated }, null, null, null, buildForks: true)));
        Assert.Empty(PlanAll(RoadClutterIndex.Build(1, 0, new[] { AsManual(generated) }, null, null, null, buildForks: true)));

        // A manual road crossing north-south at x = 40: no group reaches its corridor, and no fork is made of it.
        var cross = AsManual(StraightRoad(1, new Vector2(40f, -120f), new Vector2(40f, 120f), height: 35f));
        RoadClutterIndex both = RoadClutterIndex.Build(2, 0, new[] { generated, cross }, null, null, null, buildForks: true);
        Assert.Empty(both.Forks);
        List<ClutterGroupPlan> beside = PlanAll(both);
        Assert.NotEmpty(beside);
        foreach (ClutterGroupPlan g in beside)
            foreach (ClutterPiecePlan p in g.Pieces)
                Assert.True(Mathf.Abs(p.Position.x - 40f) >= RoadClutterPlanner.CorridorClearance(RoadConstants.RoadWidth, p.Radius) - 0.01f,
                    $"{g.RuleId} piece at {p.Position} stands in the manual road's corridor");
    }

    [Fact]
    public async System.Threading.Tasks.Task TheClutterIndexIsBuiltOffTheCallersThreadAsTheCallerWouldBuildIt()
    {
        var inputs = new RoadClutterManager.IndexInputs
        {
            NetworkVersion = 3,
            LaidRoads = new List<RoadSpatialGrid.LaidRoadRead>
            {
                StraightRoad(1, new Vector2(-40f, 0f), new Vector2(0f, 0f)),
                StraightRoad(2, new Vector2(0f, 0f), new Vector2(40f, 0f)),
                StraightRoad(3, new Vector2(0f, 0f), new Vector2(0f, 40f)),
                StraightRoad(4, new Vector2(-200f, 90f), new Vector2(200f, 90f)),
            },
            Crossings = new List<RoadCrossing>
            {
                RoadCrossing.Between(new Vector2(60f, 90f), new Vector2(80f, 90f), RoadWater.Surface - 2f, new Vector2(70f, 90f), 8f, CrossingKind.Bridge, FordStyle.None),
            },
            BuildForks = true,
        };
        int caller = Environment.CurrentManagedThreadId;
        int builtOn = caller;
        RoadClutterManager.BuildThreadForTests = id => builtOn = id;
        try
        {
            RoadClutterIndex background = await RoadClutterManager.BuildInBackground(inputs);
            RoadClutterIndex here = inputs.Build();
            Assert.NotEqual(caller, builtOn);
            Assert.Equal(here.NetworkVersion, background.NetworkVersion);
            Assert.Equal(here.Sections.Select(s => (s.Id, s.CanonicalGeometryHash, s.TotalLength)), background.Sections.Select(s => (s.Id, s.CanonicalGeometryHash, s.TotalLength)));
            Assert.Equal(here.Forks.Select(f => f.Center), background.Forks.Select(f => f.Center));
            Assert.Equal(here.Thresholds.Select(t => (t.SlotType, t.Position)), background.Thresholds.Select(t => (t.SlotType, t.Position)));
            Assert.NotEmpty(here.Forks);
            Assert.NotEmpty(here.Thresholds);
        }
        finally
        {
            RoadClutterManager.BuildThreadForTests = null;
        }
    }

    /// <summary>The clutter's one aggro strip (<see cref="Piece_Patch.ApplyClutterAggroGuard"/>): no other source clears a
    /// piece's targets or strips a PlayerBase area; and the clutter spawn (<see cref="StructurePlacement"/>) writes vanilla's
    /// keys (ZDOVars), never a ZDO key by its name.</summary>
    [Fact]
    public void TheAggroStripHasOneHomeAndTheSpawnWritesVanillasKeys()
    {
        string root = System.IO.Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src");
        var strip = new System.Text.RegularExpressions.Regex(@"\bm_primaryTarget\s*=|&=\s*~\s*EffectArea\.Type\.PlayerBase");
        var named = new System.Text.RegularExpressions.Regex(@"\.Set\(\s*""");
        var hits = new List<string>();
        foreach (string file in System.IO.Directory.GetFiles(root, "*.cs", System.IO.SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            string rel = file.Substring(root.Length).Replace(System.IO.Path.DirectorySeparatorChar, '/').TrimStart('/');
            string text = System.IO.File.ReadAllText(file);
            string[] raw = text.Split('\n'), code = OwnerLiteralTests.Code(text).Split('\n');
            for (int i = 0; i < code.Length; i++)
            {
                if (rel != "Patches/Piece_Patch.cs" && strip.IsMatch(code[i])) hits.Add($"{rel}:{i + 1}: an aggro strip: {code[i].Trim()}");
                if (rel == "Roads/StructurePlacement.cs" && code[i].Contains(".Set(") && named.IsMatch(raw[i])) hits.Add($"{rel}:{i + 1}: a ZDO key by name: {raw[i].Trim()}");
            }
        }
        Assert.True(hits.Count == 0, string.Join("\n", hits));
    }

    [Fact]
    public void ReserveForNewZoneDoesNotBlockWhileIndexBuildsAndTickDrainsDeferredZones()
    {
        var clutterRules = RoadRules.Plain with
        {
            Clutter = RoadClutterConfig.Default with
            {
                Enabled = true,
                Density = ClutterDensity.Rich,
                AllowArches = true,
                AllowLights = true,
                AllowSigns = true,
            },
        };
        using var scope = SavedClutterWorld(clutterRules);
        var buildStarted = new System.Threading.ManualResetEventSlim(false);
        var releaseBuild = new System.Threading.ManualResetEventSlim(false);
        try
        {
            // Ensure any prewarmed build from SavedClutterWorld is invalidated before gating the next background build.
            RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            RoadClutterManager.BuildThreadForTests = _ =>
            {
                buildStarted.Set();
                releaseBuild.Wait(TimeSpan.FromSeconds(10));
            };
            RoadClutterManager.InvalidateIndex();
            Assert.Null(RoadClutterManager.CurrentIndex);

            var zNeg = new Vector2s(-1, 0);
            var zMid = new Vector2s(0, 0);
            var zPos = new Vector2s(1, 0);

            // ReserveForNewZone must return immediately without waiting for releaseBuild!
            RoadClutterManager.ReserveForNewZone(zMid, clutterRules);
            Assert.True(buildStarted.Wait(TimeSpan.FromSeconds(5)), "ReserveForNewZone should kick off background indexing");
            Assert.Null(RoadClutterManager.CurrentIndex);
            Assert.False(RoadClutterState.IsZoneDecided(zMid));
            Assert.Equal(1, RoadClutterManager.DeferredZoneCount);

            // Additional zones queue cleanly and duplicates are deduplicated.
            RoadClutterManager.ReserveForNewZone(zMid, clutterRules);
            RoadClutterManager.ReserveForNewZone(zNeg, clutterRules);
            RoadClutterManager.ReserveForNewZone(zPos, clutterRules);
            Assert.Equal(3, RoadClutterManager.DeferredZoneCount);
            Assert.False(RoadClutterState.IsZoneDecided(zNeg));
            Assert.False(RoadClutterState.IsZoneDecided(zPos));

            // Mark zMid as already generated and register all vanilla prefabs so draining spawns live clutter ZDOs cleanly.
            foreach (string prefab in RoadClutterCatalog.VanillaAllowlistPrefabs)
                ZNetScene.instance!.AddPrefab(prefab);
            ZoneSystem.instance!.m_generatedZones.Add(zMid);

            // Allow background build to finish, then pump Tick() so it publishes and drains deferred zones.
            releaseBuild.Set();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (RoadClutterManager.CurrentIndex == null && DateTime.UtcNow < deadline)
            {
                RoadClutterManager.Tick();
                if (RoadClutterManager.CurrentIndex == null)
                    System.Threading.Thread.Sleep(5);
            }

            Assert.NotNull(RoadClutterManager.CurrentIndex);
            Assert.Equal(0, RoadClutterManager.DeferredZoneCount);
            Assert.True(RoadClutterState.IsZoneDecided(zNeg));
            Assert.True(RoadClutterState.IsZoneDecided(zMid));
            Assert.True(RoadClutterState.IsZoneDecided(zPos));
            Assert.True(RoadClutterState.TotalGroupCount > 0, "Drained deferred zones should reserve clutter groups");
            foreach (ClutterGroupPlan g in RoadClutterState.GetGroupsInZone(zMid))
                Assert.True(g.Completed, $"Expected already-generated deferred zone {zMid} group '{g.GroupId}' to spawn on drain");

            // Also verify DrainDeferredZones respects maxPerTick cap cleanly.
            RoadClutterManager.BuildThreadForTests = null;
            RoadClutterManager.InvalidateIndex();
            var extraZones = new[] { new Vector2s(-2, 0), new Vector2s(2, 0), new Vector2s(3, 0) };
            foreach (Vector2s z in extraZones)
                RoadClutterManager.ReserveForNewZone(z, clutterRules);
            Assert.Equal(3, RoadClutterManager.DeferredZoneCount);
            Assert.NotNull(RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance));

            int firstBatch = RoadClutterManager.DrainDeferredZones(clutterRules, maxPerTick: 2);
            Assert.Equal(2, firstBatch);
            Assert.Equal(1, RoadClutterManager.DeferredZoneCount);

            int secondBatch = RoadClutterManager.DrainDeferredZones(clutterRules, maxPerTick: 2);
            Assert.Equal(1, secondBatch);
            Assert.Equal(0, RoadClutterManager.DeferredZoneCount);
            Assert.All(extraZones, z => Assert.True(RoadClutterState.IsZoneDecided(z)));
        }
        finally
        {
            releaseBuild.Set();
            RoadClutterManager.BuildThreadForTests = null;
            ForgetWorld();
            buildStarted.Dispose();
            releaseBuild.Dispose();
        }
    }

    [Fact]
    public void AllBuiltInClutterRulesEnforceStrictBiomeEraProgression()
    {
        // MWL #326 strict Valheim progression tiers: no clutter piece in any biome may drop materials from a later biome.
        // 0=Meadows, 1=BlackForest, 2=Swamp, 3=Mountain, 4=Plains, 5=Mistlands, 6=AshLands, 7=DeepNorth.
        var prefabTier = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            // Tier 0: Meadows (regular Wood, Stone, Resin, Coal from cooked meat, natural zero-drop props)
            ["wood_pole"] = 0,
            ["wood_pole2"] = 0,
            ["wood_beam"] = 0,
            ["wood_beam_1"] = 0,
            ["wood_beam_26"] = 0,
            ["wood_beam_45"] = 0,
            ["wood_wall_roof_top"] = 0,
            ["wood_wall_roof_top_45"] = 0,
            ["wood_wall_half"] = 0,
            ["woodwall"] = 0,
            ["wood_floor"] = 0,
            ["wood_fence"] = 0,
            ["stake_wall"] = 0,
            ["wood_roof"] = 0,
            ["wood_roof_top"] = 0,
            ["wood_roof_45"] = 0,
            ["wood_roof_top_45"] = 0,
            ["piece_bench01"] = 0,
            ["piece_table"] = 0,
            ["wood_stack"] = 0,
            ["piece_groundtorch_wood"] = 0,
            ["sign"] = 0,
            ["fire_pit"] = 0,
            ["stone_pillar"] = 0,
            ["stone_wall_1x1"] = 0,
            ["stone_wall_2x1"] = 0,
            ["stone_wall_4x2"] = 0,
            ["stone_wall_1x1_ruin"] = 0,
            ["stone_wall_2x1_ruin"] = 0,
            ["stone_wall_ruin"] = 0,
            ["stone_wall_ruin_2"] = 0,
            ["stone_arch"] = 0,
            ["stone_floor"] = 0,
            ["stone_floor_2x2"] = 0,
            ["stone_pile"] = 0,
            ["Rock_3"] = 0,
            ["Rock_4"] = 0,
            ["placeable_bigrock_01"] = 0,
            ["placeable_bigrock_02"] = 0,
            ["marker01"] = 0,
            ["marker02"] = 0,
            ["MemorialStone_Medium"] = 0,
            ["MemorialStone_Small"] = 0,
            ["StatueSeed"] = 0,
            ["StatueDeer"] = 0,
            ["vines"] = 0,
            ["shrub_2"] = 0,
            ["shrub_2_heath"] = 0,
            ["Bush01"] = 0,
            ["FirTree_small"] = 0,
            ["FirTree_oldLog"] = 0,
            ["FireFlies"] = 0,

            // Tier 1: BlackForest (Core Wood, Fine Wood, Copper, Bronze, Bone Fragments, BF statues & banners)
            ["wood_pole_log"] = 1,
            ["wood_pole_log_4"] = 1,
            ["wood_wall_log"] = 1,
            ["wood_wall_log_4x0.5"] = 1,
            ["wood_log_26"] = 1,
            ["wood_log_45"] = 1,
            ["wood_core_stack"] = 1,
            ["piece_logbench01"] = 1,
            ["piece_sharpstakes"] = 1,
            ["wood_dragon1"] = 1,
            ["piece_chair02"] = 1,
            ["shipwreck_karve_dragonhead"] = 1,
            ["shipwreck_karve_sternpost"] = 1,
            ["piece_walltorch"] = 1,
            ["piece_brazierfloor01"] = 1,
            ["piece_banner01"] = 1,
            ["piece_banner02"] = 1,
            ["piece_banner03"] = 1,
            ["StatueFreya"] = 1,
            ["StatueThor"] = 1,
            ["bone_stack"] = 1,
            ["skull_pile"] = 1,
            ["Skull1"] = 1,
            ["Skull2"] = 1,

            // Tier 2: Swamp (Iron, Chain, Ancient Bark, Bloodbag, Guck, Bog Witch)
            ["woodiron_pole"] = 2,
            ["woodiron_beam"] = 2,
            ["iron_wall_1x1"] = 2,
            ["iron_wall_1x1_rusty"] = 2,
            ["iron_floor_2x2"] = 2,
            ["piece_groundtorch"] = 2,
            ["piece_groundtorch_green"] = 2,
            ["piece_groundtorch_blue"] = 2,
            ["fire_pit_iron"] = 2,
            ["piece_brazierceiling01"] = 2,
            ["bonfire"] = 2,
            ["piece_banner04"] = 2,
            ["piece_banner05"] = 2,
            ["Candle_resin_bogwitch"] = 2,
            ["StatueEvil"] = 2,

            // Tier 3: Mountain (Frost Caves, alpine gravestones, glacial stalagmites, blue castle torch)
            ["MountainGraveStone01"] = 3,
            ["caverock_ice_stalagmite"] = 3,
            ["CastleKit_groundtorch_blue"] = 3,

            // Tier 4: Plains (Tar/Darkwood, Fuling, Lox, Plains monoliths, Cloudberry banner)
            ["darkwood_pole"] = 4,
            ["darkwood_pole4"] = 4,
            ["darkwood_beam"] = 4,
            ["darkwood_beam4x4"] = 4,
            ["darkwood_beam_26"] = 4,
            ["darkwood_beam_45"] = 4,
            ["darkwood_arch"] = 4,
            ["darkwood_roof"] = 4,
            ["darkwood_roof_45"] = 4,
            ["darkwood_roof_top_45"] = 4,
            ["darkwood_raven"] = 4,
            ["piece_banner06"] = 4,
            ["goblin_pole"] = 4,
            ["goblin_pole_small"] = 4,
            ["goblin_fence"] = 4,
            ["goblin_banner"] = 4,
            ["goblin_strawpile"] = 4,
            ["goblin_woodwall_2m_ribs"] = 4,
            ["lox_ribs"] = 4,
            ["highstone"] = 4,

            // Tier 5: Mistlands (Black Marble, Dvergr, Wisp torches, Hare statue)
            ["blackmarble_column_1"] = 5,
            ["blackmarble_column_2"] = 5,
            ["blackmarble_column_3"] = 5,
            ["blackmarble_1x1"] = 5,
            ["blackmarble_2x1x1"] = 5,
            ["blackmarble_2x2x2"] = 5,
            ["blackmarble_arch"] = 5,
            ["blackmarble_base_1"] = 5,
            ["blackmarble_out_1"] = 5,
            ["blackmarble_floor"] = 5,
            ["blackmarble_floor_large"] = 5,
            ["blackmarble_slope_1x2"] = 5,
            ["blackmarble_head01"] = 5,
            ["blackmarble_head02"] = 5,
            ["blackmarble_head_big01"] = 5,
            ["blackmarble_head_big02"] = 5,
            ["blackmarble_tip"] = 5,
            ["blackmarble_post01"] = 5,
            ["dverger_demister_broken"] = 5,
            ["dvergrtown_arch"] = 5,
            ["dvergrtown_wood_stake"] = 5,
            ["piece_blackmarble_bench"] = 5,
            ["dvergrprops_wood_pole"] = 5,
            ["dvergrprops_wood_beam"] = 5,
            ["dvergrprops_crate"] = 5,
            ["dvergrprops_barrel"] = 5,
            ["dvergrprops_banner"] = 5,
            ["dvergrprops_hooknchain"] = 5,
            ["piece_dvergr_lantern"] = 5,
            ["piece_dvergr_lantern_pole"] = 5,
            ["dvergrprops_lantern"] = 5,
            ["dvergrprops_lantern_standing"] = 5,
            ["piece_groundtorch_mist"] = 5,
            ["StatueHare"] = 5,

            // Tier 6: AshLands (Grausten, Flametal, Ashwood, Lava lantern, Charred ruins, Asksvin)
            ["Piece_grausten_pillarbase_medium"] = 6,
            ["Piece_grausten_pillarbase_small"] = 6,
            ["Piece_grausten_pillarbeam_small"] = 6,
            ["Piece_grausten_floor_2x2"] = 6,
            ["Piece_grausten_wall_1x2"] = 6,
            ["Piece_grausten_wall_2x2"] = 6,
            ["Piece_grausten_wall_4x2"] = 6,
            ["piece_grausten_roof_45"] = 6,
            ["Piece_flametal_pillar"] = 6,
            ["Piece_flametal_beam"] = 6,
            ["piece_blackwood_bench01"] = 6,
            ["piece_Lavalantern"] = 6,
            ["piece_brazierfloor02"] = 6,
            ["Ashlands_Pillar4"] = 6,
            ["Ashlands_Pillar4_tip"] = 6,
            ["Ashlands_Ruins_Wall_Broken3_4x6"] = 6,
            ["Ashlands_Ruins_Wall_Broken4_4x6"] = 6,
            ["GraveStone_CharredFaderLocation"] = 6,
            ["CharredBanner1"] = 6,
            ["CharredBanner3"] = 6,
            ["ashland_pot1_red"] = 6,
            ["ashland_pot2_green"] = 6,
            ["ashland_pot3_red"] = 6,
            ["asksvin_carrion2"] = 6,
            ["FernAshlands"] = 6,

            // Tier 7: DeepNorth (Timberwood stave, Ice, Snow/standing lanterns, Morkhalla, Frozen)
            ["stave_pole_4m"] = 7,
            ["stave_deco_wall_2x2"] = 7,
            ["stave_beam_2m"] = 7,
            ["piece_icecube"] = 7,
            ["Ice_ship_2"] = 7,
            ["piece_snowlantern"] = 7,
            ["deepnorth_lantern_standing"] = 7,
            ["Morkhalla_StatuePieceSword"] = 7,
            ["Morkhalla_Banner1"] = 7,
            ["Morkhalla_giant_railing_torch"] = 7,
            ["Morkhalla_coal_pile_memorial"] = 7,
            ["FrozenSkeleton_Pose1"] = 7,
            ["FrozenGD"] = 7,
        };

        (Heightmap.Biome biome, int tier)[] biomeTiers =
        {
            (Heightmap.Biome.Meadows, 0),
            (Heightmap.Biome.BlackForest, 1),
            (Heightmap.Biome.Swamp, 2),
            (Heightmap.Biome.Mountain, 3),
            (Heightmap.Biome.Plains, 4),
            (Heightmap.Biome.Mistlands, 5),
            (Heightmap.Biome.AshLands, 6),
            (Heightmap.Biome.DeepNorth, 7),
        };

        ClutterPackSpec pack = RoadClutterCatalog.BuildBuiltInVanillaPack();
        var unclassified = new SortedSet<string>(StringComparer.Ordinal);
        var violations = new List<string>();

        foreach (ClutterRuleSpec rule in pack.Rules)
        {
            int lowestBiomeTier = int.MaxValue;
            Heightmap.Biome lowestBiome = Heightmap.Biome.None;
            foreach (var (biome, tier) in biomeTiers)
            {
                if (rule.Biomes == Heightmap.Biome.None || (rule.Biomes & biome) != 0)
                {
                    if (tier < lowestBiomeTier)
                    {
                        lowestBiomeTier = tier;
                        lowestBiome = biome;
                    }
                }
            }
            Assert.True(lowestBiomeTier < int.MaxValue, $"Rule '{rule.Id}' has no playable biome in Biomes={rule.Biomes}");

            foreach (ClutterPieceSpec piece in rule.Pieces)
            {
                if (!prefabTier.TryGetValue(piece.Prefab, out int pieceTier))
                {
                    unclassified.Add($"{rule.Id}:{piece.Prefab}");
                    continue;
                }
                if (pieceTier > lowestBiomeTier)
                    violations.Add($"{rule.Id}: piece '{piece.Id}' ({piece.Prefab}, tier {pieceTier}) exceeds lowest biome {lowestBiome} (tier {lowestBiomeTier})");
            }
        }

        Assert.True(unclassified.Count == 0, "Unclassified prefabs in built-in clutter rules:\n" + string.Join("\n", unclassified));
        Assert.True(violations.Count == 0, "MWL #326 biome progression violations:\n" + string.Join("\n", violations));
    }
}
