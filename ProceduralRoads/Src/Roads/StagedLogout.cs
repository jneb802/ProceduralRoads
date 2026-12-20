namespace ProceduralRoads;

/// <summary>
/// A logout or a quit while road work runs off the main thread: staged islands built in the background (StagedIslands), and a
/// run's workers (a staged first load's starting area, any generation computing). The work is told to stop at once
/// (StagedIslands.TellStop, RoadLifecycleManager.StopsForLeaving) and the game's leaving waits for it with its frames going on,
/// the wait said on screen (<see cref="Message"/>) and the player held (RoadGeneration_Patch), instead of the shutdown's join
/// holding the main thread with nothing shown. Once nothing still runs, the leaving goes on as it was asked
/// (<see cref="Tick"/>), and the shutdown's joins find everything stopped. Checkpoints are kept: each background island is
/// built on from its last one after a load. Main thread.
/// </summary>
internal static class StagedLogout
{
    private static System.Action? s_leave;
    private static bool s_quits, s_leaving;
    private static readonly System.Diagnostics.Stopwatch s_clock = new();

    /// <summary>Whether road work told to stop for the leaving still runs.</summary>
    private static bool Running => StagedIslands.StillStopping > 0 || RoadLifecycleManager.StoppingForLeaving;

    /// <summary>
    /// Whether the game's leaving (<paramref name="leave"/>, the logout or quit as asked; <paramref name="quits"/> for a quit)
    /// waits for the road work running: it is told to stop, and the leaving runs once nothing still runs (<see cref="Tick"/>).
    /// A leaving asked again while one waits joins it (true): a quit replaces a waiting logout (quitting wins), anything else
    /// adds nothing. False, and the leaving goes on now, where nothing runs, or for the leaving itself once it goes on.
    /// </summary>
    internal static bool Waits(System.Action leave, bool quits = false)
    {
        if (s_leaving) return false;
        if (s_leave != null)
        {
            if (quits && !s_quits) { s_leave = leave; s_quits = true; }
            return true;
        }
        bool run = RoadLifecycleManager.StopsForLeaving();
        bool islands = StagedIslands.TellStop();
        if (!run && !islands) return false;
        s_leave = leave;
        s_quits = quits;
        s_clock.Restart();
        int stopping = StagedIslands.StillStopping;
        string what = run && stopping > 0 ? $"the road generation and {stopping} island(s) being built in the background are"
            : run ? "the road generation is"
            : $"{stopping} island(s) being built in the background are";
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"Leaving the world: {what} told to stop; the game leaves once {(run && stopping == 0 ? "it has" : "they have")}");
        return true;
    }

    /// <summary>Whether a leaving waits for road work to stop (<see cref="Waits"/>).</summary>
    internal static bool Waiting => s_leave != null;

    /// <summary>What the screen says while the leaving waits, null otherwise.</summary>
    internal static string? Message => !Waiting ? null
        : StagedIslands.StillStopping is int left and > 0 ? $"Saving road networks… {left} island(s) stopping"
        : "Saving road networks… stopping the road generation";

    /// <summary>The frame: once no road work told to stop still runs, the leaving waiting goes on, said with how long it waited.
    /// It waits on through the world's end (the session's end leaves it waiting, with nothing left to stop).</summary>
    internal static void Tick()
    {
        if (s_leave is not System.Action leave || Running) return;
        s_leave = null;
        s_quits = false;
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(System.FormattableString.Invariant(
            $"Leaving the world: the road work stopped in {s_clock.Elapsed.TotalMilliseconds:F0} ms; the game leaves"));
        s_leaving = true;
        try { leave(); }
        finally { s_leaving = false; }
    }
}
