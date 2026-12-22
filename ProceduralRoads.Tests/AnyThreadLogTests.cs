using System;
using System.Collections.Generic;
using System.Threading;
using BepInEx.Logging;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Every line the mod logs reaches BepInEx through one path (AnyThreadLog): with the game's main thread named, a line logged on
/// any other thread never enters BepInEx's listeners there; it waits, in order, and goes out on the main thread, before the
/// main thread's own next line. BepInEx's console listener threw when entered from two threads at once (a generation failed in
/// game). The sink below throws if it is entered concurrently or off the main thread.
/// </summary>
[Collection("AnyThreadLog statics")]
public sealed class AnyThreadLogTests : IDisposable
{
    public void Dispose() => AnyThreadLog.ResetForTests();

    private sealed class OneAtATimeSink
    {
        private int m_inside;
        internal readonly List<string> Lines = new();
        internal int Main;
        internal void Write(LogLevel level, object data)
        {
            if (Interlocked.Increment(ref m_inside) != 1) throw new InvalidOperationException("entered from two threads at once");
            try
            {
                if (Environment.CurrentManagedThreadId != Main) throw new InvalidOperationException("entered off the main thread");
                Lines.Add($"{level}:{data}");
            }
            finally { Interlocked.Decrement(ref m_inside); }
        }
    }

    /// <summary>The mod's Debug lines go to the log (the plugin's log front) with any switch that reports through them, not with
    /// the roads log alone.</summary>
    [Fact]
    public void DebugLinesAreSaidWithAnySwitchThatReportsThroughThem()
    {
        bool was = RoadSpatialGrid.RecordPointDebugInfo;
        try
        {
            RoadSpatialGrid.RecordPointDebugInfo = false;
            Assert.Equal(RoadNetworkGenerator.RoadsLog || SearchStats.Enabled, RoadNetworkGenerator.SaysDebug);
            RoadSpatialGrid.RecordPointDebugInfo = true;
            Assert.True(RoadNetworkGenerator.SaysDebug);
        }
        finally { RoadSpatialGrid.RecordPointDebugInfo = was; }
    }

    [Fact]
    public void LinesFromOtherThreadsWaitForTheMainThreadInOrder()
    {
        AnyThreadLog.ResetForTests();
        var sink = new OneAtATimeSink { Main = Environment.CurrentManagedThreadId };
        AnyThreadLog.SendTo(sink.Write);
        AnyThreadLog.MainThreadIsThis();
        AnyThreadLog.Send(LogLevel.Info, "main 1");
        // Eight workers, each logging its lines; none reaches the sink on its own thread (the sink would throw there, and the
        // throw would fail the worker: collected below).
        var errors = new List<Exception>();
        var threads = new List<Thread>();
        for (int t = 0; t < 8; t++)
        {
            int id = t;
            var thread = new Thread(() =>
            {
                try { for (int i = 0; i < 50; i++) AnyThreadLog.Send(i % 2 == 0 ? LogLevel.Info : LogLevel.Warning, $"w{id} {i}"); }
                catch (Exception e) { lock (errors) errors.Add(e); }
            });
            threads.Add(thread);
            thread.Start();
        }
        foreach (Thread thread in threads) thread.Join();
        Assert.Empty(errors);
        Assert.Equal(new[] { "Info:main 1" }, sink.Lines);
        Assert.Equal(400, AnyThreadLog.Waiting);
        // The main thread's next line goes out after every waiting one; each worker's lines in the order it logged them.
        AnyThreadLog.Send(LogLevel.Info, "main 2");
        Assert.Equal(402, sink.Lines.Count);
        Assert.Equal("Info:main 2", sink.Lines[401]);
        for (int t = 0; t < 8; t++)
        {
            var mine = sink.Lines.FindAll(l => l.Contains($":w{t} "));
            Assert.Equal(50, mine.Count);
            for (int i = 0; i < 50; i++) Assert.Equal($"{(i % 2 == 0 ? LogLevel.Info : LogLevel.Warning)}:w{t} {i}", mine[i]);
        }
        Assert.Equal(0, AnyThreadLog.Waiting);
    }

    [Fact]
    public void DrainSendsOnlyOnTheMainThread()
    {
        AnyThreadLog.ResetForTests();
        var sink = new OneAtATimeSink { Main = Environment.CurrentManagedThreadId };
        AnyThreadLog.SendTo(sink.Write);
        AnyThreadLog.MainThreadIsThis();
        var worker = new Thread(() => { AnyThreadLog.Send(LogLevel.Warning, "late"); AnyThreadLog.Drain(); });
        worker.Start();
        worker.Join();
        Assert.Empty(sink.Lines);
        AnyThreadLog.Drain();
        Assert.Equal(new[] { "Warning:late" }, sink.Lines);
    }

    [Fact]
    public void WithNoMainThreadEveryLineGoesOutAtOnce()
    {
        AnyThreadLog.ResetForTests();
        var lines = new List<string>();
        AnyThreadLog.SendTo((level, data) => lines.Add($"{level}:{data}"));
        var worker = new Thread(() => AnyThreadLog.Send(LogLevel.Info, "offline"));
        worker.Start();
        worker.Join();
        Assert.Equal(new[] { "Info:offline" }, lines);
        Assert.Equal(0, AnyThreadLog.Waiting);
    }
}
