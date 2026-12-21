using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Comprehensive tests for RoadClutter (Post-2.0):
/// planner invariance, zero-impact defaults, JSON schema validation &amp; prefab allowlist/blocklist,
/// deterministic cross-zone stability &amp; island-order independence, intersection signposts,
/// Mistlands Dvergr approach lamps, over-road arch headroom/straightness, hard exclusions
/// (corridor, bridges, stairs, uncompleted bridge jobs, locations, water, slopes, zone boundaries),
/// separate ZDO ownership &amp; interruption reconciliation, binary persistence, and reflection binding on RoadClutterApi v1.
/// </summary>
[Collection("RoadStatics")]
public sealed class RoadClutterTests : IDisposable
{
    private readonly RoadRules? _previousAmbient = RoadRules.AmbientForTests;

    public RoadClutterTests()
    {
        RoadClutterCatalog.ResetAllForTests();
        RoadClutterManager.Reset();
    }

    public void Dispose()
    {
        RoadRules.AmbientForTests = _previousAmbient;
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

    private static string SampleMwlHarbourPackJson(string packGuid = "warpalicious.More_World_Locations_AIO.harbour", string requiresTarget = "Port") =>
        @"{
          ""SchemaVersion"": 1,
          ""Kind"": ""RoadClutter"",
          ""ProviderGuid"": ""warpalicious.More_World_Locations_AIO"",
          ""PackGuid"": """ + packGuid + @""",
          ""Rules"": [
            {
              ""Id"": ""mooring_posts"",
              ""Category"": ""Marker"",
              ""Slots"": [""Approach""],
              ""RequiresTarget"": """ + requiresTarget + @""",
              ""Spacing"": { ""Same"": 45, ""Category"": 22, ""Any"": 10 },
              ""Placement"": { ""Side"": ""Either"", ""EdgeOffset"": 1.25, ""MaxGrade"": 0.12 },
              ""Weight"": 1,
              ""Pieces"": [
                { ""Id"": ""post"", ""Prefab"": ""wood_pole"", ""Role"": ""Prop"", ""Along"": 0, ""Across"": 0, ""Y"": 0.45 },
                { ""Id"": ""mate"", ""Prefab"": ""wood_pole"", ""Role"": ""Prop"", ""Along"": 1.5, ""Across"": 0, ""Y"": 0.45, ""OptionalChance"": 0.6 }
              ]
            }
          ]
        }";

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

            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-216, -120), Max = new Vector2(216, 120) };
            for (int x = -27; x <= 27; x++)
                for (int z = -15; z <= 15; z++)
                    island.Cells.Add(new Vector2Int(x, z));

            ManualRoads.Commit(ManualRoads.Prepare(rules, new[] { new Vector2(-160, 0), new Vector2(160, 0) }, false, new[] { island }), rules);
            if (enableClutter)
            {
                RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
                RoadClutterManager.EnsureIndex(rules, WorldGenerator.instance);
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

    // --------------------------------------------------------- 2. Schema Validation, Allowlist & PortApi v1 Guard

    [Fact]
    public void ValidJsonPackRegistersAndRejectsDuplicateOrMalformedPacks()
    {
        string packGuid = "warpalicious.More_World_Locations_AIO.harbour";
        Assert.True(RoadClutterApi.RegisterPack(packGuid, SampleMwlHarbourPackJson(packGuid), out string err), err);
        Assert.Equal("", err);
        Assert.Contains(packGuid, RoadClutterApi.GetPackIds());

        // Duplicate pack ID is rejected consistently.
        Assert.False(RoadClutterApi.RegisterPack(packGuid, SampleMwlHarbourPackJson(packGuid), out string dupErr));
        Assert.Contains("duplicate", dupErr, StringComparison.OrdinalIgnoreCase);

        // Wrong schema version rejected.
        Assert.False(RoadClutterApi.RegisterPack("bad.schema", @"{""SchemaVersion"": 99, ""Kind"": ""RoadClutter"", ""Rules"": []}", out string verErr));
        Assert.Contains("SchemaVersion", verErr);

        // Wrong Kind rejected.
        Assert.False(RoadClutterApi.RegisterPack("bad.kind", @"{""SchemaVersion"": 1, ""Kind"": ""NotClutter"", ""Rules"": []}", out string kindErr));
        Assert.Contains("Kind", kindErr);

        // SignArm on plain Roadside slot rejected.
        string badSignArm = @"{
          ""SchemaVersion"": 1, ""Kind"": ""RoadClutter"", ""PackGuid"": ""bad.signarm"",
          ""Rules"": [{
            ""Id"": ""r1"", ""Category"": ""Sign"", ""Slots"": [""Roadside""],
            ""Pieces"": [
              { ""Id"": ""base"", ""Prefab"": ""wood_pole2"", ""Role"": ""Prop"" },
              { ""Id"": ""arm"", ""Prefab"": ""sign"", ""Role"": ""SignArm"" }
            ]
          }]
        }";
        Assert.False(RoadClutterApi.RegisterPack("bad.signarm", badSignArm, out string armErr));
        Assert.Contains("SignArm", armErr);

        // OverheadSpan with insufficient headroom (< 4.0 m) rejected.
        string badArch = @"{
          ""SchemaVersion"": 1, ""Kind"": ""RoadClutter"", ""PackGuid"": ""bad.arch"",
          ""Rules"": [{
            ""Id"": ""r1"", ""Category"": ""Arch"", ""Slots"": [""OverRoadArch""],
            ""Placement"": { ""Side"": ""SpanRoad"", ""MinClearHeadroom"": 2.5 },
            ""Pieces"": [
              { ""Id"": ""span"", ""Prefab"": ""stone_arch"", ""Role"": ""OverheadSpan"", ""Y"": 3.0 }
            ]
          }]
        }";
        Assert.False(RoadClutterApi.RegisterPack("bad.arch", badArch, out string archErr));
        Assert.Contains("MinClearHeadroom", archErr);

        // Unregister removes pack cleanly.
        Assert.True(RoadClutterApi.UnregisterPack(packGuid, out string unregErr), unregErr);
        Assert.DoesNotContain(packGuid, RoadClutterApi.GetPackIds());
    }

    [Fact]
    public void PrefabAllowlistBlocksFunctionalObjectsAndUnverifiedCustomPrefabsAndHonorsPortApiV1()
    {
        RoadClutterCatalog.PrefabExistsOverride = name => name != "missing_optional_prefab";
        RoadClutterCatalog.PortApiV1PresentOverride = () => true;

        // Pack containing: (1) functional container (blocked), (2) custom prefab (blocked without enforcement),
        // (3) valid vanilla piece + missing optional piece (kept with optional omitted), (4) Port rule (skipped on PortApi v1).
        string json = @"{
          ""SchemaVersion"": 1, ""Kind"": ""RoadClutter"", ""PackGuid"": ""test.validation"",
          ""Rules"": [
            {
              ""Id"": ""blocked_chest"", ""Category"": ""Scene"", ""Slots"": [""Roadside""],
              ""Pieces"": [{ ""Id"": ""c"", ""Prefab"": ""piece_chest_wood"" }]
            },
            {
              ""Id"": ""custom_unverified"", ""Category"": ""Marker"", ""Slots"": [""Roadside""],
              ""Pieces"": [{ ""Id"": ""p"", ""Prefab"": ""MWL_Road_MooringPost"" }]
            },
            {
              ""Id"": ""valid_with_missing_opt"", ""Category"": ""Marker"", ""Slots"": [""Roadside""],
              ""Pieces"": [
                { ""Id"": ""post"", ""Prefab"": ""wood_pole"" },
                { ""Id"": ""opt"", ""Prefab"": ""missing_optional_prefab"", ""OptionalChance"": 0.5 }
              ]
            },
            {
              ""Id"": ""port_only_rule"", ""Category"": ""Marker"", ""Slots"": [""Approach""],
              ""RequiresTarget"": ""Port"",
              ""Pieces"": [{ ""Id"": ""post"", ""Prefab"": ""wood_pole"" }]
            }
          ]
        }";

        Assert.True(RoadClutterApi.RegisterPack("test.validation", json, out string regErr), regErr);
        var cfg = RoadClutterConfig.Default with { Enabled = true, UseBuiltInVanillaPack = false };
        IReadOnlyList<ClutterRuleSpec> active = RoadClutterCatalog.ResolveForWorld(cfg);

        ClutterRuleSpec onlyActive = Assert.Single(active);
        Assert.Equal("valid_with_missing_opt", onlyActive.Id);
        Assert.Single(onlyActive.Pieces); // Missing optional piece omitted cleanly!
        Assert.Equal("wood_pole", onlyActive.Pieces[0].Prefab);

        Assert.True(RoadClutterApi.TryGetPackStatus("test.validation", out int rules, out int skipped, out string reason));
        Assert.Equal(1, rules);
        Assert.Equal(3, skipped);
        Assert.Contains("blocked_chest", reason);
        Assert.Contains("custom_unverified", reason);
        Assert.Contains("PortApi v1", reason);

        // DisabledIds disables the pack without modifying pack files.
        RoadClutterCatalog.ResetWorldResolution();
        IReadOnlyList<ClutterRuleSpec> afterDisable = RoadClutterCatalog.ResolveForWorld(cfg with { DisabledIds = "test.validation" });
        Assert.Empty(afterDisable);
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

        RoadClutterIndex idxForward = RoadClutterIndex.Build(1, 0, new[] { forwardRoad }, null, null, null, null, buildDistanceGraph: false);
        RoadClutterIndex idxReversed = RoadClutterIndex.Build(1, 0, new[] { reversedRoad }, null, null, null, null, buildDistanceGraph: false);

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
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, null, buildDistanceGraph: false);

        Assert.Equal(2, idx.Sections.Count);
        Assert.All(idx.Sections, s => Assert.True(s.TotalLength <= 10.1f));
    }

    // --------------------------------------------------------- 4. Intersections, POI Approaches, Arches & BridgeJob Thresholds

    [Fact]
    public void IntersectionSignpostsFormatSafeDirectionsAndExcludeTradersHildirAndPorts()
    {
        Assert.False(RoadClutterIndex.IsPermittedSignDestination("Vendor_BlackForest", isPort: false));
        Assert.False(RoadClutterIndex.IsPermittedSignDestination("Hildir_crypt", isPort: false));
        Assert.False(RoadClutterIndex.IsPermittedSignDestination("MWL_Port1", isPort: true));
        Assert.True(RoadClutterIndex.IsPermittedSignDestination("Mistlands_DvergrTownEntrance1", isPort: false));

        // 3-way T-junction at (0, 0) leading East to a reached required village, North to a reached ruin, West to a trader (excluded from signs!).
        var roads = new[]
        {
            StraightRoad(0, new Vector2(-100f, 0f), new Vector2(120f, 0f), height: 35f),
            StraightRoad(1, new Vector2(0f, 0f), new Vector2(0f, 90f), height: 35f),
        };
        var locations = new[]
        {
            new RoadClutterIndex.LocationInput("DraugrVillage1", "", new Vector3(120f, 35f, 0f), 16f, required: true, reached: true),
            new RoadClutterIndex.LocationInput("StoneTowerRuins03", "", new Vector3(0f, 35f, 90f), 12f, required: false, reached: true),
            new RoadClutterIndex.LocationInput("Vendor_BlackForest", "", new Vector3(-100f, 35f, 0f), 16f, required: false, reached: true),
        };

        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, roads, null, null, null, locations, buildDistanceGraph: true);
        RoadClutterIndex.ForkCluster fork = Assert.Single(idx.Forks);
        Assert.Equal(3, fork.Branches.Count);
        Assert.True(fork.HasRequiredBranch);

        // Trader branch must have NO sign target!
        var permittedBranches = fork.Branches.Where(b => b.NearestTarget != null).ToList();
        Assert.Equal(2, permittedBranches.Count);
        Assert.DoesNotContain(permittedBranches, b => b.NearestTarget!.Name == "Vendor_BlackForest");

        // Verify safe directional sign formatting (arrows + rounded distance, no raw prefab name).
        string text = RoadClutterPlanner.FormatSignText(new Vector2(1f, 0f), new Vector2(0f, 1f), 123.4f);
        Assert.Equal("← 120 m", text);

        // Verify signpost rule actually plans at the fork with SignArm pieces carrying safe text.
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var cfg = RoadClutterConfig.Default with { Enabled = true, AllowSigns = true, UseBuiltInVanillaPack = false };
        string signOnlyJson = @"{
          ""SchemaVersion"": 1, ""Kind"": ""RoadClutter"", ""PackGuid"": ""test.signs"",
          ""Rules"": [{
            ""Id"": ""signpost"", ""Category"": ""Sign"", ""Slots"": [""Intersection""], ""Priority"": ""Critical"",
            ""Spacing"": { ""Same"": 50, ""Category"": 50, ""Any"": 10 },
            ""Placement"": { ""Side"": ""Either"", ""EdgeOffset"": 1.5, ""MaxGrade"": 0.15, ""MaxCrossSlope"": 0.18 },
            ""Pieces"": [
              { ""Id"": ""base"", ""Prefab"": ""wood_pole2"", ""Role"": ""Prop"", ""Y"": 0.9 },
              { ""Id"": ""arm1"", ""Prefab"": ""sign"", ""Role"": ""SignArm"", ""Y"": 1.7 }
            ]
          }]
        }";
        Assert.True(RoadClutterApi.RegisterPack("test.signs", signOnlyJson, out _));
        IReadOnlyList<ClutterRuleSpec> activeRules = RoadClutterCatalog.ResolveForWorld(cfg);

        // Try a few deterministic seeds (signpost is intentionally selective ~70% on required forks).
        ClutterGroupPlan? signGroup = null;
        for (int seed = 1; seed <= 20 && signGroup == null; seed++)
        {
            var ctx = new RoadClutterPlanner.PlanContext
            {
                WorldSeed = seed,
                Config = cfg,
                Index = idx,
                ActiveRules = activeRules,
                FinishedGroundAt = (_, _) => 35f,
                BiomeAt = (_, _) => Heightmap.Biome.Meadows,
            };
            var groups = RoadClutterPlanner.PlanZone(ZoneSystem.GetZone(Vector3.zero), ctx);
            signGroup = groups.FirstOrDefault(g => g.Category == ClutterCategory.Sign);
        }

        Assert.NotNull(signGroup);
        ClutterPiecePlan arm = Assert.Single(signGroup!.Pieces, p => p.Role == ClutterPieceRole.SignArm);
        Assert.EndsWith(" m", arm.SignText);
        Assert.DoesNotContain("Vendor", arm.SignText);
    }

    [Fact]
    public void MistlandsDvergrApproachPlacesLampsWhenAllowLightsIsOnAndBlocksWhenOff()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var road = StraightRoad(0, new Vector2(-140f, 0f), new Vector2(10f, 0f), height: 35f);
        var dvergrTower = new RoadClutterIndex.LocationInput("Mistlands_GuardTower1_new", "", new Vector3(10f, 35f, 0f), 14f, required: false, reached: true);
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, null, null, null, new[] { dvergrTower }, buildDistanceGraph: true);

        // With AllowLights = false, zero light rules resolve!
        var offCfg = RoadClutterConfig.Default with { Enabled = true, AllowLights = false };
        IReadOnlyList<ClutterRuleSpec> offRules = RoadClutterCatalog.ResolveForWorld(offCfg);
        Assert.DoesNotContain(offRules, r => r.Category == ClutterCategory.Light);

        // With AllowLights = true, Dvergr approach lamp activates along the 15-120 m Mistlands approach!
        RoadClutterCatalog.ResetWorldResolution();
        var onCfg = RoadClutterConfig.Default with { Enabled = true, Density = ClutterDensity.Rich, AllowLights = true };
        IReadOnlyList<ClutterRuleSpec> onRules = RoadClutterCatalog.ResolveForWorld(onCfg);
        Assert.Contains(onRules, r => r.Id == "vanilla.dvergr_approach_lamp");

        var ctx = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 777,
            Config = onCfg,
            Index = idx,
            ActiveRules = onRules,
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (_, _) => Heightmap.Biome.Mistlands,
        };

        var placed = new List<ClutterGroupPlan>();
        foreach (Vector2s z in new[] { new Vector2s(-2, 0), new Vector2s(-1, 0), new Vector2s(0, 0) })
            placed.AddRange(RoadClutterPlanner.PlanZone(z, ctx));

        Assert.Contains(placed, g => g.SlotType == ClutterSlotType.Approach && g.RuleId == "vanilla.dvergr_approach_lamp");
    }

    [Fact]
    public void OverRoadArchRequiresAllowArchesStraightRoadAndFullHeadroomClearance()
    {
        RoadClutterCatalog.PrefabExistsOverride = RoadClutterCatalog.IsVanillaAllowedPrefab;
        var archCfg = RoadClutterConfig.Default with { Enabled = true, AllowArches = true, UseBuiltInVanillaPack = true };
        IReadOnlyList<ClutterRuleSpec> activeRules = RoadClutterCatalog.ResolveForWorld(archCfg);
        ClutterRuleSpec archRule = Assert.Single(activeRules, r => r.Id == "vanilla.stone_gateway_arch");
        var archOnly = new[] { archRule };

        // 1. Straight flat road: arch succeeds with >= 4.2 m headroom above corridor!
        var straight = StraightRoad(0, new Vector2(-100f, 0f), new Vector2(100f, 0f), height: 35f);
        RoadClutterIndex idxStraight = RoadClutterIndex.Build(1, 0, new[] { straight }, null, null, null, null, buildDistanceGraph: false);
        var ctxStraight = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 1001,
            Config = archCfg,
            Index = idxStraight,
            ActiveRules = archOnly,
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (_, _) => Heightmap.Biome.Meadows,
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
        RoadClutterIndex idxCurved = RoadClutterIndex.Build(1, 0, new[] { curved }, null, null, null, null, buildDistanceGraph: false);
        var ctxCurved = new RoadClutterPlanner.PlanContext
        {
            WorldSeed = 1001,
            Config = archCfg,
            Index = idxCurved,
            ActiveRules = archOnly,
            FinishedGroundAt = (_, _) => 35f,
            BiomeAt = (_, _) => Heightmap.Biome.Meadows,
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

        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { road }, new[] { crossing }, null, new[] { bridgeJob }, null, buildDistanceGraph: false);
        var rule = RoadClutterCatalog.BuildBuiltInVanillaPack().Rules.First(r => r.Id == "vanilla.milepost_wood");

        RoadClutterPlanner.PlanContext BaseCtx(Func<float, float, float>? ground = null, Func<Vector2, float, bool>? loc = null) => new()
        {
            WorldSeed = 1,
            Config = RoadClutterConfig.Default with { Enabled = true },
            Index = idx,
            ActiveRules = new[] { rule },
            Crossings = new[] { crossing },
            UncompletedBridgeJobs = new[] { bridgeJob },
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
        RoadClutterIndex idx = RoadClutterIndex.Build(1, 0, new[] { longRoad }, null, null, null, null, buildDistanceGraph: false);

        int CountFor(ClutterDensity density)
        {
            RoadClutterCatalog.ResetWorldResolution();
            var cfg = RoadClutterConfig.Default with { Enabled = true, Density = density, AllowArches = false, AllowLights = false };
            IReadOnlyList<ClutterRuleSpec> rules = RoadClutterCatalog.ResolveForWorld(cfg);
            var ctx = new RoadClutterPlanner.PlanContext
            {
                WorldSeed = 5150,
                Config = cfg,
                Index = idx,
                ActiveRules = rules,
                FinishedGroundAt = (_, _) => 35f,
                BiomeAt = (_, _) => Heightmap.Biome.Meadows,
            };
            int count = 0;
            for (int zx = -10; zx <= 10; zx++)
                count += RoadClutterPlanner.PlanZone(new Vector2s(zx, 0), ctx).Count;
            return count;
        }

        int sparse = CountFor(ClutterDensity.Sparse);
        int normal = CountFor(ClutterDensity.Normal);
        int rich = CountFor(ClutterDensity.Rich);

        Assert.True(sparse >= 1, "Sparse should still place at least 1 vignette across 1.2 km");
        Assert.True(sparse <= normal, $"Expected sparse ({sparse}) <= normal ({normal})");
        Assert.True(normal <= rich, $"Expected normal ({normal}) <= rich ({rich})");
        // Over 1200 m of wild road, Normal budget (280 m window) keeps vignettes sparse (~4-6 groups max), leaving > 80% empty nature!
        Assert.True(normal <= 8, $"Normal density should leave wild road predominantly empty, got {normal} groups across 1.2 km");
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

        // Standalone on 2.0 (without Bridge Jobs compiled in): optional reflection helper safely reports empty/false/0.
        Assert.Equal(0, RoadClutterBridgeJobs.LinkRevision);
        Assert.Empty(RoadClutterBridgeJobs.UncompletedSnapshot());
        Assert.False(RoadClutterBridgeJobs.BlocksTopologyLink(crossing));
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

    // --------------------------------------------------------- 7. Reflection-Safe RoadClutterApi v1 Signature Tests

    private delegate bool RegisterPackDel(string packGuid, string json, out string reason);
    private delegate bool UnregisterPackDel(string packGuid, out string reason);
    private delegate bool TryGetPackStatusDel(string packGuid, out int rules, out int skipped, out string reason);
    private delegate bool TryGetStatsDel(out bool enabled, out string density, out int packCount, out int activeRules, out int decidedZones, out int placedGroups, out int placedPieces);
    private delegate bool TryGetZoneStatsDel(int zoneX, int zoneZ, out bool decided, out int groupCount, out int pieceCount);
    private delegate bool TryClearPackClutterDel(string packGuid, out int destroyed, out string reason);

    [Fact]
    public void RoadClutterApiExposesOnlyReflectionSafeTypesWithZeroOverloadsAndBindsViaCreateDelegate()
    {
        var allowed = new HashSet<Type>
        {
            typeof(void), typeof(bool), typeof(int), typeof(long), typeof(float), typeof(double),
            typeof(string), typeof(Vector3), typeof(IList<string>),
        };

        Type api = typeof(RoadClutterApi);
        FieldInfo? versionField = api.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(versionField);
        Assert.Equal(1, (int)versionField!.GetRawConstantValue()!);

        MethodInfo[] methods = api.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        // Zero overloaded public method names: Type.GetMethod(name) is always unambiguous.
        var dupNames = methods.GroupBy(m => m.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(dupNames);

        foreach (MethodInfo m in methods)
        {
            Assert.True(allowed.Contains(m.ReturnType), $"{api.Name}.{m.Name} returns non-reflection-safe type {m.ReturnType}");
            foreach (ParameterInfo p in m.GetParameters())
            {
                Type elem = p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType;
                Assert.True(allowed.Contains(elem), $"{api.Name}.{m.Name} param '{p.Name}' uses non-reflection-safe type {elem}");
            }
        }

        static T Bind<T>(Type type, string name) where T : Delegate =>
            (T)Delegate.CreateDelegate(typeof(T), type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!);

        var getReady = Bind<Func<bool>>(api, "get_Ready");
        var getRevision = Bind<Func<int>>(api, "get_Revision");
        var getNetVer = Bind<Func<int>>(api, "get_NetworkVersion");
        var registerPack = Bind<RegisterPackDel>(api, "RegisterPack");
        var unregisterPack = Bind<UnregisterPackDel>(api, "UnregisterPack");
        var getPackIds = Bind<Func<IList<string>>>(api, "GetPackIds");
        var tryStatus = Bind<TryGetPackStatusDel>(api, "TryGetPackStatus");
        var tryStats = Bind<TryGetStatsDel>(api, "TryGetStats");
        var tryZoneStats = Bind<TryGetZoneStatsDel>(api, "TryGetZoneStats");
        var tryClear = Bind<TryClearPackClutterDel>(api, "TryClearPackClutter");

        // Smoke-invoke through bound delegates.
        _ = getReady();
        int revBefore = getRevision();
        _ = getNetVer();
        Assert.True(registerPack("reflect.pack", SampleMwlHarbourPackJson("reflect.pack", requiresTarget: ""), out string regErr), regErr);
        Assert.True(getRevision() != revBefore);
        Assert.Contains("reflect.pack", getPackIds());
        Assert.True(tryStatus("reflect.pack", out int rules, out int skipped, out _));
        Assert.Equal(1, rules);
        Assert.Equal(0, skipped);
        Assert.True(tryStats(out _, out _, out int packCount, out _, out _, out _, out _));
        Assert.True(packCount >= 1);
        Assert.False(tryZoneStats(99, 99, out bool decided, out _, out _));
        Assert.False(decided);
        // Without a live server ZNet, TryClearPackClutter safely refuses with an actionable reason.
        Assert.False(tryClear("reflect.pack", out int destroyed, out string clearReason));
        Assert.Equal(0, destroyed);
        Assert.NotEmpty(clearReason);
        Assert.True(unregisterPack("reflect.pack", out _));
    }

    // --------------------------------------------------------- 8. Delta Sync, Topology Deltas & Git-Revert Undo Integration

    private static RoadSpatialGrid.PlannedPath MakePlannedSegment(Vector2 from, Vector2 to, float height = 35f, float width = 4f)
    {
        var pts = new List<Vector2>();
        var hs = new List<float>();
        var dbg = new List<RoadPointDebugInfo>();
        float len = Vector2.Distance(from, to);
        int steps = Math.Max(1, Mathf.CeilToInt(len));
        for (int i = 0; i <= steps; i++)
        {
            pts.Add(Vector2.Lerp(from, to, i / (float)steps));
            hs.Add(height);
            dbg.Add(default);
        }
        return new RoadSpatialGrid.PlannedPath(pts, hs, dbg, width, len, false);
    }

    [Fact]
    public void AppendingAndRevertingRoadKeepsClutterIndexStateClearAreasConsistentAndPreservesPlayerPieces()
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
        RoadNetworkCommitLog.Reset();
        RoadTopologyService.Publish(null);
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

            // 2. Append a manual branch road north from (0, 2) to (0, 80) into zone (0, 1) via NetworkDeltaCommit.
            RoadSpatialGrid.PlannedPath branch = MakePlannedSegment(new Vector2(0f, 2f), new Vector2(0f, 80f), height: 35f);
            RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
                branch.Points[0], v0, clutterRules);

            int v1 = RoadSpatialGrid.RoadNetworkVersion;
            Assert.NotEqual(v0, v1);
            NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
            Assert.Equal(CommitKind.ManualRoad, commit.Kind);
            Assert.Equal(v0, commit.ParentVersion);
            Assert.Equal(v1, commit.PostVersion);

            // Append reconciled/invalidated stale index; EnsureIndex now indexes BOTH base + appended branch!
            RoadClutterIndex? idxV1 = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(idxV1);
            Assert.Equal(v1, idxV1!.NetworkVersion);
            Assert.Equal(2, idxV1.Sections.Count);

            var zone00 = new Vector2s(0, 0);
            var zone01 = new Vector2s(0, 1);
            Assert.NotEmpty(RoadClearAreaManager.GetOrCreateClearAreas(zone01));

            // 3. Emit clutter across BOTH zones:
            //    - survivingGroup: beside base road at (-28, 35, 3) in zone (0, 0) (far from reverted branch at x = 0)
            //    - junctionSignGroup: fork signpost at (3, 35, 3) in zone (0, 0) right at the reverted branch junction
            //    - branchOrphanGroup: roadside post at (3, 35, 64) in zone (0, 1) (only the manual branch is in zone 0,1)
            //    - playerPiece: player-built ZDO at (3, 35, 64) in zone (0, 1) (MUST NEVER be touched, even if marked!)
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
                    new Vector3(3f, 35.45f, 64f), 0f, 0f, 0f, 1f, 0f, "", 0.4f) },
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

            // 4. Revert the manual road commit via RoadNetworkCommitLog.TryRevertCommit!
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, clutterRules, out RevertResult rev, out string err), err);
            int v2 = RoadSpatialGrid.RoadNetworkVersion;
            Assert.NotEqual(v0, v2);
            Assert.NotEqual(v1, v2);
            Assert.Equal(2, rev.DestroyedClutterZdos);

            ZDOMan.instance.ProcessDestroyed();

            // Verify zone (0, 0): surviving base-road clutter & its clear area stay intact; junction signpost is gone!
            Assert.True(RoadClutterState.IsZoneDecided(zone00));
            List<ClutterGroupPlan> remainingZ00 = RoadClutterState.GetGroupsInZone(zone00);
            Assert.Single(remainingZ00);
            Assert.Equal("rc_survive", remainingZ00[0].GroupId);
            Assert.Single(RoadClutterState.GetClearAreas(zone00));

            var z00Zdos = new List<ZDO>();
            ZDOMan.instance.FindObjects(zone00, z00Zdos, new HashSet<ZoneSystem.SectorIndex>());
            Assert.Single(z00Zdos, z => z.GetInt(RoadClutterState.ClutterMarkerHash) == 1 && !PlayerChanges.IsPlayers(z));
            Assert.Equal("rc_survive", z00Zdos.Single(z => z.GetInt(RoadClutterState.ClutterMarkerHash) == 1 && !PlayerChanges.IsPlayers(z))
                .GetString(RoadClutterState.ClutterGroupHash, ""));

            // Verify zone (0, 1): orphaned branch clutter & clear areas are gone, zone is un-decided, and player piece is UNTOUCHED!
            Assert.False(RoadClutterState.IsZoneDecided(zone01));
            Assert.Empty(RoadClutterState.GetGroupsInZone(zone01));
            Assert.Empty(RoadClutterState.GetClearAreas(zone01));
            Assert.Empty(RoadClearAreaManager.GetOrCreateClearAreas(zone01));
            Assert.NotNull(ZDOMan.instance.GetZDO(playerPiece.m_uid));

            var z01Zdos = new List<ZDO>();
            ZDOMan.instance.FindObjects(zone01, z01Zdos, new HashSet<ZoneSystem.SectorIndex>());
            Assert.DoesNotContain(z01Zdos, z => z.GetInt(RoadClutterState.ClutterMarkerHash) == 1 && !PlayerChanges.IsPlayers(z));

            // Verify RoadClutterIndex refreshed automatically to v2 with ONLY the surviving base road section!
            RoadClutterIndex? idxV2 = RoadClutterManager.CurrentIndex;
            Assert.NotNull(idxV2);
            Assert.Equal(v2, idxV2!.NetworkVersion);
            Assert.Single(idxV2.Sections);
        }
        finally
        {
            RoadTopologyService.Publish(null);
            RoadNetworkCommitLog.Reset();
            RoadNetworkSync.Reset();
            RoadTerrainModifier.ResetForWorld();
            RoadNetworkGenerator.Reset();
            NetworkCutoff.Forget();
        }
    }

    [Fact]
    public void TopologyLinkDeltaAndGeometryDeltaRefreshRoadClutterIndexCleanly()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new FlatMeadowsWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);

        RoadNetworkGenerator.Reset();
        RoadTopologyService.Publish(null);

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

            // Two road banks bridged by a toggleable supernode link ("bridge_toggle_1").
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

            var toggleLink = new RoadTopology.ToggleableLink(
                "bridge_toggle_1",
                new RoadTopology.SourceLink(new Vector2(40f, 0f), new Vector2(60f, 0f)),
                active: true);

            int netVer = RoadSpatialGrid.RoadNetworkVersion;
            RoadTopology topoOn = RoadTopology.Build(netVer, RoadRide.Reach, topoPoints,
                Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), new[] { toggleLink });
            RoadTopologyService.Publish(topoOn);

            RoadClutterIndex? idxOn = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(idxOn);
            Assert.Equal(RoadTopologyService.Revision, idxOn!.TopologyRevision);
            Assert.Equal(2, idxOn.Thresholds.Count); // both bridge entries present while link is active

            // 1. Toggle bridge link OFF via RoadTopologyService.ApplyLinkStates (KindLinkDelta path):
            //    must immediately invalidate cached index and bump RoadClutterApi.Revision!
            int revBefore = RoadClutterApi.Revision;
            Assert.True(RoadTopologyService.ApplyLinkStates(new Dictionary<string, bool> { ["bridge_toggle_1"] = false }));
            Assert.Null(RoadClutterManager.CurrentIndex);
            Assert.NotEqual(revBefore, RoadClutterApi.Revision);

            // Re-indexing picks up the inactive overlay link and omits the disabled bridge thresholds!
            RoadClutterIndex? idxOff = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(idxOff);
            Assert.Equal(RoadTopologyService.Revision, idxOff!.TopologyRevision);
            Assert.Empty(idxOff.Thresholds);

            // Re-enabling restores bridge thresholds cleanly!
            Assert.True(RoadTopologyService.ApplyLinkStates(new Dictionary<string, bool> { ["bridge_toggle_1"] = true }));
            Assert.Null(RoadClutterManager.CurrentIndex);
            RoadClutterIndex? idxReOn = RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(idxReOn);
            Assert.Equal(2, idxReOn!.Thresholds.Count);

            // 2. Verify KindGeometryDelta client receipt also invalidates any cached clutter index & bumps revision.
            RoadTopology v1 = RoadTopology.Build(100, RoadRide.Reach, topoPoints,
                Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
            var addedPts = new List<RoadTopology.SourcePoint> { new(new Vector2(101f, 0f), 35f, 4f, walked: true) };
            RoadTopology v2 = RoadTopology.Build(101, RoadRide.Reach, topoPoints.Concat(addedPts),
                Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
            var geoDelta = new RoadTopology.GeometryDelta
            {
                ParentHash = v1.Hash,
                ExpectedHash = v2.Hash,
                NewNetworkVersion = 101,
                AddedPoints = addedPts,
                ReplaceAccesses = true,
                Accesses = v2.ExportAccessDeltas(),
            };
            ZPackage geoPkg = new(RoadTopologyService.EncodeGeometryDeltaPackage(v1.Hash, v2.Hash, 101, geoDelta.Serialize()).GetArray());

            RoadTopologyService.Publish(v1);
            RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(RoadClutterManager.CurrentIndex);
            int revBeforeGeo = RoadClutterApi.Revision;

            ZNet.instance!.Server = false;
            Assert.NotNull(ZRoutedRpc.instance);
            RoadTopologyService.OnData(ZRoutedRpc.instance!.GetServerPeerID(), geoPkg);

            Assert.Equal(v2.Hash, RoadTopologyService.Current?.Hash);
            Assert.Null(RoadClutterManager.CurrentIndex);
            Assert.NotEqual(revBeforeGeo, RoadClutterApi.Revision);

            // 3. Verify KindLinkDelta client receipt also invalidates any cached clutter index & bumps revision.
            RoadTopology? clientBase = RoadTopology.Deserialize(topoOn.Bytes);
            Assert.NotNull(clientBase);
            RoadTopology? clientWithOverlay = clientBase!.WithOverlay(topoOn.SerializeOverlay()!);
            Assert.NotNull(clientWithOverlay);
            RoadTopology topoOff = topoOn.WithLinkStates(new Dictionary<string, bool> { ["bridge_toggle_1"] = false });
            ZPackage linkPkg = new(RoadTopologyService.EncodeLinkDeltaPackage(
                topoOn.Hash, topoOff.Hash, topoOff.NetworkVersion,
                new Dictionary<string, bool> { ["bridge_toggle_1"] = false }).GetArray());

            RoadTopologyService.Publish(clientWithOverlay);
            RoadClutterManager.EnsureIndex(clutterRules, WorldGenerator.instance);
            Assert.NotNull(RoadClutterManager.CurrentIndex);
            int revBeforeLink = RoadClutterApi.Revision;

            RoadTopologyService.OnData(ZRoutedRpc.instance!.GetServerPeerID(), linkPkg);

            Assert.Equal(topoOff.Hash, RoadTopologyService.Current?.Hash);
            Assert.Null(RoadClutterManager.CurrentIndex);
            Assert.NotEqual(revBeforeLink, RoadClutterApi.Revision);
        }
        finally
        {
            RoadTopologyService.Publish(null);
            RoadNetworkGenerator.Reset();
        }
    }
}
