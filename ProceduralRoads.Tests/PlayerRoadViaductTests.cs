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
    private readonly MistValley _valley = new();
    private WorldGenerator _world;
    private Vector2 _aim = new(-64f, 0f);
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithNetwork(server: true);
    private readonly Island _island = new()
    {
        Id = 1, CellSize = 8, Min = new Vector2(-200f, -200f), Max = new Vector2(200f, 200f),
    };

    public PlayerRoadViaductTests()
    {
        // No search ends for the time it took, nor answers for it: a test says when its time is up.
        PlayerRoadClientPlanner.Later = (_, _) => new System.IO.MemoryStream();
        _world = _valley;
        Clear();
        _scope.WithWorld(_world).WithZdos().WithZoneSystem();
        RoadNetworkGenerator.MarkLocationsReady();
        Heightmap.Registered = null;
        RoadRules.AmbientForTests = Rules;
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        for (int x = -25; x <= 25; x++)
            for (int z = -25; z <= 25; z++)
                _island.Cells.Add(new Vector2Int(x, z));
        // Along the valley's east rim.
        LayBase(new(64f, -80f), new(64f, 80f));
    }

    /// <summary>The road the player's joins, alone on the world.</summary>
    private void LayBase(Vector2 from, Vector2 to)
    {
        var plan = RoadSpatialGrid.PlanRoadPath(new List<Vector2> { from, to }, RoadConstants.RoadWidth, _world, Rules)!;
        RoadSpatialGrid.Commit(plan);
        RoadSpatialGrid.RecordLaid(new[] { plan }, "Generated base", manual: false, plan.TotalLength);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    public void Dispose()
    {
        PlayerRoadClientPlanner.Later = PlayerRoadClientPlanner.OnAClock;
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

    private PlayerRoadClientPlanner.ClientPlanOutcome Plan(RoadRules rules, PlayerRoadTry search = PlayerRoadTry.Quick,
        List<Vector2>? onward = null, System.Threading.CancellationToken stop = default, bool handsOn = false, PlayerRoadClientPlanner.UnfinishedWay? unfinished = null, (float Meters, float Effort)? shown = null,
        System.Threading.CancellationToken aimed = default, Action<PlayerRoadClientPlanner.ClientPlanOutcome>? early = null, bool aims = false)
    {
        int version = RoadSpatialGrid.RoadNetworkVersion;
        var snapshot = new PlayerRoadSnapshot
        {
            NetworkVersion = version, IslandKey = PlayerRoadLedger.IslandKeyOf(_island), IslandHasNetwork = true,
            AnonymousPoiCircles = _locations.ConvertAll(l => new AnonymousPoiCircle(l.Centre.x, l.Centre.y, l.Radius + RoadLocationProtection.Clearance(RoadConstants.RoadWidth))),
            Center = _aim, Radius = 400f, Policy = Settings,
            LooseEnds = RoadSpatialGrid.LooseEndsNear(_aim, 400f, 100),
        };
        return PlayerRoadClientPlanner.RunClientPlan(_world, rules, snapshot, _island, new List<Vector2> { _aim },
            PlayerRoadMode.AutoConnectToRoad, version, "steam:v", 1000L, stop, pinnedCount: onward == null && !aims ? 1 : 0, onwardRoute: onward == null ? null : new PlayerRoadRoute(onward), search: search, handsOn: handsOn, unfinished: unfinished, shown: shown ?? (float.MaxValue, float.MaxValue), aimed: aimed, early: early);
    }

    private PlayerRoadVerificationResult Verify(List<Vector2> path, List<(Vector2 from, Vector2 to)>? stairs = null) => PlayerRoadVerifier.VerifyCoarsePath(
        new PlayerRoadCommitRequest
        {
            PlayerId = "steam:v", PeerId = 1L, NetworkVersion = RoadSpatialGrid.RoadNetworkVersion, Mode = PlayerRoadMode.AutoConnectToRoad,
            AnchorPoint = _aim, GuideMarks = new List<Vector2> { _aim }, CoarsePath = path, StairSteps = stairs ?? new(), UseConstructionYard = true,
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
        WalkedInOrder(shown);
        // Its lights are a bridge's, over the valley at the deck.
        var lights = shown.Dots.Where(d => d.Kind == PreviewDotKind.Bridge).ToList();
        Assert.NotEmpty(lights);
        Assert.All(lights, d => Assert.True(d.Position.y >= _valley.Top, $"a light at {d.Position.y:F1} m, under the rim"));

        PlayerRoadVerificationResult checkedByServer = Verify(shown.CoarsePath);
        Assert.True(checkedByServer.Accepted, checkedByServer.Refusal?.Message);
        YardKeepsWhatWasShown(shown, checkedByServer);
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

    /// <summary>The yard the road is placed with shows the dots the survey showed, of every kind.</summary>
    private static void YardKeepsWhatWasShown(PlayerRoadClientPlanner.ClientPlanOutcome shown, PlayerRoadVerificationResult verified)
    {
        Assert.Equal(shown.Dots.Select(d => d with { IsLiveTail = false, Along = 0f }), RouteDots.Read(RouteDots.Write(verified.Dots!)));
    }

    /// <summary>The road's dots run on from its start to its end, over its structures where they lie.</summary>
    private static void WalkedInOrder(PlayerRoadClientPlanner.ClientPlanOutcome shown)
    {
        Vector2 At(PreviewDot d) => new(d.Position.x, d.Position.z);
        PreviewDotOrderTests.RunsOn(shown.Dots, 8f);
        Assert.InRange(Vector2.Distance(At(shown.Dots[0]), shown.CoarsePath[0]), 0f, 6f);
        Assert.InRange(Vector2.Distance(At(shown.Dots[shown.Dots.Count - 1]), shown.CoarsePath[shown.CoarsePath.Count - 1]), 0f, 6f);
    }

    /// <summary>A road added to a network whose structures are planned adds its own to the plans, and one torn up takes them out.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARoadsStructuresJoinThePlansWithItAndLeaveWithIt(bool viaduct)
    {
        RoadRules rules = Rules with { Viaducts = viaduct };
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(rules, PlayerRoadTry.Full);
        Assert.True(shown.Success, shown.Refusal?.Message);
        PlayerRoadVerificationResult verified = Verify(shown.CoarsePath, shown.StairSteps);
        Assert.True(verified.Accepted, verified.Refusal?.Message);
        int before = StructurePlans.PlannedZoneCount;
        Assert.True(PlayerRoadVerifier.CommitVerifiedPlan(verified, "steam:v", PlayerRoadLedger.IslandKeyOf(_island), 1000L, Rules, out _, out RoadExtensionRefusal? refused, out _), refused?.Message);
        Assert.True(StructurePlans.PlannedZoneCount > before);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits().Last().CommitId, Rules, out _, out string why), why);
        Assert.Equal(before, StructurePlans.PlannedZoneCount);
    }

    /// <summary>With no viaduct the valley is crossed on stairs, down and up: the steps the search climbs on stairs go with the
    /// road to the server, which lays them there, and to the road found from it later.</summary>
    [Fact]
    public void AStaircaseTheSearchChoseIsLaid()
    {
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules with { Viaducts = false }, PlayerRoadTry.Full);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.Equal(0, shown.BridgeCount);
        Assert.True(shown.StairCount > 0);
        Assert.NotEmpty(shown.StairSteps);
        WalkedInOrder(shown);
        var sent = new PlayerRoadCommitRequest { CoarsePath = shown.CoarsePath, StairSteps = shown.StairSteps };
        PlayerRoadCommitRequest read = PlayerRoadCommitRequest.Deserialize(sent.Serialize(), "steam:v", 1L);
        Assert.Equal(shown.StairSteps, read.StairSteps);
        PlayerRoadVerificationResult checkedByServer = Verify(read.CoarsePath, read.StairSteps);
        Assert.True(checkedByServer.Accepted, checkedByServer.Refusal?.Message);
        Assert.Equal(shown.StairCount, checkedByServer.StairCount);
        Assert.Contains(shown.Dots, d => d.Kind == PreviewDotKind.Stair);
        YardKeepsWhatWasShown(shown, checkedByServer);
        Assert.Equal(PlayerRoadCost.EncodeMaterials(shown.Cost), PlayerRoadCost.EncodeMaterials(checkedByServer.Cost));
    }

    /// <summary>A face no road climbs, with no way round it: the road up it is offered on a staircase by the quick search, however steep,
    /// and stands in the network once it is built.</summary>
    [Theory]
    [InlineData(1.2f)]
    [InlineData(2.5f)]
    public void ARoadUpAFaceIsOfferedOnStairsAndBuilt(float face)
    {
        _valley.Face = face;
        _valley.FloorHalf = 16f;
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules with { Viaducts = false });
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.True(shown.StairCount > 0, $"{shown.LengthMeters:F0} m with no staircase");
        PlayerRoadVerificationResult checkedByServer = Verify(shown.CoarsePath, shown.StairSteps);
        Assert.True(checkedByServer.Accepted, checkedByServer.Refusal?.Message);
        Assert.True(PlayerRoadVerifier.CommitVerifiedPlan(checkedByServer, "steam:v", PlayerRoadLedger.IslandKeyOf(_island), 1000L, Rules,
            out _, out RoadExtensionRefusal? refused, out _), refused?.Message);
        Assert.Equal(shown.StairCount, StairStructures.Runs.Count);
    }

    /// <summary>A quick search does not hold its answer for staircases still being laid: they go on in the search with full effort, which
    /// offers the road they make, their work not done again; stopped, they end.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaircasesAQuickSearchLeavesAtWorkGoOnInTheThoroughOne(bool stopped)
    {
        _valley.Face = 2.5f;
        _valley.FloorHalf = 16f;
        RoadRules rules = Rules with { Viaducts = false };
        using var held = new System.Threading.ManualResetEventSlim();
        int layouts = 0;
        Action answer = null!;
        PlayerRoadClientPlanner.Later = (_, act) => { answer = act; return new System.IO.MemoryStream(); };
        // The staircases' first full layout waits, as a long one does, till the answer was due; every way's after it goes on.
        StairLayout.BeforeSearchStopForTests = () =>
        {
            if (PlayerRoadSearchReport.Now().Ways.Any(w => w.Line == PlayerRoadClientPlanner.SearchLine.QuickStairs && w.Step == PlayerRoadStep.Staircase)
                && System.Threading.Interlocked.Increment(ref layouts) == 1)
            {
                answer();
                Hang.For(held, "the staircases were never let go on");
            }
        };
        try
        {
            // Answered with the first staircase still held.
            PlayerRoadClientPlanner.ClientPlanOutcome quick = Plan(rules, handsOn: true);
            Assert.False(quick.Success);
            Assert.Equal(1, layouts);
            PlayerRoadClientPlanner.UnfinishedWay stairs = quick.Unfinished!;
            Assert.True(stairs.AtWork);
            if (stopped)
            {
                stairs.Stop();
                held.Set();
                Assert.True(stairs.Wait(timeoutMs: 30_000), "unfinished stair search did not stop within deadline");
                Assert.Null(stairs.Found);
                return;
            }
            stairs.WhenFound(_ => { });
            held.Set();
            Assert.True(stairs.Wait(timeoutMs: 30_000), "unfinished stair search did not finish within deadline");
            PlayerRoadClientPlanner.ClientPlanOutcome made = stairs.Found!;
            Assert.True(made.StairCount > 0);
            PlayerRoadClientPlanner.ClientPlanOutcome thorough = Plan(rules, PlayerRoadTry.Full, unfinished: stairs);
            Assert.True(thorough.Success, thorough.Refusal?.Message);
            Assert.Same(made, thorough);
        }
        finally { held.Set(); StairLayout.BeforeSearchStopForTests = null; }
    }

    /// <summary>A road refused is planned again from its other end, where it may do; for a quick answer only where a staircase would not lay.</summary>
    [Theory]
    [InlineData(true, false, 3)]
    [InlineData(false, false, 3)]
    [InlineData(true, true, 3)]
    [InlineData(false, true, 2)]
    public void ARefusedRoadIsPlannedFromItsOtherEndToo(bool onStairs, bool stairsOnly, int plans)
    {
        _valley.Face = 12f;
        _valley.FloorHalf = 16f;
        int made = 0;
        RoadNetworkGenerator.ConfigureFinders(_ => made++);
        try
        {
            var path = new List<Vector2> { new(-64f, 0f), new(-48f, 0f), new(-16f, 0f), new(-8f, 0f) };
            var stairs = new List<(Vector2 from, Vector2 to)>();
            if (onStairs) stairs.Add((path[1], path[2]));
            var (planned, refusal, _, _, _) = PlayerRoadVerifier.PlanPath(path, stairs, _world, Rules with { Viaducts = false }, fullEffort: true, stairsOnly);
            Assert.Equal(onStairs, planned.Stop == RoadNetworkGenerator.PlanStop.Staircase);
            Assert.True(onStairs || refusal != null || planned.Plans == null || planned.Plans.Count == 0);
        }
        finally { RoadNetworkGenerator.ConfigureFinders(null); }
        Assert.Equal(plans, made);
    }

    /// <summary>A valley with a wall before it, between two rows of the search's cells: only the check of a road meets it.</summary>
    private sealed class HiddenWall : WorldGenerator
    {
        private readonly MistValley m_valley = new();
        public override float GetHeight(float x, float z) => m_valley.GetHeight(x, z) + (Mathf.Abs(x + 92f) < 1.1f && Mathf.Abs(z) < 30f ? 16f : 0f);
        public override Heightmap.Biome GetBiome(float x, float z, float o = 0.02f, bool w = false) => m_valley.GetBiome(x, z, o, w);
        public override void GetRiverWeight(float x, float z, out float weight, out float width) => m_valley.GetRiverWeight(x, z, out weight, out width);
    }

    /// <summary>An attempt that goes round a spot the one before it was refused at takes the bodies of the structures both ask of as they are kept.</summary>
    [Fact]
    public void ASpotLearnedLeavesTheStructuresBodiesKept()
    {
        _world = new HiddenWall();
        _scope.WithWorld(_world);
        _aim = new(-128f, 0f);
        _locations.Add(new(new Vector2(0f, 150f), 5f));
        IslandMemos.End(0);
        var workedOut = new System.Collections.Concurrent.ConcurrentQueue<(object, RoadRules, int)>();
        StairKeepOut.WorkedOutForTests = (which, rules) => workedOut.Enqueue((which, rules, Environment.CurrentManagedThreadId));
        try
        {
            PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules);
            Assert.True(shown.Success, shown.Refusal?.Message);
            Assert.Equal(1, shown.BridgeCount);
        }
        finally { StairKeepOut.WorkedOutForTests = null; }
        Assert.True(PlayerRoadClientPlanner.LearnedAvoidSpotCount > 0);
        Assert.NotEmpty(workedOut);
        // A way's attempts follow one another on its thread; two ways at once may each be at the same one.
        Assert.All(workedOut.GroupBy(w => w), again => Assert.Single(again));
    }

    /// <summary>A structure's bodies are those it is built with, whatever spots a search's line is led round: one learned under a pier hides none.</summary>
    [Fact]
    public void ASpotLearnedUnderAPierLeavesTheStructureWhole()
    {
        RoadCrossing viaduct = Assert.Single(Verify(Plan(Rules).CoarsePath).Plan!.Crossings);
        Vector2 middle = (viaduct.FromBank + viaduct.ToBank) * 0.5f;
        string Bodies() => StairKeepOut.Built(viaduct, _world, Rules) is { } bodies ? string.Join(" ", bodies.Boxes.Select(b => b.Centre)) : "none";
        string whole = Bodies();
        Assert.NotEqual("none", whole);
        var spot = new[] { new RoadLocationProtection.Footprint(middle, Vector2.Distance(viaduct.FromBank, viaduct.ToBank)) };
        using (RoadLocationProtection.UseKeepOutOverlay(spot, Array.Empty<RoadLocationProtection.Footprint>()))
        {
            Assert.Equal(whole, Bodies());
            RoadLocationProtection.LineRead.Reading(true, Bodies, out RoadLocationProtection.LineRead? read);
            Assert.True(read!.IsEmpty);
        }
        // One that stands there does.
        using (RoadLocationProtection.UseKeepOutOverlay(spot)) Assert.NotEqual(whole, Bodies());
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

    /// <summary>A road that is one viaduct and nothing else, from bank to bank, is planned as that, never as plain road down the valley: no road meets its other
    /// end, and for that it is refused.</summary>
    [Fact]
    public void ARoadThatIsOneViaductStaysOne()
    {
        List<Vector2> path = Plan(Rules).CoarsePath;
        int i = Enumerable.Range(1, path.Count - 1).Single(k => PlayerRoadVerifier.IsViaductStep(path[k - 1], path[k], _world, Rules));
        var banks = new List<Vector2> { path[i - 1], path[i] };
        Assert.Equal(banks, PlayerRoadVerifier.EnsureMinPlanningPoints(banks, (a, b) => PlayerRoadVerifier.IsViaductStep(a, b, _world, Rules)));
        // A road along the bank it starts from.
        Vector2 on = banks.OrderByDescending(p => p.x).First();
        Clear();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        LayBase(on + new Vector2(0f, -80f), on + new Vector2(0f, 80f));
        _aim = banks.First(p => p != on);
        PlayerRoadVerificationResult built = Verify(new List<Vector2> { _aim, on });
        Assert.Equal((false, RoadNetworkGenerator.EndNotMet), (built.Accepted, RoadSpatialGrid.LastRefusal));
    }

    /// <summary>So is a road of two staircases one after the other: what refuses it is its staircases, not that there is nothing to build.</summary>
    [Fact]
    public void ARoadOfTwoStaircasesAloneIsPlannedAsThem()
    {
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules with { Viaducts = false }, PlayerRoadTry.Full);
        var (first, second) = shown.StairSteps.SelectMany(a => shown.StairSteps.Where(b => b.from == a.to).Select(b => (a, b))).First();
        var path = new List<Vector2> { first.from, first.to, second.to };
        var steps = new List<(Vector2 from, Vector2 to)> { first, second };
        Assert.Equal(path, PlayerRoadVerifier.EnsureMinPlanningPoints(path, (a, b) => PlayerRoadVerifier.IsWholeStep(a, b, steps, _world, Rules)));
        RoadPathfinder finder = RoadNetworkGenerator.NewFinder(_world, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), Rules);
        RoadNetworkGenerator.PlanStop Planned() => RoadNetworkGenerator.PlanSearchedPath(finder, new List<Vector2>(path), path[0], 0f, path[2], 0f,
            false, false, false, false, RoadConstants.RoadWidth, default, Rules).Stop;
        Assert.Equal(RoadNetworkGenerator.PlanStop.NothingBetween, Planned());
        finder.LastStairSteps.AddRange(steps);
        Assert.NotEqual(RoadNetworkGenerator.PlanStop.NothingBetween, Planned());
    }

    /// <summary>A search with full effort goes from both ends at once: the road it finds is one the server builds.</summary>
    [Theory]
    [InlineData(PlayerRoadTry.Full)]
    [InlineData(PlayerRoadTry.Better)]
    public void ARoadSearchedFromBothEndsIsOneTheServerBuilds(PlayerRoadTry search)
    {
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules, search);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.Equal(1, shown.BridgeCount);
        PlayerRoadVerificationResult checkedByServer = Verify(shown.CoarsePath);
        Assert.True(checkedByServer.Accepted, checkedByServer.Refusal?.Message);
        Assert.Equal(shown.LengthMeters, checkedByServer.LengthMeters, 2);
    }

    /// <summary>Waves of hills, square to the axes, and steeper small ones across them.</summary>
    private sealed class Waves : WorldGenerator
    {
        public float High, Long, Turn, SmallHigh, SmallLong = 5f, Slope;
        public override float GetHeight(float x, float z) => 60f + Slope * z + High * (Mathf.Sin((x + Turn) / Long) + Mathf.Sin((z - Turn) / Long))
            + SmallHigh * Mathf.Sin((x + z) / SmallLong) * Mathf.Sin((x - 2f * z) / SmallLong);
        public override Heightmap.Biome GetBiome(float x, float z, float o = 0.02f, bool w = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) => (weight, width) = (0f, 0f);
        public override int GetSeed() => 7;
    }

    /// <summary>The road the player's joins, straight through the middle to <paramref name="end"/>, and where the player aims.</summary>
    private void OnWaves(Waves waves, Vector2 end, Vector2 aim)
    {
        Clear();
        (_world, _aim) = (waves, aim);
        _scope.WithWorld(_world).WithZdos().WithZoneSystem();
        RoadNetworkGenerator.MarkLocationsReady();
        LayBase(-end, end);
    }

    /// <summary>A way without stairs whose road is refused, close round each spot that refused it too, goes wide round them: a road is
    /// found with the quick answer.</summary>
    [Fact]
    public void AWayWithoutStairsGoesWideRoundWhatRefusedIt()
    {
        OnWaves(new Waves { High = 5f, Long = 22f, Turn = 57f, SmallHigh = 3.6f, SmallLong = 5.2f, Slope = -0.16f }, new(80f, 4f), new(0f, 48f));
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.Equal((PlayerRoadClientPlanner.SearchLine.QuickPlain, 0), (shown.Line, shown.StairCount));
        PlayerRoadVerificationResult built = Verify(shown.CoarsePath);
        Assert.True(built.Accepted, built.Refusal?.Message);
    }

    /// <summary>The first road found may be a long one: the ways go on after it, and the best road they find is given, or none better.</summary>
    [Fact]
    public void ABetterRoadIsFoundAfterTheFirst()
    {
        OnWaves(new Waves { High = 9.5f, Long = 18f, Turn = 39f, SmallHigh = 3.6f, SmallLong = 4.8f, Slope = -0.02f }, new(80f, -12f), new(0f, 48f));
        PlayerRoadClientPlanner.ClientPlanOutcome round = Plan(Rules);
        Assert.True(round.Success, round.Refusal?.Message);
        Assert.True(PlayerRoadClientPlanner.GoesRound(round.Line), $"found by {round.Line}");
        PlayerRoadClientPlanner.ForgetLearned();
        PlayerRoadClientPlanner.ClientPlanOutcome shorter = Plan(Rules, PlayerRoadTry.Better, shown: (round.LengthMeters, round.Cost!.Effort));
        Assert.True(shorter.Success, shorter.Refusal?.Message);
        Assert.True(shorter.LengthMeters < round.LengthMeters, $"{shorter.LengthMeters:F0} m after {round.LengthMeters:F0} m");
        Assert.True(PlayerRoadCost.IsBetter(shorter.LengthMeters, shorter.Cost!.Effort, round.LengthMeters, round.Cost.Effort));
        Assert.False(Plan(Rules, PlayerRoadTry.Better, shown: (1f, 1f)).Success);
        PlayerRoadVerificationResult built = Verify(shorter.CoarsePath, shorter.StairSteps);
        Assert.True(built.Accepted, built.Refusal?.Message);
    }

    /// <summary>A road takes the place of the one shown where it is shorter, also where it takes more to build, or as long and less to
    /// build; never where it is longer. The player is told which, and what a dearer one takes.</summary>
    [Fact]
    public void AShorterRoadIsBetterAndACheaperOneAsLong()
    {
        Assert.True(PlayerRoadCost.IsBetter(99f, 900f, 100f, 100f));
        Assert.True(PlayerRoadCost.IsBetter(100.5f, 99f, 100f, 100f));
        Assert.False(PlayerRoadCost.IsBetter(101f, 1f, 100f, 100f));
        Assert.False(PlayerRoadCost.IsBetter(99.5f, 101f, 100f, 100f));
        Assert.False(PlayerRoadCost.IsBetter(100f, 100f, 100f, 100f));

        PlayerRoadCostBreakdown Cost(float multiplier) => PlayerRoadCost.Compute(
            new[] { new RoadCostSample(new(0f, 0f), 35f, 35f, Heightmap.Biome.Meadows), new RoadCostSample(new(100f, 0f), 35f, 35f, Heightmap.Biome.Meadows) },
            new[] { new BridgeCostInput(10f, Heightmap.Biome.Meadows, false) }, 0, 0, multiplier);
        Assert.Equal("A cheaper way was found: 50 Stone, 90 Wood instead of 150 Stone, 270 Wood.", RoadExtensionMessages.BetterWay(Cost(1f), 90f, Cost(3f) with { Effort = 999f }, 90f));
        Assert.Equal("A shorter way was found: 90 m instead of 100 m. It takes 150 Stone, 270 Wood instead of 50 Stone, 90 Wood.", RoadExtensionMessages.BetterWay(Cost(3f) with { Effort = 999f }, 90f, Cost(1f), 100f));
        Assert.Equal("A shorter way was found: 90 m instead of 100 m.", RoadExtensionMessages.BetterWay(Cost(0f), 90f, Cost(0f), 100f));
        Assert.True(Cost(0f).IsFree);
        Assert.Equal(2f * (50f + 90f), Cost(0f).Effort, 2);
        Assert.Equal(Cost(0f).Effort, Cost(3f).Effort, 2);
    }

    /// <summary>Flat rock 35 m high, a river's course 48 m wide across it, and what of the course is water.</summary>
    private sealed class RockyCourse : WorldGenerator
    {
        public Func<float, float, bool> Water = (_, _) => false;
        private static bool Course(float z) => z > 12f && z < 60f;
        public override float GetHeight(float x, float z) => Course(z) && Water(x, z) ? 28f : 35f;
        public override Heightmap.Biome GetBiome(float x, float z, float o = 0.02f, bool w = false) => Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) => (weight, width) = (Course(z) ? 1f : 0f, 48f);
        public override int GetSeed() => 7;
    }

    private void OnRockyCourse(Func<float, float, bool> water)
    {
        Clear();
        (_world, _aim) = (new RockyCourse { Water = water }, new Vector2(0f, 72f));
        _scope.WithWorld(_world).WithZdos().WithZoneSystem();
        RoadNetworkGenerator.MarkLocationsReady();
        LayBase(new(-80f, 0f), new(80f, 0f));
    }

    /// <summary>A player's stake stands on the dry rock in a river's course, and the road runs over it: the preview, the server and the
    /// admin's command alike. The generator's rules, which the network keeps, leave the whole course alone.</summary>
    [Fact]
    public void AManualRoadRunsOnDryRockInARiversCourse()
    {
        OnRockyCourse((_, _) => false);
        var rock = new Vector2(0f, 36f);
        Assert.False(RoadWater.Walked(_world, rock, Rules));
        Assert.True(RoadWater.Walked(_world, rock, Rules.OfAManualRoad()));
        Assert.True(ManualRoads.SearchRules(Rules, null).DryRiverBeds);
        Assert.False(RoadRules.FromConfig().DryRiverBeds);
        Assert.True(Rules.LaysTheSame(Rules.OfAManualRoad()));

        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.Equal((0, 0), (shown.BridgeCount, shown.StairCount));
        Assert.Contains(shown.CoarsePath, p => p.y > 20f && p.y < 52f);
        PlayerRoadVerificationResult built = Verify(shown.CoarsePath);
        Assert.True(built.Accepted, built.Refusal?.Message);

        RoadPathfinder Finder(RoadRules rules) => RoadNetworkGenerator.NewFinder(_world, 0f, rules with { Viaducts = false });
        static bool WalksTheCourse(List<Vector2>? path) => path != null && path.Exists(p => p.y > 12f && p.y < 60f);
        Assert.True(WalksTheCourse(Finder(Rules.OfAManualRoad()).FindPath(new(0f, 0f), _aim)));
        Assert.False(WalksTheCourse(Finder(Rules).FindPath(new(0f, 0f), _aim)));
    }

    /// <summary>A narrow channel among the rocks is crossed, never filled; and a road that would spill into the river beside it is refused.</summary>
    [Fact]
    public void AManualRoadNeverFillsTheRiverAmongTheRocks()
    {
        OnRockyCourse((_, z) => z > 34f && z < 37f);
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules);
        if (shown.Success) Assert.True(shown.BridgeCount > 0, "over the channel on no bridge");

        OnRockyCourse((x, _) => x > 3f);
        var beside = Enumerable.Range(0, 10).Select(i => new Vector2(0f, 8f * i)).ToList();
        PlayerRoadVerificationResult spilt = Verify(beside);
        Assert.False(spilt.Accepted);
        Assert.StartsWith("The road would fill the river", spilt.Refusal!.Message);
        shown = Plan(Rules);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.All(shown.CoarsePath, p => Assert.True(p.y <= 12f || p.y >= 60f || p.x <= -1f, $"a road at {p} by the water"));
    }

    /// <summary>A road that does only planned from its other end is found by a thorough search, and the server builds it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARoadThatDoesFromItsOtherEndIsFoundAndBuilt(bool searched)
    {
        OnWaves(new Waves { High = 9f, Long = 20f, Turn = 30f, SmallHigh = 3f, SmallLong = 5.6f, Slope = 0.04f }, new(80f, -36f), new(0f, 48f));
        var path = new List<Vector2> { new(-80f, 36f), new(-72f, 40f), new(-56f, 48f), new(-40f, 56f), new(-24f, 48f), new(-8f, 56f), _aim };
        List<(Vector2 from, Vector2 to)> stairs = new();
        if (searched)
        {
            PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules, PlayerRoadTry.Full);
            Assert.True(shown.Success, shown.Refusal?.Message);
            (path, stairs) = (shown.CoarsePath, shown.StairSteps);
        }
        PlayerRoadVerificationResult built = Verify(path, stairs);
        Assert.True(built.Accepted, built.Refusal?.Message);
    }

    /// <summary>A small island. Behind its roads flat ground, then a bank up to a terrace, or a river.</summary>
    private sealed class SmallIsland : WorldGenerator
    {
        public float Terrace;
        public bool River;
        public Action Read = () => { };
        private bool Water(float z) => River && z > 76f && z < 100f;
        public override float GetHeight(float x, float z)
        {
            Read();
            return Mathf.Abs(x) > 88f || Mathf.Abs(z - 60f) > 88f ? 0f : Water(z) ? 26f : 35f + Terrace * Mathf.Clamp01((z - 76f) / 6f);
        }
        public override Heightmap.Biome GetBiome(float x, float z, float o = 0.02f, bool w = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) => (weight, width) = (Water(z) ? 1f : 0f, 24f);
        public override int GetSeed() => 7;
    }

    /// <summary>The locations no player's road may touch, from shore to shore between the island's roads and the player.</summary>
    private readonly List<RoadLocationProtection.Footprint> _locations = new();

    /// <summary>The player behind a row of locations with one way between two of them (none where <paramref name="open"/> leaves them out):
    /// for 24 m too narrow for a cell of the network's grid to stand clear of both, wide enough for the road.</summary>
    private void BehindLocations(SmallIsland world, bool open = false)
    {
        Clear();
        (_world, _aim) = (world, new Vector2(4f, 116f));
        _scope.WithWorld(_world).WithZdos().WithZoneSystem();
        RoadNetworkGenerator.MarkLocationsReady();
        LayBase(new(-64f, 0f), new(64f, 0f));
        _locations.Clear();
        const float radius = 12f;
        float off = radius + RoadLocationProtection.Clearance(RoadConstants.RoadWidth) + 3.4f;
        foreach (int side in open ? new int[0] : new[] { -1, 1 })
        {
            for (float z = 28f; z <= 52f; z += 4f) _locations.Add(new(new Vector2(4f + side * off, z), radius));
            for (float x = off; x < 100f; x += radius) _locations.Add(new(new Vector2(4f + side * x, 40f), radius));
        }
        RoadLocationProtection.Set(_locations);
    }

    /// <summary>Where every way of a thorough search ends without a road, the same ways find one on the finer grid, and the server builds
    /// the road shown, its staircase or bridge with it. The first is given as it is found, and the search ends with it or with a better one.</summary>
    [Theory]
    [InlineData(0f, false, 0, 0)]
    [InlineData(10f, false, 0, 1)]
    [InlineData(0f, true, 1, 0)]
    public void AnAimOnlyTheFinerGridHoldsARoadToIsReachedAndBuilt(float terrace, bool river, int bridges, int stairs)
    {
        BehindLocations(new SmallIsland { Terrace = terrace, River = river });
        Assert.False(Plan(Rules).Success);

        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules, PlayerRoadTry.Full);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.True(shown.Closer);
        Assert.Equal((bridges, stairs), (shown.BridgeCount, shown.StairCount));
        WalkedInOrder(shown);
        Assert.All(shown.CoarsePath.Where(p => p.y >= 28f && p.y <= 52f), p => Assert.Equal(4f, p.x));
        PlayerRoadVerificationResult built = Verify(shown.CoarsePath, shown.StairSteps);
        Assert.True(built.Accepted, built.Refusal?.Message);
        Assert.Equal((bridges, stairs), (built.BridgeCount, built.StairCount));
        Assert.Equal(PlayerRoadCost.EncodeMaterials(shown.Cost), PlayerRoadCost.EncodeMaterials(built.Cost));

        var given = new List<PlayerRoadClientPlanner.ClientPlanOutcome>();
        PlayerRoadClientPlanner.ClientPlanOutcome last = Plan(Rules, PlayerRoadTry.Full, early: given.Add, aims: true);
        PlayerRoadClientPlanner.ClientPlanOutcome early = Assert.Single(given);
        Assert.True(early is { Success: true, Closer: true });
        Assert.True(ReferenceEquals(early, last) || PlayerRoadClientPlanner.IsBetter(last, (early.LengthMeters, early.Cost!.Effort)));
    }

    /// <summary>A search keeps off the structures that stand in the network, whose cells are the network's, on its own grid and on the finer one.</summary>
    [Theory]
    [InlineData(RoadPathfinder.CellSize)]
    [InlineData(PlayerRoadClientPlanner.CloserCell)]
    public void ASearchOnEitherGridGoesRoundWhatStands(float cell)
    {
        BehindLocations(new SmallIsland(), open: true);
        using IDisposable standing = RoadNetworkGenerator.UseCrossingOverlay(new[] { new SnapshotSpan(-52f, 40f, 52f, 40f, 4f) });
        List<Vector2>? path = RoadNetworkGenerator.NewFinder(_world, 0f, Rules, cell).FindPath(new Vector2(4f, 12f), new Vector2(4f, 68f));
        Assert.NotNull(path);
        Assert.Contains(path, p => Mathf.Abs(p.x) > 40f);
        Assert.DoesNotContain(path, p => DvergrViaduct.OverlayBlocksCell(Mathf.RoundToInt(p.x / RoadPathfinder.CellSize), Mathf.RoundToInt(p.y / RoadPathfinder.CellSize)));
    }

    /// <summary>The finer grid is searched only on a thread no way on the network's own waits for: with two threads, once every one has had its
    /// turn. A road shown that was found on the network's grid is bettered there alone.</summary>
    [Fact]
    public void ACloserLookTakesNoThreadFromTheOtherWays()
    {
        var searching = typeof(RoadParallel).GetField("s_behind", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        const int others = 1000; // threads other searches have: the least a search is given is left
        BehindLocations(new SmallIsland());
        System.IO.TextWriter console = Console.Out;
        var said = new System.IO.StringWriter();
        Console.SetOut(said);
        searching.SetValue(null, (int)searching.GetValue(null)! + others);
        try { Assert.True(Plan(Rules, PlayerRoadTry.Full).Success); }
        finally
        {
            searching.SetValue(null, (int)searching.GetValue(null)! - others);
            Console.SetOut(console);
        }
        // In the order they began. The last of them may be told after the first closer one: two threads took both turns at once.
        string line = Assert.Single(said.ToString().Split('\n'), l => l.Contains("[SURVEY]"));
        int before = line.Substring(line.IndexOf(';')).Split(';').Skip(1).TakeWhile(way => !way.Contains("(closer)")).Count();
        Assert.InRange(before, 6, 7);

        bool closer = false;
        BehindLocations(new SmallIsland { Read = () => closer |= PlayerRoadSearchReport.Now().LooksCloser }, open: true);
        Assert.True(Plan(Rules, PlayerRoadTry.Better) is { Success: true, Closer: false });
        Assert.False(closer);
    }

    /// <summary>A road found on the finer grid is given while the ways on the network's own grid still search. The time to look for a better
    /// one over, the finer grid is searched no more, and those go on until one has a road.</summary>
    [Fact]
    public void TheOtherWaysGoOnUntilOneHasARoad()
    {
        System.Reflection.FieldInfo mine = typeof(PlayerRoadSearchReport.Way).GetField("t_mine", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        using var shown = new System.Threading.ManualResetEventSlim();
        BehindLocations(new SmallIsland { Read = () => { if (mine.GetValue(null) is PlayerRoadSearchReport.Way { Closer: false }) Hang.For(shown, "no road was found on the finer grid"); } }, open: true);
        var due = new List<Action>();
        var given = new List<PlayerRoadClientPlanner.ClientPlanOutcome>();
        System.IO.TextWriter console = Console.Out;
        var said = new System.IO.StringWriter();
        int workers = DevBuild.IslandWorkers;
        Console.SetOut(said);
        DevBuild.IslandWorkers = 28; // a thread for every way on either grid
        RoadParallel.EndBudget();
        PlayerRoadClientPlanner.Later = (_, act) => { lock (due) due.Add(act); return new System.IO.MemoryStream(); };
        PlayerRoadClientPlanner.ClientPlanOutcome last;
        try
        {
            last = Plan(Rules, PlayerRoadTry.Full, aims: true, early: road =>
            {
                given.Add(road);
                foreach (Action act in due.ToArray()) act();
                shown.Set();
            });
        }
        finally
        {
            shown.Set();
            DevBuild.IslandWorkers = workers;
            RoadParallel.EndBudget();
            Console.SetOut(console);
        }
        Assert.True(Assert.Single(given) is { Success: true, Closer: true });
        Assert.True(last.Success);
        Assert.Equal(2, due.Count);
        string line = Assert.Single(said.ToString().Split('\n'), l => l.Contains("[SURVEY]"));
        Assert.Contains(line.Split(';').Skip(1), way => !way.Contains("(closer)") && int.Parse(way.Split(',')[1].Trim().Split(' ')[0]) > 0);
    }

    /// <summary>A player's road sets off from the end of a road where that is close, not from its middle with a stub left past it, whichever
    /// way finds it; from a road's middle where its end is far.</summary>
    [Theory]
    [InlineData(20f, PlayerRoadTry.Quick, 20f)]
    [InlineData(20f, PlayerRoadTry.Full, 20f)]
    [InlineData(20f, PlayerRoadTry.Better, 20f)]
    [InlineData(64f, PlayerRoadTry.Quick, 8f)]
    public void AnEndCloseByIsGoneOnFrom(float end, PlayerRoadTry search, float from)
    {
        Clear();
        (_world, _aim) = (new SmallIsland(), new Vector2(8f, 40f));
        _scope.WithWorld(_world).WithZdos().WithZoneSystem();
        RoadNetworkGenerator.MarkLocationsReady();
        LayBase(new(-64f, 0f), new(end, 0f));
        PlayerRoadClientPlanner.ClientPlanOutcome shown = Plan(Rules, search);
        Assert.True(shown.Success, shown.Refusal?.Message);
        Assert.True(Vector2.Distance(shown.CoarsePath[0], new Vector2(from, 0f)) < (from == end ? 2f : 10f), $"from {shown.CoarsePath[0]} by {shown.Line}");
        Assert.Equal(0f, shown.StubMeters);
    }

    /// <summary>What a long search keeps for speed is let go of as it ends, and a search after it finds the same road.</summary>
    [Fact]
    public void ALongSearchLeavesNothingBehind()
    {
        PlayerRoadClientPlanner.ClientPlanOutcome first = Plan(Rules);
        Assert.True(IslandMemos.Held(0) > 0);
        Assert.True(Plan(Rules, PlayerRoadTry.Full).Success);
        Assert.Equal(0, IslandMemos.Held(0));
        PlayerRoadClientPlanner.ClientPlanOutcome again = Plan(Rules);
        Assert.Equal(first.CoarsePath, again.CoarsePath);
        Assert.Equal(first.BridgeCount, again.BridgeCount);
    }

    /// <summary>The closer look ends as the player cancels the search, or aims elsewhere while it is left to end by itself: then the refusal
    /// it had stands. One left before looks no closer at all.</summary>
    [Fact]
    public void ACloserLookEndsWithTheAimItIsFor()
    {
        using var stop = new System.Threading.CancellationTokenSource();
        BehindLocations(new SmallIsland { Read = () => { if (PlayerRoadSearchReport.Now().LooksCloser) stop.Cancel(); } });
        Assert.True(Plan(Rules, PlayerRoadTry.Full, aimed: stop.Token) is { Success: false, Closer: false, Refusal: not null });
        Assert.True(stop.IsCancellationRequested);

        bool closer = false;
        BehindLocations(new SmallIsland { Read = () => closer |= PlayerRoadSearchReport.Now().LooksCloser });
        Assert.True(Plan(Rules, PlayerRoadTry.Full, aimed: stop.Token) is { Success: false, Closer: false, Refusal: not null });
        Assert.False(closer);

        using var cancel = new System.Threading.CancellationTokenSource();
        BehindLocations(new SmallIsland { Read = () => { if (PlayerRoadSearchReport.Now().LooksCloser) cancel.Cancel(); } });
        Assert.ThrowsAny<OperationCanceledException>(() => Plan(Rules, PlayerRoadTry.Full, stop: cancel.Token));
        Assert.True(cancel.IsCancellationRequested);
    }

    /// <summary>A plan is stopped inside its searches, not only between them.</summary>
    [Fact]
    public void AStoppedSearchEnds()
    {
        using var stop = new System.Threading.CancellationTokenSource();
        stop.Cancel();
        using (PlayerRoadVerifier.StopsWith(stop.Token))
            Assert.Throws<OperationCanceledException>(() => new RoadPathfinder(_world, Rules).FindPath(new Vector2(-64f, 0f), new Vector2(64f, 0f)));
        Assert.NotNull(new RoadPathfinder(_world, Rules).FindPath(new Vector2(-64f, 0f), new Vector2(-64f, 64f)));
        Assert.ThrowsAny<OperationCanceledException>(() => Plan(Rules, PlayerRoadTry.Full, stop: stop.Token));
    }

    /// <summary>The road goes on from one found before, that one unchanged up to where it leaves it.</summary>
    [Fact]
    public void ARoadGoesOnFromOneFoundBefore()
    {
        var found = new List<Vector2> { new(64f, 40f), new(48f, 40f), new(32f, 40f), new(32f, 24f) };
        PlayerRoadClientPlanner.ClientPlanOutcome on = Plan(Rules, onward: found);
        Assert.True(on.Success, on.Refusal?.Message);
        Assert.True(on.Onward);
        Assert.Equal(found, on.CoarsePath.Take(found.Count));
        Assert.True(Verify(on.CoarsePath).Accepted);
        // One that leads nowhere: searched afresh.
        PlayerRoadClientPlanner.ClientPlanOutcome afresh = Plan(Rules, onward: new List<Vector2> { new(64f, 40f), new(0f, 40f) });
        Assert.True(afresh.Success, afresh.Refusal?.Message);
        Assert.False(afresh.Onward);
    }

    /// <summary>A road with no way on from one found before is soon searched afresh: the way on has a small part of a quick search's
    /// steps, the search afresh all of them.</summary>
    [Fact]
    public void AWayOnThatIsNotFoundIsSoonGivenUpForASearchAfresh()
    {
        var finders = new List<RoadPathfinder>();
        RoadNetworkGenerator.ConfigureFinders(finder =>
        {
            // No viaduct on from the road found: its search looks along this side of the valley for a way across.
            if (finders.Count == 0) finder.Viaducts = false;
            finders.Add(finder);
        });
        try
        {
            PlayerRoadClientPlanner.ClientPlanOutcome afresh = Plan(Rules, onward: new List<Vector2> { new(64f, 40f), new(48f, 40f) });
            Assert.True(afresh.Success, afresh.Refusal?.Message);
            Assert.False(afresh.Onward);
        }
        finally { RoadNetworkGenerator.ConfigureFinders(null); }
        Assert.True(finders[0].LastSearchRanOut);
        Assert.True(finders[0].MaxIterations * 10 <= PlayerRoadClientPlanner.ClientSearchBudget, $"{finders[0].MaxIterations} steps");
        Assert.Equal(PlayerRoadClientPlanner.ClientSearchBudget, finders[1].MaxIterations);
    }

    /// <summary>A search says one line as it ends: whose road was offered, where it went on from, and what each way searched.</summary>
    [Fact]
    public void ASearchSaysOneLineAsItEnds()
    {
        string Said(Action search)
        {
            System.IO.TextWriter console = Console.Out;
            var said = new System.IO.StringWriter();
            Console.SetOut(said);
            try { search(); }
            finally { Console.SetOut(console); }
            return Assert.Single(said.ToString().Split('\n'), line => line.Contains("[SURVEY]"));
        }
        string found = Said(() => Plan(Rules));
        Assert.Matches(@"^\[DEBUG\] \[SURVEY\] Quick search to \(-64\.0, 0\.0\): road of \d+ m by Quick in \d+ ms; Quick 1 try, [1-9]\d* steps, search \d+ ms, check \d+ ms\s*$", found);

        string on = Said(() => Plan(Rules, onward: new List<Vector2> { new(64f, 40f), new(48f, 40f), new(32f, 40f), new(32f, 24f) }));
        Assert.Contains("(-64.0, 0.0) on from (32.0, 24.0): road of ", on);
        Assert.Contains(" by Onward in ", on);
        Assert.DoesNotContain("Quick 1 try", on);

        using var stop = new System.Threading.CancellationTokenSource();
        stop.Cancel();
        Assert.Contains("Quick search to (-64.0, 0.0): stopped in ", Said(() => Assert.ThrowsAny<OperationCanceledException>(() => Plan(Rules, stop: stop.Token))));

        // No road: every way searched is told, each with its own steps (the player aims elsewhere by then: no closer look).
        // Tight stair layout caps keep the impossible-valley check fast while still exercising every search way.
        _valley.Face = 2.5f;
        string none = Said(() => Plan(Rules with { Viaducts = false, StairLegExpansions = 80, StairTotalExpansions = 200, StairStall = 40 },
            PlayerRoadTry.Full, aimed: new System.Threading.CancellationToken(true)));
        Assert.Contains("Full ", none);
        Assert.Contains("OtherWay ", none);
    }

    /// <summary>The searches at work and how the last one ended are read from the same report as its line: a stopped one ends nothing.</summary>
    [Fact]
    public void ASearchAtWorkIsReadAsItRunsAndHowItEndedAfter()
    {
        PlayerRoadSearchReport.ForgetLast();
        var seen = new List<PlayerRoadSearches>();
        RoadNetworkGenerator.ConfigureFinders(_ => seen.Add(PlayerRoadSearchReport.Now()));
        PlayerRoadClientPlanner.ClientPlanOutcome found;
        try { found = Plan(Rules); }
        finally { RoadNetworkGenerator.ConfigureFinders(null); }
        PlayerRoadSearches.Working way = Assert.Single(seen[0].Ways);
        Assert.Equal((PlayerRoadClientPlanner.SearchLine.Quick, PlayerRoadStep.Path, 0L), (way.Line, way.Step, way.Steps));
        // Its road is checked: the steps of its search stand.
        way = Assert.Single(seen[1].Ways);
        Assert.Equal(PlayerRoadStep.Check, way.Step);
        Assert.True(way.Steps > 0);
        Assert.Null(seen[1].Last);

        PlayerRoadSearches after = PlayerRoadSearchReport.Now();
        Assert.Empty(after.Ways);
        Assert.Equal((PlayerRoadClientPlanner.SearchLine.Quick, true, found.LengthMeters), (after.Last!.Value.Line, after.Last.Value.Road, after.Last.Value.Metres));
        using var stop = new System.Threading.CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Plan(Rules, stop: stop.Token));
        Assert.Equal(after.Last, PlayerRoadSearchReport.Now().Last);
        PlayerRoadSearchReport.ForgetLast();
        Assert.Null(PlayerRoadSearchReport.Now().Last);
    }

    private static PlayerRoadClientPlanner.ClientPlanOutcome FoundTo(Vector2 aim, List<Vector2>? path = null) => new()
    {
        Success = true, HasLiveTail = true, NetworkVersion = 7, PlannedMarks = { aim }, CoarsePath = path ?? new List<Vector2> { new(0f, 0f), aim },
    };

    [Fact]
    public void ARoadFoundIsThereAgainAsThePlayerAimsBackAtItsEnd()
    {
        PlayerRoadSavedRoutes.Clear();
        PlayerRoadClientPlanner.ClientPlanOutcome near = FoundTo(new Vector2(20f, 0f)), far = FoundTo(new Vector2(23f, 0f));
        PlayerRoadSavedRoutes.Found(near, freeBuild: false);
        PlayerRoadSavedRoutes.Found(far, freeBuild: false);
        PlayerRoadClientPlanner.ClientPlanOutcome? To(float x, int version = 7, bool free = false) => PlayerRoadSavedRoutes.FoundTo(new Vector2(x, 0f), 5f, version, free);
        Assert.Same(near, To(21f));
        Assert.Same(far, To(22f));
        Assert.Null(To(28f));
        // Of other roads, or at another price.
        Assert.Null(To(21f, version: 8));
        Assert.Null(To(21f, free: true));
        // A later one to the same place takes its place.
        PlayerRoadClientPlanner.ClientPlanOutcome better = FoundTo(new Vector2(20.5f, 0f));
        PlayerRoadSavedRoutes.Found(better, freeBuild: false);
        Assert.Same(better, To(20f));
        // By other settings it is planned again, on from the same road.
        PlayerRoadSavedRoutes.ForgetPlans();
        Assert.Null(To(20f));
        Assert.NotNull(PlayerRoadSavedRoutes.Toward(new Vector2(40f, 0f), 0, 8f));
        PlayerRoadSavedRoutes.Clear();
    }

    [Fact]
    public void WithNoRoomForAnotherTheRoadFoundFurthestAwayGoes()
    {
        PlayerRoadSavedRoutes.Clear();
        PlayerRoadSavedRoutes.Found(FoundTo(new Vector2(0f, 50f)), freeBuild: false);
        PlayerRoadSavedRoutes.Found(FoundTo(new Vector2(0f, 500f)), freeBuild: false);
        for (int i = 0; i < PlayerRoadSavedRoutes.MostFound - 1; i++) PlayerRoadSavedRoutes.Found(FoundTo(new Vector2(2f * i, 0f)), freeBuild: false);
        Assert.NotNull(PlayerRoadSavedRoutes.FoundTo(new Vector2(0f, 50f), 5f, 7, false));
        Assert.Null(PlayerRoadSavedRoutes.FoundTo(new Vector2(0f, 500f), 5f, 7, false));
        PlayerRoadSavedRoutes.Clear();
    }

    [Fact]
    public void TheRoadFoundNearestTheAimIsGoneOnFrom()
    {
        PlayerRoadSavedRoutes.Clear();
        Assert.Null(PlayerRoadSavedRoutes.Toward(new Vector2(50f, 0f), 0, 8f));
        var found = new List<Vector2> { new(0f, 0f), new(8f, 0f), new(16f, 0f), new(24f, 0f) };
        PlayerRoadSavedRoutes.Found(FoundTo(new Vector2(24f, 0f), found), freeBuild: false);
        Assert.Equal(found, PlayerRoadSavedRoutes.Toward(new Vector2(40f, 0f), 0, 8f)!.Points);
        // Back along it: cut where it passes the aim.
        Assert.Equal(found.Take(2), PlayerRoadSavedRoutes.Toward(new Vector2(8f, 9f), 0, 8f)!.Points);
        // Nearest the network itself: nothing to go on from.
        Assert.Null(PlayerRoadSavedRoutes.Toward(new Vector2(-20f, 0f), 0, 8f));
        // A stake: its own route is kept, and the roads before it are not.
        PlayerRoadSavedRoutes.Add(new PlayerRoadRoute(found));
        Assert.Null(PlayerRoadSavedRoutes.Toward(new Vector2(40f, 0f), 1, 8f));
        Assert.Null(PlayerRoadSavedRoutes.FoundTo(new Vector2(24f, 0f), 5f, 7, false));
        PlayerRoadSavedRoutes.Found(FoundTo(new Vector2(60f, 0f)), freeBuild: false);
        // The stake removed, they are there again, and the one found past it is not.
        PlayerRoadSavedRoutes.RemoveFrom(0);
        Assert.NotNull(PlayerRoadSavedRoutes.FoundTo(new Vector2(24f, 0f), 5f, 7, false));
        Assert.Null(PlayerRoadSavedRoutes.FoundTo(new Vector2(60f, 0f), 5f, 7, false));
        PlayerRoadSavedRoutes.Clear();
    }
}
