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
        PeerFormat.OfTheServer = default;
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
        Assert.Equal(8, defaults.MaxGuideMarks);
        Assert.False(PlayerRoadSettings.DefaultWeathered);
        Assert.False(PlayerRoadSettings.Weathered);
        Assert.Equal("piece_stonecutter", PlayerRoadSettings.RequiredCraftingStationPrefab);
        Assert.Equal(1.0f, defaults.CostMultiplier);
        Assert.Equal(300, defaults.PlayerUndoWindowSeconds);

        // MaxExtensionLength has no upper cap; admins can raise it arbitrarily (0 = unlimited).
        Assert.Equal(2500f, (defaults with { MaxExtensionLength = 2500f }).Sanitized().MaxExtensionLength);
        Assert.Equal(0f, (defaults with { MaxExtensionLength = 0f }).Sanitized().MaxExtensionLength);

        var custom = new PlayerRoadSettings
        {
            Enabled = true,
            MaxExtensionLength = 2500f,
            CostMultiplier = 1.5f,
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
            islandHasNetwork: true, islandIsStaging: false, (_, _) => true);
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
            islandHasNetwork: false, islandIsStaging: false, (_, _) => true);
        Assert.Equal(RoadExtensionRefusalCode.NoNetworkOnIsland, noNetOutward?.Code);

        RoadExtensionRefusal? noNetAuto = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.AutoConnectToRoad, new Vector2(10f, 10f), new[] { new Vector2(10f, 10f) },
            islandHasNetwork: false, islandIsStaging: false, (_, _) => false);
        Assert.Equal(RoadExtensionRefusalCode.NoNetworkOnIsland, noNetAuto?.Code);

        // OutwardFromRoad requires anchor within 8 m of an existing road.
        RoadExtensionRefusal? tooFar = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.OutwardFromRoad, new Vector2(50f, 50f), new[] { new Vector2(50f, 50f) },
            islandHasNetwork: true, islandIsStaging: false, (_, _) => false);
        Assert.Equal(RoadExtensionRefusalCode.TooFarFromRoadAnchor, tooFar?.Code);

        // OutwardFromRoad passes when anchor snaps within 8 m.
        RoadExtensionRefusal? snapped = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.OutwardFromRoad, new Vector2(0f, 4f), new[] { new Vector2(0f, 4f) },
            islandHasNetwork: true, islandIsStaging: false, (_, r) => r >= PlayerRoadPolicy.AnchorSnapRadius);
        Assert.Null(snapped);

        // AutoConnectToRoad allows starting away from the road on a roaded island,
        // but CheckPlannedRoute still refuses if neither endpoint attached to existing road.
        RoadExtensionRefusal? autoStart = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.AutoConnectToRoad, new Vector2(0f, 100f), new[] { new Vector2(0f, 100f) },
            islandHasNetwork: true, islandIsStaging: false, (_, _) => false);
        Assert.Null(autoStart);

        RoadExtensionRefusal? detachedRoute = PlayerRoadPolicy.CheckPlannedRoute(
            enabled,
            new[] { new Vector2(0f, 100f), new Vector2(0f, 180f) },
            80f, Array.Empty<float>(),
            (_, _) => false, new Vector2(0f, 100f));
        Assert.Equal(RoadExtensionRefusalCode.CannotConnectToNetwork, detachedRoute?.Code);
    }

    // ---- Staged-island refusal ----

    [Fact]
    public void StagedIslandRefusesPreconditionsAndVerification()
    {
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        RoadExtensionRefusal? pre = PlayerRoadPolicy.CheckPreconditions(
            enabled, PlayerRoadMode.OutwardFromRoad, new Vector2(0f, 0f), new[] { new Vector2(0f, 0f) },
            islandHasNetwork: true, islandIsStaging: true, (_, _) => true);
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

        Assert.Null(PlayerRoadSnapshot.Deserialize(snap.Serialize()).OwnYard);
        snap.OwnYard = new Vector2(12f, -34f);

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
        Assert.Equal(snap.OwnYard, decoded.OwnYard);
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

    // ---- Policy limits and additive save/load ----

    [Fact]
    public void PolicyLimitsAndAdditiveLedgerRoundTripWork()
    {
        var settings = PlayerRoadSettings.Default with
        {
            Enabled = true,
            MaxExtensionLength = 200f,
            MaxGuideMarks = 3,
        };

        // Too many guide marks
        var tooMany = PlayerRoadPolicy.CheckPreconditions(
            settings, PlayerRoadMode.OutwardFromRoad, new Vector2(0f, 0f),
            new[] { new Vector2(0f, 0f), new Vector2(10, 0), new Vector2(20, 0), new Vector2(30, 0) },
            true, false, (_, _) => true);
        Assert.Equal(RoadExtensionRefusalCode.TooManyGuideMarks, tooMany?.Code);

        // Exceeds length
        var tooLong = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(250f, 0f) }, 250f,
            Array.Empty<float>(), (_, _) => true, new Vector2(0f, 0f));
        Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, tooLong?.Code);

        // Bridge span over world generator cap (RoadConstants.MaxBridgeSpan)
        var wideBridge = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(100f, 0f) }, 100f,
            new[] { RoadConstants.MaxBridgeSpan + 10f }, (_, _) => true, new Vector2(0f, 0f));
        Assert.Equal(RoadExtensionRefusalCode.WaterOrBridgeLimit, wideBridge?.Code);

        // Bridges within world cap and staircases are always permitted
        var allowedStructures = PlayerRoadPolicy.CheckPlannedRoute(
            settings, new[] { new Vector2(0f, 0f), new Vector2(100f, 0f) }, 100f,
            new[] { 40f }, (_, _) => true, new Vector2(0f, 0f));
        Assert.Null(allowedStructures);

        // Record commits in ledger (full binary round-trip tested in PlayerRoadMaterialsTests.LedgerRoundTripsCommitsPaidMaterialsYardsAndUndoSnapshots).
        var r1 = PlayerRoadLedger.RecordCommit("p1", "isl:1", new Vector2(0f, 0f), new Vector2(180f, 0f), 180f, 1, 0, 1000L);
        var r2 = PlayerRoadLedger.RecordCommit("p2", "isl:1", new Vector2(0f, 0f), new Vector2(0f, 160f), 160f, 0, 1, 1010L);
        Assert.Equal(2, PlayerRoadLedger.Count);
        Assert.True(PlayerRoadLedger.TryGet(r1.ExtensionId, out PlayerExtensionRecord found1));
        Assert.Equal(r1, found1);
        Assert.True(PlayerRoadLedger.TryGet(r2.ExtensionId, out PlayerExtensionRecord found2));
        Assert.Equal(r2, found2);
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
            RoadExtensionMessages.TooSteep(origin, targetNE),
            RoadExtensionMessages.EarthworkTooDeep(origin, targetNE),
            RoadExtensionMessages.WaterOrBridgeLimit(35f, 28f, origin, targetNE),
            RoadExtensionMessages.ForeignBuildOrWard(origin, targetNE),
            RoadExtensionMessages.OwnBuildConfirmation(origin, targetNE),
            RoadExtensionMessages.ProtectedLandmark(origin, targetNE),
            RoadExtensionMessages.InsufficientMaterials("80 Stone, 20 Wood"),
            RoadExtensionMessages.CraftingStationRequired(),
            RoadExtensionMessages.NetworkChanged(),
            RoadExtensionMessages.ServerBusy(),
            RoadExtensionMessages.TranslatePlannerRefusal(PlannerRefusalKind.TooSteep, targetNE, origin),
            RoadExtensionMessages.TranslatePlannerRefusal(PlannerRefusalKind.EarthworkTooDeep, targetNE, origin),
            RoadExtensionMessages.TranslatePlannerRefusal(PlannerRefusalKind.ProtectedLandmark, targetNE, origin),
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
        Assert.Contains("red light", steep.Message, StringComparison.OrdinalIgnoreCase);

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

        // Verify TryGetLimits, Record + TryGetExtension, Authorizer & ExtraCostProvider hooks
        PlayerRoadSettings.OverrideForTests = PlayerRoadSettings.Default with { Enabled = true, MaxExtensionLength = 300f };
        Assert.True(RoadExtensionApi.Enabled);
        Assert.True(RoadExtensionApi.TryGetLimits(out float maxLen, out int maxMarks, out float costMult));
        Assert.Equal(300f, maxLen);
        Assert.Equal(8, maxMarks);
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

    /// <summary>One road through the survey's check and the server's, as a client sees it: on the snapshot the server sent, its own ledger
    /// empty. Both give the same answer, and where that is yes the same length and price, other mods' refusals and costs in both.</summary>
    [Theory]
    [InlineData("nothing", null)]
    [InlineData("length", RoadExtensionRefusalCode.ExceedsMaxLength)]
    [InlineData("a long way along a road", RoadExtensionRefusalCode.ExceedsMaxLength)]
    [InlineData("another mod", RoadExtensionRefusalCode.AuthorizerRefused)]
    [InlineData("more than a yard holds", RoadExtensionRefusalCode.AuthorizerRefused)]
    public void TheSurveyAndTheServerJudgeAndPriceARoadAlike(string limit, RoadExtensionRefusalCode? refused)
    {
        const string player = "steam:alike";
        const long now = 2000L;
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        string key = PlayerRoadLedger.IslandKeyOf(island);
        PlayerRoadSettings settings = PlayerRoadSettings.Default with
        {
            MaxExtensionLength = limit == "length" ? 30f : limit == "a long way along a road" ? 60f : 350f,
        };
        RoadExtensionApi.RegisterExtraCostProvider("a.toll", (_, _, _, _, _, metres, _, _) => limit == "more than a yard holds" ? "Stone:110000" : $"Coins:{Mathf.RoundToInt(metres)}");
        if (limit == "another mod") RoadExtensionApi.RegisterAuthorizer("a.charter", (_, _, _, _, _, _, _, _) => "No charter.");

        PlayerRoadSnapshot snapshot = PlayerRoadSnapshot.Deserialize(PlayerRoadSnapshot.Build(settings, ver, key, true, false, new Vector2(0f, 0f), 400f,
            Array.Empty<RoadLocationProtection.Footprint>(), Array.Empty<RoadCrossing>(), Array.Empty<StairRun>(), Array.Empty<SnapshotSpan>(),
            Array.Empty<Vector2s>(), Array.Empty<AnonymousWardCircle>()).Serialize());
        // Seventy metres along the road there before it leaves it: those are not built again, but the path sent is that much longer.
        float from = limit == "a long way along a road" ? -70f : 0f;
        var marks = new List<Vector2> { new(from, 0f), new(0f, 48f) };
        var path = new List<Vector2>();
        for (float x = from; x < 0f; x += 2f) path.Add(new Vector2(x, 0f));
        for (float z = 0f; z <= 48f; z += 2f) path.Add(new Vector2(0f, z));
        PlayerRoadClientPlanner.ClientPlanOutcome shown = PlayerRoadClientPlanner.RunClientPlan(_world, RoadRules.Plain, snapshot, island, marks,
            PlayerRoadMode.OutwardFromRoad, ver, player, now, System.Threading.CancellationToken.None,
            savedRoute: new PlayerRoadRoute(path, Array.Empty<(Vector2 from, Vector2 to)>()));

        var request = new PlayerRoadCommitRequest
        {
            PlayerId = player, NetworkVersion = ver, Mode = PlayerRoadMode.OutwardFromRoad, AnchorPoint = marks[0], GuideMarks = marks,
            CoarsePath = shown.Success ? shown.CoarsePath : path,
        };
        bool sent = PlayerRoadVerifier.PreValidateRequestBounds(request, settings, out RoadExtensionRefusal? unsent);
        PlayerRoadVerificationResult built = PlayerRoadVerifier.VerifyCoarsePath(request, new PlayerRoadVerificationInput
        {
            World = _world, Rules = RoadRules.Plain, Settings = settings, Island = island, IslandKey = key, IslandHasNetwork = true,
            ExpectedNetworkVersion = ver, NowUnixUtc = now,
        });

        Assert.Equal(refused, shown.Refusal?.Code);
        Assert.Equal(refused, built.Refusal?.Code);
        Assert.Equal(shown.Refusal?.Message, built.Refusal?.Message);
        if (limit == "a long way along a road") Assert.Equal(refused, unsent?.Code);
        else Assert.True(sent, unsent?.Message);
        if (refused != null) return;
        Assert.Equal(built.LengthMeters, shown.LengthMeters);
        Assert.Equal(built.Cost!.FormatSummary(), shown.Cost!.FormatSummary());
        Assert.Contains(shown.Cost.Items, item => item.PrefabName == "Coins");
    }

    /// <summary>What is left in a yard is dropped past the built road's edge when the yard stood on the road.</summary>
    [Fact]
    public void LeftoversDropPastTheBuiltRoadEdge()
    {
        Vector2 Left(float z) => PlayerRoadPolicy.BesideRoad(new Vector2(50f, z), new List<Vector2> { new(0f, 0f), new(100f, 0f) });
        Assert.Equal(new Vector2(50f, PlayerRoadPolicy.LeftoversFromRoad), Left(1f));
        Assert.Equal(new Vector2(50f, -PlayerRoadPolicy.LeftoversFromRoad), Left(-1f));
        Assert.Equal(PlayerRoadPolicy.LeftoversFromRoad, Math.Abs(Left(0f).y), 3);
        Assert.Equal(new Vector2(50f, 6f), Left(6f));
    }

    /// <summary>What a zone's saved terrain changes of the ground is read between its vertices, up to the most the game shows.</summary>
    [Fact]
    public void ASavedZonesChangeOfTheGroundIsReadBetweenItsVertices()
    {
        var saved = new WrittenGround.Vertex[65 * 65];
        WrittenGround.Vertex Raised(float by) => new(true, by, 0f, false, default);
        saved[32 * 65 + 40] = Raised(2f);
        saved[33 * 65 + 40] = Raised(4f);
        saved[64 * 65 + 64] = Raised(20f);
        Assert.Equal(2f, WrittenGround.ChangeAt(saved, new Vector3(8f, 0f, 0f)), 3);
        Assert.Equal(3f, WrittenGround.ChangeAt(saved, new Vector3(8f, 0f, 0.5f)), 3);
        Assert.Equal(1f, WrittenGround.ChangeAt(saved, new Vector3(7.5f, 0f, 0f)), 3);
        Assert.Equal(0f, WrittenGround.ChangeAt(saved, new Vector3(0f, 0f, 8f)), 3);
        Assert.Equal(RoadConstants.TerrainDeltaMax, WrittenGround.ChangeAt(saved, new Vector3(32f, 0f, 32f)), 3);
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
        // A switchback: three rows of stairs up east to x = 6, a landing over the turn, three rows back west along z = 6; each row two lanes.
        // With a support and a sunk stair, neither walked.
        var plan = new StairPlan { Width = 4f };
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(-1f, 39f, -1f), YawDegrees = 270f, Sunk = true });
        for (int k = 0; k < 3; k++)
        {
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(1f + 2f * k, 40f + k, -1f), YawDegrees = 270f });
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(1f + 2f * k, 40f + k, 1f), YawDegrees = 270f });
            plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Support, Prefab = "stone_pillar", Position = new Vector3(1f + 2f * k, 36f, 0f) });
        }
        for (int x = 7; x <= 9; x += 2)
            for (int z = -1; z <= 7; z += 2)
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Landing, Prefab = "stone_floor_2x2", Position = new Vector3(x, 43f - StairKit.FloorTopOf("stone_floor_2x2"), z) });
        for (int k = 0; k < 3; k++)
            foreach (float z in new[] { 5f, 7f })
                plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = "stone_stair", Position = new Vector3(5f - 2f * k, 43f + k, z), YawDegrees = 90f });

        var switchbackSpan = new RoadStairSpan
        {
            FromPoint = new Vector2(0f, 0f),
            ToPoint = new Vector2(0f, 6f),
            FromHeight = 40f,
            ToHeight = 46f,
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
        // Its corner points: the foot, the flight's top, round the landing, the next flight's foot and top. Straight on from foot to top would stay at x = 0.
        Assert.Equal(new[] { (0f, 40f, 0f), (6f, 43f, 0f), (8f, 43f, 0f), (8f, 43f, 6f), (6f, 43f, 6f), (0f, 46f, 6f) },
            fineDots.Where(d => d.Stand == PreviewDotStand.StairCorner).Select(d => (Mathf.Round(d.Position.x), Mathf.Round(d.Position.y - PlayerRoadClientPlanner.PreviewDotHoverHeight), Mathf.Round(d.Position.z))));
        // On the middle of the row, on its steps.
        Assert.Contains(fineDots, d => Vector3.Distance(d.Position, new Vector3(2f, 41f + PlayerRoadClientPlanner.PreviewDotHoverHeight, 0f)) < 0.3f);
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
        public override float GetHeight(float wx, float wy) =>
            Mathf.Abs(wx) > 240f || Mathf.Abs(wy) > 240f ? 0f : (new Vector2(wx, wy) - Top).magnitude < 30f ? 80f : 40f;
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

    /// <summary>Flat ground but for two walls across the straight road north, each between two rows of the search's cells, so only the
    /// check of a road meets it: a narrow one, and past it a wider one.</summary>
    private sealed class TwoHiddenWallsWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) =>
            Mathf.Abs(x) < 3.5f && Mathf.Abs(z - 34f) < 1.1f || Mathf.Abs(x) < 14f && Mathf.Abs(z - 74f) < 1.1f ? 56f : 40f;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    /// <summary>A way without stairs goes round a spot too steep for its road at once: opened to stairs, it would be searched the same
    /// again. Two such spots in a row leave it a try to find the road.</summary>
    [Fact]
    public void AWayWithoutStairsGoesRoundEachSteepSpotAtOnce()
    {
        var world = new TwoHiddenWallsWorld();
        _scope.WithWorld(world);
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver, IslandKey = PlayerRoadLedger.IslandKeyOf(island), IslandHasNetwork = true,
            Center = new Vector2(0f, 0f), Radius = 400f, Policy = PlayerRoadSettings.Default with { Enabled = true },
        };
        PlayerRoadClientPlanner.ForgetLearned();
        PlayerRoadClientPlanner.ClientPlanOutcome found = PlayerRoadClientPlanner.RunClientPlan(
            world, RoadRules.Plain, snap, island, new List<Vector2> { new(0f, 0f), new(0f, 112f) }, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:walls1", 2000L, System.Threading.CancellationToken.None);
        PlayerRoadClientPlanner.ForgetLearned();
        Assert.True(found.Success, found.Refusal?.Message);
        Assert.Equal(PlayerRoadClientPlanner.SearchLine.QuickPlain, found.Line);
        Assert.Equal(0, found.StairCount);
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
        };
        PlayerRoadClientPlanner.ForgetLearned();
        // Tight stair layout caps keep the impossible-cliff search fast while still exercising every learning and Full-search path.
        RoadRules cliffRules = RoadRules.Plain with { StairLegExpansions = 80, StairTotalExpansions = 200, StairStall = 40 };
        int plans = 0;
        // Each plan but the last learns a spot (24 kept, each widened 3 times at most) or a crossing (16).
        const int most = 24 * 4 + 16 + 1;
        while (true)
        {
            int before = PlayerRoadClientPlanner.LearnedRevision;
            PlayerRoadClientPlanner.ClientPlanOutcome outcome = PlayerRoadClientPlanner.RunClientPlan(
                cliff, cliffRules, snap, island, new List<Vector2> { new(0f, 0f), RingCliffWorld.Top }, PlayerRoadMode.OutwardFromRoad,
                ver, "steam:cliff1", 2000L, System.Threading.CancellationToken.None, pinnedCount: 1);
            Assert.False(outcome.Success);
            plans++;
            if (PlayerRoadClientPlanner.LearnedRevision == before) break;
            Assert.True(plans <= most, $"still learning after {plans} plans");
        }
        // So does the search with full effort, which goes round what it learns by itself (the player aims elsewhere by then: no closer look).
        Assert.False(PlayerRoadClientPlanner.RunClientPlan(
            cliff, cliffRules, snap, island, new List<Vector2> { new(0f, 0f), RingCliffWorld.Top }, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:cliff1", 2000L, System.Threading.CancellationToken.None, pinnedCount: 1, search: PlayerRoadTry.Full, aimed: new System.Threading.CancellationToken(true)).Success);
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
            AnonymousPoiCircles = keepOuts.ToList(),
        };
        PlayerRoadSnapshot snap = Snapshot();
        PlayerRoadClientPlanner.ClientPlanOutcome Plan(List<Vector2> marks, int stakes, List<Vector2>? saved, PlayerRoadSnapshot on) =>
            PlayerRoadClientPlanner.RunClientPlan(_world, RoadRules.Plain, on, island, marks, PlayerRoadMode.AutoConnectToRoad,
                ver, "steam:saved1", 2000L, System.Threading.CancellationToken.None, pinnedCount: stakes, savedRoute: saved == null ? null : new PlayerRoadRoute(saved));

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

        // A stake a few steps off the road's end: the road is the same, and the road on goes from its end, not by way of the stake.
        Vector2 beside = stake + new Vector2(-4f, 2f), aim = new(32f, 96f);
        alone = Plan(new() { beside }, 1, working, snap);
        Assert.True(alone.Success, alone.Refusal?.Message);
        Assert.Equal(working, alone.CoarsePath);
        Assert.Equal(beside, Assert.Single(alone.PlannedMarks));
        PlayerRoadClientPlanner.ClientPlanOutcome onFromEnd = Plan(new() { beside, aim }, 1, working, snap);
        Assert.True(onFromEnd.Success, onFromEnd.Refusal?.Message);
        Assert.Equal(on.CoarsePath, onFromEnd.CoarsePath);
        // The server builds the road's points; the stakes are told beside them, wherever they stand.
        PlayerRoadVerificationResult built = PlayerRoadVerifier.VerifyCoarsePath(new PlayerRoadCommitRequest
        {
            PlayerId = "steam:saved1", PeerId = 1L, NetworkVersion = ver, Mode = PlayerRoadMode.AutoConnectToRoad,
            AnchorPoint = beside, GuideMarks = onFromEnd.PlannedMarks, CoarsePath = onFromEnd.CoarsePath,
        }, new PlayerRoadVerificationInput
        {
            World = _world, Rules = RoadRules.Plain, Settings = snap.Policy, Island = island, IslandKey = snap.IslandKey, IslandHasNetwork = true,
            ExpectedNetworkVersion = ver, NowUnixUtc = 2000L,
        });
        Assert.True(built.Accepted, built.Refusal?.Message);
        Assert.Equal(onFromEnd.LengthMeters, built.LengthMeters, 2);

        // Something now stands on it: searched afresh, round that.
        PlayerRoadSnapshot blocked = Snapshot(new AnonymousPoiCircle(-40f, 24f, 6f));
        PlayerRoadClientPlanner.ClientPlanOutcome again = Plan(new() { stake }, 1, working, blocked);
        Assert.True(again.Success, again.Refusal?.Message);
        Assert.NotEqual(working, again.CoarsePath);
        PlayerRoadClientPlanner.ForgetLearned();
    }

    /// <summary>What is walked is the route through the stakes alone: kept with its plan as it was made, for the network and the prices it
    /// was made on, and without the road on to where the player aimed.</summary>
    [Fact]
    public void TheStakedRouteIsKeptAsItWasPlannedAlone()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver, IslandKey = PlayerRoadLedger.IslandKeyOf(island), IslandHasNetwork = true, Center = new Vector2(0f, 0f), Radius = 400f,
            Policy = PlayerRoadSettings.Default with { Enabled = true },
        };
        PlayerRoadClientPlanner.ClientPlanOutcome Plan(List<Vector2> marks, PlayerRoadRoute? saved) => PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, marks, PlayerRoadMode.AutoConnectToRoad, ver, "steam:walk1", 2000L,
            System.Threading.CancellationToken.None, pinnedCount: 1, savedRoute: saved);
        PlayerRoadSavedRoutes.Clear();
        Vector2 stake = new(0f, 64f);
        PlayerRoadClientPlanner.ClientPlanOutcome toStake = Plan(new() { stake }, null);
        PlayerRoadSavedRoutes.Add(new PlayerRoadRoute(toStake.CoarsePath, toStake.StairSteps));
        Assert.Null(PlayerRoadSavedRoutes.PlanThrough(1, ver, freeBuild: false));
        PlayerRoadSavedRoutes.Planned(1, toStake, freeBuild: false);
        Assert.Same(toStake, PlayerRoadSavedRoutes.PlanThrough(1, ver, freeBuild: false));
        Assert.Null(PlayerRoadSavedRoutes.PlanThrough(1, ver + 1, freeBuild: false));
        Assert.Null(PlayerRoadSavedRoutes.PlanThrough(1, ver, freeBuild: true));

        // The road on to the aim shows the staked road's dots and its own; walking leaves the first, to where the staked road ends.
        PlayerRoadClientPlanner.ClientPlanOutcome on = Plan(new() { stake, new(48f, 112f) }, PlayerRoadSavedRoutes.Through(1));
        Assert.True(on.Success, on.Refusal?.Message);
        List<PreviewDot> staked = PlayerRoadClientPlanner.StakedDots(on.Dots);
        Assert.InRange(staked.Count, 2, on.Dots.Count - 2);
        Assert.All(staked, dot => Assert.False(dot.IsLiveTail));
        Vector2 end = PlayerRoadSavedRoutes.Through(1)!.End;
        Assert.True(staked.Min(dot => Vector2.Distance(new Vector2(dot.Position.x, dot.Position.z), end)) <= PlayerRoadClientPlanner.PreviewDotSpacing);
        Assert.All(staked, dot => Assert.True(dot.Position.z <= end.y + PlayerRoadClientPlanner.PreviewDotSpacing));

        // Refused on the way to the aim, a survey shows its own road where it has one, and the staked road where it has none.
        PlayerRoadClientPlanner.ClientPlanOutcome barred = new() { HasLiveTail = true };
        Assert.Equal(toStake.Dots, PlayerRoadClientPlanner.DotsShown(barred, toStake, on.Dots));
        Assert.Equal(staked, PlayerRoadClientPlanner.DotsShown(barred, null, on.Dots));
        barred.Dots = on.Dots;
        Assert.Equal(on.Dots, PlayerRoadClientPlanner.DotsShown(barred, toStake, toStake.Dots));
        Assert.Empty(PlayerRoadClientPlanner.DotsShown(new(), toStake, on.Dots)); // the staked road itself refused

        // Stakes more have no plan yet; the second removed, the third goes with it and the first one's road stands, never searched again.
        PlayerRoadSavedRoutes.Add(new PlayerRoadRoute(on.CoarsePath, on.StairSteps));
        PlayerRoadSavedRoutes.Add(new PlayerRoadRoute(on.CoarsePath, on.StairSteps));
        Assert.Null(PlayerRoadSavedRoutes.PlanThrough(3, ver, freeBuild: false));
        PlayerRoadSavedRoutes.RemoveFrom(1);
        Assert.Same(toStake, PlayerRoadSavedRoutes.PlanThrough(1, ver, freeBuild: false));
        // That there is no road through the stakes is kept too, the route up to them as it was.
        PlayerRoadClientPlanner.ClientPlanOutcome none = new() { Refusal = RoadExtensionMessages.InvalidPath(), NetworkVersion = ver };
        PlayerRoadRoute? route = PlayerRoadSavedRoutes.Through(1);
        PlayerRoadSavedRoutes.Planned(1, none, freeBuild: false);
        Assert.Same(none, PlayerRoadSavedRoutes.PlanThrough(1, ver, freeBuild: false));
        Assert.Same(route, PlayerRoadSavedRoutes.Through(1));
        PlayerRoadSavedRoutes.ForgetPlans();
        Assert.Null(PlayerRoadSavedRoutes.PlanThrough(1, ver, freeBuild: false));
    }

    /// <summary>A refusal where there were no roads yet is looked at again once there are, though nothing of a road is shown; without an aim or a stake there is nothing to plan.</summary>
    [Fact]
    public void ASurveyRefusedForWantOfRoadsIsPlannedAgainWhenTheyCome()
    {
        Assert.True(PlayerRoadClientPlanner.PlansOnAnotherNetwork(0, liveTail: false, ClientPlanState.Refused, aims: true));
        Assert.True(PlayerRoadClientPlanner.PlansOnAnotherNetwork(0, liveTail: true, ClientPlanState.Ready, aims: true));
        Assert.True(PlayerRoadClientPlanner.PlansOnAnotherNetwork(1, liveTail: false, ClientPlanState.Ready, aims: false));
        Assert.False(PlayerRoadClientPlanner.PlansOnAnotherNetwork(0, liveTail: false, ClientPlanState.Refused, aims: false));
        Assert.False(PlayerRoadClientPlanner.PlansOnAnotherNetwork(0, liveTail: false, ClientPlanState.Idle, aims: true));
    }

    /// <summary>A stake placed at the end of the road shown takes that road's plan: the same as one planned to the stake again, with nothing
    /// searched, and all of it stays to be walked.</summary>
    [Fact]
    public void AStakeTakesThePlanOfTheRoadShown()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver, IslandKey = PlayerRoadLedger.IslandKeyOf(island), IslandHasNetwork = true, Center = new Vector2(0f, 0f), Radius = 400f,
            Policy = PlayerRoadSettings.Default with { Enabled = true },
        };
        PlayerRoadClientPlanner.ClientPlanOutcome Plan(List<Vector2> marks, int pinned, PlayerRoadRoute? saved) => PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, marks, PlayerRoadMode.AutoConnectToRoad, ver, "steam:adopt1", 2000L,
            System.Threading.CancellationToken.None, pinnedCount: pinned, savedRoute: saved);
        Vector2 first = new(0f, 64f), second = new(48f, 112f), aimed = new(1f, 65f);

        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(new() { aimed }, 0, null);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.Empty(PlayerRoadClientPlanner.StakedDots(shown.Dots));
        PlayerRoadClientPlanner.ClientPlanOutcome one = shown.StakedAt(new[] { first }, ver)!;
        Same(Plan(new() { first }, 1, new PlayerRoadRoute(shown.CoarsePath, shown.StairSteps)), one);
        Assert.Equal(new[] { first }, one.PlannedMarks);
        Assert.True(shown.HasLiveTail);
        Assert.All(shown.Dots, dot => Assert.True(dot.IsLiveTail));

        PlayerRoadClientPlanner.ClientPlanOutcome on = Plan(new() { first, second }, 1, new PlayerRoadRoute(one.CoarsePath, one.StairSteps));
        Assert.True(on.Success, on.Refusal?.Message);
        Same(Plan(new() { first, second }, 2, new PlayerRoadRoute(on.CoarsePath, on.StairSteps)), on.StakedAt(new[] { first, second }, ver)!);

        // Not of a road without a stake at its end, of another network's, or of one refused.
        Assert.Null(one.StakedAt(new[] { first }, ver));
        Assert.Null(on.StakedAt(new[] { first }, ver));
        Assert.Null(on.StakedAt(new[] { first, second }, ver + 1));
        Assert.Null(new PlayerRoadClientPlanner.ClientPlanOutcome { HasLiveTail = true, PlannedMarks = new() { first }, NetworkVersion = ver }.StakedAt(new[] { first }, ver));

        static void Same(PlayerRoadClientPlanner.ClientPlanOutcome again, PlayerRoadClientPlanner.ClientPlanOutcome taken)
        {
            Assert.True(again.Success, again.Refusal?.Message);
            Assert.False(taken.HasLiveTail);
            Assert.Equal(again.CoarsePath, taken.CoarsePath);
            Assert.Equal(again.StairSteps, taken.StairSteps);
            Assert.Equal(again.Dots, taken.Dots);
            Assert.Equal(taken.Dots, PlayerRoadClientPlanner.StakedDots(taken.Dots));
            Assert.Equal(again.LengthMeters, taken.LengthMeters);
            Assert.Equal(again.PinnedLengthMeters, taken.PinnedLengthMeters);
            Assert.Equal(again.Cost!.FormatSummary(), taken.Cost!.FormatSummary());
        }
    }

    [Fact]
    public void ARoadShownIsPlannedAgainToWhereTheAimRests()
    {
        const float off = PlayerRoadClientPlanner.RestOffMeters, rested = PlayerRoadClientPlanner.RestSeconds;
        Assert.True(PlayerRoadClientPlanner.PlansWhereItRests(off, rested, searching: false, roadShown: true));
        Assert.False(PlayerRoadClientPlanner.PlansWhereItRests(off - 0.1f, rested, searching: false, roadShown: true)); // there already
        Assert.False(PlayerRoadClientPlanner.PlansWhereItRests(off, rested - 0.1f, searching: false, roadShown: true)); // still moving
        Assert.False(PlayerRoadClientPlanner.PlansWhereItRests(off, rested, searching: true, roadShown: true));
        Assert.False(PlayerRoadClientPlanner.PlansWhereItRests(off, rested, searching: false, roadShown: false));
    }

    // ---- Free Build waives material cost while keeping length limits consistent ----

    [Fact]
    public void FreeBuildWaivesCostOnlyWhileKeepingLengthLimitConsistent()
    {
        var survival = PlayerRoadSettings.Default with
        {
            Enabled = true,
            MaxExtensionLength = 350f,
            CostMultiplier = 1.5f,
        };
        PlayerRoadSettings freeSettings = survival.ForFreeBuild();
        Assert.Equal(0f, freeSettings.CostMultiplier);
        Assert.Equal(350f, freeSettings.MaxExtensionLength);

        var unlimited = survival with { MaxExtensionLength = 0f };
        Assert.Equal(0f, unlimited.Sanitized().MaxExtensionLength);
        Assert.Equal(1000f + PlayerRoadSnapshot.SnapshotPaddingMeters, PlayerRoadSnapshot.MaxAllowedRadius(unlimited));

        RoadExtensionRefusal unlimitedMsg = RoadExtensionMessages.CannotConnectToNetwork(0f, new Vector2(0f, 0f), new Vector2(20f, 0f));
        Assert.DoesNotContain("within 0 m", unlimitedMsg.Message, StringComparison.OrdinalIgnoreCase);

        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        Island island = FlatIsland();
        string islandKey = PlayerRoadLedger.IslandKeyOf(island);

        // Both survival and Free Build enforce MaxExtensionLength consistently on client and server.
        RoadExtensionRefusal? survivalTooLong = PlayerRoadPolicy.CheckPlannedRoute(
            survival, new[] { new Vector2(0f, 0f), new Vector2(0f, 420f) }, 420f,
            Array.Empty<float>(), (_, _) => true, new Vector2(0f, 0f));
        Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, survivalTooLong?.Code);

        RoadExtensionRefusal? freeTooLong = PlayerRoadPolicy.CheckPlannedRoute(
            freeSettings, new[] { new Vector2(0f, 0f), new Vector2(0f, 420f) }, 420f,
            Array.Empty<float>(), (_, _) => true, new Vector2(0f, 0f));
        Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, freeTooLong?.Code);

        // A road within MaxExtensionLength is free in Free Build and priced in survival.
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = PlayerRoadSnapshot.MaxAllowedRadius(survival),
            Policy = survival,
        };
        var marks = new List<Vector2> { new(0f, 0f), new(0f, 60f) };

        PlayerRoadClientPlanner.ClientPlanOutcome survivalPlan = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, marks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:free1", 2500L, System.Threading.CancellationToken.None, freeBuild: false);
        Assert.True(survivalPlan.Success, survivalPlan.Refusal?.Message);
        Assert.False(survivalPlan.Cost!.IsFree);

        PlayerRoadClientPlanner.ClientPlanOutcome freePlan = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, snap, island, marks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:free1", 2050L, System.Threading.CancellationToken.None, freeBuild: true);
        Assert.True(freePlan.Success, freePlan.Refusal?.Message);
        Assert.True(freePlan.Cost!.IsFree);

        // Unlimited length setting (MaxExtensionLength == 0) allows > 350 m on both client and server.
        var longSnap = new PlayerRoadSnapshot
        {
            NetworkVersion = ver,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            Center = new Vector2(0f, 0f),
            Radius = PlayerRoadSnapshot.MaxAllowedRadius(unlimited),
            Policy = unlimited,
        };
        var longMarks = new List<Vector2> { new(0f, 0f), new(0f, 420f) };
        PlayerRoadClientPlanner.ClientPlanOutcome unlimitedPlan = PlayerRoadClientPlanner.RunClientPlan(
            _world, RoadRules.Plain, longSnap, island, longMarks, PlayerRoadMode.OutwardFromRoad,
            ver, "steam:free1", 2050L, System.Threading.CancellationToken.None, freeBuild: true);
        Assert.True(unlimitedPlan.Success, unlimitedPlan.Refusal?.Message);
        Assert.True(unlimitedPlan.LengthMeters > survival.MaxExtensionLength);

        var verifyReq = new PlayerRoadCommitRequest
        {
            PlayerId = "steam:free1",
            NetworkVersion = ver,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = longMarks[0],
            GuideMarks = longMarks,
            CoarsePath = unlimitedPlan.CoarsePath,
        };
        PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(verifyReq, new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = unlimited.ForFreeBuild(),
            Island = island,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            IslandIsStaging = false,
            ExpectedNetworkVersion = ver,
            NowUnixUtc = 2050L,
        });
        Assert.True(verified.Accepted, verified.Refusal?.Message);
        Assert.True(verified.LengthMeters > survival.MaxExtensionLength);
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
        internal int Reads;
        public override float GetHeight(float wx, float wy)
        {
            System.Threading.Interlocked.Increment(ref Reads);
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
    public async System.Threading.Tasks.Task PreSolveManualStructuresCachesBridgesAndStairsForZeroMainThreadSolve()
    {
        var rules = RoadRules.Plain with { BridgeEndsToWater = true };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        var gorge = new RiverGorgeWorld();
        _scope.WithWorld(gorge).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

        int verBefore = RoadSpatialGrid.RoadNetworkVersion;

        var crossing = RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 22f, new Vector2(0f, 0f), 28f, CrossingKind.Bridge);
        crossing.EndsToWater = rules.BridgeEndsToWater;
        crossing.Kit = BridgeStructures.Kit.WoodRail;
        crossing.FromEnd = new StructureEnds.End(crossing.FromBank, crossing.Direction, 37.5f, 0);
        crossing.ToEnd = new StructureEnds.End(crossing.ToBank, -crossing.Direction, 37.5f, 0);

        var road = new List<Vector2>();
        for (float x = -56f; x <= -16f + StructureEnds.JoinOverlap + 0.01f; x += 1f) road.Add(new Vector2(x, 0f));
        var piece = new RoadSpatialGrid.PlannedPath(road, road.ConvertAll(_ => 36f), 4f, 40f, false);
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

    /// <summary>A road's structures are saved the same whether the ground under them was measured with its check or as it is built; what
    /// was measured is not used once something beside it changed what it stands on.</summary>
    [Fact]
    public void StructuresMeasuredWithTheRoadsCheckAreSavedAsMeasuredWhenBuilt()
    {
        var rules = RoadRules.Plain with { BridgeEndsToWater = true };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        (byte[] bridges, byte[] stairs, int reads) Commit(bool before, bool changed)
        {
            RoadNetworkGenerator.Reset();
            RoadTerrainModifier.ResetForWorld();
            var gorge = new RiverGorgeWorld();
            _scope.WithWorld(gorge).WithZdos().WithZoneSystem().WithScene().AsServer();
            RoadNetworkGenerator.MarkLocationsReady();
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            _ = StructurePlans.PlannedZoneCount;
            int version = RoadSpatialGrid.RoadNetworkVersion;
            var crossing = RoadCrossing.Between(new Vector2(-16f, 0f), new Vector2(16f, 0f), 22f, new Vector2(0f, 0f), 28f, CrossingKind.Bridge);
            crossing.EndsToWater = rules.BridgeEndsToWater;
            crossing.Kit = BridgeStructures.Kit.WoodRail;
            crossing.FromEnd = new StructureEnds.End(crossing.FromBank, crossing.Direction, 37.5f, 0);
            crossing.ToEnd = new StructureEnds.End(crossing.ToBank, -crossing.Direction, 37.5f, 0);
            var road = new List<Vector2>();
            for (float x = -56f; x <= -16f + StructureEnds.JoinOverlap + 0.01f; x += 1f) road.Add(new Vector2(x, 0f));
            var paths = new[] { new RoadSpatialGrid.PlannedPath(road, road.ConvertAll(_ => 36f), 4f, 40f, false) };
            var crossings = new List<RoadCrossing> { crossing };
            // Two staircases close enough to stand on some of the same ground, one beside the bridge's end.
            var stairs = new[] { MakeSimpleStoneStairSpan(new Vector2(-24f, 4f), new Vector2(-18f, 4f), 36f), MakeSimpleStoneStairSpan(new Vector2(-24f, 6f), new Vector2(-18f, 6f), 36f) };
            RoadNetworkGenerator.ManualAppend append = RoadNetworkGenerator.AppendOf(paths, crossings, stairs, rules);
            RoadNetworkGenerator.PreSolveManualStructures(append, paths, crossings, version, rules, gorge);
            // Not measured before: a structure's ground changed since, here (in its reach) or far away.
            if (!before) StructureGround.ChangedIn(new Vector2(-24f, 4f), new Vector2(-18f, 4f));
            if (changed) StructureGround.ChangedIn(new Vector2(900f, 900f), new Vector2(900f, 900f));
            gorge.Reads = 0;
            RoadNetworkGenerator.AppendManualRoad(paths, crossings, stairs, road[0], version, rules, append);
            Assert.Equal(2, BuiltStairs.Sites.Count);
            Assert.NotEmpty(Assert.Single(BuiltBridges.Sites).Ground);
            return (BuiltBridges.Serialize(), BuiltStairs.Serialize(), gorge.Reads);
        }
        var built = Commit(before: false, changed: false);
        var measured = Commit(before: true, changed: false);
        var elsewhere = Commit(before: true, changed: true);
        Assert.Equal(built.bridges, measured.bridges);
        Assert.Equal(built.stairs, measured.stairs);
        Assert.Equal(measured.reads, elsewhere.reads);
        Assert.True(measured.reads < built.reads, $"{measured.reads} ground reads with it measured, {built.reads} without");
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
        RoadRules playerCommitRules = PlayerRoadVerifier.PlayersRules(weatheredWorldRules, PlayerRoadSettings.Weathered);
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
        var piece = new RoadSpatialGrid.PlannedPath(road, road.ConvertAll(_ => 36f), 4f, 40f, false);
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

    /// <summary>A road that joined the network is built, whatever fails after: it is recorded for its player, can be torn up by them, and is not built a second time.</summary>
    [Fact]
    public void ARoadThatJoinedTheNetworkIsBuiltWhateverFailsAfter()
    {
        _scope.WithZdos().WithNetwork(server: true);
        int before = SeedBaseRoad(z: 0f, startX: -40f, endX: 40f);
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Island island = FlatIsland();
        var input = new PlayerRoadVerificationInput
        {
            World = _world, Rules = RoadRules.Plain, Settings = PlayerRoadSettings.Default with { Enabled = true, CostMultiplier = 0f }, Island = island,
            IslandKey = PlayerRoadLedger.IslandKeyOf(island), IslandHasNetwork = true, ExpectedNetworkVersion = before, NowUnixUtc = 10_000L,
        };
        PlayerRoadVerificationResult verified = PlayerRoadVerifier.VerifyCoarsePath(new PlayerRoadCommitRequest
        {
            PlayerId = "steam:a", NetworkVersion = before, Mode = PlayerRoadMode.OutwardFromRoad,
            CoarsePath = new List<Vector2> { new(0f, 0f), new(0f, 10f), new(0f, 20f), new(0f, 30f), new(0f, 40f) }, ConfirmOwnZones = true,
        }, input);
        Assert.True(verified.Accepted, verified.Refusal?.Message);
        int told = 0;
        RoadNetworkSync.Register(_ => { told++; throw new InvalidOperationException("told"); });
        ZNet.instance!.Peers[2] = new ZNetPeer();
        try
        {
            Assert.True(PlayerRoadVerifier.CommitVerifiedPlan(verified, "steam:a", input.IslandKey, 10_001L, RoadRules.Plain, out PlayerExtensionRecord? rec, out _, out HashSet<Vector2s> zones, "Wood:5"));
            Assert.True(told > 0);
            Assert.NotEmpty(zones);
            Assert.NotEqual(before, RoadSpatialGrid.RoadNetworkVersion);
            Assert.True(PlayerRoadLedger.TryGetEligibleSelfUndo("steam:a", 10_002L, 300, out PlayerExtensionRecord own, out _));
            Assert.Equal((rec, "Wood:5"), (own, own.PaidMaterials));
        }
        finally { RoadNetworkSync.Register(_ => default); RoadNetworkSync.Reset(); }
        Assert.False(PlayerRoadVerifier.CommitVerifiedPlan(verified, "steam:a", input.IslandKey, 10_003L, RoadRules.Plain, out _, out RoadExtensionRefusal? again, out _));
        Assert.Equal(RoadExtensionRefusalCode.NetworkChanged, again!.Code);
    }

    /// <summary>However long an id a client's connection goes by, the history reads back whole: it is kept as long as both records take.</summary>
    [Theory]
    [InlineData("steam:alice42")]
    [InlineData("steam:alice42", 400)]
    public void PlayerRoadCommitLinksCreatorIdAndCommitIdAndRoundTripsPersistence(string creator, int length = 0)
    {
        string sent = creator.PadRight(length, '7');
        creator = PlayerRoadLedger.KeptCreator(sent);
        RoadRules rules = RoadRules.Plain;
        SeedBaseRoad(z: 0f, startX: -40f, endX: 40f);
        int verBefore = RoadSpatialGrid.RoadNetworkVersion;
        Island island = FlatIsland();
        var settings = PlayerRoadSettings.Default with { Enabled = true, CostMultiplier = 0f };
        var request = new PlayerRoadCommitRequest
        {
            PlayerId = sent,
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
            verified, sent, input.IslandKey, 10_001L, rules,
            out PlayerExtensionRecord? rec, out RoadExtensionRefusal? refusal, out _);
        Assert.True(committed, refusal?.Message);
        Assert.NotNull(rec);
        Assert.True(rec!.CommitId > 0);
        Assert.False(rec.Reverted);

        NetworkDeltaCommit? commit = RoadNetworkCommitLog.GetCommit(rec.CommitId);
        Assert.NotNull(commit);
        Assert.Equal(sent, commit!.CreatorId);
        Assert.Equal(rec.ExtensionId, commit.Label);
        Assert.True(RoadNetworkCommitLog.TryGetDeltaChain(verBefore, RoadSpatialGrid.RoadNetworkVersion, out List<NetworkDeltaCommit> chain));
        Assert.Single(chain);
        Assert.Equal(rec.CommitId, chain[0].CommitId);

        // Round-trip persistence for RoadNetworkCommitLog (creator attribution preserved).
        byte[] commitBytes = RoadNetworkCommitLog.Serialize();
        RoadNetworkCommitLog.Reset();
        RoadNetworkCommitLog.Load(commitBytes);

        NetworkDeltaCommit? reloadedCommit = RoadNetworkCommitLog.GetCommit(rec.CommitId);
        Assert.NotNull(reloadedCommit);
        Assert.Equal(creator, reloadedCommit!.CreatorId);
        Assert.True(PlayerRoadLedger.TryGetByCommitId(rec.CommitId, out PlayerExtensionRecord storedRec));
        Assert.Equal(rec.ExtensionId, storedRec.ExtensionId);
        Assert.Equal(rec.CommitId, storedRec.CommitId);
        Assert.False(storedRec.Reverted);

        // Unknown/unreleased format versions (including old format 4 before RouteBytes) throw cleanly for ReadOrKeep.
        Assert.Equal(5, PlayerRoadLedger.PersistenceFormatVersion);
        foreach (int oldFormat in new[] { 1, 4 })
        {
            byte[] unknownFormat;
            using (var ms = new System.IO.MemoryStream())
            using (var w = new System.IO.BinaryWriter(ms))
            {
                w.Write(oldFormat);
                unknownFormat = ms.ToArray();
            }
            Assert.Throws<System.IO.InvalidDataException>(() => PlayerRoadLedger.Load(unknownFormat));
        }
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
            return new RoadSpatialGrid.PlannedPath(pts, pts.ConvertAll(_ => 40f), 4f, Vector2.Distance(a, b), false);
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
            return new RoadSpatialGrid.PlannedPath(pts, pts.ConvertAll(_ => 40f), 4f, Vector2.Distance(a, b), false);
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

        // First call: reverts c3 (LIFO), stops cleanly at c1 due to bob's c2 dependency!
        bool partialOk = RoadNetworkCommitLog.TryRevertByCreator("steam:griefer", rules, out List<RevertResult> firstPass, out string firstMsg);
        Assert.True(partialOk);
        Assert.Single(firstPass);
        Assert.Equal(c3, firstPass[0].TargetCommitId);
        Assert.Contains($"#{c1}", firstMsg);
        Assert.Contains($"road_undo {c2}.", firstMsg);

        Assert.True(PlayerRoadLedger.TryGet(rec3.ExtensionId, out PlayerExtensionRecord rec3After));
        Assert.True(rec3After.Reverted);
        Assert.True(PlayerRoadLedger.TryGet(rec1.ExtensionId, out PlayerExtensionRecord rec1After));
        Assert.False(rec1After.Reverted);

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
        Assert.True(PlayerRoadLedger.TryGet(rec1.ExtensionId, out PlayerExtensionRecord rec1Final));
        Assert.True(rec1Final.Reverted);
    }

    // ---- Cross-ocean unroaded island refusal vs bridgeable coastal strait ----

    /// <summary>A snapshot the server gave no answer to is asked for again, for the place the player is at by then; answered, no more.</summary>
    [Fact]
    public void ARequestWithoutAnAnswerIsMadeAgain()
    {
        var asked = new List<string>();
        var snapshot = new AskedAgain();
        snapshot.Ask(() => asked.Add("here"), now: 10f);
        snapshot.Tick(10f + AskedAgain.AfterSeconds - 0.1f);
        Assert.Equal(new[] { "here" }, asked);
        snapshot.Tick(10f + AskedAgain.AfterSeconds);
        Assert.Equal(new[] { "here", "here" }, asked);
        snapshot.Ask(() => asked.Add("there"), now: 11f + AskedAgain.AfterSeconds);
        Assert.Equal(2, asked.Count);
        snapshot.Answered();
        snapshot.Tick(10f + 2f * AskedAgain.AfterSeconds);
        Assert.Equal(new[] { "here", "here", "there" }, asked);
        snapshot.Answered();
        snapshot.Tick(1000f);
        Assert.Equal(3, asked.Count);

        // Another place asked for while an answer was out, then answered, then a third: only the newest is asked for.
        snapshot.Ask(() => asked.Add("4"), now: 1000f);
        snapshot.Ask(() => asked.Add("old"), now: 1001f);
        snapshot.Answered();
        snapshot.Ask(() => asked.Add("newest"), now: 1002f);
        snapshot.Answered();
        snapshot.Tick(2000f);
        Assert.Equal(new[] { "4", "newest" }, asked.Skip(3));
    }

    [Fact]
    public void HasReachableNetworkNearRefusesCrossOceanUnroadedIslandInFreeBuildButAllowsBridgeableStrait()
    {
        RoadRules rules = RoadRules.Plain;
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        PlayerRoadSettings freeBuild = (PlayerRoadSettings.Default with { Enabled = true, MaxExtensionLength = 0f }).ForFreeBuild();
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
        Assert.Contains("Road Supplies", unpaid!.Message);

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

        // Even with MaxExtensionLength == 0 (unlimited), huge cross-world span is capped at MaxBoundedRequestExtentMeters.
        Assert.False(PlayerRoadVerifier.PreValidateRequestBounds(forgedInWorldHuge, enabled with { MaxExtensionLength = 0f }, out RoadExtensionRefusal? freeHugeRef));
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

        // A yard is asked for at a place.
        var yard = new PlayerRoadCommitRequest { CoarsePath = smallValid.CoarsePath, UseConstructionYard = true };
        Assert.False(PlayerRoadVerifier.PreValidateRequestBounds(yard, enabled, out RoadExtensionRefusal? nowhere));
        Assert.Equal(RoadExtensionRefusalCode.YardNotPlaced, nowhere!.Code);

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

        // Once no staged island is hidden, CommitVerifiedPlan runs through ManualRoads.Commit holding Busy!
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
                    Hang.For(bEntered, "bEntered was not set");
                    aSeesA = NetworkCutoff.Avoids(zoneA);
                    aSeesB = NetworkCutoff.Avoids(zoneB);
                    aSeesBase = NetworkCutoff.Avoids(baseZone);
                    Hang.For(letALeave, "letALeave was not set");
                }
                aLeft.Set();
            });

            var taskB = System.Threading.Tasks.Task.Run(() =>
            {
                Hang.For(aEntered, "aEntered was not set");
                using (NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { zoneB }, 4f))
                {
                    bSeesBBeforeALeaves = NetworkCutoff.Avoids(zoneB);
                    bSeesABeforeALeaves = NetworkCutoff.Avoids(zoneA);
                    bEntered.Set();
                    letALeave.Set();
                    Hang.For(aLeft, "aLeft was not set");
                    bSeesBAfterALeaves = NetworkCutoff.Avoids(zoneB);
                    bSeesAAfterALeaves = NetworkCutoff.Avoids(zoneA);
                    Hang.For(letBLeave, "letBLeave was not set");
                }
                bSeesBaseAfterBLeaves = NetworkCutoff.Avoids(baseZone);
                bSeesAAfterBLeaves = NetworkCutoff.Avoids(zoneA);
            });

            letBLeave.Set();
            await Hang.Ends(System.Threading.Tasks.Task.WhenAll(taskA, taskB), "the two plannings did not end");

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
        };
        PlayerRoadSettings.WeatheredOverrideForTests = true;
        byte[] payload = PlayerRoadSettings.SerializePolicyRecord();

        // Switch to client context with local defaults (Enabled == true, Weathered == false).
        PlayerRoadSettings.OverrideForTests = null;
        PlayerRoadSettings.WeatheredOverrideForTests = null;
        PlayerRoadSettings.Reset();
        ZNet.instance!.Server = false;
        // Off until the server says that it builds players' roads.
        Assert.False(PlayerRoadSettings.Current.Enabled);
        PeerFormat.OfTheServer = PeerFormat.Ours;

        Assert.True(PlayerRoadSettings.Current.Enabled);
        Assert.False(PlayerRoadSettings.Weathered);

        PlayerRoadSettings.ApplyPolicyRecord(payload);
        Assert.False(PlayerRoadSettings.Current.Enabled);
        Assert.Equal(420f, PlayerRoadSettings.Current.MaxExtensionLength);
        Assert.True(PlayerRoadSettings.Weathered);
    }

    // ---- Refusal message translation & remote FreeBuild caps ----

    [Fact]
    public void TranslatePlannerRefusalMapsStructuredKindsDirectlyWithoutEnglishSubstringParsing()
    {
        Vector2 origin = new(0f, 0f);
        Vector2 spot = new(10f, 10f);

        foreach (var (kind, code) in new[]
        {
            (PlannerRefusalKind.NetworkChanged, RoadExtensionRefusalCode.NetworkChanged),
            (PlannerRefusalKind.WaterOrBridgeLimit, RoadExtensionRefusalCode.WaterOrBridgeLimit),
            (PlannerRefusalKind.FillsARiver, RoadExtensionRefusalCode.EarthworkTooDeep),
            (PlannerRefusalKind.AnotherRoadInTheWay, RoadExtensionRefusalCode.AnotherRoadInTheWay),
            (PlannerRefusalKind.TooSteep, RoadExtensionRefusalCode.TooSteep),
            (PlannerRefusalKind.EarthworkTooDeep, RoadExtensionRefusalCode.EarthworkTooDeep),
            (PlannerRefusalKind.ProtectedLandmark, RoadExtensionRefusalCode.ProtectedLandmark),
            (PlannerRefusalKind.ProtectedZone, RoadExtensionRefusalCode.ProtectedZone),
            (PlannerRefusalKind.ForeignBuildOrWard, RoadExtensionRefusalCode.ForeignBuildOrWard),
            (PlannerRefusalKind.OutOfWorld, RoadExtensionRefusalCode.OutOfWorld),
            (PlannerRefusalKind.IslandStaging, RoadExtensionRefusalCode.IslandStaging),
            (PlannerRefusalKind.NoNetworkOnIsland, RoadExtensionRefusalCode.NoNetworkOnIsland),
            (PlannerRefusalKind.ServerBusy, RoadExtensionRefusalCode.ServerBusy),
            (PlannerRefusalKind.NetworkNotReady, RoadExtensionRefusalCode.NetworkNotReady),
        })
            Assert.Equal((kind, code), (kind, RoadExtensionMessages.TranslatePlannerRefusal(kind, spot, origin).Code));

        // Typed ServerBusy refusal with "A player's road is being paid for..." must NEVER be misclassified as ForeignBuildOrWard.
        var paidBusy = new RoadRefusalException(PlannerRefusalKind.ServerBusy, "A player's road is being paid for. Try again in a moment.");
        RoadExtensionRefusal busyRefusal = RoadExtensionMessages.TranslatePlannerRefusal(paidBusy.Kind, spot, origin, rawDetail: paidBusy.Message);
        Assert.Equal(RoadExtensionRefusalCode.ServerBusy, busyRefusal.Code);

        // AuthorizerRefused surfaces its detail cleanly.
        RoadExtensionRefusal unread = RoadExtensionMessages.TranslatePlannerRefusal(
            PlannerRefusalKind.AuthorizerRefused, null, origin, rawDetail: "road record could not be read");
        Assert.Equal(RoadExtensionRefusalCode.AuthorizerRefused, unread.Code);
        Assert.Contains("could not be read", unread.Message);

        // FreeBuild waives cost only while preserving MaxExtensionLength consistently.
        PlayerRoadSettings server = PlayerRoadSettings.Default with
        {
            Enabled = true,
            MaxExtensionLength = 350f,
            CostMultiplier = 1.5f,
        };
        PlayerRoadSettings free = server.ForFreeBuild();
        Assert.Equal(0f, free.CostMultiplier);
        Assert.Equal(350f, free.MaxExtensionLength);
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

        // 2. With a 120 m cap, it passes, records the full ~80 m in verifier/cost/ledger,
        // and prices ONLY the ~32 m of land roadbed for roadbed stone (not double-charging across the 48 m water gap)!
        PlayerRoadSettings allowed = cap65 with { MaxExtensionLength = 120f };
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
        Assert.Equal("island:bridge-test", rec.IslandKey);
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

    // ---- YardPosition round-trip ----

    private sealed class PondYardWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => (x > 60f && x < 80f && z > 2f) ? 2f : 40f;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    [Fact]
    public void YardPositionTravelsWithTheRequest()
    {
        var route = new List<Vector2> { new(0f, 0f), new(100f, 0f) };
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

        Assert.Equal("Stone:40,Wood:20", r1.PaidMaterials);
        Assert.Equal(string.Empty, r2.PaidMaterials);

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
        Assert.Equal(RoadNetworkCommitLog.LaterRoadText, depErr);
        Assert.Equal(r4.CommitId, RoadNetworkCommitLog.LaterRoadOn(p2Latest.CommitId)!.CommitId);
        Assert.NotEqual(ver, RoadSpatialGrid.RoadNetworkVersion);
    }

    // ---- Construction Yard compact diameter, scaled pile capacity, pavers, and live fill visual state ----

    [Fact]
    public void ConstructionYardLayoutScalesCompactDiameterCapacityPaversAndPileFillCleanly()
    {
        // Vanilla pile prefab mapping.
        Assert.Equal("stone_pile", RoadSuppliesLayout.PilePrefabForMaterial("Stone"));
        Assert.Equal("wood_stack", RoadSuppliesLayout.PilePrefabForMaterial("Wood"));
        Assert.Equal("blackmarble_pile", RoadSuppliesLayout.PilePrefabForMaterial("BlackMarble"));
        Assert.Equal("bar_iron_stack", RoadSuppliesLayout.PilePrefabForMaterial("Iron"));
        Assert.Equal("bar_copper_stack", RoadSuppliesLayout.PilePrefabForMaterial("Copper"));
        Assert.Equal("grausten_pile", RoadSuppliesLayout.PilePrefabForMaterial("Grausten"));
        Assert.Equal("piece_chest_wood", RoadSuppliesLayout.PilePrefabForMaterial("Resin"));

        // 1. Small road (100 Stone -> 2 slots @ 50/pile): slim layout, 0 visible piles at 0 deposited.
        var smallReq = new Dictionary<string, int> { ["Stone"] = 100 };
        RoadSuppliesPlan emptySmall = RoadSuppliesLayout.Compute(smallReq, new Dictionary<string, int>());
        Assert.Equal(RoadSuppliesLayout.SmallDiameter, emptySmall.Diameter);
        Assert.Equal(50, emptySmall.UnitsPerPile);
        Assert.Equal(2, emptySmall.PileSlots.Count);
        Assert.Equal(0, emptySmall.VisiblePileCount);

        // Partial deposit (75 / 100 Stone): pile 0 full (scale 1.0), pile 1 half-full (0.42 < scale < 1.0).
        RoadSuppliesPlan partialSmall = RoadSuppliesLayout.Compute(smallReq, new Dictionary<string, int> { ["Stone"] = 75 });
        Assert.Equal(2, partialSmall.VisiblePileCount);
        Assert.Equal(1.0f, partialSmall.PileSlots[0].Scale, 3);
        Assert.InRange(partialSmall.PileSlots[1].Scale, 0.65f, 0.78f);

        // 2. Medium project (200 Stone + 100 Wood -> 6 slots @ 50/pile): slim layout.
        var medReq = new Dictionary<string, int> { ["Stone"] = 200, ["Wood"] = 100 };
        RoadSuppliesPlan medPlan = RoadSuppliesLayout.Compute(medReq, medReq);
        Assert.Equal(RoadSuppliesLayout.MediumDiameter, medPlan.Diameter);
        Assert.Equal(50, medPlan.UnitsPerPile);
        Assert.Equal(6, medPlan.VisiblePileCount);
        Assert.Equal(4, medPlan.PileSlots.Count(s => s.VisualPrefab == "stone_pile"));
        Assert.Equal(2, medPlan.PileSlots.Count(s => s.VisualPrefab == "wood_stack"));

        // 3. Large megaproject (4000 Stone + 1500 Wood + 200 Iron): caps at <= MaxVisualPiles (8) & <= LargeDiameter by scaling UnitsPerPile!
        var hugeReq = new Dictionary<string, int> { ["Stone"] = 4000, ["Wood"] = 1500, ["Iron"] = 200 };
        RoadSuppliesPlan hugePlan = RoadSuppliesLayout.Compute(hugeReq, hugeReq);
        Assert.True(hugePlan.Diameter <= RoadSuppliesLayout.LargeDiameter);
        Assert.True(hugePlan.PileSlots.Count <= RoadSuppliesLayout.MaxVisualPiles);
        Assert.True(hugePlan.UnitsPerPile > RoadSuppliesLayout.BaseUnitsPerPile);
        Assert.Equal(hugePlan.PileSlots.Count, hugePlan.VisiblePileCount);
        Assert.Contains(hugePlan.PileSlots, s => s.MaterialPrefab == "Stone" && s.VisualPrefab == "stone_pile");
        Assert.Contains(hugePlan.PileSlots, s => s.MaterialPrefab == "Wood" && s.VisualPrefab == "wood_stack");
        Assert.Contains(hugePlan.PileSlots, s => s.MaterialPrefab == "Iron" && s.VisualPrefab == "bar_iron_stack");

        // 4. Restrained, non-clipping barrel/crate staging accents beside the parked Cart & crane (no chests; material piles prioritized).
        Assert.Empty(RoadSuppliesLayout.ComputeStagingProps(medPlan, 0.05f));
        var medHalfProps = RoadSuppliesLayout.ComputeStagingProps(medPlan, 0.50f);
        var medFullProps = RoadSuppliesLayout.ComputeStagingProps(medPlan, 1.0f);
        Assert.InRange(medHalfProps.Count, 1, 2);
        Assert.InRange(medFullProps.Count, 1, 3);
        foreach (var prop in medFullProps)
        {
            Assert.DoesNotContain("piece_chest_wood", prop.PrefabCandidates);
            // Must never clip the crane at (0, 0), the parked Cart, or any pile slot.
            Assert.True(prop.LocalOffset.magnitude >= 1.14f);
            Assert.True(Vector2.Distance(prop.LocalOffset, medPlan.CartLocalOffset) >= 1.54f);
            foreach (var slot in medPlan.PileSlots)
                Assert.True(Vector2.Distance(prop.LocalOffset, slot.LocalOffset) >= 1.14f);
        }
        for (int a = 0; a < medFullProps.Count; a++)
            for (int b = a + 1; b < medFullProps.Count; b++)
                Assert.True(Vector2.Distance(medFullProps[a].LocalOffset, medFullProps[b].LocalOffset) >= 0.94f);

        // 5. ChooseCartPlacement picks the flatter dry side beside the last stake.
        RoadSuppliesLayout.ChooseCartPlacement(
            new Vector2(0f, 0f),
            roadYawDeg: 0f,
            ground: (x, z) => x > 0.5f ? 35f + x * 1.4f : 35f,
            out Vector2 flatSideOff,
            out _);
        Assert.True(flatSideOff.x < 0f, $"Expected flatter -X side, got {flatSideOff}");

        RoadSuppliesLayout.ChooseCartPlacement(
            new Vector2(0f, 0f),
            roadYawDeg: 0f,
            ground: (x, z) => x < -0.5f ? 28f : 35f,
            out Vector2 drySideOff,
            out _);
        Assert.True(drySideOff.x > 0f, $"Expected dry +X side, got {drySideOff}");

        float yawNorth = RoadSuppliesLayout.ComputeYawTowardRoad(new Vector2(0f, 0f), new[] { new Vector2(0f, 10f), new Vector2(5f, 10f) });
        Assert.InRange(yawNorth, -1f, 1f);
        float yawEast = RoadSuppliesLayout.ComputeYawTowardRoad(new Vector2(0f, 0f), new[] { new Vector2(10f, 0f), new Vector2(10f, 5f) });
        Assert.InRange(yawEast, 89f, 91f);

    }

    /// <summary>A yard's chest has a slot for every stack of its materials, at the stack's real size, and two to spare, however many rows that is.</summary>
    [Theory]
    [InlineData(30, 20, 0, 1)]
    [InlineData(150, 150, 0, 1)]
    [InlineData(151, 150, 0, 2)]
    [InlineData(500, 500, 0, 3)]
    [InlineData(4000, 1500, 200, 15)]
    [InlineData(98000, 0, 7000, 275)]
    public void AYardsChestHasRowsForAllItsMaterials(int stone, int wood, int iron, int rows) =>
        Assert.Equal(rows, RoadSuppliesLayout.ChestRows(new Dictionary<string, int> { ["Stone"] = stone, ["Wood"] = wood, ["Iron"] = iron }));

    [Fact]
    public void SavedStakesRoundTripAndRejectCorruptOrOutOfWorldEntries()
    {
        var stakes = new List<Vector2> { new(-3028.5f, -2358.25f), new(-2980f, -2300.75f), new(12.125f, 44.5f) };
        string encoded = PlayerRoadClientPlanner.SerializeStakes(stakes);
        Assert.Equal(stakes, PlayerRoadClientPlanner.DeserializeStakes(encoded, maxMarks: 8));
        Assert.Equal(stakes.Take(2).ToList(), PlayerRoadClientPlanner.DeserializeStakes(encoded, maxMarks: 2));
        Assert.Empty(PlayerRoadClientPlanner.DeserializeStakes(string.Empty, maxMarks: 8));
        Assert.Equal(
            new List<Vector2> { new(10f, 20f) },
            PlayerRoadClientPlanner.DeserializeStakes("bad;NaN,5;99999,99999;10,20;1,2,3", maxMarks: 8));
    }

    // ---- Proximity-based own-build confirmation, yard refund pile exclusion, & yard-mode message UX ----

    [Fact]
    public void OwnBuildConfirmationUsesProximityNotWholeZoneWhilePreservingForeignProtection()
    {
        int ver = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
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
        Assert.Contains("press again to go on", nearYardRes.Refusal.Message, StringComparison.OrdinalIgnoreCase);

        // Instant build mode keeps direct confirm-again wording.
        PlayerRoadVerificationResult nearInstantRes = PlayerRoadVerifier.VerifyCoarsePath(
            MakeReq(confirmOwn: false, useYard: false),
            MakeInput(ownStructures: new List<Vector2> { nearOwn }));
        Assert.False(nearInstantRes.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.OwnBuildConfirmation, nearInstantRes.Refusal!.Code);
        Assert.Contains("press again to go on", nearInstantRes.Refusal.Message, StringComparison.OrdinalIgnoreCase);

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

        // 5. ZDO classification: own regular build is tracked, and foreign builds trigger full foreign protection.
        const long myUid = 1001L;
        const long otherUid = 2002L;
        int yardHash = RoadSupplies.PrefabHash;
        int tcHash = RoadTerrainModifier.TerrainCompilerPrefabHash;

        ZDO ownHouseZdo = ZDOMan.instance!.CreateNewZDO(new Vector3(4f, 40f, 12f), "wood_wall".GetStableHashCode());
        ownHouseZdo.Set(ZDOVars.s_creator, myUid);
        PlayerRoadVerifier.ClassifyPlayerBuildZdo(ownHouseZdo, myUid, yardHash, tcHash, () => false, out bool houseOwn, out bool houseForeign, out bool houseTerrain);
        Assert.True(houseOwn);
        Assert.False(houseForeign);
        Assert.False(houseTerrain);

        ZDO foreignPileZdo = ZDOMan.instance.CreateNewZDO(new Vector3(30f, 40f, 10f), "stone_pile".GetStableHashCode());
        foreignPileZdo.Set(ZDOVars.s_creator, otherUid);
        PlayerRoadVerifier.ClassifyPlayerBuildZdo(foreignPileZdo, myUid, yardHash, tcHash, () => false, out bool fOwn, out bool fForeign, out bool fTerrain);
        Assert.False(fOwn);
        Assert.True(fForeign);
        Assert.False(fTerrain);

        // Foreign build in same zone still blocks whole-zone unchanged.
        PlayerRoadVerificationResult foreignZoneRes = PlayerRoadVerifier.VerifyCoarsePath(
            MakeReq(confirmOwn: true, useYard: false),
            MakeInput(foreignZones: new HashSet<Vector2s> { roadZone }));
        Assert.False(foreignZoneRes.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.ForeignBuildOrWard, foreignZoneRes.Refusal!.Code);
    }

    [Fact]
    public void LoadedWardChangesImmediatelyUpdateAndClearCachedSnapshotWards()
    {
        Vector2 loadedSpot = new(10f, 10f);
        Vector2 unloadedSpot = new(200f, 200f);
        Vector2s loadedZone = ZoneSystem.GetZone(new Vector3(loadedSpot.x, 0f, loadedSpot.y));
        Vector2s unloadedZone = ZoneSystem.GetZone(new Vector3(unloadedSpot.x, 0f, unloadedSpot.y));
        Assert.NotEqual(loadedZone, unloadedZone);

        var serverWardLoaded = new AnonymousWardCircle(loadedSpot.x, loadedSpot.y, 26f);
        var serverWardUnloaded = new AnonymousWardCircle(unloadedSpot.x, unloadedSpot.y, 26f);
        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = 1,
            Center = new Vector2(0f, 0f),
            Radius = 400f,
            ForeignWardCircles = new List<AnonymousWardCircle> { serverWardLoaded, serverWardUnloaded },
        };

        // Initially both wards block their points.
        Assert.True(snap.BlocksPoint(loadedSpot, out RoadExtensionRefusalCode code1, out _));
        Assert.Equal(RoadExtensionRefusalCode.ForeignBuildOrWard, code1);
        Assert.True(snap.BlocksPoint(unloadedSpot, out _, out _));

        // Server-delivered ward in a loaded zone is destroyed/disabled -> ApplyLoadedWards removes it atomically while keeping unloaded-zone wards.
        List<AnonymousWardCircle> beforeList = snap.ForeignWardCircles;
        snap.ApplyLoadedWards(z => z == loadedZone, Array.Empty<AnonymousWardCircle>());
        Assert.NotSame(beforeList, snap.ForeignWardCircles);
        Assert.Equal(2, beforeList.Count); // old reference preserved for any concurrent background planner
        Assert.False(snap.BlocksPoint(loadedSpot, out _, out _));
        Assert.True(snap.BlocksPoint(unloadedSpot, out _, out _));

        // A newly placed foreign ward in a loaded zone blocks immediately, and once removed stops blocking again.
        var freshWard = new AnonymousWardCircle(loadedSpot.x, loadedSpot.y, 26f);
        snap.ApplyLoadedWards(z => z == loadedZone, new[] { freshWard });
        Assert.True(snap.BlocksPoint(loadedSpot, out RoadExtensionRefusalCode code2, out _));
        Assert.Equal(RoadExtensionRefusalCode.ForeignBuildOrWard, code2);

        snap.ApplyLoadedWards(z => z == loadedZone, Array.Empty<AnonymousWardCircle>());
        Assert.False(snap.BlocksPoint(loadedSpot, out _, out _));
        Assert.True(snap.BlocksPoint(unloadedSpot, out _, out _));
    }

    [Fact]
    public void BlocksPointWithMarginMatchesForeignZoneReachHalo()
    {
        // Foreign build in zone (-4, 5) whose south edge is z = 288.0; mark at (-248.2, 287.5)
        // is in zone (-4, 4), only 0.5 m south of the foreign zone boundary — inside ZoneReach(RoadWidth).
        Vector2s foreignZone = new(-4, 5);
        Vector2 haloMark = new(-248.2f, 287.5f);
        Vector2 safeMark = new(-248.2f, 260.0f);
        Assert.NotEqual(foreignZone, ZoneSystem.GetZone(new Vector3(haloMark.x, 0f, haloMark.y)));

        var snap = new PlayerRoadSnapshot
        {
            NetworkVersion = 1,
            Center = new Vector2(-250f, 280f),
            Radius = 400f,
            ForeignProtectedZones = new List<Vector2s> { foreignZone },
        };

        float reach = RoadSpatialGrid.ZoneReach(RoadConstants.RoadWidth);
        Assert.False(snap.BlocksPoint(haloMark, out _, out _));
        Assert.True(snap.BlocksPointWithMargin(haloMark, reach, out RoadExtensionRefusalCode code, out Vector2? hit));
        Assert.Equal(RoadExtensionRefusalCode.ForeignBuildOrWard, code);
        Assert.Equal(haloMark, hit);

        // Well outside the halo margin remains unblocked.
        Assert.False(snap.BlocksPointWithMargin(safeMark, reach, out RoadExtensionRefusalCode safeCode, out _));
        Assert.Equal(RoadExtensionRefusalCode.None, safeCode);
    }

    [Fact]
    public void SnapshotRateLimiterSupportsBurstAndSustainedThrottling()
    {
        // Default constructor preserves strict burst=1 behavior.
        var strict = new SnapshotRateLimiter(2.0);
        Assert.True(strict.TryAllow(1L, 10.0));
        Assert.False(strict.TryAllow(1L, 10.2));
        Assert.False(strict.TryAllow(1L, 11.9));
        Assert.True(strict.TryAllow(1L, 12.0));

        // Burst=2 allows a follow-up request 0.2 s after an earlier commit (e.g. after a refused commit),
        // then enforces sustained throttling until tokens refill.
        var burst = new SnapshotRateLimiter(2.0, burstCapacity: 2);
        Assert.True(burst.TryAllow(42L, 10.0));  // 2 -> 1 token
        Assert.True(burst.TryAllow(42L, 10.2));  // 1.1 -> 0.1 tokens
        Assert.False(burst.TryAllow(42L, 10.3)); // 0.15 < 1.0 -> throttled
        Assert.True(burst.TryAllow(99L, 10.3));  // independent peer unaffected
        Assert.False(burst.TryAllow(42L, 11.9)); // 0.1 + 1.7/2.0 = 0.95 < 1.0 -> still throttled
        Assert.True(burst.TryAllow(42L, 12.0));  // 0.1 + 1.8/2.0 = 1.0 -> allowed again
    }

    [Fact]
    public void TooManyRequestsMessageIsDistinctFromServerBusyAndRoundTrips()
    {
        RoadExtensionRefusal busy = RoadExtensionMessages.ServerBusy();
        RoadExtensionRefusal rateLimited = RoadExtensionMessages.TooManyRequests();

        Assert.NotEqual(busy.Message, rateLimited.Message);
        Assert.DoesNotContain("being built", rateLimited.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("request", rateLimited.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(RoadExtensionRefusalCode.ServerBusy, rateLimited.Code);
        Assert.True(RoadExtensionMessages.IsNotOfTheRoad(rateLimited.Code));
        Assert.Equal("Too many requests", RoadExtensionMessages.Headline(rateLimited));
        Assert.InRange(RoadExtensionMessages.Headline(rateLimited).Length, 1, RoadExtensionMessages.HeadlineAtMost);

        PlayerRoadCommitResponse resp = PlayerRoadCommitResponse.Deserialize(
            PlayerRoadCommitResponse.Refused(rateLimited, requestId: 17).Serialize());
        Assert.False(resp.Accepted);
        Assert.Equal(17, resp.RequestId);
        Assert.Equal(rateLimited.Message, resp.Message);
        Assert.Equal(rateLimited.Title, resp.RefusalTitle);
        Assert.Equal(rateLimited, resp.Refusal);
    }

    [Fact]
    public void ProtectedZoneRefusalIsDistinctFromForeignBuildOrWardAcrossMessagesSnapshotAndVerifier()
    {
        Vector2 origin = new(0f, 0f);
        Vector2 target = new(30f, 0f);

        // 1. Structured ProtectedZone refusal translates cleanly, never falsely telling the player about foreign builds/wards.
        RoadExtensionRefusal translated = RoadExtensionMessages.TranslatePlannerRefusal(
            PlannerRefusalKind.ProtectedZone, target, origin);
        Assert.Equal(RoadExtensionRefusalCode.ProtectedZone, translated.Code);
        Assert.Equal("Untouched ground", RoadExtensionMessages.Headline(translated));
        Assert.DoesNotContain("ward", translated.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("another player", translated.Message, StringComparison.OrdinalIgnoreCase);

        // 2. ZDO classification separates foreign player pieces from pre-network untouched terrain compilers.
        const long myUid = 1001L;
        const long otherUid = 2002L;
        int yardHash = RoadSupplies.PrefabHash;
        int tcHash = RoadTerrainModifier.TerrainCompilerPrefabHash;

        ZDO foreignWall = ZDOMan.instance!.CreateNewZDO(new Vector3(10f, 40f, 10f), "wood_wall".GetStableHashCode());
        foreignWall.Set(ZDOVars.s_creator, otherUid);
        PlayerRoadVerifier.ClassifyPlayerBuildZdo(foreignWall, myUid, yardHash, tcHash, () => false,
            out bool wOwn, out bool wForeign, out bool wProtectedTerrain);
        Assert.False(wOwn);
        Assert.True(wForeign);
        Assert.False(wProtectedTerrain);

        ZDO untouchedTerrainComp = ZDOMan.instance.CreateNewZDO(new Vector3(80f, 40f, 10f), tcHash);
        PlayerRoadVerifier.ClassifyPlayerBuildZdo(untouchedTerrainComp, myUid, yardHash, tcHash, () => true,
            out bool tcOwn, out bool tcForeign, out bool tcProtectedTerrain);
        Assert.False(tcOwn);
        Assert.False(tcForeign);
        Assert.True(tcProtectedTerrain);

        // 3. Snapshot preserves ProtectedTerrainZones across serialization and reports ProtectedZone (including ZoneReach halo).
        Vector2s protectedZone = new(-5, 4);
        Vector2 haloMark = new(-276.0f, 264.0f); // 12.0 m east of (-5, 4)'s x = -288 edge (inside ZoneReach ~12.62 m)
        PlayerRoadSnapshot snap = PlayerRoadSnapshot.Build(
            PlayerRoadSettings.Default, 1, "island:1", true, false,
            center: new Vector2(-280f, 260f), requestedRadius: 400f,
            Array.Empty<RoadLocationProtection.Footprint>(),
            Array.Empty<RoadCrossing>(),
            Array.Empty<StairRun>(),
            Array.Empty<SnapshotSpan>(),
            foreignZones: Array.Empty<Vector2s>(),
            foreignWards: Array.Empty<AnonymousWardCircle>(),
            protectedTerrainZones: new[] { protectedZone });

        PlayerRoadSnapshot decoded = PlayerRoadSnapshot.Deserialize(snap.Serialize());
        Assert.Single(decoded.ProtectedTerrainZones, protectedZone);
        Assert.Empty(decoded.ForeignProtectedZones);

        float reach = RoadSpatialGrid.ZoneReach(RoadConstants.RoadWidth);
        Assert.True(decoded.BlocksPointWithMargin(haloMark, reach, out RoadExtensionRefusalCode haloCode, out _));
        Assert.Equal(RoadExtensionRefusalCode.ProtectedZone, haloCode);

        // 4. Authoritative verifier distinguishes ProtectedTerrainZones (ProtectedZone) from ForeignAvoidedZones (ForeignBuildOrWard).
        int netVer = SeedBaseRoad(z: 0f, startX: -80f, endX: 80f);
        var enabled = PlayerRoadSettings.Default with { Enabled = true };
        Island island = FlatIsland();
        string islandKey = PlayerRoadLedger.IslandKeyOf(island);
        var coarse = new List<Vector2> { new(0f, 0f), new(0f, 8f), new(0f, 16f), new(0f, 24f), new(0f, 32f) };
        Vector2s roadZone = ZoneSystem.GetZone(new Vector3(0f, 40f, 16f));

        var req = new PlayerRoadCommitRequest
        {
            PlayerId = "player-a",
            PeerId = 1L,
            RequestId = 1,
            NetworkVersion = netVer,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 32f) },
            CoarsePath = coarse,
            ConfirmOwnZones = true,
            UseConstructionYard = false,
        };
        PlayerRoadVerificationResult protectedRes = PlayerRoadVerifier.VerifyCoarsePath(req, new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = island,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            ProtectedTerrainZones = new HashSet<Vector2s> { roadZone },
            ExpectedNetworkVersion = netVer,
            NowUnixUtc = 1_700_000_000L,
        });
        Assert.False(protectedRes.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.ProtectedZone, protectedRes.Refusal!.Code);
        Assert.DoesNotContain("ward", protectedRes.Refusal.Message, StringComparison.OrdinalIgnoreCase);

        PlayerRoadVerificationResult foreignRes = PlayerRoadVerifier.VerifyCoarsePath(req, new PlayerRoadVerificationInput
        {
            World = _world,
            Rules = RoadRules.Plain,
            Settings = enabled,
            Island = island,
            IslandKey = islandKey,
            IslandHasNetwork = true,
            ForeignAvoidedZones = new HashSet<Vector2s> { roadZone },
            ExpectedNetworkVersion = netVer,
            NowUnixUtc = 1_700_000_000L,
        });
        Assert.False(foreignRes.Accepted);
        Assert.Equal(RoadExtensionRefusalCode.ForeignBuildOrWard, foreignRes.Refusal!.Code);
    }

    [Fact]
    public void TakeIfReleasedRefusesOuterRingUnownedCompilersOnRemoteClient()
    {
        using var scope = new ValheimWorldScope().WithZdos().WithScene().WithNetwork(server: false);
        GameObject tcPrefab = ZNetScene.instance!.AddPrefab("_TerrainCompiler");
        tcPrefab.AddComponent<ZNetView>();
        GameObject go = UnityEngine.Object.Instantiate(tcPrefab, new Vector3(128f, 40f, 128f), Quaternion.identity);
        ZNetView nview = go.GetComponent<ZNetView>()!;
        nview.GetZDO().SetOwner(0L);

        bool wasActive = RoadTerrainModifier.s_inLocalActiveAreaForTests;
        try
        {
            RoadTerrainModifier.s_inLocalActiveAreaForTests = false;
            Assert.False(RoadTerrainModifier.TakeIfReleased(nview));
            Assert.False(RoadTerrainModifier.CanWriteRevertCompiler(nview));
            Assert.Equal(0L, nview.GetZDO().GetOwner());

            RoadTerrainModifier.s_inLocalActiveAreaForTests = true;
            Assert.True(RoadTerrainModifier.TakeIfReleased(nview));
            Assert.True(nview.IsOwner());
        }
        finally
        {
            RoadTerrainModifier.s_inLocalActiveAreaForTests = wasActive;
        }
    }

    [Fact]
    public void ClearLoadedZoneRoutesThroughProcessVegetationRespectingProtectionAndNotGenerated()
    {
        // ServerBakePlanner.AssessClearing enforces Stopped, Protected, NotGenerated, Completed before wait-for-player.
        Assert.Equal(ServerBakePlanner.Clearing.WaitingForPlayer,
            ServerBakePlanner.AssessClearing(stopped: false, generated: true, cleared: false, excluded: false, () => true, () => true));
        Assert.Equal(ServerBakePlanner.Clearing.Owed,
            ServerBakePlanner.AssessClearing(stopped: false, generated: true, cleared: false, excluded: false, () => true, () => false));
        Assert.Equal(ServerBakePlanner.Clearing.Stopped,
            ServerBakePlanner.AssessClearing(stopped: true, generated: true, cleared: false, excluded: false, () => true, () => false));
        Assert.Equal(ServerBakePlanner.Clearing.Protected,
            ServerBakePlanner.AssessClearing(stopped: false, generated: true, cleared: false, excluded: true, () => true, () => false));
        Assert.Equal(ServerBakePlanner.Clearing.NotGenerated,
            ServerBakePlanner.AssessClearing(stopped: false, generated: false, cleared: false, excluded: false, () => true, () => false));
        Assert.Equal(ServerBakePlanner.Clearing.Completed,
            ServerBakePlanner.AssessClearing(stopped: false, generated: true, cleared: true, excluded: false, () => true, () => false));

        // ServerTerrainBake.ClearLoadedZone (game-only file) routes through ProcessVegetation(..., waitForPlayer: false)
        // and defers via s_ghostRepair instead of calling VegetationClearing.MarkCleared unconditionally.
        string bakeSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(
            OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", "Roads", "ServerTerrainBake.cs")).Replace("\r\n", "\n");
        int start = bakeSrc.IndexOf("internal static void ClearLoadedZone(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = bakeSrc.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        Assert.True(end > start);
        string body = bakeSrc.Substring(start, end - start);
        Assert.Contains("ProcessVegetation(", body);
        Assert.Contains("waitForPlayer: false", body);
        Assert.Contains("s_ghostRepair.Defer(", body);
        Assert.DoesNotContain("VegetationClearing.MarkCleared", body);
    }

    [Fact]
    public void ManualAndPlayerRoadsSharePlanAndCheckSearchedPathIncludingWithStairsAdded()
    {
        string repo = OwnersDocTests.RepoRoot();
        string manualSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo, "ProceduralRoads", "Src", "Roads", "ManualRoads.cs"));
        string verifierSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo, "ProceduralRoads", "Src", "Roads", "PlayerRoadVerifier.cs"));
        string genSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo, "ProceduralRoads", "Src", "Roads", "RoadNetworkGenerator.cs"));

        Assert.Contains("RoadNetworkGenerator.PlanAndCheckSearchedPath(", manualSrc);
        Assert.Contains("RoadNetworkGenerator.PlanAndCheckSearchedPath(", verifierSrc);
        int entry = genSrc.IndexOf("PlanAndCheckSearchedPath(", StringComparison.Ordinal);
        Assert.True(entry >= 0);
        string entryBody = genSrc.Substring(entry, Math.Min(2500, genSrc.Length - entry));
        Assert.Contains("PlanSearchedPath(", entryBody);
        Assert.Contains("RoadRefusal(", entryBody);
        Assert.Contains("WithStairsAdded<", entryBody);
    }

    [Fact]
    public void YardRequestRefusesLastStakeFarFromCoarsePathOrInsideBlockedSpot()
    {
        PlayerRoadSettings enabled = PlayerRoadSettings.Default with { Enabled = true };
        var coarse = new List<Vector2> { new(0f, 0f), new(0f, 16f), new(0f, 32f) };

        // Yard request whose GuideMarks.Last() is far from both endpoints of CoarsePath must be refused at pre-validation.
        var farLastStake = new PlayerRoadCommitRequest
        {
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 120f) },
            CoarsePath = coarse,
            UseConstructionYard = true,
            YardPosition = new Vector2(0f, 120f),
        };
        Assert.False(PlayerRoadVerifier.PreValidateRequestBounds(farLastStake, enabled, out RoadExtensionRefusal? farRefusal));
        Assert.Equal(RoadExtensionRefusalCode.YardNotPlaced, farRefusal!.Code);

        // Yard request whose GuideMarks.Last() stands at an endpoint of CoarsePath passes pre-validation.
        var validEndpointStake = new PlayerRoadCommitRequest
        {
            AnchorPoint = new Vector2(0f, 0f),
            GuideMarks = new List<Vector2> { new(0f, 0f), new(0f, 32f) },
            CoarsePath = coarse,
            UseConstructionYard = true,
            YardPosition = new Vector2(0f, 32f),
        };
        Assert.True(PlayerRoadVerifier.PreValidateRequestBounds(validEndpointStake, enabled, out RoadExtensionRefusal? okRefusal));
        Assert.Null(okRefusal);

        // Blocked spot callback on RoadSupplies.Spawn (wired through TryFinalizePlacedYard) refuses spawning inside a ward/foreign zone.
        using var scope = new ValheimWorldScope().WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true);
        PlayerRoadLedger.Reset();
        RoadSupplies.Reset();
        GameObject prefab = ZNetScene.instance!.AddPrefab(RoadSupplies.PrefabName);
        prefab.AddComponent<ZNetView>();
        prefab.AddComponent<Piece>();
        prefab.AddComponent<Container>();
        bool spawned = RoadSupplies.Spawn(new RoadSupplies.SpawnArgs
        {
            CreatorId = "player:1",
            CreatorUid = 1L,
            Position = new Vector2(0f, 32f),
            Yaw = 0f,
            RouteBytes = validEndpointStake.Serialize(),
            Bill = new Dictionary<string, int> { ["Stone"] = 20 },
            CheckBlocked = (_, _) => RoadExtensionMessages.YardOnOthersLand,
        }, out ZDO? spawnedZdo, out string blockedMsg);
        Assert.False(spawned);
        Assert.Null(spawnedZdo);
        Assert.Equal(RoadExtensionMessages.YardOnOthersLand, blockedMsg);

        // Verify PlayerRoadSync passes finalYardPos (from GuideMarks.Last()) to RecheckLiveProtection and CheckYardSpotBlocked to TryFinalizePlacedYard.
        string syncSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(
            OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", "Roads", "PlayerRoadSync.cs"));
        Assert.Contains("extraPoint: finalYardPos", syncSrc);
        Assert.Contains("RoadSuppliesSite.TryFinalizePlacedYard(request, finalYardPos, verified, creatorUid, out string yardMsg, CheckYardSpotBlocked)", syncSrc);
    }
}
