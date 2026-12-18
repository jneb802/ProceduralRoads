using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A manual road's budget and what players are told while it is planned: every
/// manual road command (road_connect, road_path, road_mark build) reads one budget parameter in one home
/// (ManualRoadCommands.TakeBudget), which raises the road's search and its staircases' allowance together
/// (ManualRoads.SearchRules); a road refused after its search ran out says so and how to give it more; and players hear the
/// planning start, how far it got every 30 s, and its end, each line sent once.
/// </summary>
public sealed class ManualRoadBudgetTests : IDisposable
{
    /// <summary>Flat meadows at 40 m, 400 m round, in the sea.</summary>
    private sealed class SquareIsland : WorldGenerator
    {
        public override float GetHeight(float x, float z) => Mathf.Abs(x) < 400f && Mathf.Abs(z) < 400f ? 40f : -50f;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0; width = 0; }
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => GetHeight(x, z) > 0f ? Heightmap.Biome.Meadows : Heightmap.Biome.Ocean;
        public override int GetSeed() => 77;
    }

    private readonly ValheimWorldScope _world = new ValheimWorldScope()
        .WithWorld(new SquareIsland()).WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true).WithCommands().WithCheats();
    private readonly Terminal _console = new();
    private static readonly RoadRules Rules = RoadRules.Plain with { JunctionStep = RoadPathfinder.DefaultJunctionStep };
    /// <summary>What players were told (ManualRoads.TellPlayers), one entry per message sent.</summary>
    private readonly List<string> _told = new();

    public ManualRoadBudgetTests()
    {
        RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld(); PlacedLocations.Reset(); StructureGround.Rebuild();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        RoadRules.AmbientForTests = Rules;
        RoadNetworkGenerator.ConfigureFinders(f => { f.TerrainVarianceThreshold = 1000f; f.Meander = 0f; });
        ManualRoadCommands.Register();
        ManualRoads.TellPlayers = _told.Add;
    }

    public void Dispose()
    {
        ManualRoads.Reset();
        ManualRoads.TellPlayers = null;
        ManualRoadCommands.OffMainThread = null;
        RoadRules.AmbientForTests = RoadRules.Plain;
        RoadNetworkGenerator.ConfigureFinders(null);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld(); PlacedLocations.Reset(); StructureGround.Rebuild();
        _world.Dispose();
    }

    private string[] Run(string line) { int from = _console.Output.Count; _console.TryRunCommand(line); return _console.Output.Skip(from).ToArray(); }

    private static RoadSpatialGrid.PlannedPath Laid(Vector2 a, Vector2 b, float h)
    {
        var points = new List<Vector2>();
        int n = Mathf.CeilToInt(Vector2.Distance(a, b));
        for (int i = 0; i <= n; i++) points.Add(Vector2.Lerp(a, b, i / (float)n));
        return new RoadSpatialGrid.PlannedPath(points, points.Select(_ => h).ToList(), points.Select(_ => default(RoadPointDebugInfo)).ToList(), 4f, n, false);
    }

    [Fact]
    public void ConnectedPlayersPreventBuildsButNotDrafts()
    {
        Trunk();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        var queued = QueuedSearches();
        ZNet.instance.Peers.Add(21, new ZNetPeer());
        Run("road_mark add -60 -60");
        Run("road_mark add 60 -60");
        string[] draft = Run("road_mark list");
        Assert.Equal(3, draft.Length);
        foreach (string command in new[] { "road_connect 0 -60", "road_connect player 21 force",
            "road_path -60,-60 60,-60 budget 100000 force", "road_mark build budget 100000 force" })
            Assert.Contains("other players", Assert.Single(Run(command)));
        Assert.Equal(draft, Run("road_mark list"));
        Assert.Empty(queued);
        Assert.Empty(_told);
        Assert.False(ManualRoads.Busy);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal("Last mark removed.", Assert.Single(Run("road_mark undo")));
        Assert.StartsWith("Marks cleared.", Assert.Single(Run("road_mark clear")));
    }

    [Fact]
    public void JoiningDuringSearchPreservesNetworkAndDraftUntilSoloRetry()
    {
        Trunk();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        Run("road_mark add -60 -60");
        Run("road_mark add 60 -60");
        string[] draft = Run("road_mark list");
        var queued = QueuedSearches();
        Run("road_mark build force");
        ZNet.instance.Peers.Add(20, new ZNetPeer { Ready = false });
        ZNet.instance.Peers.Add(21, new ZNetPeer());
        Assert.Single(queued)();
        Assert.Contains("other players", _console.Output.Last());
        Assert.False(ManualRoads.Busy);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(draft, Run("road_mark list"));

        ZNet.instance.Peers.Clear();
        ManualRoadCommands.OffMainThread = null;
        Assert.StartsWith("Road added:", Run("road_mark build force").Last());
        Assert.Equal("No marks.", Assert.Single(Run("road_mark list")));
    }

    /// <summary>A join refused while the search held the world leaves its peer listed until the socket closes. It is not a
    /// connected player and must not throw the finished search away (JoinHold.ConnectedPlayers, generation's count too).</summary>
    [Fact]
    public void APeerRefusedDuringTheSearchDoesNotStopTheBuild()
    {
        Trunk();
        Run("road_mark add -60 -60");
        Run("road_mark add 60 -60");
        var queued = QueuedSearches();
        Run("road_mark build force");
        ZNet.instance.Peers.Add(21, new ZNetPeer { Ready = false });
        Assert.Single(queued)();
        Assert.StartsWith("Road added:", _console.Output.Last());
        Assert.Equal("No marks.", Assert.Single(Run("road_mark list")));
    }

    [Fact]
    public void LaunchFailureReleasesTheWorldAndAllowsRetry()
    {
        Trunk();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        ManualRoadCommands.OffMainThread = (_, _) => throw new InvalidOperationException("Launch failed");
        const string command = "road_path -60,-60 60,-60";
        Assert.Equal("Road not added: Launch failed", Run(command).Last());
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.False(LocationLevelling.Sealed);
        Assert.False(ManualRoads.CancelSearch());
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(new[] { ManualRoads.PlanningStartedSaid(Rules.ManualPathfindingMaxIterations), ManualRoads.PlanningEndedSaid }, _told);

        ManualRoadCommands.OffMainThread = null;
        Assert.StartsWith("Road added:", Run(command).Last());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualWorkerReleasesItsOwnHeightCacheEvenOnCancellation(bool cancel)
    {
        Trunk();
        var world = WorldGenerator.instance!;
        for (int i = 0; i < 2; ++i)
        {
            var request = ManualRoads.BeginSearch(Rules, new[] { new Vector2(-60f, -60f), new Vector2(60f, -60f) }, false, true, null);
            RoadNetworkGenerator.GenerationScratch? cache = null;
            Exception? failure = null;
            ManualRoads.RunOffMainThread(() =>
            {
                RoadNetworkGenerator.ConfigureFinders(f =>
                {
                    f.TerrainVarianceThreshold = 1000f;
                    f.Meander = 0f;
                    BiomeBlendedHeight.GetBlendedHeight(0f, 0f, world);
                    cache = BiomeBlendedHeight.WorkerCacheForTests;
                    if (cancel) throw new OperationCanceledException();
                });
                try { return ManualRoads.SearchFor(request); }
                finally { RoadNetworkGenerator.ConfigureFinders(null); }
            }, (plan, error) =>
            {
                failure = error;
                ManualRoads.EndSearch();
            });
            Assert.True(System.Threading.SpinWait.SpinUntil(() =>
            {
                ManualRoads.Tick();
                return !ManualRoads.Busy;
            }, TimeSpan.FromSeconds(30)));
            if (cancel) Assert.IsAssignableFrom<OperationCanceledException>(failure);
            else Assert.Null(failure);
            Assert.NotNull(cache);
            Assert.True(cache!.Released);
        }
    }

    /// <summary>A trunk along z = 0 at the ground's height.</summary>
    private static void Trunk()
    {
        float ground = WorldGenerator.instance!.GetHeight(0f, 0f);
        RoadSpatialGrid.Commit(Laid(new Vector2(-100f, 0f), new Vector2(100f, 0f), ground));
        RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    /// <summary>The searches handed off the main thread, each run (search, then its result said) when the test says.</summary>
    private static List<Action> QueuedSearches()
    {
        var queued = new List<Action>();
        ManualRoadCommands.OffMainThread = (search, done) => queued.Add(() =>
        {
            ManualRoads.Plan? plan = null; Exception? thrown = null;
            try { plan = search(); } catch (Exception ex) { thrown = ex; }
            done(plan, thrown);
        });
        return queued;
    }

    /// <summary>The one reading of the budget (ManualRoadCommands.TakeBudget): the word budget and a whole number above 0 after it,
    /// anywhere among the words, taken out of them; any number given; none is the default (null). Twice, or without such a number,
    /// refused with how to give it.</summary>
    [Fact]
    public void TheBudgetParameterIsReadInOneHome()
    {
        string[] words = { "120,-450", "budget", "90000", "180,-470", "force" };
        Assert.Equal(90000, ManualRoadCommands.TakeBudget(ref words));
        Assert.Equal(new[] { "120,-450", "180,-470", "force" }, words);
        words = new[] { "build", "budget", "1,000,000" };
        Assert.Equal(1000000, ManualRoadCommands.TakeBudget(ref words));
        Assert.Equal(new[] { "build" }, words);
        words = new[] { "0", "-40" };
        Assert.Null(ManualRoadCommands.TakeBudget(ref words));
        Assert.Equal(new[] { "0", "-40" }, words);
        foreach (string[] wrong in new[] { new[] { "budget" }, new[] { "budget", "0" }, new[] { "budget", "-5" }, new[] { "budget", "lots" },
                     new[] { "budget", "2.5" }, new[] { "budget", "10", "budget", "20" } })
        {
            string[] w = wrong;
            var refused = Assert.Throws<ArgumentException>(() => ManualRoadCommands.TakeBudget(ref w));
            Assert.Contains("budget <steps>", refused.Message);
        }
    }

    /// <summary>All three manual road commands take the budget through that one home: each search starts on the budget given (told
    /// to players as it starts), or on the default where none is; road_mark takes it only with build.</summary>
    [Fact]
    public void EveryManualRoadCommandSearchesOnTheBudgetItGives()
    {
        Trunk();
        var queued = QueuedSearches();
        int defaultBudget = Rules.ManualPathfindingMaxIterations;

        Run("road_connect 0 -40 budget 45000");
        Assert.Equal(ManualRoads.PlanningStartedSaid(45000), Assert.Single(_told));
        queued.Last()();
        Run("road_path -60,-60 60,-60 budget 46000");
        Assert.Equal(ManualRoads.PlanningStartedSaid(46000), _told[2]);
        queued.Last()();
        Run("road_mark add -60 -90");
        Run("road_mark add 60 -90");
        Run("road_mark build budget 47000 force");
        Assert.Equal(ManualRoads.PlanningStartedSaid(47000), _told[4]);
        queued.Last()();
        Run("road_path -60,-120 60,-120");
        Assert.Equal(ManualRoads.PlanningStartedSaid(defaultBudget), _told[6]);
        queued.Last()();
        Assert.Equal(4, queued.Count);

        // budget goes only with road_mark build, and a budget with no number is refused before any search.
        Assert.Equal("Road not added: budget goes only with road_mark build.", Assert.Single(Run("road_mark add 0 -30 budget 5")));
        Assert.StartsWith("Road not added: budget takes a whole number", Assert.Single(Run("road_connect 0 -40 budget")));
        Assert.Equal(4, queued.Count);
    }

    /// <summary>One budget raises the road's search and its staircases' allowances in proportion (ManualRoads.SearchRules); no budget
    /// leaves the staircases' as generation's.</summary>
    [Fact]
    public void OneBudgetRaisesTheRoadSearchAndTheStaircasesTogether()
    {
        RoadRules none = ManualRoads.SearchRules(RoadRules.Default, null);
        Assert.Equal(RoadRules.Default.ManualPathfindingMaxIterations, none.PathfindingMaxIterations);
        Assert.Equal(RoadRules.Default with { PathfindingMaxIterations = none.PathfindingMaxIterations }, none);

        int twice = 2 * RoadRules.Default.ManualPathfindingMaxIterations;
        RoadRules more = ManualRoads.SearchRules(RoadRules.Default, twice);
        Assert.Equal(twice, more.PathfindingMaxIterations);
        Assert.Equal(2 * RoadStairRuns.GenerationExpansions, more.StairLegExpansions);
        Assert.Equal(2 * RoadStairRuns.GenerationTotalExpansions, more.StairTotalExpansions);
        Assert.Equal(2 * RoadStairRuns.GenerationStall, more.StairStall);
        Assert.Equal(2 * RoadRules.Default.EntryTotalExpansions, more.EntryTotalExpansions);
        Assert.Equal(2 * RoadRules.Default.EntryStall, more.EntryStall);
        // Never below one step, never past the largest.
        Assert.Equal(1, ManualRoads.SearchRules(RoadRules.Default, 1).StairStall);
        Assert.Equal(int.MaxValue, ManualRoads.SearchRules(RoadRules.Default, int.MaxValue).StairTotalExpansions);
    }

    /// <summary>The suggestion's words: which search ran out (the road's, or the staircase layout its lay ended on), of what
    /// budget, how to give more, and that more may take longer.</summary>
    [Fact]
    public void TheBudgetSuggestionSaysWhatRanOutAndHowToGiveMore()
    {
        Assert.Equal("The road's search ran out of its budget of 30 000 search steps. Run the same command again with a bigger budget: "
            + "add budget <steps> with more than 30000. A bigger budget may take longer, with the world held meanwhile.",
            ManualRoads.BudgetSaid(30000, stairs: false));
        Assert.Equal("The staircase's search ran out of its allowance, which the budget of 30 000 search steps sets. Run the same command "
            + "again with a bigger budget: add budget <steps> with more than 30000. A bigger budget may take longer, with the world held meanwhile.",
            ManualRoads.BudgetSaid(30000, stairs: true));
    }

    /// <summary>A refusal from road_connect suggests a bigger budget only where the reason it gives (its main one) is a
    /// search that ran out of its budget (RoadNetworkGenerator.RoadCapture.RanOut); a road refused for another reason, its other
    /// tries' searches out of budget or not, is told nothing of the budget.</summary>
    [Fact]
    public void ConnectSuggestsABiggerBudgetOnlyWhereItsReasonRanOut()
    {
        var from = new Vector2(10f, 20f);
        var refused = new List<(string why, Vector2? at)> { ("refused: too steep", null), ("refused: too steep", null), ("no route to the network", null) };
        Assert.DoesNotContain("budget", ManualRoads.ConnectRefusal(from, refused, null, new HashSet<int>(), 500));
        // The one search that ran out was a try refused for a reason the line does not lead with.
        Assert.DoesNotContain("budget", ManualRoads.ConnectRefusal(from, refused, null, new HashSet<int> { 2 }, 500));
        Assert.EndsWith("Nothing added. " + ManualRoads.BudgetSaid(500, stairs: false),
            ManualRoads.ConnectRefusal(from, new List<(string why, Vector2? at)> { ("no route to the network", null) }, null, new HashSet<int> { 0 }, 500));
    }

    /// <summary>A road refused after its search ran out of its budget says so, in its one result line, with how to run it again on
    /// more: road_connect and road_path alike. A road refused for another reason at the same place, its search ended with budget
    /// to spare, is told nothing of the budget.</summary>
    [Fact]
    public void ARoadRefusedOnItsBudgetSaysSoAndSuggestsABiggerOne()
    {
        Trunk();
        string connect = Run("road_connect 0 -60 budget 1").Last();
        Assert.StartsWith("Road not added: ", connect);
        Assert.Contains("The road's search ran out of its budget of 1 search steps.", connect);
        Assert.Contains("Run the same command again with a bigger budget: add budget <steps> with more than 1. A bigger budget may take longer", connect);

        string path = Run("road_path -60,-60 60,-60 budget 1").Last();
        Assert.StartsWith("Road not added: Leg 1 ", path);
        Assert.Contains("The road's search ran out of its budget of 1 search steps.", path);

        // A leg into the sea: refused at the same place, its search out of cells long before its budget, so no suggestion.
        string sea = Run("road_path 380,-60 600,-60").Last();
        Assert.StartsWith("Road not added: ", sea);
        Assert.DoesNotContain("budget", sea);

        // On the default budget the same road is found: no suggestion where none ran out.
        Assert.StartsWith("Road added: ", Run("road_path -60,-60 60,-60").Last());
    }

    /// <summary>
    /// The network rule (each line sent once) and cadence: players are told the planning started, once; while it
    /// runs, one "still planning" line every 30 s with the steps used so far (the command's console too), never twice for one
    /// period however late a frame comes; and its end, once. Five messages for a search that ran 2 min 10 s, a frame every second
    /// after its first. A command refused before its search tells players nothing.
    /// </summary>
    [Fact]
    public void PlayersHearThePlanningStartEveryThirtySecondsAndItsEndEachOnce()
    {
        Trunk();
        Run("road_connect 0 -40 budget 0");
        Assert.Empty(_told);

        var go = new System.Threading.ManualResetEventSlim();
        ManualRoadCommands.OffMainThread = (search, done) => ManualRoads.RunOffMainThread(() => { go.Wait(); return search(); }, done);
        Run("road_connect 0 -40");
        Assert.Equal(new[] { ManualRoads.PlanningStartedSaid(Rules.ManualPathfindingMaxIterations) }, _told);
        int console = _console.Output.Count;

        string still = ManualRoads.StillPlanningSaid(0, Rules.ManualPathfindingMaxIterations);
        ManualRoads.Tick(100.0);                                  // the first frame: the clock starts
        for (double t = 101.0; t < 130.0; t += 1.0) ManualRoads.Tick(t);
        Assert.Single(_told);
        ManualRoads.Tick(130.0);
        Assert.Equal(2, _told.Count);
        Assert.Equal(still, _told[1]);
        ManualRoads.Tick(131.0);
        // A frame 70 s late says one line, not two, and the cadence keeps its 30 s steps.
        ManualRoads.Tick(201.0);
        Assert.Equal(3, _told.Count);
        ManualRoads.Tick(219.0);
        Assert.Equal(3, _told.Count);
        ManualRoads.Tick(220.0);
        Assert.Equal(4, _told.Count);
        Assert.Equal(new[] { still, still, still }, _console.Output.Skip(console).ToArray());

        go.Set();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (ManualRoads.Busy && DateTime.UtcNow < deadline) { ManualRoads.Tick(221.0); System.Threading.Thread.Sleep(5); }
        Assert.False(ManualRoads.Busy);
        Assert.Equal(5, _told.Count);
        Assert.Equal(ManualRoads.PlanningEndedSaid, _told[4]);
        ManualRoads.Tick(400.0);
        Assert.Equal(5, _told.Count);
        Assert.Matches("^Road (added|not added): ", _console.Output.Last());
    }

    /// <summary>The "still planning" line is the owner's example's shape: steps so far of the budget, thousands apart by a space.</summary>
    [Fact]
    public void TheStillPlanningLineShowsTheStepsUsedOfTheBudget() =>
        Assert.Equal("Still planning a road: 18 400 / 30 000 search steps.", ManualRoads.StillPlanningSaid(18400, 30000));
}
