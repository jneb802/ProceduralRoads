using System;
using System.Collections.Concurrent;
using System.Threading;
using BepInEx.Logging;

namespace ProceduralRoads;

/// <summary>
/// The one path every line the mod logs takes to BepInEx (ProceduralRoadsPlugin.ProceduralRoadsLogger is a front whose every
/// line comes here, docs/OWNERS.md). BepInEx hands a line to its listeners on the thread that logs it, and its console listener
/// is not safe to enter from two threads at once: a road island worker logging while the main thread logged threw inside
/// it and failed a whole generation in game. Lines logged on the game's main thread go out at once, after any waiting;
/// lines from any other thread (island workers, layouts laid ahead, a generation's task) wait in order and go out on the
/// main thread (<see cref="Drain"/>, the plugin's every frame; the main thread polls a generation, never blocks on it while
/// it runs), so BepInEx's listeners only ever run on the main thread, as Unity's own log lines do. Where no main thread is
/// named (the offline tools, tests) every line goes out at once, one at a time.
/// </summary>
internal static class AnyThreadLog
{
    private static readonly ConcurrentQueue<(LogLevel level, object data)> s_waiting = new();
    private static readonly object s_direct = new();
    private static int s_main;
    private static Action<LogLevel, object>? s_out;

    /// <summary>Where lines go out: the registered BepInEx source's Log (the plugin sets it).</summary>
    internal static void SendTo(Action<LogLevel, object>? output) => s_out = output;

    /// <summary>The calling thread is the game's main thread (the plugin's Awake).</summary>
    internal static void MainThreadIsThis() => Volatile.Write(ref s_main, Environment.CurrentManagedThreadId);

    /// <summary>Whether the calling thread is the game's main thread (<see cref="MainThreadIsThis"/>); true where no main thread
    /// is named (the offline tools, tests). The one check of the main thread.</summary>
    internal static bool OnMainThread
    {
        get
        {
            int main = Volatile.Read(ref s_main);
            return main == 0 || Environment.CurrentManagedThreadId == main;
        }
    }

    /// <summary>Lines waiting for the main thread (tests).</summary>
    internal static int Waiting => s_waiting.Count;

    /// <summary>One line, from any thread.</summary>
    internal static void Send(LogLevel level, object data)
    {
        Action<LogLevel, object>? output = s_out;
        if (output == null) return;
        int main = Volatile.Read(ref s_main);
        if (main == 0)
        {
            lock (s_direct) output(level, data);
            return;
        }
        if (Environment.CurrentManagedThreadId != main)
        {
            s_waiting.Enqueue((level, data));
            return;
        }
        Drain();
        output(level, data);
    }

    /// <summary>Sends every waiting line, in the order logged; on the main thread only (elsewhere nothing).</summary>
    internal static void Drain()
    {
        Action<LogLevel, object>? output = s_out;
        if (output == null || Environment.CurrentManagedThreadId != Volatile.Read(ref s_main)) return;
        while (s_waiting.TryDequeue(out var line)) output(line.level, line.data);
    }

#if ROADS_TESTS
    /// <summary>Tests: no main thread, no output, nothing waiting.</summary>
    internal static void ResetForTests()
    {
        Volatile.Write(ref s_main, 0);
        s_out = null;
        while (s_waiting.TryDequeue(out _)) { }
    }
#endif
}
