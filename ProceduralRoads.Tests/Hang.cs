using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The one way a test waits: for an event, however long the machine takes to get there. A test checks what happened and in which
/// order, how often, or who waits for whom, with gates it opens itself, never how long something took. <see cref="Limit"/> only
/// ends a test that would never end.
/// </summary>
internal static class Hang
{
    internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

    private static string Said(string what) =>
        FormattableString.Invariant($"hung: {what}. The limit of {Limit.TotalMinutes:F0} minutes only guards against a hang: nothing is timed by it.");

    internal static void For(ManualResetEventSlim gate, string what) => Assert.True(gate.Wait(Limit), Said(what));

    internal static void For(CountdownEvent all, string what) => Assert.True(all.Wait(Limit), Said(what));

    /// <summary>Until <paramref name="done"/>, with <paramref name="frame"/> (the game's frame) run between two looks.</summary>
    internal static void Until(Func<bool> done, string what, Action? frame = null)
    {
        var clock = Stopwatch.StartNew();
        var spin = new SpinWait();
        while (!done())
        {
            Assert.True(clock.Elapsed < Limit, Said(what));
            if (frame == null) { spin.SpinOnce(); continue; }
            frame();
            Thread.Yield();
        }
    }

    /// <summary><paramref name="work"/> ended, and its fault or cancel thrown.</summary>
    internal static async Task Ends(Task work, string what)
    {
        await Ended(work, what);
        await work;
    }

    /// <summary><paramref name="work"/> ended, however it ended.</summary>
    internal static async Task Ended(Task work, string what) => Assert.True(await Task.WhenAny(work, Task.Delay(Limit)) == work, Said(what));
}

/// <summary>Work on a thread of its own beside the test's, whose waiting can be seen.</summary>
internal sealed class Beside
{
    private readonly Thread m_thread;
    private readonly TaskCompletionSource<bool> m_ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Beside(Action work)
    {
        m_thread = new Thread(() =>
        {
            try { work(); m_ended.SetResult(true); }
            catch (OperationCanceledException) { m_ended.SetCanceled(); }
            catch (Exception e) { m_ended.SetException(e); }
        }) { IsBackground = true };
        m_thread.Start();
    }

    internal Task Work => m_ended.Task;

    /// <summary>Until its thread waits for something, or has ended: what it was to wait for has been asked for, or passed.</summary>
    internal void WaitsOrEnds(string what) =>
        Hang.Until(() => Work.IsCompleted || (m_thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, what);
}
