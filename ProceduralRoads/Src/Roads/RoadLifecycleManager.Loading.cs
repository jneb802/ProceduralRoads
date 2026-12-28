using System;
using System.Diagnostics;
using System.Threading;

namespace ProceduralRoads;

/// <summary>
/// A saved network loading where there is a screen to show it on: read and made ready over frames
/// (RoadNetworkGenerator.LoadSteps), the world held (<see cref="HoldsTheWorld"/>: respawn, zone streaming, joins) and the generation
/// panel saying what is done. Until it ends there is no network (<see cref="HasNetwork"/>): nothing reads it, writes it into the
/// world or saves it. A dedicated server, with nobody to show it to, loads it in one go (<see cref="DecideOnce"/>).
/// </summary>
public static partial class RoadLifecycleManager
{
    private sealed class Loading
    {
        internal readonly WorldGenerator World = WorldGenerator.instance!;
        internal readonly ZoneSystem Zones = ZoneSystem.instance!;
        /// <summary>Since the load's first step: the game goes on making its world after the load is decided.</summary>
        internal readonly Stopwatch Clock = new();
        internal readonly RoadPreparation Steps;
        internal bool Read;
        internal Loading() => Steps = new RoadPreparation(p => RoadNetworkGenerator.LoadSteps(p, read => Read = read));
    }
    private static Loading? m_loading;

    /// <summary>Whether a saved network is being loaded over frames (see the class).</summary>
    internal static bool LoadingNetwork => m_loading != null;

    /// <summary>What a command is told while a saved network loads.</summary>
    internal const string StillLoading = "This world's roads are still loading; try again in a moment.";

    /// <summary>The progress's phase while a saved network loads.</summary>
    internal const string LoadingPhase = "Loading";

    private static bool LoadsOverFrames =>
#if ROADS_TESTS
        LoadOverFramesForTests;
    /// <summary>Tests: a load goes over frames though the test's server has no screen.</summary>
    internal static bool LoadOverFramesForTests;
#else
        HostHasScreen;
#endif

    /// <summary>The saved network starts loading over frames (<see cref="LoadingNetwork"/>).</summary>
    private static void BeginLoading()
    {
        m_loading = new Loading();
        m_nextRun++;
        PublishLoading(m_loading);
    }

    /// <summary>One frame of a saved network's load: a part of it, then, once all is done, the network used as one loaded in one go
    /// (<see cref="NetworkLoaded"/>). One that cannot be read, or be made ready, leaves the world with no roads and is never built
    /// over (RoadNetworkPersistence.LastLoadUnreadable); the world is let go of either way.</summary>
    private static void TickLoading(Loading loading)
    {
        if (!ReferenceEquals(loading.World, WorldGenerator.instance) || !ReferenceEquals(loading.Zones, ZoneSystem.instance)) { DropLoading(); return; }
        loading.Clock.Start();
        bool ended;
        try { ended = loading.Steps.Advance(); }
        catch (Exception error)
        {
            EndLoading(loading);
            RoadNetworkGenerator.ForgetLoad();
            RoadNetworkPersistence.NotMadeReady(error);
            return;
        }
        if (!ended) { PublishLoading(loading); return; }
        EndLoading(loading);
        if (!loading.Read) return;
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(FormattableString.Invariant(
            $"[LOAD] roads loaded over frames in {loading.Clock.Elapsed.TotalSeconds:F1} s, at most {loading.Steps.MaxSliceMilliseconds:F0} ms of it in one"));
        NetworkLoaded();
    }

    private static void EndLoading(Loading loading)
    {
        m_loading = null;
        loading.Steps.Dispose();
        Volatile.Write(ref m_progress, new RoadGenerationProgress(m_nextRun, "Idle", 0, 0, 0));
    }

    /// <summary>The world goes away while its network loads: what was read is forgotten, and the save keeps it as it was.</summary>
    private static void DropLoading()
    {
        if (m_loading is not Loading loading) return;
        EndLoading(loading);
        RoadNetworkGenerator.ForgetLoad();
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("[LOAD] the world was left while its roads loaded; they stay as they were saved");
    }

    private static void PublishLoading(Loading loading) =>
        Volatile.Write(ref m_progress, new RoadGenerationProgress(m_nextRun, LoadingPhase, (int)loading.Steps.Completed, (int)loading.Steps.Total,
            loading.Clock.Elapsed.TotalSeconds, preparation: loading.Steps));
}
