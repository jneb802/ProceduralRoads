using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A set of islands built again with the rest of the network kept (RoadNetworkGenerator.IslandSet, KeepNetworkOff): two
/// islands apart in the ocean, the east one built again.
/// </summary>
public sealed class IslandSetRegenerationTests : IDisposable
{
    private sealed class TwoIslands : WorldGenerator
    {
        /// <summary>Two more islands further out (x = -4200 and 4200), for a test that needs several waiting at once.</summary>
        internal static bool Four;
        private static bool Land(float x, float z) => Math.Abs(z) < 400 && (Math.Abs(x + 1800) < 400 || Math.Abs(x - 1800) < 400
            || Four && (Math.Abs(x + 4200) < 400 || Math.Abs(x - 4200) < 400));
        public override float GetHeight(float x, float z) => Land(x, z) ? 45f : -50f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            Land(x, z) ? Heightmap.Biome.Meadows : Heightmap.Biome.Ocean;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = width = 0; }
    }

    private readonly ValheimWorldScope scope = new();
    private readonly TestConfig config = new();
    private readonly int oldWorkers = DevBuild.IslandWorkers;

    public IslandSetRegenerationTests()
    {
        scope.WithWorld(new TwoIslands()).WithZdos().WithZoneSystem().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        DevBuild.GenerateOnLoad = true;
        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 100;
        DevBuild.IslandWorkers = 2;
        foreach (var (name, x, z) in new[] { ("StartTemple", -1800f, 0f), ("WoodVillage1", -1600f, 150f), ("Eikthyrnir", 1750f, 0f), ("WoodVillage1", 1950f, 150f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_position = new Vector3(x, 45f, z),
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 12 },
            });
        RoadLifecycleManager.OnZoneSystemStart(ZoneSystem.instance!);
    }

    public void Dispose()
    {
        TwoIslands.Four = false;
        if (ZoneSystem.instance != null) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
        RoadNetworkGenerator.Reset();
        DevBuild.IslandWorkers = oldWorkers;
        config.Dispose();
        scope.Dispose();
    }

    private static readonly System.Reflection.FieldInfo[] PointFields =
        typeof(RoadSpatialGrid.RoadPoint).GetFields().Where(f => f.Name != "island").OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();

    /// <summary>The stored points on one side (west: x below 0), as records: every saved field, not the worker's tag; without
    /// <paramref name="addition"/>, not which append brought them either.</summary>
    private static string[] Points(bool east, bool addition = true) => RoadSpatialGrid.SnapshotAllRoadPoints()
        .Where(p => p.p.x > 0 == east)
        .Select(p => string.Join("|", PointFields.Where(f => addition || f.Name != "addition").Select(f => FormattableString.Invariant($"{f.GetValue(p)}"))))
        .OrderBy(s => s, StringComparer.Ordinal).ToArray();

    private static string[] Starts(bool east) => RoadNetworkGenerator.GetRoadStartPoints()
        .Where(s => s.position.x > 0 == east).Select(s => s.ToString()).OrderBy(s => s, StringComparer.Ordinal).ToArray();

    private static int Laid(bool east) => RoadSpatialGrid.ReadLaidRoads().Count(r => r.Pieces.Any(p => p.Length > 0 && p[0].x > 0 == east));

    private static RoadNetworkGenerator.IslandSet East => RoadNetworkGenerator.IslandSet.Picked(found => found.Where(i => i.ContainsPoint(1800f, 0f)).ToList());

    /// <summary>The east island built again in a two-island network: the west island's roads stay exactly as they were, and the
    /// east island's are those a generation of the east island alone builds (no share of the kept roads, no read of them).</summary>
    [Fact]
    public void AnIslandSetBuiltAgainKeepsTheRestAndIsBuiltAsAGenerationOfItAlone()
    {
        // The east island alone, on a world with no network.
        Assert.True(RoadNetworkGenerator.RegenerateIslandAt(RoadRules.FromConfig(), new Vector3(1800f, 0f, 0f), out string alone), alone);
        string[] eastAlone = Points(east: true), eastAloneStarts = Starts(east: true);
        Assert.NotEmpty(eastAlone);
        Assert.Empty(Points(east: false));

        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), westStarts = Starts(east: false);
        int westLaid = Laid(east: false);
        Assert.NotEmpty(west);

        var told = new List<string>();
        var log = scope.CaptureLog();
        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, told.Add, islands: East));
        RoadLifecycleManager.RunToEndForTests();

        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westStarts, Starts(east: false));
        Assert.Equal(westLaid, Laid(east: false));
        Assert.Equal(eastAlone, Points(east: true));
        Assert.Equal(eastAloneStarts, Starts(east: true));
        Assert.True(RoadNetworkPersistence.AllowsNetworkChanges);
        string kept = Assert.Single(log, l => l.Contains("Kept the road network off the 1 island(s) built again"));
        Assert.DoesNotContain("dropped 0 stored", kept);
        Assert.Contains($"kept {westStarts.Length} road(s)", kept);
    }

    /// <summary>A staged first load with the east island beyond the radius: the west island is built before play,
    /// operators' runs are refused while the queue builds the east one in the background (manual roads only on the waiting island,
    /// reaching its land, or while it builds), and the finished
    /// network is the one a first load building every island first makes (every point field but which append brought it, the
    /// starts, the laid roads, the version), the east island published once, its staircase ends surveyed once over the whole network;
    /// while it waits, operators' runs are refused with the queue's text and road_staged says what it builds.</summary>
    [Fact]
    public void AStagedFirstLoadFinishesAsTheNetworkBuiltAllFirst()
    {
        // The run's destinations as each build ends with them (its replacements too): what the exporter and the records read.
        RoadNetworkGenerator.GenerationWork? run = null;
        var placing = RoadNetworkGenerator.LocationsFirst;
        RoadNetworkGenerator.LocationsFirst = (work, preparation) => { run = work; return placing?.Invoke(work, preparation) ?? Enumerable.Empty<bool>(); };
        try
        {
            RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            var allFirst = run!.AllSelected.ToList();
            string[] west = Points(east: false), east = Points(east: true, addition: false);
            string[] westStarts = Starts(east: false), eastStarts = Starts(east: true);
            int westLaid = Laid(east: false), eastLaid = Laid(east: true);
            int version = RoadSpatialGrid.RoadNetworkVersion;
            Assert.NotEmpty(east);

            RoadNetworkGenerator.Reset();
            var log = scope.CaptureLog();
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
            RoadLifecycleManager.RunToEndForTests();
            Assert.Equal(west, Points(east: false));
            Assert.Empty(Points(east: true));
            Assert.Equal("Background road generation is running (1 island(s) left)", RoadLifecycleManager.WhyAnOperatorsRunCannotStart());
            // Between its islands a manual road on a finished island may start: not on the waiting island, nor
            // reaching its land; an append with no island to ask (the stair gallery) waits for the queue.
            Assert.True(ManualRoads.Admits);
            Assert.Equal("Background road generation is running (1 island(s) left)",
                Assert.Throws<InvalidOperationException>(() => ManualRoads.AppendHeld(() => new List<Vector2s>())).Message);
            Island eastLand = ManualRoads.Islands(staged).Single(i => i.Center.x > 0f), westLand = ManualRoads.Islands(staged).Single(i => i.Center.x < 0f);
            Vector2 onEast = eastLand.CellToWorld(eastLand.Cells[0]), onWest = westLand.CellToWorld(westLand.Cells[0]);
            Assert.StartsWith("This island is still waiting for background road generation", StagedIslands.ManualRoadRefusalOn(onEast));
            Assert.Null(StagedIslands.ManualRoadRefusalOn(onWest));
            Vector2s ZoneOf(Vector2 p) => ZoneSystem.GetZone(new Vector3(p.x, 0f, p.y));
            Assert.StartsWith("This road would reach the land of island 2", StagedIslands.ManualRoadRefusalReaching(new[] { ZoneOf(onWest), ZoneOf(onEast) }));
            Assert.Null(StagedIslands.ManualRoadRefusalReaching(new[] { ZoneOf(onWest) }));
            Assert.Equal("Staged generation: 1 of the 2 chosen island(s) left, 0 failed; nothing building yet.", StagedIslands.Status);
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Assert.StartsWith("Staged generation: 1 of the 2 chosen island(s) left, 0 failed; building island 2 for ", StagedIslands.Status);
            Assert.False(ManualRoads.Admits);
            Assert.StartsWith("Background road generation is building island 2 now (1 island(s) left)", StagedIslands.ManualRoadRefusal);

            while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
            Assert.Equal(west, Points(east: false));
            Assert.Equal(east, Points(east: true, addition: false));
            Assert.Equal(westStarts, Starts(east: false));
            Assert.Equal(eastStarts, Starts(east: true));
            Assert.Equal(westLaid, Laid(east: false));
            Assert.Equal(eastLaid, Laid(east: true));
            Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
            Assert.Single(log, l => l.Contains(" published: road network "));
            Assert.Single(log, l => l.Contains("Staged generation finished: every island left for later is built"));
            Assert.Single(log, l => l.Contains("Staircase ends (StairEnds, on the finished ground)"));
            Assert.True(ManualRoads.Admits);
            Assert.Equal("No staged generation is running.", StagedIslands.Status);
            Assert.Null(RoadLifecycleManager.WhyAnOperatorsRunCannotStart());
            Assert.Equal(allFirst, run!.AllSelected);
        }
        finally { RoadNetworkGenerator.LocationsFirst = placing; }
    }

    /// <summary>A hosted staged first load builds the islands left for later beside its starting area on the workers it leaves
    /// free: the east island starts once the west (the starting area) is admitted and while it is still being built (held
    /// there until the east starts), on the background's threads below normal while the starting area keeps every worker at
    /// normal priority, its start said; Play now is ready on the starting area alone, the east still building, the panel
    /// showing the starting area's row tagged and then the east's untagged; nothing of the east is published before the
    /// starting area is; and the finished network is the one a first load building every island first makes.</summary>
    [Fact]
    public void AStagedFirstLoadBuildsTheIslandsLeftForLaterBesideItsStartingArea()
    {
        DevBuild.IslandWorkers = 8;
        Func<long?> memory = GenerationMemory.AvailableBytes;
        GenerationMemory.AvailableBytes = () => null;
        using var eastStarted = new System.Threading.ManualResetEventSlim();
        using var eastGoes = new System.Threading.ManualResetEventSlim();
        try
        {
            RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            var allFirst = Network();
            string[] west = Points(east: false);

            RoadNetworkGenerator.Reset();
            System.Threading.ThreadPriority? westPriority = null, eastPriority = null;
            bool? eastStartedWhileTheStartingAreaBuilt = null;
            bool publishedBeforeTheStartingArea = false;
            RoadNetworkGenerator.IslandBuildsForTests = (_, background) =>
            {
                if (!background)
                {
                    westPriority = RoadParallel.WorkerPriority;
                    Hang.For(eastStarted, "the east island did not start beside the starting area");
                    return;
                }
                eastStartedWhileTheStartingAreaBuilt = StagedIslands.StartingAreaPending && RoadLifecycleManager.IsGenerating;
                eastPriority = RoadParallel.WorkerPriority;
                eastStarted.Set();
                eastGoes.Wait();
            };
            var log = scope.CaptureLog();
            RoadNetworkGenerator.StagedPublishStepForTests = step => publishedBeforeTheStartingArea |= step == "hidden" && StagedIslands.StartingAreaPending;
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: true)));
            Hang.Until(() => !RoadLifecycleManager.IsGenerating, "the starting area was not built", Frame);
            Assert.Equal("Waiting", RoadLifecycleManager.Progress.Phase);
            Assert.Equal(RoadPlayNow.Ready, RoadLifecycleManager.Progress.PlayNow);
            Assert.True(eastStartedWhileTheStartingAreaBuilt);
            Assert.Equal(System.Threading.ThreadPriority.Normal, westPriority);
            Assert.Equal(System.Threading.ThreadPriority.BelowNormal, eastPriority);
            Assert.Equal(new[] { 2 }, StagedIslands.Building.Select(a => a.Tag));
            Assert.Equal(west, Points(east: false));
            Assert.Contains(log, l => l.StartsWith("Staged island 2 (id ", StringComparison.Ordinal) && l.Contains(") started in the background beside the starting area (1 being built there now)"));
            // The panel: the starting area's row first, tagged, then the east's, being built in the background, untagged.
            var shown = RoadGenerationPanel.ShownRows(RoadLifecycleManager.Progress);
            Assert.Equal(new[] { false, true }, shown.Select(r => r.Background));
            Assert.Equal(2, shown[1].Island);
            Assert.True(shown[1].Active);
            Assert.Contains("Starting area", RoadGenerationPanel.RowText(shown[0], RoadGenerationPanel.StartingRows(RoadLifecycleManager.Progress)));
            Assert.DoesNotContain("Starting area", RoadGenerationPanel.RowText(shown[1], RoadGenerationPanel.StartingRows(RoadLifecycleManager.Progress)));
            Assert.Empty(Points(east: true));

            eastGoes.Set();
            while (StagedIslands.Holds) { RoadLifecycleManager.Tick(); StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
            Assert.False(publishedBeforeTheStartingArea);
            var built = Network();
            Assert.Equal(allFirst.points, built.points);
            Assert.Equal(allFirst.starts, built.starts);
            Assert.Equal(allFirst.laid, built.laid);
            Assert.Equal(allFirst.version, built.version);
        }
        finally
        {
            eastStarted.Set();
            eastGoes.Set();
            RoadNetworkGenerator.IslandBuildsForTests = null;
            RoadNetworkGenerator.StagedPublishStepForTests = null;
            GenerationMemory.AvailableBytes = memory;
        }

        static (string[] points, string[] starts, int laid, int version) Network() =>
            (Points(east: false, addition: false).Concat(Points(east: true, addition: false)).ToArray(),
             Starts(east: false).Concat(Starts(east: true)).ToArray(), Laid(east: false) + Laid(east: true), RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>An island left for later that is done before the starting area is published holds neither a worker nor a share of
    /// memory while it waits: on a budget of one island at a time, and memory for one beside the starting area, all three are
    /// built, one after another, while the starting area is still being built.</summary>
    [Fact]
    public void ADoneIslandWaitingForTheStartingAreaHoldsNoSlot()
    {
        FourIslands();
        Func<long?> memory = GenerationMemory.AvailableBytes;
        GenerationMemory.AvailableBytes = () => GenerationMemory.ReserveBytes + 2 * GenerationMemory.IslandShareBytes;
        using var starterGoes = new System.Threading.ManualResetEventSlim();
        RoadNetworkGenerator.IslandBuildsForTests = (_, background) => { if (!background) starterGoes.Wait(); };
        try
        {
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
            int most = 0;
            Hang.Until(() => StagedIslands.Building.Count == 3 && StagedIslands.StillStopping == 0, "the three islands were not built", () =>
            {
                Frame();
                most = Math.Max(most, StagedIslands.StillStopping);
            });
            Assert.Equal(3, StagedIslands.Building.Count);
            Assert.Equal(1, most);
            Assert.True(StagedIslands.StartingAreaPending);
            Assert.Equal(3, StagedIslands.Left);
        }
        finally
        {
            starterGoes.Set();
            RoadNetworkGenerator.IslandBuildsForTests = null;
            RoadLifecycleManager.CancelAndDrain();
            GenerationMemory.AvailableBytes = memory;
        }
    }

    /// <summary>A staged first load whose spawn is on no island with a destination builds none before play, and the queue then
    /// builds every island.</summary>
    [Fact]
    public void AStagedFirstLoadWithNoStarterIslandLeavesEveryIslandForLater()
    {
        var zones = ZoneSystem.instance!;
        Vector2s temple = ZoneSystem.GetZone(new Vector3(-1800f, 0f, 0f));
        var start = zones.m_locationInstances[temple];
        zones.m_locationInstances.Remove(temple);
        start.m_position = new Vector3(0f, 45f, 0f);
        TestLocations.Add(zones, start);
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal(2, StagedIslands.Left);
        Assert.Empty(RoadSpatialGrid.SnapshotAllRoadPoints());
        TickUntil(Array.Empty<(float x, float z)>(), () => !StagedIslands.Holds);
        Assert.NotEmpty(Points(east: true));
    }

    /// <summary>A logout while a hosted staged first load builds its starting area, an island left for later beside it
    /// (StagedLogout, RoadLifecycleManager.StopsForLeaving): the frame is not held; the run and the island are told to stop and
    /// end over frames (TickCancellation waits for both before it cleans up), the run returning to no menu; then the logout goes
    /// on, once.</summary>
    [Fact]
    public void ALogoutWhileTheStartingAreaIsBuiltStopsItOverFrames()
    {
        DevBuild.IslandWorkers = 8;
        Func<long?> memory = GenerationMemory.AvailableBytes;
        GenerationMemory.AvailableBytes = () => null;
        int menus = 0, left = 0;
        RoadLifecycleManager.ReturnToMenuForTests = () => menus++;
        // Both islands hold at their start until their stop: the west (the starting area) and the east beside it.
        using var ends = new System.Threading.ManualResetEventSlim();
        RoadNetworkGenerator.IslandBuildsForTests = (number, background) => HoldUntilStopped(number, ends);
        try
        {
            var log = scope.CaptureLog();
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: true)));
            Hang.Until(() => StagedIslands.Building.Count > 0, "no island was built beside the starting area", Frame);
            Assert.True(RoadLifecycleManager.IsGenerating);
            Assert.Single(StagedIslands.Building);

            Assert.True(StagedLogout.Waits(() => left++));
            // It returned with neither ended (they are held until ends), and so do the frames after it.
            Assert.Equal(1, StagedIslands.StillStopping);
            Assert.True(RoadLifecycleManager.StoppingForLeaving);
            Assert.NotNull(StagedLogout.Message);
            for (int frame = 0; frame < 20; frame++) LeavingFrame();
            Assert.Equal(0, left);
            ends.Set();
            Hang.Until(() => !StagedLogout.Waiting, "the logout did not go on once the work had stopped", LeavingFrame);
            Assert.Equal(1, left);
            Assert.Equal(0, menus);
            Assert.False(RoadLifecycleManager.IsGenerating);
            Assert.Empty(StagedIslands.Building);
            Assert.Contains(log, l => l.Contains("Road generation stopped for the game leaving"));
        }
        finally
        {
            ends.Set();
            RoadNetworkGenerator.IslandBuildsForTests = null;
            RoadLifecycleManager.ReturnToMenuForTests = null;
            RoadLifecycleManager.CancelAndDrain();
            GenerationMemory.AvailableBytes = memory;
        }
    }

    /// <summary>A logout started while the host waits on the Play now screen (WaitingToPlay, StagedLogout) refuses Play now
    /// until the background islands stop and the leaving runs: hiding the pause menu does not let Play now enter the world
    /// under a pending logout.</summary>
    [Fact]
    public void PlayNowIsRefusedWhileALogoutWaitsForTheBackgroundIslands()
    {
        DevBuild.IslandWorkers = 8;
        Func<long?> memory = GenerationMemory.AvailableBytes;
        GenerationMemory.AvailableBytes = () => null;
        using var eastHeld = new System.Threading.ManualResetEventSlim();
        using var ends = new System.Threading.ManualResetEventSlim();
        RoadNetworkGenerator.IslandBuildsForTests = (number, background) =>
        {
            if (!background) return;
            eastHeld.Set();
            HoldUntilStopped(number, ends);
        };
        int left = 0;
        try
        {
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: true)));
            Hang.Until(() => RoadLifecycleManager.WaitingToPlay && eastHeld.IsSet, "the host was not left waiting beside a building island", Frame);
            Assert.True(RoadLifecycleManager.WaitingToPlay);
            long runId = RoadLifecycleManager.Progress.RunId;

            Assert.True(StagedLogout.Waits(() => { left++; RoadLifecycleManager.CancelAndDrain(); }));
            Assert.False(RoadLifecycleManager.PlayNow(runId));
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            Assert.True(RoadLifecycleManager.WaitingToPlay);
            ends.Set();
            Hang.Until(() => !StagedLogout.Waiting, "the logout did not go on once the work had stopped", LeavingFrame);
            Assert.Equal(1, left);
            Assert.False(RoadLifecycleManager.WaitingToPlay);
        }
        finally
        {
            ends.Set();
            RoadNetworkGenerator.IslandBuildsForTests = null;
            RoadLifecycleManager.CancelAndDrain();
            GenerationMemory.AvailableBytes = memory;
        }
    }

    /// <summary>A Mac too small for two islands by the admission's rule builds a second one beside the first while its memory
    /// has room (GenerationMemory.PairRoomNow): one low reading leaves it building, three in a row or no room pause it; no
    /// other starts beside the same first island, one does beside the next once that ran twice as long; and the network is the one
    /// a first load building every island first makes. A pause while several workers price its pairs is the same.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ASecondIslandPausedForMemoryRestsUntilTheFirstEndsAndTheNetworkIsTheSame(bool noRoom, bool pricing)
    {
        FourIslands();
        using var pair = new PairReads();
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] allFirst = Points(east: false, addition: false).Concat(Points(east: true, addition: false)).ToArray();
        int version = RoadSpatialGrid.RoadNetworkVersion;

        RoadNetworkGenerator.Reset();
        DevBuild.IslandWorkers = 8;
        BeginStaged();
        var home = new[] { (-1800f, 0f) };
        var go = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        bool all = false;
        void Held(int number)
        {
            while (!System.Threading.Volatile.Read(ref all) && !go.ContainsKey(number))
            {
                CrossIslandReads.On(number, () => { RoadLifecycleManager.ThrowIfCancellationRequested(); return 0; });
                System.Threading.Thread.Sleep(2);
            }
        }
        var pricers = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
        var entered = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        RoadNetworkGenerator.IslandBuildsForTests = (number, _) =>
        {
            entered[number] = true;
            if (!pricing) { Held(number); return; }
            var places = Enumerable.Range(0, 9).Select(i => new RoadConnectionPlanner.Location("p" + i, new Vector3(i * 100f, 0f, 0f), 0f)).ToArray();
            RoadConnectionPlanner.Begin(places, (_, _) => { pricers.AddOrUpdate(number, 1, (_, n) => n + 1); Held(number); return null; },
                _ => 1, (_, _) => { }, null, null, null, null, rooted: true);
        };
        try
        {
            // The first is let start before the second is offered, as after its minute alone.
            StagedIslands.PairAfterSeconds = double.MaxValue;
            pair.Until(home, () => entered.Count == 1);
            StagedIslands.PairAfterSeconds = 0;
            pair.Until(home, () => entered.Count == 2);
            StagedIslands.Attempt first = StagedIslands.Building[0], second = StagedIslands.Building[1];
            // The stop is met by two of its pricing workers at once.
            if (pricing) pair.Until(home, () => pricers.TryGetValue(second.Tag, out int at) && at >= 2);

            pair.Running = 0;
            pair.Room = GenerationMemory.PairRoom.Low;
            pair.Until(home, () => pair.Running == 1);
            Assert.False(second.Stop.IsCancellationRequested);
            pair.Room = GenerationMemory.PairRoom.Fits;
            pair.Until(home, () => pair.Running == 2);
            pair.Room = noRoom ? GenerationMemory.PairRoom.None : GenerationMemory.PairRoom.Low;
            pair.Until(home, () => second.Stop.IsCancellationRequested);
            Assert.Equal(noRoom ? 3 : 2 + StagedIslands.PairLowReads, pair.Running);
            Assert.False(first.Stop.IsCancellationRequested);
            pair.Until(home, () => second.Drained);
            Assert.Equal(3, StagedIslands.Left);

            pair.Room = GenerationMemory.PairRoom.Fits;
            for (int frame = 0; frame < PairReads.TwoSeconds; frame++) { pair.Frame(home); Assert.Same(first, Assert.Single(StagedIslands.Building)); }
            StagedIslands.PairAfterSeconds = 1;
            go[first.Tag] = true;
            pair.Until(home, () => StagedIslands.Building.Count == 2);
            Assert.True(StagedIslands.Since(StagedIslands.Building[0].Started) >= 2, "the next pair did not wait twice as long");
            System.Threading.Volatile.Write(ref all, true);
            pair.Until(home, () => !StagedIslands.Holds);
        }
        finally { System.Threading.Volatile.Write(ref all, true); RoadNetworkGenerator.IslandBuildsForTests = null; StagedIslands.End(); }
        Assert.Equal(allFirst, Points(east: false, addition: false).Concat(Points(east: true, addition: false)).ToArray());
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>The second of a pair paused for memory: no other starts beside the first until that has ended, though the memory would
    /// hold every island left, neither while the paused one is still stopping nor once it has stopped. Then the queue goes on.</summary>
    [Fact]
    public void AfterAPauseForMemoryTheOlderIslandGoesOnAloneHoweverMuchMemoryIsFree()
    {
        FourIslands();
        using var pair = new PairReads();
        DevBuild.IslandWorkers = 16;
        BeginStaged();
        var home = new[] { (-1800f, 0f) };
        using var maySeeItsStop = new System.Threading.ManualResetEventSlim();
        var entered = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        bool all = false;
        RoadNetworkGenerator.IslandBuildsForTests = (number, _) =>
        {
            entered[number] = true;
            while (!System.Threading.Volatile.Read(ref all))
            {
                if (maySeeItsStop.IsSet) CrossIslandReads.On(number, () => { RoadLifecycleManager.ThrowIfCancellationRequested(); return 0; });
                System.Threading.Thread.Sleep(2);
            }
        };
        try
        {
            // The first is let start before the second is offered, as after its minute alone.
            StagedIslands.PairAfterSeconds = double.MaxValue;
            pair.Until(home, () => entered.Count == 1);
            StagedIslands.PairAfterSeconds = 0;
            pair.Until(home, () => entered.Count == 2);
            StagedIslands.Attempt first = StagedIslands.Building[0], second = StagedIslands.Building[1];
            pair.Room = GenerationMemory.PairRoom.None;
            pair.Until(home, () => second.PausedForMemory);

            GenerationMemory.AvailableBytes = () => 64L << 30;
            pair.Room = GenerationMemory.PairRoom.Fits;
            Assert.True(RoadParallel.AnotherIsland(2), "the workers hold no third island");
            // Longer than the memory is read, the paused one still stopping, then gone.
            void NoneStarts(params StagedIslands.Attempt[] building)
            {
                for (int frame = 0; frame < PairReads.TwoSeconds; frame++) { pair.Frame(home); Assert.Equal(building, StagedIslands.Building); }
            }
            NoneStarts(first, second);
            maySeeItsStop.Set();
            pair.Until(home, () => second.Drained);
            NoneStarts(first);
            Assert.Equal(3, StagedIslands.Left);

            System.Threading.Volatile.Write(ref all, true);
            pair.Until(home, () => !StagedIslands.Holds);
        }
        finally
        {
            System.Threading.Volatile.Write(ref all, true);
            RoadNetworkGenerator.IslandBuildsForTests = null;
            StagedIslands.End();
        }
    }

    /// <summary>Land explored where a road of one of two islands built as a pair runs. The second, paused for memory and still stopping
    /// ("paused"): it goes back too, waiting for the player. The second alone ("second"): it goes back, no pause for memory however low the
    /// memory reads, which would make the next pair wait longer. The first ("first"): it goes back and the second, alone
    /// now, builds on whatever the memory reads. Every island is built in the end, and the zone left alone.</summary>
    [Theory]
    [InlineData("paused")]
    [InlineData("second")]
    [InlineData("first")]
    public void AnIslandOfAPairWhoseLandIsExploredGoesBackAndTheOtherBuildsOn(string which)
    {
        FourIslands();
        using var pair = new PairReads();
        DevBuild.IslandWorkers = 8;
        BeginStaged();
        var log = scope.CaptureLog();
        var home = new[] { (-1800f, 0f) };
        // A shore zone of each island, noted as one a road of it runs through.
        Vector2s Shore(int tag) => new[] { -66, -28, 28, 66 }.Select(x => new Vector2s(x, -6))
            .First(z => StagedIslands.Building.First(a => a.Tag == tag).Affects(z));
        var stored = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        using var maySeeItsStop = new System.Threading.ManualResetEventSlim();
        bool all = false;
        RoadNetworkGenerator.IslandBuildsForTests = (number, _) =>
        {
            if (System.Threading.Volatile.Read(ref all)) return;
            CrossIslandReads.On(number, () => { StagedIslands.Stores(() => new[] { Shore(number) }); return 0; });
            stored[number] = true;
            while (!System.Threading.Volatile.Read(ref all))
            {
                if (maySeeItsStop.IsSet) CrossIslandReads.On(number, () => { RoadLifecycleManager.ThrowIfCancellationRequested(); return 0; });
                System.Threading.Thread.Sleep(2);
            }
        };
        float settles = StagedIslands.SettlesAfter;
        StagedIslands.SettlesAfter = float.MaxValue;
        try
        {
            // The first is let start before the second is offered, as after its minute alone.
            StagedIslands.PairAfterSeconds = double.MaxValue;
            pair.Until(home, () => stored.Count == 1);
            StagedIslands.PairAfterSeconds = 0;
            pair.Until(home, () => StagedIslands.Building.Count == 2 && StagedIslands.Building.All(a => stored.ContainsKey(a.Tag)));
            StagedIslands.Attempt first = StagedIslands.Building[0], second = StagedIslands.Building[1];
            StagedIslands.Attempt back = which == "first" ? first : second, other = which == "first" ? second : first;
            Vector2s zone = Shore(back.Tag);
            pair.Room = GenerationMemory.PairRoom.None;
            if (which == "paused") pair.Until(home, () => second.PausedForMemory);
            Explore(zone);
            Assert.True(back.WentBack);
            // Longer than the memory is read, both still there.
            for (int frame = 0; frame < PairReads.TwoSeconds; frame++) pair.Frame(home);
            Assert.Equal(new[] { first, second }, StagedIslands.Building);
            Assert.True(other.Working);
            Assert.Equal(which == "paused", second.PausedForMemory);
            // What road_staged and the F2 panel say of each.
            var said = StagedIslands.BuildingSummary().ToDictionary(b => b.Tag, b => b.Stopping);
            Assert.Null(said[other.Tag]);
            Assert.Equal("going back, land of it was explored", said[back.Tag]);
            Assert.Contains(said[back.Tag]!, StagedIslands.Status);
            Assert.True(StagedIslands.SessionElapsedSeconds > 0);
            maySeeItsStop.Set();
            pair.Until(home, () => back.Drained);
            Assert.Equal(3, StagedIslands.Left);
            Assert.True(other.Working);
            Assert.Equal(which == "paused" ? 1 : 0, log.Count(l => l.Contains(" paused for memory; ")));
            Assert.Single(log, l => l.Contains($"Staged island {back.Tag} stopped: land one of its roads runs through was explored"));

            // The other island and the third are built while the one gone back waits for the player.
            System.Threading.Volatile.Write(ref all, true);
            pair.Until(home, () => StagedIslands.Left == 1 && StagedIslands.Building.Count == 0);
            for (int frame = 0; frame < 20; frame++) pair.Frame(home);
            Assert.Empty(StagedIslands.Building);
            Assert.Equal(2, StagedIslands.SessionCompletedIslands);
            double built = StagedIslands.SessionElapsedSeconds;
            System.Threading.Thread.Sleep(50);
            StagedIslands.Tick(home);
            Assert.Equal(built, StagedIslands.SessionElapsedSeconds);
            StagedIslands.SettlesAfter = 0f;
            pair.Until(home, () => !StagedIslands.Holds);
            Assert.Equal(3, log.Count(l => l.Contains(" published: road network ")));
            Assert.True(NetworkCutoff.Excludes(zone));
            Assert.Equal((4, 0), (StagedIslands.LastKnownTotalIslands, StagedIslands.LastKnownFailedIslands));
            StagedIslands.End();
            Assert.Equal(0, StagedIslands.LastKnownTotalIslands);
        }
        finally
        {
            System.Threading.Volatile.Write(ref all, true);
            maySeeItsStop.Set();
            StagedIslands.SettlesAfter = settles;
            RoadNetworkGenerator.IslandBuildsForTests = null;
            StagedIslands.End();
        }
    }

    /// <summary>A second island offered, as a pair or with memory to spare, while every one left waits for players: the memory is read
    /// once a second, not a frame.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStartNoIslandTakesIsReadOnceASecond(bool roomy)
    {
        FourIslands();
        using var pair = new PairReads();
        int reads = 0;
        GenerationMemory.AvailableBytes = () => { reads++; return roomy ? 64L << 30 : 700L << 20; };
        DevBuild.IslandWorkers = 8;
        BeginStaged();
        bool all = false;
        RoadNetworkGenerator.IslandBuildsForTests = (number, _) =>
        {
            while (!System.Threading.Volatile.Read(ref all))
            {
                CrossIslandReads.On(number, () => { RoadLifecycleManager.ThrowIfCancellationRequested(); return 0; });
                System.Threading.Thread.Sleep(2);
            }
        };
        try
        {
            pair.Frame(new[] { (-1800f, 0f) });
            Assert.Single(StagedIslands.Building);
            var near = new[] { (-4200f, 0f), (1800f, 0f), (4200f, 0f) };
            reads = 0;
            for (int frame = 0; frame < 10 * PairReads.FramesASecond; frame++) pair.Frame(near);
            Assert.Single(StagedIslands.Building);
            Assert.Equal(10, reads);
            Assert.Equal(roomy ? 0 : reads, pair.Starting);
        }
        finally { System.Threading.Volatile.Write(ref all, true); RoadNetworkGenerator.IslandBuildsForTests = null; StagedIslands.End(); }
    }

    /// <summary>The memory a low-memory Mac reads, faked: too little for a second island by the admission's rule, with
    /// <see cref="Room"/> for a pair, whose first island need not have run a minute. The queue goes by its clock, which moves on by a
    /// frame at each <see cref="Frame"/> alone.</summary>
    private sealed class PairReads : IDisposable
    {
        private readonly Func<long?> memory = GenerationMemory.AvailableBytes;
        private readonly Func<long?, bool, GenerationMemory.PairRoom> room = GenerationMemory.PairRoomNow;
        private readonly double after = StagedIslands.PairAfterSeconds;
        internal GenerationMemory.PairRoom Room = GenerationMemory.PairRoom.Fits;
        internal int Starting, Running;
        internal const int FramesASecond = 4, TwoSeconds = 2 * FramesASecond;
        private long now = System.Diagnostics.Stopwatch.GetTimestamp();

        internal void Frame((float x, float z)[] players)
        {
            System.Threading.Interlocked.Add(ref now, System.Diagnostics.Stopwatch.Frequency / FramesASecond);
            StagedIslands.Tick(players);
        }

        internal void Until((float x, float z)[] players, Func<bool> done) => Hang.Until(done, "the queue did not get there", () => Frame(players));

        internal PairReads()
        {
            GenerationMemory.AvailableBytes = () => 700L << 20;
            GenerationMemory.PairRoomNow = (_, starting) => { if (starting) Starting++; else Running++; return Room; };
            StagedIslands.PairAfterSeconds = 0;
            StagedIslands.ClockForTests = () => System.Threading.Interlocked.Read(ref now);
        }

        public void Dispose()
        {
            GenerationMemory.AvailableBytes = memory;
            GenerationMemory.PairRoomNow = room;
            StagedIslands.PairAfterSeconds = after;
            StagedIslands.ClockForTests = null;
        }
    }

    /// <summary>The queue's frames with <paramref name="players"/> in the world until <paramref name="done"/>.</summary>
    private static void TickUntil((float x, float z)[] players, Func<bool> done) =>
        Hang.Until(done, "the queue did not get there", () => StagedIslands.Tick(players));

    /// <summary>The game's frame with nobody in the world: the lifecycle's, then the queue's (the plugin's Update).</summary>
    private static void Frame()
    {
        RoadLifecycleManager.Tick();
        if (StagedIslands.Holds) StagedIslands.Tick(Array.Empty<(float x, float z)>());
    }

    /// <summary>The game's frame while a logout waits for the road work to stop.</summary>
    private static void LeavingFrame() { RoadLifecycleManager.Tick(); StagedLogout.Tick(); }

    /// <summary>An island's work, going on until its next stop check finds it stopped, then ended only once <paramref name="ends"/> is set.</summary>
    private static void HoldUntilStopped(int number, System.Threading.ManualResetEventSlim ends)
    {
        try
        {
            while (true)
            {
                CrossIslandReads.On(number, () => { RoadLifecycleManager.ThrowIfCancellationRequested(); return 0; });
                System.Threading.Thread.Yield();
            }
        }
        catch (OperationCanceledException) { Hang.For(ends, "the test did not let the stopped islands end"); throw; }
    }

    private static void BeginStaged()
    {
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal(3, StagedIslands.Left);
    }

    private static void FourIslandsOfSeveralRoads()
    {
        FourIslands();
        foreach (var (x, z) in new[] { (-4350f, -250f), (-4050f, -250f), (1500f, -250f), (2100f, -250f), (4050f, -250f), (4350f, -250f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_position = new Vector3(x, 45f, z),
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>("WoodVillage1"), m_exteriorRadius = 12 },
            });
    }

    private static void FourIslands()
    {
        TwoIslands.Four = true;
        foreach (var (name, x, z) in new[] { ("WoodVillage1", -4350f, 0f), ("WoodVillage1", -4050f, 150f), ("WoodVillage1", 4050f, 0f), ("WoodVillage1", 4350f, 150f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_position = new Vector3(x, 45f, z),
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 12 },
            });
    }

    /// <summary>The staged queue builds as many islands at once as the background budget holds (its workers at
    /// two each where it can flex, one island on a machine whose half is one worker), and the network it ends with is the one
    /// a first load building every island first makes, whatever that count: four islands, the starter built first, three
    /// left for later, built one at a time (two workers) and two at once (eight workers, each held at its start until the budget's
    /// count work at once; one that is done and waits to be published is not at work); every point field but which append brought it, the starts, the laid roads and the version are the
    /// all-first build's both times. Islands read only their own and untagged work (CrossIslandReads), so the order they
    /// publish in changes no road.</summary>
    [Fact]
    public void AStagedQueueBuildingSeveralIslandsAtOnceFinishesAsTheNetworkBuiltAllFirst()
    {
        FourIslands();
        Func<long?> memory = GenerationMemory.AvailableBytes;
        GenerationMemory.AvailableBytes = () => null;
        try
        {
            RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            var allFirst = Network();
            Assert.Contains(RoadSpatialGrid.SnapshotAllRoadPoints(), p => p.p.x > 3000f);
            Assert.Contains(RoadSpatialGrid.SnapshotAllRoadPoints(), p => p.p.x < -3000f);

            foreach (var (workers, atOnce) in new[] { (2, 1), (8, 2) })
            {
                RoadNetworkGenerator.Reset();
                DevBuild.IslandWorkers = workers;
                var log = scope.CaptureLog();
                RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
                Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
                RoadLifecycleManager.RunToEndForTests();
                Assert.Equal(3, StagedIslands.Left);
                int most = 0;
                using var together = new System.Threading.ManualResetEventSlim();
                StagedIslands.BeforeLaterBuildForTests = () => Hang.For(together, $"{atOnce} island(s) were never built at once");
                try
                {
                    while (StagedIslands.Holds)
                    {
                        StagedIslands.Tick(Array.Empty<(float x, float z)>());
                        most = Math.Max(most, StagedIslands.StillStopping);
                        if (most >= atOnce) together.Set();
                        System.Threading.Thread.Yield();
                    }
                }
                finally { StagedIslands.BeforeLaterBuildForTests = null; }
                Assert.Equal(atOnce, most);
                Assert.Equal(3, log.Count(l => l.Contains(" published: road network ")));
                var built = Network();
                Assert.Equal(allFirst.points, built.points);
                Assert.Equal(allFirst.starts, built.starts);
                Assert.Equal(allFirst.laid, built.laid);
                Assert.Equal(allFirst.version, built.version);
            }
        }
        finally { GenerationMemory.AvailableBytes = memory; }

        static (string[] points, string[] starts, int laid, int version) Network() =>
            (Points(east: false, addition: false).Concat(Points(east: true, addition: false)).ToArray(),
             Starts(east: false).Concat(Starts(east: true)).ToArray(), Laid(east: false) + Laid(east: true), RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>Two islands being built, each with a road stored: one goes back (land that road runs through is explored). What it built is
    /// forgotten at once, beside the other's, which builds on; the third island and the one gone back start while it does, and
    /// are published before it. A save meanwhile holds nothing of the island gone back and keeps it waiting. The islands no land
    /// was explored on are, point for point, the ones a first load building every island first makes.</summary>
    [Fact]
    public void AnIslandGoneBackBesideAnotherHoldsNeitherTheNextIslandNorItsOwnNextStart()
    {
        FourIslandsOfSeveralRoads();
        var locations = ZoneSystem.instance!.m_locationInstances.Keys.ToHashSet();
        var nobody = Array.Empty<(float x, float z)>();
        Func<long?> memory = GenerationMemory.AvailableBytes;
        GenerationMemory.AvailableBytes = () => null;
        using var islands = new HeldIslands();
        try
        {
            RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            var allFirst = RoadSpatialGrid.SnapshotAllRoadPoints();
            RoadNetworkGenerator.Reset();
            DevBuild.IslandWorkers = 8;
            var log = scope.CaptureLog();
            BeginStaged();
            islands.HoldAtTheSecondRoad();
            TickUntil(nobody, () => islands.Held.Count == 2);
            StagedIslands.Attempt back = StagedIslands.Building[0], other = StagedIslands.Building[1];
            Explore(back.Zones().First(z => !locations.Contains(z)));
            TickUntil(nobody, () => back.Drained);
            Assert.Empty(CrossIslandReads.On(back.Tag, () => RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => back.OnLand(p.p)).ToList()));
            Assert.NotEmpty(CrossIslandReads.On(other.Tag, () => RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => other.OnLand(p.p)).ToList()));
            RoadLifecycleManager.OnPrepareSave();
            Assert.Equal(3, StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue()!)!.Islands.Count);
            Assert.DoesNotContain(RoadSpatialGrid.SnapshotAllRoadPoints(), p => back.OnLand(p.p) || other.OnLand(p.p));

            // The next frames start another beside it, and once that is published the last one, the other island building on.
            var started = new List<StagedIslands.Attempt>();
            for (int left = 2; left > 0; left--)
            {
                for (int frame = 0; frame < 3 && StagedIslands.Building.Count < 2; frame++) StagedIslands.Tick(nobody);
                Assert.Equal(2, StagedIslands.Building.Count);
                Assert.Same(other, StagedIslands.Building[0]);
                started.Add(StagedIslands.Building[1]);
                islands.Go(started[started.Count - 1].Tag);
                TickUntil(nobody, () => StagedIslands.Left == left);
                Assert.True(StagedIslands.Publishes(other));
            }
            Assert.Contains(started, a => a.Tag == back.Tag);
            islands.Go(other.Tag);
            TickUntil(nobody, () => !StagedIslands.Holds);
            Assert.Equal(3, log.Count(l => l.Contains(" published: road network ")));
            var now = RoadSpatialGrid.SnapshotAllRoadPoints();
            Assert.NotEmpty(PointsOn(now, back.OnLand));
            foreach (StagedIslands.Attempt island in started.Append(other).Where(a => a.Tag != back.Tag))
            {
                Assert.NotEmpty(PointsOn(now, island.OnLand));
                Assert.Equal(PointsOn(allFirst, island.OnLand), PointsOn(now, island.OnLand));
            }
        }
        finally
        {
            islands.Dispose();
            StagedIslands.End();
            GenerationMemory.AvailableBytes = memory;
        }
    }

    /// <summary>Two islands built as a pair, each with a road stored and in a checkpoint. The second is paused for memory: what it built
    /// is forgotten at once, and none starts beside the first however much room there is. The first goes back (land that road runs
    /// through is explored): the second builds on from its checkpoint at once, then the third, while the one gone back waits
    /// for the player, and it is built last. The islands no land was explored on are, point for point, the ones a first load
    /// building every island first makes.</summary>
    [Fact]
    public void AnIslandGoneBackWhileTheOtherRestsForMemoryLetsThatOneBuildOnFromItsCheckpoint()
    {
        FourIslandsOfSeveralRoads();
        var locations = ZoneSystem.instance!.m_locationInstances.Keys.ToHashSet();
        var home = new[] { (-1800f, 0f) };
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        CheckpointStore.Root = root;
        float settles = StagedIslands.SettlesAfter;
        StagedIslands.SettlesAfter = float.MaxValue;
        using var pair = new PairReads();
        using var islands = new HeldIslands();
        try
        {
            RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            var allFirst = RoadSpatialGrid.SnapshotAllRoadPoints();
            RoadNetworkGenerator.Reset();
            DevBuild.IslandWorkers = 8;
            var log = scope.CaptureLog();
            BeginStaged();
            islands.HoldOnceARoadIsInACheckpoint();
            // The first is let start before the second is offered, as after its minute alone.
            StagedIslands.PairAfterSeconds = double.MaxValue;
            pair.Until(home, () => islands.Held.Count == 1);
            StagedIslands.PairAfterSeconds = 0;
            pair.Until(home, () => islands.Held.Count == 2);
            StagedIslands.Attempt back = StagedIslands.Building[0], paused = StagedIslands.Building[1];
            Assert.NotEmpty(CrossIslandReads.On(paused.Tag, () => PointsOn(RoadSpatialGrid.SnapshotAllRoadPoints(), paused.OnLand)));

            RoadIslandProgress Row(int tag) => StagedIslands.Rows.Single(r => r.Island == tag);
            RoadIslandProgress stopped = Row(paused.Tag);
            Assert.True(stopped.Processed > 0 && stopped.Kilometres > 0);
            pair.Room = GenerationMemory.PairRoom.None;
            pair.Until(home, () => paused.Drained);
            Assert.True(paused.PausedForMemory);
            Assert.False(CrossIslandReads.IsHidden(paused.Tag));
            Assert.Empty(CrossIslandReads.On(paused.Tag, () => PointsOn(RoadSpatialGrid.SnapshotAllRoadPoints(), paused.OnLand)));
            Assert.NotEmpty(CrossIslandReads.On(back.Tag, () => PointsOn(RoadSpatialGrid.SnapshotAllRoadPoints(), back.OnLand)));
            // Longer than the memory is read, with room for a pair again.
            pair.Room = GenerationMemory.PairRoom.Fits;
            for (int frame = 0; frame < PairReads.TwoSeconds; frame++) { pair.Frame(home); Assert.Same(back, Assert.Single(StagedIslands.Building)); }
            Assert.True(StagedIslands.HeldForMemory);

            Vector2s zone = back.Zones().First(z => !locations.Contains(z));
            islands.Held.TryRemove(paused.Tag, out _);
            StagedIslands.PairAfterSeconds = double.MaxValue;
            Explore(zone);
            pair.Until(home, () => back.Drained);
            Assert.True(back.WentBack);
            for (int frame = 0; frame < 3 && StagedIslands.Building.Count == 0; frame++) pair.Frame(home);
            Assert.Equal(paused.Tag, StagedIslands.Building[0].Tag);
            // Held again at its next checkpoint: its row counts on from the one it is built on from.
            pair.Until(home, () => islands.Held.ContainsKey(paused.Tag));
            RoadIslandProgress builtOn = Row(paused.Tag);
            Assert.True(builtOn.Active && builtOn.Assignment > stopped.Assignment);
            Assert.True(builtOn.Processed > stopped.Processed && builtOn.Kilometres > stopped.Kilometres,
                $"{stopped.Processed} done, {stopped.Kilometres} km when it was paused; {builtOn.Processed}, {builtOn.Kilometres} km once built on");
            StagedIslands.PairAfterSeconds = 0;
            for (int tag = 1; tag <= 4; tag++) islands.Go(tag);
            pair.Until(home, () => StagedIslands.Left == 1 && StagedIslands.Building.Count == 0);
            Assert.Single(log, l => l.Contains($"Staged island {paused.Tag} builds on from its checkpoint "));
            foreach (int tag in new[] { 1, 2, 3, 4 }.Where(t => t != back.Tag))
                Assert.DoesNotContain(log, l => l.Contains($"Staged island {tag} stopped: land one of its roads runs through"));
            StagedIslands.SettlesAfter = 0f;
            pair.Until(home, () => !StagedIslands.Holds);
            Assert.Equal(3, log.Count(l => l.Contains(" published: road network ")));
            Assert.Single(log, l => l.Contains(" paused for memory; "));
            Assert.True(NetworkCutoff.Excludes(zone));
            var now = RoadSpatialGrid.SnapshotAllRoadPoints();
            Assert.NotEmpty(PointsOn(now, back.OnLand));
            Assert.NotEmpty(PointsOn(now, paused.OnLand));
            Assert.Equal(PointsOn(allFirst, p => !back.OnLand(p)), PointsOn(now, p => !back.OnLand(p)));
        }
        finally
        {
            islands.Dispose();
            StagedIslands.End();
            StagedIslands.SettlesAfter = settles;
            CheckpointStore.Root = null;
            try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
        }
    }

    /// <summary>Islands let go of while the network they build on stands (StagedIslands.Drain: an island of the starting area failed and
    /// is left out beside them) build on from their checkpoints, none from its start.</summary>
    [Fact]
    public void IslandsDrainedWhileTheQueueGoesOnBuildOnFromTheirCheckpoints()
    {
        FourIslandsOfSeveralRoads();
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        CheckpointStore.Root = root;
        var nobody = Array.Empty<(float x, float z)>();
        using var islands = new HeldIslands();
        try
        {
            RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            var allFirst = RoadSpatialGrid.SnapshotAllRoadPoints();
            RoadNetworkGenerator.Reset();
            DevBuild.IslandWorkers = 8;
            BeginStaged();
            islands.HoldOnceARoadIsInACheckpoint();
            TickUntil(nobody, () => islands.Held.Count == 2);
            int[] drained = StagedIslands.Building.Select(a => a.Tag).ToArray();
            StagedIslands.Drain();
            Assert.Empty(StagedIslands.Building);
            Assert.All(drained, tag => Assert.False(CrossIslandReads.IsHidden(tag)));
            // On the writer's one thread: an island built from its start would write its first checkpoint again.
            var written = new System.Collections.Concurrent.ConcurrentQueue<(int tag, int number)>();
            CheckpointStore.StepForTests = (step, kept) => { if (step == "replaced") written.Enqueue((kept.Tag, kept.Number)); };
            for (int tag = 1; tag <= 4; tag++) islands.Go(tag);
            TickUntil(nobody, () => !StagedIslands.Holds);
            Assert.All(drained, tag => Assert.True(written.Where(w => w.tag == tag).Select(w => w.number).DefaultIfEmpty(1).Min() > 1));
            Assert.Equal(PointsOn(allFirst, _ => true), PointsOn(RoadSpatialGrid.SnapshotAllRoadPoints(), _ => true));
        }
        finally
        {
            CheckpointStore.StepForTests = null;
            islands.Dispose();
            StagedIslands.End();
            CheckpointStore.Root = null;
            try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
        }
    }

    /// <summary>An island that failed after a checkpoint and is let go of before the queue saw it end (a failed island of the starting
    /// area left out) counts failed there and then: off the queue, its checkpoints gone, never built again, and the save says so.</summary>
    [Fact]
    public void AnIslandThatFailedIsFailedOnceLetGoOf()
    {
        FourIslandsOfSeveralRoads();
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        CheckpointStore.Root = root;
        var nobody = Array.Empty<(float x, float z)>();
        try
        {
            DevBuild.IslandWorkers = 2;
            var log = scope.CaptureLog();
            BeginStaged();
            int written = 0;
            RoadNetworkGenerator.IslandBuildsForTests = (tag, _) =>
            {
                var checkpoints = RoadNetworkGenerator.RouteCheckpoint;
                RoadNetworkGenerator.RouteCheckpoint = route =>
                {
                    checkpoints!(route);
                    if (CheckpointWriter.Store!.HasCheckpoint(tag)) written++;
                    throw new InvalidOperationException("a fault after a checkpoint");
                };
            };
            TickUntil(nobody, () => StagedIslands.Building.Count == 1);
            StagedIslands.Attempt failed = StagedIslands.Building[0];
            Hang.Until(() => failed.Work.IsCompleted, "the island did not end");
            Assert.Equal(1, written);
            CheckpointStore store = CheckpointWriter.Store!;
            StagedIslands.Drain();
            Assert.Equal(new StagedIslands.QueueCounts(4, 2, 1), StagedIslands.Counts);
            Assert.False(store.HasCheckpoint(failed.Tag));
            RoadLifecycleManager.OnPrepareSave();
            StagedQueueRecord saved = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
            Assert.Equal(new[] { failed.Tag }, saved.Failed);
            Assert.Equal(2, saved.Islands.Count);
            Assert.DoesNotContain(saved.Islands, i => i.Number == failed.Tag);
            RoadNetworkGenerator.IslandBuildsForTests = null;
            TickUntil(nobody, () => !StagedIslands.Holds);
            Assert.Single(log, l => l.Contains($"Staged island {failed.Tag} (id ") && l.Contains(" started in the background"));
            Assert.Equal(2, log.Count(l => l.Contains(" published: road network ")));
        }
        finally
        {
            RoadNetworkGenerator.IslandBuildsForTests = null;
            StagedIslands.End();
            CheckpointStore.Root = null;
            try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
        }
    }

    /// <summary>The session ending (the game going, or the network) with an island in it that failed and the queue did not see end:
    /// it only stops the island. Its checkpoints stay, the land explored round it is not left alone for it, and as the game goes it
    /// still waits, in the queue and in the save alone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASessionThatEndsLeavesAnIslandThatFailedAsItWas(bool quit)
    {
        FourIslandsOfSeveralRoads();
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        CheckpointStore.Root = root;
        var nobody = Array.Empty<(float x, float z)>();
        try
        {
            DevBuild.IslandWorkers = 2;
            BeginStaged();
            RoadNetworkGenerator.IslandBuildsForTests = (tag, _) =>
            {
                var checkpoints = RoadNetworkGenerator.RouteCheckpoint;
                RoadNetworkGenerator.RouteCheckpoint = route => { checkpoints!(route); throw new InvalidOperationException("a fault after a checkpoint"); };
            };
            TickUntil(nobody, () => StagedIslands.Building.Count == 1);
            StagedIslands.Attempt failed = StagedIslands.Building[0];
            Hang.Until(() => failed.Work.IsCompleted, "the island did not end");
            CheckpointStore store = CheckpointWriter.Store!;
            Assert.True(store.HasCheckpoint(failed.Tag));
            Vector2s zone = Enumerable.Range(-75, 151).SelectMany(x => Enumerable.Range(-20, 41).Select(z => new Vector2s(x, z)))
                .First(z => failed.OnLand(new Vector2(z.x * 64f, z.y * 64f)) && !ZoneSystem.instance!.IsZoneGenerated(z));
            Explore(zone);
            if (quit) StagedIslands.Stop();
            else StagedIslands.End();
            Assert.Empty(StagedIslands.Building);
            Assert.True(store.HasCheckpoint(failed.Tag));
            Assert.False(NetworkCutoff.Excludes(zone));
            if (!quit) return;
            Assert.Equal(new StagedIslands.QueueCounts(4, 3, 1), StagedIslands.Counts);
            RoadLifecycleManager.OnPrepareSave();
            StagedQueueRecord saved = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
            Assert.Empty(saved.Failed);
            Assert.Equal(3, saved.Islands.Count);
            Assert.Contains(saved.Islands, i => i.Number == failed.Tag);
        }
        finally
        {
            RoadNetworkGenerator.IslandBuildsForTests = null;
            StagedIslands.End();
            CheckpointStore.Root = null;
            try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
        }
    }

    /// <summary>An island left for later that failed beside the starting area, let go of as a failed island of that area is left out:
    /// it stays in the queue until the starting area is published, then is off it, counted failed, and is not built again.</summary>
    [Fact]
    public void AnIslandThatFailedBesideTheStartingAreaLeavesTheQueueOnceThatIsPublished()
    {
        FourIslandsOfSeveralRoads();
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        CheckpointStore.Root = root;
        var nobody = Array.Empty<(float x, float z)>();
        try
        {
            DevBuild.IslandWorkers = 8;
            var log = scope.CaptureLog();
            using var beside = new System.Threading.ManualResetEventSlim();
            int starters = 0, later = 0;
            var forgetting = new List<(bool pending, int left)>();
            RoadNetworkGenerator.StagedPublishStepForTests = step => { if (step == "forgetting") forgetting.Add((StagedIslands.StartingAreaPending, StagedIslands.Left)); };
            RoadNetworkGenerator.IslandBuildsForTests = (tag, background) =>
            {
                if (background && System.Threading.Interlocked.CompareExchange(ref later, tag, 0) == 0)
                {
                    beside.Set();
                    throw new InvalidOperationException("a fault beside the starting area");
                }
                if (background) return;
                Hang.For(beside, "no island was built beside the starting area");
                if (System.Threading.Interlocked.Increment(ref starters) == 1) throw new InvalidOperationException("a fault in the starting area");
            };
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 2500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
            Hang.Until(() => !RoadLifecycleManager.IsGenerating, "the starting area was not published", Frame);
            Assert.Equal(2, starters);
            Assert.NotEmpty(forgetting);
            Assert.All(forgetting, f => Assert.Equal((true, 2), f));
            Assert.Equal(new StagedIslands.QueueCounts(4, 1, 2), StagedIslands.Counts);
            TickUntil(nobody, () => !StagedIslands.Holds);
            Assert.Single(log, l => l.Contains($"Staged island {later} (id ") && l.Contains(" started in the background"));
            Assert.Single(log, l => l.Contains(" published: road network "));
        }
        finally
        {
            RoadNetworkGenerator.IslandBuildsForTests = null;
            RoadNetworkGenerator.StagedPublishStepForTests = null;
            StagedIslands.End();
            CheckpointStore.Root = null;
            try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
        }
    }

    /// <summary>An island whose checkpoint could not be built on (one a quit kept, say) costs that attempt alone: its checkpoints go,
    /// and it is built from its start.</summary>
    [Fact]
    public void AnIslandWhoseCheckpointIsRefusedIsBuiltFromItsStart()
    {
        FourIslandsOfSeveralRoads();
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        CheckpointStore.Root = root;
        var nobody = Array.Empty<(float x, float z)>();
        try
        {
            DevBuild.IslandWorkers = 2;
            var log = scope.CaptureLog();
            BeginStaged();
            RoadNetworkGenerator.IslandBuildsForTests = (tag, _) =>
            {
                var checkpoints = RoadNetworkGenerator.RouteCheckpoint;
                RoadNetworkGenerator.RouteCheckpoint = route => { checkpoints!(route); throw new CheckpointWriter.Refused(tag, new System.IO.InvalidDataException("refused")); };
            };
            TickUntil(nobody, () => StagedIslands.Building.Count == 1);
            StagedIslands.Attempt attempt = StagedIslands.Building[0];
            Hang.Until(() => attempt.Work.IsCompleted, "the island did not end");
            RoadNetworkGenerator.IslandBuildsForTests = null;
            CheckpointStore store = CheckpointWriter.Store!;
            Assert.True(store.HasCheckpoint(attempt.Tag));
            StagedIslands.Tick(nobody);
            Assert.True(attempt.Drained);
            Assert.False(store.HasCheckpoint(attempt.Tag));
            TickUntil(nobody, () => !StagedIslands.Holds);
            Assert.DoesNotContain(log, l => l.Contains(" builds on from its checkpoint "));
            Assert.Equal(3, log.Count(l => l.Contains(" published: road network ")));
        }
        finally
        {
            RoadNetworkGenerator.IslandBuildsForTests = null;
            StagedIslands.End();
            CheckpointStore.Root = null;
            try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
        }
    }

    /// <summary>The points of <paramref name="network"/> on <paramref name="land"/>, every field but which addition they came in, sorted.</summary>
    private static string[] PointsOn(IEnumerable<RoadSpatialGrid.RoadPoint> network, Func<Vector2, bool> land) => network.Where(p => land(p.p))
        .Select(p => string.Join("|", PointFields.Where(f => f.Name != "addition").Select(f => FormattableString.Invariant($"{f.GetValue(p)}"))))
        .OrderBy(s => s, StringComparer.Ordinal).ToArray();

    /// <summary>Islands held where a test stops them, each once, until it is let go on (<see cref="Go"/>) or told to stop.</summary>
    private sealed class HeldIslands : IDisposable
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> roads = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> go = new();
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> Held = new();

        /// <summary>From now on, as its second road is about to be stored.</summary>
        internal void HoldAtTheSecondRoad() => RoadNetworkGenerator.BeforeRoadStorage = () =>
        {
            int me = CrossIslandReads.Me;
            if (roads.AddOrUpdate(me, 1, (_, n) => n + 1) == 2) Hold(me);
        };

        /// <summary>From now on, once a checkpoint with a road of it is on the disk: it holds back no other island's roads there.</summary>
        internal void HoldOnceARoadIsInACheckpoint() => RoadNetworkGenerator.IslandBuildsForTests = (tag, _) =>
        {
            var checkpoints = RoadNetworkGenerator.RouteCheckpoint;
            StagedIslands.Attempt attempt = StagedIslands.Building.First(a => a.Tag == tag);
            RoadNetworkGenerator.RouteCheckpoint = route =>
            {
                checkpoints!(route);
                if (attempt.Zones().Count > 0 && !Held.ContainsKey(tag)) Hold(tag);
            };
        };

        private void Hold(int tag)
        {
            Held[tag] = true;
            Hang.Until(() => go.ContainsKey(tag), $"the test did not let island {tag} go on", RoadLifecycleManager.ThrowIfCancellationRequested);
        }

        internal void Go(int tag) => go[tag] = true;

        public void Dispose()
        {
            for (int tag = 1; tag <= 4; tag++) Go(tag);
            RoadNetworkGenerator.BeforeRoadStorage = null;
            RoadNetworkGenerator.IslandBuildsForTests = null;
        }
    }

    /// <summary>Modded peers while a staged queue builds (RoadNetworkSync, its one sender): a peer is sent the first
    /// network once; one joining while an island is being built is sent the network as published, byte for byte the first
    /// network's package (nothing of the hidden island); the island's publish sends each peer the network once more; no peer
    /// is ever told the network is gone.</summary>
    [Fact]
    public void PeersAreSentTheFirstNetworkOnceThenOnceMorePerStagedIslandAndAJoinMidIslandGetsThePublishedOne()
    {
        var modded = new HashSet<long> { 2, 3 };
        RoadNetworkSync.Register(peer => modded.Contains(peer.m_uid) ? PeerFormat.Ours : default);
        var rpc = Jotunn.Managers.NetworkManager.Instance.Rpcs[RoadNetworkSync.RpcName];
        try
        {
            var log = scope.CaptureLog();
            ZNet.instance.Peers[2] = new ZNetPeer();
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
            RoadLifecycleManager.RunToEndForTests();
            Assert.Equal(new long[] { 2 }, rpc.Sent.Select(s => s.Peer));

            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Assert.NotNull(StagedIslands.Running);
            ZNet.instance.Peers[3] = new ZNetPeer();
            RoadNetworkSync.Publish();
            Assert.Equal(new long[] { 2, 3 }, rpc.Sent.Select(s => s.Peer));
            Assert.Equal(rpc.Sent[0].Package.GetArray(), rpc.Sent[1].Package.GetArray());

            while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
            Assert.Equal(new long[] { 2, 3 }, rpc.Sent.Skip(2).Select(s => s.Peer).OrderBy(p => p));
            Assert.Single(log, l => l.Contains(" published: road network "));
            Assert.DoesNotContain(log, l => l.Contains("the road network is gone"));
        }
        finally
        {
            RoadNetworkSync.Register(_ => default);
            RoadNetworkSync.Reset();
        }
    }

    /// <summary>A saved queue this build cannot read is kept as saved, said once, and the zones players explore meanwhile that the
    /// network owes nothing are kept out of the network's at the save (left alone, saved as explored), so a build that reads the
    /// record never plans through them; a zone the network writes stays its.</summary>
    [Fact]
    public void ZonesExploredBesideASavedQueueThatCannotBeReadAreKeptOutOfTheNetworks()
    {
        var log = scope.CaptureLog();
        RoadRules rules = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(rules, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        RoadLifecycleManager.OnPrepareSave();
        byte[] unreadable = (byte[])RoadNetworkPersistence.LoadStagedQueue()!.Clone();
        unreadable[0] = 2;
        RoadNetworkPersistence.SaveStagedQueue(unreadable);

        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        StagedIslands.Resume();
        Assert.False(StagedIslands.Holds);
        Assert.Single(log, l => l.Contains("Staged generation not resumed: the saved queue cannot be read"));
        Vector2s away = new(0, 20);
        Vector2s road = RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => p.p.x < 0)
            .Select(p => ZoneSystem.GetZone(new Vector3(p.p.x, 0f, p.p.y))).OrderBy(z => z.x).ThenBy(z => z.y).First();
        Assert.False(NetworkCutoff.Excludes(away));
        foreach (Vector2s zone in new[] { away, road })
        {
            ZoneSystem.instance!.m_generatedZones.Remove(zone);
            ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(zone);
            ZoneSystem.instance!.m_generatedZones.Add(zone);
        }
        RoadLifecycleManager.OnPrepareSave();
        Assert.True(NetworkCutoff.Excludes(away));
        Assert.False(NetworkCutoff.Excludes(road));
        Assert.Equal(unreadable, RoadNetworkPersistence.LoadStagedQueue());
    }

    /// <summary>A saved queue on a network with a record this build could not read (kept and written back as saved) is not
    /// resumed: an island built on it would not be saved with that record. The queue stays as saved.</summary>
    [Fact]
    public void AStagedQueueIsNotResumedOnANetworkWithARecordThatCouldNotBeRead()
    {
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        RoadLifecycleManager.OnPrepareSave();
        byte[] saved = RoadNetworkPersistence.LoadStagedQueue()!;
        RoadNetworkPersistence.SetSavedRecord("ProceduralRoads_StairRuns", new byte[] { 1, 2, 3 });

        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.Contains("staircases", RoadNetworkPersistence.KeptRecords);
        StagedIslands.Resume();
        Assert.False(StagedIslands.Holds);
        Assert.Single(log, l => l.Contains("Staged generation not resumed: the saved network's staircases could not be read"));
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(saved, RoadNetworkPersistence.LoadStagedQueue());
    }

    /// <summary>A saved queue that chose more islands than the world has is refused once the islands are found again, before
    /// the resume sizes anything by its count; the record is kept as saved.</summary>
    [Fact]
    public void AStagedQueueThatChoseMoreIslandsThanTheWorldHasIsNotResumed()
    {
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        RoadLifecycleManager.OnPrepareSave();
        StagedQueueRecord first = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
        byte[] saved = new StagedQueueRecord(first.NetworkVersion, first.Rules, int.MaxValue, first.Islands, first.Failed, first.Explored).Serialize();
        RoadNetworkPersistence.SaveStagedQueue(saved);

        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        StagedIslands.Resume();
        while (StagedIslands.Holds) StagedIslands.Tick(Array.Empty<(float x, float z)>());
        Assert.Single(log, l => l.Contains($"Staged generation not resumed: the saved queue chose {int.MaxValue} island(s), and this world has"));
        Assert.Empty(Points(east: true));
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(saved, RoadNetworkPersistence.LoadStagedQueue());
    }

    /// <summary>The quit: the game's shutdown stops the island in flight before the quit's save
    /// (RoadLifecycleManager.CancelAndDrain, StagedIslands.Stop) but keeps the queue, so that save records the island waiting;
    /// what it built stays hidden (out of the save) rather than forgotten in the quit's wait; nothing starts after it, and the
    /// queue and its hidden island end with the network (RoadNetworkGenerator.Reset).</summary>
    [Fact]
    public void TheQuitStopsTheQueueAndItsSaveStillRecordsTheIslandsLeft()
    {
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        using var building = new System.Threading.ManualResetEventSlim();
        StagedIslands.BeforeLaterBuildForTests = () => building.Wait();
        try
        {
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Assert.NotNull(StagedIslands.Running);
            building.Set();
            RoadLifecycleManager.CancelAndDrain();
        }
        finally { StagedIslands.BeforeLaterBuildForTests = null; building.Set(); }
        Assert.Null(StagedIslands.Running);
        Assert.True(CrossIslandReads.AnyHidden);
        StagedIslands.Tick(Array.Empty<(float x, float z)>());
        Assert.Null(StagedIslands.Running);

        RoadLifecycleManager.OnPrepareSave();
        StagedQueueRecord record = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
        Assert.True(Assert.Single(record.Islands).Centre.x > 0);
        Assert.Empty(Points(east: true));

        RoadNetworkGenerator.Reset();
        Assert.False(StagedIslands.Holds);
        Assert.False(CrossIslandReads.AnyHidden);
    }

    /// <summary>A location registered or removed while a staged queue holds its run waits (its background islands' workers read
    /// the registered names, RoadNetworkGenerator.DeferWhileGenerating): the set is unchanged until the queue lets go, then
    /// both apply in order.</summary>
    [Fact]
    public void ARegistrationWhileAStagedQueueHoldsWaitsUntilItLetsGo()
    {
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.True(StagedIslands.Holds);
        try
        {
            RoadNetworkGenerator.RegisterLocation("StagedHoldProbeA");
            RoadNetworkGenerator.RegisterLocation("StagedHoldProbeB");
            RoadNetworkGenerator.UnregisterLocation("StagedHoldProbeB");
            Assert.DoesNotContain("StagedHoldProbeA", RoadNetworkGenerator.GetRegisteredLocations());
            Assert.DoesNotContain("StagedHoldProbeB", RoadNetworkGenerator.GetRegisteredLocations());
            while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
            Assert.Contains("StagedHoldProbeA", RoadNetworkGenerator.GetRegisteredLocations());
            Assert.DoesNotContain("StagedHoldProbeB", RoadNetworkGenerator.GetRegisteredLocations());
        }
        finally
        {
            RoadNetworkGenerator.Reset();
            RoadNetworkGenerator.UnregisterLocation("StagedHoldProbeA");
        }
    }

    /// <summary>A save while a staged island is being built leaves it building (every saved record reads only
    /// published work, so it is in no saved byte) and saves the queue's record with that island waiting, its destinations, the
    /// run's settings and the network's version; the island goes on and is published once; the save after the queue empties
    /// clears the record (an empty array).</summary>
    [Fact]
    public void ASaveMidIslandRecordsItWaitingAndTheQueueGoesOnAndTheSaveAfterItsEndClearsTheRecord()
    {
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Null(RoadNetworkPersistence.LoadStagedQueue());
        using var building = new System.Threading.ManualResetEventSlim();
        StagedIslands.BeforeLaterBuildForTests = () => building.Wait();
        StagedIslands.Attempt attempt;
        try
        {
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            attempt = StagedIslands.Running!;
            RoadLifecycleManager.OnPrepareSave();
            Assert.Same(attempt, StagedIslands.Running);
            Assert.False(attempt.Stop.IsCancellationRequested);
        }
        finally { StagedIslands.BeforeLaterBuildForTests = null; building.Set(); }
        Assert.Empty(Points(east: true));
        StagedQueueRecord record = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
        StagedQueueRecord.Waiting east = Assert.Single(record.Islands);
        Assert.Equal(2, record.ChosenCount);
        Assert.Equal(RoadSpatialGrid.RoadNetworkVersion, record.NetworkVersion);
        Assert.Equal(staged.StagedFirstLoadRadius, record.Rules.StagedFirstLoadRadius);
        Assert.True(east.Centre.x > 0);
        Assert.Contains(east.Destinations, d => d.name == "Eikthyrnir");
        Assert.Equal(attempt.Tag, east.Number);

        // The log is read once the island's work has ended: its worker logs while it builds.
        while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        Assert.DoesNotContain(log, l => l.Contains("cancelled"));
        Assert.NotEmpty(Points(east: true));
        Assert.Single(log, l => l.Contains(" published: road network "));
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(Array.Empty<byte>(), RoadNetworkPersistence.LoadStagedQueue());
        Assert.Null(StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue()));
    }

    /// <summary>A save writes only the parts of the network it has not written before (SavedParts), and holds the same bytes as
    /// writing it all afresh: with an island hidden while it is built, once it is published, with a stored point raised, a
    /// location placed, and on the network loaded again. With nothing changed the bytes written ahead
    /// (RoadNetworkPersistence.SaveAhead) are the save's.</summary>
    [Fact]
    public async System.Threading.Tasks.Task ASaveHoldsTheSameBytesAsTheNetworkWrittenAfresh()
    {
        static byte[] Points()
        {
            byte[] kept = RoadSpatialGrid.SerializeAllRoadPoints()!;
            Assert.Same(kept, RoadSpatialGrid.SerializeAllRoadPoints());
            RoadSpatialGrid.ForgetSaved();
            Assert.Equal(RoadSpatialGrid.SerializeAllRoadPoints(), kept);
            return kept;
        }
        static byte[] Locations()
        {
            byte[] kept = PlacedLocations.Serialize();
            Assert.Same(kept, PlacedLocations.Serialize());
            using var stream = new System.IO.MemoryStream();
            using var writer = new System.IO.BinaryWriter(stream);
            writer.Write(1);
            writer.Write(PlacedLocations.Write(PlacedLocations.All));
            Assert.Equal(stream.ToArray(), kept);
            return kept;
        }
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        byte[] first = Points();
        StagedIslands.Tick(Array.Empty<(float x, float z)>());
        await StagedIslands.Running!.Work;
        Assert.Contains(RoadSpatialGrid.CellsForTests, c => c.Any(p => CrossIslandReads.IsHidden(p.island)));
        Assert.Equal(first, Points());
        while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        byte[] published = Points();
        Assert.True(published.Length > first.Length);

        RoadSpatialGrid.RoadPoint raised = RoadSpatialGrid.SnapshotAllRoadPoints().First(p => p.IsRoad);
        Assert.True(RoadSpatialGrid.SetRoadHeights(new[] { (raised, raised.h + 1f) }) > 0);
        Assert.NotEqual(published, Points());

        Locations();
        PlacedLocationRecord Placed(float x) => new() { Prefab = "Crypt2", Centre = new Vector2(x, 7f), Yaw = 0.1f, Rocks = { new LocationRock(new Vector2(x, 8f), 1f, 2f, 3f, 4f, 5f, top: new[] { 1.5f, float.NaN, 0.1f }, topW: 3) } };
        PlacedLocations.Remember(Placed(9000f));
        byte[] one = Locations();
        PlacedLocations.Remember(Placed(-9000f));
        Assert.True(Locations().Length > one.Length);
        // Long enough for its length to take a third byte (past 16383).
        for (int i = 0; i < 200; i++) PlacedLocations.Remember(Placed(9001f + i));
        Assert.True(Locations().Length > 16384);

        RoadNetworkPersistence.SaveAhead(points: true);
        RoadNetworkPersistence.JoinSaveAheadForTests();
        RoadLifecycleManager.OnPrepareSave();
        Assert.Same(RoadSpatialGrid.SerializeAllRoadPoints(), RoadNetworkPersistence.SavedRecord("ProceduralRoads_GlobalData"));
        Assert.Same(PlacedLocations.Serialize(), RoadNetworkPersistence.SavedRecord("ProceduralRoads_PlacedLocations"));
        byte[] saved = Points();
        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        Assert.Equal(saved, Points());
        Locations();
    }

    /// <summary>A staged island that cannot be forgotten (StagedIslands.Forget, from a publish that failed before it joined) throws
    /// out of no frame, drain or save: it stays hidden, so nothing of it reaches the saved network or its version, it counts
    /// failed (the saved record says so) and the queue goes on, said once; once the queue lets go, manual roads are admitted and
    /// operators' runs wait for the network to be loaded again. The quit (StagedIslands.Stop) forgets nothing: the island it
    /// stops stays hidden, out of the saved network and its version, and the record saves it waiting, to be built on after a
    /// load.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStagedIslandThatCannotBeForgottenStaysHiddenCountsFailedAndNothingThrows(bool atTheQuit)
    {
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkGenerator.StagedPublishStepForTests = at =>
        {
            if (at == "forgetting" || (!atTheQuit && at == "hidden")) throw new InvalidOperationException($"stubbed {at} fault");
        };
        StagedIslands.Attempt attempt;
        try
        {
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            attempt = StagedIslands.Running!;
            if (atTheQuit) RoadLifecycleManager.CancelAndDrain();
            else
            {
                ((IAsyncResult)attempt.Work).AsyncWaitHandle.WaitOne();
                StagedIslands.Tick(Array.Empty<(float x, float z)>());
            }
            RoadLifecycleManager.OnPrepareSave();
        }
        finally { RoadNetworkGenerator.StagedPublishStepForTests = null; }
        Assert.Null(StagedIslands.Running);
        Assert.True(CrossIslandReads.IsHidden(attempt.Tag));
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        StagedQueueRecord record = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
        if (atTheQuit)
        {
            Assert.DoesNotContain(log, l => l.Contains($"Staged island {attempt.Tag} could not be forgotten"));
            Assert.Empty(record.Failed);
            Assert.Equal(attempt.Tag, Assert.Single(record.Islands).Number);
        }
        else
        {
            Assert.Contains(log, l => l.Contains($"Staged island {attempt.Tag} could not be forgotten") && l.Contains("stubbed forgetting fault"));
            Assert.Single(log, l => l.Contains($"Staged island {attempt.Tag} could not be forgotten"));
            Assert.Equal(new[] { attempt.Tag }, record.Failed);
            Assert.Empty(record.Islands);
        }
        StagedIslands.Tick(Array.Empty<(float x, float z)>());
        Assert.Null(StagedIslands.Running);
        // The quit stopped the queue (StagedIslands.Stop); otherwise it emptied and let go.
        Assert.Equal(atTheQuit, StagedIslands.Holds);
        if (!atTheQuit)
        {
            Assert.Contains(log, l => l.Contains("Staged generation finished"));
            Assert.True(ManualRoads.Admits);
            Assert.StartsWith("A staged island could not be forgotten", RoadLifecycleManager.WhyAnOperatorsRunCannotStart());
        }
        RoadNetworkGenerator.Reset();
        Assert.False(CrossIslandReads.AnyHidden);
        Assert.Null(StagedIslands.Refusal);
    }

    /// <summary>The load refuses a network past the append limit (ManualRoadDraft.MaxAppends), so a staged island at it cannot
    /// join: it fails before anything changes (RoadSpatialGrid.AppendIsland), forgotten and counted failed, the network and
    /// its version as they were.</summary>
    [Fact]
    public void AStagedIslandAtTheAppendLimitFailsAndLeavesTheNetworkAsItWas()
    {
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        string[] west = Points(east: false);
        RoadSpatialGrid.FillAppendsForTests(ManualRoadDraft.MaxAppends);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        Assert.False(CrossIslandReads.AnyHidden);
        Assert.Equal(west, Points(east: false));
        Assert.Empty(Points(east: true));
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(ManualRoadDraft.MaxAppends, RoadSpatialGrid.AppendCount);
        Assert.Contains(log, l => l.Contains("road_regen_islands") && l.Contains("the most appends a saved network may"));
        Assert.DoesNotContain(log, l => l.Contains("Staged island") && l.Contains(") published"));
    }

    /// <summary>One failure owner for a staged island's publish (StagedIslands.Failed, RoadNetworkGenerator.PublishStagedIsland),
    /// from the queue's frame or the save's seam alike: a fault before the island joins the grid, hidden, half folded or shown,
    /// forgets it by its tag and land (the published network exactly as it was, nothing hidden, no version moved), counts it
    /// failed, says it with its road_regen_islands point, takes it off the queue, which then ends, and never reaches the save,
    /// whose record keeps the failed number; a fault once it joined keeps it published, said, its version sent and its loaded
    /// zones given their terrain and bridges all the same.</summary>
    [Theory]
    [InlineData("hidden", false)]
    [InlineData("hidden", true)]
    [InlineData("folding", false)]
    [InlineData("shown", false)]
    [InlineData("shown", true)]
    [InlineData("joined", false)]
    [InlineData("joined", true)]
    public void AStagedIslandWhosePublishFailsIsForgottenAndCountedFailedOrKeptOnceJoinedAndTheQueueAndTheSaveGoOn(string step, bool atTheSave)
    {
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        string[] west = Points(east: false), westStarts = Starts(east: false);
        int westLaid = Laid(east: false), version = RoadSpatialGrid.RoadNetworkVersion;
        float? length = RoadSpatialGrid.CommittedPathLengthMeters;
        var counts = RoadNetworkGenerator.SummaryCountsForTests;
        // The east island's land loaded (its zones generated before it was built): a loaded zone never spawns again, so only the
        // publish gives it its terrain and bridges (RoadNetworkGenerator.ApplyIslandToLoadedZones), owed still after a fault past the join.
        Island eastLand = ManualRoads.Islands(staged).Single(i => i.Center.x > 0f);
        var loaded = eastLand.Zones().Select(zone => scope.RegisterHeightmap(zone, 64, withCompiler: false)).ToList();
        RoadNetworkGenerator.StagedPublishStepForTests = at =>
        {
            Assert.True(BridgeStructures.HoldTelling, "an island that may not join is told of");
            if (at == step) throw new InvalidOperationException("stubbed publish fault");
        };
        try
        {
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            StagedIslands.Attempt attempt = StagedIslands.Running!;
            ((IAsyncResult)attempt.Work).AsyncWaitHandle.WaitOne();
            if (atTheSave) RoadLifecycleManager.OnPrepareSave();
            else StagedIslands.Tick(Array.Empty<(float x, float z)>());
        }
        finally { RoadNetworkGenerator.StagedPublishStepForTests = null; }

        Assert.False(BridgeStructures.HoldTelling);
        Assert.Null(StagedIslands.Running);
        Assert.False(CrossIslandReads.AnyHidden);
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westStarts, Starts(east: false));
        Assert.Equal(westLaid, Laid(east: false));
        bool kept = step == "joined";
        if (kept)
        {
            Assert.NotEmpty(Points(east: true));
            Assert.NotEqual(version, RoadSpatialGrid.RoadNetworkVersion);
            Assert.Contains(log, l => l.Contains("was published and kept, but a later step failed") && l.Contains("stubbed publish fault"));
            Assert.Single(log, l => l.Contains(" published: road network "));
            Assert.True(RoadSpatialGrid.CommittedPathLengthMeters > length);
            Assert.True(RoadNetworkGenerator.SummaryCountsForTests.roads > counts.roads);
            // Its zones are owed still: the bake's append branch queues what changed since the version before.
            Assert.Contains(AnEastRoadZone(), RoadSpatialGrid.ZonesChangedSince(version)!);
            // And the loaded zones are given what the fault skipped, once more (RoadNetworkGenerator.Owed): the roads' terrain.
            Assert.Contains(loaded, hm => hm.m_terrainComp != null);
        }
        else
        {
            Assert.Empty(Points(east: true));
            Assert.Empty(Starts(east: true));
            Assert.Equal(0, Laid(east: true));
            Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
            // Its length and counts went with it, folded or not.
            Assert.Equal(length, RoadSpatialGrid.CommittedPathLengthMeters);
            Assert.Equal(counts, RoadNetworkGenerator.SummaryCountsForTests);
            Assert.Contains(log, l => l.Contains("road_regen_islands") && l.Contains("stubbed publish fault"));
            Assert.DoesNotContain(log, l => l.Contains("Staged island") && l.Contains(") published"));
        }
        Assert.Equal($"Staged generation: 0 of the 2 chosen island(s) left, {(kept ? 0 : 1)} failed; nothing building yet.", StagedIslands.Status);
        if (atTheSave)
        {
            StagedQueueRecord record = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
            Assert.Empty(record.Islands);
            Assert.Equal(kept ? 0 : 1, record.Failed.Count);
        }
        StagedIslands.Tick(Array.Empty<(float x, float z)>());
        Assert.False(StagedIslands.Holds);
        Assert.Single(log, l => l.Contains(kept ? "Staged generation finished: every island left for later is built"
            : "Staged generation finished: 1 island(s) of the run failed and have no roads"));
    }

    /// <summary>A background island stopped for a manual road while several of its threads work ends on all their stops together: it
    /// waits to be built on, never counted failed, and is built once the road is made.</summary>
    [Fact]
    public void AnIslandWhoseThreadsAreAllStoppedForAManualRoadIsStillBuilt()
    {
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        using var building = new System.Threading.ManualResetEventSlim();
        using var stopped = new System.Threading.ManualResetEventSlim();
        RoadNetworkGenerator.IslandBuildsForTests = (_, background) =>
        {
            if (!background) return;
            building.Set();
            stopped.Wait();
            throw new AggregateException(new OperationCanceledException(), new OperationCanceledException());
        };
        try
        {
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            building.Wait();
            Assert.NotNull(StagedIslands.PauseForManualRoad());
            stopped.Set();
            StagedIslands.PauseAndDrainForManualRoad();
        }
        finally { stopped.Set(); RoadNetworkGenerator.IslandBuildsForTests = null; }
        Assert.Null(StagedIslands.Running);
        Assert.DoesNotContain(log, l => l.Contains("has no roads"));
        Assert.Contains("1 of the 2 chosen island(s) left, 0 failed", StagedIslands.Status);

        StagedIslands.Tick(Array.Empty<(float x, float z)>());
        ((IAsyncResult)StagedIslands.Running!.Work).AsyncWaitHandle.WaitOne();
        StagedIslands.Tick(Array.Empty<(float x, float z)>());
        Assert.NotEmpty(Points(east: true));
    }

    /// <summary>An island published while the game is played writes the loaded zones that do not carry the network: its own, and one no
    /// network was written in yet. A zone that carries its roads already is left as its players made it, dug into the road and all.</summary>
    [Fact]
    public void AStagedIslandsPublishLeavesWhatPlayersDugInTheRoadsAlreadyThere()
    {
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        List<Vector2s> roads = RoadSpatialGrid.GetZonesWithRoadPoints().Where(z => RoadSpatialGrid.GetRoadPointsInZone(z).Any(p => p.Walked && p.p.x < 0f)).ToList();
        Assert.True(roads.Count >= 2);
        TerrainComp written = scope.RegisterHeightmap(roads[0], 64).m_terrainComp!, unwritten = scope.RegisterHeightmap(roads[1], 64).m_terrainComp!;
        RoadTerrainModifier.ApplyRoadTerrainMods(roads[0], RoadSpatialGrid.GetRoadPointsInZone(roads[0]));
        Assert.True(RoadTerrainModifier.CarriesCurrentRoads(written));
        Assert.False(RoadTerrainModifier.CarriesCurrentRoads(unwritten));
        int saves = written.SaveCount;
        // Dug 2 m into the road, smoothed and its paving hoed off.
        List<int> road = Enumerable.Range(0, written.m_modifiedHeight.Length).Where(i => written.m_modifiedHeight[i]).ToList();
        Assert.NotEmpty(road);
        foreach (int i in road) { written.m_levelDelta[i] -= 2f; written.m_smoothDelta[i] = 0.5f; }
        for (int i = 0; i < written.m_paintMask.Length; i++) written.m_paintMask[i] = new Color(1f, 0f, 0f, 0f);
        float[] dug = (float[])written.m_levelDelta.Clone();
        Island eastLand = ManualRoads.Islands(staged).Single(i => i.Center.x > 0f);
        var loaded = eastLand.Zones().Select(zone => scope.RegisterHeightmap(zone, 64, withCompiler: false)).ToList();

        StagedIslands.Tick(Array.Empty<(float x, float z)>());
        ((IAsyncResult)StagedIslands.Running!.Work).AsyncWaitHandle.WaitOne();
        StagedIslands.Tick(Array.Empty<(float x, float z)>());

        Assert.NotEmpty(Points(east: true));
        Assert.Equal(dug, written.m_levelDelta);
        Assert.All(road, i => Assert.Equal(0.5f, written.m_smoothDelta[i]));
        Assert.All(written.m_paintMask, paint => Assert.Equal(new Color(1f, 0f, 0f, 0f), paint));
        Assert.Equal(saves, written.SaveCount);
        Assert.True(RoadTerrainModifier.CarriesCurrentRoads(unwritten));
        Assert.Contains(true, unwritten.m_modifiedHeight);
        // Every loaded zone the island's roads reach carries them.
        var owed = loaded.Where(hm => RoadSpatialGrid.GetRoadPointsInZone(ZoneSystem.GetZone(hm.transform.position)).Count > 0).ToList();
        Assert.NotEmpty(owed);
        Assert.All(owed, hm => Assert.True(hm.m_terrainComp != null && RoadTerrainModifier.CarriesCurrentRoads(hm.m_terrainComp)));
    }

    /// <summary>A staged queue saved with an island waiting, the world unloaded and loaded again: the queue's run is
    /// prepared again from the record (whatever the flag) and the island built on the loaded network, which it
    /// reads as another island's work, so the network is the one a first load building every island first makes (every point
    /// field but which append brought it, the starts, the laid roads); the zones the record saved as explored, and those
    /// explored while its run is prepared again, stay explored in every save after.</summary>
    [Fact]
    public void AStagedQueueSavedAndLoadedAgainResumesAndFinishesAsTheNetworkBuiltAllFirst()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), east = Points(east: true, addition: false);
        string[] westStarts = Starts(east: false), eastStarts = Starts(east: true);
        int westLaid = Laid(east: false), eastLaid = Laid(east: true);
        Assert.NotEmpty(east);

        RoadNetworkGenerator.Reset();
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        RoadLifecycleManager.OnPrepareSave();
        StagedQueueRecord first = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
        Assert.Single(first.Islands);
        // The other place of the two failed before the save (StagedIslands.Failed): it stays failed once resumed.
        int failed = 3 - first.Islands[0].Number;
        // A zone explored before the save, saved with the queue as explored.
        Vector2s whileSaved = new(0, 20), whilePrepared = new(0, 21);
        ZoneSystem.instance!.m_generatedZones.Add(whileSaved);
        byte[] saved = new StagedQueueRecord(first.NetworkVersion, first.Rules, first.ChosenCount, first.Islands, new List<int> { failed },
            first.Explored.Append(whileSaved).ToList()).Serialize();
        RoadNetworkPersistence.SaveStagedQueue(saved);

        // The world unloaded and loaded again.
        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        long arrivalsRevision = RoadNetworkGenerator.ReachedLocationsRevision;
        Assert.Empty(Points(east: true));

        int seals = LocationLevelling.SealCount;
        LocationLevelling.MissesAfterSealing = 3;
        StagedIslands.Resume();
        Assert.True(StagedIslands.Holds);
        Assert.False(ManualRoads.Admits);
        // And one explored while its run is prepared again, saved before that preparation ends.
        ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(whilePrepared);
        ZoneSystem.instance!.m_generatedZones.Add(whilePrepared);
        RoadLifecycleManager.OnPrepareSave();
        Assert.Contains(whilePrepared, StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!.Explored);
        while (!StagedIslands.Status.StartsWith("Staged generation: 1 of the 2", StringComparison.Ordinal)) StagedIslands.Tick(Array.Empty<(float x, float z)>());
        // The preparation reset what the session before read (LocationLevelling.Prepared, as a seal would): a reload in the same
        // process reads no arrival level or miss of it; nothing was sealed for the game meanwhile.
        Assert.Equal(seals + 1, LocationLevelling.SealCount);
        Assert.Equal(0, LocationLevelling.MissesAfterSealing);
        Assert.False(LocationLevelling.Sealed);
        Assert.Contains(", 1 failed;", StagedIslands.Status);
        // Keeping the loaded network apart took no saved arrival: a kept arrivals record would be written back as read.
        Assert.Equal(arrivalsRevision, RoadNetworkGenerator.ReachedLocationsRevision);
        RoadLifecycleManager.OnPrepareSave();
        StagedQueueRecord running = StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!;
        Assert.Equal(new[] { failed }, running.Failed);
        Assert.Contains(whileSaved, running.Explored);
        Assert.Contains(whilePrepared, running.Explored);
        while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        Assert.Single(log, l => l.Contains("Staged generation resumes: 1 of the 2 chosen island(s) wait"));
        Assert.Equal(west, Points(east: false));
        Assert.Equal(east, Points(east: true, addition: false));
        Assert.Equal(westStarts, Starts(east: false));
        Assert.Equal(eastStarts, Starts(east: true));
        Assert.Equal(westLaid, Laid(east: false));
        Assert.Equal(eastLaid, Laid(east: true));
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(Array.Empty<byte>(), RoadNetworkPersistence.LoadStagedQueue());
    }

    /// <summary>Three bridges on the west island's land, in the network's record: what later roads keep clear of holds each
    /// one's solved deck (RoadNetworkGenerator.LaidStructures).</summary>
    private static void AddWestBridges()
    {
        foreach (float z in new[] { -300f, -250f, 300f })
        {
            Vector2 from = new(-1900f, z), to = new(-1876f, z);
            RoadNetworkGenerator.CrossingRegistry.Add(new RoadCrossing
                { Kind = CrossingKind.Bridge, FromBank = from, ToBank = to, Center = (from + to) * 0.5f, Width = 24f });
        }
    }

    /// <summary>A saved queue's run is prepared again while the game plays (RoadNetworkGenerator.KeepLoadedNetworkApart), so the
    /// loaded network is only tagged as another island's: at no step is a deck later roads keep clear of missing or measured
    /// again, nor are the structure plans made again, and an island's worker sees none of it afterwards.</summary>
    [Fact]
    public void AResumedQueueTagsTheLoadedNetworkAndMakesNoneOfItAgain()
    {
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        AddWestBridges();
        RoadLifecycleManager.OnPrepareSave();
        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.Equal(3, RoadNetworkGenerator.LaidStructures().Count);
        Assert.Equal(3, CrossIslandReads.On(1, () => RoadNetworkGenerator.LaidStructures().Count));
        Assert.True(StructurePlans.PlannedZoneCount > 0);
        int plans = StructurePlans.Builds, laid = RoadSpatialGrid.ReadLaidRoads().Count;
        BridgeStructures.UnderDeck?[] decks = LaidUnders();

        RoadPreparation.CheckpointsPerTickForTests = 1;
        try
        {
            StagedIslands.Resume();
            while (CrossIslandReads.On(1, () => RoadNetworkGenerator.LaidStructures().Count) > 0)
            {
                StagedIslands.Tick(Array.Empty<(float x, float z)>());
                Assert.True(StagedIslands.Holds);
                Assert.Equal(3, RoadNetworkGenerator.LaidStructures().Count);
            }
        }
        finally { RoadPreparation.CheckpointsPerTickForTests = int.MaxValue; }
        Assert.Equal(decks, LaidUnders());
        Assert.True(StructurePlans.PlannedZoneCount > 0);
        Assert.Equal(plans, StructurePlans.Builds);
        Assert.Equal(laid, RoadSpatialGrid.ReadLaidRoads().Count);
        Assert.All(RoadSpatialGrid.SnapshotAllRoadPoints(), p => Assert.Equal(CrossIslandReads.Kept, p.island));
        Assert.Empty(CrossIslandReads.On(1, () => RoadSpatialGrid.SnapshotAllRoadPoints()));

        // The decks as measured, by reference: one measured again is another object.
        static BridgeStructures.UnderDeck?[] LaidUnders() => RoadNetworkGenerator.LaidUndersForTests();
    }

    /// <summary>An island set built again measures the kept network's decks one a step (RoadNetworkGenerator.KeepNetworkOff,
    /// KeepClearOfViaductsSteps), so the frame budget of its preparation holds between them.</summary>
    [Fact]
    public void AnIslandSetBuiltAgainMeasuresOneKeptDeckAStep()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        AddWestBridges();
        RoadPreparation.CheckpointsPerTickForTests = 1;
        int most = 0;
        try
        {
            Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
            int had = RoadNetworkGenerator.LaidStructures().Count;
            while (RoadLifecycleManager.Progress.Phase == "Preparing")
            {
                RoadLifecycleManager.Tick();
                int now = RoadNetworkGenerator.LaidStructures().Count;
                most = Math.Max(most, now - had);
                had = now;
            }
            Assert.Equal(3, had);
        }
        finally { RoadPreparation.CheckpointsPerTickForTests = int.MaxValue; }
        Assert.Equal(1, most);
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
    }

    /// <summary>A dedicated server with Roads.StagedGeneration Off (its default), through the load's own decision
    /// (RoadLifecycleManager's load): a new world's first load stages nothing (every island built before play, no queue, no
    /// record, the network a first load building every island first makes, byte for byte), while a world saved with an island
    /// left in its staged queue (here by a server that had the flag on) finishes it in the background on load all the same,
    /// straight into play, to the network built all first; the record is cleared at the next save.</summary>
    [Fact]
    public void ADedicatedServerFinishesASavedQueueWhateverTheFlagAndItsFirstLoadWithTheFlagOffStagesNothing()
    {
        ZNet.instance.Dedicated = true;
        Assert.Equal(ProceduralRoadsPlugin.Toggle.Off, ProceduralRoadsPlugin.StagedGeneration.Value);
        ZoneSystem.instance!.LocationsGenerated = true;
        RoadLifecycleManager.OnWorldDataLoaded();
        Assert.True(RoadLifecycleManager.IsGenerating);
        Assert.Equal(RoadPlayNow.None, RoadLifecycleManager.Progress.PlayNow);
        RoadLifecycleManager.RunToEndForTests();
        Assert.False(StagedIslands.Holds);
        Assert.False(RoadLifecycleManager.WaitingToPlay);
        string[] west = Points(east: false), east = Points(east: true), eastBuilt = Points(east: true, addition: false);
        Assert.NotEmpty(east);
        RoadLifecycleManager.OnPrepareSave();
        Assert.Empty(RoadNetworkPersistence.LoadStagedQueue() ?? Array.Empty<byte>());
        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig() with { StagedGeneration = false });
        Assert.Equal(west, Points(east: false));
        Assert.Equal(east, Points(east: true));

        RoadNetworkGenerator.Reset();
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.True(StagedIslands.Holds);
        RoadLifecycleManager.CancelAndDrain();
        RoadLifecycleManager.OnPrepareSave();
        Assert.Single(StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!.Islands);

        // The world unloaded and loaded again on the server, the flag still Off.
        RoadNetworkGenerator.Reset();
        RoadLifecycleManager.OnWorldDataLoaded();
        Assert.True(RoadLifecycleManager.HasNetwork);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.True(StagedIslands.Holds);
        Assert.Empty(Points(east: true));
        while (StagedIslands.Holds) { RoadLifecycleManager.Tick(); StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        Assert.Single(log, l => l.Contains("Staged generation resumes: 1 of the 2 chosen island(s) wait"));
        Assert.Equal(west, Points(east: false));
        Assert.Equal(eastBuilt, Points(east: true, addition: false));
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(Array.Empty<byte>(), RoadNetworkPersistence.LoadStagedQueue());
    }

    /// <summary>A hosted world quit while the host waits to play (its starting area built, an island left for later) and loaded
    /// again resumes its queue straight into play: no Play now, nothing held, no join refused (its first
    /// network is published); the island left is built in the background, to the network built all first.</summary>
    [Fact]
    public void AHostedWorldQuitWhileTheHostWaitsResumesStraightIntoPlayOnReload()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), east = Points(east: true, addition: false);
        RoadNetworkGenerator.Reset();
        Assert.False(ZNet.instance.IsDedicated());
        var log = scope.CaptureLog();
        RoadRules rules = RoadRules.FromConfig() with { StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(rules, NetworkCutoff.Next.Nothing, hosted: true)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.True(RoadLifecycleManager.WaitingToPlay);
        // The quit: the wait ends with the world, and the quit's save writes the queue.
        RoadLifecycleManager.CancelAndDrain();
        RoadLifecycleManager.OnPrepareSave();
        Assert.Single(StagedQueueRecord.Read(RoadNetworkPersistence.LoadStagedQueue())!.Islands);

        // The world loaded again by the host, through the load's own decision.
        RoadNetworkGenerator.Reset();
        ZoneSystem.instance!.LocationsGenerated = true;
        RoadLifecycleManager.OnWorldDataLoaded();
        Assert.True(RoadLifecycleManager.HasNetwork);
        Assert.True(StagedIslands.Holds);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(RoadLifecycleManager.WaitingToPlay);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.Equal(RoadPlayNow.None, RoadLifecycleManager.Progress.PlayNow);
        Assert.Null(JoinHold.Reason);
        while (StagedIslands.Holds) { RoadLifecycleManager.Tick(); StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        Assert.False(RoadLifecycleManager.WaitingToPlay);
        Assert.Single(log, l => l.Contains("Staged generation resumes: 1 of the 2 chosen island(s) wait"));
        Assert.Equal(west, Points(east: false));
        Assert.Equal(east, Points(east: true, addition: false));
    }

    /// <summary>The zone of the first east road point that holds neither east destination: one an east road crosses.</summary>
    private static Vector2s AnEastRoadZone()
    {
        var destinations = new[] { ZoneSystem.GetZone(new Vector3(1750f, 0f, 0f)), ZoneSystem.GetZone(new Vector3(1950f, 0f, 150f)) };
        return RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => p.p.x > 0).Select(p => ZoneSystem.GetZone(new Vector3(p.p.x, 0f, p.p.y)))
            .Where(z => !destinations.Contains(z)).OrderBy(z => z.x).ThenBy(z => z.y).First();
    }

    /// <summary>East road points in <paramref name="zone"/>.</summary>
    private static int EastPointsIn(Vector2s zone) => RoadSpatialGrid.SnapshotAllRoadPoints()
        .Count(p => p.p.x > 0 && ZoneSystem.GetZone(new Vector3(p.p.x, 0f, p.p.y)) == zone);

    /// <summary>A zone players generate on an island while it waits (its spawn's seam, StagedIslands.BeforeZoneRead)
    /// is explored land: the island is built round it when its turn comes, and the zone is left alone once it is built.</summary>
    [Fact]
    public void AStagedIslandWithAZoneExploredWhileItWaitedIsBuiltRoundIt()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        Vector2s explored = AnEastRoadZone();
        Assert.True(EastPointsIn(explored) > 0);

        RoadNetworkGenerator.Reset();
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(explored);
        ZoneSystem.instance!.m_generatedZones.Add(explored);
        Assert.False(NetworkCutoff.Excludes(explored));

        while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        Assert.Single(log, l => l.Contains(" published: road network "));
        Assert.NotEmpty(Points(east: true));
        Assert.Equal(0, EastPointsIn(explored));
        Assert.True(NetworkCutoff.Excludes(explored));
        Assert.False(NetworkCutoff.AvoidsAny);
    }

    /// <summary>A zone explored in the reach of the island being built, no road of it stored yet: the game goes on at once, nothing of the
    /// island published, and the same build goes on round that zone, published once.</summary>
    [Fact]
    public void AnIslandBeingBuiltGoesOnRoundAZoneExploredMeanwhile()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        Vector2s explored = AnEastRoadZone();

        RoadNetworkGenerator.Reset();
        var log = scope.CaptureLog();
        RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        using var go = new System.Threading.ManualResetEventSlim();
        StagedIslands.BeforeLaterBuildForTests = go.Wait;
        try
        {
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            StagedIslands.Attempt building = StagedIslands.Running!;
            Explore(explored);
            Assert.Same(building, StagedIslands.Running);
            Assert.True(StagedIslands.Publishes(building));
            Assert.Empty(Points(east: true));
        }
        finally { go.Set(); StagedIslands.BeforeLaterBuildForTests = null; }

        while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        Assert.Single(log, l => l.Contains(" published: road network "));
        Assert.NotEmpty(Points(east: true));
        Assert.Equal(0, EastPointsIn(explored));
        Assert.True(NetworkCutoff.Excludes(explored));
    }

    /// <summary>The east island with <paramref name="more"/> destinations more, a staged first load done, and its build in the background
    /// run to the end, a frame with <paramref name="players"/> in the world (none unless said) and <paramref name="each"/> after it, with <paramref name="at"/> called on the test's thread each time one of its checkpoints is in place, the island
    /// held there meanwhile. How often its build was started, and the log.</summary>
    private (int starts, List<string> log) EastBuiltExploring((float x, float z)[] more, Action<int> at, (float x, float z)[]? players = null, Action? each = null)
    {
        foreach (var (x, z) in more)
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_position = new Vector3(x, 45f, z),
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>("WoodVillage1"), m_exteriorRadius = 12 },
            });
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        CheckpointStore.Root = root;
        var log = scope.CaptureLog();
        using var reached = new System.Threading.SemaphoreSlim(0);
        using var go = new System.Threading.SemaphoreSlim(0);
        int number = 0;
        bool over = false;
        try
        {
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
            RoadLifecycleManager.RunToEndForTests();
            CheckpointStore.StepForTests = (step, kept) =>
            {
                if (step != "replaced" || System.Threading.Volatile.Read(ref over)) return;
                number = kept.Number;
                reached.Release();
                go.Wait();
            };
            Hang.Until(() => !StagedIslands.Holds, "the queue did not end", () =>
            {
                StagedIslands.Tick(players ?? Array.Empty<(float x, float z)>());
                if (reached.Wait(1)) { at(number); go.Release(); }
                each?.Invoke();
            });
        }
        finally
        {
            System.Threading.Volatile.Write(ref over, true);
            go.Release(100);
            StagedIslands.End();
            CheckpointStore.StepForTests = null;
            CheckpointStore.Root = null;
            try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
        }
        return (log.Count(l => l.Contains("Staged island 2 ") && l.Contains(" started in the background")), log);
    }

    private static readonly (float x, float z)[] FiveMoreEast = { (1500f, -250f), (1500f, 250f), (2100f, -250f), (2100f, 250f), (1800f, 300f) };

    /// <summary>A zone the game generates now, its spawn's seam first.</summary>
    private static void Explore(Vector2s zone)
    {
        ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(zone);
        ZoneSystem.instance!.m_generatedZones.Add(zone);
    }

    /// <summary>A player exploring along the shore of an island being built, three new zones at each of its checkpoints, none where a
    /// road of it runs: its build goes on, started once, and every one of those zones is left alone.</summary>
    [Fact]
    public void ZonesExploredWhereNoRoadOfTheIslandBeingBuiltRunsDoNotStartItAgain()
    {
        var shore = new Queue<Vector2s>(Enumerable.Range(21, 14).Select(x => new Vector2s(x, -6)));
        var explored = new List<Vector2s>();
        var (starts, _) = EastBuiltExploring(FiveMoreEast, _ =>
        {
            for (int i = 0; i < 3 && shore.Count > 0; i++) { explored.Add(shore.Dequeue()); Explore(explored[explored.Count - 1]); }
        });
        Assert.True(explored.Count >= 9, $"{explored.Count} zones explored");
        Assert.Equal(1, starts);
        Assert.NotEmpty(Points(east: true));
        Assert.All(explored, z => Assert.Equal(0, EastPointsIn(z)));
        Assert.All(explored, z => Assert.True(NetworkCutoff.Excludes(z)));
    }

    /// <summary>A zone explored where the last road of the island being built runs, then, one after another, each zone its roads run
    /// through further on, a player walking along them: the island goes back once, to the checkpoint before that road, waits while the player
    /// goes on, and is built on from there round all of them, its roads before kept as they were.</summary>
    [Fact]
    public void AZoneExploredWhereARoadOfTheIslandBeingBuiltRunsSendsItBackOnceToTheCheckpointBeforeThatRoad()
    {
        const int Checkpoint = 4;
        var destinations = FiveMoreEast.Concat(new[] { (1750f, 0f), (1950f, 150f) }).Select(d => ZoneSystem.GetZone(new Vector3(d.Item1, 0f, d.Item2))).ToHashSet();
        HashSet<Vector2s> before = new();
        var walk = new Queue<Vector2s>();
        var explored = new List<Vector2s>();
        string[] kept = Array.Empty<string>();
        string[] Hidden() => CrossIslandReads.On(2, () => RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => p.p.x > 0)
            .Select(p => FormattableString.Invariant($"{p.p.x} {p.p.y}")).Distinct().ToArray());
        float settles = StagedIslands.SettlesAfter;
        StagedIslands.SettlesAfter = float.MaxValue;
        StagedIslands.Attempt? first = null;
        int frames = 0;
        try
        {
            var (starts, log) = EastBuiltExploring(FiveMoreEast, number =>
            {
                first ??= StagedIslands.Running;
                if (!ReferenceEquals(first, StagedIslands.Running)) return;
                if (number == Checkpoint - 1) { before = first!.Zones().ToHashSet(); kept = Hidden(); }
                if (number != Checkpoint) return;
                foreach (Vector2s zone in first!.Zones().Where(z => !before.Contains(z) && !destinations.Contains(z))) walk.Enqueue(zone);
                Assert.True(walk.Count > 1, $"{walk.Count} zone(s) of the last road alone");
                explored.Add(walk.Dequeue());
                Explore(explored[0]);
                Assert.True(first.Stop.IsCancellationRequested);
            }, players: new[] { (-1800f, 0f) }, each: () =>
            {
                if (explored.Count == 0 || StagedIslands.Running != null) return;
                if (walk.Count > 0) { explored.Add(walk.Dequeue()); Explore(explored[explored.Count - 1]); }
                else if (++frames == 20) StagedIslands.SettlesAfter = 0f;
            });
            Assert.Equal(2, starts);
            Assert.Single(log, l => l.Contains($"Staged island 2 goes back to its checkpoint {Checkpoint - 1}"));
            Assert.Single(log, l => l.Contains($"Staged island 2 builds on from its checkpoint {Checkpoint - 1}"));
            Assert.All(explored, z => Assert.Equal(0, EastPointsIn(z)));
            Assert.All(explored, z => Assert.True(NetworkCutoff.Excludes(z)));
            Assert.NotEmpty(kept);
            Assert.Subset(RoadSpatialGrid.SnapshotAllRoadPoints().Select(p => FormattableString.Invariant($"{p.p.x} {p.p.y}")).ToHashSet(), kept.ToHashSet());
        }
        finally { StagedIslands.SettlesAfter = settles; }
    }

    /// <summary>A hosted first load (staged whatever the flag) offers Play now from its start, disabled
    /// while its starting area is built (the islands it shows tagged as such), and holds the world with no gap from the run's
    /// frames to the host's wait: the run publishes and applies the starting area, then the host waits (respawn, zone streaming and
    /// joins held, the panel's snapshot "Waiting" with every chosen island counted and no estimate yet) while the queue builds
    /// the island left for later with nobody in the world and no input. A zone explored under that island moves no count. A click for another run is refused; Play now lets the
    /// host in once (a second click does nothing), joins open, and the queue goes on and finishes behind it.</summary>
    [Fact]
    public void AHostedFirstLoadHoldsTheHostUntilPlayNowWhileTheQueueBuildsAndLetsItInOnce()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        Vector2s explored = AnEastRoadZone();
        RoadNetworkGenerator.Reset();
        var log = scope.CaptureLog();
        RoadRules rules = RoadRules.FromConfig() with { StagedGeneration = false, StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(rules, NetworkCutoff.Next.Nothing, hosted: true)));
        long run = RoadLifecycleManager.Progress.RunId;
        Hang.Until(() => !RoadLifecycleManager.IsGenerating, "the run did not end", () =>
        {
            Assert.True(RoadLifecycleManager.HoldsTheWorld);
            Assert.Equal(RoadPlayNow.Preparing, RoadLifecycleManager.Progress.PlayNow);
            Assert.False(RoadGenerationPanel.PlayEnabled(RoadLifecycleManager.Progress));
            Assert.False(RoadLifecycleManager.PlayNow(run));
            RoadLifecycleManager.Tick();
        });
        // No frame between the run's end and the wait: the same tick that ended the run holds the world for the host.
        Assert.True(RoadLifecycleManager.WaitingToPlay);
        Assert.True(RoadLifecycleManager.HoldsTheWorld);
        Assert.False(RoadLifecycleManager.IsGenerating);
        var waiting = RoadLifecycleManager.Progress;
        Assert.Equal(("Waiting", RoadPlayNow.Ready, run), (waiting.Phase, waiting.PlayNow, waiting.RunId));
        Assert.Equal((1, 2, 1, 0), (waiting.Completed, waiting.Total, waiting.Left, waiting.Failed));
        Assert.True(RoadGenerationPanel.PlayEnabled(waiting));
        Assert.True(RoadGenerationPanel.CancelShown(waiting));
        Assert.Equal(((.08f, .48f), (.52f, .92f)), RoadGenerationPanel.Footer(RoadGenerationPanel.CancelShown(waiting), RoadGenerationPanel.PlayShown(waiting)));
        // The starting area's rows go on with the wait, tagged: the run's last rows, its islands finished.
        int[] startingArea = RoadGenerationPanel.ShownRows(waiting).Select(r => r.Island).ToArray();
        Assert.NotEmpty(startingArea);
        Assert.All(RoadGenerationPanel.ShownRows(waiting), r => Assert.Equal("Finished", r.Stage));
        Assert.True(RoadGenerationPanel.StartingRows(waiting));
        Assert.Equal("Starting area ready: 1 of 2 islands built, 1 left; the host has not entered the world yet", JoinHold.Reason);
        Assert.Single(log, l => l.Contains("Starting area ready: Play now enters the world; 1 island(s)"));
        Assert.NotEmpty(Points(east: false));
        Assert.Empty(Points(east: true));

        // The queue starts without the host in the world or any input.
        Hang.Until(() => StagedIslands.Running != null, "the queue started no island", Frame);
        // A zone explored under it (a ghost zone, as a save's or another reader's): it goes on, or goes back, counted once.
        Explore(explored);
        // The lifecycle's frames alone (the queue not ticked): the snapshot republished.
        var before = RoadLifecycleManager.Progress;
        Hang.Until(() => !ReferenceEquals(before, RoadLifecycleManager.Progress), "the wait's snapshot was not republished", RoadLifecycleManager.Tick);
        Assert.Equal((1, 2, 1), (RoadLifecycleManager.Progress.Completed, RoadLifecycleManager.Progress.Total, RoadLifecycleManager.Progress.Left));
        Assert.True(RoadLifecycleManager.WaitingToPlay);
        Assert.NotSame(waiting, RoadLifecycleManager.Progress);
        Assert.Equal(startingArea, RoadGenerationPanel.ShownRows(RoadLifecycleManager.Progress).Where(r => !r.Background).Select(r => r.Island));

        Assert.False(RoadLifecycleManager.PlayNow(run + 1));
        Assert.True(RoadLifecycleManager.WaitingToPlay);
        Assert.True(RoadLifecycleManager.PlayNow(run));
        Assert.False(RoadLifecycleManager.PlayNow(run));
        Assert.False(RoadLifecycleManager.WaitingToPlay);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.Null(JoinHold.Reason);
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Single(log, l => l.Contains("Play now: the host enters the world"));
        Assert.True(StagedIslands.Holds);

        while (StagedIslands.Holds) { RoadLifecycleManager.Tick(); StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        Assert.NotEmpty(Points(east: true));
        Assert.DoesNotContain(log, l => l.Contains("background queue ended; the host enters"));
    }

    /// <summary>A host left waiting enters once the queue ends (doing nothing finishes the whole world), with the
    /// network a first load building every island first makes; a click racing the last publish (the queue already empty, the
    /// wait not yet ended) lets the host in instead, and either way the wait ends once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHostLeftWaitingEntersOnceTheQueueEndsWithTheNetworkBuiltAllFirst(bool clickAtTheLastPublish)
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), east = Points(east: true, addition: false);
        RoadNetworkGenerator.Reset();
        var log = scope.CaptureLog();
        RoadRules rules = RoadRules.FromConfig() with { StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(rules, NetworkCutoff.Next.Nothing, hosted: true)));
        long run = RoadLifecycleManager.Progress.RunId;
        RoadLifecycleManager.RunToEndForTests();
        Assert.True(RoadLifecycleManager.WaitingToPlay);
        while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
        // The queue is empty; the lifecycle's next frame ends the wait.
        Assert.True(RoadLifecycleManager.HoldsTheWorld);
        if (clickAtTheLastPublish) Assert.True(RoadLifecycleManager.PlayNow(run));
        RoadLifecycleManager.Tick();
        RoadLifecycleManager.Tick();
        Assert.False(RoadLifecycleManager.WaitingToPlay);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.False(RoadLifecycleManager.PlayNow(run));
        Assert.Equal(1, log.Count(l => l.Contains("Play now: the host enters the world") || l.Contains("background queue ended; the host enters")));
        Assert.Equal(west, Points(east: false));
        Assert.Equal(east, Points(east: true, addition: false));
    }

    /// <summary>The wait ends with the world: the quit (RoadLifecycleManager.CancelAndDrain) and the world's unload let the hold go
    /// with nothing to enter and no click taken after; the quit's save still writes the queue's record (TheQuitStopsTheQueue...).</summary>
    [Fact]
    public void TheQuitEndsTheHostsWaitAndNoClickIsTakenAfter()
    {
        RoadRules rules = RoadRules.FromConfig() with { StagedFirstLoadRadius = 500f };
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(rules, NetworkCutoff.Next.Nothing, hosted: true)));
        long run = RoadLifecycleManager.Progress.RunId;
        RoadLifecycleManager.RunToEndForTests();
        Assert.True(RoadLifecycleManager.WaitingToPlay);
        RoadLifecycleManager.CancelAndDrain();
        Assert.False(RoadLifecycleManager.WaitingToPlay);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.False(RoadLifecycleManager.PlayNow(run));
        Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(run));
    }

    /// <summary>Return to menu while waiting for Play now (RoadLifecycleManager.ReturnToMenuFromWaiting): keeps the already
    /// published starting-area roads without resetting data, stops running background islands over frames via StagedLogout, and
    /// dispatches logout once they stop; refused before waiting, for a stale RunId, while MenuTransitionBlocked, or once a
    /// logout is already pending.</summary>
    [Fact]
    public void ReturnToMenuFromWaitingStopsBackgroundIslandsAndKeepsTheStartingArea()
    {
        DevBuild.IslandWorkers = 8;
        Func<long?> memory = GenerationMemory.AvailableBytes;
        GenerationMemory.AvailableBytes = () => null;
        using var eastHeld = new System.Threading.ManualResetEventSlim();
        using var ends = new System.Threading.ManualResetEventSlim();
        RoadNetworkGenerator.IslandBuildsForTests = (number, background) =>
        {
            if (!background) return;
            eastHeld.Set();
            HoldUntilStopped(number, ends);
        };
        int menus = 0;
        string[]? pointsAtLogout = null;
        bool inMemoryAtLogout = false;
        RoadLifecycleManager.ReturnToMenuForTests = () =>
        {
            menus++;
            inMemoryAtLogout = RoadNetworkGenerator.NetworkInMemory;
            pointsAtLogout = Points(east: false);
        };
        try
        {
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: true)));
            long runId = RoadLifecycleManager.Progress.RunId;
            // Refused before the starting area finishes (still generating).
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));

            Hang.Until(() => RoadLifecycleManager.WaitingToPlay && eastHeld.IsSet, "the host was not left waiting beside a building island", Frame);
            Assert.True(RoadLifecycleManager.WaitingToPlay);
            string[] startingBefore = Points(east: false);
            int versionBefore = RoadSpatialGrid.RoadNetworkVersion;
            Assert.NotEmpty(startingBefore);
            Assert.True(RoadNetworkGenerator.NetworkInMemory);

            // Stale run id and blocked menu transition are refused without stopping or logging out.
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId + 1));
            RoadLifecycleManager.MenuTransitionBlockedForTests = () => true;
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            RoadLifecycleManager.MenuTransitionBlockedForTests = null;
            Assert.False(StagedLogout.Waiting);
            Assert.Equal(0, menus);

            // Valid click stops background islands over frames via StagedLogout and keeps the published starting area.
            Assert.True(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            // It returned with the island told and not ended (held until ends).
            Assert.Equal(1, StagedIslands.StillStopping);
            Assert.True(StagedLogout.Waiting);
            Assert.True(RoadLifecycleManager.WaitingToPlay);
            Assert.True(RoadLifecycleManager.WaitingLeaving);
            Assert.Equal(0, menus);
            Assert.True(RoadNetworkGenerator.NetworkInMemory);
            Assert.Equal(startingBefore, Points(east: false));
            Assert.Equal(versionBefore, RoadSpatialGrid.RoadNetworkVersion);

            // While StagedLogout waits, both PlayNow and a second ReturnToMenuFromWaiting are refused.
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            Assert.False(RoadLifecycleManager.PlayNow(runId));

            for (int frame = 0; frame < 20; frame++) LeavingFrame();
            Assert.Equal(0, menus);
            ends.Set();
            Hang.Until(() => !StagedLogout.Waiting, "the logout did not go on once the work had stopped", LeavingFrame);
            Assert.Equal(1, menus);
            Assert.Equal(0, StagedIslands.StillStopping);
            Assert.True(inMemoryAtLogout);
            Assert.Equal(startingBefore, pointsAtLogout);
            Assert.Equal(versionBefore, RoadSpatialGrid.RoadNetworkVersion);
            // World stays held and clicks stay refused until shutdown drains the wait.
            Assert.True(RoadLifecycleManager.WaitingToPlay);
            Assert.False(RoadLifecycleManager.PlayNow(runId));
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));

            RoadLifecycleManager.CancelAndDrain();
            Assert.False(RoadLifecycleManager.WaitingToPlay);
            Assert.False(RoadLifecycleManager.HoldsTheWorld);
        }
        finally
        {
            ends.Set();
            RoadNetworkGenerator.IslandBuildsForTests = null;
            RoadLifecycleManager.ReturnToMenuForTests = null;
            RoadLifecycleManager.MenuTransitionBlockedForTests = null;
            RoadLifecycleManager.CancelAndDrain();
            GenerationMemory.AvailableBytes = memory;
        }
    }

    /// <summary>Return to menu while waiting when no background island is currently running: stops the queue from starting
    /// more work, dispatches logout immediately, keeps the starting-area roads, and refuses further clicks.</summary>
    [Fact]
    public void ReturnToMenuFromWaitingWithNoRunningBackgroundIslandLogsOutImmediatelyAndKeepsTheStartingArea()
    {
        int menus = 0;
        RoadLifecycleManager.ReturnToMenuForTests = () => menus++;
        try
        {
            RoadRules rules = RoadRules.FromConfig() with { StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(rules, NetworkCutoff.Next.Nothing, hosted: true)));
            long runId = RoadLifecycleManager.Progress.RunId;
            RoadLifecycleManager.RunToEndForTests();
            Assert.True(RoadLifecycleManager.WaitingToPlay);
            Assert.Equal(0, StagedIslands.StillStopping);
            string[] startingBefore = Points(east: false);
            Assert.NotEmpty(startingBefore);

            Assert.True(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            Assert.False(StagedLogout.Waiting);
            Assert.Equal(1, menus);
            Assert.True(RoadNetworkGenerator.NetworkInMemory);
            Assert.Equal(startingBefore, Points(east: false));
            Assert.False(RoadLifecycleManager.PlayNow(runId));
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            // Queue is stopped: ticking it starts no background island.
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Assert.Empty(StagedIslands.Building);
        }
        finally
        {
            RoadLifecycleManager.ReturnToMenuForTests = null;
            RoadLifecycleManager.CancelAndDrain();
        }
    }

    /// <summary>When Return to menu from the waiting screen is blocked after background islands stop, cannot start logout, or
    /// throws, Play now stays permanently disabled (StagedIslands has already stopped) while only Return to menu re-enables so
    /// the host can retry leaving.</summary>
    [Fact]
    public void ReturnToMenuFromWaitingRetriesOnlyMenuWhenBlockedNullOrThrowing()
    {
        bool blocked = false;
        int menus = 0;
        RoadLifecycleManager.MenuTransitionBlockedForTests = () => blocked;
        try
        {
            RoadRules rules = RoadRules.FromConfig() with { StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(rules, NetworkCutoff.Next.Nothing, hosted: true)));
            long runId = RoadLifecycleManager.Progress.RunId;
            RoadLifecycleManager.RunToEndForTests();
            Assert.True(RoadLifecycleManager.WaitingToPlay);

            // 1. Silent no-op (no logout handler): enters retry-only state; Play now stays disabled, Return to menu re-enables.
            RoadLifecycleManager.ReturnToMenuForTests = null;
            Assert.True(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            Assert.True(RoadLifecycleManager.WaitingLeaving);
            Assert.False(RoadLifecycleManager.WaitingLeavingInProgress);
            Assert.False(RoadLifecycleManager.PlayNow(runId));
            Assert.True(RoadGenerationPanel.CancelEnabled(RoadLifecycleManager.Progress, logoutWaiting: RoadLifecycleManager.WaitingLeavingInProgress));
            Assert.Equal("Return to menu", RoadGenerationPanel.CancelLabel(RoadLifecycleManager.Progress, logoutWaiting: RoadLifecycleManager.WaitingLeavingInProgress));

            // 2. Throwing logout: stays in retry-only state; Play now still refused.
            RoadLifecycleManager.ReturnToMenuForTests = () => throw new InvalidOperationException("logout failed");
            Assert.True(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            Assert.True(RoadLifecycleManager.WaitingLeaving);
            Assert.False(RoadLifecycleManager.WaitingLeavingInProgress);
            Assert.False(RoadLifecycleManager.PlayNow(runId));

            // 3. Blocked during retry: refused while blocked, succeeds once cleared.
            blocked = true;
            RoadLifecycleManager.ReturnToMenuForTests = () => menus++;
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            Assert.Equal(0, menus);
            blocked = false;
            Assert.True(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
            Assert.Equal(1, menus);
            Assert.True(RoadLifecycleManager.WaitingLeaving);
            Assert.True(RoadLifecycleManager.WaitingLeavingInProgress);
            Assert.Equal("Returning to menu…", RoadGenerationPanel.CancelLabel(RoadLifecycleManager.Progress, logoutWaiting: RoadLifecycleManager.WaitingLeavingInProgress));
            Assert.False(RoadLifecycleManager.PlayNow(runId));
            Assert.False(RoadLifecycleManager.ReturnToMenuFromWaiting(runId));
        }
        finally
        {
            RoadLifecycleManager.MenuTransitionBlockedForTests = null;
            RoadLifecycleManager.ReturnToMenuForTests = null;
            RoadLifecycleManager.CancelAndDrain();
        }
    }

    /// <summary>A kept network survives its save and load: the network the set's regeneration published reads back the same.</summary>
    [Fact]
    public void AnIslandSetBuiltAgainSavesAndReadsBackTheSame()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        string[] west = Points(east: false), east = Points(east: true);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        RoadLifecycleManager.OnPrepareSave();
        RoadNetworkGenerator.ResetData();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        Assert.Equal(west, Points(east: false));
        Assert.Equal(east, Points(east: true));
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>The laid roads' committed lengths on one side, in the laid order, summed as the network sums them.</summary>
    private static float LaidLength(bool east) =>
        RoadSpatialGrid.ReadLaidRoads().Where(r => r.Pieces.Any(p => p.Length > 0 && p[0].x > 0 == east)).Aggregate(0f, (sum, r) => sum + r.Length);

    /// <summary>Two sums of the same lengths, added in another order: equal to float rounding.</summary>
    private static void SameLength(float expected, float actual) =>
        Assert.True(Math.Abs(expected - actual) <= 0.05f, FormattableString.Invariant($"expected {expected} m, got {actual} m"));

    /// <summary>
    /// The network's length after an island set is built again (RoadSpatialGrid.ForgetOn): the kept roads' committed lengths
    /// plus the roads built again, known (not "unknown (legacy save)"), and still known after the network's save and load,
    /// and after a second set built on the loaded network.
    /// </summary>
    [Fact]
    public void AnIslandSetBuiltAgainKeepsTheNetworksLengthKnown()
    {
        // The east island alone: the length its roads add.
        Assert.True(RoadNetworkGenerator.RegenerateIslandAt(RoadRules.FromConfig(), new Vector3(1800f, 0f, 0f), out string alone), alone);
        float eastAlone = RoadSpatialGrid.CommittedPathLengthMeters!.Value;
        Assert.True(eastAlone > 0f);
        SameLength(eastAlone, LaidLength(east: true));

        RoadNetworkGenerator.Reset();
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        float whole = RoadSpatialGrid.CommittedPathLengthMeters!.Value;
        float west = LaidLength(east: false);
        Assert.True(west > 0f);
        SameLength(whole, west + LaidLength(east: true));

        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(west, LaidLength(east: false));
        float rebuilt = Assert.NotNull(RoadSpatialGrid.CommittedPathLengthMeters);
        SameLength(west + eastAlone, rebuilt);
        Assert.False(float.IsNaN(RoadSpatialGrid.TotalRoadLength));
        Assert.DoesNotContain("unknown", RoadSpatialGrid.Statistics.LengthText());

        // Saved and read back: the same length, and each road's.
        var roads = RoadSpatialGrid.ReadLaidRoads().Select(r => r.Length).ToArray();
        RoadLifecycleManager.OnPrepareSave();
        RoadNetworkGenerator.ResetData();
        // As a world load reads it (RoadLifecycleManager's load: the read, then the network marked loaded).
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.Equal(BitConverter.GetBytes(rebuilt), BitConverter.GetBytes(RoadSpatialGrid.CommittedPathLengthMeters!.Value));
        Assert.Equal(roads, RoadSpatialGrid.ReadLaidRoads().Select(r => r.Length).ToArray());

        // The east island built again on the loaded network: the west island's roads kept, the length still known.
        string[] westPoints = Points(east: false);
        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(westPoints, Points(east: false));
        Assert.Equal(west, LaidLength(east: false));
        SameLength(west + LaidLength(east: true), Assert.NotNull(RoadSpatialGrid.CommittedPathLengthMeters));
    }

    private static readonly Vector2s WestZone = ZoneSystem.GetZone(new Vector3(-1800f, 0f, 0f));
    private static readonly Vector3 WestPoint = new(-1800f, 0f, 0f), EastPoint = new(1800f, 0f, 0f);
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>road_regen_islands as the console runs it (RoadLifecycleManager.RegenerateIslands).</summary>
    private static string? RegenIslands(bool force, DateTime now, Vector3? at = null) =>
        RoadLifecycleManager.RegenerateIslands(RoadRules.FromConfig(), _ => { }, "road_regen_islands", force, now, at);

    /// <summary>
    /// road_regen_islands with no island named: the first run previews what it builds again and
    /// keeps and changes nothing; the same command again within the window builds every unexplored island again, and an
    /// explored island (one zone generated) stays exactly as it was.
    /// </summary>
    [Fact]
    public void RoadRegenIslandsPreviewsThenBuildsOnlyTheUnexploredIslandsAgain()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), westStarts = Starts(east: false);
        int westLaid = Laid(east: false);
        Assert.NotEmpty(west);
        Assert.NotEmpty(Points(east: true));
        ZoneSystem.instance!.m_generatedZones.Add(WestZone);

        string? preview = RegenIslands(force: false, Now);
        Assert.StartsWith("Not run yet: road_regen_islands would build the roads of 1 unexplored island(s) again: island ", preview);
        Assert.Contains("1 partly and 0 fully explored island(s)", preview);
        Assert.Contains("Run the same command again within", preview);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.Equal(west, Points(east: false));

        var log = scope.CaptureLog();
        Assert.Null(RegenIslands(force: false, Now.AddSeconds(5)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Single(log, l => l.Contains("Kept the road network off the 1 island(s) built again"));
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westStarts, Starts(east: false));
        Assert.Equal(westLaid, Laid(east: false));
        Assert.NotEmpty(Points(east: true));
        // Generated under the network it replaces, nobody built there: the new network carries it, so what is
        // still owed there finishes. The explored island's roads stay as they were all the same.
        Assert.False(NetworkCutoff.Excludes(WestZone), "a zone of the previous network's, nobody built in, was left as it is");
    }

    /// <summary>road_regen_islands x z: only the island there is built again, the other (unexplored too) kept as it is.</summary>
    [Fact]
    public void RoadRegenIslandsAtAPointBuildsOnlyThatIslandAgain()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), westStarts = Starts(east: false);
        string? preview = RegenIslands(force: false, Now, EastPoint);
        Assert.StartsWith("Not run yet: road_regen_islands would build the roads of 1 unexplored island(s) again: island ", preview);
        Assert.False(RoadLifecycleManager.IsGenerating);

        var log = scope.CaptureLog();
        Assert.Null(RegenIslands(force: true, Now, EastPoint));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Single(log, l => l.Contains("Kept the road network off the 1 island(s) built again"));
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westStarts, Starts(east: false));
        Assert.NotEmpty(Points(east: true));
    }

    /// <summary>An explored island is always refused, named or not, with its reason, and nothing changes; with every island
    /// explored, the command has nothing to build again.</summary>
    [Fact]
    public void RoadRegenIslandsRefusesAnExploredIsland()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), east = Points(east: true);
        ZoneSystem.instance!.m_generatedZones.Add(WestZone);
        foreach (bool force in new[] { false, true })
        {
            string? refused = RegenIslands(force, Now, WestPoint);
            Assert.StartsWith("Not built again: island ", refused);
            Assert.Contains("has 1 of its", refused);
            Assert.Contains("An explored island is never built again", refused);
        }
        ZoneSystem.instance.m_generatedZones.Add(ZoneSystem.GetZone(EastPoint));
        string? none = RegenIslands(force: true, Now);
        Assert.StartsWith("No island to build again: 0 unexplored island(s)", none);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.Equal(west, Points(east: false));
        Assert.Equal(east, Points(east: true));
    }

    /// <summary>Replace-all is the developer's only: the word replaceall is read only with the
    /// developer commands on, anywhere among the words; without them it is an unknown word. road_generate over a network
    /// refuses and points to road_regen_islands; only its developer form replaces the network.</summary>
    [Fact]
    public void ReplaceAllIsTheDevelopersOnly()
    {
        foreach (string[] words in new[] { new[] { "100", "200", "replaceall" }, new[] { "replaceall", "100", "200" }, new[] { "100", "200", "replaceall", "force" } })
        {
            Assert.Equal("unknown word 'replaceall'", ExistingWorldFirstLoad.ReadCommand(words, developer: false, out _, out _, out bool none, out _));
            Assert.False(none);
            Assert.Null(ExistingWorldFirstLoad.ReadCommand(words, developer: true, out _, out _, out bool replaceAll, out List<string> rest));
            Assert.True(replaceAll);
            Assert.Equal(new[] { "100", "200" }, rest);
        }
        Assert.Null(ExistingWorldFirstLoad.ReadCommand(new[] { "100", "200", "force" }, developer: false, out _, out bool forced, out bool plain, out _));
        Assert.True(forced);
        Assert.False(plain);

        Assert.Null(RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll: false));
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        Assert.Equal(RoadLifecycleManager.GenerateOverNetworkText, RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll: false));
        Assert.Contains("road_regen_islands", RoadLifecycleManager.GenerateOverNetworkText);
        Assert.Null(RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll: true));
    }

    /// <summary>The one check of which picked islands are built again (IslandSet.Chosen): a picked island the whole-world
    /// selection does not choose keeps its roads.</summary>
    [Fact]
    public void OnlyThePickedIslandsTheSelectionChoosesAreBuiltAgain()
    {
        var a = new Island { Id = 1 };
        var b = new Island { Id = 2 };
        var c = new Island { Id = 3 };
        var chosen = RoadNetworkGenerator.IslandSet.Chosen(new[] { a, b }, new[] { b, c }, out string? kept);
        Assert.Equal(new[] { b }, chosen);
        Assert.Contains("1 island(s)", kept);
        Assert.EndsWith(": 1", kept);
        Assert.Empty(RoadNetworkGenerator.IslandSet.Chosen(new[] { a }, new Island[0], out _));
        Assert.Equal(new[] { a }, RoadNetworkGenerator.IslandSet.Chosen(new[] { a }, new[] { a }, out string? none));
        Assert.Null(none);
    }

    /// <summary>A manual road on an unexplored island: road_regen_islands refuses the island (it is kept, the road a player
    /// asked for with it), and building the other island again keeps the manual road as it was, still manual.</summary>
    [Fact]
    public void AManualRoadOnAnUnexploredIslandSurvivesTheIslandsRegeneration()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        RoadNetworkGenerator.MarkLocationsReady();
        ManualRoads.Commit(ManualRoads.Prepare(RoadRules.FromConfig(), new[] { new Vector2(1700f, -250f), new Vector2(1900f, -250f) }, false), RoadRules.FromConfig());
        Assert.Contains(RoadSpatialGrid.ReadLaidRoads(), r => r.Manual);
        string[] east = Points(east: true);

        string? refused = RegenIslands(force: true, Now, EastPoint);
        Assert.Contains("1 manual road(s)", refused);
        Assert.Equal(east, Points(east: true));

        Assert.Null(RegenIslands(force: true, Now));
        RoadLifecycleManager.RunToEndForTests();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(east, Points(east: true));
        var manual = Assert.Single(RoadSpatialGrid.ReadLaidRoads(), r => r.Manual);
        // Its length counts with the kept roads' in the network's (RoadSpatialGrid.ForgetOn).
        Assert.True(manual.Length > 0f);
        Assert.NotNull(RoadSpatialGrid.CommittedPathLengthMeters);
        SameLength(RoadSpatialGrid.ReadLaidRoads().Aggregate(0f, (sum, r) => sum + r.Length), RoadSpatialGrid.CommittedPathLengthMeters!.Value);
    }

    /// <summary>
    /// What stands over the water of a crossing on an island built again goes with the crossing (KeepNetworkOff, through
    /// ForgetNetworkOn): a kept network is untagged and forgotten by place, and a ford's or bridge's span, its road points and
    /// a staircase or pitch off it stand on no island's land. Here the east island's network has a ford from its shore out over
    /// the sea (one bank on its land), with a road point, a staircase and a pitch over the water; building the east island
    /// again leaves none of them behind, and the west island's roads stay as they were.
    /// </summary>
    [Fact]
    public void AnIslandBuiltAgainTakesItsCrossingsSpanWithIt()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false);
        const float marker = 777f;
        Vector2 bank = new(1450f, 0f), far = new(1100f, 0f), over = new(1150f, 0f);
        (RoadNetworkGenerator.CrossingRegistry).Add(new RoadCrossing
            { Kind = CrossingKind.Ford, FromBank = bank, ToBank = far, Center = (bank + far) * 0.5f, Width = Vector2.Distance(bank, far) });
        RoadSpatialGrid.CommitLevelled(new[] { over }, new[] { 0f }, RoadConstants.RoadWidth);
        StairStructures.Add(new StairRun { From = over, To = far, Width = RoadConstants.RoadWidth });
        RoadPitches.Record(new[] { new RoadPitches.Pitch(new List<Vector2> { far, over, new(1200f, 0f) }, marker, 0.5f) });
        Assert.Contains(RoadSpatialGrid.SnapshotAllRoadPoints(), p => Vector2.Distance(p.p, over) < 1f);

        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();

        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(west, Points(east: false));
        Assert.DoesNotContain(RoadNetworkGenerator.GetRoadCrossings(), c => c.FromBank == bank);
        Assert.DoesNotContain(RoadSpatialGrid.SnapshotAllRoadPoints(), p => p.p.x > 1000f && p.p.x < 1300f);
        Assert.DoesNotContain(StairStructures.Runs, run => run.From == over);
        Assert.NotEqual(marker, RoadPitches.Stored().longest);
    }

    /// <summary>
    /// A road of an island built again goes with every record it holds, wherever they stand (RoadSpatialGrid.GoesWithItsRoad):
    /// here an east road runs from its land out past the island's last land cell (its points at x under 1392, nearest a water
    /// cell, as a beach's band over the shallow line or a bank walked off its path cell can be) to a crossing whose banks both
    /// stand there. By place alone neither the points nor the crossing were the island's and both were kept, stubs and a
    /// second bridge beside the new roads; with their road they go.
    /// </summary>
    [Fact]
    public void AnIslandBuiltAgainTakesItsRoadsPointsAndCrossingsOffItsLandWithThem()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false);
        var line = new List<Vector2>();
        for (float x = 1500f; x >= 1388f; x -= 2f) line.Add(new Vector2(x, 0f));
        var plan = new RoadSpatialGrid.PlannedPath(line, line.Select(_ => 45f).ToList(), 4, 112f, false);
        RoadSpatialGrid.RecordLaid(new[] { plan }, committed: RoadSpatialGrid.CommitRoad(new List<RoadSpatialGrid.PlannedPath> { plan }, ownChecked: true));
        Vector2 bank = new(1388f, 0f), far = new(1300f, 0f);
        (RoadNetworkGenerator.CrossingRegistry).Add(new RoadCrossing
            { Kind = CrossingKind.Ford, FromBank = bank, ToBank = far, Center = (bank + far) * 0.5f, Width = Vector2.Distance(bank, far) });
        static bool OffLand(RoadSpatialGrid.RoadPoint p) => p.p.x > 1350f && p.p.x < 1392f && Mathf.Abs(p.p.y) < 1f;
        Assert.Contains(RoadSpatialGrid.SnapshotAllRoadPoints(), OffLand);
        Island eastIsland = Assert.Single(RoadIslandDetector.Detect(WorldGenerator.instance!), i => i.ContainsPoint(1800f, 0f));
        Assert.False(eastIsland.ContainsPoint(bank.x, bank.y));
        Assert.False(eastIsland.ContainsPoint(1390f, 0f));

        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();

        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(west, Points(east: false));
        Assert.DoesNotContain(RoadNetworkGenerator.GetRoadCrossings(), c => c.FromBank == bank);
        Assert.DoesNotContain(RoadSpatialGrid.SnapshotAllRoadPoints(), OffLand);
    }
    /// <summary>
    /// A bridge from the island built again (east) lands on a kept island's bank (west), where the kept island's road starts:
    /// the bridge goes with its east bank, and what stands over its water a road wide goes with it, but the kept road at the
    /// bridge head is judged by its own land, not the span's corridor (RoadSpatialGrid.Going): it keeps every point, its laid
    /// record and length, and the staircase and pitch on it beside the bank.
    /// </summary>
    [Fact]
    public void AKeptIslandsRoadAtABridgeHeadKeepsEveryPointItsLengthAndItsStairs()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        const float marker = 555f;
        var line = new List<Vector2>();
        for (float x = -1600f; x <= -1402f; x += 2f) line.Add(new Vector2(x, 0f));
        var plan = new RoadSpatialGrid.PlannedPath(line, line.Select(_ => 45f).ToList(), 4, 198f, false);
        RoadSpatialGrid.RecordLaid(new[] { plan }, committed: RoadSpatialGrid.CommitRoad(new List<RoadSpatialGrid.PlannedPath> { plan }, ownChecked: true));
        Vector2 eastBank = new(1402f, 0f), westBank = new(-1402f, 0f);
        (RoadNetworkGenerator.CrossingRegistry).Add(new RoadCrossing
            { Kind = CrossingKind.Bridge, FromBank = eastBank, ToBank = westBank, Center = (eastBank + westBank) * 0.5f, Width = Vector2.Distance(eastBank, westBank) });
        StairStructures.Add(new StairRun { From = new Vector2(-1404f, 0f), To = new Vector2(-1440f, 0f), Width = RoadConstants.RoadWidth });
        RoadPitches.Record(new[] { new RoadPitches.Pitch(new List<Vector2> { new(-1406f, 0f), new(-1404f, 0f), new(-1403f, 0f) }, marker, 0.5f) });
        string[] west = Points(east: false);
        int westLaid = Laid(east: false);
        float westLength = RoadSpatialGrid.ReadLaidRoads().Where(r => r.Pieces.Any(p => p.Length > 0 && p[0].x < 0)).Sum(r => r.Length);

        Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, _ => { }, islands: East));
        RoadLifecycleManager.RunToEndForTests();

        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.DoesNotContain(RoadNetworkGenerator.GetRoadCrossings(), c => c.FromBank == eastBank);
        Assert.Equal(west, Points(east: false));
        Assert.Equal(westLaid, Laid(east: false));
        Assert.Equal(westLength, RoadSpatialGrid.ReadLaidRoads().Where(r => r.Pieces.Any(p => p.Length > 0 && p[0].x < 0)).Sum(r => r.Length));
        Assert.Contains(StairStructures.Runs, run => run.From == new Vector2(-1404f, 0f));
        Assert.Equal(marker, RoadPitches.Stored().longest);
    }

    /// <summary>
    /// A staged island's checkpoints are built on after a load of the save they continue
    /// from. Saved mid-island (its first checkpoint on the disk), the process gone with no save after it: the save's id (a fresh
    /// one at each save, never in what peers are sent) names the island's build, and the island loaded again builds on from its
    /// checkpoint, the save loaded twice (the first session gone before its build began, saving nothing), to the network built
    /// all first. The save after the queue is done deletes the
    /// checkpoints.
    /// </summary>
    [Fact]
    public void AnIslandSavedMidRoadBuildsOnFromItsCheckpointAfterALoadToTheNetworkBuiltAllFirst()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        string[] west = Points(east: false), east = Points(east: true, addition: false);
        string[] eastStarts = Starts(east: true);
        int eastLaid = Laid(east: true);
        RoadNetworkGenerator.Reset();

        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
        CheckpointStore.Root = root;
        var log = scope.CaptureLog();
        try
        {
            RoadRules staged = RoadRules.FromConfig() with { StagedGeneration = true, StagedFirstLoadRadius = 500f };
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
            RoadLifecycleManager.RunToEndForTests();
            RoadLifecycleManager.OnPrepareSave();
            Guid? beforeIsland = RoadNetworkPersistence.LoadSaveId();
            Assert.NotNull(beforeIsland);

            // The island's first checkpoint put in place, its writer held there: saved mid-island, then the process gone.
            using var written = new System.Threading.ManualResetEventSlim();
            using var go = new System.Threading.ManualResetEventSlim();
            CheckpointStore.StepForTests = (step, kept) => { if (step == "replaced" && kept.Number == 1) { written.Set(); go.Wait(); } };
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Hang.For(written, "the island wrote no checkpoint");
            RoadLifecycleManager.OnPrepareSave();
            Guid? midIsland = RoadNetworkPersistence.LoadSaveId();
            Assert.NotNull(midIsland);
            Assert.NotEqual(beforeIsland, midIsland);
            Assert.DoesNotContain(RoadNetworkPersistence.SentRecords, r => r.name == "ProceduralRoads_SaveId");
            Assert.DoesNotContain(RoadNetworkGenerator.SentRecords(), r => r.name == "ProceduralRoads_SaveId");
            StagedIslands.Drain();
            go.Set();
            CheckpointStore.StepForTests = null;
            Assert.Empty(Points(east: true));

            // Loaded again, twice: the first session is gone before its island's build begins, saving nothing.
            for (int load = 0; load < 2; load++)
            {
                RoadNetworkGenerator.Reset();
                Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
                RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
                Assert.Equal(midIsland, RoadNetworkPersistence.LoadSaveId());
                StagedIslands.Resume();
                if (load == 0)
                {
                    using var held = new System.Threading.ManualResetEventSlim();
                    StagedIslands.BeforeLaterBuildForTests = () => held.Wait();
                    try
                    {
                        while (StagedIslands.Running == null) StagedIslands.Tick(Array.Empty<(float x, float z)>());
                        // Gone before its build begins: told to stop, then let go of as the game going lets it go.
                        StagedIslands.Running!.Stop.Cancel();
                        held.Set();
                        StagedIslands.Drain();
                    }
                    finally { StagedIslands.BeforeLaterBuildForTests = null; held.Set(); }
                    continue;
                }
                while (StagedIslands.Holds) { StagedIslands.Tick(Array.Empty<(float x, float z)>()); System.Threading.Thread.Yield(); }
            }
            Assert.Single(log, l => l.Contains("Staged island 2 builds on from its checkpoint 1"));
            Assert.DoesNotContain(log, l => l.Contains("is built from its start"));
            Assert.Equal(west, Points(east: false));
            Assert.Equal(east, Points(east: true, addition: false));
            Assert.Equal(eastStarts, Starts(east: true));
            Assert.Equal(eastLaid, Laid(east: true));

            // Saved once the queue is done: the save clears the record and deletes the checkpoints, and the next load has none.
            Assert.True(System.IO.Directory.Exists(root));
            RoadLifecycleManager.OnPrepareSave();
            Assert.False(System.IO.Directory.Exists(root));
            RoadNetworkGenerator.Reset();
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
            StagedIslands.Resume();
            Assert.False(System.IO.Directory.Exists(root));
        }
        finally
        {
            CheckpointStore.StepForTests = null;
            CheckpointStore.Root = null;
            try { System.IO.Directory.Delete(root, recursive: true); } catch (System.IO.IOException) { }
        }
    }
}
