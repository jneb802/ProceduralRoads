using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;
using Xunit;
using Valheim.Testing;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// Staged generation's first load (StagedIslands, RoadNetworkGenerator.GenerationWork.Later and Plan): which
/// first network stages, which chosen islands wait, and that a waiting island changes neither the numbers nor the pitch shares
/// of the islands built.
/// </summary>
public class StagedIslandsTests : IDisposable
{
    private readonly int _workers = DevBuild.IslandWorkers;

    // Islands started here without a queue taking their session (StagedIslands.StartLater) leave the background budget made
    // at their first start; no Release ends it (RoadParallel.EndBudget), so the class does.
    public void Dispose() { RoadParallel.EndBudget(); DevBuild.IslandWorkers = _workers; }

    private const float Cell = 100f;

    /// <summary>An island of <paramref name="cells"/>, <see cref="Cell"/> metres each, cell (0, 0) at the world's origin.</summary>
    private static Island IslandOf(params Vector2Int[] cells) => new()
    {
        CellSize = Cell, WorldOffset = 0f, Cells = cells.ToList(), CellCount = cells.Length,
        Min = new Vector2(cells.Min(c => c.x) * Cell, cells.Min(c => c.y) * Cell),
        Max = new Vector2(cells.Max(c => c.x) * Cell, cells.Max(c => c.y) * Cell),
    };

    /// <summary>Only a staged host gets Play now. The same loads stage on both hosts and servers.</summary>
    [Theory]
    [InlineData(true, false, "nothing", true, true)]
    [InlineData(true, false, "newZonesOnly", true, true)]
    [InlineData(true, false, "includeExplored", false, false)]
    [InlineData(true, true, "nothing", false, false)]
    [InlineData(true, true, "newZonesOnly", false, false)]
    [InlineData(true, true, "includeExplored", false, false)]
    [InlineData(false, false, "nothing", true, false)]
    [InlineData(false, false, "newZonesOnly", true, false)]
    [InlineData(false, false, "includeExplored", false, false)]
    [InlineData(false, true, "nothing", false, false)]
    [InlineData(false, true, "newZonesOnly", false, false)]
    [InlineData(false, true, "includeExplored", false, false)]
    public void HostsAndDedicatedServersStageTheSameFirstLoads(bool hosted, bool flag, string cutoff,
        bool staged, bool playNow)
    {
        RoadRules rules = RoadRules.Plain with { GenerateAllRoadsFirst = flag };
        NetworkCutoff.Next next = cutoff switch
        {
            "includeExplored" => NetworkCutoff.Next.IncludeExplored(Array.Empty<Vector2s>()),
            "newZonesOnly" => NetworkCutoff.Next.CarryForward(new HashSet<Vector2s> { new Vector2s(3, 4) }),
            _ => NetworkCutoff.Next.Nothing,
        };
        Assert.Equal(staged, StagedIslands.Stages(rules, next));
        var request = RoadLifecycleManager.GenerationRequest.FirstLoad(rules, next, hosted);
        Assert.Equal(staged, request.Staged);
        Assert.Equal(playNow, request.PlayNow);
    }

    [Fact]
    public void OnlyTheIslandHoldingSpawnBuildsFirstEvenWithOtherLandCloseBy()
    {
        Island starter = IslandOf(new Vector2Int(0, 0));
        Island near = IslandOf(new Vector2Int(2, 0));
        Island far = IslandOf(new Vector2Int(100, 0));
        Vector3 spawn = new(0f, 30f, 0f);
        Assert.Equal(new[] { 0, 2 }, StagedIslands.Later(new[] { near, starter, far }, spawn).OrderBy(i => i));
        Assert.Equal(new[] { 0, 1 }, StagedIslands.Later(new[] { near, far }, spawn).OrderBy(i => i));
        Assert.Empty(StagedIslands.Later(new[] { starter }, spawn));
        Assert.Empty(StagedIslands.Later(Array.Empty<Island>(), spawn));
    }

    /// <summary>The island the queue builds next: the nearest to a player, or to the world's centre with nobody in it, ties by
    /// the slowest to build (GenerationWork.SlowestFirst: weighted steep cells descending, <c>mistlands + steep</c>,
    /// ties by steep cells then chosen order); never one that waits.</summary>
    [Fact]
    public void TheIslandBuiltNextIsTheNearestAndNeverOneAPlayerIsNear()
    {
        var nobody = Array.Empty<(float x, float z)>();
        // Place: (Mistlands cells, steep cells).
        var weight = new Dictionary<int, (int mistlands, int steep)>
        {
            [0] = (0, 0), [1] = (0, 90), [2] = (3, 5), [3] = (8, 40), [4] = (0, 90), [5] = (3, 5),
        };
        var later = new[] { 5, 4, 3, 2, 1, 0 };

        // Islands in place p a hundred cells apart along x (place 0 at x = 0).
        var chosen = Enumerable.Range(0, 6).Select(p => IslandOf(new Vector2Int(p * 100, 0))).ToList();
        Assert.Equal(new[] { 1, 4, 3, 2, 5, 0 }, RoadNetworkGenerator.GenerationWork.SlowestFirst(later, p => weight[p]));
        // Nobody in the world yet (a host waiting to play, a dedicated server nobody joined): nearest the world's centre first,
        // and of two as near the slowest.
        Assert.Equal(0, StagedIslands.Next(chosen, later, p => weight[p], nobody, _ => false));
        Assert.Equal(1, StagedIslands.Next(chosen, later, p => weight[p], nobody, p => p == 0));
        Assert.Equal(2, StagedIslands.Next(chosen, later, p => weight[p], nobody, p => p == 0 || p == 1));
        var level = new[] { IslandOf(new Vector2Int(0, 50)), IslandOf(new Vector2Int(0, 50)) };
        Assert.Equal(1, StagedIslands.Next(level, new[] { 0, 1 }, p => (0, p * 10), nobody, _ => false));
        Assert.Equal(0, StagedIslands.Next(chosen, new[] { 0 }, p => weight[p], nobody, _ => false));
        Assert.Equal(-1, StagedIslands.Next(chosen, later, p => weight[p], nobody, _ => true));
        // A player in the world: the nearest island first, never one that waits (a player near enough,
        // AboutToGenerate), ties in the slowest-first order; the islands keep their numbers, so the order changes no road.
        (float, float) At(float cells) => (cells * Cell, 0f);
        Assert.Equal(0, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(-50) }, _ => false));
        Assert.Equal(1, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(-50) }, p => p == 0));
        Assert.Equal(4, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(-50), At(410) }, p => p == 0));
        Assert.Equal(1, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(150) }, _ => false));
        Assert.Equal(-1, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(150) }, _ => true));
    }

    /// <summary>The island built next is the one reading every land cell of every island gives, whoever is where and whichever waits; an
    /// island whose box is no nearer than the nearest so far has none of its cells read.</summary>
    [Fact]
    public void TheNextIslandIsFoundWithoutReadingTheCellsOfThoseFartherOff()
    {
        // Rings of land, their boxes full of sea, and solid ones, overlapping some.
        var random = new System.Random(5);
        List<Vector2Int> Land(int x, int y, int side, bool ring) => Enumerable.Range(0, side * side).Select(i => new Vector2Int(i / side, i % side))
            .Where(c => !ring || c.x == 0 || c.y == 0 || c.x == side - 1 || c.y == side - 1).Select(c => new Vector2Int(x + c.x, y + c.y)).ToList();
        var chosen = Enumerable.Range(0, 30).Select(i => IslandOf(Land(random.Next(-900, 900), random.Next(-900, 900), random.Next(1, 60), i % 2 == 0).ToArray())).ToList();
        int[] later = Enumerable.Range(0, 30).ToArray();
        (int, int) Weight(int p) => (p % 3, p * 7 % 11);
        long read = 0, asked = 0;
        for (int n = 0; n < 60; n++)
        {
            var players = Enumerable.Range(0, n % 4).Select(_ => ((float)random.Next(-7000, 7000), (float)random.Next(-7000, 7000))).ToList();
            var waits = new HashSet<int>(Enumerable.Range(0, n % 5).Select(_ => random.Next(30)));
            int expected = -1;
            float nearest = float.PositiveInfinity;
            foreach (int place in RoadNetworkGenerator.GenerationWork.SlowestFirst(later, Weight).Where(p => !waits.Contains(p)))
            {
                asked += chosen[place].Cells.Count;
                float distance = chosen[place].Cells.Select(c => chosen[place].CellToWorld(c)).Min(p => RoadRockPolicy.NearestReferenceDistanceSquared(players, p.x, p.y));
                if (expected < 0 || distance < nearest) { expected = place; nearest = distance; }
            }
            StagedIslands.NextCellsForTests = 0;
            Assert.Equal(expected, StagedIslands.Next(chosen, later, Weight, players, waits.Contains));
            read += StagedIslands.NextCellsForTests;
        }
        Assert.True(read < asked / 4, $"{read} cells read of {asked}");
    }

    /// <summary>The zones the game generates next round a player, which hold an island whose reach they are in: as far as the
    /// game's simulation distance says (near plus far zones, a square of them when classic, else a circle), only those not
    /// generated yet.</summary>
    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(2, 2, false)]
    [InlineData(2, 2, true)]
    [InlineData(6, 2, false)]
    public void APlayerHoldsAnIslandAsFarAsTheGameGeneratesZonesRoundThem(int near, int far, bool classic)
    {
        using var scope = new ValheimWorldScope().WithZoneSystem();
        ZoneSystem game = ZoneSystem.instance!;
        game.m_simulationDistance = new SimulationDistance(near, far, classic);
        Island island = IslandOf(new Vector2Int(-30, 0));
        HashSet<Vector2s> reach = StagedIslands.Reach(island);
        Vector2 land = island.CellToWorld(island.Cells[0]);
        // The reach is the land's zone and the ring round it.
        (float, float) Away(int x, int z) => (land.x + x * RoadConstants.ZoneSize, land.y + z * RoadConstants.ZoneSize);
        bool Holds(params (float, float)[] players) => reach.Overlaps(StagedIslands.AboutToGenerate(players, game));
        int total = near + far;
        Assert.True(Holds(Away(0, 0)));
        Assert.True(Holds(Away(1 + total, 0)));
        Assert.False(Holds(Away(2 + total, 0)));
        Assert.Equal(classic, Holds(Away(1 + total, 1 + total)));
        Assert.True(Holds(Away(2 + total, 0), Away(0, -1 - total)));
        Assert.False(Holds());

        // Ground generated already holds nothing; one zone of the reach not generated yet holds it.
        foreach (Vector2s zone in StagedIslands.AboutToGenerate(new[] { Away(0, 0) }, game)) game.m_generatedZones.Add(zone);
        Assert.False(Holds(Away(0, 0)));
        game.m_generatedZones.Remove(ZoneSystem.GetZone(new Vector3(land.x, 0f, land.y)));
        Assert.True(Holds(Away(0, 0)));
    }
    /// <summary>A peer counts where its character is now (its synced ZDO, ServerTerrainBake.PeerPosition) and where its lagging
    /// reference position says (what the game generates round), so the staged queue sees a peer that moved since
    /// its last reference position; a peer with no character yet counts at its reference position, and the host's own player
    /// counts too.</summary>
    [Fact]
    public void APeerCountsWhereItsCharacterIsNowAndWhereItsReferencePositionLags()
    {
        using var scope = new ValheimWorldScope().WithZdos().WithNetwork(server: true);
        var character = ZDOMan.instance!.CreateNewZDO(new Vector3(640f, 30f, -64f), 1);
        ZNet.instance.Peers.Add(21, new ZNetPeer { m_characterID = character.m_uid, m_refPos = new Vector3(512f, 30f, -64f) });
        ZNet.instance.Peers.Add(22, new ZNetPeer { m_refPos = new Vector3(-900f, 0f, 300f) });
        Assert.Equal(new[] { (640f, -64f), (512f, -64f), (-900f, 300f) }, RoadRockPolicy.PlayerReferences());
        ZNet.instance.Peers.Remove(22);
        character.SetPosition(new Vector3(512f, 30f, -64f));
        Assert.Equal(new[] { (512f, -64f) }, RoadRockPolicy.PlayerReferences());
    }

    private static RoadNetworkGenerator.GenerationWork Work(WorldGenerator world, int workers, params (Island island, int destinations)[] islands)
    {
        DevBuild.IslandWorkers = workers;
        var work = new RoadNetworkGenerator.GenerationWork(DateTime.Now, world, RoadRules.Plain);
        foreach (var (island, destinations) in islands)
            work.Islands.Add(new RoadNetworkGenerator.IslandWork(island,
                Enumerable.Range(0, destinations).Select(d => ($"Loc{d}", Vector3.zero, 0f)).ToList(), null, 0f));
        return work;
    }

    /// <summary>Mistlands east of x = 0, Meadows west of it.</summary>
    private sealed class HalfMistWorld : WorldGenerator
    {
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            wx > 0f ? Heightmap.Biome.Mistlands : Heightmap.Biome.Meadows;
    }

    /// <summary>A run that leaves islands for later starts the others in the order it would have started them, and every
    /// island's pitch share is the one it gets with every island built (shares by the whole chosen list).</summary>
    [Fact]
    public void WaitingIslandsChangeNeitherTheStartOrderNorThePitchSharesOfTheOthers()
    {
        var world = new HalfMistWorld();
        var islands = new[]
        {
            (IslandOf(new Vector2Int(-3, 0)), 6), (IslandOf(new Vector2Int(1, 1)), 3),
            (IslandOf(new Vector2Int(1, 2), new Vector2Int(2, 2)), 1), (IslandOf(new Vector2Int(-1, 3)), 2),
        };
        var (allOrder, allShares) = Work(world, 4, islands).Plan(world);
        var staged = Work(world, 4, islands);
        staged.Later = new HashSet<int> { 1, 3 };

        var (order, shares) = staged.Plan(world);

        Assert.Equal(allOrder.Where(i => i != 1 && i != 3), order);
        Assert.Equal(allShares, shares);
        Assert.Equal(2, staged.Building);

        // The islands built first add replacements to their lists: an island built later keeps the share fixed before any built.
        staged.Islands[0].Locations.AddRange(Enumerable.Repeat(("Pick", Vector3.zero, 0f), 6));
        Assert.Equal(allShares, staged.PitchShares());
        // An island left for later routes on its own copy: what an attempt adds (then cancelled) never joins its chosen list.
        staged.Destinations(1).Add(("Pick", Vector3.zero, 0f));
        Assert.Equal(3, staged.Islands[1].Locations.Count);
        Assert.Same(staged.Islands[0].Locations, staged.Destinations(0));
        // A whole build's list (its replacements too, Routed) becomes its chosen list at its publish (TakeRouted), and only then.
        var routed = staged.Destinations(1);
        routed.Add(("Extra", new Vector3(1f, 2f, 3f), 4f));
        staged.Routed[1] = routed;
        Assert.Equal(3, staged.Islands[1].Locations.Count);
        staged.TakeRouted(1);
        Assert.Equal(routed, staged.Islands[1].Locations);
        Assert.Contains(("Extra", new Vector3(1f, 2f, 3f), 4f), staged.Islands[1].Locations);
        staged.TakeRouted(1);
        Assert.Equal(4, staged.Islands[1].Locations.Count);
    }

    /// <summary>Compute builds only the islands that do not wait, each under its number in the whole chosen list (its tag).</summary>
    [Fact]
    public void ComputeBuildsOnlyTheIslandsThatDoNotWaitUnderTheirOwnNumbers()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld());
        RoadNetworkGenerator.Reset();
        var world = new HalfMistWorld();
        var work = Work(world, 1, (IslandOf(new Vector2Int(-1, 0)), 0), (IslandOf(new Vector2Int(-2, 0)), 0), (IslandOf(new Vector2Int(-3, 0)), 0));
        work.Later = new HashSet<int> { 1 };

        work.Compute();

        var built = work.Finished.Select(f => int.Parse(System.Text.RegularExpressions.Regex.Match(f.detail, @"^island (\d+)").Groups[1].Value)).ToArray();
        Assert.Equal(new[] { 1, 3 }, built);
        // The island left waits weighed for the queue's order on the run's workers (WeighLater), not on the game's frames.
        Assert.True(work.Weighed(1));
        Assert.Equal(RoadNetworkGenerator.StartSteepness(work.Islands[1].Island, world), work.Slowness(1));
    }

    /// <summary>An island built after its run's first network, through the one island body (GenerationWork.BuildIsland) under the
    /// run's preparation, starts nothing afresh: the arrivals of the islands built before it (a location reached off level, a
    /// custom location) read as they did through its run and after it is cancelled.</summary>
    [Fact]
    public async System.Threading.Tasks.Task AnIslandBuiltAfterTheFirstNetworkKeepsTheArrivalsOfTheIslandsBuiltBefore()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld());
        RoadNetworkGenerator.Reset();
        var world = new HalfMistWorld();
        var work = Work(world, 1, (IslandOf(new Vector2Int(-2, 0)), 0), (IslandOf(new Vector2Int(-4, 0)), 0));
        work.Later = new HashSet<int> { 1 };
        work.Compute();
        Vector2 offLevel = new(-150f, 50f), custom = new(-250f, 50f);
        RoadNetworkGenerator.RestoreReachedLocations(new[] { (offLevel, true, false), (custom, false, true) });
        var arrivals = RoadNetworkGenerator.ReachedLocations();
        void AsBefore()
        {
            Assert.False(RoadNetworkGenerator.HeightNeeded(offLevel));
            Assert.Equal(arrivals, RoadNetworkGenerator.ReachedLocations());
        }
        var admission = new GenerationMemory.IslandAdmission(() => null);
        using var stop = new System.Threading.CancellationTokenSource();
        try
        {
            CrossIslandReads.Hide(2);
            RoadParallel.Islands(1);
            await System.Threading.Tasks.Task.Run(() => work.BuildIsland(1, 0f, admission, stop.Token));
            Assert.Contains(work.Finished, f => f.detail.StartsWith("island 2:", StringComparison.Ordinal));
            AsBefore();

            stop.Cancel();
            RoadParallel.Islands(1);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => System.Threading.Tasks.Task.Run(() => work.BuildIsland(1, 0f, admission, stop.Token)));
            AsBefore();
        }
        finally { CrossIslandReads.EndStaging(); RoadParallel.Islands(0); }
    }

    /// <summary>A staged queue that takes a run's prepared session (StagedIslands.Take) keeps what the workers read past the
    /// run's end, which opens the game's lookups all the same, and lets go of it once (StagedIslands.Release), with no island
    /// built first too; a run that leaves nothing for later hands nothing over, and one queue holds one session.</summary>
    [Fact]
    public void AStagedQueueHoldsTheRunsPreparedSessionUntilItsOneRelease()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld()).WithZoneSystem().WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        var world = new HalfMistWorld();
        Assert.Throws<InvalidOperationException>(() => StagedIslands.Take(Work(world, 1, (IslandOf(new Vector2Int(-1, 0)), 0))));
        var work = Work(world, 1, (IslandOf(new Vector2Int(-1, 0)), 0), (IslandOf(new Vector2Int(-3, 0)), 0));
        work.Later = new HashSet<int> { 0, 1 };
        try
        {
            using (var preparation = RoadNetworkGenerator.BeginPreparation(false, RoadRules.Plain, NetworkCutoff.Next.Nothing))
                while (!preparation.Advance()) { }
            Assert.NotNull(RoadNetworkGenerator.SearchRules);
            StagedIslands.Take(work);
            Assert.Throws<InvalidOperationException>(() => StagedIslands.Take(work));
            RoadNetworkGenerator.ReleaseGenerationResources();
            Assert.False(LocationLevelling.Sealed);
            Assert.NotNull(RoadNetworkGenerator.SearchRules);

            StagedIslands.Release();
            Assert.False(StagedIslands.Holds);
            Assert.Null(RoadNetworkGenerator.SearchRules);
            StagedIslands.Release();
        }
        finally { StagedIslands.Release(); RoadNetworkGenerator.ReleaseGenerationResources(); }
    }

    /// <summary>The island staged generation builds while the game plays reads with its lookups closed (LocationLevelling.Sealed:
    /// a miss is refused, never an asset load off the main thread), on its own threads and any carrying its tag, whatever the
    /// run's seal; the game's own lookups, on the main thread or for another island, stay open.</summary>
    [Fact]
    public async System.Threading.Tasks.Task AStagedIslandsWorkReadsSealedWhileTheGamesLookupsStayOpen()
    {
        LocationLevelling.Unseal();
        bool worker = false, itsPricing = false, another = true, main = true;
        using var read = new System.Threading.ManualResetEventSlim();
        using var go = new System.Threading.ManualResetEventSlim();
        var attempt = StagedIslands.Start(7, _ => false, _ => false, _ =>
        {
            CrossIslandReads.Current = 7;
            try
            {
                worker = LocationLevelling.Sealed;
                another = CrossIslandReads.On(3, () => LocationLevelling.Sealed);
                read.Set();
                go.Wait();
            }
            finally { CrossIslandReads.Current = 0; }
            itsPricing = CrossIslandReads.On(7, () => LocationLevelling.Sealed);
        });
        try
        {
            Hang.For(read, "the island's worker read nothing");
            main = LocationLevelling.Sealed;
            go.Set();
            await attempt.Work;
            StagedIslands.Shown(attempt);
            Assert.True(worker);
            Assert.True(itsPricing);
            Assert.False(another);
            Assert.False(main);
            Assert.False(LocationLevelling.Sealed);
        }
        finally { go.Set(); read.Set(); StagedIslands.Drain(); CrossIslandReads.EndStaging(); }
    }

    /// <summary>Islands built at once. An island stopped while another is being built is let go of and forgotten at once; one whose
    /// publish had folded into the network stays hidden (out of every reader's sight) until none is being built, since the
    /// structure plans are made again with it. Each attempt has its own stop: stopping one leaves the other building.</summary>
    [Fact]
    public async System.Threading.Tasks.Task AnIslandStoppedBesideAnotherIsForgottenAtOnceUnlessItHadFolded()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld()).WithZoneSystem().WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        DevBuild.IslandWorkers = 8;
        using var go = new System.Threading.ManualResetEventSlim();
        System.Action<System.Threading.CancellationToken> Waits() => stop => { go.Wait(stop); };
        try
        {
            var five = StagedIslands.Start(5, _ => false, _ => false, Waits());
            var six = StagedIslands.Start(6, _ => false, _ => false, Waits());
            Assert.Equal(new[] { 5, 6 }, StagedIslands.Building.Select(a => a.Tag));
            Assert.Throws<InvalidOperationException>(() => StagedIslands.Start(6, _ => false, _ => false, Waits()));

            StagedIslands.Drain(five);
            Assert.Equal(new[] { 6 }, StagedIslands.Building.Select(a => a.Tag));
            Assert.False(CrossIslandReads.IsHidden(5));
            Assert.False(six.Work.IsCompleted);
            CrossIslandReads.Hide(5);
            StagedIslands.Forget(5, _ => false, folded: true);
            Assert.True(CrossIslandReads.IsHidden(5));

            go.Set();
            await six.Work;
            StagedIslands.Shown(six);
            Assert.Empty(StagedIslands.Building);
            Assert.False(CrossIslandReads.IsHidden(5));
            Assert.False(RoadParallel.Background);
        }
        finally { go.Set(); StagedIslands.Drain(); CrossIslandReads.EndStaging(); }
    }

    /// <summary>The game going (StagedIslands.Stop) tells every island being built to stop before it waits for any (each ends here
    /// only once all have read their stop), and returns once all have ended; what they built stays hidden (no forgetting in the
    /// wait) until the session ends (End lets go of every hidden island). The line says when each island read its stop and
    /// when its work ended, and how long the game waited.</summary>
    [Fact]
    public void TheGameGoingStopsEveryIslandAtOnceAndForgetsNothing()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld()).WithZoneSystem().WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        DevBuild.IslandWorkers = 8;
        var log = scope.CaptureLog();
        const int Islands = 4;
        using var started = new System.Threading.CountdownEvent(Islands);
        using var told = new System.Threading.CountdownEvent(Islands);
        int endedAlone = 0;
        try
        {
            for (int tag = 5; tag < 5 + Islands; tag++)
                StagedIslands.Start(tag, _ => false, _ => false, StopsAfter(started, () =>
                {
                    told.Signal();
                    // Told one after another, each joined before the next is told, the first would wait here for the others' stops.
                    if (!told.Wait(Hang.Limit)) System.Threading.Interlocked.Increment(ref endedAlone);
                }));
            Hang.For(started, "the islands did not all start");
            StagedIslands.Stop();
            Assert.Equal(0, endedAlone);
            Assert.True(told.IsSet);
            Assert.Empty(StagedIslands.Building);
            Assert.All(Enumerable.Range(5, Islands), tag => Assert.True(CrossIslandReads.IsHidden(tag)));
            string line = Assert.Single(log, l => l.StartsWith($"Staged generation stopped for the game going: {Islands} island(s) being built stopped, the last ", StringComparison.Ordinal));
            Assert.All(Enumerable.Range(5, Islands), tag => Assert.Matches($"island {tag}: read its stop at [0-9]+ ms, ended at [0-9]+ ms", line));
            Assert.Contains("the game waited ", line);
            StagedIslands.End();
            Assert.All(Enumerable.Range(5, Islands), tag => Assert.False(CrossIslandReads.IsHidden(tag)));
        }
        finally { StagedIslands.End(); CrossIslandReads.EndStaging(); }
    }

    /// <summary>A background island's work for the tests of the game going: started (<paramref name="started"/> signalled), it
    /// waits for its stop, then for <paramref name="then"/> before its next stop check (the workers' own,
    /// StagedIslands.ThrowIfStopped, on a thread of its island) reads it.</summary>
    private static System.Action<System.Threading.CancellationToken> StopsAfter(System.Threading.CountdownEvent started, System.Action then) => stop =>
    {
        int tag = StagedIslands.Building.Single(a => a.Stop.Token == stop).Tag;
        started.Signal();
        stop.WaitHandle.WaitOne();
        then();
        CrossIslandReads.On(tag, () => { StagedIslands.ThrowIfStopped(); return 0; });
    };

    /// <summary>A logout or quit while islands are built in the background (StagedLogout) does not hold the frames: the islands are
    /// told to stop and the leaving waits, said on screen with the islands still stopping, its frames going on; asked again
    /// meanwhile it is the same leaving, but a quit replaces a waiting logout (quitting wins); once none still runs the frame lets
    /// it go on, once, and the shutdown's join (StagedIslands.Stop) then waits for nothing. The session ending meanwhile (End)
    /// leaves the leaving waiting, and the next frame lets it go on. With none being built the leaving goes on at once.</summary>
    [Fact]
    public void ALogoutWaitsForTheBackgroundIslandsWithItsFramesGoingOn()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld()).WithZoneSystem().WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        DevBuild.IslandWorkers = 8;
        var log = scope.CaptureLog();
        const int Islands = 3;
        using var started = new System.Threading.CountdownEvent(Islands);
        using var stops = new System.Threading.ManualResetEventSlim();
        int left = 0, runningAtTheShutdown = -1;
        try
        {
            Assert.False(StagedLogout.Waits(() => left++));
            Assert.Null(StagedLogout.Message);
            StagedIslands.End();

            for (int tag = 5; tag < 5 + Islands; tag++)
                StagedIslands.Start(tag, _ => false, _ => false, StopsAfter(started, () => Hang.For(stops, "the test did not let the islands stop")));
            Hang.For(started, "the islands did not all start");
            Assert.True(StagedLogout.Waits(() => { left++; StagedIslands.Stop(); }));
            // It returned with every island told and none ended (they are held until stops): the frame is not held.
            Assert.Equal(Islands, StagedIslands.StillStopping);
            Assert.True(StagedIslands.Building.All(a => a.Stop.IsCancellationRequested));
            Assert.Equal($"Saving road networks… {Islands} island(s) stopping", StagedLogout.Message);
            Assert.True(StagedLogout.Waits(() => left += 10));
            Assert.True(StagedLogout.Waits(() => { left += 100; runningAtTheShutdown = StagedIslands.StillStopping; StagedIslands.Stop(); }, quits: true));
            Assert.True(StagedLogout.Waits(() => left += 1000));
            for (int frame = 0; frame < 20; frame++) StagedLogout.Tick();
            Assert.Equal(0, left);
            stops.Set();
            Hang.Until(() => !StagedLogout.Waiting, "the logout did not go on once the islands had stopped", StagedLogout.Tick);
            Assert.Equal(100, left);
            Assert.Equal(0, runningAtTheShutdown);
            Assert.Null(StagedLogout.Message);
            string line = Assert.Single(log, l => l.StartsWith("Staged generation stopped for the game going", StringComparison.Ordinal));
            Assert.Contains("the game waited ", line);
            Assert.Contains(log, l => l.StartsWith("Leaving the world: the road work stopped in", StringComparison.Ordinal));

            // The session ends under a waiting logout (a world change, a run's failure or cancel): the logout still goes on,
            // and a quit still replaces a waiting logout after an earlier quit finished (s_quits was cleared).
            // The island is held until both have been asked: it still stops, so they wait.
            StagedIslands.End();
            stops.Reset();
            using var again = new System.Threading.CountdownEvent(1);
            StagedIslands.Start(9, _ => false, _ => false, StopsAfter(again, () => Hang.For(stops, "the test did not let the island stop")));
            Hang.For(again, "the island did not start");
            Assert.True(StagedLogout.Waits(() => left++));
            Assert.True(StagedLogout.Waits(() => left += 10, quits: true));
            stops.Set();
            StagedIslands.End();
            Assert.True(StagedLogout.Waiting);
            StagedLogout.Tick();
            Assert.Equal(110, left);
            Assert.False(StagedLogout.Waiting);
        }
        finally { stops.Set(); StagedIslands.End(); CrossIslandReads.EndStaging(); }
    }

    /// <summary>An island the run left for later, built off the main thread after its first network (StagedIslands.StartLater,
    /// GenerationWork.BuildLater) under its own number and in the all-first pricing mode, is published once its work ends (StagedIslands.Finish): shown, off the
    /// queue, the attempt let go of. One that failed is forgotten by its tag, said with where road_regen_islands builds it
    /// again, off the queue, never shown.</summary>
    [Fact]
    public async System.Threading.Tasks.Task AnIslandLeftForLaterIsPublishedOnceBuiltOrForgottenAndSaidWhenItFailed()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld()).WithZoneSystem().WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        var world = new HalfMistWorld();
        var work = Work(world, 2, (IslandOf(new Vector2Int(-1, 0)), 0), (IslandOf(new Vector2Int(-3, 0)), 0), (IslandOf(new Vector2Int(-5, 0)), 0));
        work.Later = new HashSet<int> { 1, 2 };
        var log = scope.CaptureLog();
        try
        {
            work.Compute();
            var attempt = StagedIslands.StartLater(work, 1);
            Assert.True(CrossIslandReads.IsHidden(2));
            await attempt.Work;
            // The one island running: its pricing takes the workers it has (the background half), as a lone island's does.
            Assert.Equal(1, RoadParallel.IslandsRunning);
            Assert.Equal(RoadParallel.IslandWorkers, RoadParallel.PricingWorkers);
            Assert.True(StagedIslands.Finish(work, attempt));
            // A background island says its end in the log; the panel's finished rows are the run's own islands.
            Assert.DoesNotContain(work.Finished, f => f.detail.StartsWith("island 2:", StringComparison.Ordinal));
            Assert.Contains(log, l => l.Contains("Staged island 2:"));
            Assert.False(CrossIslandReads.IsHidden(2));
            Assert.Null(StagedIslands.Running);
            Assert.False(RoadParallel.Background);
            Assert.Equal(new[] { 2 }, work.Later);
            Assert.Contains(log, l => l.Contains("Staged island 2 (id"));

            // Its body noted it failed (a whole world's island ends alone): forgotten, said, never shown.
            var failing = StagedIslands.StartLater(work, 2);
            await failing.Work;
            work.FailedIslands.Enqueue((3, work.Islands[2].Island, new InvalidOperationException("stubbed fault")));
            Assert.True(StagedIslands.Finish(work, failing));
            Assert.Empty(work.Later);
            Assert.False(CrossIslandReads.IsHidden(3));
            Assert.Null(StagedIslands.Running);
            Assert.Contains(log, l => l.Contains("road_regen_islands") && l.Contains("stubbed fault"));
            Assert.DoesNotContain(log, l => l.Contains("Staged island 3 (id") && l.Contains("published"));
        }
        finally { StagedIslands.Drain(); CrossIslandReads.EndStaging(); }
    }

    /// <summary>Three flat Meadows islands separated by sea: starter island on the west (x = -1800), middle island
    /// (x = 1800) and far east island (x = 4200), for manual-road-vs-staged-queue tests.</summary>
    private sealed class ThreeIslands : WorldGenerator
    {
        private static bool Land(float x, float z) => Math.Abs(z) < 400
            && (Math.Abs(x + 1800) < 400 || Math.Abs(x - 1800) < 400 || Math.Abs(x - 4200) < 400);
        public override float GetHeight(float x, float z) => Land(x, z) ? 45f : -50f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            Land(x, z) ? Heightmap.Biome.Meadows : Heightmap.Biome.Ocean;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = width = 0; }
    }

    private static (ValheimWorldScope scope, TestConfig config, Terminal console, RoadRules rules) StartThreeIslandStagedWorld()
    {
        var scope = new ValheimWorldScope()
            .WithWorld(new ThreeIslands()).WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true).WithCommands().WithCheats();
        var config = new TestConfig();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        DevBuild.GenerateOnLoad = true;
        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 100;
        DevBuild.IslandWorkers = 2;
        foreach (var (name, x, z) in new[]
        {
            ("StartTemple", -1800f, 0f), ("WoodVillage1", -1600f, 150f),
            ("Eikthyrnir", 1750f, 0f), ("WoodVillage1", 1950f, 150f), ("WoodVillage1", 1650f, -150f),
            ("WoodVillage1", 4150f, 0f), ("WoodVillage1", 4350f, 150f),
        })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_position = new Vector3(x, 45f, z),
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 12 },
            });
        RoadLifecycleManager.OnZoneSystemStart(ZoneSystem.instance!);
        RoadNetworkGenerator.MarkLocationsReady();
        ManualRoadCommands.Register();
        RoadRules staged = RoadRules.FromConfig();
        Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
        RoadLifecycleManager.RunToEndForTests();
        Assert.True(StagedIslands.Holds);
        Assert.Equal(2, StagedIslands.Left);
        return (scope, config, new Terminal(), staged);
    }

    private static string[] RunConsole(Terminal console, string line)
    {
        int from = console.Output.Count;
        console.TryRunCommand(line);
        return console.Output.Skip(from).ToArray();
    }

    /// <summary>Requesting a manual road on a finished island while a background island is actively building pauses the
    /// background island at its checkpoint, drains its hidden state, runs and commits the manual road cleanly, and then
    /// automatically resumes background generation from the preserved checkpoint until all islands finish.</summary>
    [Fact]
    public void AManualRoadOnAFinishedIslandPausesBackgroundIslandsAtTheirCheckpointCommitsAndResumesThem()
    {
        var (scope, config, console, staged) = StartThreeIslandStagedWorld();
        string ckptDir = Path.Combine(Path.GetTempPath(), "roads-staged-manual-" + Guid.NewGuid().ToString("N"));
        using var firstCheckpointWritten = new ManualResetEventSlim();
        using var releaseWriter = new ManualResetEventSlim();
        var replacedNumbers = new List<(int tag, int number)>();
        var savedOffMainThread = ManualRoadCommands.OffMainThread;
        try
        {
            var stamp = new CheckpointStore.Stamp(1, 2, StagedQueueRecord.RulesHash(staged), CheckpointStore.ThisBuild);
            CheckpointWriter.Open(new CheckpointStore(ckptDir, stamp), loaded: null);
            int pausedTag = 0;
            CheckpointStore.StepForTests = (step, kept) =>
            {
                if (step != "replaced") return;
                lock (replacedNumbers) replacedNumbers.Add((kept.Tag, kept.Number));
                if (pausedTag == 0)
                {
                    pausedTag = kept.Tag;
                    firstCheckpointWritten.Set();
                    // Hold the writer thread right after checkpoint 1 is durably on disk so the island worker stays in flight
                    // (waiting on job.Done.Wait(stop)) until PauseForManualRoad cancels its token.
                    Hang.For(releaseWriter, "the test did not let the writer go on");
                }
            };
            ManualRoadCommands.OffMainThread = ManualRoads.RunOffMainThread;
            var log = scope.CaptureLog();
            int appendsBefore = RoadSpatialGrid.AppendCount;

            // Start the first background island and wait until it has written checkpoint #1 and is still in flight.
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Assert.NotEmpty(StagedIslands.Building);
            Hang.For(firstCheckpointWritten, "background island never wrote checkpoint 1");
            Assert.NotEmpty(StagedIslands.Building);
            Assert.False(ManualRoads.Admits);

            StagedIslands.Attempt paused = StagedIslands.Building.First(a => a.Tag == pausedTag);
            Assert.Null(paused.Stopping);

            // Run road_connect on the finished west starter island while the background island is actively building.
            int outFrom = console.Output.Count;
            string[] immediate = RunConsole(console, "road_connect -1900 -100");
            Assert.Single(immediate);
            Assert.Contains($"Pausing background island {pausedTag} at its checkpoint", immediate[0]);
            Assert.True(ManualRoads.Busy);
            Assert.True(ManualRoads.WaitingForStaged);
            Assert.Contains("pausing for a manual road", StagedIslands.Status);
            Assert.Equal("pausing for a manual road", paused.Stopping);
            // A second manual road command while waiting is cleanly told one is already running.
            Assert.Equal(new[] { ManualRoads.SearchBusy }, RunConsole(console, "road_connect -1900 -120"));

            // Unblock the writer thread now that the worker has been told to stop; step frames until the manual road finishes.
            releaseWriter.Set();
            Hang.Until(() => !ManualRoads.Busy && !ManualRoads.WaitingForStaged, "the manual road did not end", () =>
            {
                StagedIslands.Tick(Array.Empty<(float x, float z)>());
                ManualRoads.Tick();
            });
            string[] allOut = console.Output.Skip(outFrom).ToArray();
            Assert.Contains(allOut, l => l.StartsWith("Trying to build a road from -1900, -100", StringComparison.Ordinal));
            Assert.Contains(allOut, l => l.StartsWith("Road added: ", StringComparison.Ordinal));
            Assert.Equal(appendsBefore + 1, RoadSpatialGrid.AppendCount);
            Assert.Contains(log, l => l.Contains($"Staged island {pausedTag} paused at its checkpoint for a manual road"));

            // Background generation resumes automatically on subsequent frames and finishes all remaining islands.
            Hang.Until(() => !StagedIslands.Holds, "the queue did not end", () => StagedIslands.Tick(Array.Empty<(float x, float z)>()));
            Assert.Equal(appendsBefore + 3, RoadSpatialGrid.AppendCount); // 1 manual road + 2 staged islands.
            // What the status says of the queue once it is done: its islands, those built, and the time they were being built, which stands.
            Assert.Equal((3, 0, 2), (StagedIslands.LastKnownTotalIslands, StagedIslands.LastKnownFailedIslands, StagedIslands.SessionCompletedIslands));
            double built = StagedIslands.SessionElapsedSeconds;
            Assert.True(built > 0);
            Thread.Sleep(20);
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Assert.Equal(built, StagedIslands.SessionElapsedSeconds);
            // The paused island built on from checkpoint #1 (its pricing, written again under that number until it is done, then the next).
            lock (replacedNumbers)
            {
                int[] forPaused = replacedNumbers.Where(r => r.tag == pausedTag).Select(r => r.number).ToArray();
                Assert.True(forPaused.Length >= 2, $"expected resumed checkpoints for island {pausedTag}, saw [{string.Join(", ", forPaused)}]");
                Assert.Equal(1, forPaused[0]);
                Assert.Equal(new[] { 1, 2 }, forPaused.Distinct().Take(2));
                Assert.Equal(forPaused.OrderBy(n => n), forPaused);
                Assert.Contains(log, l => l.Contains($"Staged island {pausedTag} builds on from its checkpoint 1"));
            }
            // Roads exist on all three islands (west + manual road, middle, far east).
            var allPoints = RoadSpatialGrid.SnapshotAllRoadPoints();
            Assert.Contains(allPoints, p => p.p.x < -1400f);
            Assert.Contains(allPoints, p => p.p.x > 1400f && p.p.x < 2200f);
            Assert.Contains(allPoints, p => p.p.x > 3800f);
        }
        finally
        {
            releaseWriter.Set();
            CheckpointStore.StepForTests = null;
            ManualRoadCommands.OffMainThread = savedOffMainThread;
            StagedIslands.End();
            CheckpointWriter.Close();
            if (ZoneSystem.instance != null) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
            RoadNetworkGenerator.Reset();
            config.Dispose();
            scope.Dispose();
            try { Directory.Delete(ckptDir, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>A manual road on the finished island, and an island held in its build: <paramref name="test"/> is handed the console, the road and what lets
    /// that island stop and the frames go on until no command waits.</summary>
    private static void WhileAnIslandIsBuilt(Func<NetworkDeltaCommit, NetworkDeltaCommit> road, Action<Terminal, NetworkDeltaCommit, Action> test)
    {
        var (scope, config, console, _) = StartThreeIslandStagedWorld();
        using var started = new ManualResetEventSlim();
        using var letStopFinish = new ManualResetEventSlim();
        var savedOffMainThread = ManualRoadCommands.OffMainThread;
        int entered = 0;
        try
        {
            RoadNetworkCommitLog.Reset();
            RunConsole(console, "road_connect -1900 -100");
            NetworkDeltaCommit built = road(RoadNetworkCommitLog.LatestRevertibleManualCommit()!);
            StagedIslands.BeforeLaterBuildForTests = () =>
            {
                if (Interlocked.Increment(ref entered) != 1) return;
                started.Set();
                Hang.For(letStopFinish, "the test did not let the island stop");
                StagedIslands.ThrowIfStopped();
            };
            ManualRoadCommands.OffMainThread = ManualRoads.RunOffMainThread;
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Hang.For(started, "no island was being built");
            _letStop = letStopFinish.Set;
            test(console, built, () =>
            {
                letStopFinish.Set();
                Hang.Until(() => !ManualRoads.Busy, "the undo did not end", Frame);
            });
        }
        finally
        {
            letStopFinish.Set();
            StagedIslands.BeforeLaterBuildForTests = null;
            ManualRoadCommands.OffMainThread = savedOffMainThread;
            StagedIslands.End();
            RoadNetworkSync.Register(_ => default);
            RoadNetworkSync.Reset();
            if (ZoneSystem.instance != null) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
            RoadNetworkGenerator.Reset();
            config.Dispose();
            scope.Dispose();
        }
    }

    private static Action? _letStop;

    private static void Frame() { StagedIslands.Tick(Array.Empty<(float x, float z)>()); ManualRoads.Tick(); }

    /// <summary>An undo changes what an island built on a worker reads, so it waits as a manual road does: the island is paused, the road is torn up once it
    /// has stopped, and it builds on after. One that is refused anyway pauses nothing. The world goes on for its players meanwhile, a second command is
    /// told what waits, and road_mark cancel stops it. Where something of the road cannot be put back the undo stands all the same: clients are told, it is
    /// not done twice, and the rest goes on.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AnUndoPausesBackgroundIslandsAsAManualRoadDoes(bool cancelled, bool fails) => WhileAnIslandIsBuilt(
        built => !fails ? built : RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.ManualRoad, AdditionIndex = 900, Label = "broken", AddedWalkOns = null! }),
        (console, road, finish) =>
    {
        int appendsBefore = RoadSpatialGrid.AppendCount, version = RoadSpatialGrid.RoadNetworkVersion;
        var building = Assert.Single(StagedIslands.Building);
        Assert.False(RoadNetworkCommitLog.TryRevertCommit(road.CommitId, RoadRules.Plain, out _, out string refused));
        Assert.Equal(StagedIslands.ManualRoadRefusal, refused);
        Assert.StartsWith("Undo refused: ", Assert.Single(RunConsole(console, "road_undo 9999")));
        Assert.False(building.Stop.IsCancellationRequested);

        Assert.Contains($"Pausing background island {building.Tag} at its checkpoint", Assert.Single(RunConsole(console, "road_undo last")));
        Assert.True(ManualRoads.Busy);
        Assert.True(building.KeepCheckpoints);
        Assert.False(road.IsReverted);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        foreach (string second in new[] { "road_undo last", "road_connect -1900 -120" })
            Assert.StartsWith("An undo is waiting", Assert.Single(RunConsole(console, second)));
        if (cancelled) Assert.StartsWith("Stopping the undo", Assert.Single(RunConsole(console, "road_mark cancel")));
        // A player comes in while it waits.
        RoadNetworkSync.Register(_ => PeerFormat.Ours);
        ZNet.instance.Peers[2] = new ZNetPeer();
        SyncPump.Publish();
        var sent = Jotunn.Managers.NetworkManager.Instance.Rpcs[RoadNetworkSync.RpcName].Sent;
        int told = sent.Count;
        Assert.NotEqual(0, told);
        finish();
        string said = Assert.Single(console.Output, l => l.StartsWith(cancelled ? "Undo cancelled" : $"Reverted commit #{road.CommitId} ", StringComparison.Ordinal));
        Assert.Equal(fails, said.Contains("could not be put back"));
        Assert.Equal(!cancelled, road.IsReverted);
        Assert.Equal(cancelled, version == RoadSpatialGrid.RoadNetworkVersion);
        SyncPump.Deliver();
        Assert.Equal(cancelled, told == sent.Count);
        if (!cancelled)
        {
            Assert.True(RoadNetworkGenerator.NetworkDirty);
            Assert.Contains(RoadNetworkCommitLog.GetCommits(), c => c.RevertedCommitId == road.CommitId);
            Assert.Contains("already been reverted", Assert.Single(RunConsole(console, $"road_undo {road.CommitId}")));
        }
        Hang.Until(() => !StagedIslands.Holds, "the queue did not end", Frame);
        Assert.Equal(appendsBefore + (cancelled ? 2 : 3), RoadSpatialGrid.AppendCount); // the undo and both islands
    });

    /// <summary>A player's own undo waits for the islands as an admin's does: told that it waits, it is answered once, and paid back once the road is
    /// gone; stopped, the road stands and nothing is paid. The world goes on for the players.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APlayersUndoWaitsForBackgroundIslands(bool cancelled) => WhileAnIslandIsBuilt(built => built, (console, road, finish) =>
    {
        PlayerRoadLedger.RecordCommit("player:1", "island", default, default, 60f, 0, 0, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), road.CommitId, "Wood:5");
        var said = new List<string>();
        var answers = new List<(bool torn, string text)>();
        int paid = 0;
        void Ask() => PlayerRoadAdmission.UndoLast("player:1", said.Add, _ => { Assert.True(road.IsReverted); paid++; return true; }, (torn, text) => answers.Add((torn, text)));
        Ask();
        Assert.Equal(PlayerRoadAdmission.UndoWaits, Assert.Single(said));
        Assert.Empty(answers);
        Assert.False(road.IsReverted);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Ask();
        Assert.False(Assert.Single(answers).torn);
        answers.Clear();
        if (cancelled) RunConsole(console, "road_mark cancel");
        finish();
        Assert.Equal(!cancelled, Assert.Single(answers).torn);
        Assert.Equal((!cancelled, cancelled ? 0 : 1), (road.IsReverted, paid));
        Assert.Single(said);
        Hang.Until(() => !StagedIslands.Holds, "the queue did not end", Frame);
    });

    /// <summary>A player's road the server verified is built once the islands have paused, with the world going on for the players meanwhile; stopped,
    /// it is refused.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APlayersRoadWaitsForBackgroundIslands(bool cancelled) => WhileAnIslandIsBuilt(built => built, (console, _, finish) =>
    {
        int built = 0;
        var refused = new List<RoadExtensionRefusal>();
        void Build()
        {
            Assert.True(ManualRoads.Admits);
            built++;
        }
        PlayerRoadAdmission.Build(default, Build, refused.Add);
        Assert.True(ManualRoads.WaitingForStaged);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.Equal((0, 0), (built, refused.Count));
        PlayerRoadAdmission.Build(default, Build, refused.Add);
        Assert.Equal(RoadExtensionMessages.ServerBusy().Message, Assert.Single(refused).Message);
        if (cancelled) RunConsole(console, "road_mark cancel");
        finish();
        Assert.Equal(cancelled ? (0, 2) : (1, 1), (built, refused.Count));
        Hang.Until(() => !StagedIslands.Holds, "the queue did not end", Frame);
    });

    /// <summary>What a player's road is paid with is fetched once the islands have paused, and they stay paused, however many frames that takes, until it is built or is not
    /// to be; then they go on. The world is not held for it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheIslandsWaitUntilAPlayersRoadIsPaidFor(bool pays) => WhileAnIslandIsBuilt(built => built, (console, _, finish) =>
    {
        int built = 0;
        Action<bool>? paid = null;
        var said = new List<string>();
        var refused = new List<RoadExtensionRefusal>();
        PlayerRoadAdmission.Build(default, () => { Assert.True(ManualRoads.Admits); built++; }, refused.Add, said.Add, answer => paid = answer);
        Assert.Equal(PlayerRoadAdmission.RoadWaits, Assert.Single(said));
        Assert.Null(paid);
        StagedIslands.BeforeLaterBuildForTests = null;
        _letStop!();
        Hang.Until(() => paid != null, "it was never paid for", Frame);
        for (int frame = 0; frame < 20; frame++) Frame();
        Assert.Empty(StagedIslands.Building);
        Assert.True(ManualRoads.Busy);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        paid!(pays);
        Assert.Equal((pays ? 1 : 0, false), (built, ManualRoads.Busy));
        Assert.Empty(refused);
        finish();
        Hang.Until(() => !StagedIslands.Holds, "the queue did not end", Frame);
    });

    /// <summary>What players do on a road's ground while its undo waits for the islands is theirs: a forced undo takes with it what stood when it was given, and
    /// that stays; one not forced is refused for it, as at any time.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorkDoneWhileAnUndoWaitsForTheIslandsStays(bool forced)
    {
        TerrainComp zone = null!;
        int early = -1, late = -1;
        void Dig(int vertex)
        {
            zone.m_modifiedHeight[vertex] = true;
            zone.m_levelDelta[vertex] -= 1f;
            zone.Save();
        }
        WhileAnIslandIsBuilt(built =>
        {
            Heightmap loaded = Heightmap.CreateForZone(new Vector2s(-30, -2), 64, true);
            Heightmap.s_heightmaps.Add(loaded);
            zone = loaded.m_terrainComp!;
            RoadTerrainModifier.ApplyAdditionsToLoadedZones();
            var changed = WrittenGround.Read(zone.m_nview.GetZDO())!.At.Where(at => at.Value.Count == 1 && at.Value[0].ChangedBy(built.AdditionIndex)).Select(at => at.Key).OrderBy(v => v).ToList();
            (early, late) = (changed.First(), changed.Last());
            Assert.True(late - early > 200);
            return built;
        }, (console, road, finish) =>
        {
            float before = WrittenGround.Read(zone.m_nview.GetZDO())!.At[early][0].Before.Level;
            if (forced) Dig(early);
            Assert.Contains("Pausing background island", Assert.Single(RunConsole(console, forced ? "road_undo last force" : "road_undo last")));
            Dig(late);
            float dug = zone.m_levelDelta[late];
            finish();
            Assert.Contains(console.Output, l => l.StartsWith(forced ? "Reverted commit" : "Undo refused: " + RoadNetworkCommitLog.EarthworksText, StringComparison.Ordinal));
            Assert.Equal(forced, road.IsReverted);
            Assert.Equal(dug, zone.m_levelDelta[late]);
            if (!forced) return;
            Assert.Equal(before, zone.m_levelDelta[early]);
            Assert.Contains(console.Output, l => l.Contains(" 1 spot(s) players had dug"));
        });
    }

    /// <summary>Requesting a manual road on a still-waiting island OR the currently-building island is still refused cleanly
    /// via ManualRoadRefusalOn without pausing or cancelling the background island.</summary>
    [Fact]
    public void AManualRoadOnAWaitingOrBuildingIslandIsRefusedWithoutPausingBackgroundGeneration()
    {
        var (scope, config, console, _) = StartThreeIslandStagedWorld();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var savedOffMainThread = ManualRoadCommands.OffMainThread;
        try
        {
            StagedIslands.BeforeLaterBuildForTests = () =>
            {
                started.Set();
                Hang.For(release, "the test did not let the island go on");
            };
            ManualRoadCommands.OffMainThread = ManualRoads.RunOffMainThread;

            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Hang.For(started, "no island was being built");
            var building = Assert.Single(StagedIslands.Building);
            // Identify which coordinates belong to the currently-building island vs the still-waiting island.
            Vector2 middleAt = new(1800f, 50f), farAt = new(4200f, 50f);
            Vector2 onBuilding = building.OnLand(middleAt) ? middleAt : farAt;
            Vector2 onWaiting = building.OnLand(middleAt) ? farAt : middleAt;
            int appendsBefore = RoadSpatialGrid.AppendCount;

            foreach (var (label, p) in new[] { ("building", onBuilding), ("waiting", onWaiting) })
            {
                string[] connectOut = RunConsole(console, FormattableString.Invariant($"road_connect {p.x:F0} {p.y:F0}"));
                Assert.Single(connectOut);
                Assert.StartsWith("Road not added: This island is still waiting for background road generation", connectOut[0]);

                string[] pathOut = RunConsole(console, FormattableString.Invariant($"road_path {p.x:F0},{p.y:F0} {p.x + 60:F0},{p.y:F0}"));
                Assert.Single(pathOut);
                Assert.StartsWith("Road not added: This island is still waiting for background road generation", pathOut[0]);

                RunConsole(console, "road_mark clear");
                RunConsole(console, FormattableString.Invariant($"road_mark add {p.x:F0} {p.y:F0}"));
                RunConsole(console, FormattableString.Invariant($"road_mark add {p.x + 60:F0} {p.y:F0}"));
                string[] markOut = RunConsole(console, "road_mark build");
                Assert.Single(markOut);
                Assert.StartsWith("Road not added: This island is still waiting for background road generation", markOut[0]);
                Assert.False(ManualRoads.Busy, label);
                Assert.False(ManualRoads.WaitingForStaged, label);
            }

            // The background island was NEVER cancelled or asked to pause.
            Assert.Same(building, Assert.Single(StagedIslands.Building));
            Assert.False(building.Stop.IsCancellationRequested);
            Assert.False(building.KeepCheckpoints);
            Assert.Equal(appendsBefore, RoadSpatialGrid.AppendCount);
        }
        finally
        {
            release.Set();
            StagedIslands.BeforeLaterBuildForTests = null;
            ManualRoadCommands.OffMainThread = savedOffMainThread;
            StagedIslands.End();
            if (ZoneSystem.instance != null) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
            RoadNetworkGenerator.Reset();
            config.Dispose();
            scope.Dispose();
        }
    }

    /// <summary>Cancelling with road_mark cancel while waiting for a background island to pause aborts cleanly without adding
    /// a road and lets background staged generation resume and finish.</summary>
    [Fact]
    public void CancellingWhileWaitingForBackgroundIslandToPauseAbortsCleanlyAndResumesGeneration()
    {
        var (scope, config, console, _) = StartThreeIslandStagedWorld();
        using var started = new ManualResetEventSlim();
        using var letStopFinish = new ManualResetEventSlim();
        var savedOffMainThread = ManualRoadCommands.OffMainThread;
        int entered = 0;
        try
        {
            StagedIslands.BeforeLaterBuildForTests = () =>
            {
                if (Interlocked.Increment(ref entered) == 1)
                {
                    started.Set();
                    Hang.For(letStopFinish, "the test did not let the island stop");
                    StagedIslands.ThrowIfStopped();
                }
            };
            ManualRoadCommands.OffMainThread = ManualRoads.RunOffMainThread;
            int appendsBefore = RoadSpatialGrid.AppendCount;

            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Hang.For(started, "no island was being built");
            var building = Assert.Single(StagedIslands.Building);

            string[] pauseOut = RunConsole(console, "road_connect -1900 -100");
            Assert.Single(pauseOut);
            Assert.Contains($"Pausing background island {building.Tag} at its checkpoint", pauseOut[0]);
            Assert.True(ManualRoads.WaitingForStaged);
            Assert.True(ManualRoads.Busy);
            Assert.True(building.Stop.IsCancellationRequested);
            Assert.True(building.KeepCheckpoints);

            // Cancel while the background island has not finished stopping yet.
            Assert.Equal(new[] { ManualRoads.CancelAsked }, RunConsole(console, "road_mark cancel"));
            int outBeforeTick = console.Output.Count;
            ManualRoads.Tick();
            Assert.Equal(new[] { ManualRoads.CancelledSaid }, console.Output.Skip(outBeforeTick).ToArray());
            Assert.False(ManualRoads.WaitingForStaged);
            Assert.False(ManualRoads.Busy);
            Assert.Equal(appendsBefore, RoadSpatialGrid.AppendCount);

            // Release the background worker; staged generation drains the paused attempt and automatically resumes to completion.
            letStopFinish.Set();
            Hang.Until(() => !StagedIslands.Holds, "the queue did not end", () =>
            {
                StagedIslands.Tick(Array.Empty<(float x, float z)>());
                ManualRoads.Tick();
            });
            // Only the 2 staged islands appended; no manual road was added after cancelling.
            Assert.Equal(appendsBefore + 2, RoadSpatialGrid.AppendCount);
            Assert.DoesNotContain(console.Output, l => l.StartsWith("Road added:", StringComparison.Ordinal));
            var allPoints = RoadSpatialGrid.SnapshotAllRoadPoints();
            Assert.Contains(allPoints, p => p.p.x > 1400f && p.p.x < 2200f);
            Assert.Contains(allPoints, p => p.p.x > 3800f);
        }
        finally
        {
            letStopFinish.Set();
            StagedIslands.BeforeLaterBuildForTests = null;
            ManualRoadCommands.OffMainThread = savedOffMainThread;
            StagedIslands.End();
            if (ZoneSystem.instance != null) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
            RoadNetworkGenerator.Reset();
            config.Dispose();
            scope.Dispose();
        }
    }

    /// <summary>Two Meadows islands each bisected near z = 0 by a crossable river (connected at the far north/south ends
    /// so IslandDetector keeps each island whole while the pathfinder bridges the river), for end-to-end verification of
    /// worker pre-solving and incremental StructurePlans publishing.</summary>
    private sealed class TwoRiverIslands : WorldGenerator
    {
        private static bool OnIsland(float x, float z, out float dx)
        {
            if (Math.Abs(z) < 400f)
            {
                if (Math.Abs(x + 1800f) < 400f) { dx = Math.Abs(x + 1800f); return true; }
                if (Math.Abs(x - 1800f) < 400f) { dx = Math.Abs(x - 1800f); return true; }
            }
            dx = 0f;
            return false;
        }
        public override float GetHeight(float x, float z)
        {
            if (!OnIsland(x, z, out float dx)) return 0f;
            if (dx < 10f) return 27.5f;
            return 32.5f;
        }
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            OnIsland(x, z, out _) ? Heightmap.Biome.Meadows : Heightmap.Biome.Ocean;
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            if (OnIsland(x, z, out float dx) && dx < 20f)
            {
                weight = Mathf.Clamp01(1f - dx / 20f);
                width = weight > 0f ? 28f : 0f;
            }
            else { weight = width = 0f; }
        }
        public override int GetSeed() => 78;
    }

    /// <summary>Publishing a background staged island into a warm StructurePlans cache uses the worker's precomputed
    /// burial settlement, structure reach, and planned pieces without invalidating already-cached islands or solving
    /// bridges on the main thread, producing bit-identical plans to a cold rebuild.</summary>
    [Fact]
    public async System.Threading.Tasks.Task StagedIslandPublishPreservesWarmPlansWithZeroMainThreadBridgeSolvingAndMatchesColdRebuild()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new TwoRiverIslands()).WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true);
        using var config = new TestConfig();
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        DevBuild.GenerateOnLoad = true;
        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 100;
        DevBuild.IslandWorkers = 2;
        try
        {
            foreach (var (name, x, z) in new[]
            {
                ("StartTemple", -1900f, 0f), ("WoodVillage1", -1700f, 0f), ("WoodFarm1", -1700f, 90f),
                ("Eikthyrnir", 1700f, 0f), ("WoodVillage1", 1900f, 0f), ("WoodFarm1", 1900f, 90f),
            })
                TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
                {
                    m_position = new Vector3(x, 33f, z),
                    m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 12 },
                });
            RoadLifecycleManager.OnZoneSystemStart(ZoneSystem.instance!);
            RoadNetworkGenerator.MarkLocationsReady();
            RoadRules staged = RoadRules.FromConfig();
            Assert.True(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(staged, NetworkCutoff.Next.Nothing, hosted: false)));
            RoadLifecycleManager.RunToEndForTests();
            Assert.True(StagedIslands.Holds);
            Assert.Equal(1, StagedIslands.Left);

            // Warm StructurePlans on the starter island and record starter-only baseline.
            int starterPieces = StructurePlans.TotalPlannedPieces;
            Assert.True(starterPieces > 0, $"expected starter island bridge pieces (points={RoadSpatialGrid.StoredPointRecords}, crossings={RoadNetworkGenerator.CrossingsSnapshot().Count}, stairs={StairStructures.Runs.Count})");
            int buildsBefore = StructurePlans.Builds;

            // Start the background island and wait until its worker completes (including PrepareStagedPublish).
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            StagedIslands.Attempt attempt = Assert.Single(StagedIslands.Building);
            await attempt.Work;
            Assert.True(attempt.Work.IsCompleted);
            Assert.NotNull(attempt.Prepared);

            // Publish on the main thread: zero full plan rebuilds, zero main-thread bridge solves.
            int bridgeSolvesBeforePublish = BridgeStructures.Solves;
            StagedIslands.Tick(Array.Empty<(float x, float z)>());
            Assert.Equal(buildsBefore, StructurePlans.Builds);
            Assert.Equal(bridgeSolvesBeforePublish, BridgeStructures.Solves);
            Assert.True(StructurePlans.TotalPlannedPieces > starterPieces, "expected staged island bridge pieces to enter warm plans");

            // Snapshot warm incrementally-merged plans, then invalidate and compare bit-for-bit against a cold rebuild.
            var incremental = new Dictionary<Vector2s, List<StructurePiece>>();
            foreach (Vector2s zone in StructurePlans.PlannedZones)
                incremental[zone] = new List<StructurePiece>(StructurePlans.PlanFor(zone)!);

            StructurePlans.InvalidatePlans();
            var cold = new Dictionary<Vector2s, List<StructurePiece>>();
            foreach (Vector2s zone in StructurePlans.PlannedZones)
                cold[zone] = new List<StructurePiece>(StructurePlans.PlanFor(zone)!);

            Assert.Equal(cold.Keys.OrderBy(z => z.x).ThenBy(z => z.y), incremental.Keys.OrderBy(z => z.x).ThenBy(z => z.y));
            foreach (Vector2s zone in cold.Keys)
            {
                List<StructurePiece> exp = cold[zone], act = incremental[zone];
                Assert.Equal(exp.Count, act.Count);
                for (int i = 0; i < exp.Count; i++)
                {
                    Assert.Equal(exp[i].Prefab, act[i].Prefab);
                    Assert.Equal(exp[i].Kind, act[i].Kind);
                    Assert.Equal(FloatBitsOf(exp[i].Position.x), FloatBitsOf(act[i].Position.x));
                    Assert.Equal(FloatBitsOf(exp[i].Position.y), FloatBitsOf(act[i].Position.y));
                    Assert.Equal(FloatBitsOf(exp[i].Position.z), FloatBitsOf(act[i].Position.z));
                    Assert.Equal(FloatBitsOf(exp[i].YawDegrees), FloatBitsOf(act[i].YawDegrees));
                    Assert.Equal(FloatBitsOf(exp[i].HealthFraction), FloatBitsOf(act[i].HealthFraction));
                    Assert.Equal(exp[i].Kit, act[i].Kit);
                    Assert.Equal(
                        exp[i].StructureZones?.OrderBy(z => z.x).ThenBy(z => z.y).ToArray(),
                        act[i].StructureZones?.OrderBy(z => z.x).ThenBy(z => z.y).ToArray());
                }
            }
        }
        finally
        {
            StagedIslands.End();
            if (ZoneSystem.instance != null) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
            RoadNetworkGenerator.Reset();
        }
    }

    private static int FloatBitsOf(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
}
