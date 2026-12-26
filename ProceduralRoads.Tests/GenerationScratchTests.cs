using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

public sealed class GenerationScratchTests
{
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    [Fact]
    public async System.Threading.Tasks.Task BackgroundWorkerReleasesTerrainWhenItsSchedulerStops()
    {
        var scheduler = RoadParallel.BeginBackground();
        RoadNetworkGenerator.GenerationScratch? scratch;
        try
        {
            scratch = await System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                RoadStairRuns.GroundAtVertex(1, 1, new Flat());
                return (RoadNetworkGenerator.GenerationScratch?)typeof(RoadStairRuns)
                    .GetField("t_ground", PrivateStatic)!.GetValue(null);
            }, CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.None, scheduler);
        }
        finally { RoadParallel.EndBackground(); RoadParallel.EndBudget(); }
        Assert.NotNull(scratch);
        Assert.True(scratch!.Released);
    }

    /// <summary>A background worker with nothing left to do (its island's pricing is done, the island still being built) holds no
    /// buffers, and makes them again with its next work.</summary>
    [Fact]
    public async System.Threading.Tasks.Task ABackgroundWorkerWithNothingToDoHoldsNoBuffers()
    {
        var scheduler = RoadParallel.BeginBackground();
        try
        {
            System.Threading.Tasks.Task<RoadNetworkGenerator.GenerationScratch> Read() => System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                RoadStairRuns.GroundAtVertex(1, 1, new Flat());
                var scratch = (RoadNetworkGenerator.GenerationScratch)typeof(RoadStairRuns).GetField("t_ground", PrivateStatic)!.GetValue(null)!;
                Assert.False(scratch.Released);
                return scratch;
            }, CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.None, scheduler);
            var first = await Read();
            Hang.Until(() => first.Released, "the idle worker kept its buffers");
            await Read();
        }
        finally { RoadParallel.EndBackground(); RoadParallel.EndBudget(); }
    }

    /// <summary>A spare worker that laid a staircase ahead keeps its buffers for the next road, and lets go of them once a whole
    /// road of the island it laid for was built without it; other islands' roads do not count.</summary>
    [Fact]
    public void ASpareWorkerIdleForAWholeRoadHoldsNoBuffers()
    {
        int workers = RoadParallel.Configured;
        RoadNetworkGenerator.Reset();
        RoadParallel.Configured = 2;
        RoadParallel.Islands(1);
        RoadStairRuns.LayoutsAhead.Opening? opening = RoadStairRuns.LayoutsAhead.Start();
        try
        {
            var world = new Flat();
            int laid = Volatile.Read(ref RoadStairRuns.LayoutsAhead.Laid);
            RoadStairRuns.LayoutsAhead.Offer(new Vector2(0f, 0f), new Vector2(0f, 20f), StairKit.Stone,
                RoadStairRuns.LayoutGround.Lattice(world), null, 0, true, null, null, null,
                new[] { ((float?)null, (float?)null, false, false, false) }, TestRecord.Current);
            Hang.Until(() => Volatile.Read(ref RoadStairRuns.LayoutsAhead.Laid) > laid, "nothing was laid ahead");
            int held = Volatile.Read(ref RoadNetworkGenerator.GenerationScratch.Held);
            Assert.True(held > 0);
            // Its next layout is laid with the same buffers, not by the other worker with new ones.
            for (int n = 1; n <= 8; n++)
            {
                Hang.Until(() => RoadStairRuns.LayoutsAhead.IdleHolding == 1, "the worker that laid does not wait with its buffers");
                laid = Volatile.Read(ref RoadStairRuns.LayoutsAhead.Laid);
                RoadStairRuns.LayoutsAhead.Offer(new Vector2(0f, 0f), new Vector2(0f, 20f + 2f * n), StairKit.Stone,
                    RoadStairRuns.LayoutGround.Lattice(world), null, 0, true, null, null, null,
                    new[] { ((float?)null, (float?)null, false, false, false) }, TestRecord.Current);
                Hang.Until(() => Volatile.Read(ref RoadStairRuns.LayoutsAhead.Laid) > laid, "nothing was laid ahead");
                Assert.Equal(held, Volatile.Read(ref RoadNetworkGenerator.GenerationScratch.Held));
            }
            Hang.Until(() => RoadStairRuns.LayoutsAhead.IdleHolding == 1, "the worker that laid does not wait with its buffers");
            // Each wakes the worker, which looks again whether its buffers go.
            for (int n = 0; n < 200; n++)
            {
                CrossIslandReads.On(5, () => { RoadStairRuns.LayoutsAhead.RoadBegins(); return 0; });
                Thread.Yield();
                Assert.Equal(held, Volatile.Read(ref RoadNetworkGenerator.GenerationScratch.Held));
            }
            RoadStairRuns.LayoutsAhead.RoadBegins();
            Assert.Equal(held, Volatile.Read(ref RoadNetworkGenerator.GenerationScratch.Held));
            RoadStairRuns.LayoutsAhead.RoadBegins();
            Hang.Until(() => Volatile.Read(ref RoadNetworkGenerator.GenerationScratch.Held) < held, "the idle spare worker kept its buffers");
        }
        finally
        {
            RoadStairRuns.LayoutsAhead.Stop(opening);
            RoadParallel.Islands(0);
            RoadParallel.Configured = workers;
            RoadNetworkGenerator.ReleaseGenerationResources();
        }
    }

    private sealed class Flat : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;

        /// <summary>The game's river weight over its river points, so the fast read opens on it (RiverWeightReads.SelfCheck).</summary>
        public override void GetRiverWeight(float x, float z, out float weight, out float width)
        {
            if (m_riverPoints.TryGetValue(GetRiverGrid(x, z), out RiverPoint[]? points) && points != null) GetWeight(points, x, z, out weight, out width);
            else { weight = 0f; width = 0f; }
        }
    }

    private static object? ScratchValue(Type owner, string before, string holder, string field)
    {
        FieldInfo? old = owner.GetField(before, PrivateStatic);
        if (old != null) return old.GetValue(null);
        object? scratch = owner.GetField(holder, PrivateStatic)!.GetValue(null);
        return scratch?.GetType().GetField(field)!.GetValue(scratch);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Dictionary<string, WeakReference> Warm()
    {
        var world = new Flat();
        var river = new[] { new WorldGenerator.RiverPoint(new Vector2(0f, 0f), 8f) };
        world.m_riverPoints[world.GetRiverGrid(0f, 0f)] = river;
        RiverWeightReads.Begin(world);
        try { Assert.True(RiverWeightReads.TryRead(world, 0f, 0f, out _, out _)); }
        finally { RiverWeightReads.End(world); }
        Assert.Equal(40f, RoadStairRuns.GroundAtVertex(0, 0, world));
        RoadSpatialGrid.PlannedPath? road = RoadSpatialGrid.PlanRoadPath(new List<Vector2>
            { new(0f, 0f), new(8f, 0f) }, RoadConstants.RoadWidth, world, RoadRules.Plain);
        Assert.NotNull(road);
        RoadNetworkGenerator.EarthworkAcross(road!, _ => 40f, RoadRules.Ambient.EarthworkLimit);
        StairPlan plan = StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 20f), (x, z) => z * 0.5f);
        Assert.True(plan.Reached, plan.Reason);
        RoadStairRuns.LayoutsAhead.Opening? opening = RoadStairRuns.LayoutsAhead.Start();
        RoadStairRuns.LayoutsAhead.Offer(new Vector2(0f, 0f), new Vector2(0f, 20f), StairKit.Stone,
            RoadStairRuns.LayoutGround.Lattice(world), null, 0, true, null, null, null,
            new[] { ((float?)null, (float?)null, false, false, false) }, TestRecord.Current);
        RoadStairRuns.LayoutsAhead.Stop(opening);
        var references = new Dictionary<string, WeakReference>
        {
            ["world"] = new WeakReference(world),
            ["river points"] = new WeakReference(river),
            ["earthwork vertices"] = new WeakReference(ScratchValue(typeof(RoadNetworkGenerator), "t_earthVertices", "t_earthwork", "VCache")
                ?? ScratchValue(typeof(RoadNetworkGenerator), "t_earthVertices", "t_earthwork", "Vertices")!),
            ["ground tiles"] = new WeakReference(ScratchValue(typeof(RoadStairRuns), "t_tiles", "t_ground", "Tiles")!),
        };
        references.Add("offered layouts", new WeakReference(ScratchValue(typeof(RoadStairRuns.LayoutsAhead), "t_mine", "t_offered", "Jobs")!));
        Type poolType = typeof(StairLayout).GetNestedType("NodePool", BindingFlags.NonPublic)!;
        object pool = poolType.GetField("t_pool", PrivateStatic)!.GetValue(null)!;
        object nodes = poolType.GetField("m_nodes", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pool)!;
        references.Add("pooled nodes", new WeakReference(nodes));
        references.Add("open search", new WeakReference(ScratchValue(typeof(StairLayout), "t_open", "t_search", "Open")!));
        references.Add("seen states", new WeakReference(ScratchValue(typeof(StairLayout), "t_seen", "t_search", "Seen")!));
        return references;
    }

    /// <summary>The release under test, in a frame of its own: what it read while clearing goes with that frame.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Release() => RoadNetworkGenerator.ReleaseGenerationResources();

    /// <summary>
    /// Mono, the game's runtime, reads every thread's stack conservatively: a word a call that has returned left in a slot
    /// no frame reads any more counts as a reference, so an object nothing holds can read as rooted on a thread that is
    /// waiting (under Mono this test failed that way, a different set of objects in each case, while .NET 10 passed it).
    /// Before the worker idles, and before the collection, the thread overwrites the stack its calls used with zeros: only
    /// what a field, a static or a live frame still holds keeps an object alive, as on a runtime that reads the stack exactly.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ScrubStack(int depth = 256)
    {
        var pad = new StackPad();
        Keep(ref pad);
        if (depth > 0) ScrubStack(depth - 1);
    }

    /// <summary>512 bytes of zeros on the stack (locals are zeroed at entry): never written, only laid.</summary>
#pragma warning disable CS0649
    private struct StackPad
    {
        public Pad16 A, B, C, D;
    }

    private struct Pad16
    {
        public long A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P;
    }
#pragma warning restore CS0649

    private static long s_padRead;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Keep(ref StackPad pad) => s_padRead += pad.D.P;

    [Fact]
    public void ReleaseDropsScratchAndTheOldWorldFromAnIdleWorker()
    {
        int workers = RoadParallel.Configured;
        using var warmed = new ManualResetEventSlim();
        using var releaseWorker = new ManualResetEventSlim();
        using var nextRun = new AutoResetEvent(false);
        Dictionary<string, WeakReference>? references = null;
        Exception? failure = null;
        RoadNetworkGenerator.Reset();
        RoadParallel.Configured = 2;
        RoadParallel.Islands(1);
        var worker = new Thread(() =>
        {
            for (int run = 0; run < 2 && !releaseWorker.IsSet; run++)
            {
                try { references = Warm(); }
                catch (Exception error) { failure = error; }
                finally { ScrubStack(); warmed.Set(); }
                if (!nextRun.WaitOne(Hang.Limit)) break;
            }
        }) { IsBackground = true };
        worker.Start();
        try
        {
            for (int run = 0; run < 2; run++)
            {
                Hang.For(warmed, "worker did not warm its scratch");
                Assert.Null(failure);
                Assert.NotNull(references);
                Assert.All(references!, pair => Assert.True(pair.Value.IsAlive, pair.Key + " was not retained before release"));
                Release();
                ScrubStack();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.All(references!, pair => Assert.False(pair.Value.IsAlive, pair.Key + " remains rooted on the idle worker"));
                warmed.Reset();
                if (run == 0) nextRun.Set();
            }
        }
        finally
        {
            releaseWorker.Set();
            nextRun.Set();
            Hang.Until(() => !worker.IsAlive, "the worker did not return");
            RoadParallel.Islands(0);
            RoadParallel.Configured = workers;
            RoadNetworkGenerator.ReleaseGenerationResources();
        }
    }
}
