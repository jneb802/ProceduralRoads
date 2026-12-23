using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using static ProceduralRoads.Tests.DvergrViaductTests;

namespace ProceduralRoads.Tests;

/// <summary>A player's road crosses a Mistlands valley on a Dvergr viaduct, as a generated one does: the preview, the server's
/// check, the price and the road as laid all hold the same one.</summary>
public sealed class PlayerRoadViaductTests : IDisposable
{
    private static readonly RoadRules Rules = RoadRules.Plain with { GradeCap = RoadConstants.DefaultMaxRoadGrade, Viaducts = true };
    private static readonly PlayerRoadSettings Settings = PlayerRoadSettings.Default with { Enabled = true };
    private readonly MistValley _world = new();
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithNetwork(server: true);
    private readonly Island _island = new()
    {
        Id = 1, CellSize = 8, Min = new Vector2(-200f, -200f), Max = new Vector2(200f, 200f),
    };

    public PlayerRoadViaductTests()
    {
        Clear();
        _scope.WithWorld(_world).WithZdos().WithZoneSystem();
        RoadNetworkGenerator.MarkLocationsReady();
        Heightmap.Registered = null;
        RoadRules.AmbientForTests = Rules;
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        for (int x = -25; x <= 25; x++)
            for (int z = -25; z <= 25; z++)
                _island.Cells.Add(new Vector2Int(x, z));
        // The road the player's joins: along the valley's east rim.
        var plan = RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(64f, -80f), new(64f, 80f) }, RoadConstants.RoadWidth, _world, Rules)!;
        RoadSpatialGrid.Commit(plan);
        RoadSpatialGrid.RecordLaid(new[] { plan }, "Generated base", manual: false, plan.TotalLength);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    public void Dispose()
    {
        Clear();
        _scope.Dispose();
    }

    private static void Clear()
    {
        PlayerRoadLedger.Reset();
        RoadNetworkCommitLog.Reset();
        PlayerRoadSettings.Reset();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        PlayerRoadClientPlanner.ForgetLearned();
    }

    private PlayerRoadClientPlanner.ClientPlanOutcome Plan(RoadRules rules, params SnapshotSpan[] standing)
    {
        int version = RoadSpatialGrid.RoadNetworkVersion;
        var snapshot = new PlayerRoadSnapshot
        {
            NetworkVersion = version, IslandKey = PlayerRoadLedger.IslandKeyOf(_island), IslandHasNetwork = true,
            Center = new Vector2(-64f, 0f), Radius = 400f, Policy = Settings, RemainingPlayerMeters = -1f, RemainingIslandMeters = -1f,
            ExistingCrossings = standing.ToList(),
        };
        return PlayerRoadClientPlanner.RunClientPlan(_world, rules, snapshot, _island, new List<Vector2> { new(-64f, 0f) },
            PlayerRoadMode.AutoConnectToRoad, version, "steam:v", 1000L, System.Threading.CancellationToken.None, pinnedCount: 1);
    }

    private PlayerRoadVerificationResult Verify(List<Vector2> path) => PlayerRoadVerifier.VerifyCoarsePath(
        new PlayerRoadCommitRequest
        {
            PlayerId = "steam:v", PeerId = 1L, NetworkVersion = RoadSpatialGrid.RoadNetworkVersion, Mode = PlayerRoadMode.AutoConnectToRoad,
            AnchorPoint = new Vector2(-64f, 0f), GuideMarks = new List<Vector2> { new(-64f, 0f) }, CoarsePath = path,
        },
        new PlayerRoadVerificationInput
        {
            World = _world, Rules = Rules, Settings = Settings, Island = _island, IslandKey = PlayerRoadLedger.IslandKeyOf(_island),
            IslandHasNetwork = true, ExpectedNetworkVersion = RoadSpatialGrid.RoadNetworkVersion, NowUnixUtc = 1000L,
        });

    [Fact]
    public void APlayersRoadCrossesAMistlandsValleyOnAViaduct()
    {
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.Equal((1, 0), (shown.BridgeCount, shown.StairCount));
        // Its lights are a bridge's, over the valley at the deck.
        var lights = shown.Dots.Where(d => d.Kind == PreviewDotKind.Bridge).ToList();
        Assert.NotEmpty(lights);
        Assert.All(lights, d => Assert.True(d.Position.y >= _world.Top, $"a light at {d.Position.y:F1} m, under the rim"));

        PlayerRoadVerificationResult checkedByServer = Verify(shown.CoarsePath);
        Assert.True(checkedByServer.Accepted, checkedByServer.Refusal?.Message);
        RoadCrossing viaduct = Assert.Single(checkedByServer.Plan!.Crossings);
        Assert.True(viaduct.ValleyJump);
        Assert.Equal((shown.BridgeCount, shown.StairCount), (checkedByServer.BridgeCount, checkedByServer.StairCount));
        Assert.Equal(PlayerRoadCost.EncodeMaterials(shown.Cost), PlayerRoadCost.EncodeMaterials(checkedByServer.Cost));
        Assert.Contains(checkedByServer.Cost!.Items, i => i.PrefabName == "BlackMarble" && i.Count > 0);

        Assert.True(PlayerRoadVerifier.CommitVerifiedPlan(checkedByServer, "steam:v", PlayerRoadLedger.IslandKeyOf(_island), 1000L, Rules,
            out _, out RoadExtensionRefusal? refused, out _), refused?.Message);
        RoadCrossing laid = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
        Assert.True(laid.ValleyJump);
        Assert.NotEmpty(BridgeStructures.SolveComplete(laid, _world, _world.GetSeed(), Rules));
    }

    [Fact]
    public void WithViaductsOffTheValleyIsNotCrossedOnOne()
    {
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules with { Viaducts = false });
        Assert.Equal(0, shown.BridgeCount);
    }

    /// <summary>A viaduct only the server's snapshot tells of is kept clear of as one in the network is.</summary>
    [Fact]
    public void APlayersViaductKeepsClearOfOneInTheSnapshot()
    {
        List<Vector2> path = Plan(Rules).CoarsePath;
        int i = Enumerable.Range(1, path.Count - 1).Single(k => PlayerRoadVerifier.IsViaductStep(path[k - 1], path[k], _world, Rules));
        Vector2 a = path[i - 1], b = path[i], aside = new(0f, 8f);
        Assert.False(DvergrViaduct.IsTooClose(a, b));
        using (RoadNetworkGenerator.UseCrossingOverlay(new[] { new SnapshotSpan(a.x + aside.x, a.y + aside.y, b.x + aside.x, b.y + aside.y, 4f) }))
            Assert.True(DvergrViaduct.IsTooClose(a, b));
        Assert.False(DvergrViaduct.IsTooClose(a, b));
    }

    /// <summary>A short road's points are added on its road, never on its viaduct, which is one step.</summary>
    [Fact]
    public void AShortRoadKeepsItsViaductWhole()
    {
        List<Vector2> path = Plan(Rules).CoarsePath;
        int i = Enumerable.Range(1, path.Count - 1).Single(k => PlayerRoadVerifier.IsViaductStep(path[k - 1], path[k], _world, Rules));
        var brief = new List<Vector2> { path[i - 1], path[i], path[i] + (path[i] - path[i - 1]).normalized * 16f };
        List<Vector2> points = PlayerRoadVerifier.EnsureMinPlanningPoints(brief, (a, b) => PlayerRoadVerifier.IsViaductStep(a, b, _world, Rules));
        Assert.Equal(4, points.Count);
        Assert.Equal((brief[0], brief[1]), (points[0], points[1]));
    }
}
