using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A saved network loading over frames (RoadLifecycleManager.LoadingNetwork): the same network as one loaded in one go, the world
/// held and nothing of it used or saved until it is all ready, and let go of however it ends.
/// </summary>
public sealed class LoadOverFramesTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly DvergrViaductTests.MistValley _world = new();
    private readonly int _workers = RoadParallel.Configured;

    public LoadOverFramesTests()
    {
        _scope.WithWorld(_world).WithZoneSystem();
        foreach ((string name, float x) in new[] { ("StartTemple", -100f), ("Eikthyrnir", 100f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            {
                m_location = new ZoneSystem.ZoneLocation { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(name), m_exteriorRadius = 10f },
                m_position = new Vector3(x, _world.GetHeight(x, 0f), 0f),
            });
        _scope.WithZdos().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        RoadParallel.Configured = 4;
        RoadPreparation.CheckpointsPerTickForTests = 1;
    }

    public void Dispose()
    {
        RoadLifecycleManager.LoadOverFramesForTests = false;
        LocationLevelling.PrimeFootprints = null;
        if (ZoneSystem.instance != null) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance);
        RoadPreparation.CheckpointsPerTickForTests = int.MaxValue;
        RoadParallel.Configured = _workers;
        RoadNetworkGenerator.Reset();
        RoadNetworkPersistence.Reset();
        PlacedLocations.Reset();
        _scope.Dispose();
    }

    /// <summary>A network over the valley generated, saved and forgotten: on a viaduct, or down and up on staircases.</summary>
    private void Saved(bool viaducts = true)
    {
        PlacedLocations.Reset();
        PlacedLocations.Remember(new PlacedLocationRecord
        {
            Prefab = "Eikthyrnir", Centre = new Vector2(100f, 0f), Root = _world.GetHeight(100f, 0f), X0 = 40, Z0 = -60, W = 121, H = 121,
        });
        RoadNetworkGenerator.GenerateRoads(RoadRules.Plain with { Viaducts = viaducts }, force: true);
        RoadLifecycleManager.OnPrepareSave();
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        Assert.False(RoadLifecycleManager.HasNetwork);
    }

    /// <summary>The world as the game hands it over, its data read: the load decided.</summary>
    private static void Load(bool overFrames)
    {
        RoadLifecycleManager.LoadOverFramesForTests = overFrames;
        ZoneSystem zones = ZoneSystem.instance!;
        RoadLifecycleManager.OnZoneSystemStart(zones);
        zones.LocationsGenerated = true;
        RoadLifecycleManager.OnWorldDataLoaded();
    }

    private static int ToEnd(Action? everyFrame = null)
    {
        int frames = 0;
        Hang.Until(() => !RoadLifecycleManager.LoadingNetwork, "the load did not end", () =>
        {
            frames++;
            everyFrame?.Invoke();
            RoadLifecycleManager.Tick();
        });
        return frames;
    }

    /// <summary>What the load leaves: its records as a save writes them, the cells closed under its structures, and every planned
    /// piece by zone.</summary>
    private static List<string> Network()
    {
        var said = new List<string>
        {
            Convert.ToBase64String(RoadSpatialGrid.SerializeAllRoadPoints()!),
            Convert.ToBase64String(RoadNetworkPersistence.SerializeRoadCrossings(RoadNetworkGenerator.GetRoadCrossings())),
            $"{StairStructures.Runs.Count} staircases, {RoadNetworkGenerator.LaidStructures().Count} decks, {PlacedLocations.Count} locations, ready {PlacedLocations.TryGetReady(new Vector2(100f, 0f), out _)}",
        };
        for (int x = -30; x <= 30; x++)
            for (int z = -30; z <= 30; z++)
                said.Add($"{x},{z}: {DvergrViaduct.Standing(x, z)} {StairStructures.Standing(x, z)}");
        foreach (Vector2s zone in StructurePlans.PlannedZones)
            foreach (StructurePiece p in StructurePlans.PlanFor(zone)!)
                said.Add(FormattableString.Invariant($"{zone.x},{zone.y}: {p.Prefab} {p.Position.x:R},{p.Position.y:R},{p.Position.z:R} {p.YawDegrees:R}"));
        return said;
    }

    /// <summary>Every record of the saved network, as the world's save holds it.</summary>
    private static List<string> Records()
    {
        var metadata = (ZDO)typeof(RoadNetworkPersistence).GetMethod("GetMetadataZDO", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
        return typeof(RoadNetworkPersistence).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(int) && f.Name.EndsWith("Hash", StringComparison.Ordinal))
            .Select(f => $"{f.Name}: {(metadata.GetByteArray((int)f.GetValue(null)!, null) is byte[] bytes ? Convert.ToBase64String(bytes) : "none")}").ToList();
    }

    /// <summary>The time a load is said to take begins with its first step, not as it is decided: the game goes on making its world in
    /// between.</summary>
    [Fact]
    public void ALoadsTimeBeginsWithItsFirstStep()
    {
        Saved();
        Load(overFrames: true);
        Assert.True(RoadLifecycleManager.LoadingNetwork);
        Assert.Equal(0.0, RoadLifecycleManager.Progress.ElapsedSeconds);
        RoadLifecycleManager.Tick();
        Assert.True(RoadLifecycleManager.LoadingNetwork);
        Assert.True(RoadLifecycleManager.Progress.ElapsedSeconds > 0);
        ToEnd();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANetworkLoadedOverFramesIsTheOneLoadedInOneGo(bool viaducts)
    {
        Saved(viaducts);
        int dressings = StairStructures.Dressings;
        Load(overFrames: false);
        Assert.True(RoadLifecycleManager.HasNetwork);
        List<string> atOnce = Network();
        // Each staircase is dressed once, for the cells its supports close and for its planned pieces.
        Assert.Equal(StairStructures.Runs.Count, StairStructures.Dressings - dressings);
        Assert.Equal(viaducts, RoadNetworkGenerator.GetRoadCrossings().Any(c => c.ValleyJump));
        Assert.Equal(viaducts, StairStructures.Runs.Count == 0);

        RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
        int prefabs = 0;
        LocationLevelling.PrimeFootprints = Prime;
        Load(overFrames: true);
        int builds = StructurePlans.Builds;
        var said = new List<string>();
        int frames = ToEnd(() =>
        {
            Assert.Equal(RoadLifecycleManager.LoadingPhase, RoadLifecycleManager.Progress.Phase);
            said.Add(RoadLifecycleManager.Progress.PreparationStage);
        });
        Assert.True(frames >= 8, $"{frames} frames");
        Assert.Equal(2, prefabs);
        Assert.Equal(new[] { "Reading the saved roads", "prefabs", "Rebuilding placed locations' ground", "Setting up bridges", "Setting up staircases", "Planning bridges", "Planning staircases" },
            said.Where(s => s.Length > 0).Distinct());
        Assert.True(RoadLifecycleManager.HasNetwork);
        // The plans are made with it: nothing is left to make for the first that reads them.
        Assert.Equal(builds + 1, StructurePlans.Builds);
        Assert.Equal(atOnce, Network());
        Assert.Equal(builds + 1, StructurePlans.Builds);
        Assert.Equal(2 * StairStructures.Runs.Count, StairStructures.Dressings - dressings);

        IEnumerable<bool> Prime(RoadPreparation preparation)
        {
            preparation.BeginStage("prefabs", 2); yield return true;
            for (; prefabs < 2; prefabs++) { preparation.Checkpoint(); yield return true; }
        }
    }

    /// <summary>While it loads the world is held, there is no network to read, build on or save, and nothing starts a second one: a
    /// save then leaves every record as it was, at each step.</summary>
    [Fact]
    public void NothingUsesOrSavesANetworkStillLoading()
    {
        Saved();
        List<string> saved = Records();
        Assert.Contains(saved, r => !r.EndsWith(": none", StringComparison.Ordinal));
        Load(overFrames: true);
        long run = RoadLifecycleManager.Progress.RunId;
        ToEnd(() =>
        {
            Assert.True(RoadLifecycleManager.HoldsTheWorld);
            Assert.True(RoadLifecycleManager.HoldsForGeneration);
            Assert.False(RoadLifecycleManager.HasNetwork);
            Assert.False(RoadLifecycleManager.WritesTheNetwork);
            Assert.Equal(JoinHold.Hold.Loading, JoinHold.Now);
            Assert.Equal("the world's roads are still loading", JoinHold.Reason);
            Assert.False(ManualRoads.Admits);
            Assert.Equal(RoadLifecycleManager.StillLoading, RoadLifecycleManager.WhyAnOperatorsRunCannotStart());
            Assert.False(RoadLifecycleManager.Begin(RoadLifecycleManager.GenerationRequest.FirstLoad(RoadRules.Plain, NetworkCutoff.Next.Nothing, hosted: false)));
            Assert.False(RoadNetworkGenerator.TryLoadGlobalRoadData());
            RoadLifecycleManager.OnWorldDataLoaded();
            RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
            Assert.Equal(run, RoadLifecycleManager.Progress.RunId);
            Assert.False(RoadLifecycleManager.IsGenerating);
            Assert.Equal(0, StructurePlans.PlannedZoneCount * (RoadLifecycleManager.Progress.PreparationStage.StartsWith("Planning", StringComparison.Ordinal) ? 0 : 1));

            RoadLifecycleManager.OnPrepareSave();
            RoadNetworkGenerator.SaveBridgeZones();
            RoadNetworkGenerator.SaveClearedZones();
            RoadNetworkGenerator.SaveNetworkCutoff();
            RoadNetworkGenerator.SaveGlobalRoadData();
            Assert.Equal(saved, Records());
        });
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.Null(JoinHold.Reason);
        Assert.True(ManualRoads.Admits);
        Assert.True(RoadLifecycleManager.WritesTheNetwork);
    }

    /// <summary>The world left at any step: nothing stays in memory or is saved over, and the next load is a whole one.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(7, true)]
    public void AWorldLeftWhileItsNetworkLoadsKeepsItInTheSave(int frames, bool destroyed)
    {
        Saved();
        List<string> saved = Records();
        Load(overFrames: true);
        for (int i = 0; i < frames; i++) RoadLifecycleManager.Tick();
        Assert.True(RoadLifecycleManager.LoadingNetwork);

        // The quit: the game's shutdown first, its save after it, then the world's end; or the world gone from under it.
        if (destroyed) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
        else RoadLifecycleManager.CancelAndDrain();
        Assert.False(RoadLifecycleManager.LoadingNetwork);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.False(RoadLifecycleManager.HasNetwork);
        Assert.Empty(RoadNetworkGenerator.GetRoadCrossings());
        Assert.Equal(0, RoadSpatialGrid.StoredPointRecords);
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(saved, Records());
        if (!destroyed) RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);

        Load(overFrames: true);
        ToEnd();
        Assert.True(RoadLifecycleManager.HasNetwork);
        Assert.Single(RoadNetworkGenerator.GetRoadCrossings(), c => c.ValleyJump);
    }

    /// <summary>A step that fails leaves the world with no roads, let go of, its network said to be unreadable and kept in the save;
    /// nothing is generated over it.</summary>
    [Fact]
    public void ANetworkThatCannotBeMadeReadyLetsTheWorldGoAndStaysInTheSave()
    {
        Saved();
        List<string> saved = Records();
        LocationLevelling.PrimeFootprints = _ => Fails();
        var log = _scope.CaptureLog();
        Load(overFrames: true);
        ToEnd();
        Assert.Contains(log, l => l.Contains("[LOAD] The saved road network could not be read") && l.Contains("no such prefab"));
        Assert.True(RoadNetworkPersistence.LastLoadUnreadable);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.False(RoadLifecycleManager.HasNetwork);
        Assert.Equal(0, RoadSpatialGrid.StoredPointRecords);
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
        Assert.False(RoadLifecycleManager.LoadingNetwork);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(RoadLifecycleManager.HasNetwork);
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(saved, Records());

        static IEnumerable<bool> Fails() { yield return true; throw new InvalidDataException("no such prefab"); }
    }

    /// <summary>A record of the network this build cannot read ends as in one go: no roads, none generated, the world let go of.</summary>
    [Fact]
    public void AnUnreadableNetworkEndsAsInOneGo()
    {
        Saved();
        var metadata = (ZDO)typeof(RoadNetworkPersistence).GetMethod("GetMetadataZDO", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
        int key = RoadNetworkPersistence.SentRecords[0].key;
        metadata.Set(key, new byte[] { 250, 1, 2, 3, 4, 5, 6, 7 });
        Load(overFrames: true);
        ToEnd();
        Assert.True(RoadNetworkPersistence.LastLoadUnreadable);
        Assert.False(RoadLifecycleManager.HasNetwork);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        Assert.False(RoadLifecycleManager.IsGenerating);
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
        Assert.False(RoadLifecycleManager.LoadingNetwork);
        Assert.False(RoadLifecycleManager.IsGenerating);
    }

    /// <summary>A world with no saved network goes to its first generation as ever.</summary>
    [Fact]
    public void AWorldWithNoNetworkGeneratesOne()
    {
        Load(overFrames: true);
        Assert.False(RoadLifecycleManager.LoadingNetwork);
        Assert.True(RoadLifecycleManager.IsGenerating);
    }

    /// <summary>A side work looked at a part at a time gives what one go gives, says how far it is, and holds no part for an item that
    /// takes longer.</summary>
    [Fact]
    public void SideWorkGoesOnBetweenItsParts()
    {
        int[] items = Enumerable.Range(0, 30).ToArray();
        using var held = new System.Threading.ManualResetEventSlim();
        using var side = new RoadParallel.SideWork<int, int>(items, i => { if (i == 10) held.Wait(); return i * 3; });
        while (side.Done < 10) Assert.False(side.Advance(1));
        for (int part = 0; part < 5; part++)
        {
            Assert.False(side.Advance(1));
            Assert.Equal(10, side.Done);
            Assert.Throws<InvalidOperationException>(() => side.Results);
        }
        held.Set();
        while (!side.Advance(1)) { }
        Assert.Equal(items.Select(i => i * 3), side.Results);
    }

    /// <summary>Left before its end, its threads take no more items and have ended when it is disposed; one that fails is said once
    /// every item has ended, the first in order.</summary>
    [Fact]
    public async System.Threading.Tasks.Task SideWorkLeftOrFailedLeavesNoThreadWorking()
    {
        int working = 0, done = 0;
        using var goes = new System.Threading.ManualResetEventSlim();
        var left = new RoadParallel.SideWork<int, int>(Enumerable.Range(0, 1000).ToArray(), i =>
        {
            System.Threading.Interlocked.Increment(ref working);
            if (i > 0) Hang.For(goes, "the items were not let go");
            System.Threading.Interlocked.Increment(ref done);
            System.Threading.Interlocked.Decrement(ref working);
            return i;
        });
        while (left.Done == 0) Assert.False(left.Advance(1));
        // Every thread is held in an item as it is left: the leaving waits for those, and none takes another.
        int workingOnceLeft = -1;
        var leaving = new Beside(() => { left.Dispose(); workingOnceLeft = working; });
        Hang.Until(() => { try { left.Advance(0); return false; } catch (ObjectDisposedException) { return true; } }, "it was not left");
        goes.Set();
        await Hang.Ends(leaving.Work, "the leaving did not end once its items did");
        Assert.Equal(0, workingOnceLeft);
        Assert.InRange(done, 1, 1 + RoadParallel.Configured);

        using var failed = new RoadParallel.SideWork<int, int>(Enumerable.Range(0, 30).ToArray(), i => i % 7 == 6 ? throw new InvalidDataException($"item {i}") : i);
        Assert.Equal("item 6", Assert.Throws<InvalidDataException>(() => { while (!failed.Advance(1)) { } }).Message);
        Assert.Equal(30, failed.Done);
    }

    [Fact]
    public void ThePanelOfALoadOffersNoCancel()
    {
        Saved();
        Load(overFrames: true);
        RoadLifecycleManager.Tick();
        RoadGenerationProgress progress = RoadLifecycleManager.Progress;
        Assert.False(RoadGenerationPanel.CancelShown(progress));
        Assert.False(RoadGenerationPanel.CancelEnabled(progress));
        Assert.False(RoadGenerationPanel.PlayShown(progress));
        Assert.False(RoadLifecycleManager.RequestCancel(progress.RunId));
    }
}
