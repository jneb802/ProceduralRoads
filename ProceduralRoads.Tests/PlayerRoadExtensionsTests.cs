using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public class PlayerRoadExtensionsTests : IDisposable
{
    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    private readonly WorldGenerator _world = new FlatWorld();
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithNetwork(server: true);

    public PlayerRoadExtensionsTests()
    {
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkCommitLog.Reset();
        PlayerRoadLedger.Reset();
        PlayerRoadSettings.Reset();
        PlayerRoadSettings.OverrideForTests = null;
        PlayerRoadSettings.WeatheredOverrideForTests = null;
        RoadExtensionApi.ClearHooksForTests();
        _scope.WithWorld(_world).WithZdos().WithZoneSystem();
        RoadNetworkGenerator.MarkLocationsReady();
        Heightmap.Registered = null;
        RoadRules.AmbientForTests = RoadRules.Plain with { GradeCap = RoadConstants.DefaultMaxRoadGrade };
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
    }

    public void Dispose()
    {
        PlayerRoadLedger.Reset();
        RoadNetworkCommitLog.Reset();
        PlayerRoadSettings.Reset();
        PlayerRoadSettings.OverrideForTests = null;
        PlayerRoadSettings.WeatheredOverrideForTests = null;
        RoadExtensionApi.ClearHooksForTests();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        _scope.Dispose();
    }

    private static Island FlatIsland(int xmin = -64, int xmax = 64)
    {
        var island = new Island
        {
            Id = 1,
            CellSize = 8,
            WorldOffset = 0,
            Min = new Vector2(xmin * 8, -512),
            Max = new Vector2(xmax * 8, 512),
            Center = new Vector2(0, 0),
        };
        for (int x = xmin; x <= xmax; x++)
            for (int z = -64; z <= 64; z++)
                island.Cells.Add(new Vector2Int(x, z));
        return island;
    }

    private int SeedBaseRoad(float z = 0f, float startX = -80f, float endX = 80f)
    {
        var plan = RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(startX, z), new(endX, z) }, RoadConstants.RoadWidth, _world, RoadRules.Plain);
        Assert.NotNull(plan);
        RoadSpatialGrid.Commit(plan!);
        RoadSpatialGrid.RecordLaid(new[] { plan! }, "Generated base", manual: false, plan!.TotalLength);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        return RoadSpatialGrid.RoadNetworkVersion;
    }

    // ---- Config defaults & binary codec ----

    [Fact]
    public void PlayerRoadSettingsDefaultsAreEnabledByDefaultAndRoundTripBinary()
    {
        PlayerRoadSettings defaults = PlayerRoadSettings.Default;
        Assert.True(defaults.Enabled);
        Assert.Equal(350f, defaults.MaxExtensionLength);
        Assert.Equal(0f, defaults.MaxChainDepthFromGenerated);
        Assert.Equal(8, defaults.MaxGuideMarks);
        Assert.Equal(0f, defaults.MaxMetersPerPlayer);
        Assert.Equal(0f, defaults.MaxMetersPerIsland);
        Assert.Equal(0, defaults.CooldownSeconds);
        Assert.False(PlayerRoadSettings.DefaultWeathered);
        Assert.False(PlayerRoadSettings.Weathered);
        Assert.True(defaults.RequireCraftingStation);
        Assert.Equal("piece_stonecutter", PlayerRoadSettings.RequiredCraftingStationPrefab);
        Assert.Equal(1.0f, defaults.CostMultiplier);
        Assert.Equal(86400, defaults.ConstructionYardExpirySeconds);
        Assert.Equal(300, defaults.PlayerUndoWindowSeconds);

        // MaxExtensionLength has no upper cap; admins can raise it arbitrarily (0 = unlimited).
        Assert.Equal(2500f, (defaults with { MaxExtensionLength = 2500f }).Sanitized().MaxExtensionLength);
        Assert.Equal(0f, (defaults with { MaxExtensionLength = 0f }).Sanitized().MaxExtensionLength);

        var custom = new PlayerRoadSettings
        {
            Enabled = true,
            MaxExtensionLength = 2500f,
            CostMultiplier = 1.5f,
            RequireCraftingStation = false,
            ConstructionYardExpirySeconds = 7200,
            PlayerUndoWindowSeconds = 120,
        };
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true)) custom.WriteTo(w);
        ms.Position = 0;
        using var r = new BinaryReader(ms);
        Assert.Equal(custom, PlayerRoadSettings.ReadFrom(r));

        // Verify policy record preserves PlayerUndoWindowSeconds across serialize/apply on clients.
        PlayerRoadSettings.OverrideForTests = new PlayerRoadSettings { Enabled = true, PlayerUndoWindowSeconds = -1 };
        byte[] disabledPolicyBytes = PlayerRoadSettings.SerializePolicyRecord();
        PlayerRoadSettings.OverrideForTests = new PlayerRoadSettings { Enabled = true, PlayerUndoWindowSeconds = 0 };
        byte[] unlimitedPolicyBytes = PlayerRoadSettings.SerializePolicyRecord();
        PlayerRoadSettings.OverrideForTests = null;
        try
        {
            _scope.AsClient();
            PlayerRoadSettings.ApplyPolicyRecord(disabledPolicyBytes);
            Assert.Equal(-1, PlayerRoadSettings.Current.PlayerUndoWindowSeconds);
            PlayerRoadSettings.ApplyPolicyRecord(unlimitedPolicyBytes);
            Assert.Equal(0, PlayerRoadSettings.Current.PlayerUndoWindowSeconds);
        }
        finally
        {
            _scope.AsServer();
            PlayerRoadSettings.Reset();
        }
    }

    [Fact]
    public void DisabledConfigRefusesPlanningAndVerificationImmediately()
    {
        PlayerRoadSettings disabled = PlayerRoadSettings.Default with { Enabled = false };
        RoadExtensionRefusal? pre = PlayerRoadPolicy.CheckPreconditions(
            disabled, PlayerRoadMode.OutwardFromRoad, new Vector2(0f, 0f), new[] { new Vector2(0f, 0f) },
            islandHasNetwork: true, islandIsStaging: false, (_, _) => true, "steam:1", 1000L);
        Assert.NotNull(pre);
        Assert.Equal(RoadExtensionRefusalCode.Disabled, pre!.Code);
    }

    // ---- Non-isolation invariant ----

    [Fact]
    public void NonIsolationRefusesUnroadedIslandsAndDetachedAnchors()
    {
        var enabled = PlayerRoadSettings.Default with { Enabled = true };

        // Island with no network is always refused in BOTH modes.
        RoadExtensionRefusal? noNetOutward = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.OutwardFromRoad, new Vector2(10f, 10f), new[] { new Vector2(10f, 10f) },
            islandHasNetwork: false, islandIsStaging: false, (_, _) => true, "steam:1", 1000L);
        Assert.Equal(RoadExtensionRefusalCode.NoNetworkOnIsland, noNetOutward?.Code);

        RoadExtensionRefusal? noNetAuto = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.AutoConnectToRoad, new Vector2(10f, 10f), new[] { new Vector2(10f, 10f) },
            islandHasNetwork: false, islandIsStaging: false, (_, _) => false, "steam:1", 1000L);
        Assert.Equal(RoadExtensionRefusalCode.NoNetworkOnIsland, noNetAuto?.Code);

        // OutwardFromRoad requires anchor within 8 m of an existing road.
        RoadExtensionRefusal? tooFar = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.OutwardFromRoad, new Vector2(50f, 50f), new[] { new Vector2(50f, 50f) },
            islandHasNetwork: true, islandIsStaging: false, (_, _) => false, "steam:1", 1000L);
        Assert.Equal(RoadExtensionRefusalCode.TooFarFromRoadAnchor, tooFar?.Code);

        // OutwardFromRoad passes when anchor snaps within 8 m.
        RoadExtensionRefusal? snapped = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.OutwardFromRoad, new Vector2(0f, 4f), new[] { new Vector2(0f, 4f) },
            islandHasNetwork: true, islandIsStaging: false, (_, r) => r >= PlayerRoadPolicy.AnchorSnapRadius, "steam:1", 1000L);
        Assert.Null(snapped);

        // AutoConnectToRoad allows starting away from the road on a roaded island,
        // but CheckPlannedRoute still refuses if neither endpoint attached to existing road.
        RoadExtensionRefusal? autoStart = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.AutoConnectToRoad, new Vector2(0f, 100f), new[] { new Vector2(0f, 100f) },
            islandHasNetwork: true, islandIsStaging: false, (_, _) => false, "steam:1", 1000L);
        Assert.Null(autoStart);

        RoadExtensionRefusal? detachedRoute = PlayerRoadPolicy.CheckPlannedRoute(
            enabled,
            new[] { new Vector2(0f, 100f), new Vector2(0f, 180f) },
            80f, Array.Empty<float>(), 0,
            (_, _) => false, _ => 50f, "steam:1", "island:1", new Vector2(0f, 100f), 1000L);
        Assert.Equal(RoadExtensionRefusalCode.CannotConnectToNetwork, detachedRoute?.Code);
    }

    // ---- Staged-island refusal ----

    [Fact]
    public void StagedIslandRefusesPreconditionsAndVerification()
    {
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        RoadExtensionRefusal? pre = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.OutwardFromRoad, new Vector2(0f, 0f), new[] { new Vector2(0f, 0f) },
            islandHasNetwork: true, islandIsStaging: true, (_, _) => true, "steam:1", 1000L);
        Assert.NotNull(pre);
        Assert.Equal(RoadExtensionRefusalCode.IslandStaging, pre!.Code);
        Assert.Contains("still being generated", pre.Message, StringComparison.OrdinalIgnoreCase);

        int ver = SeedBaseRoad();
        var req = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:1",
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 64f) },
            CoarsePath = new List<Vector2> { new(0f, 0f), new(0f, 32f), new(0f, 64f) },
        };
        var input = new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = FlatIsland(),
            IslandKey = "island:1",
            IslandHasNetwork = true,
            IslandIsStaging = true,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 1000L,
        };
        PlayerRoadVerificationResult res = PlayerRoadVerifier.VerifyCoarsePath(req, input);
        Assert.False(res.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.IslandStaging, res.Refusal?.Code);
    }

    // ---- Anti-spoiler snapshot bounding & anonymity ----

    [Fact]
    public void SnapshotIsStrictlyBoundedRateLimitedAndLeaksZeroPrefabNames()
    {
        var settings = PlayerRoadSettings.Default with { Enabled = true, MaxExtensionLength = 200f };
        float maxRadius = PlayerRoadSnapshot.MaxAllowedRadius(settings);
        Assert.Equal(328f, maxRadius); // 200 + 128

        // Oversized client request is clamped to MaxExtensionLength + 128 m.
        Assert.Equal(maxRadius, PlayerRoadSnapshot.ClampRadius(9999f, settings));

        var footprints = new[]
        {
            new RoadLocationProtection.Footprint(new Vector2(50f, 50f), 20f),    // inside box
            new RoadLocationProtection.Footprint(new Vector2(2000f, 2000f), 25f) // far outside box -> excluded
        };
        var wards = new[]
        {
            new AnonymousWardCircle(80f, 0f, 40f),   // inside
            new AnonymousWardCircle(900f, 900f, 40f) // outside
        };
        var crossings = new[]
        {
            new RoadCrossing { FromBank = new Vector2(20f, 10f), ToBank = new Vector2(36f, 10f), Width = 4f },
            new RoadCrossing { FromBank = new Vector2(1500f, 0f), ToBank = new Vector2(1520f, 0f), Width = 4f },
        };
        var stairs = new[]
        {
            new StairRun { From = new Vector2(10f, 30f), To = new Vector2(20f, 30f), Width = 4f },
        };

        PlayerRoadSnapshot snap = PlayerRoadSnapshot.Build(
            settings, networkVersion: 42, islandKey: "island:1",
            islandHasNetwork: true, islandIsStaging: false,
            center: new Vector2(0f, 0f), requestedRadius: 5000f,
            playerId: "steam:1", nowUnixUtc: 1000L,
            footprints, crossings, stairs,
            Array.Empty<SnapshotSpan>(),
            new[] { new Vector2s(1, 0), new Vector2s(40, 40) },
            wards);

        Assert.Equal(maxRadius, snap.Radius);
        Assert.Single(snap.AnonymousPoiCircles);
        Assert.Single(snap.ForeignWardCircles);
        Assert.Single(snap.ExistingCrossings);
        Assert.Single(snap.ExistingStairRuns);
        Assert.Single(snap.ForeignProtectedZones);

        // Binary round-trip preserves exact fields and contains zero prefab names or spoiler strings.
        byte[] bytes = snap.Serialize();
        string rawAscii = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("Trader", rawAscii, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Boss", rawAscii, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Hildir", rawAscii, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Eikthyr", rawAscii, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Prefab", rawAscii, StringComparison.OrdinalIgnoreCase);

        PlayerRoadSnapshot decoded = PlayerRoadSnapshot.Deserialize(bytes);
        Assert.Equal(snap.NetworkVersion, decoded.NetworkVersion);
        Assert.Equal(snap.Radius, decoded.Radius);
        Assert.Equal(snap.AnonymousPoiCircles, decoded.AnonymousPoiCircles);
        Assert.Equal(snap.ForeignWardCircles, decoded.ForeignWardCircles);
        Assert.True(decoded.BlocksPoint(new Vector2(52f, 52f), out RoadExtensionRefusalCode poiCode, out _));
        Assert.Equal(RoadExtensionRefusalCode.ProtectedLandmark, poiCode);
        Assert.True(decoded.BlocksPoint(new Vector2(85f, 0f), out RoadExtensionRefusalCode wardCode, out _));
        Assert.Equal(RoadExtensionRefusalCode.ForeignBuildOrWard, wardCode);

        // Rate limiter enforces minimum interval per peer.
        var limiter = new SnapshotRateLimiter(2.0);
        Assert.True(limiter.TryAllow(101L, 10.0));
        Assert.False(limiter.TryAllow(101L, 11.0));
        Assert.True(limiter.TryAllow(102L, 11.0)); // independent peer
        Assert.True(limiter.TryAllow(101L, 12.1));
    }

    // ---- Policy limits, per-player & per-island quotas, cooldowns, and additive save/load ----

    [Fact]
    public void PolicyLimitsQuotasCooldownsAndAdditiveLedgerRoundTripWork()
    {
        var settings = PlayerRoadSettings.Default with
        {
            Enabled = true,
            MaxExtensionLength = 200f,
            MaxChainDepthFromGenerated = 300f,
            MaxGuideMarks = 3,
            MaxMetersPerPlayer = 350f,
            MaxMetersPerIsland = 400f,
            CooldownSeconds = 180,
        };

        // Too many guide marks
        var tooMany = PlayerRoadPolicy.CheckPreconditions(
            settings, PlayerRoadMode.OutwardFromRoad, new Vector2(0f, 0f),
            new[] { new Vector2(0f, 0f), new Vector2(10, 0), new Vector2(20, 0), new Vector2(30, 0) },
            true, false, (_, _) => true, "p1", 1000L);
        Assert.Equal(RoadExtensionRefusalCode.TooManyGuideMarks, tooMany?.Code);

        // Exceeds length
        var tooLong = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(250f, 0f) }, 250f,
            Array.Empty<float>(), 0, (_, _) => true, _ => 100f, "p1", "isl:1", new Vector2(0f, 0f), 1000L);
        Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, tooLong?.Code);

        // Exceeds chain depth from generated network
        var tooDeep = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(100f, 0f) }, 100f,
            Array.Empty<float>(), 0, (_, _) => true, _ => 420f, "p1", "isl:1", new Vector2(0f, 0f), 1000L);
        Assert.Equal(RoadExtensionRefusalCode.ExceedsChainDepth, tooDeep?.Code);

        // Bridge span over world generator cap (RoadConstants.MaxBridgeSpan)
        var wideBridge = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(100f, 0f) }, 100f,
            new[] { RoadConstants.MaxBridgeSpan + 10f }, 0, (_, _) => true, _ => 50f, "p1", "isl:1", new Vector2(0f, 0f), 1000L);
        Assert.Equal(RoadExtensionRefusalCode.WaterOrBridgeLimit, wideBridge?.Code);

        // Bridges within world cap and staircases are always permitted
        var allowedStructures = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(100f, 0f) }, 100f,
            new[] { 40f }, 2, (_, _) => true, _ => 50f, "p1", "isl:1", new Vector2(0f, 0f), 1000L);
        Assert.Null(allowedStructures);

        // Record commits -> cooldown, player quota, island quota, and additive binary save/load round-trip
        var r1 = PlayerRoadLedger.RecordCommit("p1", "isl:1", new Vector2(0f, 0f), new Vector2(180f, 0f), 180f, 1, 0, 1000L);
        var r2 = PlayerRoadLedger.RecordCommit("p2", "isl:1", new Vector2(0f, 0f), new Vector2(0f, 160f), 160f, 0, 1, 1010L);
        Assert.Equal(2, PlayerRoadLedger.Count);
        Assert.Equal(180f, PlayerRoadLedger.PlayerMetersUsed("p1"));
        Assert.Equal(340f, PlayerRoadLedger.IslandMetersUsed("isl:1"));

        // Cooldown active for p1 at t=1050 (130 s remaining)
        var cd = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(50f, 0f) }, 50f,
            Array.Empty<float>(), 0, (_, _) => true, _ => 50f, "p1", "isl:1", new Vector2(0f, 0f), 1050L);
        Assert.Equal(RoadExtensionRefusalCode.CooldownActive, cd?.Code);

        // After cooldown expires (t=1200): p1 has 180 used + 180 new = 360 > 350 player cap
        var playerCap = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(180f, 0f) }, 180f,
            Array.Empty<float>(), 0, (_, _) => true, _ => 50f, "p1", "isl:2", new Vector2(0f, 0f), 1200L);
        Assert.Equal(RoadExtensionRefusalCode.QuotaPlayerExceeded, playerCap?.Code);

        // Island cap: isl:1 has 340 used + 80 new = 420 > 400 island cap (even for fresh player p3)
        var islandCap = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(80f, 0f) }, 80f,
            Array.Empty<float>(), 0, (_, _) => true, _ => 50f, "p3", "isl:1", new Vector2(0f, 0f), 1200L);
        Assert.Equal(RoadExtensionRefusalCode.QuotaIslandExceeded, islandCap?.Code);

        // Additive binary serialization round-trip
        byte[] saved = PlayerRoadLedger.Serialize();
        Assert.True(saved.Length > 0);
        PlayerRoadLedger.Reset();
        Assert.Equal(0, PlayerRoadLedger.Count);
        PlayerRoadLedger.Load(saved);
        Assert.Equal(2, PlayerRoadLedger.Count);
        Assert.True(PlayerRoadLedger.TryGet(r1.ExtensionId, out PlayerExtensionRecord loaded1));
        Assert.Equal(r1, loaded1);
        Assert.True(PlayerRoadLedger.TryGet(r2.ExtensionId, out PlayerExtensionRecord loaded2));
        Assert.Equal(r2, loaded2);
        Assert.Equal(340f, PlayerRoadLedger.IslandMetersUsed("isl:1"));
    }

    // ---- Biome / earthwork / bridge / stair cost calculation ----

    [Fact]
    public void CostCalculatorScalesByBiomeHeavyEarthworkBridgesStairsAndMultiplier()
    {
        // 100 m flat Meadows paved stone road -> 50 Stone (Hoe Pave Road: ~1 Stone / 2 m), 0 Wood.
        var meadowsSamples = new[]
        {
            new RoadCostSample(new Vector2(0, 0), 40f, 40f, Heightmap.Biome.Meadows),
            new RoadCostSample(new Vector2(100, 0), 40f, 40f, Heightmap.Biome.Meadows),
        };
        PlayerRoadCostBreakdown flatMeadows = PlayerRoadCost.Compute(meadowsSamples, Array.Empty<BridgeCostInput>(), 0, 0, 1.0f);
        Assert.Single(flatMeadows.Items);
        Assert.Equal(50, flatMeadows.Items.Single(i => i.PrefabName == "Stone").Count);
        Assert.Equal(0f, flatMeadows.HeavyEarthworkMeters);

        // 100 m pickaxe cut (-3.5 m below natural ground) charges paving stone only (0 Raise Ground fill stone).
        var cutSamples = new[]
        {
            new RoadCostSample(new Vector2(0, 0), 36.5f, 40f, Heightmap.Biome.Meadows),
            new RoadCostSample(new Vector2(100, 0), 36.5f, 40f, Heightmap.Biome.Meadows),
        };
        PlayerRoadCostBreakdown cutCost = PlayerRoadCost.Compute(cutSamples, Array.Empty<BridgeCostInput>(), 0, 0, 1.0f);
        Assert.Equal(50, cutCost.Items.Single(i => i.PrefabName == "Stone").Count);
        Assert.Equal(100f, cutCost.HeavyEarthworkMeters);

        // 100 m embankment fill (+1.3 m -> 1.0 m above 0.3 m threshold => 100 * 1.0 * 1.5 = 150 fill Stone)
        // + 10 m wood bridge (90 Wood, 0 Core Wood) + solved stair pieces (2x stone_stair=16 + 1x stone_floor_2x2=6 => 22 Stone) + extra Coins:50.
        var fillSamples = new[]
        {
            new RoadCostSample(new Vector2(0, 0), 41.3f, 40f, Heightmap.Biome.Meadows),
            new RoadCostSample(new Vector2(100, 0), 41.3f, 40f, Heightmap.Biome.Meadows),
        };
        var bridges = new[] { new BridgeCostInput(10f, Heightmap.Biome.Meadows, IsStoneOrAdvanced: false) };
        PlayerRoadCostBreakdown filledCost = PlayerRoadCost.ComputeSegments(
            new[] { fillSamples },
            bridges,
            stairCount: 1,
            stairPieceCount: 3,
            stairSpanMeters: 6f,
            costMultiplier: 1.0f,
            extraCostSpecs: new[] { "Coins:50" },
            stairPiecePrefabs: new[] { "stone_stair", "stone_stair", "stone_floor_2x2" });

        // Stone: 50 pave + 150 fill + 22 stair recipes = 222
        Assert.Equal(222, filledCost.Items.Single(i => i.PrefabName == "Stone").Count);
        // Wood: 90 wood bridge
        Assert.Equal(90, filledCost.Items.Single(i => i.PrefabName == "Wood").Count);
        Assert.DoesNotContain(filledCost.Items, i => i.PrefabName == "RoundLog");
        Assert.Equal(50, filledCost.Items.Single(i => i.PrefabName == "Coins").Count);

        // Stone bridge in Black Forest uses Stone only (zero Iron)
        var bfSamples = new[]
        {
            new RoadCostSample(new Vector2(0, 0), 40f, 40f, Heightmap.Biome.BlackForest),
            new RoadCostSample(new Vector2(20, 0), 40f, 40f, Heightmap.Biome.BlackForest),
        };
        PlayerRoadCostBreakdown stoneBridgeCost = PlayerRoadCost.Compute(
            bfSamples, new[] { new BridgeCostInput(10f, Heightmap.Biome.BlackForest, true) }, 0, 0, costMultiplier: 1.0f);
        Assert.Equal(150, stoneBridgeCost.Items.Single(i => i.PrefabName == "Stone").Count); // 10 pave + 140 stone bridge
        Assert.DoesNotContain(stoneBridgeCost.Items, i => i.PrefabName == "Iron");

        // Mistlands viaduct with 2.0x multiplier charges BlackMarble + Iron
        var mistSamples = new[]
        {
            new RoadCostSample(new Vector2(0, 0), 40f, 40f, Heightmap.Biome.Mistlands),
            new RoadCostSample(new Vector2(50, 0), 40f, 40f, Heightmap.Biome.Mistlands),
        };
        PlayerRoadCostBreakdown mistCost = PlayerRoadCost.Compute(
            mistSamples, new[] { new BridgeCostInput(10f, Heightmap.Biome.Mistlands, true) }, 0, 0, costMultiplier: 2.0f);
        // BlackMarble: (10 * 14) * 2 = 280; Iron: (10 * 1) * 2 = 20; Stone pave: (5 * 5) * 2 = 50
        Assert.Equal(280, mistCost.Items.Single(i => i.PrefabName == "BlackMarble").Count);
        Assert.Equal(20, mistCost.Items.Single(i => i.PrefabName == "Iron").Count);
        Assert.Equal(50, mistCost.Items.Single(i => i.PrefabName == "Stone").Count);
    }

    // ---- Plain-English refusal messages (no raw (x, z) coords, includes compass direction & distance) ----

    [Fact]
    public void RefusalMessagesArePlainEnglishWithCompassAndNeverLeakRawCoordinates()
    {
        Vector2 origin = new(100f, 200f);
        Vector2 targetNE = new(140f, 240f); // +40 E, +40 N -> ~55 m NE
        var coordPattern = new Regex(@"\(\s*-?\d+(?:\.\d+)?\s*,\s*-?\d+(?:\.\d+)?\s*\)");

        RoadExtensionRefusal[] samples =
        {
            RoadExtensionMessages.Disabled(),
            RoadExtensionMessages.NoNetworkOnIsland(targetNE),
            RoadExtensionMessages.IslandStaging(targetNE),
            RoadExtensionMessages.TooFarFromRoadAnchor(8f, origin, targetNE),
            RoadExtensionMessages.CannotConnectToNetwork(350f, origin, targetNE),
            RoadExtensionMessages.ExceedsMaxLength(410f, 350f, targetNE),
            RoadExtensionMessages.ExceedsChainDepth(620f, 500f, origin, targetNE),
            RoadExtensionMessages.TooSteep(origin, targetNE),
            RoadExtensionMessages.EarthworkTooDeep(origin, targetNE),
            RoadExtensionMessages.WaterOrBridgeLimit(35f, 28f, origin, targetNE),
            RoadExtensionMessages.ForeignBuildOrWard(origin, targetNE),
            RoadExtensionMessages.OwnBuildConfirmation(origin, targetNE),
            RoadExtensionMessages.ProtectedLandmark(origin, targetNE),
            RoadExtensionMessages.QuotaPlayerExceeded(1400f, 1500f, 200f),
            RoadExtensionMessages.QuotaIslandExceeded(2400f, 2500f, 200f),
            RoadExtensionMessages.CooldownActive(125),
            RoadExtensionMessages.InsufficientMaterials("80 Stone, 20 Wood"),
            RoadExtensionMessages.CraftingStationRequired(),
            RoadExtensionMessages.NetworkChanged(),
            RoadExtensionMessages.ServerBusy(),
            RoadExtensionMessages.TranslatePlannerRefusal("grade exceeds 30% at (140, 240)", targetNE, origin),
            RoadExtensionMessages.TranslatePlannerRefusal("earthwork cut exceeds 8 m at (140, 240)", targetNE, origin),
            RoadExtensionMessages.TranslatePlannerRefusal("blocked by protected POI location footprint", targetNE, origin),
        };

        foreach (RoadExtensionRefusal r in samples)
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Message));
            Assert.DoesNotMatch(coordPattern, r.Message);
        }

        // Verify compass direction and rounded distance for directional refusals.
        RoadExtensionRefusal steep = RoadExtensionMessages.TooSteep(origin, targetNE);
        Assert.Equal("NE", steep.CompassDirection);
        Assert.Equal(55f, steep.DistanceMeters);
        Assert.Equal(targetNE, steep.RefusalPoint);
        Assert.Contains("55 m NE", steep.Message);
        Assert.Contains("red beam", steep.Message, StringComparison.OrdinalIgnoreCase);

        RoadExtensionMessages.CompassFrom(new Vector2(0f, 0f), new Vector2(0f, -100f), out float sDist, out string sDir);
        Assert.Equal("S", sDir);
        Assert.Equal(100f, sDist);
    }

    // ---- Bounded server verification (accepts valid path, rejects forged/blocked path, computes authoritative cost) ----

    [Fact]
    public void BoundedServerVerifierAcceptsValidPathAndCommitsAtomicallyWithoutHoldsTheWorld()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();

        // Build a valid 64 m spur from (0, 0) on the existing road straight north to (0, 64).
        var coarse = new List<Vector2>();
        for (float z = 0f; z <= 64f; z += 8f) coarse.Add(new Vector2(0f, z));

        var req = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:builder1",
            PeerId = 42L,
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 64f) },
            CoarsePath = coarse,
        };

        // Round-trip request serialization
        PlayerRoadCommitRequest decodedReq = PlayerRoadCommitRequest.Deserialize(req.Serialize(), req.PlayerId, req.PeerId);
        Assert.Equal(req.CoarsePath.Count, decodedReq.CoarsePath.Count);

        var input = new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = island,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 2000L,
        };

        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        PlayerRoadVerificationResult result = PlayerRoadVerifier.VerifyCoarsePath(decodedReq, input);
        Assert.False(RoadLifecycleManager.HoldsTheWorld); // NEVER freezes the world!
        Assert.True(result.Accepted, result.Refusal?.Message);
        Assert.NotNull(result.Plan);
        Assert.NotNull(result.Cost);
        Assert.True(result.LengthMeters > 40f && result.LengthMeters < 90f);
        Assert.Contains(result.Cost!.Items, i => i.PrefabName == "Stone" && i.Count > 0);

        // Commit atomically without HoldsTheWorld
        bool committed = PlayerRoadVerifier.CommitVerifiedPlan(
            result, req.PlayerId, input.IslandKey, 2000L, RoadRules.Plain,
            out PlayerExtensionRecord? record, out RoadExtensionRefusal? commitRefusal, out HashSet<Vector2s> affectedZones);

        Assert.True(committed, commitRefusal?.Message);
        Assert.NotNull(record);
        Assert.NotEqual(ver, RoadSpatialGrid.RoadNetworkVersion);
        Assert.True(affectedZones.Count > 0);
        Assert.True(RoadSpatialGrid.TryGetRoadHeightWithin(new Vector2(0f, 48f), 4f, out _));
        Assert.Equal(1, PlayerRoadLedger.Count);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
    }

    [Fact]
    public void BoundedServerVerifierRejectsForgedBlockedAndOverCapPaths()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();

        PlayerRoadVerificationInput MakeInput(List<AnonymousWardCircle>? wards = null) => new()
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = island,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            ForeignWards = wards ?? new List<AnonymousWardCircle>(),
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 2000L,
        };

        // 1. Forged teleport step (> MaxCoarseStepMeters)
        var forgedStep = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:cheater",
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 200f) },
            CoarsePath = new List<Vector2> { new(0f, 0f), new(0f, 200f) },
        };
        PlayerRoadVerificationResult r1 = PlayerRoadVerifier.VerifyCoarsePath(forgedStep, MakeInput());
        Assert.False(r1.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.PathVerificationFailed, r1.Refusal?.Code);

        // 2. Blocked by foreign ward
        var wardedPath = new List<Vector2>();
        for (float z = 0f; z <= 64f; z += 8f) wardedPath.Add(new Vector2(0f, z));
        var wardReq = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:p1",
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 64f) },
            CoarsePath = wardedPath,
        };
        PlayerRoadVerificationResult r2 = PlayerRoadVerifier.VerifyCoarsePath(wardReq, MakeInput(new List<AnonymousWardCircle> { new(0f, 32f, 20f) }));
        Assert.False(r2.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.ForeignBuildOrWard, r2.Refusal?.Code);

        // 3. Blocked by server POI footprint
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 36f), 12f) });
        PlayerRoadVerificationResult r3 = PlayerRoadVerifier.VerifyCoarsePath(wardReq, MakeInput());
        Assert.False(r3.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.ProtectedLandmark, r3.Refusal?.Code);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());

        // 4. Stale network version rejected
        var staleReq = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:p1",
            NetworkVersion = ver + 999,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 64f) },
            CoarsePath = wardedPath,
        };
        PlayerRoadVerificationResult r4 = PlayerRoadVerifier.VerifyCoarsePath(staleReq, MakeInput());
        Assert.False(r4.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.NetworkChanged, r4.Refusal?.Code);

        // 5. Bounded queue capacity (MaxPendingCommits = 4)
        var queue = new PlayerRoadVerificationQueue();
        Assert.Equal(4, PlayerRoadVerifier.MaxPendingCommits);
        int completed = 0;
        bool queued1 = queue.TryEnqueue(wardReq, MakeInput(), _ => completed++);
        Assert.True(queued1);
        queue.Reset();
        Assert.Equal(0, queue.Count);
    }

    // ---- RoadExtensionApi v1 flat-scalar reflection contract ----

    [Fact]
    public void RoadExtensionApiEnforcesFlatScalarReflectionContractAndHooks()
    {
        Type api = typeof(RoadExtensionApi);
        Assert.Equal(1, RoadExtensionApi.ApiVersion);

        // Zero overloaded public methods
        MethodInfo[] publicMethods = api.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName).ToArray();
        var duplicateNames = publicMethods.GroupBy(m => m.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(duplicateNames);

        // Every public method/property uses ONLY BCL primitives, string, IList<string>, or Func<primitives/string> (zero custom public types)
        static bool IsFlatType(Type t)
        {
            if (t.IsByRef) t = t.GetElementType()!;
            if (t.IsPrimitive || t == typeof(string) || t == typeof(void)) return true;
            if (t.IsArray) return IsFlatType(t.GetElementType()!);
            if (t.IsGenericType && (t.Namespace == "System" || t.Namespace == "System.Collections.Generic"))
                return t.GetGenericArguments().All(IsFlatType);
            return false;
        }

        foreach (MethodInfo m in publicMethods)
        {
            Assert.True(IsFlatType(m.ReturnType), $"RoadExtensionApi.{m.Name} return type {m.ReturnType} is not flat-scalar");
            foreach (ParameterInfo p in m.GetParameters())
                Assert.True(IsFlatType(p.ParameterType), $"RoadExtensionApi.{m.Name} parameter {p.Name} ({p.ParameterType}) is not flat-scalar");
        }
        foreach (PropertyInfo prop in api.GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Assert.True(IsFlatType(prop.PropertyType), $"RoadExtensionApi.{prop.Name} property type {prop.PropertyType} is not flat-scalar");

        // Verify Delegate.CreateDelegate works for key flat methods
        var getIdsDelegate = (Func<IList<string>>)Delegate.CreateDelegate(typeof(Func<IList<string>>), api.GetMethod(nameof(RoadExtensionApi.GetExtensionIds))!);
        Assert.Empty(getIdsDelegate());

        // Verify TryGetLimits, TryGetPlayerUsage, Record + TryGetExtension, Authorizer & ExtraCostProvider hooks
        PlayerRoadSettings.OverrideForTests = PlayerRoadSettings.Default with { Enabled = true, MaxExtensionLength = 300f, CooldownSeconds = 180 };
        Assert.True(RoadExtensionApi.Enabled);
        Assert.True(RoadExtensionApi.TryGetLimits(
            out float maxLen, out float chainCap, out int maxMarks, out float maxPlayer, out float maxIsland,
            out int cd, out float costMult));
        Assert.Equal(300f, maxLen);
        Assert.Equal(0f, chainCap);
        Assert.Equal(8, maxMarks);
        Assert.Equal(0f, maxPlayer);
        Assert.Equal(0f, maxIsland);
        Assert.Equal(180, cd);
        Assert.Equal(1.0f, costMult);

        var rec = PlayerRoadLedger.RecordCommit("steam:77", "island:1", new Vector2(1, 2), new Vector2(30, 40), 48.5f, 1, 2, 1700000000L);
        Assert.Single(RoadExtensionApi.GetExtensionIds());
        Assert.True(RoadExtensionApi.TryGetExtension(rec.ExtensionId,
            out string creator, out float sx, out float sz, out float ex, out float ez,
            out float lenM, out int bCnt, out int sCnt, out long ts));
        Assert.Equal("steam:77", creator);
        Assert.Equal(1f, sx);
        Assert.Equal(2f, sz);
        Assert.Equal(30f, ex);
        Assert.Equal(40f, ez);
        Assert.Equal(48.5f, lenM);
        Assert.Equal(1, bCnt);
        Assert.Equal(2, sCnt);
        Assert.Equal(1700000000L, ts);

        // Authorizer & ExtraCostProvider registration & evaluation
        Assert.True(RoadExtensionApi.RegisterAuthorizer("praetoris.test",
            (pid, _, _, _, _, len, _, _) => len > 100f ? "Requires Swamp Road Charter." : null));
        Assert.Null(RoadExtensionApi.EvaluateAuthorizers("p1", new Vector2(0f, 0f), new Vector2(50, 0), 50f, 0, 0));
        Assert.Equal("Requires Swamp Road Charter.", RoadExtensionApi.EvaluateAuthorizers("p1", new Vector2(0f, 0f), new Vector2(150, 0), 150f, 0, 0));
        Assert.True(RoadExtensionApi.UnregisterAuthorizer("praetoris.test"));
        Assert.Null(RoadExtensionApi.EvaluateAuthorizers("p1", new Vector2(0f, 0f), new Vector2(150, 0), 150f, 0, 0));

        // Authorizer exception must fail closed (refuse rather than allow).
        Assert.True(RoadExtensionApi.RegisterAuthorizer("praetoris.throwing",
            (_, _, _, _, _, _, _, _) => throw new InvalidOperationException("boom")));
        string? failedClosed = RoadExtensionApi.EvaluateAuthorizers("p1", new Vector2(0f, 0f), new Vector2(50, 0), 50f, 0, 0);
        Assert.NotNull(failedClosed);
        Assert.True(RoadExtensionApi.UnregisterAuthorizer("praetoris.throwing"));

        Assert.True(RoadExtensionApi.RegisterExtraCostProvider("praetoris.test",
            (_, _, _, _, _, _, _, _) => "Coins:75"));
        Assert.Equal(new[] { "Coins:75" }, RoadExtensionApi.EvaluateExtraCostProviders("p1", new Vector2(0f, 0f), new Vector2(50, 0), 50f, 0, 0));
        Assert.True(RoadExtensionApi.UnregisterExtraCostProvider("praetoris.test"));
        Assert.Empty(RoadExtensionApi.EvaluateExtraCostProviders("p1", new Vector2(0f, 0f), new Vector2(50, 0), 50f, 0, 0));
    }

    // ---- Client keep-out parity: A* routes around anonymous POI & foreign ward circles ----

    [Fact]
    public void ClientPlannerRoutesAroundAnonymousPoiAndForeignWardCirclesAndPassesServerVerification()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();
        var marks = new List<Vector2> { new(0f, 0f), new(0f, 80f) };

        // Simulate a remote client where ZoneSystem has no location list (Source installed but unprepared).
        Func<IEnumerable<RoadLocationProtection.Footprint>?>? prevSource = RoadLocationProtection.Source;
        RoadLocationProtection.Source = () => null;
        RoadLocationProtection.Reset();
        Assert.True(RoadLocationProtection.InstalledButUnprepared);

        try
        {
            // 1. Anonymous POI keep-out circle sitting directly on the straight line at (0, 40) with 18 m clearance radius.
            var poiCenter = new Vector2(0f, 40f);
            const float poiClearanceRadius = 18f;
            var poiSnap = new PlayerRoadSnapshot
            {
                NetworkVersion = ver,
                IslandKey = PlayerRoadLedger.IslandKeyOf(island),
                IslandHasNetwork = true,
                IslandIsStaging = false,
                Center = new Vector2(0f, 0f),
                Radius = 400f,
                Policy = enabled,
                RemainingPlayerMeters = 1500f,
                RemainingIslandMeters = 2500f,
                AnonymousPoiCircles = new List<AnonymousPoiCircle> { new(poiCenter.x, poiCenter.y, poiClearanceRadius) },
            };

            PlayerRoadClientPlanner.ClientPlanOutcome poiOutcome = PlayerRoadClientPlanner.RunClientPlan(
                _world, RoadRules.Plain, poiSnap, island, marks, PlayerRoadMode.OutwardFromRoad,
                ver, "steam:client1", 2000L, System.Threading.CancellationToken.None);

            Assert.True(poiOutcome.Success, poiOutcome.Refusal?.Message);
            Assert.True(poiOutcome.CoarsePath.Count >= 3);
            // Must actively detour laterally around the POI instead of walking straight along x = 0.
            Assert.Contains(poiOutcome.CoarsePath, pt => Mathf.Abs(pt.x) >= 12f);
            for (int i = 1; i < poiOutcome.CoarsePath.Count; i++)
                Assert.False(poiSnap.BlocksSegment(poiOutcome.CoarsePath[i - 1], poiOutcome.CoarsePath[i], out _, out _));

            // 2. Foreign ward keep-out circle sitting directly on the straight line at (0, 40) with 20 m radius.
            var wardCenter = new Vector2(0f, 40f);
            const float wardRadius = 20f;
            var wardSnap = new PlayerRoadSnapshot
            {
                NetworkVersion = ver,
                IslandKey = PlayerRoadLedger.IslandKeyOf(island),
                IslandHasNetwork = true,
                IslandIsStaging = false,
                Center = new Vector2(0f, 0f),
                Radius = 400f,
                Policy = enabled,
                RemainingPlayerMeters = 1500f,
                RemainingIslandMeters = 2500f,
                ForeignWardCircles = new List<AnonymousWardCircle> { new(wardCenter.x, wardCenter.y, wardRadius) },
            };

            PlayerRoadClientPlanner.ClientPlanOutcome wardOutcome = PlayerRoadClientPlanner.RunClientPlan(
                _world, RoadRules.Plain, wardSnap, island, marks, PlayerRoadMode.OutwardFromRoad,
                ver, "steam:client1", 2000L, System.Threading.CancellationToken.None);

            Assert.True(wardOutcome.Success, wardOutcome.Refusal?.Message);
            Assert.Contains(wardOutcome.CoarsePath, pt => Mathf.Abs(pt.x) >= 14f);
            for (int i = 1; i < wardOutcome.CoarsePath.Count; i++)
                Assert.False(wardSnap.BlocksSegment(wardOutcome.CoarsePath[i - 1], wardOutcome.CoarsePath[i], out _, out _));

            // Server verifier must accept the client's detour coarse path against the same foreign ward!
            RoadLocationProtection.Source = prevSource;
            RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
            var verifyReq = new PlayerRoadCommitRequest
            {
                PlayerId = "steam:client1",
                NetworkVersion = ver,
                Mode = PlayerRoadMode.OutwardFromRoad,
                AnchorPoint = marks[0],
                GuideMarks = marks,
                CoarsePath = wardOutcome.CoarsePath,
            };
            var verifyInput = new PlayerRoadVerificationInput
            {
                World = _world,
                Rules = RoadRules.Plain,
                Settings = enabled,
                Island = island,
                IslandKey = PlayerRoadLedger.IslandKeyOf(island),
                IslandHasNetwork = true,
                IslandIsStaging = false,
                ForeignWards = new List<AnonymousWardCircle> { new(wardCenter.x, wardCenter.y, wardRadius) },
                ExpectedNetworkVersion = ver,
                NowUnixUtc = 2000L,
            };
            PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(verifyReq, verifyInput);
            Assert.True(verified.Accepted, verified.Refusal?.Message);
        }
        finally
        {
            RoadLocationProtection.Source = prevSource;
            RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        }
    }

    // ---- Client planning respects snapshot existing crossings, stairs, walk-ons & cleans up cleanly ----

    [Fact]
    public void ClientPlannerRespectsExistingCrossingsStairsWalkOnsAndLeavesZeroOverlayBleed()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();
        var marks = new List<Vector2> { new(0f, 0f), new(0f, 80f) };

        PlayerRoadSnapshot MakeSnap(
            List<SnapshotSpan>? crossings = null,
            List<SnapshotSpan>? stairs = null,
            List<SnapshotSpan>? walkOns = null) => new()
        {
            NetworkVersion = ver,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = 400f,
            Policy = enabled,
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
            ExistingCrossings = crossings ?? new List<SnapshotSpan>(),
            ExistingStairRuns = stairs ?? new List<SnapshotSpan>(),
            ExistingWalkOns = walkOns ?? new List<SnapshotSpan>(),
        };

        // 1. Existing un-synced crossing span directly across (0, 40): client A* must detour around its interior cells.
        var crossingSpan = new SnapshotSpan(-24f, 40f, 24f, 40f, 6f);
        PlayerRoadClientPlanner.ClientPlanOutcome crossOutcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, MakeSnap(crossings: new List<SnapshotSpan> { crossingSpan }),
            island, marks, PlayerRoadMode.OutwardFromRoad, ver, "steam:c1", 2000L, System.Threading.CancellationToken.None);

        Assert.True(crossOutcome.Success, crossOutcome.Refusal?.Message);
        Assert.Contains(crossOutcome.CoarsePath, pt => Mathf.Abs(pt.x) >= 16f);

        // Verify SnapToExistingCrossings snaps & marks Shared=true while preserving detected Kind/Style inside the scope.
        using (RoadNetworkGenerator.UseCrossingOverlay(new[] { crossingSpan }))
        {
            var candidate = RoadCrossing.Between(new Vector2(-23f, 40f), new Vector2(23f, 40f), 26f, new Vector2(0f, 40f), 10f, CrossingKind.Bridge);
            RoadNetworkGenerator.SnapToExistingCrossings(new[] { candidate }, RoadRules.Plain);
            Assert.True(candidate.Shared);
            Assert.Equal(CrossingKind.Bridge, candidate.Kind);
            Assert.Equal(26f, candidate.RiverbedHeight);
            Assert.Equal(new Vector2(-24f, 40f), candidate.FromBank);
            Assert.Equal(new Vector2(24f, 40f), candidate.ToBank);
            Assert.Single(RoadNetworkGenerator.CrossingsSnapshot());
        }
        // After dispose: zero bleed in CrossingRegistry / CrossingsSnapshot / DvergrViaduct.Standing.
        Assert.Empty(RoadNetworkGenerator.CrossingsSnapshot());
        Assert.False(DvergrViaduct.Standing(0, 5));

        // 2. Existing un-synced staircase span directly across (0, 40): client A* must detour around it.
        var stairSpan = new SnapshotSpan(-24f, 40f, 24f, 40f, 4f);
        PlayerRoadClientPlanner.ClientPlanOutcome stairOutcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, MakeSnap(stairs: new List<SnapshotSpan> { stairSpan }),
            island, marks, PlayerRoadMode.OutwardFromRoad, ver, "steam:c1", 2000L, System.Threading.CancellationToken.None);

        Assert.True(stairOutcome.Success, stairOutcome.Refusal?.Message);
        Assert.Contains(stairOutcome.CoarsePath, pt => Mathf.Abs(pt.x) >= 16f);

        // Verify StairStructures overlay is visible inside scope and completely gone after disposal (even on exception).
        Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using IDisposable scope = StairStructures.UsePlanningOverlay(new[] { stairSpan });
            Assert.True(StairStructures.Standing(0, 5));
            Assert.Single(StairStructures.Runs);
            Assert.NotNull(StairStructures.Between(new Vector2(-24f, 40f), new Vector2(24f, 40f), 1f));
            throw new InvalidOperationException("simulated failure");
        }));
        Assert.False(StairStructures.Standing(0, 5));
        Assert.Empty(StairStructures.Runs);
        Assert.Null(StairStructures.Between(new Vector2(-24f, 40f), new Vector2(24f, 40f), 1f));

        // 3. Existing un-synced walk-on corridor: visible to WalkOn.FromNear / AnyNear / All inside scope, zero bleed after.
        var walkSpan = new SnapshotSpan(12f, 20f, 12f, 36f, 4f);
        using (WalkOn.UsePlanningOverlay(new[] { walkSpan }))
        {
            Assert.True(WalkOn.FromNear(new Vector2(12f, 20f), 2f));
            Assert.True(WalkOn.AnyNear(new Vector3(12f, 40f, 28f), 4f));
            Assert.Single(WalkOn.All);
        }
        Assert.False(WalkOn.FromNear(new Vector2(12f, 20f), 2f));
        Assert.False(WalkOn.AnyNear(new Vector3(12f, 40f, 28f), 4f));
        Assert.Empty(WalkOn.All);

        // 4. Subsequent planning call with empty snapshot must route straight along x ~= 0 (proving zero bleed).
        PlayerRoadClientPlanner.ClientPlanOutcome cleanOutcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, MakeSnap(), island, marks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:c1", 2000L, System.Threading.CancellationToken.None);

        Assert.True(cleanOutcome.Success, cleanOutcome.Refusal?.Message);
        Assert.All(cleanOutcome.CoarsePath, pt => Assert.True(Mathf.Abs(pt.x) <= 4f, $"Unexpected detour point {pt}"));
    }

    // ---- Staircase preview dots trace fine walking geometry (including switchbacks) ----

    [Fact]
    public void StairPreviewDotsTraceFineSwitchbackPiecesAndFallbackWhenUnpopulated()
    {
        // Build a switchback StairPlan: climbs East to x=12, turns on a landing at (14, 6), returns West to x=2.
        // Include twin-lane 4 m pairs, a Support piece (must be ignored), and a Sunk stair (must be ignored).
        var plan = new StairPlan();
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(0f, 40f, -1f), Sunk = true });
        // Flight 1 East (paired 4 m lanes at z = -1 and z = +1 -> centreline z = 0)
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(2f, 40f, -1f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(2f, 40f, 1f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Support, Prefab = "stone_pillar", Position = new Vector3(2f, 36f, 0f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(6f, 42f, -1f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(6f, 42f, 1f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(10f, 44f, -1f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(10f, 44f, 1f) });
        // Switchback turn landing off to the side at (14, z=6)
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Prefab = "stone_floor_2x2", Position = new Vector3(14f, 45f, 6f) });
        // Flight 2 returning West along z = 8
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(8f, 47f, 8f) });
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(2f, 49f, 8f) });

        var switchbackSpan = new RoadStairSpan
        {
            FromPoint = new Vector2(0f, 0f),
            ToPoint = new Vector2(0f, 8f),
            FromHeight = 40f,
            ToHeight = 50f,
            Plan = plan,
        };

        List<PreviewDot> fineDots = PlayerRoadClientPlanner.BuildPreviewDots(
            new List<RoadSpatialGrid.PlannedPath>(),
            new List<RoadCrossing>(),
            new List<RoadStairSpan> { switchbackSpan },
            _world,
            RoadRules.Plain);

        Assert.NotEmpty(fineDots);
        Assert.All(fineDots, d => Assert.Equal(PreviewDotKind.Stair, d.Kind));
        // Straight line FromPoint->ToPoint stays at x == 0, whereas fine stair dots trace the switchback out to x == 14!
        Assert.Contains(fineDots, d => d.Position.x >= 13.5f && Mathf.Abs(d.Position.z - 6f) <= 0.5f);
        // Twin-lane row at (2, +/-1) should be centred onto z == 0!
        Assert.Contains(fineDots, d => Mathf.Abs(d.Position.x - 2f) <= 0.1f && Mathf.Abs(d.Position.z) <= 0.1f);
        // Support pillar at y=36 must never produce a dot down near y=36..38!
        Assert.DoesNotContain(fineDots, d => d.Position.y < 40f);

        // Fallback when Plan.Pieces is empty: produces straight FromPoint -> ToPoint dots.
        var emptySpan = new RoadStairSpan
        {
            FromPoint = new Vector2(0f, 0f),
            ToPoint = new Vector2(0f, 12f),
            FromHeight = 40f,
            ToHeight = 46f,
            Plan = new StairPlan(),
        };
        List<PreviewDot> fallbackDots = PlayerRoadClientPlanner.BuildPreviewDots(
            new List<RoadSpatialGrid.PlannedPath>(),
            new List<RoadCrossing>(),
            new List<RoadStairSpan> { emptySpan },
            _world,
            RoadRules.Plain);
        Assert.True(fallbackDots.Count >= 3);
        Assert.All(fallbackDots, d => Assert.True(Mathf.Abs(d.Position.x) <= 0.01f));
    }

    // ---- Live Tether + Pin Checkpoints (EQ /find + Factorio rail chaining) ----

    [Fact]
    public void LiveTetherConnectsFromNearestRoadAndContinuesPastPinnedCheckpoints()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = 400f,
            Policy = enabled,
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
        };

        // 1. 0 pinned checkpoints (pure live tether): connects Nearest Road -> Player, all dots tagged IsLiveTail.
        var liveOnly = new List<Vector2> { new(0f, 50f) };
        PlayerRoadClientPlanner.ClientPlanOutcome liveOutcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, liveOnly, PlayerRoadMode.AutoConnectToRoad,
            ver, "steam:live1", 2000L, System.Threading.CancellationToken.None, pinnedCount: 0);

        Assert.True(liveOutcome.Success, liveOutcome.Refusal?.Message);
        Assert.True(liveOutcome.HasLiveTail);
        Assert.NotEmpty(liveOutcome.Dots);
        Assert.All(liveOutcome.Dots, d => Assert.True(d.IsLiveTail));
        // Oriented from existing road (z ~= 0) -> live player tip (z ~= 50).
        Assert.True(Mathf.Abs(liveOutcome.CoarsePath[0].y) <= PlayerRoadPolicy.AnchorSnapRadius);
        Assert.True(Vector2.Distance(liveOutcome.CoarsePath[liveOutcome.CoarsePath.Count - 1], new Vector2(0f, 50f)) <= 8f);

        // 2. 1 pinned checkpoint at (0, 50) + live tail walking outward to (30, 90):
        // routes Nearest Road -> Pin1(0, 50) -> LiveTip(30, 90), with pinned dots steady and tail dots tagged IsLiveTail!
        var pinnedPlusTail = new List<Vector2> { new(0f, 50f), new(30f, 90f) };
        PlayerRoadClientPlanner.ClientPlanOutcome chainOutcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, pinnedPlusTail, PlayerRoadMode.AutoConnectToRoad,
            ver, "steam:live1", 2000L, System.Threading.CancellationToken.None, pinnedCount: 1);

        Assert.True(chainOutcome.Success, chainOutcome.Refusal?.Message);
        Assert.True(chainOutcome.HasLiveTail);
        Assert.Contains(chainOutcome.Dots, d => !d.IsLiveTail);
        Assert.Contains(chainOutcome.Dots, d => d.IsLiveTail);
        Assert.True(chainOutcome.PinnedLengthMeters > 20f && chainOutcome.PinnedLengthMeters < chainOutcome.LengthMeters);
        Assert.True(Mathf.Abs(chainOutcome.CoarsePath[0].y) <= PlayerRoadPolicy.AnchorSnapRadius);
        Assert.True(Vector2.Distance(chainOutcome.CoarsePath[chainOutcome.CoarsePath.Count - 1], new Vector2(30f, 90f)) <= 8f);

        // 3. Server verifier accepts the chained live-tether CoarsePath directly.
        var verifyReq = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:live1",
            PeerId = 1L,
            NetworkVersion = ver,
            Mode = PlayerRoadMode.AutoConnectToRoad,
            AnchorPoint = pinnedPlusTail[0],
            GuideMarks = pinnedPlusTail,
            CoarsePath = chainOutcome.CoarsePath,
        };
        var verifyInput = new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = island,
            IslandKey = snap.IslandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 2000L,
        };
        PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(verifyReq, verifyInput);
        Assert.True(verified.Accepted, verified.Refusal?.Message);
    }

    // ---- Nearby hints & connecting to a newly appended player road ----

    [Fact]
    public void NearbyHintsAndAutoConnectJoinNewlyAppendedPlayerRoadImmediately()
    {
        // Build a large synthetic target list with 2,500 distant points + 5 nearby points on a newly appended spur.
        var distantTargets = new List<Vector2>(2505);
        for (int i = 0; i < 2500; i++)
            distantTargets.Add(new Vector2(-2000f + (i % 50) * 12f, -2000f + (i / 50) * 12f));
        Vector2 newSpurTip = new(0f, 120f);
        distantTargets.Add(new Vector2(0f, 100f));
        distantTargets.Add(new Vector2(0f, 110f));
        distantTargets.Add(newSpurTip);

        Vector2 querySpot = new(-36f, 120f);
        List<Vector2> hints = PlayerRoadClientPlanner.BuildNearbyHints(querySpot, distantTargets, reach: 350f);
        Assert.NotEmpty(hints);
        Assert.True(hints.Count <= 192);
        // Closest hint must be the newly appended spur tip, NOT strided over by distant points.
        Assert.True(Vector2.Distance(hints[0], newSpurTip) <= 12f, $"Expected nearest hint near {newSpurTip}, got {hints[0]}");

        // End-to-end: seed a base road at z = 0, append a new player spur north to (0, 80), then AutoConnect from (-36, 80).
        int baseVer = SeedBaseRoad(z: 0f, startX: -200f, endX: 200f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();
        var spurCoarse = new List<Vector2>();
        for (float z = 0f; z <= 80f; z += 8f) spurCoarse.Add(new Vector2(0f, z));
        var spurReq = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:p1",
            PeerId = 1L,
            NetworkVersion = baseVer,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 80f) },
            CoarsePath = spurCoarse,
        };
        var verifyInput = new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = island,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            ExpectedNetworkVersion = baseVer,
            NowUnixUtc = 1000L,
        };
        PlayerRoadVerificationResult verifiedSpur = PlayerRoadVerifier.VerifyCoarsePath(spurReq, verifyInput);
        Assert.True(verifiedSpur.Accepted, verifiedSpur.Refusal?.Message);
        Assert.True(PlayerRoadVerifier.CommitVerifiedPlan(
            verifiedSpur, "steam:p1", verifyInput.IslandKey, 1000L, RoadRules.Plain,
            out _, out RoadExtensionRefusal? commitRef, out _), commitRef?.Message);

        int newVer = RoadSpatialGrid.RoadNetworkVersion;
        Assert.NotEqual(baseVer, newVer);

        // Now stand 36 m west of the newly appended spur tip at (-36, 80) — 80 m away from the old z=0 road.
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = newVer,
            IslandKey = verifyInput.IslandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(-36f, 80f),
            Radius = 400f,
            Policy = enabled,
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
        };
        PlayerRoadClientPlanner.ForgetLearned();
        PlayerRoadClientPlanner.ClientPlanOutcome outcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, new List<Vector2> { new(-36f, 80f) },
            PlayerRoadMode.AutoConnectToRoad, newVer, "steam:p1", 1500L, System.Threading.CancellationToken.None, pinnedCount: 0);

        Assert.True(outcome.Success, outcome.Refusal?.Message);
        // Must join onto the newly appended north spur (z >= 55) rather than trekking 80 m south to z = 0!
        Assert.True(outcome.CoarsePath[0].y >= 55f, $"Expected join onto new spur near z=80, got start {outcome.CoarsePath[0]}");
        Assert.True(outcome.LengthMeters < 65f, $"Expected short ~36 m connection, got {outcome.LengthMeters:F1} m");
    }

    // ---- Short 2-point & 3-point player roads do not trigger PlanStop.NothingBetween ----

    [Fact]
    public void ShortTwoAndThreePointPlayerRoadsDoNotTriggerNothingBetween()
    {
        // Directly verify EnsureMinPlanningPoints subdivides short 2-point and 3-point polylines so
        // TrimPathToRadii preserves them without changing core world-generation trimming semantics.
        var trim = typeof(RoadNetworkGenerator).GetMethod("TrimPathToRadii", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(trim);
        List<Vector2> twoPt = PlayerRoadVerifier.EnsureMinPlanningPoints(new List<Vector2> { new(0f, 0f), new(12f, 0f) });
        Assert.Equal(4, twoPt.Count);
        var trimmedTwo = (List<Vector2>?)trim!.Invoke(null, new object[] { twoPt, twoPt[0], 0f, twoPt[twoPt.Count - 1], 0f });
        Assert.NotNull(trimmedTwo);
        Assert.Equal(4, trimmedTwo!.Count);

        List<Vector2> threePt = PlayerRoadVerifier.EnsureMinPlanningPoints(new List<Vector2> { new(0f, 0f), new(10f, 0f), new(20f, 0f) });
        Assert.Equal(5, threePt.Count);
        var trimmedThree = (List<Vector2>?)trim.Invoke(null, new object[] { threePt, threePt[0], 0f, threePt[threePt.Count - 1], 0f });
        Assert.NotNull(trimmedThree);
        Assert.Equal(5, trimmedThree!.Count);

        // End-to-end client planner + server verifier on a short ~14 m AutoConnect spur (2-3 coarse points).
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 14f),
            Radius = 400f,
            Policy = enabled,
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
        };

        PlayerRoadClientPlanner.ForgetLearned();
        PlayerRoadClientPlanner.ClientPlanOutcome shortOutcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, new List<Vector2> { new(0f, 14f) },
            PlayerRoadMode.AutoConnectToRoad, ver, "steam:short1", 2000L, System.Threading.CancellationToken.None, pinnedCount: 0);

        Assert.True(shortOutcome.Success, shortOutcome.Refusal?.Message);
        Assert.True(shortOutcome.CoarsePath.Count >= 4);
        Assert.True(shortOutcome.LengthMeters >= 8f && shortOutcome.LengthMeters <= 30f);

        var verifyInput = new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = island,
            IslandKey = snap.IslandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 2000L,
        };

        var shortReq = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:short1",
            PeerId = 1L,
            NetworkVersion = ver,
            Mode = PlayerRoadMode.AutoConnectToRoad,
            AnchorPoint = new Vector2(0f, 14f),
            GuideMarks = new List<Vector2> { new(0f, 14f) },
            CoarsePath = shortOutcome.CoarsePath,
        };
        PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(shortReq, verifyInput);
        Assert.True(verified.Accepted, verified.Refusal?.Message);

        // Also verify a raw 2-point coarse payload from a client passes server verification cleanly.
        var rawTwoPtReq = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:short2",
            PeerId = 2L,
            NetworkVersion = ver,
            Mode = PlayerRoadMode.AutoConnectToRoad,
            AnchorPoint = new Vector2(0f, 14f),
            GuideMarks = new List<Vector2> { new(0f, 14f) },
            CoarsePath = new List<Vector2> { new(0f, 0f), new(0f, 14f) },
        };
        PlayerRoadVerificationResult verifiedRaw = PlayerRoadVerifier.VerifyCoarsePath(rawTwoPtReq, verifyInput);
        Assert.True(verifiedRaw.Accepted, verifiedRaw.Refusal?.Message);
    }

    // ---- Self-healing detour retry & learned bad-spot cache ----

    /// <summary>A flat top 40 m over the plain, sheer all round: no road reaches it.</summary>
    private sealed class RingCliffWorld : WorldGenerator
    {
        public static readonly Vector2 Top = new(0f, 120f);
        public override float GetHeight(float wx, float wy) => (new Vector2(wx, wy) - Top).magnitude < 30f ? 80f : 40f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 7;
    }

    private sealed class MidRouteSpikeWorld : WorldGenerator
    {
        // Flat 40 m meadows everywhere EXCEPT a razor-narrow ridge at x in [-3.5, 3.5], z in [32.9, 35.1].
        // Coarse 8 m A* cell centres (0, 32) / (0, 40) and step midpoint (0, 36) all sit at 40 m, so attempt 0
        // walks straight across (0, 34), where fine 1 m earthwork verification refuses the >8 m cut — triggering
        // self-healing detour retry and recording (0, 34) in the learned bad-spot cache!
        public override float GetHeight(float x, float z)
        {
            float dx = Mathf.Abs(x);
            float dz = Mathf.Abs(z - 34f);
            if (dx < 3.5f && dz < 1.1f)
                return 40f + 16f * (1f - dx / 3.5f) * (1f - dz / 1.1f);
            return 40f;
        }
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    [Fact]
    public void SelfHealingDetourRetriesAroundMidRouteRefusalAndCachesLearnedBadSpots()
    {
        var spikeWorld = new MidRouteSpikeWorld();
        _scope.WithWorld(spikeWorld);
        var plan = RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(-80f, 0f), new(80f, 0f) }, RoadConstants.RoadWidth, spikeWorld, RoadRules.Plain);
        Assert.NotNull(plan);
        RoadSpatialGrid.Commit(plan!);
        RoadSpatialGrid.RecordLaid(new[] { plan! }, "Generated base", manual: false, plan!.TotalLength);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        int ver = RoadSpatialGrid.RoadNetworkVersion;

        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = 400f,
            Policy = enabled,
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
        };

        PlayerRoadClientPlanner.ForgetLearned();
        Assert.Equal(0, PlayerRoadClientPlanner.LearnedAvoidSpotCount);
        Assert.Equal(0, PlayerRoadClientPlanner.LearnedBannedJumpCount);

        // Plan straight north from (0, 0) to (0, 80) across the razor-narrow spike at (0, 34):
        // attempt 0 hits the spike in fine planning, learns it, detours laterally around it, and succeeds!
        var marks = new List<Vector2> { new(0f, 0f), new(0f, 80f) };
        PlayerRoadClientPlanner.ClientPlanOutcome detoured = PlayerRoadClientPlanner.RunClientPlan(
            spikeWorld, RoadRules.Plain, snap, island, marks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:detour1", 2000L, System.Threading.CancellationToken.None);

        Assert.True(detoured.Success, detoured.Refusal?.Message);
        Assert.Contains(detoured.CoarsePath, pt => Mathf.Abs(pt.x) >= 6f);
        Assert.True(PlayerRoadClientPlanner.LearnedAvoidSpotCount >= 1, "Expected mid-route refusal to be recorded in learned avoid-spot cache");

        // A mark placed near a cached bad spot must NOT be blocked by the learned cache (mark-guard ignores spots near marks).
        var nearCachedSpotMarks = new List<Vector2> { new(0f, 0f), new(8f, 34f) };
        PlayerRoadClientPlanner.ClientPlanOutcome nearCached = PlayerRoadClientPlanner.RunClientPlan(
            spikeWorld, RoadRules.Plain, snap, island, nearCachedSpotMarks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:detour1", 2000L, System.Threading.CancellationToken.None);
        Assert.True(nearCached.Success, nearCached.Refusal?.Message);

        // ForgetLearned must wipe learned spots & banned jumps cleanly.
        PlayerRoadClientPlanner.ForgetLearned();
        Assert.Equal(0, PlayerRoadClientPlanner.LearnedAvoidSpotCount);
        Assert.Equal(0, PlayerRoadClientPlanner.LearnedBannedJumpCount);
    }

    /// <summary>A road with no way round is given up: planned again and again round what each plan learned, a plan soon learns
    /// nothing more (PlayerRoadClientPlanner.LearnedRevision), which ends the search a player waits for.</summary>
    [Fact]
    public void ARoadWithNoWayRoundIsGivenUp()
    {
        var cliff = new RingCliffWorld();
        _scope.WithWorld(cliff);
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            Center = new Vector2(0f, 0f),
            Radius = 400f,
            Policy = PlayerRoadSettings.Default with { Enabled = true },
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
        };
        PlayerRoadClientPlanner.ForgetLearned();
        int plans = 0;
        // Each plan but the last learns a spot (24 kept, each widened 3 times at most) or a crossing (16).
        const int most = 24 * 4 + 16 + 1;
        while (true)
        {
            int before = PlayerRoadClientPlanner.LearnedRevision;
            PlayerRoadClientPlanner.ClientPlanOutcome outcome = PlayerRoadClientPlanner.RunClientPlan(
                cliff, RoadRules.Plain, snap, island, new List<Vector2> { new(0f, 0f), RingCliffWorld.Top }, PlayerRoadMode.OutwardFromRoad,
                ver, "steam:cliff1", 2000L, System.Threading.CancellationToken.None, pinnedCount: 1);
            Assert.False(outcome.Success);
            plans++;
            if (PlayerRoadClientPlanner.LearnedRevision == before) break;
            Assert.True(plans <= most, $"still learning after {plans} plans");
        }
        PlayerRoadClientPlanner.ForgetLearned();
    }

    /// <summary>A stake keeps the working route it was placed on: planned again it is the same road, and a road on from it begins
    /// with that road unchanged, whatever spots the planner has since learned to go round. A saved route that no longer holds is
    /// searched afresh.</summary>
    [Fact]
    public void AStakeKeepsTheWorkingRouteItWasPlacedOn()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        PlayerRoadSnapshot Snapshot(params AnonymousPoiCircle[] keepOuts) => new()
        {
            NetworkVersion = ver,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = 400f,
            Policy = PlayerRoadSettings.Default with { Enabled = true },
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
            AnonymousPoiCircles = keepOuts.ToList(),
        };
        PlayerRoadSnapshot snap = Snapshot();
        PlayerRoadClientPlanner.ClientPlanOutcome Plan(List<Vector2> marks, int stakes, List<Vector2>? saved, PlayerRoadSnapshot on) =>
            PlayerRoadClientPlanner.RunClientPlan(_world, RoadRules.Plain, on, island, marks, PlayerRoadMode.AutoConnectToRoad,
                ver, "steam:saved1", 2000L, System.Threading.CancellationToken.None, pinnedCount: stakes, savedRoute: saved);

        // A route a fresh search would not take: round to the stake by the side.
        Vector2 stake = new(0f, 64f);
        var working = new List<Vector2> { new(-40f, 0f), new(-40f, 16f), new(-40f, 32f), new(-24f, 48f), new(-8f, 64f), stake };
        PlayerRoadClientPlanner.ClientPlanOutcome fresh = Plan(new() { stake }, 1, null, snap);
        Assert.True(fresh.Success, fresh.Refusal?.Message);
        Assert.NotEqual(working, fresh.CoarsePath);

        PlayerRoadClientPlanner.ClientPlanOutcome alone = Plan(new() { stake }, 1, working, snap);
        Assert.True(alone.Success, alone.Refusal?.Message);
        Assert.Equal(working, alone.CoarsePath);

        PlayerRoadClientPlanner.ClientPlanOutcome on = Plan(new() { stake, new(32f, 96f) }, 1, working, snap);
        Assert.True(on.Success, on.Refusal?.Message);
        Assert.Equal(working, on.CoarsePath.Take(working.Count));
        Assert.True(on.CoarsePath.Count > working.Count);
        Assert.Contains(on.Dots, d => d.IsLiveTail);

        // Something now stands on it: searched afresh, round that.
        PlayerRoadSnapshot blocked = Snapshot(new AnonymousPoiCircle(-40f, 24f, 6f));
        PlayerRoadClientPlanner.ClientPlanOutcome again = Plan(new() { stake }, 1, working, blocked);
        Assert.True(again.Success, again.Refusal?.Message);
        Assert.NotEqual(working, again.CoarsePath);
        PlayerRoadClientPlanner.ForgetLearned();
    }

    // ---- Free Build waives length, chain-depth, cooldown, and personal / island meter quotas ----

    [Fact]
    public void FreeBuildWaivesLengthChainDepthQuotasAndCooldown()
    {
        var survival = PlayerRoadSettings.Default with
        {
            Enabled = true,
            MaxExtensionLength = 350f,
            MaxChainDepthFromGenerated = 300f,
            MaxMetersPerPlayer = 1500f,
            MaxMetersPerIsland = 2500f,
            CooldownSeconds = 180,
        };
        PlayerRoadSettings freeSettings = survival.ForFreeBuild();
        Assert.Equal(0, freeSettings.CooldownSeconds);
        Assert.Equal(0f, freeSettings.MaxMetersPerPlayer);
        Assert.Equal(0f, freeSettings.MaxMetersPerIsland);
        Assert.Equal(0f, freeSettings.MaxExtensionLength);
        Assert.Equal(0f, freeSettings.MaxChainDepthFromGenerated);
        Assert.Equal(0f, freeSettings.Sanitized().MaxExtensionLength);
        Assert.Equal(1000f + PlayerRoadSnapshot.SnapshotPaddingMeters, PlayerRoadSnapshot.MaxAllowedRadius(freeSettings));

        RoadExtensionRefusal unlimitedMsg = RoadExtensionMessages.CannotConnectToNetwork(0f, new Vector2(0f, 0f), new Vector2(20f, 0f));
        Assert.DoesNotContain("within 0 m", unlimitedMsg.Message, StringComparison.OrdinalIgnoreCase);

        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        string islandKey = PlayerRoadLedger.IslandKeyOf(island);

        // Policy check: survival refuses > MaxExtensionLength and > MaxChainDepthFromGenerated, while Free Build allows both.
        RoadExtensionRefusal? survivalTooLong = PlayerRoadPolicy.CheckPlannedRoute(
            survival, new[] { new Vector2(0f, 0f), new Vector2(0f, 420f) }, 420f,
            Array.Empty<float>(), 0, (_, _) => true, _ => 100f, "steam:free1", islandKey, new Vector2(0f, 0f), 1000L);
        Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, survivalTooLong?.Code);

        RoadExtensionRefusal? survivalTooDeep = PlayerRoadPolicy.CheckPlannedRoute(
            survival, new[] { new Vector2(0f, 0f), new Vector2(0f, 100f) }, 100f,
            Array.Empty<float>(), 0, (_, _) => true, _ => 420f, "steam:free1", islandKey, new Vector2(0f, 0f), 1000L);
        Assert.Equal(RoadExtensionRefusalCode.ExceedsChainDepth, survivalTooDeep?.Code);

        // Exhaust survival quotas & cooldown completely.
        PlayerRoadLedger.RecordCommit("steam:free1", islandKey, new Vector2(0f, 0f), new Vector2(0f, 1500f), 1500f, 0, 0, 2000L);
        PlayerRoadLedger.RecordCommit("steam:other", islandKey, new Vector2(10f, 0f), new Vector2(10f, 1000f), 1000f, 0, 0, 2000L);

        RoadExtensionRefusal? freePolicyRef = PlayerRoadPolicy.CheckPlannedRoute(
            freeSettings, new[] { new Vector2(0f, 0f), new Vector2(0f, 420f) }, 420f,
            Array.Empty<float>(), 0, (_, _) => true, _ => 420f, "steam:free1", islandKey, new Vector2(0f, 0f), 2050L);
        Assert.Null(freePolicyRef);

        // End-to-end client planner & server verifier on a 420 m road (> MaxExtensionLength 350 m and > MaxChainDepth 300 m).
        var longSnap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = PlayerRoadSnapshot.MaxAllowedRadius(freeSettings),
            Policy = survival,
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
        };
        var longMarks = new List<Vector2> { new(0f, 0f), new(0f, 420f) };

        PlayerRoadClientPlanner.ClientPlanOutcome survivalLongPlan = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, longSnap, island, longMarks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:fresh", 2500L, System.Threading.CancellationToken.None, freeBuild: false);
        Assert.False(survivalLongPlan.Success);
        Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, survivalLongPlan.Refusal?.Code);

        PlayerRoadClientPlanner.ClientPlanOutcome freeLongPlan = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, longSnap, island, longMarks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:free1", 2050L, System.Threading.CancellationToken.None, freeBuild: true);
        Assert.True(freeLongPlan.Success, freeLongPlan.Refusal?.Message);
        Assert.True(freeLongPlan.LengthMeters > survival.MaxExtensionLength);

        var verifyReq = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:free1",
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = longMarks[0],
            GuideMarks = longMarks,
            CoarsePath = freeLongPlan.CoarsePath,
        };
        var verifyInput = new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = freeSettings,
            Island = island,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 2050L,
            DistanceToGeneratedOverride = pt => pt.y,
        };
        PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(verifyReq, verifyInput);
        Assert.True(verified.Accepted, verified.Refusal?.Message);
        Assert.True(verified.LengthMeters > survival.MaxExtensionLength);

        // Client planner with exhausted snapshot quotas refuses in survival (freeBuild: false) and succeeds in Free Build (freeBuild: true).
        var exhaustedSnap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = 400f,
            Policy = survival,
            RemainingPlayerMeters = 0f,
            RemainingIslandMeters = 0f,
        };
        var marks = new List<Vector2> { new(0f, 0f), new(0f, 60f) };

        PlayerRoadClientPlanner.ClientPlanOutcome survivalPlan = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, exhaustedSnap, island, marks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:free1", 2500L, System.Threading.CancellationToken.None, freeBuild: false);
        Assert.False(survivalPlan.Success);
        Assert.Equal(RoadExtensionRefusalCode.QuotaPlayerExceeded, survivalPlan.Refusal?.Code);

        PlayerRoadClientPlanner.ClientPlanOutcome freePlan = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, exhaustedSnap, island, marks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:free1", 2050L, System.Threading.CancellationToken.None, freeBuild: true);
        Assert.True(freePlan.Success, freePlan.Refusal?.Message);
    }

    // ---- AutoConnect skips road points inside POI clearance rings & joins cleanly outside ----

    [Fact]
    public void AutoConnectSkipsRoadPointsInsidePoiClearanceRingAndJoinsOutside()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();

        // Simulate a boss altar / POI whose generated intoLocation road points sit inside its 18 m clearance ring at (0, 0).
        const float poiClearance = 18f;
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = 400f,
            Policy = enabled,
            RemainingPlayerMeters = 1500f,
            RemainingIslandMeters = 2500f,
            AnonymousPoiCircles = new List<AnonymousPoiCircle> { new(0f, 0f, poiClearance) },
        };

        // Stand directly north of the POI-covered road segment at (0, 50) in AutoConnectToRoad mode.
        PlayerRoadClientPlanner.ForgetLearned();
        PlayerRoadClientPlanner.ClientPlanOutcome outcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, new List<Vector2> { new(0f, 50f) },
            PlayerRoadMode.AutoConnectToRoad, ver, "steam:poi_join", 2000L, System.Threading.CancellationToken.None, pinnedCount: 0);

        Assert.True(outcome.Success, outcome.Refusal?.Message);
        Assert.True(outcome.CoarsePath.Count >= 2);
        // Join point on the road must lie outside the 18 m POI clearance ring (not inside it!).
        Assert.True(Vector2.Distance(outcome.CoarsePath[0], new Vector2(0f, 0f)) > poiClearance,
            $"Expected join point outside {poiClearance} m POI ring, got {outcome.CoarsePath[0]}");
        for (int i = 1; i < outcome.CoarsePath.Count; i++)
            Assert.False(snap.BlocksSegment(outcome.CoarsePath[i - 1], outcome.CoarsePath[i], out _, out _));
    }

    private sealed class RiverGorgeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            // Flat 36 m meadows banks with a water channel between x = -14 and x = +14.
            float ax = Mathf.Abs(wx);
            if (ax < 14f) return 22f;
            if (ax < 18f) return Mathf.Lerp(22f, 36f, (ax - 14f) / 4f);
            return 36f;
        }
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    // ---- Unified background PreSolveManualStructures (bridges + staircases + deck flights) ----

    private static RoadStairSpan MakeSimpleStoneStairSpan(Vector2 from, Vector2 to, float baseY)
    {
        var plan = new StairPlan();
        Vector2 dir = (to - from).normalized;
        float yaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
        float dist = Vector2.Distance(from, to);
        int steps = Math.Max(2, Mathf.RoundToInt(dist / StairLayout.PieceRun));
        for (int i = 0; i < steps; i++)
        {
            Vector2 p = from + dir * ((i + 0.5f) * StairLayout.PieceRun);
            float y = baseY + i * StairLayout.PieceRise;
            plan.Pieces.Add(new StairPiece
            {
                Kind = i == steps - 1 ? StairPieceKind.Landing : StairPieceKind.Stair,
                Prefab = i == steps - 1 ? "stone_floor_2x2" : "stone_stair",
                Position = new Vector3(p.x, y, p.y),
                YawDegrees = yaw,
            });
            plan.Clearances.Add(new StairClearance(new Vector3(p.x, y + 1.5f, p.y), new Vector3(1f, 1.5f, 1f), yaw, y));
        }
        return new RoadStairSpan
        {
            FromPoint = from,
            ToPoint = to,
            FromHeight = baseY,
            ToHeight = baseY + (steps - 1) * StairLayout.PieceRise,
            Kit = StairKit.Stone,
            Plan = plan,
        };
    }

    [Fact]
    public async System.Threading.Tasks.Task PreSolveManualStructuresCachesBridgesAndStairsForZeroMainThreadSolveAndNoEnsurePlans()
    {
        var rules = RoadRules.Plain with { BridgeEndsToWater = true };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        var gorge = new RiverGorgeWorld();
        _scope.WithWorld(gorge).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

        // Warm StructurePlans cache before commit.
        _ = StructurePlans.PlannedZoneCount;
        int buildsBefore = StructurePlans.Builds;
        int verBefore = RoadSpatialGrid.RoadNetworkVersion;

        var crossing = RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 22f, new Vector2(0f, 0f), 28f, CrossingKind.Bridge);
        crossing.EndsToWater = rules.BridgeEndsToWater;
        crossing.Kit = BridgeStructures.Kit.WoodRail;
        crossing.FromEnd = new StructureEnds.End(crossing.FromBank, crossing.Direction, 37.5f, 0);
        crossing.ToEnd = new StructureEnds.End(crossing.ToBank, -crossing.Direction, 37.5f, 0);

        var road = new List<Vector2>();
        for (float x = -56f; x <= -16f + StructureEnds.JoinOverlap + 0.01f; x += 1f) road.Add(new Vector2(x, 0f));
        var piece = new RoadSpatialGrid.PlannedPath(road, road.ConvertAll(_ => 36f), road.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 40f, false);
        RoadStairSpan stairSpan = MakeSimpleStoneStairSpan(new Vector2(-50f, 12f), new Vector2(-44f, 12f), 36f);

        var crossings = new List<RoadCrossing> { crossing };
        var paths = new[] { piece };
        var stairs = new[] { stairSpan };
        RoadNetworkGenerator.ManualAppend append = RoadNetworkGenerator.AppendOf(paths, crossings, stairs, rules);

        int groundVersionBefore = StructureGround.Version;
        int preSolveDressCalls = 0;
        var origDressing = StairStructures.Dressing;
        StairStructures.Dressing = (run, world, finished, shortfall, shared) =>
        {
            System.Threading.Interlocked.Increment(ref preSolveDressCalls);
            return origDressing(run, world, finished, shortfall, shared);
        };
        try
        {
            // Run unified background pre-solve on a worker thread (same as PlayerRoadVerifier.VerifyCoarsePath).
            await System.Threading.Tasks.Task.Run(() =>
            {
                BiomeBlendedHeight.HeightsWindow h = BiomeBlendedHeight.BeginHeights(gorge);
                try
                {
                    RoadNetworkGenerator.PreSolveManualStructures(append, paths, crossings, verBefore, rules, gorge);
                }
                finally
                {
                    BiomeBlendedHeight.EndHeights(h);
                }
            });

            Assert.True(preSolveDressCalls > 0, "Expected background pre-solve to dress the staircase run(s).");
            // Background pre-solve must NOT leak uncommitted ground pins into global StructureGround!
            Assert.Equal(groundVersionBefore, StructureGround.Version);

            // Now commit on main thread: MUST reuse pre-solved bridge & dressed stair pieces with 0 dressing calls!
            int commitDressCalls = 0;
            StairStructures.Dressing = (run, world, finished, shortfall, shared) =>
            {
                System.Threading.Interlocked.Increment(ref commitDressCalls);
                return origDressing(run, world, finished, shortfall, shared);
            };

            int expectedRunsBeforeDeck = append.Runs.Count;
            RoadNetworkGenerator.AppendManualRoad(paths, crossings, stairs, road[0], verBefore, rules, append);

            Assert.Equal(0, commitDressCalls);
            Assert.Equal(buildsBefore, StructurePlans.Builds);
            Assert.NotNull(BuiltBridges.Of(crossing));
            Assert.NotEmpty(BuiltStairs.Sites);
            Assert.True(StairStructures.Runs.Count >= expectedRunsBeforeDeck);
            // Deck flights must NOT be double-added: append.Runs count must equal StairStructures.Runs count.
            Assert.Equal(append.Runs.Count, StairStructures.Runs.Count);
            // Held ground must now be populated after commit.
            Assert.True(StructureGround.Version > groundVersionBefore);
            List<StructurePiece>? bridgeZonePieces = StructurePlans.PlanFor(ZoneSystem.GetZone(Vector3.zero));
            Assert.NotNull(bridgeZonePieces);
            Assert.NotEmpty(bridgeZonePieces!);
        }
        finally
        {
            StairStructures.Dressing = origDressing;
        }
    }

    // ---- [PlayerRoadExtensions] Weathered = false spawns pristine player bridges & stairs even in a weathered world ----

    [Fact]
    public void PlayerRoadWeatheredDefaultFalseSpawnsPristineBridgesAndStairsWhenWorldIsWeathered()
    {
        var weatheredWorldRules = RoadRules.Plain with { BridgeEndsToWater = true, Weathered = true };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, weatheredWorldRules);
        var gorge = new RiverGorgeWorld();
        _scope.WithWorld(gorge).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

        Assert.False(PlayerRoadSettings.Weathered);
        RoadRules playerCommitRules = PlayerRoadVerifier.WithWeathered(weatheredWorldRules, PlayerRoadSettings.Weathered);
        Assert.False(playerCommitRules.Weathered);
        Assert.True(weatheredWorldRules.Weathered);

        // Verify a control staircase dressed with weatheredWorldRules actually has weathered pieces (< 1f health).
        RoadStairSpan controlSpan = MakeSimpleStoneStairSpan(new Vector2(-80f, 20f), new Vector2(-68f, 20f), 36f);
        StairRun controlRun = RoadNetworkGenerator.RunOf(controlSpan.FromPoint, controlSpan.ToPoint, controlSpan.Plan, controlSpan.Kit, atLocation: false);
        List<StructurePiece> weatheredControl = StairStructures.PiecesOf(controlRun, gorge, weatheredWorldRules);
        Assert.Contains(weatheredControl, p => p.HealthFraction < 0.999f);

        // Now build a player bridge + staircase with playerCommitRules (Weathered = false) via PreSolveManualStructures + AppendManualRoad.
        int verBefore = RoadSpatialGrid.RoadNetworkVersion;
        var crossing = RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 22f, new Vector2(0f, 0f), 28f, CrossingKind.Bridge);
        crossing.EndsToWater = playerCommitRules.BridgeEndsToWater;
        crossing.Kit = BridgeStructures.Kit.WoodRail;
        crossing.FromEnd = new StructureEnds.End(crossing.FromBank, crossing.Direction, 37.5f, 0);
        crossing.ToEnd = new StructureEnds.End(crossing.ToBank, -crossing.Direction, 37.5f, 0);

        var road = new List<Vector2>();
        for (float x = -56f; x <= -16f + StructureEnds.JoinOverlap + 0.01f; x += 1f) road.Add(new Vector2(x, 0f));
        var piece = new RoadSpatialGrid.PlannedPath(road, road.ConvertAll(_ => 36f), road.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 40f, false);
        RoadStairSpan playerStair = MakeSimpleStoneStairSpan(new Vector2(-50f, 14f), new Vector2(-38f, 14f), 36f);

        var crossings = new List<RoadCrossing> { crossing };
        var paths = new[] { piece };
        var stairs = new[] { playerStair };
        RoadNetworkGenerator.ManualAppend append = RoadNetworkGenerator.AppendOf(paths, crossings, stairs, playerCommitRules);

        RoadNetworkGenerator.PreSolveManualStructures(append, paths, crossings, verBefore, playerCommitRules, gorge);
        RoadNetworkGenerator.AppendManualRoad(paths, crossings, stairs, road[0], verBefore, playerCommitRules, append);

        BuiltBridge? builtBridge = BuiltBridges.Of(crossing);
        Assert.NotNull(builtBridge);
        Assert.NotEmpty(builtBridge!.Pieces);
        Assert.All(builtBridge.Pieces, p => Assert.Equal(1f, p.HealthFraction));

        Assert.NotEmpty(BuiltStairs.Sites);
        foreach (BuiltStair builtStair in BuiltStairs.Sites)
        {
            Assert.NotEmpty(builtStair.Pieces);
            Assert.All(builtStair.Pieces, p => Assert.Equal(1f, p.HealthFraction));
        }
    }

    // ---- CreatorId <-> CommitId tracking, persistence round-trip, and admin road_undo ----

    [Fact]
    public void PlayerRoadCommitLinksCreatorIdAndCommitIdAndRoundTripsPersistence()
    {
        RoadRules rules = RoadRules.Plain;
        SeedBaseRoad(z: 0f, startX: -40f, endX: 40f);
        int verBefore = RoadSpatialGrid.RoadNetworkVersion;
        Island island = FlatIsland();
        var settings = PlayerRoadSettings.Default with { Enabled = true, CostMultiplier = 0f };
        var request = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:alice42",
            PeerId = 42L,
            NetworkVersion = verBefore,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            CoarsePath = new List<Vector2> { new(0f, 0f), new(0f, 10f), new(0f, 20f), new(0f, 30f), new(0f, 40f) },
            ConfirmOwnZones = true,
        };
        var input = new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = rules,
            Settings = settings,
            Island = island,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            ExpectedNetworkVersion = verBefore,
            NowUnixUtc = 10_000L,
        };

        PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(request, input);
        Assert.True(verified.Accepted, verified.Refusal?.Message);

        bool committed = PlayerRoadVerifier.CommitVerifiedPlan(
            verified, "steam:alice42", input.IslandKey, 10_001L, rules,
            out PlayerExtensionRecord? rec, out RoadExtensionRefusal? refusal, out _);
        Assert.True(committed, refusal?.Message);
        Assert.NotNull(rec);
        Assert.True(rec!.CommitId > 0);
        Assert.False(rec.Reverted);

        NetworkDeltaCommit? commit = RoadNetworkCommitLog.GetCommit(rec.CommitId);
        Assert.NotNull(commit);
        Assert.Equal("steam:alice42", commit!.CreatorId);
        Assert.Equal(rec.ExtensionId, commit.Label);
        Assert.True(RoadNetworkCommitLog.TryGetDeltaChain(verBefore, RoadSpatialGrid.RoadNetworkVersion, out List<NetworkDeltaCommit> chain));
        Assert.Single(chain);
        Assert.Equal(rec.CommitId, chain[0].CommitId);

        // Round-trip v2 persistence for both RoadNetworkCommitLog and PlayerRoadLedger.
        byte[] commitBytes = RoadNetworkCommitLog.Serialize();
        byte[] ledgerBytes = PlayerRoadLedger.Serialize();
        RoadNetworkCommitLog.Reset();
        PlayerRoadLedger.Reset();
        RoadNetworkCommitLog.Load(commitBytes);
        PlayerRoadLedger.Load(ledgerBytes);

        NetworkDeltaCommit? reloadedCommit = RoadNetworkCommitLog.GetCommit(rec.CommitId);
        Assert.NotNull(reloadedCommit);
        Assert.Equal("steam:alice42", reloadedCommit!.CreatorId);
        Assert.True(PlayerRoadLedger.TryGetByCommitId(rec.CommitId, out PlayerExtensionRecord reloadedRec));
        Assert.Equal(rec.ExtensionId, reloadedRec.ExtensionId);
        Assert.Equal(rec.CommitId, reloadedRec.CommitId);
        Assert.False(reloadedRec.Reverted);

        // Unknown/unreleased format version throws cleanly for ReadOrKeep.
        byte[] unknownFormat;
        using (var ms = new System.IO.MemoryStream())
        using (var w = new System.IO.BinaryWriter(ms))
        {
            w.Write(1);
            unknownFormat = ms.ToArray();
        }
        Assert.Throws<System.IO.InvalidDataException>(() => PlayerRoadLedger.Load(unknownFormat));
    }

    [Fact]
    public void AdminUndoQueryFiltersByUserAndNearAndParsesAllCommandForms()
    {
        RoadRules rules = RoadRules.Plain;
        SeedBaseRoad(z: 0f, startX: -120f, endX: 260f);
        Island island = FlatIsland(-128, 128);
        string islandKey = PlayerRoadLedger.IslandKeyOf(island);

        static RoadSpatialGrid.PlannedPath MakeSegment(Vector2 a, Vector2 b)
        {
            var pts = new List<Vector2>();
            int steps = Math.Max(4, Mathf.CeilToInt(Vector2.Distance(a, b) / 2f));
            for (int i = 0; i <= steps; i++) pts.Add(Vector2.Lerp(a, b, i / (float)steps));
            return new RoadSpatialGrid.PlannedPath(pts, pts.ConvertAll(_ => 40f), pts.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, Vector2.Distance(a, b), false);
        }

        // Road 1: steam:alice at (40, 0) -> (40, 30)
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkGenerator.AppendManualRoad(new[] { MakeSegment(new Vector2(40f, 0f), new Vector2(40f, 30f)) },
            new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), new Vector2(40f, 0f), v1, rules, null, "steam:alice", "ext-1", out int c1);
        PlayerRoadLedger.RecordCommit("steam:alice", islandKey, new Vector2(40f, 0f), new Vector2(40f, 30f), 30f, 0, 0, 1000L, c1);

        // Road 2: steam:griefer at (220, 0) -> (220, 30) (far from x=70)
        int v2 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkGenerator.AppendManualRoad(new[] { MakeSegment(new Vector2(220f, 0f), new Vector2(220f, 30f)) },
            new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), new Vector2(220f, 0f), v2, rules, null, "steam:griefer", "ext-2", out int c2);
        PlayerRoadLedger.RecordCommit("steam:griefer", islandKey, new Vector2(220f, 0f), new Vector2(220f, 30f), 30f, 1, 0, 1010L, c2);

        // Road 3: steam:griefer at (80, 0) -> (80, 30) (nearest to x=70)
        int v3 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkGenerator.AppendManualRoad(new[] { MakeSegment(new Vector2(80f, 0f), new Vector2(80f, 30f)) },
            new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), new Vector2(80f, 0f), v3, rules, null, "steam:griefer", "ext-3", out int c3);
        PlayerRoadLedger.RecordCommit("steam:griefer", islandKey, new Vector2(80f, 0f), new Vector2(80f, 30f), 30f, 0, 1, 1020L, c3);

        // User filter (case-insensitive substring)
        List<CommitQueryMatch> byGriefer = RoadNetworkCommitLog.QueryCommits(userFilter: "GRIEF");
        Assert.Equal(2, byGriefer.Count);
        Assert.Equal(c3, byGriefer[0].Commit.CommitId); // newest first
        Assert.Equal(c2, byGriefer[1].Commit.CommitId);

        // Spatial near filter: near (70, 0) within 100 m -> c3 (10 m away) then c1 (30 m away); excludes c2 (150 m away)
        List<CommitQueryMatch> near = RoadNetworkCommitLog.QueryCommits(nearPoint: new Vector2(70f, 0f), nearRadius: 100f);
        Assert.Equal(2, near.Count);
        Assert.Equal(c3, near[0].Commit.CommitId);
        Assert.Equal(c1, near[1].Commit.CommitId);
        Assert.True(near[0].DistanceMeters < near[1].DistanceMeters);

        // Combined user + near filter & formatted output check
        List<string> lines = RoadNetworkCommitLog.FormatCommitList("griefer", new Vector2(70f, 0f), 100f);
        Assert.Equal(2, lines.Count);
        Assert.Contains($"#{c3}", lines[1]);
        Assert.Contains("by steam:griefer", lines[1]);
        Assert.Contains("0b 1s", lines[1]);
        Assert.Contains("m away", lines[1]);

        // Command parser coverage
        var p1 = ManualRoadCommands.ParseUndoArgs(new[] { "list", "user", "griefer", "near", "100", "-20", "250" }, null);
        Assert.Equal(ManualRoadCommands.UndoActionKind.List, p1.Kind);
        Assert.Equal("griefer", p1.UserFilter);
        Assert.Equal(new Vector2(100f, -20f), p1.NearPoint);
        Assert.Equal(250f, p1.NearRadius);

        var p2 = ManualRoadCommands.ParseUndoArgs(new[] { "list", "near", "200" }, new Vector2(5f, 6f));
        Assert.Equal(new Vector2(5f, 6f), p2.NearPoint);
        Assert.Equal(200f, p2.NearRadius);

        var p3 = ManualRoadCommands.ParseUndoArgs(new[] { "#7" }, null);
        Assert.Equal(ManualRoadCommands.UndoActionKind.RevertId, p3.Kind);
        Assert.Equal(7, p3.CommitId);

        var p4 = ManualRoadCommands.ParseUndoArgs(new[] { "user", "steam:griefer" }, null);
        Assert.Equal(ManualRoadCommands.UndoActionKind.RevertUser, p4.Kind);
        Assert.Equal("steam:griefer", p4.UserFilter);
    }

    [Fact]
    public void AdminUndoByCreatorRevertsLifoRespectsCrossPlayerDependencyAndPreservesPlayerPieces()
    {
        _scope.WithScene().AsServer();
        RoadRules rules = RoadRules.Plain;
        SeedBaseRoad(z: 0f, startX: -120f, endX: 120f);
        Island island = FlatIsland(-128, 128);
        string islandKey = PlayerRoadLedger.IslandKeyOf(island);

        static RoadSpatialGrid.PlannedPath MakeSegment(Vector2 a, Vector2 b)
        {
            var pts = new List<Vector2>();
            int steps = Math.Max(4, Mathf.CeilToInt(Vector2.Distance(a, b) / 2f));
            for (int i = 0; i <= steps; i++) pts.Add(Vector2.Lerp(a, b, i / (float)steps));
            return new RoadSpatialGrid.PlannedPath(pts, pts.ConvertAll(_ => 40f), pts.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, Vector2.Distance(a, b), false);
        }

        // Road 1 by griefer: (0, 0) -> (0, 36)
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkGenerator.AppendManualRoad(new[] { MakeSegment(new Vector2(0f, 0f), new Vector2(0f, 36f)) },
            new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), new Vector2(0f, 0f), v1, rules, null, "steam:griefer", "ext-1", out int c1);
        PlayerExtensionRecord rec1 = PlayerRoadLedger.RecordCommit("steam:griefer", islandKey, new Vector2(0f, 0f), new Vector2(0f, 36f), 36f, 0, 0, 1000L, c1);

        // Road 2 by bob overlapping Road 1's end at (0, 34) -> (0, 70) (creates dependency on c1!)
        int v2 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkGenerator.AppendManualRoad(new[] { MakeSegment(new Vector2(0f, 34f), new Vector2(0f, 70f)) },
            new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), new Vector2(0f, 34f), v2, rules, null, "steam:bob", "ext-2", out int c2);
        PlayerExtensionRecord rec2 = PlayerRoadLedger.RecordCommit("steam:bob", islandKey, new Vector2(0f, 34f), new Vector2(0f, 70f), 36f, 0, 0, 1010L, c2);

        // Road 3 by griefer independently at (60, 0) -> (60, 36) (no later dependent!)
        int v3 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkGenerator.AppendManualRoad(new[] { MakeSegment(new Vector2(60f, 0f), new Vector2(60f, 36f)) },
            new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), new Vector2(60f, 0f), v3, rules, null, "steam:griefer", "ext-3", out int c3);
        PlayerExtensionRecord rec3 = PlayerRoadLedger.RecordCommit("steam:griefer", islandKey, new Vector2(60f, 0f), new Vector2(60f, 36f), 36f, 0, 0, 1020L, c3);

        Assert.Equal(72f, PlayerRoadLedger.PlayerMetersUsed("steam:griefer"));

        // First call: reverts c3 (LIFO), stops cleanly at c1 due to bob's c2 dependency!
        bool partialOk = RoadNetworkCommitLog.TryRevertByCreator("steam:griefer", rules, out List<RevertResult> firstPass, out string firstMsg);
        Assert.True(partialOk);
        Assert.Single(firstPass);
        Assert.Equal(c3, firstPass[0].TargetCommitId);
        Assert.Contains($"#{c1}", firstMsg);
        Assert.Contains($"#{c2}", firstMsg);

        Assert.True(PlayerRoadLedger.TryGet(rec3.ExtensionId, out PlayerExtensionRecord rec3After));
        Assert.True(rec3After.Reverted);
        Assert.True(PlayerRoadLedger.TryGet(rec1.ExtensionId, out PlayerExtensionRecord rec1After));
        Assert.False(rec1After.Reverted);
        Assert.Equal(36f, PlayerRoadLedger.PlayerMetersUsed("steam:griefer"));

        // Format list shows [REVERTED] on c3.
        List<string> grieferList = RoadNetworkCommitLog.FormatCommitList("griefer", null);
        Assert.Contains(grieferList, l => l.Contains($"#{c3}") && l.Contains("[REVERTED]"));

        // Now revert bob's c2, then revert remaining griefer commit c1.
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(c2, rules, out _, out _));
        Assert.True(PlayerRoadLedger.TryGet(rec2.ExtensionId, out PlayerExtensionRecord rec2After));
        Assert.True(rec2After.Reverted);

        bool secondOk = RoadNetworkCommitLog.TryRevertByCreator("steam:griefer", rules, out List<RevertResult> secondPass, out _);
        Assert.True(secondOk);
        Assert.Single(secondPass);
        Assert.Equal(c1, secondPass[0].TargetCommitId);
        Assert.Equal(0f, PlayerRoadLedger.PlayerMetersUsed("steam:griefer"));
    }

    // ---- Cross-ocean unroaded island refusal vs bridgeable coastal strait ----

    [Fact]
    public void HasReachableNetworkNearRefusesCrossOceanUnroadedIslandInFreeBuildButAllowsBridgeableStrait()
    {
        RoadRules rules = RoadRules.Plain;
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        PlayerRoadSettings freeBuild = (PlayerRoadSettings.Default with { Enabled = true }).ForFreeBuild();
        Assert.Equal(0f, freeBuild.MaxExtensionLength);

        static Island MakeIslandBox(int id, int cellMinX, int cellMaxX, int cellMinZ, int cellMaxZ)
        {
            var isl = new Island
            {
                Id = id,
                CellSize = 8,
                WorldOffset = 0,
                Min = new Vector2(cellMinX * 8, cellMinZ * 8),
                Max = new Vector2(cellMaxX * 8, cellMaxZ * 8),
                Center = new Vector2((cellMinX + cellMaxX) * 4f, (cellMinZ + cellMaxZ) * 4f),
            };
            for (int x = cellMinX; x <= cellMaxX; x++)
                for (int z = cellMinZ; z <= cellMaxZ; z++)
                    isl.Cells.Add(new Vector2Int(x, z));
            return isl;
        }

        // Unroaded island across ~650 m of open ocean (cells x = 88..112 -> world x = 704..896).
        Island oceanIsland = MakeIslandBox(id: 2, cellMinX: 88, cellMaxX: 112, cellMinZ: -12, cellMaxZ: 12);
        Vector2 oceanStand = new(733f, 0f);
        Assert.False(PlayerRoadPolicy.HasReachableNetworkNear(rules, oceanIsland, oceanStand, freeBuild));

        // Even if a snapshot claims IslandHasNetwork = true, RunClientPlan's AutoConnect target filter
        // caps cross-island targets to MaxBridgeSpan + 48 m and immediately returns NoNetworkOnIsland.
        var forcedSnap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = oceanStand,
            Radius = 400f,
            Policy = freeBuild,
            RemainingPlayerMeters = float.PositiveInfinity,
            RemainingIslandMeters = float.PositiveInfinity,
        };
        PlayerRoadClientPlanner.ForgetLearned();
        PlayerRoadClientPlanner.ClientPlanOutcome oceanOutcome = PlayerRoadClientPlanner.RunClientPlan(
            _world, rules, forcedSnap, oceanIsland, new List<Vector2> { oceanStand },
            PlayerRoadMode.AutoConnectToRoad, ver, "steam:ocean", 2000L,
            System.Threading.CancellationToken.None, pinnedCount: 0, freeBuild: true);
        Assert.False(oceanOutcome.Success);
        Assert.Equal(RoadExtensionRefusalCode.NoNetworkOnIsland, oceanOutcome.Refusal?.Code);

        // Nearby unroaded coastal island 80 m across a bridgeable strait (within MaxBridgeSpan + 48 m = 176 m).
        Island straitIsland = MakeIslandBox(id: 3, cellMinX: 18, cellMaxX: 34, cellMinZ: -12, cellMaxZ: 12);
        Vector2 straitStand = new(160f, 0f); // 80 m from road end at (80, 0)
        Assert.True(PlayerRoadPolicy.HasReachableNetworkNear(rules, straitIsland, straitStand, freeBuild));

        // Synthetic test fallback (island == null) preserves reach-based lookup.
        Assert.True(PlayerRoadPolicy.HasReachableNetworkNear(rules, null, oceanStand, freeBuild));
    }

    // ---- Authenticated peer identity ----

    [Fact]
    public void AuthenticatedPeerIdentityRejectsUnvalidatedOrSpoofedCharacterOwnership()
    {
        // Unvalidated peer or zero peerUid must be refused.
        Assert.False(PlayerRoadPeerIdentity.TryAuthenticate(
            isValidatedPeer: false, peerUid: 42L, socketHostName: "76561198000000001",
            hasCharacterZdo: true, characterZdoUserId: 42L, characterZdoOwner: 42L,
            characterPlayerId: 1001L, isServerAdmin: true, out _));
        Assert.False(PlayerRoadPeerIdentity.TryAuthenticate(
            isValidatedPeer: true, peerUid: 0L, socketHostName: "76561198000000001",
            hasCharacterZdo: false, characterZdoUserId: 0L, characterZdoOwner: 0L,
            characterPlayerId: 0L, isServerAdmin: false, out _));

        // Character ZDO owned by a DIFFERENT peer must NOT grant that foreign player's creatorUid.
        Assert.True(PlayerRoadPeerIdentity.TryAuthenticate(
            isValidatedPeer: true, peerUid: 42L, socketHostName: "76561198000000001",
            hasCharacterZdo: true, characterZdoUserId: 99L, characterZdoOwner: 99L,
            characterPlayerId: 7777L, isServerAdmin: false, out PlayerRoadPeerIdentity spoofedChar));
        Assert.Equal(0L, spoofedChar.CreatorUid);
        Assert.Equal("76561198000000001", spoofedChar.PlayerId);
        Assert.False(spoofedChar.IsAdmin);

        // Authenticated peer owning its character ZDO + admin socket host succeeds with verified creatorUid & admin flag.
        Assert.True(PlayerRoadPeerIdentity.TryAuthenticate(
            isValidatedPeer: true, peerUid: 42L, socketHostName: "76561198000000002",
            hasCharacterZdo: true, characterZdoUserId: 42L, characterZdoOwner: 42L,
            characterPlayerId: 5555L, isServerAdmin: true, out PlayerRoadPeerIdentity validAdmin));
        Assert.Equal(5555L, validAdmin.CreatorUid);
        Assert.Equal("76561198000000002", validAdmin.PlayerId);
        Assert.True(validAdmin.IsAdmin);

        // Empty socket host can never claim admin.
        Assert.True(PlayerRoadPeerIdentity.TryAuthenticate(
            isValidatedPeer: true, peerUid: 42L, socketHostName: "",
            hasCharacterZdo: false, characterZdoUserId: 0L, characterZdoOwner: 0L,
            characterPlayerId: 0L, isServerAdmin: true, out PlayerRoadPeerIdentity emptyHost));
        Assert.False(emptyHost.IsAdmin);
    }

    // ---- Server-authoritative remote funding enforcement ----

    [Fact]
    public void ARoadIsBuiltOnlyWhereItIsFreeOrItsConstructionYardHoldsItsPrice()
    {
        var paidCost = new PlayerRoadCostBreakdown(
            new[] { new PlayerRoadMaterial("Stone", "Stone", 40) },
            50f, 0f, 0, 0f, 0, 0, Heightmap.Biome.Meadows);
        var freeCost = new PlayerRoadCostBreakdown(
            Array.Empty<PlayerRoadMaterial>(),
            50f, 0f, 0, 0f, 0, 0, Heightmap.Biome.Meadows);

        RoadExtensionRefusal? unpaid = PlayerRoadPolicy.CheckPaidFor(paidCost, isFreeBuild: false, isFundedYard: false);
        Assert.Equal(RoadExtensionRefusalCode.InsufficientMaterials, unpaid?.Code);
        Assert.Contains("Construction Yard", unpaid!.Message);

        Assert.Null(PlayerRoadPolicy.CheckPaidFor(freeCost, isFreeBuild: false, isFundedYard: false));
        Assert.Null(PlayerRoadPolicy.CheckPaidFor(paidCost, isFreeBuild: true, isFundedYard: false));
        Assert.Null(PlayerRoadPolicy.CheckPaidFor(paidCost, isFreeBuild: false, isFundedYard: true));
    }

    // ---- Bounded pre-validation & snapshot clamping ----

    [Fact]
    public void PreValidateRequestBoundsRefusesForgedExtremeCoordsInConstantTimeAndDisabledConfig()
    {
        PlayerRoadSettings enabled = PlayerRoadSettings.Default with { Enabled = true, MaxExtensionLength = 350f };
        PlayerRoadSettings disabled = PlayerRoadSettings.Default with { Enabled = false };

        var forgedExtreme = new PlayerRoadCommitRequest
        {
            AnchorPoint = new Vector2(0f, 0f),
            CoarsePath = new List<Vector2> { new(-600000f, -600000f), new(600000f, 600000f) },
        };
        Assert.False(PlayerRoadVerifier.PreValidateRequestBounds(forgedExtreme, enabled, out RoadExtensionRefusal? extremeRef));
        Assert.Equal(RoadExtensionRefusalCode.OutOfWorld, extremeRef!.Code);

        var forgedInWorldHuge = new PlayerRoadCommitRequest
        {
            AnchorPoint = new Vector2(0f, 0f),
            CoarsePath = new List<Vector2> { new(-3000f, -3000f), new(3000f, 3000f) },
        };
        Assert.False(PlayerRoadVerifier.PreValidateRequestBounds(forgedInWorldHuge, enabled, out RoadExtensionRefusal? hugeRef));
        Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, hugeRef!.Code);

        // Even with MaxExtensionLength == 0 (Free Build), huge cross-world span is capped at MaxBoundedRequestExtentMeters.
        Assert.False(PlayerRoadVerifier.PreValidateRequestBounds(forgedInWorldHuge, enabled.ForFreeBuild(), out RoadExtensionRefusal? freeHugeRef));
        Assert.Equal(RoadExtensionRefusalCode.InvalidPath, freeHugeRef!.Code);

        // Disabled config refuses immediately before any work.
        var smallValid = new PlayerRoadCommitRequest
        {
            AnchorPoint = new Vector2(0f, 0f),
            CoarsePath = new List<Vector2> { new(0f, 0f), new(0f, 20f) },
        };
        Assert.False(PlayerRoadVerifier.PreValidateRequestBounds(smallValid, disabled, out RoadExtensionRefusal? offRef));
        Assert.Equal(RoadExtensionRefusalCode.Disabled, offRef!.Code);
        Assert.True(PlayerRoadVerifier.PreValidateRequestBounds(smallValid, enabled, out _));

        // Snapshot center clamped strictly within MaxAllowedRadius of server-verified player position.
        Vector2 playerPos = new(100f, 100f);
        Vector2 clamped = PlayerRoadSnapshot.ClampCenterToPlayer(new Vector2(9000f, 100f), playerPos, enabled);
        float maxRadius = PlayerRoadSnapshot.MaxAllowedRadius(enabled);
        Assert.InRange(Vector2.Distance(playerPos, clamped), maxRadius - 0.1f, maxRadius + 0.1f);
    }

    // ---- ManualRoads admission & hidden staged island protection on rollback ----

    [Fact]
    public void CommitVerifiedPlanEnforcesManualRoadsAdmissionAndProtectsHiddenStagedWrites()
    {
        RoadRules rules = RoadRules.Plain;
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        var settings = PlayerRoadSettings.Default with { Enabled = true, CostMultiplier = 0f };
        var req = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:admit",
            PeerId = 1L,
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            CoarsePath = new List<Vector2> { new(0f, 0f), new(0f, 10f), new(0f, 20f), new(0f, 30f), new(0f, 40f) },
            ConfirmOwnZones = true,
        };
        var input = new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = rules,
            Settings = settings,
            Island = island,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island),
            IslandHasNetwork = true,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 5000L,
        };
        PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(req, input);
        Assert.True(verified.Accepted, verified.Refusal?.Message);

        // Hide staged island tag 7 and commit a distant road under tag 7: CommitVerifiedPlan MUST refuse while hidden staged work exists!
        CrossIslandReads.Hide(7);
        try
        {
            CrossIslandReads.On(7, () =>
            {
                RoadSpatialGrid.CommitLevelled(
                    new List<Vector2> { new(512f, 0f), new(540f, 0f), new(570f, 0f) },
                    new List<float> { 40f, 40f, 40f }, 4f);
                return true;
            });

            bool committedWhileHidden = PlayerRoadVerifier.CommitVerifiedPlan(
                verified, "steam:admit", input.IslandKey, 5001L, rules,
                out _, out RoadExtensionRefusal? hiddenRefusal, out _);
            Assert.False(committedWhileHidden);
            Assert.Equal(RoadExtensionRefusalCode.IslandStaging, hiddenRefusal!.Code);

            // Hidden staged road under tag 7 remains intact!
            Assert.True(CrossIslandReads.On(7, () => RoadSpatialGrid.TryGetRoadHeightWithin(new Vector2(540f, 0f), 4f, out _)));
        }
        finally
        {
            CrossIslandReads.Show(7);
            CrossIslandReads.EndStaging();
        }

        // Once no staged island is hidden, CommitVerifiedPlan runs through ManualRoads.TryRunAdmitted holding Busy!
        bool busyObservedDuringAppend = false;
        RoadNetworkGenerator.ManualRoadRecordedForTests = () => busyObservedDuringAppend = ManualRoads.Busy;
        try
        {
            bool ok = PlayerRoadVerifier.CommitVerifiedPlan(
                verified, "steam:admit", input.IslandKey, 5002L, rules,
                out _, out RoadExtensionRefusal? commitRefusal, out _);
            Assert.True(ok, commitRefusal?.Message);
            Assert.True(busyObservedDuringAppend);
            Assert.False(ManualRoads.Busy);
        }
        finally
        {
            RoadNetworkGenerator.ManualRoadRecordedForTests = null;
        }
    }

    // ---- Thread-scoped NetworkCutoff.AvoidWhilePlanning concurrency ----

    [Fact]
    public async System.Threading.Tasks.Task NetworkCutoffAvoidWhilePlanningIsThreadScopedAcrossConcurrentInterleaving()
    {
        var zoneA = new Vector2s(11, 22);
        var zoneB = new Vector2s(33, 44);
        var baseZone = new Vector2s(55, 66);

        NetworkCutoff.SnapshotWorld(new[] { baseZone });
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        try
        {
            Assert.True(NetworkCutoff.Avoids(baseZone));
            Assert.False(NetworkCutoff.Avoids(zoneA));
            Assert.False(NetworkCutoff.Avoids(zoneB));

            using var aEntered = new System.Threading.ManualResetEventSlim(false);
            using var bEntered = new System.Threading.ManualResetEventSlim(false);
            using var letALeave = new System.Threading.ManualResetEventSlim(false);
            using var aLeft = new System.Threading.ManualResetEventSlim(false);
            using var letBLeave = new System.Threading.ManualResetEventSlim(false);

            bool aSeesA = false, aSeesB = true, aSeesBase = true;
            bool bSeesBBeforeALeaves = false, bSeesABeforeALeaves = true;
            bool bSeesBAfterALeaves = false, bSeesAAfterALeaves = true;
            bool bSeesBaseAfterBLeaves = false, bSeesAAfterBLeaves = true;

            var taskA = System.Threading.Tasks.Task.Run(() =>
            {
                using (NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { zoneA }, 4f))
                {
                    aEntered.Set();
                    bEntered.Wait(5000);
                    aSeesA = NetworkCutoff.Avoids(zoneA);
                    aSeesB = NetworkCutoff.Avoids(zoneB);
                    aSeesBase = NetworkCutoff.Avoids(baseZone);
                    letALeave.Wait(5000);
                }
                aLeft.Set();
            });

            var taskB = System.Threading.Tasks.Task.Run(() =>
            {
                aEntered.Wait(5000);
                using (NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { zoneB }, 4f))
                {
                    bSeesBBeforeALeaves = NetworkCutoff.Avoids(zoneB);
                    bSeesABeforeALeaves = NetworkCutoff.Avoids(zoneA);
                    bEntered.Set();
                    letALeave.Set();
                    aLeft.Wait(5000);
                    bSeesBAfterALeaves = NetworkCutoff.Avoids(zoneB);
                    bSeesAAfterALeaves = NetworkCutoff.Avoids(zoneA);
                    letBLeave.Wait(5000);
                }
                bSeesBaseAfterBLeaves = NetworkCutoff.Avoids(baseZone);
                bSeesAAfterBLeaves = NetworkCutoff.Avoids(zoneA);
            });

            letBLeave.Set();
            await System.Threading.Tasks.Task.WhenAll(taskA, taskB);

            Assert.True(aSeesA);
            Assert.False(aSeesB);
            Assert.False(aSeesBase);
            Assert.True(bSeesBBeforeALeaves);
            Assert.False(bSeesABeforeALeaves);
            Assert.True(bSeesBAfterALeaves);
            Assert.False(bSeesAAfterALeaves);
            Assert.True(bSeesBaseAfterBLeaves);
            Assert.False(bSeesAAfterBLeaves);

            // Main thread baseline stayed untouched throughout and after both workers exited.
            Assert.True(NetworkCutoff.Avoids(baseZone));
            Assert.False(NetworkCutoff.Avoids(zoneA));
            Assert.False(NetworkCutoff.Avoids(zoneB));
        }
        finally
        {
            NetworkCutoff.Forget();
        }
    }

    // ---- Initial server policy & Weathered sync to default clients ----

    [Fact]
    public void PolicySyncRecordDeliversServerEnabledAndWeatheredToDefaultClient()
    {
        PlayerRoadSettings.OverrideForTests = PlayerRoadSettings.Default with
        {
            Enabled = false,
            MaxExtensionLength = 420f,
            RequireCraftingStation = false,
        };
        PlayerRoadSettings.WeatheredOverrideForTests = true;
        byte[] payload = PlayerRoadSettings.SerializePolicyRecord();

        // Switch to client context with local defaults (Enabled == true, Weathered == false, RequireCraftingStation == true).
        PlayerRoadSettings.OverrideForTests = null;
        PlayerRoadSettings.WeatheredOverrideForTests = null;
        PlayerRoadSettings.Reset();
        ZNet.instance!.Server = false;

        Assert.True(PlayerRoadSettings.Current.Enabled);
        Assert.False(PlayerRoadSettings.Weathered);
        Assert.True(PlayerRoadSettings.Current.RequireCraftingStation);

        PlayerRoadSettings.ApplyPolicyRecord(payload);
        Assert.False(PlayerRoadSettings.Current.Enabled);
        Assert.Equal(420f, PlayerRoadSettings.Current.MaxExtensionLength);
        Assert.False(PlayerRoadSettings.Current.RequireCraftingStation);
        Assert.True(PlayerRoadSettings.Weathered);
    }

    // ---- Refusal message translation & remote FreeBuild caps ----

    [Fact]
    public void TranslatePlannerRefusalHandlesNetworkMovedAndBridgeKitRefusalsAccurately()
    {
        Vector2 origin = new(0f, 0f);
        // Network changed while planning must NOT be shadowed by ForeignBuildOrWard's "changed" match!
        RoadExtensionRefusal moved = RoadExtensionMessages.TranslatePlannerRefusal(
            "the road network changed while this road was planned", null, origin);
        Assert.Equal(RoadExtensionRefusalCode.NetworkChanged, moved.Code);

        // Bridge kit / unsupported channel refusal must map to WaterOrBridgeLimit, NOT EarthworkTooDeep!
        RoadExtensionRefusal kit = RoadExtensionMessages.TranslatePlannerRefusal(
            "no bridge kit fits this deep water channel cut", new Vector2(10f, 10f), origin);
        Assert.Equal(RoadExtensionRefusalCode.WaterOrBridgeLimit, kit.Code);

        // Unreadable world/location error surfaces cleanly.
        RoadExtensionRefusal unread = RoadExtensionMessages.TranslatePlannerRefusal(
            "road record could not be read", null, origin);
        Assert.Equal(RoadExtensionRefusalCode.AuthorizerRefused, unread.Code);
        Assert.Contains("could not be read", unread.Message);

        // Remote FreeBuild waives cost & station while keeping server safety caps.
        PlayerRoadSettings server = PlayerRoadSettings.Default with
        {
            Enabled = true,
            MaxExtensionLength = 350f,
            MaxChainDepthFromGenerated = 500f,
            MaxMetersPerPlayer = 1500f,
            MaxMetersPerIsland = 2500f,
            CooldownSeconds = 180,
            RequireCraftingStation = true,
            CostMultiplier = 1.5f,
        };
        PlayerRoadSettings remoteFree = server.ForRemoteFreeBuild();
        Assert.Equal(0f, remoteFree.CostMultiplier);
        Assert.False(remoteFree.RequireCraftingStation);
        Assert.Equal(350f, remoteFree.MaxExtensionLength);
        Assert.Equal(500f, remoteFree.MaxChainDepthFromGenerated);
        Assert.Equal(1500f, remoteFree.MaxMetersPerPlayer);
        Assert.Equal(2500f, remoteFree.MaxMetersPerIsland);
        Assert.Equal(180, remoteFree.CooldownSeconds);
    }

    // ---- Full built route length including bridge deck spans ----

    private sealed class ChannelBridgeWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            // Flat 40 m island with a 48 m wide water channel between z = 16 and z = 64 (bed height 2 m).
            if (wy > 16f && wy < 64f) return 2f;
            return 40f;
        }
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    [Fact]
    public void BridgeSpanLengthCountsAgainstExtensionCapQuotasAndLedgerWhilePricingSeparately()
    {
        RoadRules rules = RoadRules.Plain with { BridgeEndsToWater = true };
        var channelWorld = new ChannelBridgeWorld();
        _scope.WithWorld(channelWorld).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();

        // Seed base road along z = 0 from x = -80 to x = 80 at height 40.
        var basePts = new List<Vector2>();
        for (float x = -80f; x <= 80f; x += 2f) basePts.Add(new Vector2(x, 0f));
        RoadSpatialGrid.CommitLevelled(basePts, basePts.ConvertAll(_ => 40f), 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        int ver = RoadSpatialGrid.RoadNetworkVersion;

        // 80 m route north from (0, 0) to (0, 80) crossing the 48 m water channel (z = 16..64) -> ~32 m land + ~48 m bridge = ~80 m built!
        var coarse = new List<Vector2>();
        for (float z = 0f; z <= 80f; z += 8f) coarse.Add(new Vector2(0f, z));

        var req = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:bridge6232",
            PeerId = 1L,
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = coarse[0],
            GuideMarks = new List<Vector2> { coarse[0], coarse[coarse.Count - 1] },
            CoarsePath = coarse,
            ConfirmOwnZones = true,
        };

        // 1. A 65 m extension cap MUST REFUSE this ~80 m route (even though land alone is ~32 m)!
        PlayerRoadSettings cap65 = PlayerRoadSettings.Default with
        {
            Enabled = true,
            MaxExtensionLength = 65f,
            MaxChainDepthFromGenerated = 0f,
            MaxMetersPerPlayer = 0f,
            MaxMetersPerIsland = 0f,
            CooldownSeconds = 0,
        };
        PlayerRoadVerificationResult refusedCap = PlayerRoadVerifier.VerifyCoarsePath(req, new PlayerRoadVerificationInput
        {
            World = channelWorld,
            Rules = rules,
            Settings = cap65,
            Island = null,
            IslandKey = "island:bridge-test",
            IslandHasNetwork = true,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 6000L,
        });
        Assert.False(refusedCap.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, refusedCap.Refusal!.Code);

        // 2. A 40 m player quota MUST ALSO REFUSE this ~80 m route!
        PlayerRoadSettings quota40 = cap65 with { MaxExtensionLength = 120f, MaxMetersPerPlayer = 40f };
        PlayerRoadVerificationResult refusedQuota = PlayerRoadVerifier.VerifyCoarsePath(req, new PlayerRoadVerificationInput
        {
            World = channelWorld,
            Rules = rules,
            Settings = quota40,
            Island = null,
            IslandKey = "island:bridge-test",
            IslandHasNetwork = true,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 6000L,
        });
        Assert.False(refusedQuota.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.QuotaPlayerExceeded, refusedQuota.Refusal!.Code);

        // 3. With a 120 m cap & 200 m quota, it passes, records the full ~80 m in verifier/cost/ledger,
        // and prices ONLY the ~32 m of land roadbed for roadbed stone (not double-charging across the 48 m water gap)!
        PlayerRoadSettings allowed = cap65 with { MaxExtensionLength = 120f, MaxMetersPerPlayer = 200f, MaxMetersPerIsland = 200f };
        PlayerRoadVerificationResult ok = PlayerRoadVerifier.VerifyCoarsePath(req, new PlayerRoadVerificationInput
        {
            World = channelWorld,
            Rules = rules,
            Settings = allowed,
            Island = null,
            IslandKey = "island:bridge-test",
            IslandHasNetwork = true,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 6000L,
        });
        Assert.True(ok.Accepted, ok.Refusal?.Message);
        Assert.True(ok.BridgeCount >= 1);
        Assert.InRange(ok.LengthMeters, 72f, 92f);
        Assert.Equal(ok.LengthMeters, ok.Cost!.TotalLengthMeters, 2);
        // Land roadbed alone (~32 m) is priced separately from the solved bridge & stair piece recipes (no double-charging across the 48 m water gap).
        PlayerRoadCostBreakdown landOnly = PlayerRoadCost.ComputeFromPlan(
            ok.Plan!.Paths, Array.Empty<RoadCrossing>(), Array.Empty<RoadStairSpan>(), channelWorld, 1.0f, null, rules);
        Assert.True(landOnly.TotalLengthMeters < ok.LengthMeters - 30f);
        Assert.True(ok.Cost.Items.Sum(i => i.Count) > landOnly.Items.Sum(i => i.Count));

        Assert.True(PlayerRoadVerifier.CommitVerifiedPlan(
            ok, "steam:bridge6232", "island:bridge-test", 6001L, rules,
            out PlayerExtensionRecord? rec, out RoadExtensionRefusal? commitErr, out _), commitErr?.Message);
        Assert.InRange(rec!.LengthMeters, 72f, 92f);
        Assert.Equal(ok.VerifiedIslandKey, rec.IslandKey);
        Assert.Equal(rec.LengthMeters, PlayerRoadLedger.PlayerMetersUsed("steam:bridge6232"), 2);
        Assert.Equal(rec.LengthMeters, PlayerRoadLedger.IslandMetersUsed(rec.IslandKey), 2);
    }

    // ---- Spatial bucket index parity for TryDistanceToGeneratedRoad ----

    [Fact]
    public void TryDistanceToGeneratedRoadSpatialIndexMatchesBruteForceExactly()
    {
        RoadSpatialGrid.Clear();
        var genVerts = new List<Vector2>();
        for (int r = 0; r < 25; r++)
        {
            float bx = (r % 5) * 180f - 360f;
            float bz = (r / 5) * 180f - 360f;
            var pts = new List<Vector2>();
            for (int i = 0; i < 40; i++)
            {
                var p = new Vector2(bx + i * 3f, bz + Mathf.Sin(i * 0.2f) * 5f);
                pts.Add(p);
                genVerts.Add(p);
            }
            var path = new RoadSpatialGrid.PlannedPath(pts, pts.ConvertAll(_ => 40f), pts.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 120f, false);
            RoadSpatialGrid.RecordLaid(new[] { path }, $"gen-{r}", manual: false, committed: 120f);
        }

        // Also record a manual road right at (0, 0) that MUST be ignored by TryDistanceToGeneratedRoad!
        var manualPts = new List<Vector2> { new(10f, 10f), new(14f, 10f), new(18f, 10f) };
        RoadSpatialGrid.RecordLaid(
            new[] { new RoadSpatialGrid.PlannedPath(manualPts, manualPts.ConvertAll(_ => 40f), manualPts.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 8f, false) },
            "manual-1", manual: true, committed: 8f);

        var probes = new[] { new Vector2(12f, 10f), new Vector2(-250f, 115f), new Vector2(600f, -450f), new Vector2(0f, 0f) };
        foreach (Vector2 probe in probes)
        {
            float brute = genVerts.Min(v => Vector2.Distance(v, probe));
            Assert.True(RoadSpatialGrid.TryDistanceToGeneratedRoad(probe, out float indexed));
            Assert.InRange(Mathf.Abs(indexed - brute), 0f, 0.001f);
        }

        RoadSpatialGrid.Clear();
        Assert.False(RoadSpatialGrid.TryDistanceToGeneratedRoad(new Vector2(0f, 0f), out _));
    }

    // ---- Island accounting derived from verified route geometry ----

    [Fact]
    public void RouteIslandKeyIsDerivedFromVerifiedGeometryNotRawClientAnchor()
    {
        var islandA = new Island
        {
            Id = 1,
            CellSize = 8,
            Center = new Vector2(0f, 0f),
            Min = new Vector2(-80f, -80f),
            Max = new Vector2(80f, 80f)
        };
        for (int x = -10; x <= 10; x++)
            for (int z = -10; z <= 10; z++)
                islandA.Cells.Add(new Vector2Int(x, z));

        var islandB = new Island
        {
            Id = 2,
            CellSize = 8,
            Center = new Vector2(320f, 0f),
            Min = new Vector2(240f, -80f),
            Max = new Vector2(400f, 80f)
        };
        for (int x = 30; x <= 50; x++)
            for (int z = -10; z <= 10; z++)
                islandB.Cells.Add(new Vector2Int(x, z));

        Island? Resolve(Vector2 p) =>
            PlayerRoadPolicy.ContainsPointWithCoastMargin(islandA, p) ? islandA
            : PlayerRoadPolicy.ContainsPointWithCoastMargin(islandB, p) ? islandB
            : null;

        var pathOnA = new RoadSpatialGrid.PlannedPath(
            new List<Vector2> { new(0f, 0f), new(10f, 0f) },
            new List<float> { 40f, 40f },
            new List<RoadPointDebugInfo> { default, default }, 4f, 10f, false);
        var pathOnB = new RoadSpatialGrid.PlannedPath(
            new List<Vector2> { new(300f, 0f), new(360f, 0f) },
            new List<float> { 40f, 40f },
            new List<RoadPointDebugInfo> { default, default }, 4f, 60f, false);

        // Route built purely on Island B with submitted anchor on Island A MUST charge Island B!
        string pureB = PlayerRoadPolicy.ResolveRouteIslandKey(
            RoadRules.Plain, new[] { pathOnB }, fallbackPoint: new Vector2(0f, 0f), knownIsland: islandA, islandResolver: Resolve);
        Assert.Equal(PlayerRoadLedger.IslandKeyOf(islandB), pureB);

        // Cross-island bridge with 10 m land on Island A and 60 m land on Island B charges majority-land Island B!
        string crossBridge = PlayerRoadPolicy.ResolveRouteIslandKey(
            RoadRules.Plain, new[] { pathOnA, pathOnB }, fallbackPoint: new Vector2(0f, 0f), knownIsland: islandA, islandResolver: Resolve);
        Assert.Equal(PlayerRoadLedger.IslandKeyOf(islandB), crossBridge);

        // Route entirely on Island A fast-paths cleanly to Island A!
        string pureA = PlayerRoadPolicy.ResolveRouteIslandKey(
            RoadRules.Plain, new[] { pathOnA }, fallbackPoint: new Vector2(0f, 0f), knownIsland: islandA, islandResolver: Resolve);
        Assert.Equal(PlayerRoadLedger.IslandKeyOf(islandA), pureA);
    }

    // ---- Forged CoarsePath refusal (reject, never protect) ----

    private sealed class ForgedHazardWorld : WorldGenerator
    {
        private readonly string _kind;
        public ForgedHazardWorld(string kind) => _kind = kind;
        public override float GetHeight(float wx, float wy)
        {
            return _kind switch
            {
                "cliff" => wy >= 30f ? 100f : 40f,
                "ridge" => Mathf.Abs(wy - 36f) < 6f ? 90f : 40f,
                "deepwater" => wy >= 20f && wy <= 65f ? 0f : 40f,
                _ => 40f,
            };
        }
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    [Theory]
    [InlineData("cliff")]
    [InlineData("ridge")]
    [InlineData("deepwater")]
    public void ForgedCoarsePathsOverCliffRidgeWaterAndOutOfWorldAreRefusedWithZeroGridMutation(string hazard)
    {
        RoadRules rules = RoadRules.Plain;
        var hazardWorld = new ForgedHazardWorld(hazard);
        _scope.WithWorld(hazardWorld).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();

        var basePts = new List<Vector2>();
        for (float x = -80f; x <= 80f; x += 2f) basePts.Add(new Vector2(x, 0f));
        RoadSpatialGrid.CommitLevelled(basePts, basePts.ConvertAll(_ => 40f), 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        int verBefore = RoadSpatialGrid.RoadNetworkVersion;
        int recordsBefore = RoadSpatialGrid.StoredPointRecords;

        var forgedCoarse = new List<Vector2>();
        for (float z = 0f; z <= 80f; z += 8f) forgedCoarse.Add(new Vector2(0f, z));

        PlayerRoadSettings settings = PlayerRoadSettings.Default with
        {
            Enabled = true,
            MaxChainDepthFromGenerated = 0f,
            CooldownSeconds = 0,
        };
        var req = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:forger",
            PeerId = 99L,
            NetworkVersion = verBefore,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = forgedCoarse[0],
            GuideMarks = new List<Vector2> { forgedCoarse[0], forgedCoarse[forgedCoarse.Count - 1] },
            CoarsePath = forgedCoarse,
            ConfirmOwnZones = true,
        };

        PlayerRoadVerificationResult res = PlayerRoadVerifier.VerifyCoarsePath(req, new PlayerRoadVerificationInput
        {
            World = hazardWorld,
            Rules = rules,
            Settings = settings,
            Island = null,
            IslandKey = "island:hazard",
            IslandHasNetwork = true,
            ExpectedNetworkVersion = verBefore,
            NowUnixUtc = 7000L,
        });

        Assert.False(res.Accepted);
        Assert.NotNull(res.Refusal);
        Assert.Equal(verBefore, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(recordsBefore, RoadSpatialGrid.StoredPointRecords);
    }

    // ---- Player-placed Construction Yard validation & YardPosition round-trip ----

    private sealed class PondYardWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => (x > 60f && x < 80f && z > 2f) ? 2f : 40f;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    [Fact]
    public void YardPlacementAcceptsWithinMaxDistanceOfRouteAndRefusesFarPoint()
    {
        var pondWorld = new PondYardWorld();
        var route = new List<Vector2> { new(0f, 0f), new(100f, 0f) };

        Assert.Equal(4f, PlayerRoadPolicy.MaxYardDistanceFromRoad);

        // 0 m directly on the segment midpoint -> accepted.
        Assert.True(PlayerRoadPolicy.IsValidYardPlacement(new Vector2(50f, 0f), route, pondWorld, out float d0));
        Assert.InRange(d0, 0f, 0.001f);

        // 3 m laterally off the segment midpoint -> accepted (segment distance, not just vertices).
        Assert.True(PlayerRoadPolicy.IsValidYardPlacement(new Vector2(50f, 3f), route, pondWorld, out float d3));
        Assert.InRange(d3, 2.99f, 3.01f);

        // Exact 4 m boundary -> accepted.
        Assert.True(PlayerRoadPolicy.IsValidYardPlacement(new Vector2(50f, 4f), route, pondWorld, out float d4));
        Assert.InRange(d4, 3.99f, 4.01f);

        // 6 m away with 0 m radius -> refused, but with 2.2 m yard radius (edge 3.8 m from road, center 6 m) -> accepted.
        Assert.False(PlayerRoadPolicy.IsValidYardPlacement(new Vector2(50f, 6f), route, pondWorld, out float d6));
        Assert.InRange(d6, 5.99f, 6.01f);
        Assert.True(PlayerRoadPolicy.IsValidYardPlacement(new Vector2(50f, 6f), route, pondWorld, out float d6Center, yardRadius: 2.2f));
        Assert.InRange(d6Center, 5.99f, 6.01f);

        // Over water within 3 m of the road -> refused.
        Assert.False(PlayerRoadPolicy.IsValidYardPlacement(new Vector2(70f, 3f), route, pondWorld, out float dWater));
        Assert.InRange(dWater, 2.99f, 3.01f);

        // Out of world -> refused.
        Assert.False(PlayerRoadPolicy.IsValidYardPlacement(new Vector2(20000f, 0f), route, pondWorld, out _));

        // YardPosition serialization round-trip (both present and null).
        var withYard = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:yard1",
            PeerId = 7L,
            RequestId = 3,
            NetworkVersion = 11,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(100f, 0f) },
            CoarsePath = route,
            UseConstructionYard = true,
            ConfirmOwnZones = false,
            YardPosition = new Vector2(50f, 8.5f),
        };
        PlayerRoadCommitRequest decodedWith = PlayerRoadCommitRequest.Deserialize(withYard.Serialize(), withYard.PlayerId, withYard.PeerId);
        Assert.Equal(withYard.YardPosition, decodedWith.YardPosition);
        Assert.True(decodedWith.UseConstructionYard);

        var withoutYard = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:yard2",
            PeerId = 8L,
            RequestId = 4,
            NetworkVersion = 11,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(100f, 0f) },
            CoarsePath = route,
            UseConstructionYard = false,
            YardPosition = null,
        };
        PlayerRoadCommitRequest decodedWithout = PlayerRoadCommitRequest.Deserialize(withoutYard.Serialize(), withoutYard.PlayerId, withoutYard.PeerId);
        Assert.Null(decodedWithout.YardPosition);
    }

    // ---- Player self-undo grace window, single-latest invariant, paid materials, and dependency guard ----

    [Fact]
    public void PlayerSelfUndoWindowEnforcesDisabledUnlimitedExpirySingleLatestAndDependencyGuard()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        var settings = new PlayerRoadSettings
        {
            Enabled = true,
            MaxExtensionLength = 350f,
            MaxChainDepthFromGenerated = 500f,
            CooldownSeconds = 0,
            PlayerUndoWindowSeconds = 300,
        };

        PlayerExtensionRecord BuildSpur(string playerId, List<Vector2> coarse, long timestamp, string paidMaterials)
        {
            int curVer = RoadSpatialGrid.RoadNetworkVersion;
            var req = new PlayerRoadCommitRequest
            {
                PlayerId = playerId,
                PeerId = 1L,
                NetworkVersion = curVer,
                Mode = PlayerRoadMode.OutwardFromRoad,
                AnchorPoint = coarse[0],
                GuideMarks = new List<Vector2> { coarse[0], coarse[coarse.Count - 1] },
                CoarsePath = coarse,
                ConfirmOwnZones = true,
            };
            var input = new PlayerRoadVerificationInput
            {
                World = _world,
                Rules = RoadRules.Plain,
                Settings = settings,
                Island = island,
                IslandKey = PlayerRoadLedger.IslandKeyOf(island),
                IslandHasNetwork = true,
                ExpectedNetworkVersion = curVer,
                NowUnixUtc = timestamp,
            };
            PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(req, input);
            Assert.True(verified.Accepted, verified.Refusal?.Message);
            Assert.True(PlayerRoadVerifier.CommitVerifiedPlan(
                verified, playerId, input.IslandKey, timestamp, RoadRules.Plain,
                out PlayerExtensionRecord? rec, out RoadExtensionRefusal? err, out _, paidMaterials), err?.Message);
            Assert.NotNull(rec);
            Assert.True(rec!.CommitId > 0);
            return rec;
        }

        // 1. Build survival road #1 by p1 (paid materials) and FreeBuild road #2 by p1 (empty paid materials).
        var spur1 = new List<Vector2>();
        for (float z = 0f; z <= 64f; z += 8f) spur1.Add(new Vector2(0f, z));
        PlayerExtensionRecord r1 = BuildSpur("steam:p1", spur1, 5000L, "Stone:40,Wood:20");

        var spur2 = new List<Vector2>();
        for (float z = 0f; z <= 64f; z += 8f) spur2.Add(new Vector2(40f, z));
        PlayerExtensionRecord r2 = BuildSpur("steam:p1", spur2, 5010L, string.Empty);

        // Verify PaidMaterials binary serialization round-trip preserves survival materials and empty FreeBuild string.
        byte[] ledgerBytes = PlayerRoadLedger.Serialize();
        PlayerRoadLedger.Reset();
        PlayerRoadLedger.Load(ledgerBytes);
        Assert.True(PlayerRoadLedger.TryGet(r1.ExtensionId, out PlayerExtensionRecord loadedR1));
        Assert.Equal("Stone:40,Wood:20", loadedR1.PaidMaterials);
        Assert.True(PlayerRoadLedger.TryGet(r2.ExtensionId, out PlayerExtensionRecord loadedR2));
        Assert.Equal(string.Empty, loadedR2.PaidMaterials);

        // 2. Window = -1 disables player self-undo.
        Assert.False(PlayerRoadLedger.TryGetEligibleSelfUndo("steam:p1", 5020L, windowSeconds: -1, out _, out string disabledMsg));
        Assert.Contains("disabled", disabledMsg, StringComparison.OrdinalIgnoreCase);

        // 3. Window = 0 allows unlimited time for the player's single latest road (r2).
        Assert.True(PlayerRoadLedger.TryGetEligibleSelfUndo("steam:p1", 999999L, windowSeconds: 0, out PlayerExtensionRecord unlimRec, out _));
        Assert.Equal(r2.CommitId, unlimRec.CommitId);

        // 4. Window = 300 s accepts at exactly +300 s and refuses at +301 s.
        Assert.True(PlayerRoadLedger.TryGetEligibleSelfUndo("steam:p1", 5310L, windowSeconds: 300, out PlayerExtensionRecord inWinRec, out _));
        Assert.Equal(r2.CommitId, inWinRec.CommitId);
        Assert.Equal(string.Empty, inWinRec.PaidMaterials); // FreeBuild road carries no refund materials.
        Assert.False(PlayerRoadLedger.TryGetEligibleSelfUndo("steam:p1", 5311L, windowSeconds: 300, out _, out string expiredMsg));
        Assert.Contains("expired", expiredMsg, StringComparison.OrdinalIgnoreCase);

        // 5. Reverting r2 succeeds, and p1 cannot chain-undo older r1 afterwards.
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(r2.CommitId, RoadRules.Plain, out _, out string revErr), revErr);
        Assert.False(PlayerRoadLedger.TryGetEligibleSelfUndo("steam:p1", 5020L, windowSeconds: 300, out _, out string noChainMsg));
        Assert.Contains("No recent road", noChainMsg, StringComparison.OrdinalIgnoreCase);

        // 6. Dependency guard blocks self-undo when another road joined onto it.
        var spur3 = new List<Vector2>();
        for (float z = 0f; z <= 64f; z += 8f) spur3.Add(new Vector2(-40f, z));
        PlayerExtensionRecord r3 = BuildSpur("steam:p2", spur3, 5020L, "Stone:48,Wood:12");

        var branch4 = new List<Vector2>();
        for (float x = -40f; x <= -8f; x += 8f) branch4.Add(new Vector2(x, 48f));
        PlayerExtensionRecord r4 = BuildSpur("steam:p3", branch4, 5025L, "Stone:24,Wood:8");

        Assert.True(PlayerRoadLedger.TryGetEligibleSelfUndo("steam:p2", 5030L, windowSeconds: 300, out PlayerExtensionRecord p2Latest, out _));
        Assert.Equal(r3.CommitId, p2Latest.CommitId);
        Assert.Equal("Stone:48,Wood:12", p2Latest.PaidMaterials);

        Assert.False(RoadNetworkCommitLog.TryRevertCommit(p2Latest.CommitId, RoadRules.Plain, out _, out string depErr));
        Assert.Contains($"#{r4.CommitId}", depErr);
        Assert.NotEqual(ver, RoadSpatialGrid.RoadNetworkVersion);
    }

    // ---- Construction Yard compact diameter, scaled pile capacity, pavers, and live fill visual state ----

    [Fact]
    public void ConstructionYardLayoutScalesCompactDiameterCapacityPaversAndPileFillCleanly()
    {
        // Vanilla pile prefab mapping.
        Assert.Equal("stone_pile", PlayerRoadYardLayout.PilePrefabForMaterial("Stone"));
        Assert.Equal("wood_stack", PlayerRoadYardLayout.PilePrefabForMaterial("Wood"));
        Assert.Equal("blackmarble_pile", PlayerRoadYardLayout.PilePrefabForMaterial("BlackMarble"));
        Assert.Equal("iron_pile", PlayerRoadYardLayout.PilePrefabForMaterial("Iron"));
        Assert.Equal("copper_pile", PlayerRoadYardLayout.PilePrefabForMaterial("Copper"));
        Assert.Equal("grausten_pile", PlayerRoadYardLayout.PilePrefabForMaterial("Grausten"));
        Assert.Equal("piece_chest_wood", PlayerRoadYardLayout.PilePrefabForMaterial("Resin"));

        // 1. Small road (100 Stone -> 2 slots @ 50/pile): 4.4 m diameter, 6 posts, 0 visible piles at 0 deposited, 4x1 chest.
        var smallReq = new Dictionary<string, int> { ["Stone"] = 100 };
        PlayerRoadYardPlan emptySmall = PlayerRoadYardLayout.Compute(smallReq, new Dictionary<string, int>());
        Assert.Equal(PlayerRoadYardLayout.SmallDiameter, emptySmall.Diameter);
        Assert.Equal(6, emptySmall.PostCount);
        Assert.Equal(50, emptySmall.UnitsPerPile);
        Assert.Equal(2, emptySmall.PileSlots.Count);
        Assert.Equal(0, emptySmall.VisiblePileCount);
        Assert.Equal(4, emptySmall.ContainerWidth);
        Assert.Equal(1, emptySmall.ContainerHeight);

        // Partial deposit (75 / 100 Stone): pile 0 full (scale 1.0), pile 1 half-full (0.42 < scale < 1.0).
        PlayerRoadYardPlan partialSmall = PlayerRoadYardLayout.Compute(smallReq, new Dictionary<string, int> { ["Stone"] = 75 });
        Assert.Equal(2, partialSmall.VisiblePileCount);
        Assert.Equal(1.0f, partialSmall.PileSlots[0].Scale, 3);
        Assert.InRange(partialSmall.PileSlots[1].Scale, 0.65f, 0.78f);

        // 2. Medium project (200 Stone + 100 Wood -> 6 slots @ 50/pile): 6.0 m diameter, 8 posts.
        var medReq = new Dictionary<string, int> { ["Stone"] = 200, ["Wood"] = 100 };
        PlayerRoadYardPlan medPlan = PlayerRoadYardLayout.Compute(medReq, medReq);
        Assert.Equal(PlayerRoadYardLayout.MediumDiameter, medPlan.Diameter);
        Assert.Equal(8, medPlan.PostCount);
        Assert.Equal(50, medPlan.UnitsPerPile);
        Assert.Equal(6, medPlan.VisiblePileCount);
        Assert.Equal(4, medPlan.PileSlots.Count(s => s.VisualPrefab == "stone_pile"));
        Assert.Equal(2, medPlan.PileSlots.Count(s => s.VisualPrefab == "wood_stack"));

        // 3. Large megaproject (4000 Stone + 1500 Wood + 200 Iron): caps at <= MaxVisualPiles (8) & <= LargeDiameter (7.6 m) by scaling UnitsPerPile!
        var hugeReq = new Dictionary<string, int> { ["Stone"] = 4000, ["Wood"] = 1500, ["Iron"] = 200 };
        PlayerRoadYardPlan hugePlan = PlayerRoadYardLayout.Compute(hugeReq, hugeReq);
        Assert.True(hugePlan.Diameter <= PlayerRoadYardLayout.LargeDiameter);
        Assert.True(hugePlan.PileSlots.Count <= PlayerRoadYardLayout.MaxVisualPiles);
        Assert.True(hugePlan.UnitsPerPile > PlayerRoadYardLayout.BaseUnitsPerPile);
        Assert.Equal(hugePlan.PileSlots.Count, hugePlan.VisiblePileCount);
        Assert.Contains(hugePlan.PileSlots, s => s.MaterialPrefab == "Stone" && s.VisualPrefab == "stone_pile");
        Assert.Contains(hugePlan.PileSlots, s => s.MaterialPrefab == "Wood" && s.VisualPrefab == "wood_stack");
        Assert.Contains(hugePlan.PileSlots, s => s.MaterialPrefab == "Iron" && s.VisualPrefab == "iron_pile");
        Assert.Equal(8, hugePlan.ContainerWidth);
        Assert.Equal(6, hugePlan.ContainerHeight);

        // 4. Restrained, non-clipping barrel/crate staging accents (no chests; material piles prioritized) and opening rotates toward road.
        Assert.Empty(PlayerRoadYardLayout.ComputeStagingProps(medPlan, 0.05f));
        var medHalfProps = PlayerRoadYardLayout.ComputeStagingProps(medPlan, 0.50f);
        var medFullProps = PlayerRoadYardLayout.ComputeStagingProps(medPlan, 1.0f);
        Assert.InRange(medHalfProps.Count, 1, 2);
        Assert.InRange(medFullProps.Count, 1, 3);
        foreach (var prop in medFullProps)
        {
            Assert.DoesNotContain("piece_chest_wood", prop.PrefabCandidates);
            // Must never clip the parked Cart, any pile slot, or any perimeter post.
            Assert.False(Mathf.Abs(prop.LocalOffset.x) < 1.28f && prop.LocalOffset.y > -1.55f && prop.LocalOffset.y < 2.05f);
            foreach (var slot in medPlan.PileSlots)
                Assert.True(Vector2.Distance(prop.LocalOffset, slot.LocalOffset) >= 1.14f);
            foreach (var post in medPlan.PostOffsets)
                Assert.True(Vector2.Distance(prop.LocalOffset, post) >= 0.71f);
        }
        for (int a = 0; a < medFullProps.Count; a++)
            for (int b = a + 1; b < medFullProps.Count; b++)
                Assert.True(Vector2.Distance(medFullProps[a].LocalOffset, medFullProps[b].LocalOffset) >= 0.94f);

        float yawNorth = PlayerRoadYardLayout.ComputeYawTowardRoad(new Vector2(0f, 0f), new[] { new Vector2(0f, 10f), new Vector2(5f, 10f) });
        Assert.InRange(yawNorth, -1f, 1f);
        float yawEast = PlayerRoadYardLayout.ComputeYawTowardRoad(new Vector2(0f, 0f), new[] { new Vector2(10f, 0f), new Vector2(10f, 5f) });
        Assert.InRange(yawEast, 89f, 91f);

        // 5. Expiry countdown formatting matches human-readable hours/minutes/days.
        Assert.Equal("1d", PlayerRoadYardLayout.FormatExpiryRemaining(86400));
        Assert.Equal("2h 30m", PlayerRoadYardLayout.FormatExpiryRemaining(9000));
        Assert.Equal("15m", PlayerRoadYardLayout.FormatExpiryRemaining(900));
        Assert.Equal("<1m", PlayerRoadYardLayout.FormatExpiryRemaining(20));
    }

    [Fact]
    public void ConstructionYardContainerDimensionsScaleWithMaterialStacks()
    {
        // Tiny road (2 stacks: 30 Stone + 20 Wood + 2 spare = 4 slots) -> compact 4x1 chest.
        var tiny = PlayerRoadYardLayout.Compute(new Dictionary<string, int> { ["Stone"] = 30, ["Wood"] = 20 }, null);
        Assert.Equal(4, tiny.ContainerWidth);
        Assert.Equal(1, tiny.ContainerHeight);

        // Small road (5 stacks: 150 Stone + 100 Wood + 2 spare = 7 slots) -> 4x2 chest.
        var small = PlayerRoadYardLayout.Compute(new Dictionary<string, int> { ["Stone"] = 150, ["Wood"] = 100 }, null);
        Assert.Equal(4, small.ContainerWidth);
        Assert.Equal(2, small.ContainerHeight);

        // Medium road (10 stacks: 200 Stone + 250 Wood + 30 Iron = 4+5+1 + 2 spare = 12 slots) -> 6x2 chest.
        var med = PlayerRoadYardLayout.Compute(new Dictionary<string, int> { ["Stone"] = 200, ["Wood"] = 250, ["Iron"] = 30 }, null);
        Assert.Equal(6, med.ContainerWidth);
        Assert.Equal(2, med.ContainerHeight);

        // Larger road (14 stacks: 350 Stone + 350 Wood + 2 spare = 16 slots) -> 8x2 chest.
        var larger = PlayerRoadYardLayout.Compute(new Dictionary<string, int> { ["Stone"] = 350, ["Wood"] = 350 }, null);
        Assert.Equal(8, larger.ContainerWidth);
        Assert.Equal(2, larger.ContainerHeight);

        // Bridge highway (20 stacks: 500 Stone + 500 Wood + 2 spare = 22 slots) -> 8x3 chest.
        var bridge = PlayerRoadYardLayout.Compute(new Dictionary<string, int> { ["Stone"] = 500, ["Wood"] = 500 }, null);
        Assert.Equal(8, bridge.ContainerWidth);
        Assert.Equal(3, bridge.ContainerHeight);
    }

    // ---- Proximity-based own-build confirmation, yard refund pile exclusion, & yard-mode message UX ----

    [Fact]
    public void OwnBuildConfirmationUsesProximityNotWholeZoneAndIgnoresRefundPilesWhilePreservingForeignProtection()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true, CooldownSeconds = 0 };
        Island island = FlatIsland();
        string islandKey = PlayerRoadLedger.IslandKeyOf(island);

        // Straight 32 m spur along x = 0 from z = 0 to z = 32 (lies entirely inside zone (0, 0), which spans [-32..32] x [-32..32],
        // and touches zone (0, 1) at z = 32).
        var coarse = new List<Vector2> { new(0f, 0f), new(0f, 8f), new(0f, 16f), new(0f, 24f), new(0f, 32f) };
        Vector2s roadZone = ZoneSystem.GetZone(new Vector3(0f, 40f, 16f));

        PlayerRoadCommitRequest MakeReq(bool confirmOwn, bool useYard = false) => new()
        {
            PlayerId = "steam:prox",
            PeerId = 11L,
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 32f) },
            CoarsePath = coarse,
            UseConstructionYard = useYard,
            ConfirmOwnZones = confirmOwn,
        };

        PlayerRoadVerificationInput MakeInput(
            List<Vector2>? ownStructures = null,
            HashSet<Vector2s>? ownZones = null,
            HashSet<Vector2s>? foreignZones = null) => new()
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = island,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            OwnChangedZones = ownZones ?? new HashSet<Vector2s>(),
            OwnStructurePositions = ownStructures ?? new List<Vector2>(),
            ForeignAvoidedZones = foreignZones ?? new HashSet<Vector2s>(),
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 8000L,
        };

        // 1. Own structure 40 m away in the SAME 64x64 m zone -> must NOT trigger a false OwnBuildConfirmation!
        Vector2 farOwnInSameZone = new(40f, 16f);
        PlayerRoadVerificationResult farRes = PlayerRoadVerifier.VerifyCoarsePath(
            MakeReq(confirmOwn: false, useYard: true),
            MakeInput(
                ownStructures: new List<Vector2> { farOwnInSameZone },
                ownZones: new HashSet<Vector2s> { roadZone }));
        Assert.True(farRes.Accepted, farRes.Refusal?.Message);

        // 2. Own structure within 12 m (8 m E of road centerline at (8, 16)) -> MUST trigger OwnBuildConfirmation
        //    pointing to the actual structure and giving clear Construction Yard confirmation guidance!
        Vector2 nearOwn = new(8f, 16f);
        PlayerRoadVerificationResult nearYardRes = PlayerRoadVerifier.VerifyCoarsePath(
            MakeReq(confirmOwn: false, useYard: true),
            MakeInput(
                ownStructures: new List<Vector2> { farOwnInSameZone, nearOwn },
                ownZones: new HashSet<Vector2s> { roadZone }));
        Assert.False(nearYardRes.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.OwnBuildConfirmation, nearYardRes.Refusal!.Code);
        Assert.Equal(nearOwn, nearYardRes.Refusal.RefusalPoint);
        Assert.Contains("place the Construction Yard again to confirm", nearYardRes.Refusal.Message, StringComparison.OrdinalIgnoreCase);

        // Instant build mode keeps direct confirm-again wording.
        PlayerRoadVerificationResult nearInstantRes = PlayerRoadVerifier.VerifyCoarsePath(
            MakeReq(confirmOwn: false, useYard: false),
            MakeInput(ownStructures: new List<Vector2> { nearOwn }));
        Assert.False(nearInstantRes.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.OwnBuildConfirmation, nearInstantRes.Refusal!.Code);
        Assert.Contains("confirm again", nearInstantRes.Refusal.Message, StringComparison.OrdinalIgnoreCase);

        // 3. Re-submitting with ConfirmOwnZones = true accepts the near-own-structure route cleanly.
        PlayerRoadVerificationResult confirmedRes = PlayerRoadVerifier.VerifyCoarsePath(
            MakeReq(confirmOwn: true, useYard: true),
            MakeInput(ownStructures: new List<Vector2> { nearOwn }, ownZones: new HashSet<Vector2s> { roadZone }));
        Assert.True(confirmedRes.Accepted, confirmedRes.Refusal?.Message);

        // 4. Proximity check also catches own structures near bridge crossings and staircases.
        var dummyCrossing = RoadCrossing.Between(new Vector2(0f, 100f), new Vector2(20f, 100f), 25f, new Vector2(10f, 100f), 16f, CrossingKind.Bridge);
        Assert.True(PlayerRoadVerifier.TryFindNearOwnStructure(
            new[] { new Vector2(10f, 109f) },
            Array.Empty<RoadSpatialGrid.PlannedPath>(),
            new[] { dummyCrossing },
            Array.Empty<RoadStairSpan>(),
            PlayerRoadVerifier.OwnBuildProximityMeters,
            out Vector2 hitBridge));
        Assert.Equal(new Vector2(10f, 109f), hitBridge);
        Assert.False(PlayerRoadVerifier.TryFindNearOwnStructure(
            new[] { new Vector2(10f, 130f) },
            Array.Empty<RoadSpatialGrid.PlannedPath>(),
            new[] { dummyCrossing },
            Array.Empty<RoadStairSpan>(),
            PlayerRoadVerifier.OwnBuildProximityMeters,
            out _));

        // 5. ZDO classification: own refunded yard pile (PR_YardRefundPile = true) is ignored, own regular build is tracked,
        //    and foreign builds (including foreign refund piles) STILL trigger full foreign protection!
        const long myUid = 1001L;
        const long otherUid = 2002L;
        int yardHash = "ProceduralRoads_ConstructionYard".GetStableHashCode();
        int tcHash = RoadTerrainModifier.TerrainCompilerPrefabHash;

        ZDO ownHouseZdo = ZDOMan.instance!.CreateNewZDO(new Vector3(4f, 40f, 12f), "wood_wall".GetStableHashCode());
        ownHouseZdo.Set(ZDOVars.s_creator, myUid);
        PlayerRoadVerifier.ClassifyPlayerBuildZdo(ownHouseZdo, myUid, yardHash, tcHash, () => false, out bool houseOwn, out bool houseForeign);
        Assert.True(houseOwn);
        Assert.False(houseForeign);

        ZDO ownRefundPileZdo = ZDOMan.instance.CreateNewZDO(new Vector3(2f, 40f, 10f), "stone_pile".GetStableHashCode());
        ownRefundPileZdo.Set(ZDOVars.s_creator, myUid);
        ownRefundPileZdo.Set(PlayerRoadVerifier.YardRefundPileHash, true);
        Assert.True(PlayerRoadVerifier.IsYardRefundPile(ownRefundPileZdo));
        PlayerRoadVerifier.ClassifyPlayerBuildZdo(ownRefundPileZdo, myUid, yardHash, tcHash, () => false, out bool refundOwn, out bool refundForeign);
        Assert.False(refundOwn);
        Assert.False(refundForeign);

        ZDO foreignPileZdo = ZDOMan.instance.CreateNewZDO(new Vector3(30f, 40f, 10f), "stone_pile".GetStableHashCode());
        foreignPileZdo.Set(ZDOVars.s_creator, otherUid);
        foreignPileZdo.Set(PlayerRoadVerifier.YardRefundPileHash, true);
        PlayerRoadVerifier.ClassifyPlayerBuildZdo(foreignPileZdo, myUid, yardHash, tcHash, () => false, out bool fOwn, out bool fForeign);
        Assert.False(fOwn);
        Assert.True(fForeign);

        // Foreign build in same zone still blocks whole-zone unchanged.
        PlayerRoadVerificationResult foreignZoneRes = PlayerRoadVerifier.VerifyCoarsePath(
            MakeReq(confirmOwn: true, useYard: false),
            MakeInput(foreignZones: new HashSet<Vector2s> { roadZone }));
        Assert.False(foreignZoneRes.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.ForeignBuildOrWard, foreignZoneRes.Refusal!.Code);
    }
}
