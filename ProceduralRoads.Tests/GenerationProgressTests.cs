using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Threading;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

public sealed class GenerationProgressTests : IDisposable
{
    // The real generator sees two disjoint islands. Only the islands' terrain reads are gated; preparation is real and
    // completes (its terrain mapping reads on the workers, ungated).
    private sealed class Islands : WorldGenerator
    {
        internal readonly ManualResetEventSlim Entered = new(false), Release = new(false), RightRelease = new(false), PricingEntered=new(false), PricingRelease=new(false);
        internal Func<bool>? PricingGate;
        internal readonly int MainThread = Thread.CurrentThread.ManagedThreadId;
        internal bool Gate, Fail, Reverse, HoldCancellation;
        internal int ActiveReads, MainReads;
        /// <summary>Every thread's reads (the terrain mapping reads on the island workers).</summary>
        internal int AllReads;
        public override float GetHeight(float x, float z)
        {
            Interlocked.Increment(ref AllReads);
            if(Thread.CurrentThread.ManagedThreadId==MainThread) MainReads++;
            if(Thread.CurrentThread.ManagedThreadId!=MainThread && PricingGate?.Invoke()==true)
            {
                PricingEntered.Set();
                while(!PricingRelease.Wait(10)) RoadLifecycleManager.ThrowIfCancellationRequested();
            }
            // An island's reads (its worker's CrossIslandReads.Current), not the preparation's terrain mapping, which reads on
            // the workers too and finishes ungated.
            if (Gate && Thread.CurrentThread.ManagedThreadId != MainThread && CrossIslandReads.Current > 0)
            {
                Interlocked.Increment(ref ActiveReads);
                try
                {
                    Entered.Set();
                    var gate = Reverse && x > 0 ? RightRelease : Release;
                    while (!gate.Wait(10)) if(!HoldCancellation) RoadLifecycleManager.ThrowIfCancellationRequested();
                    if (Fail) throw new InvalidOperationException("controlled terrain failure");
                }
                finally { Interlocked.Decrement(ref ActiveReads); }
            }
            return Math.Abs(z) < 400 && (Math.Abs(x + 1800) < 400 || Math.Abs(x - 1800) < 400) ? 45f : -50f;
        }
        /// <summary>The east island's eastern strip (past its locations) is Mistlands (the start order: east is chosen second after the starter west island).</summary>
        internal bool MistEast;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            !(Math.Abs(z) < 400 && (Math.Abs(x + 1800) < 400 || Math.Abs(x - 1800) < 400)) ? Heightmap.Biome.Ocean
            : MistEast && x > 2000 ? Heightmap.Biome.Mistlands : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = width = 0; }
    }
    private sealed class FaultingPrime : IEnumerable<bool>, IEnumerator<bool>
    {
        internal int Disposals;
        public bool Current=>true;
        object System.Collections.IEnumerator.Current=>Current;
        public IEnumerator<bool> GetEnumerator()=>this;
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
        public bool MoveNext()=>throw new InvalidOperationException("primary preparation failure");
        public void Reset()=>throw new NotSupportedException();
        public void Dispose() { Disposals++; throw new InvalidOperationException("secondary cleanup failure"); }
    }
    private readonly ValheimWorldScope scope = new();
    private readonly Islands world = new();
    private readonly TestConfig config = new();
    private readonly int oldWorkers = DevBuild.IslandWorkers;
    public GenerationProgressTests()
    {
        scope.WithWorld(world).WithZdos().WithZoneSystem().WithNetwork(server: true);
        // Exercise the full blocking load. IslandSetRegenerationTests covers the default queue.
        ProceduralRoadsPlugin.GenerateAllRoadsFirst.Value = ProceduralRoadsPlugin.Toggle.On;
        ZNet.instance.Dedicated = true;
        RoadNetworkGenerator.Reset();
        DevBuild.GenerateOnLoad = true;
        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 100;
        DevBuild.IslandWorkers = 2;
        foreach (var location in new[] { ("StartTemple", -1800f, 0f), ("WoodVillage1", -1600f, 150f), ("Eikthyrnir", 1750f, 0f), ("WoodVillage1", 1950f, 150f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            { m_position = new Vector3(location.Item2, 45, location.Item3), m_location = new ZoneSystem.ZoneLocation
                { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>(location.Item1), m_exteriorRadius = 12 } });
        RoadLifecycleManager.OnZoneSystemStart(ZoneSystem.instance!);
    }
    [Fact]
    public void APlanningExceptionRefusesOnlyItsRoadAndTheIslandContinues()
    {
        DevBuild.IslandWorkers = 1;
        TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
        { m_position = new Vector3(-1950f, 45f, 200f), m_location = new ZoneSystem.ZoneLocation
            { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>("WoodVillage1"), m_exteriorRadius = 12 } });
        int planned = 0;
        byte[]? beforeFailure = null;
        bool continued = false;
        var log = scope.CaptureLog();
        RoadNetworkGenerator.BeforeRoadStorage = () =>
        {
            planned++;
            if (planned == 2)
            {
                Assert.True(RoadSpatialGrid.TotalRoadPoints > 0);
                beforeFailure = RoadSpatialGrid.SerializeAllRoadPoints();
                throw new InvalidOperationException("controlled road planning failure");
            }
            if (planned == 3)
            {
                Assert.Equal(beforeFailure, RoadSpatialGrid.SerializeAllRoadPoints());
                continued = true;
            }
        };
        try
        {
            Begin(); Finish();
            Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
            Assert.True(continued);
            Assert.True(RoadNetworkGenerator.RoadsAvailable);
            Assert.Single(log.Where(l => l.Contains("controlled road planning failure")));
            Assert.Contains(log, l => l.Contains("1 planning exception"));
            Assert.NotEqual(beforeFailure, RoadSpatialGrid.SerializeAllRoadPoints());
        }
        finally { RoadNetworkGenerator.BeforeRoadStorage = null; }
    }

    private static void Begin()
    {
        ZoneSystem.instance!.LocationsGenerated = true;
        RoadLifecycleManager.OnWorldDataLoaded();
    }
    private static void AdvanceToCompute()
    {
        DrainPreparation();
        Assert.Equal("Generating",RoadLifecycleManager.Progress.Phase);
    }
    private static void DrainPreparation()
    {
        Hang.Until(()=>RoadLifecycleManager.Progress.Phase!="Preparing","the preparation did not end",RoadLifecycleManager.Tick);
    }
    private static void Finish()
    {
        DrainPreparation();
        Hang.Until(() => !RoadLifecycleManager.IsGenerating, "the generation did not end", RoadLifecycleManager.Tick);
    }
    public void Dispose()
    {
        LocationLevelling.PrimeIncremental=null;
        LocationLevelling.CanPrimeIncrementally=null;
        RoadPreparation.CheckpointsPerTickForTests=int.MaxValue;
        RoadPreparation.ClockForTests=null;
        RoadLifecycleManager.BeforeWorkerCompletionCheck = null;
        RoadLifecycleManager.ReturnToMenuForTests = null;
        RoadLifecycleManager.MenuTransitionBlockedForTests = null;
        RoadLifecycleManager.DisableActivityForTests=false;
        world.Release.Set(); world.RightRelease.Set(); world.PricingRelease.Set();
        RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
        config.Dispose();
        DevBuild.IslandWorkers = oldWorkers;
        DevBuild.GenerateOnLoad = true;
        scope.Dispose();
        world.Release.Dispose(); world.RightRelease.Dispose(); world.Entered.Dispose(); world.PricingEntered.Dispose(); world.PricingRelease.Dispose();
    }
    [Fact]
    public void RealPreparationSpansFramesWithoutStartingWorkersOrPublishingNetworkAndCancelsSafely()
    {
        RoadPreparation.CheckpointsPerTickForTests=1;
        Begin();
        Hang.Until(()=>RoadLifecycleManager.Progress.PreparationStage=="Mapping island terrain","the preparation did not reach Mapping island terrain",RoadLifecycleManager.Tick);
        var before=RoadLifecycleManager.Progress;
        for(int frame=0;frame<10;frame++) RoadLifecycleManager.Tick();
        var run=typeof(RoadLifecycleManager).GetField("m_generation",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        Assert.Null(run.GetType().GetField("Worker",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(run));
        Assert.False(LocationLevelling.Sealed); Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0,RoadSpatialGrid.TotalRoadPoints); Assert.Empty(RoadLifecycleManager.Progress.ActiveIslands);
        RoadLifecycleManager.OnPrepareSave(); Assert.Empty(ZDOMan.instance!.Zdos);
        Assert.Throws<InvalidOperationException>(()=>RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig()));
        int menus=0; RoadLifecycleManager.ReturnToMenuForTests=()=>menus++;
        Assert.True(RoadLifecycleManager.RequestCancel(before.RunId));
        Assert.Equal("Stopping generation…",RoadLifecycleManager.Progress.Text);
        Assert.Empty(RoadLifecycleManager.Progress.PreparationStage);
        int reads=world.MainReads;
        RoadLifecycleManager.Tick(); Assert.Equal(1,menus);
        // The cancelling tick ends the mapping and waits for its runs: no thread reads the world after it.
        int allReads=world.AllReads;
        for(int frame=0;frame<4;frame++) RoadLifecycleManager.Tick();
        Assert.Equal(reads,world.MainReads); Assert.Equal(allReads,world.AllReads); Assert.Equal(0,world.ActiveReads);
        Assert.False(LocationLevelling.Sealed); Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Empty(RoadLifecycleManager.Progress.PreparationStage);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void PrimingCancellationOrWorldReplacementDisposesBeforeResetWithoutResuming(bool replaceWorld)
    {
        int entered=0,disposed=0;
        IEnumerable<bool> Prime(RoadPreparation preparation)
        {
            try
            {
                preparation.BeginStage("Controlled location footprints",1000,"prefabs"); yield return true;
                for(int i=0;i<1000;i++) { entered++; preparation.Checkpoint(); yield return true; }
            }
            finally { Assert.False(LocationLevelling.Sealed); disposed++; }
        }
        LocationLevelling.PrimeIncremental=Prime;
        Begin();
        Hang.Until(()=>RoadLifecycleManager.Progress.PreparationStage=="Controlled location footprints","the preparation did not reach Controlled location footprints",RoadLifecycleManager.Tick);
        RoadPreparation.CheckpointsPerTickForTests=1;
        RoadLifecycleManager.Tick(); Assert.Equal(1,entered);
        if(replaceWorld) scope.WithWorld(new Islands());
        else Assert.True(RoadLifecycleManager.RequestCancel(RoadLifecycleManager.Progress.RunId));
        RoadLifecycleManager.Tick(); Assert.Equal(1,disposed);
        Assert.False(RoadNetworkGenerator.RoadsAvailable); Assert.Equal(0,RoadSpatialGrid.TotalRoadPoints);
        for(int i=0;i<3;i++) RoadLifecycleManager.Tick(); Assert.Equal(1,entered); Assert.Equal(1,disposed);
    }
    [Fact]
    public void PrimingFaultDisposesAndNeverStartsOrPublishesWorkerData()
    {
        int disposed=0;
        IEnumerable<bool> Prime(RoadPreparation preparation)
        {
            try { preparation.BeginStage("Faulting footprints"); yield return true; throw new InvalidOperationException("controlled preparation fault"); }
            finally { disposed++; }
        }
        LocationLevelling.PrimeIncremental=Prime;
        Begin(); Finish();
        Assert.Equal("Failed",RoadLifecycleManager.Progress.Phase); Assert.Equal(1,disposed);
        Assert.False(LocationLevelling.Sealed); Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0,RoadSpatialGrid.TotalRoadPoints); Assert.Empty(RoadLifecycleManager.Progress.PreparationStage);
    }
    [Fact]
    public void PrimingFaultCleansUpAndIsReportedToTheCaller()
    {
        int disposed=0;
        IEnumerable<bool> Prime(RoadPreparation preparation)
        {
            try { preparation.BeginStage("Priming fault"); yield return true; throw new InvalidOperationException("controlled preparation fault"); }
            finally { disposed++; }
        }
        LocationLevelling.PrimeIncremental=Prime;
        Assert.Throws<InvalidOperationException>(()=>RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig()));
        Assert.Equal(1,disposed); Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(LocationLevelling.Sealed); Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0,RoadSpatialGrid.TotalRoadPoints);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void ThrowingPreparationDisposalCannotStrandCancelOrReplacementCleanup(bool replaceWorld)
    {
        int disposed=0;
        IEnumerable<bool> Prime(RoadPreparation preparation)
        {
            try { preparation.BeginStage("Throwing cleanup"); yield return true; }
            finally { disposed++; throw new InvalidOperationException("controlled cleanup fault"); }
        }
        LocationLevelling.PrimeIncremental=Prime;
        Begin();
        Hang.Until(()=>RoadLifecycleManager.Progress.PreparationStage=="Throwing cleanup","the preparation did not reach Throwing cleanup",RoadLifecycleManager.Tick);
        if(replaceWorld) scope.WithWorld(new Islands());
        else Assert.True(RoadLifecycleManager.RequestCancel(RoadLifecycleManager.Progress.RunId));
        RoadLifecycleManager.Tick();
        Assert.Equal(1,disposed); Assert.False(LocationLevelling.Sealed);
        Assert.False(RoadNetworkGenerator.RoadsAvailable); Assert.Equal(0,RoadSpatialGrid.TotalRoadPoints);
        Assert.Equal(replaceWorld?"Cancelled":"ReturningToMenu",RoadLifecycleManager.Progress.Phase);
        RoadLifecycleManager.CancelAndDrain(); Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.Equal(1,disposed);
    }
    [Fact]
    public void ReplacedPrimeAndSourcesUseCompatibilityPathExactlyOnce()
    {
        int footprints=0,placements=0,prime=0;
        var oldFootprints=RoadLocationProtection.Source;
        var oldPlacements=LocationPlacementHeights.Source;
        var oldPrime=LocationLevelling.Prime;
        LocationLevelling.CanPrimeIncrementally=()=>false;
        LocationLevelling.PrimeIncremental=_=>throw new InvalidOperationException("installed incremental callback must not bypass replacements");
        RoadLocationProtection.Source=()=> { footprints++; return Array.Empty<RoadLocationProtection.Footprint>(); };
        LocationPlacementHeights.Source=()=> { placements++; return Array.Empty<(Vector2,float)>(); };
        LocationPlacementHeights.Clear();
        LocationLevelling.Prime=()=> { prime++; LocationPlacementHeights.Read(); };
        try
        {
            Begin(); Finish();
            Assert.Equal("Complete",RoadLifecycleManager.Progress.Phase);
            RoadLocationProtection.Prime(); RoadLocationProtection.Prime();
            LocationPlacementHeights.Read(); LocationPlacementHeights.Read();
            Assert.Equal(1,footprints); Assert.Equal(1,placements); Assert.Equal(1,prime);
        }
        finally
        {
            RoadLocationProtection.Source=oldFootprints; LocationPlacementHeights.Source=oldPlacements;
            LocationLevelling.Prime=oldPrime; LocationPlacementHeights.Clear();
        }
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void PrimaryPreparationFaultIsPreservedWhenCustomIteratorDisposalAlsoThrows(bool throughTheTestEntry)
    {
        var prime=new FaultingPrime();
        LocationLevelling.PrimeIncremental=_=>prime;
        if(throughTheTestEntry)
        {
            var error=Assert.Throws<InvalidOperationException>(()=>RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig()));
            Assert.Equal("primary preparation failure",error.Message);
        }
        else
        {
            Begin(); Finish(); Assert.Equal("Failed",RoadLifecycleManager.Progress.Phase);
            Assert.Equal("primary preparation failure",RoadLifecycleManager.Progress.Failure);
        }
        Assert.Equal(1,prime.Disposals); Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(LocationLevelling.Sealed); Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0,RoadSpatialGrid.TotalRoadPoints);
    }
    [Fact]
    public void DestinationPreparationSkipsEmptyIslandsAndCountsEverySelectedIsland()
    {
        foreach(var key in ZoneSystem.instance!.m_locationInstances.Where(p=>p.Value.m_position.x>0).Select(p=>p.Key).ToArray())
            ZoneSystem.instance.m_locationInstances.Remove(key);
        RoadPreparation.CheckpointsPerTickForTests=1;
        using var preparation=RoadNetworkGenerator.BeginPreparation(false, RoadRules.FromConfig(), NetworkCutoff.Next.Nothing);
        bool observedAll=false;
        while(!preparation.Advance())
        {
            if(preparation.Stage!="Selecting road destinations") continue;
            Assert.Equal(1,preparation.Total);
            if(preparation.Completed==1) observedAll=true;
        }
        Assert.True(observedAll,"Every selected island must count as examined before leaving the stage.");
        Assert.Single(preparation.TakeResult()!.Islands);
        RoadNetworkGenerator.ReleaseGenerationResources();
    }
    [Fact]
    public async Task CancelRequestTicksWithoutBlockingWhileWorkerDrainsThenDispatchesMenuOnce()
    {
        world.Gate=world.HoldCancellation=true;
        Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        var partial=RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(-1800,0),new(-1750,0) },4,world, RoadRules.Plain)!;
        RoadSpatialGrid.Commit(partial);
        Assert.True(RoadSpatialGrid.SnapshotTotalKilometres()>0);
        int menu=0; RoadLifecycleManager.ReturnToMenuForTests=()=>menu++;
        long run=RoadLifecycleManager.Progress.RunId;
        Assert.False(RoadLifecycleManager.RequestCancel(run-1));
        Assert.True(RoadLifecycleManager.RequestCancel(run));
        Assert.True(RoadLifecycleManager.RequestCancel(run));
        Assert.Equal("Stopping",RoadLifecycleManager.Progress.Phase);
        Assert.True(RoadLifecycleManager.Progress.TotalKilometres>0);
        try
        {
            var tick=Task.Run(RoadLifecycleManager.Tick);
            // The island's read is held until Release: a tick that waited for it would not return.
            await Hang.Ends(tick,"the cancelling tick waits for live work");
            Assert.True(RoadLifecycleManager.IsGenerating);
            Assert.Equal(0,menu); Assert.True(world.ActiveReads>0); Assert.True(LocationLevelling.Sealed);
            RoadLifecycleManager.OnPrepareSave(); Assert.Empty(ZDOMan.instance!.Zdos);
        }
        finally { world.Release.Set(); }
        Hang.Until(()=>menu==1,"the menu was not dispatched",RoadLifecycleManager.Tick);
        Assert.Equal(0,world.ActiveReads); Assert.False(LocationLevelling.Sealed);
        Assert.True(RoadLifecycleManager.IsGenerating); Assert.True(RoadLifecycleManager.WorkersOwnWorld);
        Assert.Equal("ReturningToMenu",RoadLifecycleManager.Progress.Phase);
        Assert.Empty(RoadLifecycleManager.Progress.Islands); Assert.Equal(0,RoadSpatialGrid.TotalRoadPoints);
        Assert.Equal(0,RoadLifecycleManager.Progress.TotalKilometres);
        for(int i=0;i<5;i++) RoadLifecycleManager.Tick(); Assert.Equal(1,menu);
        RoadLifecycleManager.OnPrepareSave(); Assert.Empty(ZDOMan.instance!.Zdos);
        RoadLifecycleManager.CancelAndDrain(); // Game.Shutdown prefix precedes vanilla's final save.
        RoadLifecycleManager.OnPrepareSave();
        Assert.False(RoadLifecycleManager.IsGenerating); Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Empty(ZDOMan.instance!.Zdos);
        world.Gate=false; RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
        RoadLifecycleManager.OnZoneSystemStart(ZoneSystem.instance!); Begin(); Finish();
        Assert.Equal("Complete",RoadLifecycleManager.Progress.Phase);
    }
    [Fact]
    public void EmergencyDrainClearsCommittedTotalBeforeTerminalAndNextRun()
    {
        world.Gate=true; Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        var partial=RoadSpatialGrid.PlanRoadPath(new List<Vector2> { new(-1800,0),new(-1750,0) },4,world, RoadRules.Plain)!;
        RoadSpatialGrid.Commit(partial); Assert.True(RoadSpatialGrid.SnapshotTotalKilometres()>0);
        RoadLifecycleManager.CancelAndDrain();
        Assert.Equal("Cancelled",RoadLifecycleManager.Progress.Phase);
        Assert.Equal(0,RoadLifecycleManager.Progress.TotalKilometres);
        Assert.Empty(RoadLifecycleManager.Progress.ActiveIslands);
        Assert.False(RoadLifecycleManager.IsGenerating); Assert.False(LocationLevelling.Sealed);
        RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
        RoadLifecycleManager.OnZoneSystemStart(ZoneSystem.instance!); Begin();
        Assert.Equal("Preparing",RoadLifecycleManager.Progress.Phase);
        Assert.Equal(0,RoadLifecycleManager.Progress.TotalKilometres);
        world.Gate=false; world.Release.Set(); Finish();
    }
    [Fact]
    public void AcceptedCancelWinsOverAlreadyCompletedUnpublishedWorker()
    {
        Begin(); AdvanceToCompute();
        var run=typeof(RoadLifecycleManager).GetField("m_generation",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        var worker=(Task)run.GetType().GetField("Worker",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(run)!;
        Hang.Until(() => worker.IsCompleted, "the generation's worker did not end");
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        int menus=0; RoadLifecycleManager.ReturnToMenuForTests=()=>menus++;
        Assert.True(RoadLifecycleManager.RequestCancel(RoadLifecycleManager.Progress.RunId));
        RoadLifecycleManager.Tick();
        Assert.Equal(1,menus); Assert.False(RoadNetworkGenerator.RoadsAvailable); Assert.Empty(ZDOMan.instance!.Zdos);
        Assert.Equal(0,RoadSpatialGrid.TotalRoadPoints);
    }
    [Fact]
    public void CancelBeforePreparationAndMenuFailureKeepGateUntilExplicitRetry()
    {
        Begin(); long run=RoadLifecycleManager.Progress.RunId;
        int menus=0; RoadLifecycleManager.ReturnToMenuForTests=()=> { menus++; throw new InvalidOperationException("controlled menu failure"); };
        Assert.True(RoadLifecycleManager.RequestCancel(run)); RoadLifecycleManager.Tick();
        Assert.Equal("MenuFailed",RoadLifecycleManager.Progress.Phase);
        Assert.Equal(1,menus); Assert.True(RoadLifecycleManager.IsGenerating);
        for(int i=0;i<5;i++) RoadLifecycleManager.Tick(); Assert.Equal(1,menus);
        RoadLifecycleManager.ReturnToMenuForTests=()=>menus++;
        Assert.True(RoadLifecycleManager.RequestCancel(run)); Assert.Equal(1,menus);
        RoadLifecycleManager.MenuTransitionBlockedForTests=()=>true;
        Assert.False(RoadLifecycleManager.RetryReturnToMenu(run)); Assert.Equal(1,menus);
        RoadLifecycleManager.MenuTransitionBlockedForTests=()=>false;
        Assert.True(RoadLifecycleManager.RetryReturnToMenu(run)); Assert.Equal(2,menus);
        Assert.Equal("ReturningToMenu",RoadLifecycleManager.Progress.Phase);
    }
    [Fact]
    public void DialogAppearingDuringDrainDefersInitialMenuDispatchUntilExplicitRetry()
    {
        Begin(); int menus=0;
        RoadLifecycleManager.ReturnToMenuForTests=()=>menus++;
        RoadLifecycleManager.MenuTransitionBlockedForTests=()=>true;
        long run=RoadLifecycleManager.Progress.RunId;
        Assert.True(RoadLifecycleManager.RequestCancel(run)); RoadLifecycleManager.Tick();
        Assert.Equal(0,menus); Assert.True(RoadLifecycleManager.IsGenerating);
        Assert.Equal("MenuFailed",RoadLifecycleManager.Progress.Phase);
        Assert.False(RoadLifecycleManager.RetryReturnToMenu(run));
        RoadLifecycleManager.MenuTransitionBlockedForTests=()=>false;
        RoadLifecycleManager.Tick(); Assert.Equal(0,menus);
        Assert.True(RoadLifecycleManager.RetryReturnToMenu(run)); Assert.Equal(1,menus);
    }
    [Fact]
    public void CompletedNetworkCannotBeCancelledToMenu()
    {
        Begin(); Finish();
        Assert.False(RoadLifecycleManager.RequestCancel(RoadLifecycleManager.Progress.RunId));
        Assert.True(RoadNetworkGenerator.RoadsAvailable);
    }
    [Fact]
    public void BeginClaimsOnceAndFramesContinueWhileWorkersAreGated()
    {
        world.Gate = true;
        Begin();
        Assert.Equal("Preparing", RoadLifecycleManager.Progress.Phase);
        long run = RoadLifecycleManager.Progress.RunId;
        RoadLifecycleManager.OnWorldDataLoaded();
        RoadLifecycleManager.OnZoneSystemStart(ZoneSystem.instance!);
        Assert.Equal(run, RoadLifecycleManager.Progress.RunId);
        AdvanceToCompute();
        Hang.For(world.Entered, "no island worker read the world");
        for (int frame = 0; frame < 20; frame++) RoadLifecycleManager.Tick();
        Assert.Equal("Generating", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(0, RoadLifecycleManager.Progress.Completed);
        Assert.Equal(2, RoadLifecycleManager.Progress.Total);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        RoadLifecycleManager.OnPrepareSave();
        Assert.Empty(ZDOMan.instance!.Zdos);
        Assert.Throws<InvalidOperationException>(() => RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig()));
        Assert.Throws<InvalidOperationException>(() => ManualRoads.Prepare(RoadRules.Plain, new[] { new Vector2(0, 0), new Vector2(8, 0) }, false));
        world.Release.Set(); Finish();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(2, RoadLifecycleManager.Progress.Completed);
        Assert.True(RoadNetworkGenerator.RoadsAvailable);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        RoadLifecycleManager.Tick();
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }
    [Fact]
    public void CancellationDrainsBeforeResetAndCannotPublishIntoTheNextRun()
    {
        world.Gate = true;
        Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        long run = RoadLifecycleManager.Progress.RunId;
        RoadNetworkGenerator.Reset();
        Assert.Equal(0, world.ActiveReads);
        Assert.Equal("Cancelled", RoadLifecycleManager.Progress.Phase);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0, RoadSpatialGrid.TotalRoadPoints);
        Assert.False(LocationLevelling.Sealed);
        world.Gate = false;
        Begin(); Finish();
        Assert.True(RoadLifecycleManager.Progress.RunId > run);
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(2, RoadLifecycleManager.Progress.Completed);
    }
    /// <summary>Ground no staircase can climb: a pillar 500 m high at the goal, flat round it. A layout to its top spends its
    /// whole search budget, the longest a stair layout runs.</summary>
    private static float Pillar(float x, float z) => Vector2.Distance(new Vector2(x, z), new Vector2(40f, 0f)) < 3f ? 500f : 0f;

    /// <summary>A stair layout of a generation that is cancelled stops at its next check, as the road's own search does
    /// (RoadPathfinder: every 256 steps), and does not run on to the end of its budget: a stop while the workers lay
    /// staircases waited for every layout still in hand, and each one after it.</summary>
    [Fact]
    public void ACancelledGenerationsStairLayoutStopsAtItsNextCheck()
    {
        // Uncancelled, on its own (no generation), the layout spends its budget: many checks' worth of steps. Given eight checks'
        // worth (not the whole budget, which only takes longer to spend), it spends them all, unreached.
        StairPlan whole = StairLayout.Build(new Vector2(0f, 0f), new Vector2(40f, 0f), Pillar, maxExpansions: 8 * 256);
        Assert.False(whole.Reached);
        Assert.True(whole.Expansions > 4 * 256, $"the layout ran only {whole.Expansions} steps");
        world.Gate = true;
        Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        long run = RoadLifecycleManager.Progress.RunId;
        int reads = 0;
        float Ground(float x, float z)
        {
            // Cancelled once the layout is under way: as the panel's Cancel or a quit arrives, at any step.
            if (++reads == 1000) Assert.True(RoadLifecycleManager.RequestCancel(run));
            return Pillar(x, z);
        }
        Assert.Throws<OperationCanceledException>(() => StairLayout.Build(new Vector2(0f, 0f), new Vector2(40f, 0f), Ground));
        world.Release.Set(); RoadLifecycleManager.CancelAndDrain();
        Assert.Equal("Cancelled", RoadLifecycleManager.Progress.Phase);
    }

    /// <summary>A quit (Game.Shutdown, CancelAndDrain) while a worker lays a staircase returns once the layout reaches its next
    /// check: the worker's layout ends cancelled, not at the end of its budget, and the drain does not wait for it.</summary>
    [Fact]
    public async Task AQuitWhileAWorkerLaysAStaircaseDrainsAtTheLayoutsNextCheck()
    {
        DevBuild.IslandWorkers = 1;
        // Unreached on eight checks' worth of steps (ACancelledGenerationsStairLayoutStopsAtItsNextCheck): the worker's layout is
        // still under way at its 1000th ground read.
        StairPlan whole = StairLayout.Build(new Vector2(0f, 0f), new Vector2(40f, 0f), Pillar, maxExpansions: 8 * 256);
        Assert.False(whole.Reached);
        var inLayout = new ManualResetEventSlim(false);
        var quitting = new ManualResetEventSlim(false);
        string ended = "not laid";
        int laid = 0;
        RoadNetworkGenerator.BeforeRoadStorage = () =>
        {
            if (Interlocked.Increment(ref laid) != 1) return;
            int reads = 0;
            float Ground(float x, float z)
            {
                // The quit arrives while the layout is under way.
                if (++reads == 1000) { inLayout.Set(); Hang.For(quitting, "the quit did not come"); }
                return Pillar(x, z);
            }
            try { StairPlan plan = StairLayout.Build(new Vector2(0f, 0f), new Vector2(40f, 0f), Ground); ended = $"ran to its end ({plan.Expansions} steps)"; }
            catch (OperationCanceledException) { ended = "cancelled"; throw; }
        };
        try
        {
            Begin(); AdvanceToCompute();
            Hang.For(inLayout, "no worker laid the staircase");
            var drain = Task.Run(() =>
            {
                // The quit's own order: the token is cancelled first (CancelAndDrain), then the layout goes on.
                var gen = typeof(RoadLifecycleManager).GetField("m_generation", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                ((CancellationTokenSource)gen.GetType().GetField("Cancellation", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(gen)!).Cancel();
                quitting.Set();
                RoadLifecycleManager.CancelAndDrain();
            });
            await Hang.Ends(drain, "CancelAndDrain did not return");
            Assert.True(ended == "cancelled", $"the worker's layout {ended}");
            Assert.False(RoadLifecycleManager.IsGenerating);
            Assert.Equal("Cancelled", RoadLifecycleManager.Progress.Phase);
            Assert.False(RoadNetworkGenerator.RoadsAvailable);
        }
        finally { RoadNetworkGenerator.BeforeRoadStorage = null; quitting.Set(); }
    }
    [Fact]
    public void IslandWorkersKeepBothLocationListsWhenConfigChangesDuringCompute()
    {
        ProceduralRoadsPlugin.CustomLocations.Value = "OldCamp";
        ProceduralRoadsPlugin.RequiredLocations.Value = "OldPort";
        world.Gate = true;
        var observed = new System.Collections.Concurrent.ConcurrentBag<bool>();
        RoadNetworkGenerator.BeforeRoadStorage = () =>
        {
            var rules = RoadRules.OfNetwork;
            observed.Add(RoadNetworkGenerator.IsCustomLocation("OldCamp", rules)
                && RoadNetworkGenerator.IsCustomLocation("OldPort", rules)
                && RoadNetworkGenerator.IsRequiredLocation("OldPort", rules)
                && !RoadNetworkGenerator.IsCustomLocation("NewCamp", rules)
                && !RoadNetworkGenerator.IsCustomLocation("NewPort", rules)
                && !RoadNetworkGenerator.IsRequiredLocation("NewPort", rules));
        };
        try
        {
            Begin();
            AdvanceToCompute();
            Hang.For(world.Entered, "no island worker read the world");
            ProceduralRoadsPlugin.CustomLocations.Value = "NewCamp";
            ProceduralRoadsPlugin.RequiredLocations.Value = "NewPort";
            world.Release.Set();
            Finish();
            Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
            Assert.NotEmpty(observed);
            Assert.All(observed, kept => Assert.True(kept));
            var next = RoadRules.FromConfig();
            Assert.Equal(LocationNames.Parse("NewCamp"), next.CustomLocations);
            Assert.Equal(LocationNames.Parse("NewPort"), next.RequiredLocations);
        }
        finally
        {
            world.Release.Set();
            RoadNetworkGenerator.BeforeRoadStorage = null;
        }
    }

    [Fact]
    public void LocationRegistrationDuringGenerationIsQueuedNotRefused()
    {
        // Another mod registering from a world-load hook now overlaps the asynchronous initial
        // generation; its island workers read the registered names, so the change waits for it.
        world.Gate=true; Begin(); AdvanceToCompute();
        RoadNetworkGenerator.RegisterLocation("QueuedLocation");
        Assert.DoesNotContain("QueuedLocation", RoadNetworkGenerator.GetRegisteredLocations());
        world.Release.Set(); Finish();
        Assert.Contains("QueuedLocation", RoadNetworkGenerator.GetRegisteredLocations());
        RoadNetworkGenerator.UnregisterLocation("QueuedLocation");
        Assert.DoesNotContain("QueuedLocation", RoadNetworkGenerator.GetRegisteredLocations());
    }
    [Theory]
    [InlineData("failure")]
    [InlineData("cancel")]
    [InlineData("unload")]
    public void QueuedRegistrationAppliesAfterEachTerminalPathOfADedicatedLoad(string terminal)
    {
        string name="QueuedIntegration"+terminal;
        world.Gate=true; Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        try
        {
            RoadNetworkGenerator.RegisterLocation(name);
            Assert.DoesNotContain(name,RoadNetworkGenerator.GetRegisteredLocations());
            if(terminal=="failure") { world.Fail=true; world.Release.Set(); Finish(); Assert.Equal("Failed",RoadLifecycleManager.Progress.Phase); }
            else if(terminal=="cancel") RoadLifecycleManager.CancelAndDrain();
            else RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
            Assert.False(RoadLifecycleManager.IsGenerating); Assert.Equal(0,world.ActiveReads);
            Assert.Contains(name,RoadNetworkGenerator.GetRegisteredLocations());
        }
        finally { RoadNetworkGenerator.UnregisterLocation(name); }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GenerationFlushesQueuedRegistrationsEvenWhenPreparationFails(bool fail)
    {
        const string name="QueuedDuringGeneration";
        var oldPrime=LocationLevelling.Prime;
        LocationLevelling.Prime=()=>
        {
            RoadNetworkGenerator.RegisterLocation(name);
            Assert.DoesNotContain(name,RoadNetworkGenerator.GetRegisteredLocations());
            if(fail) throw new InvalidOperationException("controlled preparation failure");
        };
        try
        {
            if(fail) Assert.Throws<InvalidOperationException>(()=>RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig()));
            else RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            Assert.False(RoadLifecycleManager.IsGenerating);
            Assert.Contains(name,RoadNetworkGenerator.GetRegisteredLocations());
        }
        finally { LocationLevelling.Prime=oldPrime; RoadNetworkGenerator.UnregisterLocation(name); }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DedicatedSpawnFallbackRunsOnceOverFramesAndNeverThrows(bool fail)
    {
        int primes=0; var oldPrime=LocationLevelling.Prime;
        LocationLevelling.Prime=()=> { primes++; if(fail) throw new InvalidOperationException("controlled spawn preparation failure"); };
        try
        {
            ZoneSystem.instance!.LocationsGenerated=true;
            RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
            // The owned generation, as at load: its locations are placed first over frames, which no synchronous call gives.
            Assert.True(RoadLifecycleManager.IsGenerating);
            Finish();
            Assert.Equal(1,primes); Assert.False(RoadLifecycleManager.IsGenerating);
            Assert.Equal(!fail,RoadNetworkGenerator.RoadsAvailable);
            int reads=world.MainReads;
            RoadLifecycleManager.OnPlayerSpawn(Vector3.zero); RoadLifecycleManager.OnWorldDataLoaded();
            Assert.Equal(1,primes); Assert.Equal(reads,world.MainReads);
        }
        finally { LocationLevelling.Prime=oldPrime; }
    }
    [Fact]
    public void ZonesExploredBeforeTheNetworkAreLeftOutBeforeAnyRoadIsPlanned()
    {
        var explored=new Vector2s(3,3);
        NetworkCutoff.SnapshotWorld(new[]{explored});
        bool leftOut=false; var oldPrime=LocationLevelling.Prime;
        LocationLevelling.Prime=()=>leftOut=NetworkCutoff.Excludes(explored);
        try { RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig()); }
        finally { LocationLevelling.Prime=oldPrime; NetworkCutoff.Forget(); }
        Assert.True(leftOut);
    }
    [Fact]
    public void SpawnFallbackDoesNotGenerateForJoinedClient()
    {
        scope.WithNetwork(server:false); ZoneSystem.instance!.LocationsGenerated=true;
        int reads=world.MainReads;
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
        Assert.Equal(reads,world.MainReads); Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
    }
    [Fact]
    public void DedicatedSpawnFallbackRetainsPublishedNetworkAfterZoneApplicationFails()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        var zones=RoadSpatialGrid.GetZonesWithRoadPoints().Take(2).ToArray();
        Assert.Equal(2,zones.Length); RoadNetworkGenerator.Reset();
        scope.RegisterHeightmap(zones[0],64,withCompiler:false);
        var broken=scope.RegisterHeightmap(zones[1],64);
        broken.m_terrainComp!.m_nview=null!;
        ZoneSystem.instance!.LocationsGenerated=true;
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
        Finish();
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.True(RoadNetworkGenerator.RoadsAvailable);
        Assert.True(RoadSpatialGrid.Statistics.StoredPointRecords>0);
        Assert.True(ZDOMan.instance!.CountWithPrefab(TerrainComp.PrefabName)>=2);
        int version=RoadSpatialGrid.RoadNetworkVersion;
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(version,RoadSpatialGrid.RoadNetworkVersion);
    }
    [Fact]
    public void WorkerFailureDiscardsPartialStateAndPublishesNoMetadata()
    {
        var log = scope.CaptureLog();
        world.Gate = world.Fail = true;
        world.Release.Set();
        Begin(); Finish();
        Assert.Equal("Failed", RoadLifecycleManager.Progress.Phase);
        // Every island's fault is said, with its island, not only the one the generation fails with.
        var said = log.Where(l => l.Contains("every island failed") && l.Contains("controlled terrain failure")).ToList();
        Assert.Equal(2, said.Count);
        Assert.Contains(said, l => l.Contains("(number 1 of the 2 built)"));
        Assert.Contains(said, l => l.Contains("(number 2 of the 2 built)"));
        Assert.Contains("controlled terrain failure", RoadLifecycleManager.Progress.Failure!);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0, RoadSpatialGrid.TotalRoadPoints);
        Assert.Empty(ZDOMan.instance!.Zdos);
        Assert.Equal(0, world.ActiveReads);
        long failedRun = RoadLifecycleManager.Progress.RunId;
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
        RoadLifecycleManager.OnWorldDataLoaded();
        Assert.Equal(failedRun, RoadLifecycleManager.Progress.RunId);
        Assert.False(RoadLifecycleManager.IsGenerating);
    }
    /// <summary>
    /// In a whole-world generation an island that fails is left out, whole, and the
    /// other islands finish and publish. The fault comes halfway through storing a road (its points and line stored, past the
    /// road's own handler): none of that island's work stays in the network, and a warning names it and how road_regen_islands
    /// builds it again.
    /// </summary>
    [Fact]
    public void AFailedIslandIsLeftOutWholeAndTheOtherIslandsPublish()
    {
        var log = scope.CaptureLog();
        int thrown = 0;
        int failedSide = 0;
        RoadNetworkGenerator.WhileStoringRoad = _ =>
        {
            if (Interlocked.Exchange(ref thrown, 1) != 0) return;
            // This island's own points, the road being stored among them (an island worker sees its own island's).
            var own = RoadSpatialGrid.SnapshotVisibleRoadPoints();
            failedSide = own.Count > 0 ? Math.Sign(own[0].Position.x) : 0;
            throw new InvalidOperationException("controlled fault while storing a road");
        };
        try
        {
            Begin(); Finish();
            Assert.Equal(1, thrown);
            Assert.NotEqual(0, failedSide);
            Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
            Assert.Equal(2, RoadLifecycleManager.Progress.Completed);
            // Finished, not complete: the progress says the failed island apart.
            Assert.Equal(1, RoadLifecycleManager.Progress.Failed);
            Assert.EndsWith("1 of 2 islands complete, 1 failed", RoadLifecycleManager.Progress.Text);
            Assert.True(RoadNetworkGenerator.RoadsAvailable);
            var points = RoadSpatialGrid.SnapshotVisibleRoadPoints();
            Assert.Contains(points, p => Math.Sign(p.Position.x) == -failedSide);
            Assert.DoesNotContain(points, p => Math.Sign(p.Position.x) == failedSide);
            Assert.DoesNotContain(RoadSpatialGrid.ReadLaidRoads(), road => road.Pieces.Any(piece => piece.Any(p => Math.Sign(p.x) == failedSide)));
            // The network's length is the kept roads' committed lengths, in the laid order (RoadSpatialGrid.ForgetOn): known.
            var kept = RoadSpatialGrid.ReadLaidRoads();
            Assert.NotEmpty(kept);
            Assert.All(kept, road => Assert.True(road.Length > 0f));
            Assert.Equal(kept.Aggregate(0f, (sum, road) => sum + road.Length), RoadSpatialGrid.CommittedPathLengthMeters);
            Assert.DoesNotContain("unknown", RoadSpatialGrid.Statistics.LengthText());
            Assert.DoesNotContain(RoadNetworkGenerator.GetRoadStartPoints(), s => Math.Sign(s.position.x) == failedSide);
            Assert.Contains(log, l => l.Contains("road_regen_islands") && l.Contains("controlled fault while storing a road"));
        }
        finally { RoadNetworkGenerator.WhileStoringRoad = null; }
    }
    /// <summary>
    /// A failed island's work that stands off its land (a ford's or bridge's banks and span, the road points over the water, a
    /// staircase or pitch there) is its island's by the worker that recorded it, not by where it stands: it is left out with
    /// the rest. Here the failed island's road records, as it is stored, a ford, a road point, a staircase and a pitch well out
    /// in the sea off its land; then the island fails after the road is all stored. None of them is left behind.
    /// </summary>
    [Fact]
    public void AFailedIslandsFordAndOffshoreWorkAreLeftOutByItsTag()
    {
        var log = scope.CaptureLog();
        int target = 0;
        int side = 0;
        int thrown = 0;
        const float marker = 777f;
        RoadNetworkGenerator.WhileStoringRoad = crossings =>
        {
            var own = RoadSpatialGrid.SnapshotVisibleRoadPoints();
            if (own.Count == 0 || Interlocked.CompareExchange(ref target, CrossIslandReads.Tag, 0) != 0) return;
            side = Math.Sign(own[0].Position.x);
            // Out in the sea between the islands (land reaches 1400 m from the middle): no land cell of either island.
            Vector2 from = new(side * 1250f, 0f), to = new(side * 1150f, 0f);
            crossings.Add(new RoadCrossing { Kind = CrossingKind.Ford, FromBank = from, ToBank = to, Center = (from + to) * 0.5f, Width = Vector2.Distance(from, to) });
            RoadSpatialGrid.CommitLevelled(new[] { (from + to) * 0.5f }, new[] { 0f }, RoadConstants.RoadWidth);
            StairStructures.Add(new StairRun { From = from, To = to, Width = RoadConstants.RoadWidth });
            RoadPitches.Record(new[] { new RoadPitches.Pitch(new List<Vector2> { from, (from + to) * 0.5f, to }, marker, 0.5f) });
        };
        RoadNetworkGenerator.AfterStoringRoad = () =>
        {
            if (target != 0 && CrossIslandReads.Tag == target && Interlocked.Exchange(ref thrown, 1) == 0)
                throw new InvalidOperationException("controlled fault after storing a road");
        };
        try
        {
            Begin(); Finish();
            Assert.Equal(1, thrown);
            Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
            Assert.True(RoadNetworkGenerator.RoadsAvailable);
            Assert.Contains(RoadSpatialGrid.SnapshotVisibleRoadPoints(), p => Math.Sign(p.Position.x) == -side);
            Assert.DoesNotContain(RoadSpatialGrid.SnapshotVisibleRoadPoints(), p => Math.Sign(p.Position.x) == side);
            Assert.DoesNotContain(RoadNetworkGenerator.GetRoadCrossings(), c => c.Island == target || Math.Sign(c.FromBank.x) == side);
            Assert.DoesNotContain(StairStructures.Runs, run => run.Island == target || Math.Sign(run.From.x) == side);
            Assert.NotEqual(marker, RoadPitches.Stored().longest);
            Assert.DoesNotContain(RoadNetworkGenerator.GetRoadStartPoints(), s => Math.Sign(s.position.x) == side);
            // The summary counts the roads published, not the failed island's stored before it failed.
            Assert.Contains(log, l => l.Contains($"Roads done: {RoadNetworkGenerator.GetRoadStartPoints().Count} road(s)"));
        }
        finally { RoadNetworkGenerator.WhileStoringRoad = null; RoadNetworkGenerator.AfterStoringRoad = null; }
    }
    [Fact]
    public void HeldWorkersReuseSnapshotBetweenPublicationDeadlinesButCompletionPublishesImmediately()
    {
        world.Gate=true; Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        var run=typeof(RoadLifecycleManager).GetField("m_generation",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        var clock=(Stopwatch)run.GetType().GetField("Clock",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(run)!;
        clock.Stop(); // Hold the real owner's clock between deadlines without adding a runtime scheduler abstraction.
        RoadLifecycleManager.Tick(); var held=RoadLifecycleManager.Progress;
        for(int frame=0;frame<1000;frame++) RoadLifecycleManager.Tick();
        Assert.Same(held,RoadLifecycleManager.Progress);
        world.Release.Set(); Finish();
        Assert.NotSame(held,RoadLifecycleManager.Progress);
        Assert.Equal("Complete",RoadLifecycleManager.Progress.Phase); Assert.Equal(2,RoadLifecycleManager.Progress.Completed);
    }
    [Fact]
    public void SingleIslandNestedPricingReportsToItsOneLogicalSlot()
    {
        ProceduralRoadsPlugin.IslandRoadPercentage.Value=50;
        // A third destination on each island: an island without the spawn has no root (RoadNetworkGenerator.GenerateIslandRoads), so its
        // pairs are its destinations' alone, and nested pricing needs more than one pair.
        foreach (var (x, z) in new[] { (-1700f, -150f), (1850f, -150f) })
            TestLocations.Add(ZoneSystem.instance!, new ZoneSystem.LocationInstance
            { m_position = new Vector3(x, 45f, z), m_location = new ZoneSystem.ZoneLocation
                { m_prefab = new SoftReferenceableAssets.SoftReference<GameObject>("WoodVillage1"), m_exteriorRadius = 12 } });
        world.Gate=true;
        Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        var run=typeof(RoadLifecycleManager).GetField("m_generation",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        var work=(RoadNetworkGenerator.GenerationWork)run.GetType().GetField("Work",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(run)!;
        world.PricingGate=()=> {
            var activity=work.Activity!.Snapshot()[0];
            return activity.Stage=="Pricing" && activity.SearchSteps>0 && activity.ActiveSearches>0;
        };
        world.Gate=false; world.Release.Set();
        try
        {
            Hang.For(world.PricingEntered, "no island was pricing");
            var pricing=Assert.Single(work.Activity!.Snapshot());
            Assert.Equal("Pricing",pricing.Stage); Assert.True(pricing.SearchSteps>0); Assert.True(pricing.ActiveSearches>0);
            Assert.Equal(0,pricing.Processed); Assert.Equal(0,pricing.Reached);
        }
        finally { world.PricingRelease.Set(); }
        Finish();
        var row=Assert.Single(RoadLifecycleManager.Progress.Islands);
        Assert.Equal(1,RoadLifecycleManager.Progress.Total);
        Assert.Equal(2,DevBuild.IslandWorkers);
        Assert.True(row.PricesTotal>=3); Assert.Equal(row.PricesTotal,row.PricesCompleted);
        Assert.True(row.SearchSteps>0); Assert.Equal(0,row.ActiveSearches);
        Assert.Equal(row.Destinations,row.Processed);
        Assert.Equal(RoadSpatialGrid.TotalRoadLength/1000d,row.Kilometres,5);
    }
    [Fact]
    public void RealIslandRowsMatchFinalReachAndCommittedLengthAuthorities()
    {
        world.Gate=true; Begin(); AdvanceToCompute();
        Hang.Until(()=>world.ActiveReads==2,"the two islands did not both read the world");
        var run=typeof(RoadLifecycleManager).GetField("m_generation",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        var work=(RoadNetworkGenerator.GenerationWork)run.GetType().GetField("Work",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(run)!;
        world.Release.Set(); Finish();
        var rows=RoadLifecycleManager.Progress.Islands;
        Assert.Equal(2,rows.Count);
        foreach(var row in rows)
        {
            var selected=work.Islands[row.Island-1].Locations;
            Assert.Equal(selected.Count,row.Processed); Assert.Equal(selected.Count,row.Destinations);
            Assert.Equal(selected.Count(d=>RoadNetworkGenerator.Reached(d.position,d.radius, TestRecord.Current)),row.Reached);
            Assert.Equal("Finished",row.Stage); Assert.False(row.Active); Assert.Equal(0,row.ActiveSearches);
            Assert.Equal(row.PricesTotal,row.PricesCompleted); Assert.True(row.SearchSteps>0);
        }
        Assert.Equal(RoadSpatialGrid.TotalRoadLength/1000d,rows.Sum(r=>r.Kilometres),5);
        Assert.Equal(RoadSpatialGrid.TotalRoadLength/1000d,RoadLifecycleManager.Progress.TotalKilometres!.Value,5);
        Assert.Empty(RoadLifecycleManager.Progress.ActiveIslands);
    }
    [Fact]
    public void AsyncTwoIslandNetworkMatchesSerialBytes()
    {
        DevBuild.IslandWorkers = 1;
        RoadLifecycleManager.DisableActivityForTests=true;
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        byte[] serial = RoadSpatialGrid.SerializeAllRoadPoints()!;
        int version = RoadSpatialGrid.RoadNetworkVersion;
        var starts = RoadNetworkGenerator.GetRoadStartPoints().Select(p => p.ToString()).OrderBy(p => p, StringComparer.Ordinal).ToArray();
        var crossings = RoadNetworkPersistence.SerializeRoadCrossings(RoadNetworkGenerator.GetRoadCrossings());
        Assert.True(RoadSpatialGrid.TotalRoadPoints > 0);
        RoadNetworkGenerator.Reset();
        DevBuild.IslandWorkers = 2;
        RoadLifecycleManager.DisableActivityForTests=false;
        RoadPreparation.CheckpointsPerTickForTests=1;
        Begin(); Finish();
        Assert.Equal(CanonicalRecords(serial), CanonicalRecords(RoadSpatialGrid.SerializeAllRoadPoints()!));
        Assert.Equal(2, RoadLifecycleManager.Progress.Total);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(starts, RoadNetworkGenerator.GetRoadStartPoints().Select(p => p.ToString()).OrderBy(p => p, StringComparer.Ordinal).ToArray());
        Assert.Equal(crossings, RoadNetworkPersistence.SerializeRoadCrossings(RoadNetworkGenerator.GetRoadCrossings()));
    }
    /// <summary>Islands started by the memory available (GenerationMemory.IslandAdmission) build the serial network at any
    /// count: two workers with memory for one island at a time (the second waits for the first) and with memory to spare.</summary>
    [Fact]
    public void IslandsStartedByAvailableMemoryMatchSerialBytesAtAnyCount()
    {
        Func<long?> reader = GenerationMemory.AvailableBytes;
        try
        {
            DevBuild.IslandWorkers = 1;
            RoadLifecycleManager.DisableActivityForTests=true;
            RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            byte[] serial = RoadSpatialGrid.SerializeAllRoadPoints()!;
            int version = RoadSpatialGrid.RoadNetworkVersion;
            var crossings = RoadNetworkPersistence.SerializeRoadCrossings(RoadNetworkGenerator.GetRoadCrossings());
            Assert.True(RoadSpatialGrid.TotalRoadPoints > 0);
            foreach (long available in new[] { 0L, 64L << 30 })
            {
                RoadNetworkGenerator.Reset();
                DevBuild.IslandWorkers = 2;
                GenerationMemory.AvailableBytes = () => available;
                var log = scope.CaptureLog();
                RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
                Assert.Equal(CanonicalRecords(serial), CanonicalRecords(RoadSpatialGrid.SerializeAllRoadPoints()!));
                Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
                Assert.Equal(crossings, RoadNetworkPersistence.SerializeRoadCrossings(RoadNetworkGenerator.GetRoadCrossings()));
                Assert.Contains(log, l => l.Contains(available == 0 ? "at most 1 built at once of 2 worker(s)" : "of 2 worker(s), 0 waited"));
            }
        }
        finally { GenerationMemory.AvailableBytes = reader; }
    }
    /// <summary>The network started Mistlands first is the serial one: the island with Mistlands, chosen second, starts first
    /// and keeps its number.</summary>
    [Fact]
    public void ANetworkStartedMistlandsFirstMatchesSerialBytes()
    {
        world.MistEast = true;
        try
        {
            DevBuild.IslandWorkers = 1;
            RoadLifecycleManager.DisableActivityForTests=true;
            RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
            byte[] serial = RoadSpatialGrid.SerializeAllRoadPoints()!;
            var starts = RoadNetworkGenerator.GetRoadStartPoints().Select(p => p.ToString()).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            var crossings = RoadNetworkPersistence.SerializeRoadCrossings(RoadNetworkGenerator.GetRoadCrossings());
            Assert.True(RoadSpatialGrid.TotalRoadPoints > 0);
            RoadLifecycleManager.DisableActivityForTests=false;
            {
                RoadNetworkGenerator.Reset();
                DevBuild.IslandWorkers = 2;
                Begin(); AdvanceToCompute();
                var run=typeof(RoadLifecycleManager).GetField("m_generation",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
                var work=(RoadNetworkGenerator.GenerationWork)run.GetType().GetField("Work",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(run)!;
                Finish();
                Assert.Equal(2, work.Islands.Count);
                int mist = work.Islands.FindIndex(i => i.Island.Center.x > 0);
                Assert.Equal(1, mist);
                Assert.Equal(mist, work.StartOrder(work.World)[0]);
                Assert.Equal(CanonicalRecords(serial), CanonicalRecords(RoadSpatialGrid.SerializeAllRoadPoints()!));
                Assert.Equal(starts, RoadNetworkGenerator.GetRoadStartPoints().Select(p => p.ToString()).OrderBy(p => p, StringComparer.Ordinal).ToArray());
                Assert.Equal(crossings, RoadNetworkPersistence.SerializeRoadCrossings(RoadNetworkGenerator.GetRoadCrossings()));
            }
        }
        finally { world.MistEast = false; }
    }
    private static string[] CanonicalRecords(byte[] bytes)
    {
        using var input = new BinaryReader(new MemoryStream(bytes));
        // The one current format (RoadSpatialGrid.SerializeAllRoadPoints): every point carries its flags and its addition,
        // an into-location point its location (a road carried on into a location, RoadNetworkGenerator CarryOnToEdges).
        Assert.Equal(RoadSpatialGrid.SavedFormat,input.ReadInt32());
        Assert.Equal(RoadSpatialGrid.SavedEncoding,input.ReadInt32());
        int cells = input.ReadInt32();
        var records = new List<string>();
        for (int c = 0; c < cells; c++)
        {
            int x = input.ReadInt32(), z = input.ReadInt32(), points = input.ReadInt32();
            for (int p = 0; p < points; p++)
            {
                var record = new List<byte>(input.ReadBytes(21));
                bool into = record[18] != 0;
                if (into) record.AddRange(input.ReadBytes(8));
                record.AddRange(input.ReadBytes(4));
                records.Add(x + ":" + z + ":" + Convert.ToBase64String(record.ToArray()));
            }
        }
        { int parents = input.ReadInt32(); for (int i = 0; i < parents; i++) input.ReadInt32(); }
        Assert.Equal(1,input.ReadByte()); input.ReadSingle(); // Separate statistics tests assert exact length persistence.
        Assert.Equal(input.BaseStream.Length, input.BaseStream.Position);
        return records.OrderBy(r => r, StringComparer.Ordinal).ToArray();
    }
    [Fact]
    public void LastCompletionPublishedBetweenObservationAndTaskCheckIsConsumed()
    {
        world.Gate = true;
        Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        var run = typeof(RoadLifecycleManager).GetField("m_generation", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var worker = (Task)run.GetType().GetField("Worker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(run)!;
        RoadLifecycleManager.BeforeWorkerCompletionCheck = () =>
        {
            // Exactly the former race: the first drain has observed no completions, then the workers publish and exit.
            world.Release.Set();
            Hang.Until(() => worker.IsCompleted, "the generation's worker did not end");
        };
        RoadLifecycleManager.Tick();
        RoadLifecycleManager.BeforeWorkerCompletionCheck = null;
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(2, RoadLifecycleManager.Progress.Completed);
    }
    [Fact]
    public void ApplicationFailureRetainsTheFinalNetworkAndPriorWorldSideEffects()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        var zones = RoadSpatialGrid.GetZonesWithRoadPoints().Take(2).ToArray();
        Assert.Equal(2, zones.Length);
        RoadNetworkGenerator.Reset();
        scope.RegisterHeightmap(zones[0], 64, withCompiler: false);
        var broken = scope.RegisterHeightmap(zones[1], 64);
        broken.m_terrainComp!.m_nview = null!; // fails after the first loaded zone has created its compiler
        Begin(); Finish();
        Assert.Equal("ApplicationFailed", RoadLifecycleManager.Progress.Phase);
        Assert.True(RoadNetworkGenerator.RoadsAvailable);
        Assert.True(RoadSpatialGrid.TotalRoadPoints > 0);
        Assert.True(ZDOMan.instance!.CountWithPrefab(TerrainComp.PrefabName) >= 2);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }
    /// <summary>The spawn fallback (no world-load hook): the owned generation when the host's player spawns, run to its end.</summary>
    private static void SpawnWithoutWorldLoad()
    {
        ZoneSystem.instance!.LocationsGenerated = true;
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
        if (RoadLifecycleManager.IsGenerating) Finish();
    }
    [Fact]
    public void SpawnFallbackFailingBeforePublicationSaysNoNetworkWasPublished()
    {
        int attempts = 0;
        LocationLevelling.PrimeIncremental=_=>{ attempts++; return new FaultingPrime(); };
        var log = scope.CaptureLog();
        SpawnWithoutWorldLoad();
        Assert.Contains(log, l => l.Contains("Road generation failed; no network was published"));
        Assert.Equal("Failed", RoadLifecycleManager.Progress.Phase);
        Assert.DoesNotContain(log, l => l.Contains("network retained"));
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0, RoadSpatialGrid.TotalRoadPoints);
        Assert.Equal(1, attempts);
        // Once per world: a failed attempt is not retried.
        SpawnWithoutWorldLoad();
        Assert.Equal(1, attempts);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
    }
    [Fact]
    public void SpawnFallbackFailingWhileApplyingKeepsThePublishedNetworkAndSaysSo()
    {
        RoadNetworkGenerator.GenerateRoads(RoadRules.FromConfig());
        var zones = RoadSpatialGrid.GetZonesWithRoadPoints().Take(2).ToArray();
        Assert.Equal(2, zones.Length);
        RoadNetworkGenerator.Reset();
        scope.RegisterHeightmap(zones[0], 64, withCompiler: false);
        var broken = scope.RegisterHeightmap(zones[1], 64);
        broken.m_terrainComp!.m_nview = null!; // fails after the first loaded zone has created its compiler
        var log = scope.CaptureLog();
        SpawnWithoutWorldLoad();
        Assert.Contains(log, l => l.Contains("was completed and kept, but a later step failed") && l.Contains("network retained"));
        Assert.DoesNotContain(log, l => l.Contains("no network was published"));
        Assert.Equal("ApplicationFailed", RoadLifecycleManager.Progress.Phase);   // not "Complete"
        Assert.True(RoadNetworkGenerator.RoadsAvailable);
        Assert.True(RoadSpatialGrid.TotalRoadPoints > 0);
        Assert.True(ZDOMan.instance!.CountWithPrefab(TerrainComp.PrefabName) >= 2);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }
    [Fact]
    public void ReverseIslandCompletionCountsFinishedWorkAndSnapshotsStayImmutable()
    {
        world.Gate = world.Reverse = true;
        Begin(); AdvanceToCompute();
        Hang.For(world.Entered, "no island worker read the world");
        var initial = RoadLifecycleManager.Progress;
        world.RightRelease.Set();
        Hang.Until(() => RoadLifecycleManager.Progress.Completed == 1, "the first island did not finish", RoadLifecycleManager.Tick);
        var middle = RoadLifecycleManager.Progress;
        Assert.Equal(0, initial.Completed);
        Assert.Equal(2, middle.Total);
        Assert.True(RoadLifecycleManager.IsGenerating);
        for (int frame = 0; frame < 10; frame++) RoadLifecycleManager.Tick();
        Assert.Equal(1, RoadLifecycleManager.Progress.Completed);
        world.Release.Set(); Finish();
        Assert.Equal(1, middle.Completed);
        Assert.Equal(2, RoadLifecycleManager.Progress.Completed);
    }
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DisabledAndNonHostLoadsNeverClaimARun(bool enabled, bool server)
    {
        DevBuild.GenerateOnLoad = enabled;
        ZNet.instance!.Server = server;
        Begin();
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(RoadNetworkGenerator.RoadsAvailable);
    }
    [Fact]
    public void ZeroSelectedIslandsCompletesAsAnEmptyNetwork()
    {
        ProceduralRoadsPlugin.IslandRoadPercentage.Value = 0;
        Begin(); Finish();
        Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
        Assert.Equal(0, RoadLifecycleManager.Progress.Total);
        Assert.True(RoadNetworkGenerator.RoadsAvailable);
        Assert.Equal(0, RoadSpatialGrid.TotalRoadPoints);
    }

    [Theory]
    [InlineData("1.4.4", ZNet.ConnectionStatus.ErrorVersion)]
    [InlineData("1.0.0", ZNet.ConnectionStatus.ErrorVersion)]
    [InlineData("2.0.0", ZNet.ConnectionStatus.Connected)]
    [InlineData("2.1.0", ZNet.ConnectionStatus.Connected)]
    [InlineData(null, ZNet.ConnectionStatus.Connected)]
    public void OnlyLegacyRoadClientsAreTurnedAway(string? version, ZNet.ConnectionStatus expected)
    {
        Assert.Equal(expected, Join(303, version));
    }

    // A client joining this server through the game's handshake; the server's PeerInfo goes through JoinHold
    // first, as the mod's prefix on ZNet.RPC_PeerInfo does. Returns the status the client ends with.
    private static ZNet.ConnectionStatus Join(long uid, string? version = null) => Join(uid, version, knowsHolds: false).status;

    // The same, and the calls the server made to it. A client that knows the server's word of a hold says so in its handshake and has
    // the mod's handler, as its prefix on ZNet.OnNewConnection registers it.
    private static (ZNet.ConnectionStatus status, List<(string Method, object[] Args)> told) Join(long uid, string? version, bool knowsHolds)
    {
        var server=ZNet.instance; var client=new ZNet { Uid=uid };
        var serverEnd=new ZSteamSocket(76561190000000000+(ulong)uid); var clientEnd=new ZSteamSocket(76561190000000001);
        SocketDouble.Link(serverEnd,clientEnd);
        var atServer=new ZNetPeer(serverEnd,server:false); var atClient=new ZNetPeer(clientEnd,server:true);
        server.OnNewConnection(atServer);
        atServer.m_rpc.Register<ZPackage>("VersionCheck", (rpc, pkg) => PeerFormat.Heard(rpc, PeerFormat.Read(pkg)));
        atServer.m_rpc.Register<ZPackage>("PeerInfo",(rpc,pkg)=> { if(!JoinHold.Refuse(rpc, PeerFormat.Of(rpc))) server.RPC_PeerInfo(rpc,pkg); });
        if (version != null)
        {
            var answer = new ZPackage();
            answer.Write(version);
            atClient.m_rpc.Invoke("VersionCheck", answer);
        }
        if (knowsHolds) { atClient.m_rpc.Invoke("VersionCheck", PeerFormat.Say()); JoinHold.Connecting(atClient.m_rpc); }
        client.OnNewConnection(atClient);
        for(int i=0;i<4;i++) { server.UpdatePeers(0); client.UpdatePeers(0); }
        return (client.Status, atServer.m_rpc.Invoked);
    }

    /// <summary>A client that knows the message, refused while the world is held, is told why before the game's refusal, on the same
    /// connection, and adds the line; one without the mod, or that says no format, is sent what the game sends and nothing else. Joining
    /// once the hold is over leaves no line, nor does a later "server full" of a server that is full.</summary>
    [Fact]
    public void AClientThatKnowsTheMessageIsToldWhyItIsHeldBeforeItIsRefused()
    {
        world.Gate = true; Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        var (status, told) = Join(301, null, knowsHolds: true);
        Assert.Equal(ZNet.ConnectionStatus.ErrorFull, status);
        int why = told.FindIndex(c => c.Method == JoinHold.HeldRpc), refused = told.FindIndex(c => c.Method == "Error");
        Assert.True(why >= 0 && why < refused, string.Join(", ", told.Select(c => c.Method)));
        Assert.Equal(new object[] { (int)JoinHold.Hold.Building }, told[why].Args);
        Assert.Equal("The roads are still being built. Try again later.", JoinHold.ConnectFailedNote(status));

        foreach (string? other in new[] { null, "1.4.4", "2.0.0" })
        {
            (status, told) = Join(302, other, knowsHolds: false);
            Assert.Equal(ZNet.ConnectionStatus.ErrorFull, status);
            Assert.DoesNotContain(told, c => c.Method == JoinHold.HeldRpc);
            Assert.Equal(new object[] { (int)ZNet.ConnectionStatus.ErrorFull }, told.Single(c => c.Method == "Error").Args);
        }

        world.Release.Set(); Finish();
        (status, told) = Join(303, null, knowsHolds: true);
        Assert.Equal(ZNet.ConnectionStatus.Connected, status);
        Assert.DoesNotContain(told, c => c.Method == JoinHold.HeldRpc);
        Assert.Null(JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorFull));
    }
    [Fact]
    public void RefusedAndPendingJoinsDoNotCancelAnOperatorRun()
    {
        var previous = RoadLifecycleManager.WorldCannotHold;
        RoadLifecycleManager.WorldCannotHold = JoinHold.ConnectedPlayerRefusal;
        try
        {
            ZoneSystem.instance!.LocationsGenerated = true;
            world.Gate = true;
            Assert.Null(RoadLifecycleManager.BeginForOperator(RoadRules.Plain, null, _ => { }));
            AdvanceToCompute();
            Hang.For(world.Entered, "no island worker read the world");
            Assert.Equal(ZNet.ConnectionStatus.ErrorFull, Join(102));
            // Keep a second connection in the pre-PeerInfo state across the operator's next tick.
            ZNet.instance.Peers[103] = new ZNetPeer { Ready = false };
            RoadLifecycleManager.Tick();
            Assert.Equal("Generating", RoadLifecycleManager.Progress.Phase);
            world.Release.Set();
            Finish();
            Assert.Equal("Complete", RoadLifecycleManager.Progress.Phase);
            Assert.Equal(ZNet.ConnectionStatus.Connected, Join(104));
        }
        finally
        {
            world.Release.Set();
            RoadLifecycleManager.WorldCannotHold = previous;
        }
    }

    [Theory]
    [InlineData(ProceduralRoadsPlugin.Toggle.Off, 1)]
    [InlineData(ProceduralRoadsPlugin.Toggle.On, 2)]
    public void JoinsAreHeldWhileTheNetworkIsBuiltAndAdmittedOnceItIsDone(ProceduralRoadsPlugin.Toggle setting, int islands)
    {
        ProceduralRoadsPlugin.GenerateAllRoadsFirst.Value = setting;
        Assert.Null(JoinHold.Reason);
        Assert.Equal(ZNet.ConnectionStatus.Connected,Join(101));
        world.Gate=true; Begin();
        Assert.Equal("Preparing",RoadLifecycleManager.Progress.Phase);
        Assert.Contains("s in",JoinHold.Reason);
        Assert.Equal(ZNet.ConnectionStatus.ErrorFull,Join(102));
        AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        Assert.StartsWith($"Generating roads: 0 of {islands} islands complete",JoinHold.Reason);
        Assert.Equal(ZNet.ConnectionStatus.ErrorFull,Join(103));
        world.Release.Set(); Finish();
        Assert.Equal("Complete",RoadLifecycleManager.Progress.Phase);
        Assert.Null(JoinHold.Reason);
        Assert.Equal(2 - islands, StagedIslands.Left);
        Assert.Equal(ZNet.ConnectionStatus.Connected,Join(104));
    }

    /// <summary>A hosted world: a peer joining while the host waits to play on its starting area is refused with
    /// the game's "server full" and the waiting reason, and sent nothing; Play now sends nothing either; a peer joining after it
    /// is admitted and sent the network as published, once (the join's send, VersionHandshake), and a second ask with nothing
    /// changed sends nothing.</summary>
    [Fact]
    public void AHostedJoinIsRefusedWhileTheHostWaitsAndAdmittedAfterPlayNowWithOneSend()
    {
        ZNet.instance.Dedicated = false;
        ProceduralRoadsPlugin.GenerateAllRoadsFirst.Value = ProceduralRoadsPlugin.Toggle.Off;
        RoadNetworkSync.Register(_ => PeerFormat.Ours);
        var rpc = Jotunn.Managers.NetworkManager.Instance.Rpcs[RoadNetworkSync.RpcName];
        try
        {
            Begin(); Finish();
            long run = RoadLifecycleManager.Progress.RunId;
            Assert.True(RoadLifecycleManager.WaitingToPlay);
            var log = scope.CaptureLog();
            int before = rpc.Sent.Count;
            Assert.EndsWith("; the host has not entered the world yet", JoinHold.Reason);
            Assert.Equal(ZNet.ConnectionStatus.ErrorFull, Join(102));
            RoadNetworkSync.Publish();
            Assert.Equal(before, rpc.Sent.Count);
            Assert.True(RoadLifecycleManager.PlayNow(run));
            Assert.Null(JoinHold.Reason);
            Assert.Equal(before, rpc.Sent.Count);
            Assert.Equal(ZNet.ConnectionStatus.Connected, Join(103));
            RoadNetworkSync.Publish();
            RoadNetworkSync.Publish();
            Assert.Single(rpc.Sent.Skip(before));
            Assert.Single(log, l => l.Contains($"[SYNC] sent peer ") && l.Contains($" the road network {RoadSpatialGrid.RoadNetworkVersion} "));
        }
        finally
        {
            RoadNetworkSync.Register(_ => default);
            RoadNetworkSync.Reset();
        }
    }

    /// <summary>The spawn fallback on a hosted world (its load went past the loading screen, so its player spawned before the
    /// network was decided) stages as any hosted first load: once the starting area is built the host waits, held where it
    /// stands (HoldsForGeneration: the panel shows and its player takes no input; HoldsTheWorld), while the queue builds the
    /// island left for later with the host's player as a reference (the plugin's Update passes the player references while the
    /// host waits); Play now, with no spawn pending, lets the host go once, and a later spawn starts nothing.</summary>
    [Fact]
    public void AHostedSpawnFallbackHoldsTheHostInTheWorldUntilPlayNow()
    {
        ZNet.instance.Dedicated = false;
        ProceduralRoadsPlugin.GenerateAllRoadsFirst.Value = ProceduralRoadsPlugin.Toggle.Off;
        ZoneSystem.instance!.LocationsGenerated = true;
        RoadLifecycleManager.OnPlayerSpawn(new Vector3(-1800f, 45f, 0f));
        Assert.True(RoadLifecycleManager.IsGenerating);
        Assert.Equal(RoadPlayNow.Preparing, RoadLifecycleManager.Progress.PlayNow);
        long run = RoadLifecycleManager.Progress.RunId;
        Finish();
        Assert.True(RoadLifecycleManager.WaitingToPlay);
        Assert.True(RoadLifecycleManager.HoldsForGeneration);
        Assert.True(RoadLifecycleManager.HoldsTheWorld);
        Assert.DoesNotContain(RoadSpatialGrid.SnapshotAllRoadPoints(), p => p.p.x > 0f);
        var host = new[] { (-1800f, 0f) };
        Hang.Until(() => StagedIslands.Running != null, "the queue started no island", () => StagedIslands.Tick(host));
        Assert.True(RoadLifecycleManager.PlayNow(run));
        Assert.False(RoadLifecycleManager.WaitingToPlay);
        Assert.False(RoadLifecycleManager.HoldsForGeneration);
        Assert.False(RoadLifecycleManager.HoldsTheWorld);
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.Equal(run, RoadLifecycleManager.Progress.RunId);
        while (StagedIslands.Holds) { StagedIslands.Tick(host); Thread.Yield(); }
        Assert.Contains(RoadSpatialGrid.SnapshotAllRoadPoints(), p => p.p.x > 0f);
    }

    /// <summary>A hosted start cancelled while its starting area is built (Cancel and return to menu) offers no Play now from
    /// the cancel on: its snapshots while it stops and returns to the menu say nothing of a starting area (no Play now, no
    /// "Preparing starting area" prefix, Cancel alone in the footer; RoadGenerationPanelTests.AStoppedStartSaysNothingOfAStartingArea).</summary>
    [Fact]
    public void ACancelledHostedStartOffersNoPlayNow()
    {
        ZNet.instance.Dedicated = false;
        ProceduralRoadsPlugin.GenerateAllRoadsFirst.Value = ProceduralRoadsPlugin.Toggle.Off;
        int menus = 0; RoadLifecycleManager.ReturnToMenuForTests = () => menus++;
        world.Gate = true; Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        Assert.Equal(RoadPlayNow.Preparing, RoadLifecycleManager.Progress.PlayNow);
        Assert.Equal(RoadGenerationPanel.PreparingPrefix, RoadGenerationPanel.SummaryPrefix(RoadLifecycleManager.Progress));
        long run = RoadLifecycleManager.Progress.RunId;
        Assert.True(RoadLifecycleManager.RequestCancel(run));
        Assert.Equal(("Stopping", RoadPlayNow.None), (RoadLifecycleManager.Progress.Phase, RoadLifecycleManager.Progress.PlayNow));
        Assert.False(RoadGenerationPanel.PlayShown(RoadLifecycleManager.Progress));
        Assert.Equal("", RoadGenerationPanel.SummaryPrefix(RoadLifecycleManager.Progress));
        world.Release.Set();
        Hang.Until(() => menus == 1, "the menu was not dispatched", RoadLifecycleManager.Tick);
        Assert.Equal(("ReturningToMenu", RoadPlayNow.None), (RoadLifecycleManager.Progress.Phase, RoadLifecycleManager.Progress.PlayNow));
        Assert.False(RoadGenerationPanel.PlayShown(RoadLifecycleManager.Progress));
    }
    [Theory]
    [InlineData("failure")]
    [InlineData("stop")]
    [InlineData("cancel")]
    public void AGenerationThatEndsWithoutANetworkLeavesNoJoinHeld(string terminal)
    {
        world.Gate=true; Begin(); AdvanceToCompute(); Hang.For(world.Entered, "no island worker read the world");
        Assert.NotNull(JoinHold.Reason);
        if(terminal=="failure") { world.Fail=true; world.Release.Set(); Finish(); Assert.Equal("Failed",RoadLifecycleManager.Progress.Phase); }
        else if(terminal=="stop")
        {
            // Cancel and return to menu: workers still stopping, the run not over, yet nothing will be built.
            Assert.True(RoadLifecycleManager.RequestCancel(RoadLifecycleManager.Progress.RunId));
            Assert.True(RoadLifecycleManager.IsGenerating); Assert.Equal("Stopping",RoadLifecycleManager.Progress.Phase);
            // The world is still held while the workers stop (HoldsTheWorld): a peer joining now would get no zones.
            Assert.NotNull(JoinHold.Reason);
            Assert.Equal(ZNet.ConnectionStatus.ErrorFull,Join(202));
            world.Release.Set(); RoadLifecycleManager.CancelAndDrain();
        }
        else { RoadLifecycleManager.CancelAndDrain(); Assert.Equal("Cancelled",RoadLifecycleManager.Progress.Phase); }
        Assert.Null(JoinHold.Reason);
        Assert.Equal(ZNet.ConnectionStatus.Connected,Join(201));
        world.Release.Set();
    }

    /// <summary>An island built off the main thread (StagedIslands.Start) parks at a real stop check with a road stored. A zone the
    /// game generates now (the spawn's seam, before vanilla reads the zone) where no road of it runs leaves it going on; one its road
    /// runs through tells it to stop, and it publishes no more. The game waits for it in neither: what it wrote is in no read of the
    /// zone. Once let go of nothing of it is left. With no attempt, and for a zone off its land, the seam does nothing.</summary>
    [Fact]
    public void AZoneGeneratedOnAStagedIslandsLandStopsItOnlyWhereItsRoadRuns()
    {
        const int tag = 4;
        Vector2s near = ZoneSystem.GetZone(new Vector3(1925f, 0f, 0f)), beside = ZoneSystem.GetZone(new Vector3(1925f, 0f, 300f)), far = ZoneSystem.GetZone(new Vector3(-1925f, 0f, 0f));
        int Mine() => CrossIslandReads.On(tag, () => RoadSpatialGrid.GetRoadPointsInZone(near).Count);
        int before = Mine();
        ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(near);
        using var parked = new ManualResetEventSlim(false);
        bool pastTheStop = false;
        var attempt = StagedIslands.Start(tag, zone => zone.x > 0, p => p.x > 0f, stop => CrossIslandReads.On(tag, () =>
        {
            var path = new List<Vector2> { new(1900f, 0f), new(1950f, 0f) };
            StagedIslands.Stores(() => new[] { near });
            RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(path, path.ConvertAll(_ => 45f), 4f, 50f, false));
            parked.Set();
            stop.WaitHandle.WaitOne();
            RoadLifecycleManager.ThrowIfCancellationRequested();
            pastTheStop = true;
            return 0;
        }));
        try
        {
            Hang.For(parked, "the staged worker never parked");
            Assert.True(CrossIslandReads.IsHidden(tag));
            Assert.True(Mine() > before);
            Assert.Equal(before, RoadSpatialGrid.GetRoadPointsInZone(near).Count);
            ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(far);
            Assert.Same(attempt, StagedIslands.Running);
            Assert.True(StagedIslands.Publishes(attempt));

            // A zone of its land no road of it runs through: it goes on.
            ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(beside);
            Assert.True(StagedIslands.Publishes(attempt));

            // A zone of its land generated already is read as the published network leaves it.
            ZoneSystem.instance!.m_generatedZones.Add(near);
            ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(near);
            Assert.Same(attempt, StagedIslands.Running);
            Assert.True(StagedIslands.Publishes(attempt));
            ZoneSystem.instance.m_generatedZones.Remove(near);
            ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Prefix(near);
            Assert.True(attempt.Stop.IsCancellationRequested);
            Assert.False(StagedIslands.Publishes(attempt));
            Assert.Equal(before, RoadSpatialGrid.GetRoadPointsInZone(near).Count);
            StagedIslands.Drain(attempt);
            Assert.True(attempt.Drained);
            Assert.False(pastTheStop);
            Assert.Null(StagedIslands.Running);
            Assert.False(CrossIslandReads.AnyHidden);
            Assert.False(StagedIslands.Publishes(attempt));
            Assert.Equal(before, Mine());
        }
        // The background budget its start made ends with it (no queue releases it).
        finally { StagedIslands.Drain(); CrossIslandReads.EndStaging(); RoadParallel.EndBudget(); }
    }
}
