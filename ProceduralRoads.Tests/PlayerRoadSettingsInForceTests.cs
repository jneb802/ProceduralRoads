using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BepInEx.Configuration;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>Settings changed while a survey is open: it is judged by them at once, on the host by its config and on a guest by what the server
/// sends, its stakes and the route through them kept.</summary>
public sealed class PlayerRoadSettingsInForceTests : IDisposable
{
    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
    }

    private readonly WorldGenerator _world = new FlatWorld();
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithNetwork(server: true);
    private readonly List<Vector2> _stakes = new() { new(0f, 0f), new(0f, 220f), new(0f, 440f) };

    public PlayerRoadSettingsInForceTests()
    {
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        PlayerRoadLedger.Reset();
        PlayerRoadSettings.Reset();
        PlayerRoadSettings.OverrideForTests = null;
        PlayerRoadSettings.WeatheredOverrideForTests = null;
        PlayerRoadSavedRoutes.Clear();
        _scope.WithWorld(_world).WithZdos().WithZoneSystem();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadRules.AmbientForTests = RoadRules.Plain with { GradeCap = RoadConstants.DefaultMaxRoadGrade };
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        var plan = RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(-80f, 0f), new(80f, 0f) }, RoadConstants.RoadWidth, _world, RoadRules.Plain);
        RoadSpatialGrid.Commit(plan!);
        RoadSpatialGrid.RecordLaid(new[] { plan! }, "Generated base", manual: false, plan!.TotalLength);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    public void Dispose()
    {
        ProceduralRoadsPlugin.PlayerRoadMaxExtensionLength = null!;
        PlayerRoadSettings.OverrideForTests = null;
        PlayerRoadSettings.WeatheredOverrideForTests = null;
        PlayerRoadSavedRoutes.Clear();
        PlayerRoadSettings.Reset();
        PeerFormat.OfTheServer = default;
        PlayerRoadLedger.Reset();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        _scope.Dispose();
    }

    /// <summary>What the server answers a survey with, by the settings it then has.</summary>
    private static PlayerRoadSnapshot Answer(PlayerRoadSettings settings) => PlayerRoadSnapshot.Build(settings, RoadSpatialGrid.RoadNetworkVersion, "island:1", true, false,
        default, PlayerRoadSnapshot.MaxAllowedRadius(settings), Array.Empty<RoadLocationProtection.Footprint>(), Array.Empty<RoadCrossing>(),
        Array.Empty<StairRun>(), Array.Empty<SnapshotSpan>(), Array.Empty<Vector2s>(), Array.Empty<AnonymousWardCircle>());

    private PlayerRoadClientPlanner.ClientPlanOutcome Plan(PlayerRoadSnapshot snapshot)
    {
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-512, -512), Max = new Vector2(512, 512), Center = default };
        for (int x = -64; x <= 64; x++) for (int z = -64; z <= 64; z++) island.Cells.Add(new Vector2Int(x, z));
        PlayerRoadClientPlanner.ForgetLearned();
        return PlayerRoadClientPlanner.RunClientPlan(_world, RoadRules.Plain, snapshot, island, _stakes, PlayerRoadMode.OutwardFromRoad,
            RoadSpatialGrid.RoadNetworkVersion, "steam:me", 1000L, CancellationToken.None, savedRoute: PlayerRoadSavedRoutes.Through(_stakes.Count));
    }

    /// <summary>A road's structures are laid and priced weathered or whole: a survey takes that as any other setting.</summary>
    [Fact]
    public void WhetherStructuresAreWeatheredIsOneOfThem()
    {
        PlayerRoadSettings.WeatheredOverrideForTests = false;
        var watch = new PlayerRoadSettings.Watch();
        Assert.False(watch.Changed(0f));
        PlayerRoadSettings.WeatheredOverrideForTests = true;
        AssertToldOnce(watch, 1f);
    }

    /// <summary>Told at <paramref name="now"/> of other settings, a survey takes them once they rest, once.</summary>
    private static void AssertToldOnce(PlayerRoadSettings.Watch watch, float now)
    {
        Assert.False(watch.Changed(now));
        Assert.True(watch.Changed(now + PlayerRoadSettings.Watch.RestSeconds));
        Assert.False(watch.Changed(now + 100f));
    }

    /// <summary>A slider dragged is one change, where it is let go; dragged and put back, none.</summary>
    [Fact]
    public void ASliderDraggedIsOneChange()
    {
        const float step = PlayerRoadSettings.Watch.RestSeconds / 4f;
        var watch = new PlayerRoadSettings.Watch();
        void Set(float metres) => PlayerRoadSettings.OverrideForTests = PlayerRoadSettings.Default with { MaxExtensionLength = metres };
        Set(350f);
        Assert.False(watch.Changed(0f));
        for (int i = 1; i <= 20; i++) { Set(350f + i); Assert.False(watch.Changed(i * step)); }
        Assert.True(watch.Changed(24f * step));
        Set(500f);
        Assert.False(watch.Changed(30f * step));
        Set(370f);
        Assert.False(watch.Changed(31f * step));
        Assert.False(watch.Changed(100f));
    }

    /// <summary>What no road depends on leaves the survey and the server's answer as they are; any other setting has it judged again.</summary>
    [Fact]
    public void OnlyWhatARoadDependsOnHasItJudgedAgain()
    {
        PlayerRoadSettings before = PlayerRoadSettings.Default;
        var others = new Dictionary<string, PlayerRoadSettings>
        {
            [nameof(PlayerRoadSettings.Enabled)] = before with { Enabled = false },
            [nameof(PlayerRoadSettings.MaxExtensionLength)] = before with { MaxExtensionLength = 500f },
            [nameof(PlayerRoadSettings.MaxGuideMarks)] = before with { MaxGuideMarks = 4 },
            [nameof(PlayerRoadSettings.CostMultiplier)] = before with { CostMultiplier = 2f },
            [nameof(PlayerRoadSettings.PlayerUndoWindowSeconds)] = before with { PlayerUndoWindowSeconds = 60 },
            [nameof(PlayerRoadSettings.WeatheredStructures)] = before with { WeatheredStructures = true },
        };
        Assert.Equal(typeof(PlayerRoadSettings).GetProperties().Where(p => p.SetMethod is { IsStatic: false }).Select(p => p.Name).OrderBy(n => n), others.Keys.OrderBy(n => n));
        foreach (KeyValuePair<string, PlayerRoadSettings> entry in others)
        {
            var (name, other) = (entry.Key, entry.Value);
            PlayerRoadSettings.OverrideForTests = before;
            var watch = new PlayerRoadSettings.Watch();
            Assert.False(watch.Changed(0f));
            PlayerRoadSnapshot asked = Answer(before);
            PlayerRoadSettings.OverrideForTests = other;
            bool judged = name != nameof(PlayerRoadSettings.PlayerUndoWindowSeconds);
            Assert.False(watch.Changed(1f));
            Assert.Equal(judged, watch.Changed(10f));
            Assert.Equal(!judged, asked.Holds(RoadSpatialGrid.RoadNetworkVersion));
        }
    }

    /// <summary>A refusal and a first search are to the player's aim alone, with no stake and nothing shown: they too are by the settings in force.</summary>
    [Theory]
    [InlineData(ClientPlanState.Idle, 0, false, false)]
    [InlineData(ClientPlanState.Idle, 1, false, true)]
    [InlineData(ClientPlanState.RequestingSnapshot, 0, false, true)]
    [InlineData(ClientPlanState.Planning, 0, false, true)]
    [InlineData(ClientPlanState.Refused, 0, false, true)]
    [InlineData(ClientPlanState.Ready, 0, true, true)]
    [InlineData(ClientPlanState.Refused, 2, true, true)]
    [InlineData(ClientPlanState.Submitting, 2, true, false)]
    [InlineData(ClientPlanState.Committed, 0, false, false)]
    public void WithoutAStakeTooASurveyIsPlannedAgain(ClientPlanState state, int stakes, bool roadShown, bool again) =>
        Assert.Equal(again, PlayerRoadClientPlanner.PlansAgain(state, stakes, roadShown));

    /// <summary>A road shown as free where roads have come to cost is planned again once: not each frame while the settings have yet to rest, or the server to answer.</summary>
    [Fact]
    public void ARoadThatIsFreeNoMoreIsPlannedAgainOnce()
    {
        static bool Again(bool free = true, float meters = 100f, bool build = false, float cost = 1f, bool searching = false, bool resting = false, bool awaited = false) =>
            PlayerRoadClientPlanner.IsFreeNoMore(free, meters, build, cost, searching, resting, awaited);
        Assert.True(Again());
        Assert.False(Again(free: false) || Again(meters: 0f) || Again(build: true) || Again(cost: 0f) || Again(searching: true) || Again(resting: true) || Again(awaited: true));

        PlayerRoadSettings before = PlayerRoadSettings.Default with { CostMultiplier = 0f };
        PlayerRoadSettings.OverrideForTests = before;
        var watch = new PlayerRoadSettings.Watch();
        Assert.False(watch.Changed(0f) || watch.Resting);
        PlayerRoadSettings.OverrideForTests = before with { CostMultiplier = 1f };
        Assert.False(watch.Changed(1f));
        Assert.True(watch.Resting);
        Assert.True(watch.Changed(1f + PlayerRoadSettings.Watch.RestSeconds));
        Assert.False(watch.Resting);

        var asked = new AskedAgain();
        Assert.False(asked.Awaits);
        asked.Ask(() => { }, 0f);
        Assert.True(asked.Awaits);
        asked.Answered();
        Assert.False(asked.Awaits);
    }

    /// <summary>A survey refused before there is a road leaves none shown, nor its price: with that a road shown free would be planned again each frame.</summary>
    [Fact]
    public void ARefusalWithoutARoadLeavesNothingOfTheLastOne()
    {
        string planner = OwnerLiteralTests.Code(File.ReadAllText(Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", "Roads", "PlayerRoadClientPlanner.cs")));
        string Body(string method)
        {
            int from = planner.IndexOf("private static void " + method, StringComparison.Ordinal);
            Assert.True(from > 0, method);
            return planner.Substring(from, planner.IndexOf("private static", from + 10, StringComparison.Ordinal) - from);
        }
        Assert.Contains("s_shown = ShownRoute.Empty;", Body("DropShownRoute("));
        Assert.Contains("s_shown = ShownRoute.RefusedOnly(refusal,", Body("RefuseWithoutARoute("));
        foreach (string refusal in new[] { "TranslatePlannerRefusal(", "NoNetworkOnIsland(", "NetworkNotReady(" })
        {
            Assert.Contains("RefuseWithoutARoute(RoadExtensionMessages." + refusal, planner);
            Assert.DoesNotContain("s_refusal = RoadExtensionMessages." + refusal, planner);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOpenSurveyIsJudgedByTheSettingsInForce(bool host)
    {
        string file = Path.GetTempFileName();
        try
        {
            var config = new ConfigFile(file, false) { SaveOnConfigSet = false };
            ConfigEntry<float> length = ProceduralRoadsPlugin.PlayerRoadMaxExtensionLength = config.Bind("PlayerRoadExtensions", "MaxExtensionLength", 0f, "");
            void Set(float metres)
            {
                if (host) { length.Value = metres; PlayerRoadSettings.InvalidateConfigCache(); return; }
                // The server's settings, written there and read here as they are sent.
                ZNet.instance.Server = true;
                PlayerRoadSettings.OverrideForTests = PlayerRoadSettings.Default with { MaxExtensionLength = metres };
                byte[] sent = PlayerRoadSettings.SerializePolicyRecord();
                PlayerRoadSettings.OverrideForTests = null;
                ZNet.instance.Server = false;
                PlayerRoadSettings.ApplyPolicyRecord(sent);
            }
            Set(0f);
            var watch = new PlayerRoadSettings.Watch();
            float now = 0f;
            Assert.False(watch.Changed(now));
            foreach (Vector2 _ in _stakes) PlayerRoadSavedRoutes.Add(null);
            PlayerRoadSnapshot asked = Answer(PlayerRoadSettings.Current);
            PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(asked);
            Assert.True(shown.Success, shown.Refusal?.Message);
            Assert.InRange(shown.LengthMeters, 420f, 460f);
            PlayerRoadSavedRoutes.Planned(_stakes.Count, shown, freeBuild: false);

            foreach (float limit in new[] { 350f, 500f, 350f, 0f })
            {
                Set(limit);
                AssertToldOnce(watch, now += 1000f);
                Assert.False(asked.Holds(RoadSpatialGrid.RoadNetworkVersion));
                PlayerRoadSavedRoutes.ForgetPlans();
                Assert.Null(PlayerRoadSavedRoutes.PlanThrough(_stakes.Count, RoadSpatialGrid.RoadNetworkVersion, freeBuild: false));
                Assert.Equal(shown.CoarsePath, PlayerRoadSavedRoutes.Through(_stakes.Count)!.Points);

                asked = Answer(PlayerRoadSettings.Current);
                Assert.True(asked.Holds(RoadSpatialGrid.RoadNetworkVersion));
                Assert.Equal(PlayerRoadSnapshot.MaxAllowedRadius(PlayerRoadSettings.Current), asked.Radius);
                PlayerRoadClientPlanner.ClientPlanOutcome judged = Plan(asked);
                Assert.Equal(limit != 350f, judged.Success);
                if (!judged.Success) Assert.Equal(RoadExtensionRefusalCode.ExceedsMaxLength, judged.Refusal!.Code);
                Assert.Equal(_stakes, judged.PlannedMarks);
            }
            // The same settings sent again change nothing.
            Set(0f);
            Assert.False(watch.Changed(now + 1000f));
            Assert.False(watch.Changed(now + 2000f));
            Assert.True(asked.Holds(RoadSpatialGrid.RoadNetworkVersion));
        }
        finally { File.Delete(file); }
    }
}
