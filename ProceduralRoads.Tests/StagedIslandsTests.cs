using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// Staged generation's first load (StagedIslands, RoadNetworkGenerator.GenerationWork.Later and Plan): which
/// first network stages, which chosen islands wait, and that a waiting island changes neither the numbers nor the pitch shares
/// of the islands built.
/// </summary>
public class StagedIslandsTests : IDisposable
{
    private readonly int _workers = RoadParallel.Configured;

    // Islands started here without a queue taking their session (StagedIslands.StartLater) leave the background budget made
    // at their first start; no Release ends it (RoadParallel.EndBudget), so the class does.
    public void Dispose() { RoadParallel.EndBudget(); RoadParallel.Configured = _workers; }

    private const float Cell = 100f;

    /// <summary>An island of <paramref name="cells"/>, <see cref="Cell"/> metres each, cell (0, 0) at the world's origin.</summary>
    private static Island IslandOf(params Vector2Int[] cells) => new()
    {
        CellSize = Cell, WorldOffset = 0f, Cells = cells.ToList(), CellCount = cells.Length,
        Min = new Vector2(cells.Min(c => c.x) * Cell, cells.Min(c => c.y) * Cell),
        Max = new Vector2(cells.Max(c => c.x) * Cell, cells.Max(c => c.y) * Cell),
    };

    /// <summary>The first-load policy: a hosted world (single player, or a player hosting) always stages
    /// and is offered Play now, whatever the flag; a dedicated server stages only with the flag and is never offered Play now; no
    /// first load built through land explored before stages, so a hosted IncludeExplored load builds everything
    /// first and offers nothing, while a new-land-only answer over explored land stages as a fresh world does. A saved queue is
    /// no row here: it always resumes, whatever the flag (IslandSetRegenerationTests.
    /// ADedicatedServerFinishesASavedQueueWhateverTheFlagAndItsFirstLoadWithTheFlagOffStagesNothing). A client never gets here
    /// (RoadLifecycleManager.HoldsTheNetwork, test GenerationProgressTests.SpawnFallbackDoesNotGenerateForJoinedClient), nor a
    /// skipped world (ExistingWorldFirstLoadTests).</summary>
    [Theory]
    //          hosted flag   cutoff             staged playNow
    [InlineData(true,  false, "nothing",         true,  true)]
    [InlineData(true,  true,  "nothing",         true,  true)]
    [InlineData(true,  false, "newZonesOnly",    true,  true)]
    [InlineData(true,  true,  "includeExplored", false, false)]
    [InlineData(false, false, "nothing",         false, false)]
    [InlineData(false, false, "newZonesOnly",    false, false)]
    [InlineData(false, true,  "nothing",         true,  false)]
    [InlineData(false, true,  "newZonesOnly",    true,  false)]
    [InlineData(false, true,  "includeExplored", false, false)]
    public void TheLifecyclePolicyStagesEveryHostedFirstLoadAndADedicatedOneOnlyWithTheFlag(bool hosted, bool flag, string cutoff,
        bool staged, bool playNow)
    {
        RoadRules rules = RoadRules.Plain with { StagedGeneration = flag };
        NetworkCutoff.Next next = cutoff switch
        {
            "includeExplored" => NetworkCutoff.Next.IncludeExplored(Array.Empty<Vector2s>()),
            "newZonesOnly" => NetworkCutoff.Next.CarryForward(new HashSet<Vector2s> { new Vector2s(3, 4) }),
            _ => NetworkCutoff.Next.Nothing,
        };
        Assert.Equal(staged, StagedIslands.Stages(rules, next, hosted));
        var request = RoadLifecycleManager.GenerationRequest.FirstLoad(rules, next, hosted);
        Assert.Equal(staged, request.Staged);
        Assert.Equal(playNow, request.PlayNow);
    }

    /// <summary>The starter island is built whatever the radius; any other waits unless one of its land cells is within the
    /// radius of the spawn (its nearest cell, not its centre).</summary>
    [Fact]
    public void TheStarterIslandAndIslandsWithLandWithinTheRadiusAreBuiltFirst()
    {
        Island starter = IslandOf(new Vector2Int(0, 0), new Vector2Int(1, 0));
        Island atTheRadius = IslandOf(new Vector2Int(20, 0));
        Island farWithANearCape = IslandOf(new Vector2Int(40, 0), new Vector2Int(19, 1));
        Island far = IslandOf(new Vector2Int(21, 5), new Vector2Int(22, 5));
        var chosen = new[] { far, starter, atTheRadius, farWithANearCape };
        Vector3 spawn = new(10f, 30f, 0f);

        Assert.Equal(new[] { 0 }, StagedIslands.Later(chosen, spawn, 2000f).OrderBy(i => i));
        Assert.Equal(new[] { 0, 2, 3 }, StagedIslands.Later(chosen, spawn, 0f).OrderBy(i => i));
        Assert.Empty(StagedIslands.Later(chosen, spawn, 5000f));
    }

    /// <summary>The island the queue builds next: the slowest to build first, by the one owner of that weight
    /// (GenerationWork.SlowestFirst, the first load's start order: Mistlands islands first by their steep cells, then the rest by
    /// their steep cells, ties in the chosen order), whatever the players' places; never one a player is near enough to explore
    /// (the game generates two zones round a player, so a player that far from the island's land and the ring round it holds
    /// it, one zone further does not; only while a zone of it near the player is not generated yet).</summary>
    [Fact]
    public void TheIslandBuiltNextIsTheSlowestToBuildAndNeverOneAPlayerIsNear()
    {
        Island west = IslandOf(new Vector2Int(-30, 0));
        var nobody = Array.Empty<(float x, float z)>();
        // Place: (Mistlands cells, steep cells).
        var weight = new Dictionary<int, (int mistlands, int steep)>
        {
            [0] = (0, 0), [1] = (0, 90), [2] = (3, 5), [3] = (8, 40), [4] = (0, 90), [5] = (3, 5),
        };
        var later = new[] { 5, 4, 3, 2, 1, 0 };

        // Islands in place p a hundred cells apart along x (place 0 at x = 0).
        var chosen = Enumerable.Range(0, 6).Select(p => IslandOf(new Vector2Int(p * 100, 0))).ToList();
        Assert.Equal(new[] { 3, 2, 5, 1, 4, 0 }, RoadNetworkGenerator.GenerationWork.SlowestFirst(later, p => weight[p]));
        // Nobody in the world yet (a host waiting to play, a dedicated server nobody joined): slowest first.
        Assert.Equal(3, StagedIslands.Next(chosen, later, p => weight[p], nobody, _ => false));
        Assert.Equal(2, StagedIslands.Next(chosen, later, p => weight[p], nobody, p => p == 3));
        Assert.Equal(1, StagedIslands.Next(chosen, later, p => weight[p], nobody, p => p == 3 || p == 2 || p == 5));
        Assert.Equal(0, StagedIslands.Next(chosen, new[] { 0 }, p => weight[p], nobody, _ => false));
        Assert.Equal(-1, StagedIslands.Next(chosen, later, p => weight[p], nobody, _ => true));
        // A player in the world: the nearest island first, never one that waits (a player near enough,
        // PlayersNear), ties in the slowest-first order; the islands keep their numbers, so the order changes no road.
        (float, float) At(float cells) => (cells * Cell, 0f);
        Assert.Equal(0, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(-50) }, _ => false));
        Assert.Equal(1, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(-50) }, p => p == 0));
        Assert.Equal(4, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(-50), At(410) }, p => p == 0));
        Assert.Equal(2, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(150) }, _ => false));
        Assert.Equal(-1, StagedIslands.Next(chosen, later, p => weight[p], new[] { At(150) }, _ => true));

        bool none(Vector2s _) => false;
        HashSet<Vector2s> reach = StagedIslands.Reach(west);
        Vector2 land = west.CellToWorld(west.Cells[0]);
        (float, float) Away(int zones) => (land.x + zones * RoadConstants.ZoneSize, land.y);
        Assert.True(StagedIslands.PlayersNear(reach, new[] { Away(0) }, none));
        Assert.True(StagedIslands.PlayersNear(reach, new[] { Away(1 + StagedIslands.GeneratedRoundAPlayer) }, none));
        Assert.False(StagedIslands.PlayersNear(reach, new[] { Away(2 + StagedIslands.GeneratedRoundAPlayer) }, none));
        Assert.False(StagedIslands.PlayersNear(reach, nobody, none));
        // A player near only zones of it generated already (built ground, the network's or planned round) holds nothing; one
        // ungenerated zone of it near the player holds it.
        Vector2s playerAt = ZoneSystem.GetZone(new Vector3(land.x, 0f, land.y));
        Assert.False(StagedIslands.PlayersNear(reach, new[] { Away(0) }, _ => true));
        Assert.True(StagedIslands.PlayersNear(reach, new[] { Away(0) }, z => z != playerAt));
    }

    /// <summary>A peer counts where its character is now (its synced ZDO, ServerTerrainBake.PeerPosition) and where its lagging
    /// reference position says (what the game generates round), so the staged queue's 2-zone bound sees a peer that moved since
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
        RoadParallel.Configured = workers;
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
            Assert.True(read.Wait(System.TimeSpan.FromMinutes(1)));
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

    /// <summary>Islands built at once. An island stopped while another is being built is let go of but stays hidden
    /// (out of every reader's sight) and is forgotten only once none is being built, since a forgetting replaces whole the stores
    /// the other's worker writes; no island starts meanwhile. Each attempt has its own stop: stopping one leaves the other
    /// building.</summary>
    [Fact]
    public async System.Threading.Tasks.Task AnIslandStoppedBesideAnotherIsForgottenOnceNoneIsBuilt()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld()).WithZoneSystem().WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        RoadParallel.Configured = 8;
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
            Assert.True(CrossIslandReads.IsHidden(5));
            Assert.False(six.Work.IsCompleted);

            go.Set();
            await six.Work;
            StagedIslands.Shown(six);
            Assert.Empty(StagedIslands.Building);
            Assert.False(CrossIslandReads.IsHidden(5));
            Assert.False(RoadParallel.Background);
        }
        finally { go.Set(); StagedIslands.Drain(); CrossIslandReads.EndStaging(); }
    }

    /// <summary>The game going (StagedIslands.Stop) tells every island being built to stop at once and then joins them, so its
    /// wait is the slowest island's time to see its stop, not their sum; what they built stays hidden (no forgetting in the
    /// wait) until the session ends (End lets go of every hidden island). The line says when each island read its stop and
    /// when its work ended, and how long the game waited.</summary>
    [Fact]
    public void TheGameGoingStopsEveryIslandAtOnceAndForgetsNothing()
    {
        using var scope = new ValheimWorldScope().WithWorld(new HalfMistWorld()).WithZoneSystem().WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        RoadParallel.Configured = 8;
        var log = scope.CaptureLog();
        const int Islands = 4, SeesItsStopMs = 300;
        using var started = new System.Threading.CountdownEvent(Islands);
        try
        {
            for (int tag = 5; tag < 5 + Islands; tag++) StagedIslands.Start(tag, _ => false, _ => false, StopsAfter(started, SeesItsStopMs));
            Assert.True(started.Wait(System.TimeSpan.FromSeconds(30)));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            StagedIslands.Stop();
            clock.Stop();
            Assert.Empty(StagedIslands.Building);
            // Told one after another, the wait would be every island's time in turn (1.2 s).
            Assert.True(clock.ElapsedMilliseconds < Islands * SeesItsStopMs / 2, $"the game going waited {clock.ElapsedMilliseconds} ms");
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
    /// waits for its stop, then takes <paramref name="ms"/> before its next stop check (the workers' own,
    /// StagedIslands.ThrowIfStopped, on a thread of its island) reads it.</summary>
    private static System.Action<System.Threading.CancellationToken> StopsAfter(System.Threading.CountdownEvent started, int ms) => stop =>
    {
        int tag = StagedIslands.Building.Single(a => a.Stop.Token == stop).Tag;
        started.Signal();
        stop.WaitHandle.WaitOne();
        System.Threading.Thread.Sleep(ms);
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
        RoadParallel.Configured = 8;
        var log = scope.CaptureLog();
        const int Islands = 3, SeesItsStopMs = 300;
        using var started = new System.Threading.CountdownEvent(Islands);
        int left = 0;
        try
        {
            Assert.False(StagedLogout.Waits(() => left++));
            Assert.Null(StagedLogout.Message);
            StagedIslands.End();

            for (int tag = 5; tag < 5 + Islands; tag++) StagedIslands.Start(tag, _ => false, _ => false, StopsAfter(started, SeesItsStopMs));
            Assert.True(started.Wait(System.TimeSpan.FromSeconds(30)));
            var frame = System.Diagnostics.Stopwatch.StartNew();
            Assert.True(StagedLogout.Waits(() => { left++; StagedIslands.Stop(); }));
            Assert.True(frame.ElapsedMilliseconds < SeesItsStopMs / 2, $"the logout held the frame {frame.ElapsedMilliseconds} ms");
            Assert.True(StagedIslands.Building.All(a => a.Stop.IsCancellationRequested));
            Assert.Equal($"Saving road networks… {Islands} island(s) stopping", StagedLogout.Message);
            Assert.True(StagedLogout.Waits(() => left += 10));
            Assert.True(StagedLogout.Waits(() => { left += 100; StagedIslands.Stop(); }, quits: true));
            Assert.True(StagedLogout.Waits(() => left += 1000));
            StagedLogout.Tick();
            Assert.Equal(0, left);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (StagedLogout.Waiting && clock.Elapsed < System.TimeSpan.FromSeconds(30))
            {
                StagedLogout.Tick();
                System.Threading.Thread.Sleep(5);
            }
            Assert.Equal(100, left);
            Assert.Null(StagedLogout.Message);
            string line = Assert.Single(log, l => l.StartsWith("Staged generation stopped for the game going", StringComparison.Ordinal));
            Assert.Matches("the game waited [0-9]{1,2} ms", line);
            Assert.Contains(log, l => l.StartsWith("Leaving the world: the road work stopped in", StringComparison.Ordinal));

            // The session ends under a waiting logout (a world change, a run's failure or cancel): the logout still goes on,
            // and a quit still replaces a waiting logout after an earlier quit finished (s_quits was cleared).
            StagedIslands.End();
            using var again = new System.Threading.CountdownEvent(1);
            StagedIslands.Start(9, _ => false, _ => false, StopsAfter(again, 0));
            Assert.True(again.Wait(System.TimeSpan.FromSeconds(30)));
            Assert.True(StagedLogout.Waits(() => left++));
            Assert.True(StagedLogout.Waits(() => left += 10, quits: true));
            StagedIslands.End();
            Assert.True(StagedLogout.Waiting);
            StagedLogout.Tick();
            Assert.Equal(110, left);
            Assert.False(StagedLogout.Waiting);
        }
        finally { StagedIslands.End(); CrossIslandReads.EndStaging(); }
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
}
