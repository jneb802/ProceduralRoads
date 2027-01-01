using System;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Where a hosted staged first load's Play now stands (RoadLifecycleManager.PlayNow): not offered
/// (every other generation), offered and not yet possible while the starting area is built, or possible while the host waits
/// and the islands left for later are built in the background.</summary>
public enum RoadPlayNow { None, Preparing, Ready }

/// <summary>An immutable observation of the one owned generation. Counts are completed islands, never started islands.</summary>
public sealed class RoadGenerationProgress
{
    /// <summary>The hosted start's Play now (<see cref="RoadPlayNow"/>). While <see cref="RoadPlayNow.Ready"/> (phase
    /// "Waiting") the counts are the staged queue's: <see cref="Total"/> every chosen island, <see cref="Completed"/> those
    /// finished (built or failed), <see cref="Failed"/> those failed, <see cref="Left"/> those still to build.</summary>
    public RoadPlayNow PlayNow { get; }
    /// <summary>While the host waits to play: the islands still to build in the background, those being built counted once.</summary>
    public int Left { get; }
    public ReadOnlyCollection<RoadIslandProgress> Islands { get; }
    public ReadOnlyCollection<RoadIslandProgress> ActiveIslands { get; }
    public double? TotalKilometres { get; }
    public string PreparationStage { get; }
    public string PreparationUnit { get; }
    public long PreparationCompleted { get; }
    public long PreparationTotal { get; }
    public long RunId { get; }
    public string Phase { get; }
    public int Completed { get; }
    /// <summary>Of the <see cref="Completed"/> islands, those that failed and have no roads (RoadNetworkGenerator.LeaveOutFailedIslands): finished, not complete.</summary>
    public int Failed { get; }
    public int Total { get; }
    public double ElapsedSeconds { get; }
    public string? Failure { get; }
    internal RoadGenerationProgress(long runId, string phase, int completed, int total, double elapsedSeconds, string? failure = null, ReadOnlyCollection<RoadIslandProgress>? islands = null, double? totalKilometres = 0, RoadPreparation? preparation = null, int failed = 0,
        RoadPlayNow playNow = RoadPlayNow.None, int left = 0)
    {
        PlayNow = playNow; Left = left;
        PreparationStage=phase is "Preparing" or RoadLifecycleManager.LoadingPhase ? preparation?.Stage ?? "" : "";
        PreparationUnit=PreparationStage.Length>0 ? preparation!.Unit : "";
        PreparationCompleted=PreparationStage.Length>0 ? preparation!.Completed : 0;
        PreparationTotal=PreparationStage.Length>0 ? preparation!.Total : 0;
        Islands=islands ?? Array.AsReadOnly(Array.Empty<RoadIslandProgress>());
        var active=new List<RoadIslandProgress>();
        foreach(var island in Islands) if(island.Active && island.Assignment>0) active.Add(island);
        active.Sort((left,right)=>left.Slot.CompareTo(right.Slot));
        ActiveIslands=active.AsReadOnly(); TotalKilometres=totalKilometres;
        RunId = runId; Phase = phase; Completed = completed; Failed = failed; Total = total; ElapsedSeconds = elapsedSeconds; Failure = failure; }
    public string Text => Phase == RoadLifecycleManager.LoadingPhase ? PreparationText : Phase == "Stopping" ? "Stopping generation…" : Phase == "ReturningToMenu" ? "Returning to menu…" : Phase == "MenuFailed" ? "Generation stopped. Return to menu" : Phase == "Preparing" ? PreparationText : Phase == "Finalizing" ? "Finishing roads…" :
        Phase == "Failed" ? "Road generation failed (see the log)" :
        Phase == "Waiting" ? $"Starting area ready: {Completed - Failed} of {Total} islands built, {Left} left{(Failed > 0 ? $", {Failed} failed" : "")}" :
        $"Generating roads: {Completed - Failed} of {Total} islands complete{(Failed > 0 ? $", {Failed} failed" : "")}";

    public string PreparationText => PreparationStage.Length==0 ? "Preparing roads…" :
        PreparationTotal>0 ? $"{PreparationStage}: {PreparationCompleted:N0} / {PreparationTotal:N0} {PreparationUnit}" :
        PreparationCompleted>0 ? $"{PreparationStage}: {PreparationCompleted:N0} {PreparationUnit}" : $"{PreparationStage}…";

}

public static partial class RoadLifecycleManager
{
    private sealed class Generation
    {
        internal readonly WorldGenerator World;
        internal readonly ZoneSystem Zones;
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal RoadPreparation? Preparation;
        internal RoadNetworkGenerator.GenerationWork? Work;
        internal Task? Worker;
        internal bool ExitRequested, CleanupDone, MenuRequested, DrainFaultReported;
        /// <summary>Stopped for the game leaving (StagedLogout, <see cref="StopsForLeaving"/>): its cleanup returns to no menu, the
        /// leaving goes on instead.</summary>
        internal bool Leaving;
        internal double NextPublicationMs;
        internal double PreparationMs;
        internal double ComputeStartedMs;
        internal readonly GenerationRequest Request;
        /// <summary>An operator's run wrote the network it replaces into the world first (<see cref="BeginForOperator"/>).</summary>
        internal bool KeptOld;
        /// <summary>The zones that network left alone as the run began, put back with it (<see cref="BringBackOldNetwork"/>).</summary>
        internal NetworkCutoff.State? KeptCutoff;
        /// <summary>Why an operator's run was stopped other than by its Cancel (<see cref="WorldCannotHold"/>).</summary>
        internal string? StoppedBecause;
        /// <summary>Ended as the world goes away (CancelAndDrain): nothing is read back; the world's save holds the old network.</summary>
        internal bool WorldGoing;
        internal Generation(WorldGenerator world, ZoneSystem zones, GenerationRequest request) { World = world; Zones = zones; Request = request; }
    }

    /// <summary>What a generation was asked for: the load's (none of these), or an operator's (road_generate, road_regen_islands).</summary>
    internal sealed class GenerationRequest
    {
        /// <summary>The settings the generation runs with, built once at its start (DESIGN-ROADSETTINGS).</summary>
        internal readonly RoadRules Rules;
        /// <summary>What the network does with the explored land (NetworkCutoff.BeginNewNetwork): said by whoever asks for the
        /// generation, never assumed.</summary>
        internal readonly NetworkCutoff.Next Cutoff;
        internal GenerationRequest(RoadRules rules, NetworkCutoff.Next cutoff) { Rules = rules; Cutoff = cutoff; }
        /// <summary>A world's first network (the load's, <see cref="BeginInitialGeneration"/>, and the tests' and offline
        /// exporter's load, RoadNetworkGenerator.GenerateRoads, as a dedicated server's): staged as the lifecycle policy says
        /// (StagedIslands.Stages: unless all roads are requested first or the load builds through explored land),
        /// and on a hosted world offering Play now (<see cref="PlayNow"/>).</summary>
        internal static GenerationRequest FirstLoad(RoadRules rules, NetworkCutoff.Next cutoff, bool hosted)
        {
            bool staged = StagedIslands.Stages(rules, cutoff);
            return new(rules, cutoff) { Staged = staged, PlayNow = staged && hosted };
        }
        /// <summary>A hosted staged first load (<see cref="FirstLoad"/>): the panel shows Play now from the start, possible once
        /// the starting area is published and applied (RoadLifecycleManager.WaitingToPlay).</summary>
        internal bool PlayNow;
        /// <summary>An operator's (road_generate, road_regen_islands), in the world: the network it replaces stays unless it
        /// publishes one, and Cancel stops it without leaving the world.</summary>
        internal bool Operator;
        /// <summary>Replace a network already there.</summary>
        internal bool Force;
        /// <summary>A world's first network built staged (StagedIslands.Stages): the chosen islands off its starting area are left
        /// unbuilt (RoadNetworkGenerator.GenerationWork.Later). Set only by <see cref="FirstLoad"/>.</summary>
        internal bool Staged;
        /// <summary>Only these islands (road_regen_islands: the island at a point), replacing the whole network or built again in it.</summary>
        internal RoadNetworkGenerator.IslandSet? Islands;
        /// <summary>How the published network goes into the world, instead of the load's (zones loaded before it).</summary>
        internal Action<RoadNetworkGenerator.GenerationWork>? Apply;
        /// <summary>Told as the generation ends: its phase (Complete, Failed, ApplicationFailed, Cancelled), why when it did
        /// not complete or published nothing, and for an operator's run that published nothing whether the network it was to
        /// replace was read back (null: there was none, or the world is going).</summary>
        internal Action<string, string?, bool?>? Ended;
    }
    private static Generation? m_generation;
    private static bool m_initialAttempted;
    internal static void AllowInitialRetry() => m_initialAttempted = false;
#if ROADS_TESTS
    internal static Action? BeforeWorkerCompletionCheck;
    internal static Action? ReturnToMenuForTests;
    internal static Func<bool>? MenuTransitionBlockedForTests;
    internal static bool DisableActivityForTests;
#endif
    private static long m_nextRun;
    private static RoadGenerationProgress m_progress = new(0, "Idle", 0, 0, 0);
    public static RoadGenerationProgress Progress => Volatile.Read(ref m_progress);
    /// <summary>A generation is running (the load's, the spawn fallback's, or an operator's): the world is held for it.</summary>
    /// <summary>How often the panel's progress is republished while the run goes on.</summary>
    private const double PublishEveryMs = 250;
    public static bool IsGenerating => m_generation != null;
    /// <summary>The running generation is an operator's (road_generate, road_regen_islands): Cancel keeps the old roads.</summary>
    public static bool OperatorRunActive => m_generation?.Request.Operator == true;
    internal static bool WorkersOwnWorld => IsGenerating && Progress.Phase != "Finalizing";
    /// <summary>Wake a worker waiting for generation work when the same generation's stop is requested.</summary>
    internal static CancellationTokenRegistration WakeOnCancellation(Action wake) =>
        m_generation?.Cancellation.Token.Register(wake) ?? default;
    internal static void ThrowIfCancellationRequested()
    {
        m_generation?.Cancellation.Token.ThrowIfCancellationRequested();
        // An island built off the main thread after its run, asked to stop (StagedIslands.Drain): on its threads alone.
        StagedIslands.ThrowIfStopped();
        // A manual road's search on its worker, asked to stop (road_mark cancel, ManualRoads.CancelSearch).
        ManualRoads.ThrowIfCancelled();
        // A player's road planned or checked on its worker, asked to stop (PlayerRoadVerifier.StopsWith).
        PlayerRoadVerifier.ThrowIfStopped();
    }
    private static void SetProgress(string phase, int completed, int total, string? failure = null)
    {
        // Commit holds grid then activity. Snapshot activity completely before reading the grid scalar.
        var islands=m_generation?.CleanupDone==true ? null : m_generation?.Work?.Activity?.Snapshot();
        // A staged first load's starting area being built: the islands left for later built beside it follow its rows (StagedIslands.Rows).
        if(islands!=null && StagedIslands.StartingAreaPending) islands=WithBackground(islands);
        double? kilometres=RoadSpatialGrid.SnapshotTotalKilometres();
        Volatile.Write(ref m_progress, new RoadGenerationProgress(m_nextRun, phase, completed, total,
            m_generation?.Clock.Elapsed.TotalSeconds ?? 0, failure, islands, kilometres, m_generation?.Preparation, m_generation?.Work?.ReportedFailed ?? (completed == Progress.Completed && total == Progress.Total ? Progress.Failed : 0),
            // Play now is offered until the run is asked to stop (Cancel, the world going): a run stopping or returning to the
            // menu offers nothing, and its panel says nothing of a starting area.
            m_generation is { Request.PlayNow: true, ExitRequested: false } ? RoadPlayNow.Preparing : RoadPlayNow.None));
    }

    /// <summary>The host's wait on a hosted staged first load's starting area: bound to its run (its id, world
    /// and zone system, its clock), and the starting area's islands as the run's last snapshot showed them (<see cref="StartingArea"/>).</summary>
    private sealed class Waiting
    {
        internal readonly long RunId;
        internal readonly WorldGenerator World;
        internal readonly ZoneSystem Zones;
        internal readonly Stopwatch Clock;
        /// <summary>The run's island rows as its last snapshot carried them (its islands finished, the starting area), kept on
        /// every waiting snapshot so the panel keeps showing them tagged while Play now is enabled (the highlight
        /// goes with the button enabling).</summary>
        internal readonly ReadOnlyCollection<RoadIslandProgress> StartingArea;
        internal double NextPublicationMs;
        /// <summary>The host asked to return to the menu from the waiting screen (<see cref="ReturnToMenuFromWaiting"/>):
        /// <see cref="StagedIslands"/> has been told to stop, so Play now is permanently disabled for this wait.</summary>
        internal bool Leaving;
        /// <summary>Return to menu was blocked, could not start shutdown, or threw: Play now stays disabled while Return to
        /// menu is re-enabled so the host can retry leaving.</summary>
        internal bool LeaveFailed;
        internal Waiting(long runId, Generation run, ReadOnlyCollection<RoadIslandProgress> startingArea)
        {
            RunId = runId; World = run.World; Zones = run.Zones; Clock = run.Clock;
            StartingArea = startingArea;
        }
    }
    private static Waiting? m_waiting;

    /// <summary>Whether the host waits to play on a hosted staged first load (Play now): its starting area
    /// is published and applied, the islands left for later are built in the background (StagedIslands), and the world stays held
    /// (<see cref="HoldsTheWorld"/>: respawn, zone streaming, joins) until the host presses Play now (<see cref="PlayNow"/>) or
    /// the queue ends (every island built: the host enters as an all-first load would). Saves, the server bake and the queue go on.</summary>
    public static bool WaitingToPlay => m_waiting != null;

    /// <summary>Whether the host has asked to return to the menu from the waiting screen (<see cref="ReturnToMenuFromWaiting"/>):
    /// Play now stays disabled from this point on.</summary>
    internal static bool WaitingLeaving => m_waiting?.Leaving == true;

    /// <summary>Whether a return to menu from the waiting screen is actively stopping or logging out (not waiting for a retry).</summary>
    internal static bool WaitingLeavingInProgress => m_waiting is { Leaving: true, LeaveFailed: false };

    /// <summary>Whether the generation panel shows and holds the host's player: a generation runs, a saved
    /// network loads (<see cref="LoadingNetwork"/>), or the host waits to play.</summary>
    internal static bool HoldsForGeneration => IsGenerating || LoadingNetwork || WaitingToPlay;

    /// <summary>The panel's Play now (a UI request, like <see cref="RequestCancel"/>): the host's wait for run
    /// <paramref name="expectedRunId"/> ends and the game spawns it as ever (respawn, the bake's first-spawn hold), the queue
    /// building on in the background, no island started until the host is in (StagedIslands.Tick). False, and nothing done, for
    /// a stale run, a world gone, a click after the wait ended (a second click, the queue's end, the quit) or while a game
    /// dialog, shutdown or pending logout owns the transition.</summary>
    public static bool PlayNow(long expectedRunId)
    {
        var waiting = m_waiting;
        if (waiting == null || waiting.Leaving || waiting.RunId != expectedRunId || !ReferenceEquals(waiting.World, WorldGenerator.instance)
            || !ReferenceEquals(waiting.Zones, ZoneSystem.instance) || MenuTransitionBlocked()) return false;
        EndWaiting($"Play now: the host enters the world; {StagedIslands.Left} island(s) are still built in the background (road_staged)");
        return true;
    }

    /// <summary>The panel's Return to menu while the host waits to play (<see cref="WaitingToPlay"/>): keeps the published
    /// starting-area roads, stops any background islands over frames through <see cref="StagedLogout"/> (the same path as a
    /// logout from the game's menu), and returns to the menu once they have stopped. The world stays held until shutdown ends
    /// the wait. False, and nothing done, for a stale run, a world gone, a click after the wait ended or while a game dialog,
    /// shutdown or pending logout owns the transition.</summary>
    public static bool ReturnToMenuFromWaiting(long expectedRunId)
    {
        var waiting = m_waiting;
        if (waiting == null || (waiting.Leaving && !waiting.LeaveFailed) || waiting.RunId != expectedRunId || !ReferenceEquals(waiting.World, WorldGenerator.instance)
            || !ReferenceEquals(waiting.Zones, ZoneSystem.instance) || MenuTransitionBlocked()) return false;
        bool retrying = waiting.LeaveFailed;
        waiting.Leaving = true;
        waiting.LeaveFailed = false;
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(retrying
            ? "Retrying return to menu while waiting"
            : $"Return to menu while waiting: keeping the starting area's roads; {StagedIslands.Left} island(s) left for later");
        void Leave()
        {
            if (!ReferenceEquals(m_waiting, waiting)) return;
            if (MenuTransitionBlocked())
            {
                waiting.LeaveFailed = true;
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("Return to menu while waiting blocked by a game dialog or shutdown; press Return to menu to retry.");
                return;
            }
            try
            {
#if ROADS_TESTS
                if (ReturnToMenuForTests == null) { waiting.LeaveFailed = true; return; }
                ReturnToMenuForTests();
#else
                if (Game.instance == null)
                {
                    waiting.LeaveFailed = true;
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("Return to menu while waiting could not start: Game.instance is null; press Return to menu to retry.");
                    return;
                }
                if (Game.instance.IsShuttingDown()) return;
                Game.instance.Logout();
                if (!Game.instance.IsShuttingDown())
                {
                    waiting.LeaveFailed = true;
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("Return to menu while waiting did not start shutdown; press Return to menu to retry.");
                }
#endif
            }
            catch (Exception error)
            {
                if (ReferenceEquals(m_waiting, waiting)) waiting.LeaveFailed = true;
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError($"Return to menu while waiting failed: {error}");
            }
        }
        if (!StagedLogout.Waits(Leave, quits: false)) Leave();
        return true;
    }

    /// <summary>The host's wait ended, once (<see cref="PlayNow"/>, the queue's end, the world going or replaced), said when
    /// <paramref name="why"/> is given; the panel then lets go (its last snapshot says the run completed).</summary>
    private static void EndWaiting(string? why)
    {
        var waiting = m_waiting;
        if (waiting == null) return;
        m_waiting = null;
        if (why != null) ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(why);
        Volatile.Write(ref m_progress, new RoadGenerationProgress(waiting.RunId, "Complete", Progress.Completed, Progress.Total,
            waiting.Clock.Elapsed.TotalSeconds, null, null, RoadSpatialGrid.SnapshotTotalKilometres(), null, Progress.Failed));
    }

    /// <summary>The wait's frame (<see cref="Tick"/>): ended when its world went, or when the queue no longer holds (every island
    /// built, or its session ended: the host enters); else its snapshot republished on the panel's cadence, the queue's counts
    /// read only then.</summary>
    private static void TickWaiting(Waiting waiting)
    {
        if (!ReferenceEquals(waiting.World, WorldGenerator.instance) || !ReferenceEquals(waiting.Zones, ZoneSystem.instance))
        { EndWaiting(null); return; }
        if (waiting.Leaving) return;
        if (StagedIslands.Holds && waiting.Clock.Elapsed.TotalMilliseconds < waiting.NextPublicationMs) return;
        if (StagedIslands.Counts is not StagedIslands.QueueCounts counts)
        { EndWaiting("Staged generation: the background queue ended; the host enters the world"); return; }
        PublishWaiting(waiting, counts);
    }

    /// <summary><paramref name="run"/>'s island rows, then the rows of the islands built in the background (StagedIslands.Rows: being
    /// built, or last built in their slots), numbered after the run's.</summary>
    private static ReadOnlyCollection<RoadIslandProgress> WithBackground(ReadOnlyCollection<RoadIslandProgress> run) =>
        Array.AsReadOnly(run.Concat(StagedIslands.Rows).ToArray());

    /// <summary>The wait's immutable snapshot (phase "Waiting", <see cref="RoadPlayNow.Ready"/>): the queue's counts, every chosen
    /// island the total, the starting area's island rows (<see cref="Waiting.StartingArea"/>), and the background islands' rows
    /// (<see cref="WithBackground"/>).</summary>
    private static void PublishWaiting(Waiting waiting, StagedIslands.QueueCounts counts)
    {
        Volatile.Write(ref m_progress, new RoadGenerationProgress(waiting.RunId, "Waiting", counts.Finished, counts.Total,
            waiting.Clock.Elapsed.TotalSeconds, null, WithBackground(waiting.StartingArea), RoadSpatialGrid.SnapshotTotalKilometres(), null, counts.Failed,
            RoadPlayNow.Ready, counts.Left));
        waiting.NextPublicationMs = waiting.Clock.Elapsed.TotalMilliseconds + PublishEveryMs;
    }

    /// <summary>The world's first network, once (a failed attempt is not retried): at load under the loading screen, or for
    /// a host whose load went past it, when its player spawns.</summary>
    private static void BeginInitialGeneration(NetworkCutoff.Next cutoff)
    {
        if (IsGenerating || LoadingNetwork || m_initialAttempted || !RoadLifecycleManager.HoldsTheNetwork) return;
        if (!DevBuild.GenerateOnLoad)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("PROCEDURALROADS_GENERATE_ROADS_ON_LOAD is off: " +
                "no roads until road_generate or road_regen_islands");
            return;
        }
        m_initialAttempted = true;
        Begin(GenerationRequest.FirstLoad(RoadRules.FromConfig(), cutoff, HostHasScreen));
    }

    /// <summary>
    /// Start a generation: the one way a network is generated in the game (the load; road_generate and road_regen_islands,
    /// <see cref="BeginForOperator"/>). Its preparation runs on the main thread over frames, the locations it will visit placed
    /// first (RoadNetworkGenerator.LocationsFirst: placing waits for the game's frames), then workers build the roads and
    /// <see cref="Tick"/> finishes it. Meanwhile the world holds still (<see cref="HoldsTheWorld"/>: no zone is
    /// created under the workers) and the generation panel shows how it goes. False when a generation or a manual road is
    /// already under way.
    /// </summary>
    internal static bool Begin(GenerationRequest request) => Start(request) != null;

    /// <summary>What an operator is told when a generation or a manual road is already under way.</summary>
    internal const string Busy = "Road generation is busy.";

    private static Generation? Start(GenerationRequest request)
    {
        if (IsGenerating || LoadingNetwork || ManualRoads.Busy || WorldGenerator.instance == null || ZoneSystem.instance == null) return null;
        m_generation = new Generation(WorldGenerator.instance, ZoneSystem.instance, request);
        m_nextRun++;
        m_generation.Preparation=RoadNetworkGenerator.BeginPreparation(request.Force, request.Rules, request.Cutoff, request.Islands, request.Staged);
        m_generation.Preparation.Cancellation=m_generation.Cancellation.Token;
        SetProgress("Preparing", 0, 0);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("Preparing road network generation…");
        // The peers holding the network are told it is gone; they get the new one (or the old one back) as the run ends.
        RoadNetworkSync.Gone();
        return m_generation;
    }

    /// <summary>
    /// road_generate (the whole world) and road_regen_islands (<paramref name="island"/>): the operator's generation, the
    /// load's own (<see cref="Begin"/>), so its locations are placed before their roads as at load. The explored land is
    /// treated as <paramref name="answer"/> says, the loading screen's answers carried out by the same owners
    /// (ExistingWorldFirstLoad, <see cref="IncludeExploredLand"/>, NetworkCutoff): none given, new land only over a road
    /// network and the first load's own answer on a world with none (ExistingWorldFirstLoad.CommandDefault). The network it
    /// replaces is written into the world first, as a save writes it, and comes back from there if this one publishes nothing
    /// (it fails, finds nothing to build, or is cancelled). Once published, the network goes into the loaded zones it may
    /// write, and the old network's bridge pieces there are replaced. <paramref name="tell"/> hears how it goes, each line
    /// logged too (a dedicated server's operator reads the log). Returns why it did not start, or null. <paramref name="islands"/>, when
    /// given, are the islands it builds instead of the one at <paramref name="island"/> (RoadNetworkGenerator.IslandSet).
    /// </summary>
    internal static string? BeginForOperator(RoadRules rules, Vector3? island, Action<string> tell, Action<RoadNetworkGenerator.GenerationWork>? published = null,
        string? command = null, bool force = false, DateTime? now = null, ExistingWorldRoads? answer = null, RoadNetworkGenerator.IslandSet? islands = null)
    {
        if (WhyAnOperatorsRunCannotStart() is string cannot) return cannot;
        // Islands built again in a kept network: never in a network an older version made (it stays as it is), and never an
        // island IslandRegenPlan keeps; refused before anything is written or asked.
        if (islands is { KeepTheRest: true })
        {
            if (!RoadNetworkPersistence.AllowsNetworkChanges) return RoadNetworkPersistence.OlderVersionNetworkText;
            if (islands.At is Vector3 point && ManualRoads.IslandAt(rules, point) is Island there
                && RoadNetworkGenerator.IslandSet.NotBuiltAgain(there) is string notAgain)
                return notAgain;
        }
        // A saved network this build could not read counts as a network: the run would replace it, unread, for good.
        bool unread = !RoadNetworkGenerator.NetworkInMemory && RoadNetworkPersistence.LastLoadUnreadable;
        bool overNetwork = RoadNetworkGenerator.NetworkInMemory || unread;
        ExistingWorldRoads chosen = answer ?? ExistingWorldFirstLoad.CommandDefault(overNetwork);
        if (chosen == ExistingWorldRoads.Ask) chosen = ExistingWorldFirstLoad.CommandDefault(overNetwork);
        if (chosen == ExistingWorldRoads.Skip) return SkipText;
        // A command (road_generate, road_regen_islands) over a network asks first, as a manual road asks about zones players
        // changed (ManualRoads.ConfirmAgain): the same command with the same answer again within the window, or force.
        // road_regen_islands is the same command again on the same island, wherever on it the operator stands
        // (ManualRoads.IslandAt); off any island, in the same zone.
        if (command != null && !force && overNetwork
            && !ManualRoads.ConfirmAgain($"operator|{command}|{chosen}|{(island is Vector3 at ? "island " + (ManualRoads.IslandAt(rules, at)?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none " + ZoneSystem.GetZone(at).x.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + ZoneSystem.GetZone(at).y.ToString(System.Globalization.CultureInfo.InvariantCulture)) : "world")}", now ?? DateTime.UtcNow))
            return unread ? UnreadWarning(command, chosen) : ReplaceWarning(command, chosen, island);
        void Tell(string line) { ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(line); tell(line); }
        // What a save would write, written now: the network this replaces comes back from it if none is published.
        bool keep = RoadNetworkGenerator.NetworkInMemory;
        if (keep) OnPrepareSave();
        NetworkCutoff.State cutoff = NetworkCutoff.Keep();
        int explored = NetworkCutoff.Explored.Count, kept = 0;
        NetworkCutoff.Next next;
        if (chosen == ExistingWorldRoads.IncludeExplored)
        {
            // Saved, then backed up, before anything is written; the zones players changed kept, and for one island the
            // land off it.
            Island? only = island is Vector3 on ? ManualRoads.IslandAt(rules, on) : null;
            if (!IncludeExploredLand(only, saveFirst: true, out string? backup, out kept, out next)) return NotBackedUp(command ?? "road_generate");
            if (backup != null) Tell($"The world is backed up as {backup} (Manage saves restores it).");
        }
        else
        {
            // The previous network's own zones go with the new one, but those players built in or dug, read now while that
            // network is in memory (where it writes, a terrain compiler is its own: PlayerChanges.CompilerIsPlayers). An island
            // built alone in place of the whole network (no rest kept) leaves the land off it as it is whatever the answer, as
            // it does through the explored land (IncludeExploredLand): it builds nothing there, so its old pieces stay.
            HashSet<Vector2s> owned = NetworkCutoff.Owned, leave = ExistingWorldFirstLoad.PlayerMarkedZones(owned);
            if (islands is not { KeepTheRest: true } && island is Vector3 on && ManualRoads.IslandAt(rules, on) is Island alone)
            {
                HashSet<Vector2s> onIt = alone.Zones();
                foreach (Vector2s zone in owned)
                    if (!onIt.Contains(zone)) leave.Add(zone);
            }
            next = NetworkCutoff.Next.CarryForward(leave);
            explored -= owned.Count - leave.Count;   // the explored zones it leaves as they are
        }
        var run = Start(new GenerationRequest(rules, next)
        {
            Operator = true,
            Force = true,
            Islands = islands ?? (island is Vector3 regenerated ? RoadNetworkGenerator.IslandSet.There(regenerated, keepTheRest: false) : null),
            Apply = work =>
            {
                if (work.Summary != null) tell(work.Summary);
                else
                {
                    Tell("Road generation complete!");
                    Tell($"  Stored road-point records: {RoadSpatialGrid.StoredPointRecords}");
                    Tell($"  Committed planned-path length: {RoadSpatialGrid.Statistics.LengthText()}");
                    Tell($"  Grid cells with roads: {RoadSpatialGrid.GridCellsWithRoads}");
                }
                // The islands left out (RoadNetworkGenerator.LeaveOutFailedIslands), each named with how to build it again.
                if (work.FailedText != null) Tell(work.FailedText);
                int zones = RoadTerrainModifier.ApplyToLoadedZones();
                Tell($"Queued road terrain for {zones} loaded zone(s).");
                var (destroyed, bridgeZones) = StructurePlacement.RespawnFromPlans(rules);
                if (destroyed > 0) Tell($"Removed {destroyed} bridge pieces of the previous network.");
                if (bridgeZones > 0) Tell($"Spawned bridges into {bridgeZones} zone(s).");
                if (explored > 0)
                    Tell(chosen == ExistingWorldRoads.IncludeExplored ? ExistingWorldFirstLoad.KeptNote(kept) : NewLandOnlyNote);
                published?.Invoke(work);
            },
            Ended = (phase, why, keptOld) =>
            {
                string roads = keptOld == true ? " The roads are as they were." : keptOld == false
                    ? " The roads it was to replace could not be read back; the world's last save still holds them (see the log)." : "";
                if (phase == "Cancelled") Tell("Road generation cancelled" + (why != null ? $": {why}." : ".") + roads);
                else if (why != null) Tell((phase == "Complete" ? $"Nothing was generated: {why}." : $"Road generation {phase}: {why}.") + roads);
                else if (phase != "Complete") Tell($"Road generation {phase}. Check the log for details." + roads);
            },
        });
        if (run == null) { NetworkCutoff.PutBack(cutoff); return Busy; }
        run.KeptOld = keep;
        run.KeptCutoff = cutoff;
        Tell(StartText(chosen, explored, kept));
        return null;
    }

    /// <summary>Why no operator's run (<see cref="BeginForOperator"/>, and road_regen_islands before it previews) can start now,
    /// or null.</summary>
    internal static string? WhyAnOperatorsRunCannotStart()
    {
        if (!HoldsTheNetwork) return NotTheServer;
        if (ChoicePending) return "The host is still asked what this world's first road network does";
        if (LoadingNetwork) return StillLoading;
        if (IsGenerating || ManualRoads.Busy) return Busy;
        if (StagedIslands.Refusal is string staged) return staged;
        return WorldCannotHold?.Invoke();
    }

    /// <summary>
    /// road_regen_islands: with no island named (<paramref name="at"/> null), every unexplored island
    /// built again, the rest of the network kept as it is; with one, only the island there. Which islands may be built again is
    /// IslandRegenPlan.Classify's (an explored zone or a manual road keeps an island; an explored island is always refused, through
    /// RoadNetworkGenerator.IslandSet.NotBuiltAgain). A first run says what it would build again and keep, and changes nothing; the
    /// same command again within the confirm window (ManualRoads.ConfirmAgain), or <paramref name="force"/>, runs it: an operator's
    /// generation (<see cref="BeginForOperator"/>) of those islands, new land only. A network an older version made is refused as
    /// it is (RoadNetworkPersistence.OlderVersionNetworkText). Returns why it did not start (the preview included), or null.
    /// </summary>
    internal static string? RegenerateIslands(RoadRules rules, Action<string> tell, string command, bool force, DateTime? now = null, Vector3? at = null)
    {
        // The islands built again lay their structures with the wear the rest of the network was built with (its record).
        rules = rules.WithTheNetworksWear();
        if (WhyAnOperatorsRunCannotStart() is string cannot) return cannot;
        if (!RoadNetworkGenerator.NetworkInMemory)
            return RoadNetworkPersistence.LastLoadUnreadable || RoadNetworkPersistence.SavedNetworkExists
                ? "This world's road network is not loaded, so no island is built again."
                : "This world has no road network: road_generate builds one.";
        if (!RoadNetworkPersistence.AllowsNetworkChanges) return RoadNetworkPersistence.OlderVersionNetworkText;
        List<Island> found = ManualRoads.Islands(rules);
        List<IslandRegenPlan.IslandClass> classes = IslandRegenPlan.Classify(found, NetworkCutoff.Explored, RoadSpatialGrid.ReadLaidRoads());
        List<IslandRegenPlan.IslandClass> rebuilt;
        if (at is Vector3 point)
        {
            Island? there = found.Find(i => i.ContainsPoint(point));
            if (there == null) return FormattableString.Invariant($"No island at ({point.x:F0}, {point.z:F0}).");
            if (RoadNetworkGenerator.IslandSet.NotBuiltAgain(there) is string kept) return kept;
            rebuilt = classes.FindAll(c => c.Island == there);
        }
        else
        {
            rebuilt = classes.FindAll(c => !c.Kept);
            if (rebuilt.Count == 0) return "No island to build again: " + IslandRegenPlan.Preview(classes) + ".";
        }
        string subject = at != null ? "island " + rebuilt[0].Island.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unexplored";
        if (!force && !ManualRoads.ConfirmAgain($"operator|{command}|{subject}", now ?? DateTime.UtcNow))
            return RegenIslandsWarning(command, rebuilt, at != null ? rebuilt : classes);
        // The run detects the islands again as it is prepared: the same pick, read there.
        RoadNetworkGenerator.IslandSet islands = at is Vector3 on
            ? RoadNetworkGenerator.IslandSet.There(on, keepTheRest: true)
            : RoadNetworkGenerator.IslandSet.Picked(again => IslandRegenPlan.Unexplored(again, NetworkCutoff.Explored, RoadSpatialGrid.ReadLaidRoads()));
        return BeginForOperator(rules, at, tell, command: command, force: true, now: now, answer: ExistingWorldRoads.NewZonesOnly, islands: islands);
    }

    /// <summary>What road_regen_islands says before it runs: the islands it builds again, what it keeps, and how to go on.</summary>
    internal static string RegenIslandsWarning(string command, IReadOnlyList<IslandRegenPlan.IslandClass> rebuilt, IReadOnlyList<IslandRegenPlan.IslandClass> classes) =>
        $"Not run yet: {command} would build the roads of {rebuilt.Count} unexplored island(s) again: "
        + string.Join(", ", rebuilt.Select(c => FormattableString.Invariant($"island {c.Island.Id} ({c.Km:F1} km of road)")))
        + ". The roads, staircases and bridges on every other island are kept as they are (" + IslandRegenPlan.Preview(classes)
        + "). It can take many minutes; the world holds still meanwhile." + ManualRoads.RepeatHint("run it");

    /// <summary>
    /// road_generate over a road network: refused, as it would replace the network whole, explored land included (replacing it
    /// whole is a developer command). A network an older version made is told so
    /// (RoadNetworkPersistence.OlderVersionNetworkText); this version's is pointed to road_regen_islands. A world with no network,
    /// or one whose saved network this build cannot read, generates as before; the developer form (<paramref name="replaceAll"/>,
    /// PROCEDURALROADS_DEV_COMMANDS) replaces the network whole. Null when road_generate may run.
    /// </summary>
    internal static string? GenerateOverNetworkRefused(bool replaceAll) =>
        !RoadNetworkGenerator.NetworkInMemory || replaceAll ? null
        : !RoadNetworkPersistence.AllowsNetworkChanges ? RoadNetworkPersistence.OlderVersionNetworkText
        : GenerateOverNetworkText;

    /// <summary>What road_generate is told over this version's road network.</summary>
    internal const string GenerateOverNetworkText =
        "Not run: this world has a road network, and road_generate would replace it whole, explored land included. "
        + "road_regen_islands builds the unexplored islands again, the rest kept as it is.";

    /// <summary>What an operator is told as road_generate or road_regen_islands starts: the world holds still, and for how long.</summary>
    internal const string HeldWhileBuilding =
        "Locations first, then the roads; this can take many minutes (road_progress). The world holds still meanwhile: you stay where you stand.";

    /// <summary>The line an operator's run starts with: how it treats the explored land, and how long it may take.</summary>
    internal static string StartText(ExistingWorldRoads chosen, int explored, int kept) =>
        explored == 0 ? "Generating roads. " + HeldWhileBuilding
        : chosen == ExistingWorldRoads.IncludeExplored
            ? $"Generating roads through the explored land too, round the {kept} zone(s) with your buildings or terrain edits. " + HeldWhileBuilding
            : $"Generating roads in new land only: the {explored} explored zone(s) stay as they are. " + HeldWhileBuilding;

    /// <summary>What a new-land-only network over explored land is told once it is published.</summary>
    internal const string NewLandOnlyNote =
        "The explored land the old network did not reach, and its land players built in, is left as it is, the old roads there too; " +
        "the new roads are laid in the rest of its land and as new land is explored.";

    /// <summary>What Skip is told: nothing is run.</summary>
    internal const string SkipText = "Skip road building: nothing was run, and the roads are as they were.";

    /// <summary>What a command naming IncludeExplored is told when the world could not be saved and backed up.</summary>
    internal static string NotBackedUp(string command) =>
        "Not run: the world could not be saved and backed up, so no road is built through the explored land. " +
        $"{command} NewZonesOnly builds roads in new land only, without a backup.";

    /// <summary>What road_generate's and road_regen_islands's help say of their answers and the confirm (<see cref="BeginForOperator"/>),
    /// for the window it keeps (ManualRoads.RepeatHint).</summary>
    internal static string AsksFirstHelp =>
        " The land explored so far is treated as you choose: NewZonesOnly builds only in land explored from now on (the default "
        + "over a road network); IncludeExplored saves and backs up the world, then builds through the explored land too, round "
        + "the zones with your buildings or terrain edits (the default on a world with no network); Skip runs nothing. It can "
        + "take many minutes. Over a generated network it asks first:" + ManualRoads.RepeatHint("run it");

    /// <summary>The three answers as a command lists them, the one it runs marked, each with its own words and what it does
    /// over the network it would replace.</summary>
    private static string AnswerList(string command, ExistingWorldRoads chosen, int explored) =>
        $" {explored} zone(s) of this world are explored. Choose how the new network treats them:"
        + string.Concat(new[] { ExistingWorldRoads.NewZonesOnly, ExistingWorldRoads.IncludeExplored, ExistingWorldRoads.Skip }.Select(a =>
            $"\n- {ExistingWorldFirstLoad.Label(a)} ({command} {a}{(a == chosen ? ", run by this command" : "")}): "
            + (a == ExistingWorldRoads.Skip ? "" : ExistingWorldFirstLoad.Detail(a) + " ") + ExistingWorldFirstLoad.OverNetworkNote(a)))
        + $"\nIt can take many minutes; the world holds still meanwhile."
        + "\n" + ManualRoads.RepeatHint(Lower(ExistingWorldFirstLoad.Label(chosen))).TrimStart();

    private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text.Substring(1);

    /// <summary>What a command is told when it would replace the network that stands: roads, length, staircases, bridges, then
    /// the answers.</summary>
    internal static string ReplaceWarning(string command, ExistingWorldRoads chosen, Vector3? island = null) =>
        $"Not run yet: {command} would replace the generated road network"
        + (island is Vector3 at ? FormattableString.Invariant($" with the roads of the island at ({at.x:F0}, {at.z:F0}) only") : "")
        + $": {RoadNetworkGenerator.GetRoadStartPoints().Count} road(s), "
        + $"{RoadSpatialGrid.Statistics.LengthText("F1", 1000f, " km")}, {StairStructures.Runs.Count} staircase(s), "
        + $"{RoadNetworkGenerator.GetRoadCrossings().Count(c => c.Kind == CrossingKind.Bridge)} bridge(s), and the structures laid with it."
        + (island != null ? " Land off this island is left as it is whatever you choose." : "")
        + AnswerList(command, chosen, NetworkCutoff.Explored.Count);

    /// <summary>What a command is told when it would replace a saved network this build could not read.</summary>
    internal static string UnreadWarning(string command, ExistingWorldRoads chosen) =>
        $"Not run yet: {command} would replace this world's saved road network, which this build could not read (it is "
        + "left as it is until then; a build that reads it keeps it)." + AnswerList(command, chosen, NetworkCutoff.Explored.Count);

    /// <summary>An operator's run that published nothing: the network it was to replace back as it was written into the
    /// world at its start (<see cref="BeginForOperator"/>), as a load reads it, and the zones it left alone as they were
    /// then (a load would count only the zones explored before this session). After the run has ended (a load is refused
    /// while one runs). Null where there is nothing to read back, else whether it was read back.</summary>
    private static bool? BringBackOldNetwork(Generation run)
    {
        if (!run.Request.Operator || run.WorldGoing || run.Work?.Published == true) return null;
        if (!ReferenceEquals(run.World, WorldGenerator.instance) || !ReferenceEquals(run.Zones, ZoneSystem.instance)) return null;
        // Refused before it cleared anything (an ocean point): the network is still in memory, its cutoff as it was.
        if (RoadNetworkGenerator.NetworkInMemory) { if (run.KeptCutoff != null) NetworkCutoff.PutBack(run.KeptCutoff); return run.KeptOld ? true : null; }
        if (!run.KeptOld) { if (run.KeptCutoff != null) NetworkCutoff.PutBack(run.KeptCutoff); return null; }
        RoadNetworkGenerator.ResetData();
        bool read = RoadNetworkGenerator.TryLoadGlobalRoadData();
        if (read) RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        if (run.KeptCutoff != null) NetworkCutoff.PutBack(run.KeptCutoff);
        if (read) ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("Road generation published nothing: the network it was to replace is kept.");
        else ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError("Road generation published nothing, and the network it was to replace could not be read back.");
        return read;
    }

    /// <summary>
    /// Why the world cannot be held for an operator's generation now, or null (RoadGeneration_Patch: another player
    /// connected, the host on a ship, riding, dead or in a teleport). Asked as the run would start, and every frame it runs:
    /// a player who connects meanwhile stops it, its old roads kept.
    /// </summary>
    internal static Func<string?>? WorldCannotHold;

    /// <summary>Called each Unity frame, independently of the terrain sweep cadence.</summary>
    public static void Tick()
    {
        if (m_loading is Loading loading) { TickLoading(loading); return; }
        if (m_waiting is Waiting waiting) TickWaiting(waiting);
        var run = m_generation;
        if (run == null) return;
        if (!ReferenceEquals(run.World, WorldGenerator.instance) || !ReferenceEquals(run.Zones, ZoneSystem.instance))
        { CancelAndDrain(); return; }
        // An operator's run stops when the world can no longer be held for it (a player connected): its old roads are kept.
        if(!run.ExitRequested && run.Request.Operator && run.Work?.Published != true && Progress.Phase!="Finalizing"
            && WorldCannotHold?.Invoke() is string stop)
        {
            run.StoppedBecause=stop;
            run.ExitRequested=true;
            run.Cancellation.Cancel();
            SetProgress("Stopping",Progress.Completed,Progress.Total);
        }
        if(run.ExitRequested) { TickCancellation(run); return; }
        try
        {
            if (run.Worker == null)
            {
                var preparation=run.Preparation!;
                string previousStage=Progress.PreparationStage;
                bool finished=preparation.Advance();
                if(!finished)
                {
                    if(previousStage!=preparation.Stage || run.Clock.Elapsed.TotalMilliseconds>=run.NextPublicationMs)
                    {
                        SetProgress("Preparing",0,0);
                        if(previousStage!=preparation.Stage)
                            DevBuild.Say(Progress.PreparationText);
                        run.NextPublicationMs=run.Clock.Elapsed.TotalMilliseconds+PublishEveryMs;
                    }
                    return;
                }
                preparation.LogTimings();
                run.PreparationMs=preparation.WallMilliseconds;
                run.Work=preparation.TakeResult();
                string? refusal=preparation.Refusal;
                preparation.Dispose(); run.Preparation=null;
                if (run.Work == null) { End(run, "Complete", told: refusal); return; }
                run.Work.Cancellation = run.Cancellation.Token;
                ReportPrepared(run.Work);
                // A staged first load hands its prepared session to the queue as its islands start (StagedIslands.TakeStarting): the
                // islands it leaves for later are built beside them on the workers they leave free, its starting area first.
                if (run.Request.Staged && run.Work.Later.Count > 0) StagedIslands.TakeStarting(run.Work);
                // TaskScheduler.Default: workers never need a Unity continuation in order to terminate.
                run.ComputeStartedMs = run.Clock.Elapsed.TotalMilliseconds;
                run.Worker = Task.Factory.StartNew(run.Work.Compute, run.Cancellation.Token,
                    TaskCreationOptions.None, TaskScheduler.Default);
                return;
            }
            ReportFinished(run.Work!);
#if ROADS_TESTS
            BeforeWorkerCompletionCheck?.Invoke();
#endif
            if (!run.Worker.IsCompleted)
            {
                if(run.Clock.Elapsed.TotalMilliseconds >= run.NextPublicationMs)
                { SetProgress("Generating", Progress.Completed, Progress.Total); run.NextPublicationMs=run.Clock.Elapsed.TotalMilliseconds+PublishEveryMs; }
                return;
            }
            run.Worker.GetAwaiter().GetResult();
            // Joining closes publication: the last island may have finished after the earlier drain.
            ReportFinished(run.Work!);
            StagedIslands.StartersBuilt();
            double computeMs = run.Clock.Elapsed.TotalMilliseconds - run.ComputeStartedMs;
            var finalizeClock = Stopwatch.StartNew();
            SetProgress("Finalizing", Progress.Completed, Progress.Total);
            RoadNetworkGenerator.CompleteGeneration(run.Work!, run.Work!.Rules);
            if (run.Request.Apply != null) run.Request.Apply(run.Work!);
            else RoadNetworkGenerator.ApplyGeneratedNetworkToLoadedZones(run.Work?.Rules ?? RoadRules.OfNetwork);
            // The starting area published: the islands left for later publish as they end from now on (those whose work ended
            // first among them).
            StagedIslands.StartersPublished();
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Road generation phases: prepare={run.PreparationMs:F0}ms compute={computeMs:F0}ms finalize/apply={finalizeClock.Elapsed.TotalMilliseconds:F0}ms");
            // A hosted staged first load (Play now): its starting area published and applied, the host waits to play while the
            // islands left for later are built, the world held from before the run lets go of it, so the hold has no gap. The islands
            // left for later write their own checkpoints as they build (CheckpointWriter); the queue's record is what the saves
            // write (StagedIslands.BeforeSave), and a save while the host waits writes it as any save does.
            if (run.Request.PlayNow && StagedIslands.Counts is { Left: > 0 } counts)
            {
                // The rows the panel showed last (the "Finalizing" snapshot: the starting area's islands, finished) go on with the wait.
                m_waiting = new Waiting(m_nextRun, run, Array.AsReadOnly(Progress.Islands.Where(i => !i.Background).ToArray()));
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Starting area ready: Play now enters the world; {counts.Left} island(s) are built in the background meanwhile");
            }
            End(run, "Complete");
            if (m_waiting is Waiting ready) PublishWaiting(ready, StagedIslands.Counts!);
        }
        catch (Exception error)
        {
            // A faulted Parallel loop has joined every island before its Task completes.
            run.Cancellation.Cancel();
            Drain(run);
            DisposePreparation(run);
            RoadNetworkGenerator.ReleaseGenerationResources();
            if (run.Work?.Published == true)
            {
                // Loaded-zone application can already have written terrain or spawned bridge ZDOs.
                // Keep its finalized network so those effects retain their identity and can be saved/reapplied.
                // Published is set before the last steps of finalizing (metadata, pending registrations), so
                // this does not claim which step failed.
                StagedIslands.StartersPublished();
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError(
                    "Road network was completed and kept, but a later step failed " +
                    $"(the loaded zones may lack some or all of its terrain and bridges); network retained: {error}");
                End(run, "ApplicationFailed", error.GetBaseException().Message);
            }
            else
            {
                RoadNetworkGenerator.ResetData();
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError($"Road generation failed; no network was published: {error}");
                End(run, "Failed", error.GetBaseException().Message);
            }
        }
    }

    /// <summary>A UI request only (the panel's Cancel). The Unity frame must remain free while cancellation drains. The load's
    /// generation then returns to the menu; an operator's stops, its old network kept, and the world goes on.</summary>
    public static bool RequestCancel(long expectedRunId)
    {
        var run=m_generation;
        if(run==null || expectedRunId!=m_nextRun || !ReferenceEquals(run.World,WorldGenerator.instance)
            || !ReferenceEquals(run.Zones,ZoneSystem.instance) || run.Work?.Published == true
            || Progress.Phase=="Finalizing") return false;
        if(run.ExitRequested) return true;
        run.ExitRequested=true;
        run.Cancellation.Cancel();
        // The islands left for later built beside a staged first load's starting area stop with it (StagedIslands.TellStop),
        // off the frame as its workers do (TickCancellation).
        if(StagedIslands.StartingAreaPending) StagedIslands.TellStop();
        SetProgress("Stopping",Progress.Completed,Progress.Total);
        return true;
    }
    /// <summary>The game leaving (StagedLogout: a logout or quit) while a run's workers build: the run is asked to stop as the
    /// panel's Cancel asks (the islands built beside it too) and cleaned up over frames (TickCancellation), returning to no
    /// menu; the leaving waits for it (<see cref="StoppingForLeaving"/>). False, and nothing done, where no worker runs (a run
    /// preparing, or finished and not yet published: the shutdown ends it on the frame as ever).</summary>
    internal static bool StopsForLeaving()
    {
        var run=m_generation;
        if(run==null || run.CleanupDone || run.Worker==null || (run.Worker.IsCompleted && !run.ExitRequested)) return false;
        run.Leaving=true;
        if(!run.ExitRequested)
        {
            run.ExitRequested=true;
            run.Cancellation.Cancel();
            if(StagedIslands.StartingAreaPending) StagedIslands.TellStop();
            SetProgress("Stopping",Progress.Completed,Progress.Total);
        }
        return true;
    }

    /// <summary>A run stopped for the game leaving (<see cref="StopsForLeaving"/>) not yet cleaned up.</summary>
    internal static bool StoppingForLeaving => m_generation is { Leaving: true, CleanupDone: false };

    public static bool RetryReturnToMenu(long expectedRunId)
    {
        var run=m_generation;
        if(run==null || expectedRunId!=m_nextRun || !run.ExitRequested || !run.CleanupDone
            || !ReferenceEquals(run.World,WorldGenerator.instance) || !ReferenceEquals(run.Zones,ZoneSystem.instance) || MenuTransitionBlocked()) return false;
        run.MenuRequested=false;
        DispatchMenu(run);
        return true;
    }
    private static bool MenuTransitionBlocked()
    {
        if (StagedLogout.Waiting) return true;
#if ROADS_TESTS
        return MenuTransitionBlockedForTests?.Invoke() ?? false;
#else
        return UnifiedPopup.IsVisible() || (Game.instance!=null && Game.instance.IsShuttingDown());
#endif
    }
    private static void TickCancellation(Generation run)
    {
        if(run.CleanupDone) return;
        // Its workers, and the islands built beside it in the background (told to stop with it), end off the frame: nothing
        // below joins a worker still running.
        if((run.Worker!=null && !run.Worker.IsCompleted) || StagedIslands.StillStopping>0)
        {
            if(run.Clock.Elapsed.TotalMilliseconds>=run.NextPublicationMs)
            { SetProgress("Stopping",Progress.Completed,Progress.Total); run.NextPublicationMs=run.Clock.Elapsed.TotalMilliseconds+PublishEveryMs; }
            return;
        }
        Drain(run, true); // IsCompleted above proves this observes results without waiting on live workers.
        DisposePreparation(run);
        RoadNetworkGenerator.ReleaseGenerationResources();
        run.Work?.Activity?.Close();
        RoadNetworkGenerator.ResetData();
        run.CleanupDone=true;
        if(run.Leaving)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("Road generation stopped for the game leaving; unpublished road data discarded.");
            End(run, "Cancelled");
            return;
        }
        if(run.Request.Operator)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("Road generation stopped; unpublished road data discarded.");
            End(run, "Cancelled", told: run.StoppedBecause);
            return;
        }
        SetProgress("ReturningToMenu",Progress.Completed,Progress.Total);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("Road generation stopped; unpublished road data discarded. Returning to menu.");
        DispatchMenu(run);
    }
    private static void DispatchMenu(Generation run)
    {
        if(run.MenuRequested) return;
        if(MenuTransitionBlocked())
        {
            SetProgress("MenuFailed",Progress.Completed,Progress.Total,"A game dialog or shutdown already owns the menu transition.");
            return;
        }
        run.MenuRequested=true;
        SetProgress("ReturningToMenu",Progress.Completed,Progress.Total);
        try
        {
#if ROADS_TESTS
            ReturnToMenuForTests?.Invoke();
#else
            // Logout(false) is not a reliable no-save transition in the actual client.
            // Vanilla may save the world; the unpublished Roads network has already been discarded.
            Game.instance.Logout();
#endif
        }
        catch(Exception error)
        {
            SetProgress("MenuFailed",Progress.Completed,Progress.Total,error.GetBaseException().Message);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError($"Road generation stopped, but return to menu failed: {error}");
        }
    }

    internal static void ReportPrepared(RoadNetworkGenerator.GenerationWork work)
    {
        // A starting area's islands keep a row each once they are done (RoadGenerationPanel.TotalsText).
        int rows = work.Later.Count > 0 ? work.Building : work.Workers;
#if ROADS_TESTS
        work.Activity = DisableActivityForTests ? null : new RoadIslandActivity(rows, work.Building);
#else
        work.Activity = new RoadIslandActivity(rows, work.Building);
#endif
        SetProgress("Generating", 0, work.Building);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"Generating roads on {work.Building} islands ({work.Workers} thread(s)). This can take many minutes.");
    }
    internal static void ReportFinished(RoadNetworkGenerator.GenerationWork work)
    {
        int completed = Progress.Completed;
        while (work.Finished.TryDequeue(out var finished))
        {
            var (detail, failed) = finished;
            completed++;
            // A failed island is finished, not complete: counted apart (RoadGenerationProgress.Failed).
            if (failed) work.ReportedFailed++;
            SetProgress("Generating", completed, work.Building);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"  {completed} of {work.Building} done - {detail}");
        }
    }
    /// <param name="told">Why a generation that completed published nothing (a refused preparation), for whoever asked.</param>
    private static void End(Generation run, string phase, string? failure = null, string? told = null)
    {
        DisposePreparation(run);
        if(!run.CleanupDone) { RoadNetworkGenerator.ReleaseGenerationResources(); run.Work?.Activity?.Close(); }
        SetProgress(phase, Progress.Completed, Progress.Total, failure);
        m_generation = null;
        run.Cancellation.Dispose();
        RoadNetworkGenerator.ApplyPendingRegistrations();
        if (phase == "Complete") TellIncluded();
        bool? keptOld = null;
        try { keptOld = BringBackOldNetwork(run); }
        catch (Exception error) { keptOld = false; ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError($"Reading the old road network back failed: {error}"); }
        // Whatever network the run leaves (its own, the old one read back, or none), once, to the peers not holding it.
        if (!run.WorldGoing) RoadNetworkSync.Publish();
        try { run.Request.Ended?.Invoke(phase, told ?? failure, keptOld); }
        catch (Exception error) { ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError($"Telling how road generation ended failed: {error}"); }
    }
    private static void DisposePreparation(Generation run)
    {
        var preparation=run.Preparation; run.Preparation=null;
        preparation?.Dispose();
    }
    private static void Drain(Generation run, bool reportFault = false)
    {
        if (run.Worker == null) return;
        try { run.Worker.GetAwaiter().GetResult(); }
        catch (Exception error)
        {
            if(reportFault && !run.DrainFaultReported)
            {
                IEnumerable<Exception> faults=error is AggregateException aggregate ? aggregate.Flatten().InnerExceptions : new[] { error };
                foreach(var fault in faults)
                    if(fault is not OperationCanceledException)
                        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError($"Road worker failed while stopping generation: {fault}");
                run.DrainFaultReported=true;
            }
        }
    }
    /// <summary>Drain before destroying the world, unsealing its caches, or resetting any shared network state.</summary>
    public static void CancelAndDrain()
    {
        // The staged queue stops first, its island drained (left waiting), whether or not a run goes on; it is kept for the quit's
        // save, which writes its record, and ends with the network (RoadNetworkGenerator.ResetData, StagedIslands.End).
        StagedIslands.Stop();
        // The host's wait for Play now ends with the world (nothing to enter).
        EndWaiting(null);
        DropLoading();
        var run = m_generation;
        if (run == null) return;
        run.Cancellation.Cancel();
        Drain(run, true);
        DisposePreparation(run);
        if(!run.CleanupDone)
        {
            RoadNetworkGenerator.ReleaseGenerationResources();
            run.Work?.Activity?.Close();
            RoadNetworkGenerator.ResetData();
            run.CleanupDone=true;
        }
        run.WorldGoing=true;
        End(run, "Cancelled");
    }
#if ROADS_TESTS
    /// <summary>Tests: the frames the game would run, until the generation has ended.</summary>
    internal static void RunToEndForTests()
    {
        var clock=Stopwatch.StartNew();
        while(m_generation!=null)
        {
            // One limit for every mode, well past the longest generation measured, so a slow run is measured, not cut off.
            const int limit=1800;
            if(clock.Elapsed.TotalSeconds>limit) throw new TimeoutException($"the road generation did not end in {limit} s");
            Tick();
            var worker=m_generation?.Worker;
            if(worker!=null && !worker.IsCompleted)
            {
                try { worker.Wait(10); }
                catch(AggregateException) { }
            }
            else Thread.Yield();
        }
        if(Progress.Phase=="Failed") throw new InvalidOperationException(Progress.Failure);
    }
#endif
}
