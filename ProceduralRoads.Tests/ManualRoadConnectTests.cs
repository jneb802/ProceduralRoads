using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// road_connect is the generator's join (RoadNetworkGenerator.JoinTo, the one owner of how a location or a point is joined
/// to the network): a road to the first junction its search finds that is refused is tried again to the next, as the
/// generator tries it; inside a location it warns once and, run again, joins the location as the generator would; and what it
/// refuses it says in one line, without a stack.
/// </summary>
public sealed class ManualRoadConnectTests : IDisposable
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
    private readonly int _joinRetries = RoadNetworkGenerator.JoinRetries;
    /// <summary>The settings this class's roads are planned with, commands included (RoadRules.FromConfig): plain roads joining at the junction step.</summary>
    private static readonly RoadRules Rules = RoadRules.Plain with { JunctionStep = RoadPathfinder.DefaultJunctionStep };

    private readonly ITestOutputHelper _output;

    public ManualRoadConnectTests(ITestOutputHelper output)
    {
        _output = output;
        RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld(); PlacedLocations.Reset(); StructureGround.Rebuild();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        RoadRules.AmbientForTests = Rules;
        RoadNetworkGenerator.ConfigureFinders(f => { f.TerrainVarianceThreshold = 1000f; f.Meander = 0f; });
        ManualRoadCommands.Register();
        // Every command runs at one time: a second run is within the first's window however long the test takes.
        ManualRoadCommands.NowForTests = new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);
    }

    public void Dispose()
    {
        ManualRoadCommands.OffMainThread = null;
        ManualRoadCommands.NowForTests = null;
        RoadRules.AmbientForTests = RoadRules.Ambient with { JoinRetries = _joinRetries };
        RoadRules.AmbientForTests = RoadRules.Plain;
        RoadNetworkGenerator.ConfigureFinders(null);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld(); PlacedLocations.Reset(); StructureGround.Rebuild();
        _world.Dispose();
    }

    private string[] Run(string line) { int from = _console.Output.Count; _console.TryRunCommand(line); return _console.Output.Skip(from).ToArray(); }

    /// <summary>
    /// The points a join aims at (RoadSpatialGrid.RoadTargets, road_connect's hints sampled from them by index) come in one order
    /// for one network, sorted by x then z, however its map grew: two roads stored in either order give the same list.
    /// </summary>
    [Fact]
    public void TheJoinTargetsOfANetworkComeInOneOrderWhateverOrderItsRoadsWereStoredIn()
    {
        var roads = new[] { Laid(new Vector2(-150f, 40f), new Vector2(150f, -60f), 40f), Laid(new Vector2(-30f, -170f), new Vector2(20f, 170f), 40f) };
        List<Vector2> Stored(IEnumerable<RoadSpatialGrid.PlannedPath> order)
        {
            RoadSpatialGrid.Clear();
            foreach (RoadSpatialGrid.PlannedPath road in order) RoadSpatialGrid.Commit(road);
            RoadSpatialGrid.FinalizeRoadNetwork();
            return RoadSpatialGrid.RoadTargets(_ => true);
        }
        List<Vector2> forward = Stored(roads), backward = Stored(roads.Reverse());
        Assert.NotEmpty(forward);
        Assert.Equal(forward, backward);
        Assert.Equal(forward.OrderBy(p => p.x).ThenBy(p => p.y).ToList(), forward);
    }

    /// <summary>Whether a network has anything to join is known at the first point that will do, not once every point was asked.</summary>
    [Fact]
    public void WhetherThereIsANetworkToJoinIsKnownAtItsFirstPoint()
    {
        RoadSpatialGrid.Commit(Laid(new Vector2(-150f, 0f), new Vector2(150f, 0f), 40f));
        RoadSpatialGrid.FinalizeRoadNetwork();
        int asked = 0;
        Assert.NotEmpty(RoadNetworkGenerator.JoinTargets(_ => { asked++; return true; }));
        Assert.True(asked > 300);
        asked = 0;
        Assert.True(RoadNetworkGenerator.AnyJoinTarget(_ => { asked++; return true; }));
        Assert.Equal(1, asked);
        Assert.False(RoadNetworkGenerator.AnyJoinTarget(_ => false));
    }

    private static RoadSpatialGrid.PlannedPath Laid(Vector2 a, Vector2 b, float h)
    {
        var points = new List<Vector2>();
        int n = Mathf.CeilToInt(Vector2.Distance(a, b));
        for (int i = 0; i <= n; i++) points.Add(Vector2.Lerp(a, b, i / (float)n));
        return new RoadSpatialGrid.PlannedPath(points, points.Select(_ => h).ToList(), 4f, n, false);
    }

    /// <summary>A trunk along z = 0 at the ground's height, and straight south of the point to connect, a short road on a
    /// fill a junction step and more over the ground (not a junction: off grade). The road to the trunk's nearest junction
    /// crosses it and is refused for it.</summary>
    private void TrunkWithAFillInTheWay()
    {
        float ground = WorldGenerator.instance!.GetHeight(0f, 0f);
        RoadSpatialGrid.Commit(Laid(new Vector2(-100f, 0f), new Vector2(100f, 0f), ground));
        RoadSpatialGrid.Commit(Laid(new Vector2(-6f, -20f), new Vector2(6f, -20f), ground + RoadPathfinder.DefaultJunctionStep * 5f));
        RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    private static bool HasStack(string line) => line.Contains("   at ") || line.Contains("Exception");

    private const string AlreadyConnected = "Already connected to a road on this island. Nothing added.";

    private enum Connection { AlreadyConnected, Built, Refused }

    private static Connection Said(string line) =>
        line == AlreadyConnected ? Connection.AlreadyConnected
        : line.StartsWith("Road added: ") ? Connection.Built
        : line.StartsWith("Road not added: ") ? Connection.Refused
        : throw new InvalidOperationException($"not a road_connect result: {line}");

    /// <summary>The shared join (RoadNetworkGenerator.JoinTo) from a plain point, planned and not stored, as road_connect
    /// plans it: already served, a road to the network, or refused.</summary>
    private static Connection ThroughTheSharedJoin(Vector2 mark)
    {
        var world = WorldGenerator.instance!;
        var finder = RoadNetworkGenerator.NewFinder(world, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), Rules);
        var hints = RoadNetworkGenerator.JoinTargets(_ => true);
        var capture = new RoadNetworkGenerator.RoadCapture();
        bool joined;
        using (RoadNetworkGenerator.PlanningWith(finder, capture))
            joined = RoadNetworkGenerator.JoinTo(finder, mark, hints, "road_connect", new Vector3(mark.x, 0f, mark.y), 0f, null, null, null, TestRecord.Current);
        return !joined ? Connection.Refused : capture.Road == null ? Connection.AlreadyConnected : Connection.Built;
    }

    /// <summary>
    /// A mound under a pier (StructureGround.Mound) is ground, not network: a mark on one, a step from its top, is not
    /// served by it (RoadNetworkGenerator.Reached, road_connect's test), nor is a location or a junction point there reached by
    /// it (the automatic reachability), nor is it a junction a road's search may join (RoadSpatialGrid.TryGetRoadWithin,
    /// TryGetRoadAtGradeWithin) or a join target (RoadNetworkGenerator.JoinTargets); road_connect does not say already
    /// connected.
    /// </summary>
    [Fact]
    public void AMoundIsNoNetworkToConnectTo()
    {
        float ground = WorldGenerator.instance!.GetHeight(0f, 60f);
        var mark = new Vector2(0f, 60f);
        var crossing = new RoadNetworkGenerator.CrossingGround();
        crossing.Mounds.Add(new StructureGround.Mound(new List<Vector2> { mark + new Vector2(-1f, 0f), mark, mark + new Vector2(1f, 0f) }, ground + 0.1f));
        crossing.CommitGround();
        RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.NotEmpty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(mark.x, 0f, mark.y), 0.01f));

        Assert.False(RoadNetworkGenerator.Reached(mark, null, TestRecord.Current), "the mark is served by the mound");
        Assert.False(RoadNetworkGenerator.Reached(new Vector3(mark.x, 0f, mark.y), 0f, TestRecord.Current), "a point on the mound is reached by it");
        Assert.False(RoadNetworkGenerator.Reached(new Vector3(mark.x, 0f, mark.y + 6f), 4f, TestRecord.Current), "a location by the mound is reached by it");
        Assert.False(RoadSpatialGrid.TryGetRoadWithin(mark, 4f, out _), "the mound is a junction");
        Assert.False(RoadSpatialGrid.TryGetRoadAtGradeWithin(mark, 4f, ground, Rules.JunctionStep, out _), "the mound is a junction at grade");
        Assert.Empty(RoadNetworkGenerator.JoinTargets(_ => true));
        Assert.NotEqual(Connection.AlreadyConnected, ThroughTheSharedJoin(mark));
    }

    /// <summary>
    /// road_connect says already connected only where the mark walks onto the road: a road on it or within one path cell
    /// past its edge (no shorter road can be built), whose surface is a step from the marked ground; beside an at-grade road
    /// just off its edge too. Beside a road raised or cut two junction steps off that ground, or one junction step off (a
    /// junction the search may plan at grade, not a step a player walks), it builds a road or refuses with its reason, and
    /// never says already connected. The marked ground is held by a saved structure (StructureGround.Hold): otherwise the
    /// road's levelling could grade it to the road. The terminal command and the shared join give the same verdict.
    /// </summary>
    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(2f, 1f)]
    [InlineData(-2f, 1f)]
    [InlineData(1f, 1f)]
    [InlineData(0f, 3f)]
    public void RoadConnectIsAlreadyConnectedOnlyWhereTheMarkWalksOntoTheRoad(float junctionSteps, float markZ)
    {
        var world = WorldGenerator.instance!;
        float natural = world.GetHeight(0f, 0f);
        float surface = natural + junctionSteps * Rules.JunctionStep;
        var mark = new Vector2(0f, markZ);
        RoadSpatialGrid.Commit(Laid(new Vector2(-12f, 0f), new Vector2(12f, 0f), surface));
        RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        StructureGround.Hold(new[] { new GroundPin(0, Mathf.RoundToInt(markZ), natural) });

        float ground = StructureGround.At(world, TestRecord.Current)(mark);
        Assert.Equal(natural, ground);
        float reach = RoadConstants.RoadWidth / 2f + RoadNetworkGenerator.ReachPastEdge;
        bool near = RoadSpatialGrid.TryGetRoadHeightWithin(mark, reach, out float nearest);
        Assert.Equal(markZ <= reach, near);
        bool walks = near && StairLayout.Walkable(ground, nearest);
        Assert.Equal(junctionSteps == 0f && near, walks);
        // The search's own candidate test, at the mark and at the first cell: a junction it may plan, not proof of a walk.
        Assert.Equal(Mathf.Abs(junctionSteps) <= 1f, RoadSpatialGrid.TryGetRoadAtGradeWithin(mark, RoadPathfinder.CellSize,
            RoadSpatialGrid.JunctionGround(mark, world), Rules.JunctionStep, out _));

        Connection shared = ThroughTheSharedJoin(mark);
        int appends = RoadSpatialGrid.AppendCount;
        string[] output = Run(FormattableString.Invariant($"road_connect {mark.x} {mark.y}"));
        Connection said = Said(output.Last());
        _output.WriteLine($"shared join: {shared}; road_connect: {string.Join(" | ", output)}");
        if (walks)
        {
            Assert.Equal(Connection.AlreadyConnected, said);
            Assert.Equal(appends, RoadSpatialGrid.AppendCount);
        }
        else
        {
            Assert.NotEqual(Connection.AlreadyConnected, said);
            if (said == Connection.Refused)
            {
                Assert.EndsWith("Nothing added.", output.Last());
                Assert.Equal(appends, RoadSpatialGrid.AppendCount);
            }
            else
            {
                // Built: one road, and from the mark it now walks onto the network.
                Assert.Equal(appends + 1, RoadSpatialGrid.AppendCount);
                Assert.Equal(AlreadyConnected, Run(FormattableString.Invariant($"road_connect {mark.x} {mark.y}")).Last());
                Assert.Equal(appends + 1, RoadSpatialGrid.AppendCount);
            }
        }
        Assert.Equal(shared, said);
    }

    [Fact]
    public void ARoadToTheFirstJunctionThatIsRefusedIsTriedAgainToTheNext()
    {
        TrunkWithAFillInTheWay();
        int appends = RoadSpatialGrid.AppendCount;
        var from = new Vector2(0f, -40f);

        // Without the join's tries again, the one road it plans is refused, and the refusal is said once, in one line.
        RoadRules.AmbientForTests = RoadRules.Ambient with { JoinRetries = 0 };
        var refused = Run($"road_connect {from.x} {from.y}");
        Assert.Equal(ManualRoads.SearchStarting(new[] { from }, true), refused[0]);
        string said = Assert.Single(refused.Skip(1));
        Assert.StartsWith("Road not added: no road could be planned from 0, -40 to the network: ", said);
        Assert.EndsWith("Nothing added.", said);
        Assert.False(HasStack(said), said);
        Assert.Equal(appends, RoadSpatialGrid.AppendCount);

        // With the generator's own tries again, the next junction is reached clear of the fill.
        RoadRules.AmbientForTests = RoadRules.Ambient with { JoinRetries = _joinRetries };
        Assert.True(RoadNetworkGenerator.JoinRetries > 0);
        var plan = ManualRoads.Prepare(Rules, new[] { from }, true);
        Assert.False(plan.AlreadyConnected);
        Assert.NotEmpty(plan.Refused);
        Assert.True(plan.Refused.Count <= RoadNetworkGenerator.JoinRetries, $"{plan.Refused.Count} refused");
        Assert.True(Mathf.Abs(plan.End.x) > RoadNetworkGenerator.JoinRetryApart * 0.5f, $"ends at {plan.End}, the refused junction");
        ManualRoads.Commit(plan, TestRecord.Current);
        Assert.Equal(appends + 1, RoadSpatialGrid.AppendCount);
    }

    [Fact]
    public void AnAddedRoadSaysItsLengthAndWhereItMeetsTheNetwork()
    {
        TrunkWithAFillInTheWay();
        var output = Run("road_connect 0 -40");
        Assert.Equal(ManualRoads.SearchStarting(new[] { new Vector2(0f, -40f) }, true), output[0]);
        Assert.Matches(@"^Road added: \d+ m from 0, -40 to the network at \(-?\d+, -?\d+\), after \d+ road\(s\) refused\.$", output.Last());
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

    /// <summary>road_connect sets off from the end of a road close by, not from its middle with a stub left past it.</summary>
    [Fact]
    public void AnEndCloseByIsGoneOnFrom()
    {
        RoadSpatialGrid.Commit(Laid(new Vector2(-100f, 0f), new Vector2(20f, 0f), WorldGenerator.instance!.GetHeight(0f, 0f)));
        RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.Equal(Connection.Built, Said(Run("road_connect 8 40").Last()));
        List<Vector2> added = RoadNetworkCommitLog.GetCommits().Last().AddedCellPoints.ConvertAll(p => p.Point.p);
        Assert.Contains(added, p => Vector2.Distance(p, new Vector2(20f, 0f)) < 3f);
        Assert.DoesNotContain(added, p => p.x < 10f && p.y < 10f);
    }

    [Fact]
    public void ACancelledSearchBuildsNothingSaysSoInOneLineAndLetsTheWorldGo()
    {
        TrunkWithAFillInTheWay();
        var queued = QueuedSearches();
        int appends = RoadSpatialGrid.AppendCount;
        Run("road_connect 0 -40");
        Assert.Equal(new[] { ManualRoads.CancelAsked }, Run("road_mark cancel"));
        int before = _console.Output.Count;
        queued[0]();
        Assert.Equal(ManualRoads.CancelledSaid, Assert.Single(_console.Output.Skip(before)));
        Assert.Equal(appends, RoadSpatialGrid.AppendCount);
        Assert.False(ManualRoads.Busy);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.Equal(new[] { "No manual road search is running." }, Run("road_mark cancel"));
    }

    /// <summary>The world going while a search is out on the game's worker (ManualRoads.RunOffMainThread): the search is stopped
    /// and waited for, as a generation's workers are (CancelAndDrain), so what it read is cleared only after it ended: preparation
    /// opened again, the guard and the world's hold let go, and no result handed back later.</summary>
    [Fact]
    public void AWorldGoingStopsAndWaitsForASearchOnItsWorkerAndOpensItsPreparation()
    {
        TrunkWithAFillInTheWay();
        ManualRoadCommands.OffMainThread = ManualRoads.RunOffMainThread;
        int appends = RoadSpatialGrid.AppendCount;
        Run("road_connect 0 -40");
        Assert.True(ManualRoads.Busy);
        ManualRoads.Reset();
        Assert.False(LocationLevelling.Sealed);
        Assert.False(ManualRoads.Busy);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        int before = _console.Output.Count;
        ManualRoads.Tick();
        Assert.Equal(before, _console.Output.Count);
        Assert.Equal(appends, RoadSpatialGrid.AppendCount);
    }

    [Fact]
    public void ARoadSearchedWhileTheNetworkChangedIsNotBuiltAndSaysWhy()
    {
        TrunkWithAFillInTheWay();
        Action? handBack = null;
        ManualRoadCommands.OffMainThread = (search, done) => { var plan = search(); handBack = () => done(plan, null); };
        int appends = RoadSpatialGrid.AppendCount;
        Run("road_connect 0 -40");
        // Another road joins the network after the search planned on it, before its result is handed back.
        float ground = WorldGenerator.instance!.GetHeight(0f, 60f);
        RoadSpatialGrid.Commit(Laid(new Vector2(-60f, 60f), new Vector2(60f, 60f), ground)); RoadSpatialGrid.FinalizeRoadNetwork();
        int appended = RoadSpatialGrid.AppendCount;
        int before = _console.Output.Count;
        handBack!();
        Assert.Equal("Road not added: " + ManualRoads.NetworkMovedSaid, Assert.Single(_console.Output.Skip(before)));
        Assert.Equal(appended, RoadSpatialGrid.AppendCount);
        Assert.False(ManualRoads.Busy);
    }

    [Fact]
    public void TheStartLineIsPrintedBeforeTheSearchAndTheResultAfterItAsTheLastLine()
    {
        TrunkWithAFillInTheWay();
        // The search handed off the main thread (as the game's runner does), its result handed back when the test says.
        var queued = new List<Action>();
        ManualRoadCommands.OffMainThread = (search, done) => queued.Add(() => { ManualRoads.Plan? p = null; Exception? e = null; try { p = search(); } catch (Exception x) { e = x; } done(p, e); });
        int appends = RoadSpatialGrid.AppendCount;
        var from = new Vector2(0f, -40f);

        var first = Run($"road_connect {from.x} {from.y}");
        Assert.Equal(new[] { ManualRoads.SearchStarting(new[] { from }, true) }, first);
        Assert.Single(queued);
        Assert.True(ManualRoads.Busy);
        // The world holds still while the search runs (as for a generation), and lets go when its result is said.
        Assert.True(RoadLifecycleManager.HoldsTheWorld);
        Assert.Equal(JoinHold.Hold.ManualRoad, JoinHold.Now);
        // What the search reads was prepared and sealed on this thread before it was handed off, as for a generation's workers.
        Assert.True(LocationLevelling.Sealed);
        Assert.Equal(appends, RoadSpatialGrid.AppendCount);

        // A second manual road command while one is searching is refused in one line and queues nothing.
        Assert.Equal(new[] { ManualRoads.SearchBusy }, Run("road_connect 10 -40"));
        Assert.Single(queued);

        int before = _console.Output.Count;
        queued[0]();
        var after = _console.Output.Skip(before).ToArray();
        Assert.False(ManualRoads.Busy);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.False(LocationLevelling.Sealed);
        Assert.Equal(appends + 1, RoadSpatialGrid.AppendCount);
        Assert.StartsWith("Road added: ", after.Last());
        Assert.All(after, l => Assert.False(HasStack(l) || l.Contains("[Debug"), l));
    }

    [Fact]
    public void ConnectWithNoNetworkIsOneRoadNotAddedLineAndQueuesNoSearch()
    {
        // No road network on the island: refused up front (ManualRoads.NoNetworkOn), no search queued, the guard free.
        var queued = new List<Action>();
        ManualRoadCommands.OffMainThread = (search, done) => queued.Add(() => done(search(), null));
        Assert.Equal("Road not added: " + ManualRoads.NoNetworkSaid(connect: true), Assert.Single(Run("road_connect 80 80")));
        Assert.Empty(queued);
        Assert.False(ManualRoads.Busy);
        Assert.Single(Run("road_connect 80 80"));
        Assert.Empty(queued);
    }

    private const string Ruin = "TestRuin";
    private static readonly Vector2 RuinAt = new(80f, 80f);
    private const float RuinRadius = 10f;

    private void ARuin()
    {
        TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
        {
            m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(Ruin), m_exteriorRadius = RuinRadius },
            m_position = new Vector3(RuinAt.x, WorldGenerator.instance!.GetHeight(RuinAt.x, RuinAt.y), RuinAt.y),
        });
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(RuinAt, RuinRadius) });
    }

    [Fact]
    public void ACustomLocationsCentreOnlyArrivalKeepsItsStandOffAfterLoading()
    {
        using var height = StaticOverride.Keep(() => LocationLevelling.PlacementHeightSource);
        LocationLevelling.PlacementHeightSource = c => c == RuinAt ? 48f : null;
        RoadNetworkGenerator.RegisterLocation(Ruin);
        try
        {
            ARuin();
            RoadNetworkGenerator.NoteCustomLocation(Ruin, new Vector3(RuinAt.x, 0f, RuinAt.y), TestRecord.Current);
            Vector2 toward = RuinAt + new Vector2(40f, 0f);
            float expected = RoadNetworkGenerator.OffLevelStandOff(RuinAt, RuinRadius, toward, TestRecord.Current);
            Assert.True(expected > 0f);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();
            RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());
            RoadNetworkGenerator.Reset();
            Assert.Equal(0f, RoadNetworkGenerator.OffLevelStandOff(RuinAt, RuinRadius, toward, TestRecord.Current));
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
            Assert.Equal(expected, RoadNetworkGenerator.OffLevelStandOff(RuinAt, RuinRadius, toward, TestRecord.Current));
        }
        finally { RoadNetworkGenerator.UnregisterLocation(Ruin); }
    }

    [Fact]
    public void ALocationReachedOffLevelStaysConnectedAfterSavingAndLoading()
    {
        ARuin();
        float ring = RoadNetworkGenerator.KeepOutEdge(RuinAt, RuinRadius, RoadConstants.RoadWidth);
        Vector2 end = RuinAt + new Vector2(ring, 0f);
        float under = WorldGenerator.instance!.GetHeight(end.x, end.y) - 2f;
        RoadSpatialGrid.Commit(Laid(end, end + new Vector2(40f, 0f), under));
        RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.False(RoadNetworkGenerator.Reached(RuinAt, RuinRadius, TestRecord.Current, Ruin));
        Assert.True(RoadNetworkGenerator.ReachOffLevel(Ruin, new Vector3(RuinAt.x, 0f, RuinAt.y), RuinRadius, () => false, TestRecord.Current));
        string line = FormattableString.Invariant($"road_connect {RuinAt.x} {RuinAt.y}");
        string connected = $"{Ruin} at (80, 80) is already served by a road. Nothing added.";
        Assert.StartsWith("Not built yet: ", Assert.Single(Run(line)));
        Assert.Equal(connected, Run(line).Last());

        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2, string)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());
        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.HeightNeeded(RuinAt));
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO(); RoadNetworkGenerator.MarkLocationsReady();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(RuinAt, RuinRadius) });

        Assert.True(RoadNetworkGenerator.Reached(RuinAt, RuinRadius, TestRecord.Current, Ruin));
        Assert.StartsWith("Not built yet: ", Assert.Single(Run(line)));
        Assert.Equal(connected, Run(line).Last());
        Assert.Equal(0, RoadSpatialGrid.AppendCount);
    }

    [Fact]
    public void InsideALocationTheFirstRunWarnsAndTheSecondJoinsTheLocation()
    {
        float ground = WorldGenerator.instance!.GetHeight(0f, 0f);
        RoadSpatialGrid.Commit(Laid(new Vector2(-40f, -16f), new Vector2(40f, -16f), ground));
        RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        ARuin();
        int appends = RoadSpatialGrid.AppendCount;
        // Inside the ruin's clearance, outside its footprint.
        var at = RuinAt + new Vector2(RuinRadius + RoadLocationProtection.Clearance(RoadConstants.RoadWidth) * 0.5f, 0f);
        string line = FormattableString.Invariant($"road_connect {at.x} {at.y}");

        string warning = Assert.Single(Run(line));
        Assert.StartsWith("Not built yet: ", warning);
        Assert.Contains($"{Ruin} at (80, 80)", warning);
        Assert.Contains("Run the same command again", warning);
        Assert.Equal(appends, RoadSpatialGrid.AppendCount);

        var output = Run(line);
        Assert.Equal(ManualRoads.SearchStarting(new[] { at }, true), output[0]);
        Assert.StartsWith($"Road added: ", output[1]);
        Assert.Contains($"from {Ruin} at (80, 80) to the network", output[1]);
        Assert.Equal(appends + 1, RoadSpatialGrid.AppendCount);
        Assert.True(RoadNetworkGenerator.Reached(new Vector3(RuinAt.x, 0f, RuinAt.y), RuinRadius, TestRecord.Current, Ruin), "the ruin is not served");

        // Built: a third run is the first again.
        Assert.StartsWith("Not built yet: ", Assert.Single(Run(line)));
    }

    /// <summary>A location joined by road_connect is arrived at as road: once the road is committed (not when it is only planned)
    /// that arrival is a way into the location (LocationWaysIn.Record), as a generated road's is once stored, so a second way in
    /// up the same face is refused or joins it (read with the mod's corridor; the suite runs plain roads).</summary>
    [Fact]
    public void AJoinedLocationsRoadIsAWayIntoItOnceCommitted()
    {
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        LocationWaysIn.Reset();
        try
        {
            float ground = WorldGenerator.instance!.GetHeight(0f, 0f);
            RoadSpatialGrid.Commit(Laid(new Vector2(-40f, -16f), new Vector2(40f, -16f), ground));
            RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            ARuin();
            var at = RuinAt + new Vector2(RuinRadius + RoadLocationProtection.Clearance(RoadConstants.RoadWidth) * 0.5f, 0f);
            string line = FormattableString.Invariant($"road_connect {at.x} {at.y}");
            Assert.StartsWith("Not built yet: ", Assert.Single(Run(line)));
            Assert.Empty(LocationWaysIn.There(RuinAt));
            Assert.StartsWith("Road added: ", Run(line)[1]);
            LocationWaysIn.Way way = Assert.Single(LocationWaysIn.There(RuinAt));
            Assert.Null(way.Approach);
            Assert.Same(way, LocationWaysIn.Joining(RuinAt, way, out _, TestRecord.Current));
        }
        finally { LocationWaysIn.Reset(); }
    }

    /// <summary>A road refused as it is built, and one torn up, leave no way into the location they joined: the next road there is
    /// planned as if none had been, and is a way in itself.</summary>
    [Fact]
    public void ARoadRefusedOrTornUpLeavesNoWayIntoTheLocationItJoined()
    {
        var rules = RoadRules.Plain with { RoadSnap = 6f, CorridorSnap = 14f };
        using var config = StaticOverride.Set(() => RoadRules.AmbientForTests, rules);
        LocationWaysIn.Reset();
        try
        {
            float ground = WorldGenerator.instance!.GetHeight(0f, 0f);
            RoadSpatialGrid.Commit(Laid(new Vector2(-40f, -16f), new Vector2(40f, -16f), ground));
            RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            ARuin();
            var at = RuinAt + new Vector2(RuinRadius + RoadLocationProtection.Clearance(RoadConstants.RoadWidth) * 0.5f, 0f);
            string line = FormattableString.Invariant($"road_connect {at.x} {at.y}");
            Assert.StartsWith("Not built yet: ", Assert.Single(Run(line)));
            int recorded = 0;
            RoadNetworkGenerator.ManualRoadRecordedForTests = () =>
            {
                recorded = LocationWaysIn.There(RuinAt).Count;
                throw new InvalidOperationException("the build faulted");
            };
            try { Run(line); }
            finally { RoadNetworkGenerator.ManualRoadRecordedForTests = null; }
            Assert.Equal(1, recorded);
            Assert.Empty(LocationWaysIn.There(RuinAt));

            for (int i = 0; i < 2; i++)
            {
                if (LocationWaysIn.There(RuinAt).Count == 0 && !Run(line).Any(s => s.StartsWith("Road added: ")))
                    Assert.Contains(Run(line), s => s.StartsWith("Road added: "));
                Assert.Single(LocationWaysIn.There(RuinAt));
                NetworkDeltaCommit commit = RoadNetworkCommitLog.LatestRevertibleManualCommit()!;
                Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, TestRecord.Current, out _, out string error), error);
                Assert.Empty(LocationWaysIn.There(RuinAt));
            }
        }
        finally { LocationWaysIn.Reset(); }
    }

    [Fact]
    public void AnotherLocationOrALapsedWindowAsksAgain()
    {
        ARuin();
        var location = new ManualRoads.Location(Ruin, RuinAt, RuinRadius);
        var other = new ManualRoads.Location("OtherRuin", -RuinAt, RuinRadius);
        var now = new DateTime(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(ManualRoads.ConfirmLocation("host", location, now));
        Assert.False(ManualRoads.ConfirmLocation("host", other, now));
        Assert.False(ManualRoads.ConfirmLocation("host", location, now));
        Assert.False(ManualRoads.ConfirmLocation("console", location, now));
        Assert.False(ManualRoads.ConfirmLocation("host", location, now + ManualRoads.ConfirmWindow + TimeSpan.FromSeconds(1)));
        var asked = now + ManualRoads.ConfirmWindow + TimeSpan.FromSeconds(1);
        Assert.True(ManualRoads.ConfirmLocation("host", location, asked + ManualRoads.ConfirmWindow));
        // Kept while the window lasts: a run held back for the zones players changed is still from the location.
        Assert.True(ManualRoads.ConfirmLocation("host", location, asked + ManualRoads.ConfirmWindow));
        ManualRoads.ForgetLocation();
        Assert.False(ManualRoads.ConfirmLocation("host", location, asked));
    }

    [Fact]
    public void ARefusalIsOneLineAndADefectKeepsItsStack()
    {
        Exception Caught(Action a) { try { a(); } catch (Exception e) { return e; } throw new InvalidOperationException("nothing thrown"); }
        Assert.True(ManualRoads.IsRefusal(Caught(() => ManualRoads.Prepare(Rules, new[] { new Vector2(80f, 80f) }, true))));
        Assert.True(ManualRoads.IsRefusal(Caught(() => ManualRoadDraft.ParsePoint("x", "1"))));
        var list = new List<int> { 1, 2 };
        Assert.False(ManualRoads.IsRefusal(Caught(() => { foreach (int i in list) list.Add(i); })));
        Assert.False(ManualRoads.IsRefusal(Caught(() => _ = ((string?)null)!.Length)));

        Assert.Equal("Road not added: " + ManualRoads.NoNetworkSaid(connect: true), Run("road_connect 80 80").Last());
    }

    [Fact]
    public void ARefusalSaysTheMainReasonAndWhereWithTheTriesAndTheirReasons()
    {
        var from = new Vector2(10f, -20f);
        var refused = new List<(string why, Vector2? at)>
        {
            ("refused: " + RoadNetworkGenerator.EarthworkRefusal(TestRecord.Current), new Vector2(51f, 7f)),
            ("refused: " + RoadNetworkGenerator.EarthworkRefusal(TestRecord.Current), new Vector2(60f, 9f)),
            ("no route to the network", from),
        };
        Assert.Equal(FormattableString.Invariant(
            $"no road could be planned from 10, -20 to the network: {RoadNetworkGenerator.EarthworkRefusal(TestRecord.Current)} at (51, 7). Tried 3 roads: {RoadNetworkGenerator.EarthworkRefusal(TestRecord.Current)} (2), no route to the network. Nothing added."),
            ManualRoads.ConnectRefusal(from, refused));
        Assert.Equal("no road could be planned from 10, -20 to the network within the routing limits. Nothing added.",
            ManualRoads.ConnectRefusal(from, Array.Empty<(string, Vector2?)>()));
    }
}
