using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Host-side append planning. All engine-facing command/sync work is in ManualRoadCommands.</summary>
public static partial class ManualRoads
{
    private static readonly Dictionary<string, ManualRoadDraft> drafts = new();
    private static int worldEpoch;
    /// <summary>Which world a plan is made in: moves as one goes, and a plan of another is not committed (<see cref="Plan"/>).</summary>
    internal static int WorldEpoch => System.Threading.Volatile.Read(ref worldEpoch);
    public static bool Busy { get; private set; }

    /// <summary>Whether a manual road's work may start now: no other manual road's (<see cref="Busy"/>), no generation running,
    /// and no staged queue building or preparing an island now (StagedIslands.ManualRoadRefusal: between its islands a manual road
    /// on a finished island may be made; the island it is on and the land it reaches are asked by its search and
    /// its commit).
    /// The one owner of a manual road's admission: its search, its planning, its commit and an append another command makes
    /// (<see cref="AppendHeld"/>) all ask it.</summary>
    internal static bool Admits => !Busy && !RoadNetworkGenerator.IsGenerating && !RoadLifecycleManager.LoadingNetwork && StagedIslands.ManualRoadRefusal == null;

    /// <summary>Why a manual road's work, or its undo (RoadNetworkCommitLog.TryRevertCommit), may not start now (<see cref="Admits"/>), or null; while a staged
    /// queue builds or prepares an island, its text (StagedIslands.ManualRoadRefusal).</summary>
    internal static string? NotNow => Admits ? null
        : RoadLifecycleManager.LoadingNetwork ? RoadLifecycleManager.StillLoading : Busy || RoadNetworkGenerator.IsGenerating ? "Road generation is busy." : StagedIslands.ManualRoadRefusal!;

    private static void Admit()
    {
        if (Admits) return;
        if (RoadLifecycleManager.LoadingNetwork) throw new RoadRefusalException(PlannerRefusalKind.NetworkNotReady, RoadLifecycleManager.StillLoading);
        if (Busy || RoadNetworkGenerator.IsGenerating) throw new RoadRefusalException(PlannerRefusalKind.ServerBusy, "Road generation is busy.");
        throw new RoadRefusalException(PlannerRefusalKind.IslandStaging, StagedIslands.ManualRoadRefusal!);
    }

    /// <summary><see cref="AppendHeld"/> once admitted (<see cref="Commit"/> asks before its own checks).</summary>
    private static List<Vector2s> Held(Func<List<Vector2s>> append)
    {
        Busy = true;
        try { return append(); }
        finally { Busy = false; ForgetSearch(); RoadNetworkSync.Publish(); }
    }
    /// <summary>What a manual road's search remembered off the islands (IslandMemos) and this thread's walk of the network go: the
    /// structures' bodies among them were solved before the road was stored, its bridges' kits and ground not final. As a search begins
    /// and ends, whatever comes of its plan (one asked to be confirmed is searched again), as its road is built, and as one is torn up
    /// (RoadNetworkCommitLog.TryRevertCommit).</summary>
    internal static void ForgetSearch()
    {
        IslandMemos.End(0);
        StairKeepOut.ForgetWalks();
    }

    public static ManualRoadDraft Draft(string actor)
    {
        if (!drafts.TryGetValue(actor, out var draft)) drafts.Add(actor, draft = new ManualRoadDraft());
        return draft;
    }
    public static void Reset()
    {
        drafts.Clear(); worldEpoch++; s_confirm = null; s_locationConfirm = null;
        s_waitingForStaged = null;
        s_holdsIslands = false;
        // A search still out on a worker is stopped and waited for, as a generation's workers are when the world goes
        // (RoadLifecycleManager.CancelAndDrain): what it reads (sealed for it) is cleared after this, never under it. Its
        // result is not said.
        if (s_search is { } running)
        {
            s_search = null;
            s_cancel?.Cancel();
            try { running.task.Wait(); } catch (AggregateException) { }
        }
        // The world is going: its players are not told the planning ended.
        if (s_cancel != null) EndSearch(tell: false); else Busy = false;
        s_planning = null;
        StructureAppendQueue.Reset();
    }

    // ---- The search off the main thread (ManualRoadCommands: road_connect, road_path, road_mark build) ----

    /// <summary>A manual road's search out on a worker (<see cref="RunOffMainThread"/>), with what is said of its result on the
    /// main thread (<see cref="Tick"/>); null when none is.</summary>
    private static (System.Threading.Tasks.Task<Plan> task, Action<Plan?, Exception?> done)? s_search;
    private static System.Threading.CancellationTokenSource? s_cancel;

    /// <summary>What a second manual road command is told while a search runs (<see cref="BusySaid"/>).</summary>
    internal const string SearchBusy = "A manual road search is already running. Wait for its result line, or road_mark cancel stops it.";
    /// <summary>What road_mark cancel says when a search was running.</summary>
    internal const string CancelAsked = "Stopping the manual road search; its result line follows.";
    /// <summary>A search stopped by road_mark cancel (or a world going): its one result line.</summary>
    internal const string CancelledSaid = "Road not added: the search was cancelled.";

    /// <summary>A manual road command's start: the guard taken (<see cref="Busy"/>, which also holds the world:
    /// RoadLifecycleManager.HoldsTheWorld), every refusal before the search made and its inputs read on this thread
    /// (<see cref="Ask"/>). Hand the request to <see cref="SearchFor"/> (any thread), then call <see cref="EndSearch"/> on the
    /// main thread before its result is committed or said. <paramref name="budget"/>: the command's budget
    /// (ManualRoadCommands.TakeBudget), null for the default (<see cref="SearchRules"/>). The players are told the planning started
    /// (<see cref="TellPlayers"/>); <paramref name="console"/> (the command's console) and they hear how far it got every
    /// <see cref="StillPlanningEvery"/> while it runs (<see cref="Tick"/>).</summary>
    internal static Request BeginSearch(RoadRules rules, IReadOnlyList<Vector2> points, bool connect, bool force, Location? fromLocation,
        int? budget = null, Action<string>? console = null)
    {
        Admit();
        Busy = true;
        ForgetSearch();
        bool prepared = false;
        try
        {
            Request request = Ask(SearchRules(rules, budget), points, connect, null, force, fromLocation);
            request.Built = RoadRules.OfNetwork;
            // What the search reads is prepared here and sealed, as it is before a generation's workers start.
            RoadNetworkGenerator.PrepareAndSealForSearch();
            prepared = true;
            s_cancel = new System.Threading.CancellationTokenSource();
            s_planning = new Planning(request, console);
            Tell(PlanningStartedSaid(request.Budget));
            return request;
        }
        catch
        {
            if (prepared) EndSearch(tell: false);
            else Busy = false;
            throw;
        }
    }

    /// <summary>The search of a request from <see cref="BeginSearch"/>, on the thread that calls it, in the heights window a
    /// generation's workers search in (BiomeBlendedHeight.BeginHeights).</summary>
    internal static Plan SearchFor(Request request)
    {
        BiomeBlendedHeight.HeightsWindow heights = BiomeBlendedHeight.BeginHeights(request.World);
        try
        {
            return RoadNetworkGenerator.GenerationScratch.ForWorker(() =>
            {
                Plan plan = Search(request);
                // What adding it would hold the game for is worked out here too, as a player's road's is by its check.
                if (plan.Append != null)
                    RoadNetworkGenerator.SolveAhead(plan.Append, plan.Paths, plan.Crossings, plan.Version, request.Built, request.World);
                return plan;
            });
        }
        finally { BiomeBlendedHeight.EndHeights(heights); }
    }

    /// <summary>The search has handed back its result (main thread): the guard and the world's hold are let go, and the players
    /// told the planning ended (<paramref name="tell"/>; not as the world goes). True when it was asked to stop (road_mark cancel, a
    /// world going): its plan, if it finished one, is not built.</summary>
    internal static bool EndSearch(bool tell = true)
    {
        bool cancelled = s_cancel?.IsCancellationRequested == true;
        ForgetSearch();
        RoadNetworkGenerator.UnsealAfterSearch();
        Busy = false;
        s_cancel?.Dispose(); s_cancel = null;
        if (s_planning != null && tell) Tell(PlanningEndedSaid);
        s_planning = null;
        return cancelled;
    }

    // ---- A manual road's budget ----

    /// <summary>
    /// The record a manual road is searched with: <paramref name="rules"/> with its road search's budget the command's
    /// <paramref name="budget"/>, or <see cref="RoadRules.ManualPathfindingMaxIterations"/> where it names none; the staircases'
    /// allowances (<see cref="RoadRules.StairLegExpansions"/>, StairTotalExpansions, StairStall, and a way onto a landing's
    /// EntryTotalExpansions, EntryStall) scaled with it, by the share the budget is of the default. One budget raises both: the
    /// one home of what a command's budget changes. With no budget given, the staircases' allowances are as generation's.
    /// </summary>
    internal static RoadRules SearchRules(RoadRules rules, int? budget)
    {
        rules = rules.OfAManualRoad();
        int steps = budget ?? rules.ManualPathfindingMaxIterations;
        if (budget == null) return rules with { PathfindingMaxIterations = steps };
        int Scaled(int allowance) => (int)Math.Max(1L, Math.Min(int.MaxValue, (long)allowance * steps / rules.ManualPathfindingMaxIterations));
        return rules with
        {
            PathfindingMaxIterations = steps,
            StairLegExpansions = Scaled(rules.StairLegExpansions), StairTotalExpansions = Scaled(rules.StairTotalExpansions),
            StairStall = Scaled(rules.StairStall), EntryTotalExpansions = Scaled(rules.EntryTotalExpansions), EntryStall = Scaled(rules.EntryStall),
        };
    }

    /// <summary>What a refused manual road adds where the search that ended its refusal ran out of its budget, read from that
    /// search's own result where the refusal is said (<see cref="Search"/>): the road's search (RoadPathfinder.LastSearchRanOut,
    /// RoadNetworkGenerator.RoadCapture.RanOut), or, with <paramref name="stairs"/>, the staircase layout its lay ended on
    /// (RoadNetworkGenerator.RoadPlan.StairsOutOfBudget). A refusal for any other reason adds nothing.</summary>
    internal static string BudgetSaid(int budget, bool stairs) =>
        (stairs ? $"The staircase's search ran out of its allowance, which the budget of {Steps(budget)} search steps sets. "
            : $"The road's search ran out of its budget of {Steps(budget)} search steps. ")
        + $"Run the same command again with a bigger budget: add budget <steps> with more than {budget.ToString(System.Globalization.CultureInfo.InvariantCulture)}. "
        + "A bigger budget may take longer, with the world held meanwhile.";

    // ---- What the players are told while a manual road is planned ----

    /// <summary>Tells every player a line (ConsoleCommands.ShowToPlayers: one message to every peer, the host's own too); unset
    /// (the unit suite) nothing is sent. Sent only at a real event: the planning started, every <see cref="StillPlanningEvery"/>
    /// while it runs (the one cadence), and its end (<see cref="Tell"/>).</summary>
    internal static Action<string>? TellPlayers;

    /// <summary><see cref="TellPlayers"/>, a failure to send logged and never the search's: the guard and the hold are let go as ever.</summary>
    private static void Tell(string line)
    {
        try { TellPlayers?.Invoke(line); }
        catch (Exception e) when (!(e is OutOfMemoryException)) { ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogWarning($"Manual road: players could not be told \"{line}\": {e.Message}"); }
    }

    /// <summary>How often players and the command's console hear how far a manual road's planning got.</summary>
    internal static readonly TimeSpan StillPlanningEvery = TimeSpan.FromSeconds(30);

    /// <summary>The planning running now: its request (the budget, and its finder's steps so far), the command's console, and when
    /// it is next said how far it got (set at the first <see cref="Tick"/> after it began).</summary>
    private sealed class Planning
    {
        public readonly Request Request;
        public readonly Action<string>? Console;
        public double? Next;
        public Planning(Request request, Action<string>? console) { Request = request; Console = console; }
    }
    private static Planning? s_planning;

    /// <summary>What players are told as a manual road's planning starts.</summary>
    internal static string PlanningStartedSaid(int budget) =>
        $"A road is being planned (budget {Steps(budget)} search steps). The world holds still until it ends.";

    /// <summary>What players are told as a manual road's planning ends, whatever it found (its result is the command's console's).</summary>
    internal const string PlanningEndedSaid = "Road planning ended. The world goes on.";

    /// <summary>The "still planning" line: the road search's steps so far of its budget (the search running now: a connect tries
    /// one road after another, each on the whole budget).</summary>
    internal static string StillPlanningSaid(int steps, int budget) =>
        $"Still planning a road: {Steps(Math.Min(steps, budget))} / {Steps(budget)} search steps.";

    /// <summary>A count of search steps as the owner writes it: thousands apart by a space (18 400).</summary>
    internal static string Steps(int n) =>
        n.ToString("#,0", new System.Globalization.NumberFormatInfo { NumberGroupSeparator = " ", NumberGroupSizes = new[] { 3 } });

    private static readonly System.Diagnostics.Stopwatch s_clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Why a plan is not built when the world or the network changed after it was planned (<see cref="Commit"/>): a
    /// manual road's search runs beside the game, so this is said in full.</summary>
    internal const string NetworkMovedSaid = "the world or its road network changed while this road was planned (another road was added or the network replaced). Run the same command again to plan it on the network as it is now.";

    /// <summary>A manual road command waiting for paused background staged island(s) to finish stopping and draining before
    /// starting its search (<see cref="WaitForStaged"/>, stepped by <see cref="Tick()"/>); null when none waits.</summary>
    private sealed class StagedWait
    {
        public readonly Action Launch;
        public readonly Action<Exception> Abort;
        /// <summary>An undo waits, not a road.</summary>
        public readonly bool Undo;
        /// <summary>Players are in: the world is not held for it.</summary>
        public readonly bool PlayersIn;
        public bool Cancelled;
        public StagedWait(Action launch, Action<Exception> abort, bool undo, bool playersIn) { Launch = launch; Abort = abort; Undo = undo; PlayersIn = undo || playersIn; }
    }
    private static StagedWait? s_waitingForStaged;

    /// <summary>Whether a manual road command is waiting for paused background staged island(s) to stop before starting its search.</summary>
    internal static bool WaitingForStaged => s_waitingForStaged != null;

    /// <summary>Whether the world stands still for a manual road (RoadLifecycleManager.HoldsTheWorld): while it is searched, built or waits for that. An undo,
    /// or a player's own road, that waits only keeps others from starting (<see cref="Busy"/>): the islands it waits for are built with players in.</summary>
    internal static bool HoldsTheWorld => Busy && !s_holdsIslands && s_waitingForStaged is not { PlayersIn: true };

    private static bool s_holdsIslands;
    /// <summary>Keeps the background islands from starting (<see cref="Busy"/>), with the players in, until <see cref="LetIslandsGo"/>: what a road needs between their
    /// pause and its commit takes some frames.</summary>
    internal static void HoldIslands()
    {
        if (Busy) throw new RoadRefusalException(PlannerRefusalKind.ServerBusy, BusySaid);
        Busy = s_holdsIslands = true;
    }
    internal static void LetIslandsGo() { if (s_holdsIslands) Busy = s_holdsIslands = false; }

    /// <summary>What a manual road command or an undo is told while <see cref="Busy"/>.</summary>
    internal static string BusySaid => s_waitingForStaged is { Undo: true }
        ? "An undo is waiting for background road generation to pause. Wait for its result line, or road_mark cancel stops it."
        : s_holdsIslands ? "A player's road is being paid for. Try again in a moment." : SearchBusy;

    /// <summary>What road_mark cancel says, asked before <see cref="CancelSearch"/>.</summary>
    internal static string CancelSaid => s_waitingForStaged is { Undo: true } ? "Stopping the undo; its result line follows." : CancelAsked;

    /// <summary>Holds <see cref="Busy"/> while paused background staged island(s) finish stopping and draining: once
    /// <c>StagedIslands.ManualRoadRefusal == null</c>, <see cref="Tick()"/> releases the wait and runs <paramref name="launch"/>
    /// on the main thread; <see cref="CancelSearch"/> (road_mark cancel) or a non-pausable staged refusal calls
    /// <paramref name="abort"/>. Main thread.</summary>
    internal static void WaitForStaged(Action launch, Action<Exception> abort, bool undo = false, bool playersIn = false)
    {
        if (Busy) throw new InvalidOperationException(BusySaid);
        Busy = true;
        s_waitingForStaged = new StagedWait(launch, abort, undo, playersIn);
    }

    /// <summary>road_mark cancel: asks the running search (or a pending wait for paused staged island(s)) to stop (its search
    /// loops ask RoadLifecycleManager.ThrowIfCancellationRequested); false when none runs.</summary>
    internal static bool CancelSearch()
    {
        if (s_waitingForStaged is { } waiting)
        {
            waiting.Cancelled = true;
            return true;
        }
        if (s_cancel == null) return false;
        s_cancel.Cancel();
        return true;
    }

    /// <summary>Throws on a worker whose manual road search was asked to stop (RoadLifecycleManager.ThrowIfCancellationRequested).</summary>
    internal static void ThrowIfCancelled() => s_cancel?.Token.ThrowIfCancellationRequested();

    /// <summary>The game's runner (ManualRoadCommands.OffMainThread): the search on a worker, its result handed to
    /// <paramref name="done"/> on the main thread by <see cref="Tick"/>.</summary>
    internal static void RunOffMainThread(Func<Plan> search, Action<Plan?, Exception?> done)
    {
        if (s_search != null) throw new InvalidOperationException(SearchBusy);
        // TaskScheduler.Default: the search never needs a Unity continuation to end (as the generation's workers).
        var task = System.Threading.Tasks.Task.Factory.StartNew(search, System.Threading.CancellationToken.None,
            System.Threading.Tasks.TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default);
        s_search = (task, done);
    }

    /// <summary>Each frame (the plugin's Update, beside RoadLifecycleManager.Tick): a finished search's result said on the main
    /// thread; while it runs, how far it got, every <see cref="StillPlanningEvery"/>.</summary>
    internal static void Tick() => Tick(s_clock.Elapsed.TotalSeconds);

    /// <summary><see cref="Tick()"/> at <paramref name="now"/> (seconds on one clock).</summary>
    internal static void Tick(double now)
    {
        if (s_waitingForStaged is { } waiting)
        {
            if (waiting.Cancelled)
            {
                s_waitingForStaged = null;
                Busy = false;
                waiting.Abort(new OperationCanceledException());
                return;
            }
            StagedIslands.StepManualRoadPause();
            if (RoadNetworkGenerator.IsGenerating)
            {
                s_waitingForStaged = null;
                Busy = false;
                waiting.Abort(new InvalidOperationException("Road generation is busy."));
                return;
            }
            if (StagedIslands.ManualRoadNonPausableRefusal is string blocked)
            {
                s_waitingForStaged = null;
                Busy = false;
                waiting.Abort(StagedIslands.Stopped ? new OperationCanceledException() : new InvalidOperationException(blocked));
                return;
            }
            if (StagedIslands.ManualRoadRefusal != null) return;
            if (StagedIslands.TakeForgot()) return;
            s_waitingForStaged = null;
            Busy = false;
            waiting.Launch();
            return;
        }
        if (s_search is not { } running) return;
        if (!running.task.IsCompleted)
        {
            if (s_planning is not { } planning) return;
            double every = StillPlanningEvery.TotalSeconds;
            if (planning.Next is not double next) { planning.Next = now + every; return; }
            if (now < next) return;
            // One line per period gone, however late the frame (a period skipped is not said twice).
            planning.Next = next + every * Math.Floor((now - next) / every + 1);
            string said = StillPlanningSaid(planning.Request.StepsSoFar, planning.Request.Budget);
            planning.Console?.Invoke(said);
            Tell(said);
            return;
        }
        s_search = null;
        Exception? thrown = running.task.Exception?.GetBaseException() ?? (running.task.IsCanceled ? new OperationCanceledException() : null);
        running.done(thrown == null ? running.task.Result : null, thrown);
    }

    public sealed class Plan
    {
        internal int Epoch, Version;
        internal List<RoadSpatialGrid.PlannedPath> Paths = new();
        internal List<RoadCrossing> Crossings = new();
        /// <summary>The staircases the road's search bought, laid by the generator's own rule.</summary>
        internal List<RoadStairSpan> Stairs = new();
        /// <summary>Its append as planned (RoadNetworkGenerator.AppendOf), with the zones it writes: committed as it is, on
        /// the network it was planned on.</summary>
        internal RoadNetworkGenerator.ManualAppend? Append;
        public IReadOnlyList<RoadCrossing> NewCrossings => Crossings.AsReadOnly();
        public float Length => Paths.Sum(p => p.TotalLength);
        public bool AlreadyConnected { get; internal set; }
        public Vector2 Start { get; internal set; }
        /// <summary>After Commit: the zones explored before the network that this road was built through.</summary>
        public IReadOnlyList<Vector2s> ExploredZonesWritten { get; internal set; } = Array.Empty<Vector2s>();
        /// <summary>The zones players changed (<see cref="PlayerChanges"/>) that this road writes: those of the operator's own points, all
        /// where forced, and those beyond the zones asked about before the search (<see cref="AskOfTheRest"/>). Built only once confirmed (<see cref="ConfirmPlayerZones"/>).</summary>
        public IReadOnlyList<Vector2s> PlayerZones { get; internal set; } = Array.Empty<Vector2s>();
        /// <summary>The zones it writes beyond those asked about before the search (<see cref="Request.Asked"/>), over a bridge to other land and on from
        /// there, until <see cref="AskOfTheRest"/>.</summary>
        internal readonly HashSet<Vector2s> Unasked = new();
        /// <summary>Those of <see cref="Unasked"/> players changed are <see cref="PlayerZones"/> too: asked on the main thread as the road is confirmed
        /// (<see cref="ConfirmPlayerZones"/>), before its commit opens the explored ones to the network.</summary>
        internal void AskOfTheRest()
        {
            if (Unasked.Count == 0) return;
            PlayerZones = PlayerZones.Concat(PlayerChanges.Zones(Unasked, PlayerChanges.CompilerIsPlayers)).OrderBy(z => z.x).ThenBy(z => z.y).ToList();
            Unasked.Clear();
        }
        /// <summary>Planned with force: through whatever stands, no confirmation asked.</summary>
        public bool Forced { get; internal set; }
        /// <summary>Where it meets the network (road_connect), or its last mark.</summary>
        public Vector2 End { get; internal set; }
        /// <summary>road_connect from a location (<see cref="LocationAt"/>): the location it was planned from.</summary>
        internal Location? From { get; set; }
        /// <summary>road_connect: the roads its planning refused before this one (RoadNetworkGenerator.RoadCapture).</summary>
        internal IReadOnlyList<(string why, Vector2? at)> Refused { get; set; } = Array.Empty<(string, Vector2?)>();
    }

    /// <summary>A location road_connect was run inside (<see cref="LocationAt"/>): the network is joined from it, as the
    /// generator joins a location (RoadNetworkGenerator.JoinLocation).</summary>
    internal sealed class Location
    {
        public readonly string Name;
        public readonly Vector2 Centre;
        /// <summary>Its exterior radius, as generation's destinations carry it.</summary>
        public readonly float Radius;
        public Location(string name, Vector2 centre, float radius) { Name = name; Centre = centre; Radius = radius; }
        public override string ToString() => FormattableString.Invariant($"{Name} at ({Centre.x:F0}, {Centre.y:F0})");
    }

    /// <summary>How long a warning about zones players changed waits for the same command again.</summary>
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromMinutes(2);
    private static (string key, DateTime until)? s_confirm;

    /// <summary>
    /// Whether this road may be built into the zones players changed that it writes: none, forced, or the operator
    /// ran the same command (same actor, same operation, same zones) again within <see cref="ConfirmWindow"/> of the
    /// warning. A first run is remembered and answered false. Every road is asked here before its commit, a forced one too.
    /// </summary>
    public static bool ConfirmPlayerZones(string actor, string operation, Plan plan, DateTime now)
    {
        plan.AskOfTheRest();
        if (plan.Forced || plan.PlayerZones.Count == 0 || plan.AlreadyConnected) return true;
        return ConfirmAgain($"{actor}|{operation}|" + string.Join(";", plan.PlayerZones.Select(z => $"{z.x},{z.y}")), now);
    }

    /// <summary>The one confirm: true when <paramref name="key"/> (the same actor, operation and subject) was asked within
    /// <see cref="ConfirmWindow"/> before, and forgets it; else remembers it and answers false. Also asked by
    /// road_generate and road_regen_islands (<see cref="RoadLifecycleManager.BeginForOperator"/>).</summary>
    internal static bool ConfirmAgain(string key, DateTime now)
    {
        if (s_confirm is { } pending && pending.key == key && now <= pending.until) { s_confirm = null; return true; }
        s_confirm = (key, now + ConfirmWindow);
        return false;
    }

    /// <summary>Whether a command's words end in force (the last word): the one reading of it, for the manual roads and
    /// road_generate and road_regen_islands.</summary>
    internal static bool EndsInForce(IReadOnlyList<string> words) => words.Count > 0 && words[words.Count - 1] == "force";

    /// <summary>The road island at <paramref name="p"/>, as the manual roads read the islands (detected once per world), or
    /// null: what road_regen_islands's confirm is keyed on.</summary>
    internal static Island? IslandAt(RoadRules rules, Vector3 p) => Islands(rules).FirstOrDefault(i => i.ContainsPoint(p));

    /// <summary>The islands as the manual roads read them: a world is scanned once (<see cref="s_islands"/>), by a command, beside the game
    /// (<see cref="FindIslandsAhead"/>) or for the roads (<see cref="IslandsForRoads"/>), and what is found is the others' too. Any thread.</summary>
    internal static List<Island> Islands(RoadRules rules) =>
        Kept(WorldGenerator.instance, rules) ?? Keep(WorldGenerator.instance, rules, FoundAhead(WorldGenerator.instance, rules) ?? IslandDetector.DetectRoadIslands(rules));

    /// <summary>The world's islands as found, with the world and the scan they were found with (RoadRules.IslandScanToLand: a scan to the
    /// land finds the same islands, but a list is kept only for the scan that made it). Kept while the world stands, whatever becomes of
    /// its network (<see cref="ForgetIslands"/>). What the commands work out of an island is on these (<see cref="Island.Apart"/>).</summary>
    private static volatile Scan? s_islands;
    /// <summary>A world's islands as one scan finds them; made whole and not changed, for any thread reads it.</summary>
    private sealed record Scan(WorldGenerator? world, bool toLand, List<Island> found);
    private sealed record Scanning(System.Threading.Tasks.Task<List<Island>> task, WorldGenerator world, bool toLand);

    private static List<Island>? Kept(WorldGenerator? world, RoadRules rules) =>
        s_islands is { } kept && ReferenceEquals(kept.world, world) && kept.toLand == rules.IslandScanToLand ? kept.found : null;

    /// <summary><paramref name="found"/> kept as the world's islands where <paramref name="world"/> is still the game's.</summary>
    private static List<Island> Keep(WorldGenerator? world, RoadRules rules, List<Island> found)
    {
        if (!ReferenceEquals(world, WorldGenerator.instance)) return found;
        List<Island> apart = found.ConvertAll(i => i.Apart());
        s_islands = new Scan(world, rules.IslandScanToLand, apart);
        s_findingIslands = null;
        return apart;
    }

    /// <summary>The world goes: its islands with it. Main thread.</summary>
    internal static void ForgetIslands() { s_islands = null; s_findingIslands = null; }

    /// <summary>The islands being found beside the game (<see cref="FindIslandsAhead"/>), of which world and with which scan; null once
    /// they are kept.</summary>
    private static volatile Scanning? s_findingIslands;

    private static System.Threading.Tasks.Task<List<Island>>? Finding(WorldGenerator? world, RoadRules rules) =>
        s_findingIslands is { } finding && ReferenceEquals(finding.world, world) && finding.toLand == rules.IslandScanToLand ? finding.task : null;

    /// <summary>Find the world's islands beside the game, once per world, so that no command or survey stops a frame for them. Asked each
    /// frame a network stands (the plugin's Update). A scan still out when its world goes ends on its own, and is not read. Main thread.</summary>
    internal static void FindIslandsAhead(RoadRules rules)
    {
        if (WorldGenerator.instance is not { } world || ReferenceEquals(s_islands?.world, world) || ReferenceEquals(s_findingIslands?.world, world)) return;
        s_findingIslands = new Scanning(System.Threading.Tasks.Task.Factory.StartNew(() =>
        {
            System.Threading.Thread.CurrentThread.Priority = System.Threading.ThreadPriority.BelowNormal;
            return IslandDetector.DetectRoadIslands(world, rules);
        }, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default),
            world, rules.IslandScanToLand);
    }

#if ROADS_TESTS
    internal static bool FoundIslandsForTests => s_findingIslands is { } finding && finding.task.IsCompleted;
#endif

    /// <summary>The islands for the roads built on <paramref name="world"/> (a generation, a staged queue prepared again): those kept, or
    /// being found beside the game, waited for a frame at a time; else found in steps here, and kept. The roads get islands of their own
    /// (<see cref="Island.Apart"/>), so what they work out of them goes with them. Main thread.</summary>
    internal static IEnumerable<bool> IslandsForRoads(WorldGenerator world, RoadRules rules, RoadPreparation preparation, Action<List<Island>> complete)
    {
        bool Out() => !preparation.Draining && Kept(world, rules) == null && Finding(world, rules) is { IsCompleted: false };
        if (Out()) { preparation.BeginStage("Mapping island terrain"); yield return true; }
        while (Out()) { preparation.EndSlice(); yield return true; }
        List<Island>? found = Kept(world, rules) ?? (FoundAhead(world, rules) is List<Island> ahead ? Keep(world, rules, ahead) : null);
        if (found == null)
        {
            foreach (bool step in IslandDetector.DetectRoadIslandsSteps(world, rules, preparation, value => found = value)) yield return step;
            Keep(world, rules, found!);
        }
        complete(found!.ConvertAll(i => i.Apart()));
    }

    /// <summary>What <see cref="FindIslandsAhead"/> found with <paramref name="rules"/>' scan, waited for where it is still out; null
    /// where it was not asked, or failed.</summary>
    private static List<Island>? FoundAhead(WorldGenerator? world, RoadRules rules)
    {
        try { return Finding(world, rules)?.Result; }
        catch (AggregateException error)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"The islands could not be found beside the game, and are found now: {error.GetBaseException()}");
            return null;
        }
    }

    /// <summary>Whether <see cref="Islands"/> answers <paramref name="rules"/> at once: kept already, or found and waiting to be.</summary>
    internal static bool IslandsKnown(RoadRules rules) =>
        Kept(WorldGenerator.instance, rules) != null || Finding(WorldGenerator.instance, rules) is { IsCompleted: true };

    private static (string key, DateTime until)? s_locationConfirm;

    /// <summary>
    /// Whether road_connect may join the network from <paramref name="location"/>: the same actor ran it inside the same location
    /// within <see cref="ConfirmWindow"/> of the warning (<see cref="InsideLocationWarning"/>). A first run is remembered and
    /// answered false. Kept, not spent, while the window lasts: a run held back for the zones players changed
    /// (<see cref="ConfirmPlayerZones"/>) and run again is still from the location; forgotten once its road is built
    /// (<see cref="ForgetLocation"/>).
    /// </summary>
    internal static bool ConfirmLocation(string actor, Location location, DateTime now)
    {
        string key = FormattableString.Invariant($"{actor}|connect|{location.Name}|{location.Centre.x:F1},{location.Centre.y:F1}");
        bool again = s_locationConfirm is { } pending && pending.key == key && now <= pending.until;
        s_locationConfirm = (key, now + ConfirmWindow);
        return again;
    }

    internal static void ForgetLocation() => s_locationConfirm = null;

    /// <summary>What the operator is told the first time road_connect is run inside a location.</summary>
    internal static string InsideLocationWarning(Vector2 at, Location location) => FormattableString.Invariant(
        $"Not built yet: {at.x:F0}, {at.y:F0} is inside {location} or its road clearance. Run the same command again within {ConfirmWindow.TotalMinutes:F0} minutes to connect {location.Name} to the network from its landing or approach, as the generator would.");

    /// <summary>
    /// The location whose footprint or road clearance (RoadLocationProtection) holds <paramref name="point"/>, as generation's
    /// destinations carry it (its location's name and exterior radius); null where none does. A point in a footprint
    /// that is no location a road may lead to is refused: a location the game leaves for a player to find
    /// (PlacedLocations.PlayerDecides), one whose landing is not known (PlacedLocations.NotPlacedWhy), or a footprint the one
    /// resolver (LocationPrefabLevelling.LocationAt) finds no single location at (where two stand there, the refusal says
    /// so: LocationPrefabLevelling.TwoLocations). The location is carried by its footprint's
    /// centre from here on (its identity, RoadLocationProtection.Footprint.Is).
    /// </summary>
    internal static Location? LocationAt(Vector2 point, RoadRules rules)
    {
        float clearance = RoadLocationProtection.Clearance(RoadConstants.RoadWidth);
        if (!RoadLocationProtection.BlocksSegment(point, point, clearance, default)) return null;
        string outside = $"Waypoint {point} is inside a protected POI or its road clearance. Mark a point outside its edge.";
        if (!RoadLocationProtection.NearestFootprint(point, clearance, out RoadLocationProtection.Footprint footprint))
            throw new ArgumentException(outside);
        if (!LocationPrefabLevelling.LocationAt(footprint.Centre, out ZoneSystem.LocationInstance instance, out string? two))
            throw new ArgumentException(two == null ? outside : FormattableString.Invariant(
                $"Waypoint {point} is inside the location at {footprint.Centre.x:F1}, {footprint.Centre.y:F1}, where {two}: no road leads to it. Mark a point outside its edge."));
        if (instance.m_location?.m_prefab == null) throw new ArgumentException(outside);
        var zoneLocation = instance.m_location;
        var location = new Location(zoneLocation.m_prefab.name, footprint.Centre, zoneLocation.m_exteriorRadius);
        if (PlacedLocations.PlayerDecides(location.Name, zoneLocation.m_unique, zoneLocation.m_iconPlaced, zoneLocation.m_iconAlways, rules))
            throw new ArgumentException($"{location} is a location the game leaves for players to find: no road leads to it. Mark a point outside its edge.");
        if (PlacedLocations.NotPlacedWhy(location.Centre) is string why)
            throw new ArgumentException($"{location} is given no road: its landing is not known ({why}). Mark a point outside its edge.");
        return location;
    }

    /// <summary>
    /// Whether the island at <paramref name="at"/> has no road network yet: none in memory, or none of the network's roads
    /// (RoadNetworkGenerator.AnyJoinTarget, what road_connect joins) on that island (<see cref="IslandAt"/>). False off any island
    /// (the command refuses that with its own reason). The one home of the no-network check every manual command asks
    /// before any search (<see cref="NoNetworkSaid"/>).
    /// </summary>
    internal static bool NoNetworkOn(RoadRules rules, Vector2 at)
    {
        if (!RoadLifecycleManager.HasNetwork || RoadSpatialGrid.StoredPointRecords == 0) return true;
        Island? island = IslandAt(rules, new Vector3(at.x, 0f, at.y));
        return island != null && !RoadNetworkGenerator.AnyJoinTarget(p => island.ContainsPoint(p.x, p.y));
    }

    /// <summary>What every manual command says where <see cref="NoNetworkOn"/>: road_connect (<paramref name="connect"/>) has
    /// nothing to join there and is refused; road_path and road_mark build go on, their road starting the island's network.</summary>
    internal static string NoNetworkSaid(bool connect) => connect
        ? "No road network on this island yet, so road_connect has nothing here to join. road_path or road_mark build makes a road that starts one; road_regen_islands generates the island's roads."
        : "No road network on this island yet: this road starts one. road_regen_islands generates the island's roads instead.";

    /// <summary>What the operator is told as a manual road's search starts (<paramref name="connect"/>: road_connect from its point;
    /// else road_path and road_mark build through their marks).</summary>
    internal static string SearchStarting(IReadOnlyList<Vector2> points, bool connect) => (connect
        ? FormattableString.Invariant($"Trying to build a road from {points[0].x:F0}, {points[0].y:F0} to the network.")
        : $"Searching for a road through {points.Count} mark(s).")
        + " This may take some time; the game goes on, but the world holds still until the search ends. road_mark cancel stops it.";

    /// <summary>road_connect's one line where no road was planned: the main reason and where, with how many roads were
    /// tried and why each was refused (RoadNetworkGenerator.RoadCapture), and where any was refused for writing into zones
    /// players changed (<paramref name="protectedZones"/>, RoadNetworkGenerator.RoadCapture.Protected), those zones and how
    /// to build into them (<see cref="ProtectedZonesSaid"/>).</summary>
    /// <paramref name="ranOut"/> and <paramref name="budget"/>: the refusals (by index) whose search ran out of that budget
    /// (RoadNetworkGenerator.RoadCapture.RanOut); where the main reason said is one of them, <see cref="BudgetSaid"/> follows.</summary>
    internal static string ConnectRefusal(Vector2 from, IReadOnlyList<(string why, Vector2? at)> refused,
        IReadOnlyCollection<Vector2s>? protectedZones = null, IReadOnlyCollection<int>? ranOut = null, int budget = 0)
    {
        string Said(string why) => why.StartsWith("refused: ", StringComparison.Ordinal) ? why.Substring("refused: ".Length) : why;
        var text = FormattableString.Invariant($"no road could be planned from {from.x:F0}, {from.y:F0} to the network");
        if (refused.Count == 0) return text + " within the routing limits. Nothing added.";
        var reasons = refused.Select((r, i) => (r.why, r.at, i)).GroupBy(r => Said(r.why)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var main = reasons[0];
        text += ": " + main.Key;
        if (main.Select(r => r.at).FirstOrDefault(a => a.HasValue) is Vector2 where) text += FormattableString.Invariant($" at ({where.x:F0}, {where.y:F0})");
        if (refused.Count > 1)
            text += $". Tried {refused.Count} roads: " + string.Join(", ", reasons.Select(g => g.Count() > 1 ? $"{g.Key} ({g.Count()})" : g.Key));
        text += ".";
        if (protectedZones != null && protectedZones.Count > 0) text += " " + ProtectedZonesSaid(protectedZones);
        text += " Nothing added.";
        if (ranOut != null && main.Any(r => ranOut.Contains(r.i))) text += " " + BudgetSaid(budget, stairs: false);
        return text;
    }

    /// <summary>What the operator is told of a road refused for writing into zones players changed
    /// (RoadNetworkGenerator.ProtectedZoneRefusal, its zones RoadNetworkGenerator.Refusal.Zones): the zones, and how to build
    /// into them. A marked road and road_connect alike.</summary>
    internal static string ProtectedZonesSaid(IEnumerable<Vector2s> zones) =>
        "The road would reach zone(s) players changed (buildings or terrain edits): " +
        string.Join(", ", zones.OrderBy(z => z.x).ThenBy(z => z.y).Select(z => $"({z.x}, {z.y})")) +
        ". Mark a point in a zone to build into it, or add force.";

    /// <summary>
    /// Whether a manual road command's exception is one of its refusals, said in one line: the plain InvalidOperationException
    /// or ArgumentException the mod throws on purpose. Anything else, or one the runtime threw (a collection changed under
    /// an enumeration), is a defect, logged with its stack. One never thrown is the mod's own, handed to a command that waited.
    /// </summary>
    internal static bool IsRefusal(Exception ex) =>
        (ex.GetType() == typeof(InvalidOperationException) || ex.GetType() == typeof(ArgumentException))
        && (ex.StackTrace == null || ex.TargetSite?.DeclaringType?.Namespace is string space && (space == "ProceduralRoads" || space.StartsWith("ProceduralRoads.", StringComparison.Ordinal)));

    /// <summary>What the operator is told to confirm a command held back.</summary>
    internal static string RepeatHint(string does = "build it") =>
        $" Run the same command again within {ConfirmWindow.TotalMinutes:F0} minutes to {does}, or add force.";

    /// <summary>What the operator is told about the zones players changed that a road writes.</summary>
    public static string PlayerZonesWarning(IReadOnlyList<Vector2s> zones, bool built) =>
        (built ? $"Warning: this road was built through {zones.Count} zone(s) players changed (buildings or terrain edits), "
               : $"Not built yet: the road goes through {zones.Count} zone(s) players changed (buildings or terrain edits). ")
        + (built ? "over whatever stood on its line. " : "The road would be built there in full, over whatever stands on its line. ")
        + "Zones: " + string.Join(", ", zones.Select(z => $"({z.x}, {z.y})")) + "."
        + (built ? "" : RepeatHint());

    /// <summary>
    /// Every zone a manual road writes, read off the append it commits (<see cref="RoadNetworkGenerator.AppendOf"/>): each
    /// zone the levelling of its points, junction fills, stair start pads and the ground under its decks reaches (as
    /// RoadSpatialGrid.GetRoadPointsInZone gathers points for a zone), each zone its cuts and the other roads' points it
    /// raises reach, and each zone its new staircases and bridges put pieces in.
    /// </summary>
    internal static HashSet<Vector2s> ZonesReached(IReadOnlyList<RoadSpatialGrid.PlannedPath> paths, List<RoadCrossing> crossings,
        RoadRules rules, IReadOnlyList<RoadStairSpan>? stairs = null) =>
        ZonesReached(RoadNetworkGenerator.AppendOf(paths, crossings, stairs ?? Array.Empty<RoadStairSpan>(), rules), crossings, rules);

    internal static HashSet<Vector2s> ZonesReached(RoadNetworkGenerator.ManualAppend append, IEnumerable<RoadCrossing> crossings, RoadRules rules)
    {
        if (append.Zones != null) return append.Zones;
        var zones = new HashSet<Vector2s>();
        void Reach(Vector2 p, float width) => ReachedBy(p, width, zones);
        // A cut-only point as far as its cut and batter reach (RoadTerrainModifier.CutReach).
        void ReachBy(Vector2 p, float reach) => NetworkCutoff.ZonesOver(p - new Vector2(reach, reach), p + new Vector2(reach, reach), zones);
        StructureZones(append.Runs.Select(r => r.run), crossings, rules, zones);
        foreach (RoadSpatialGrid.PlannedPath path in append.WithFills.Concat(append.IntoLocation))
            for (int i = 0; i < path.Points.Count; i++)
                Reach(path.Points[i], path.WidthAt(i));
        foreach (Vector3 cut in append.StairCuts) ReachBy(new Vector2(cut.x, cut.z), RoadTerrainModifier.StairCutReach + RoadTerrainModifier.CutGatherPad);
        foreach (Vector3 cut in append.Ground.Cuts) Reach(new Vector2(cut.x, cut.z), RoadNetworkGenerator.CrossingGround.CutWidth);
        foreach (var (at, _) in append.Ground.Raised) Reach(at.p, at.w);
        // Read once: the plan's guard and the commit's admission ask the same append.
        append.Zones = zones;
        return zones;
    }

    /// <summary>The zones <paramref name="runs"/> and the bridges of <paramref name="crossings"/> reach, into
    /// <paramref name="zones"/>: their pieces' bodies (StructurePlans.ZonesOf, as they are held back by) and a staircase's walking
    /// boxes by their boxes. A manual road's structures (<see cref="ZonesReached"/>) and an island staged generation publishes
    /// (RoadNetworkGenerator.PublishStagedIsland, its append's committed scope) alike.</summary>
    internal static void StructureZones(IEnumerable<StairRun> runs, IEnumerable<RoadCrossing> crossings, RoadRules rules, HashSet<Vector2s> zones)
    {
        StairZones(runs, zones);
        var world = WorldGenerator.instance;
        if (world != null)
            foreach (RoadCrossing crossing in BridgeLayout.DistinctSites(crossings.ToList()))
                zones.UnionWith(StructurePlans.ZonesOf(BridgeStructures.PiecesOf(crossing, world, world.GetSeed(), rules), debris: true));
    }

    /// <summary>The zones <paramref name="runs"/> reach, into <paramref name="zones"/>: their pieces' bodies and their walking
    /// boxes by their boxes.</summary>
    internal static void StairZones(IEnumerable<StairRun> runs, HashSet<Vector2s> zones)
    {
        foreach (StairRun run in runs)
        {
            zones.UnionWith(StructurePlans.ZonesOf(run.Pieces, debris: true));
            foreach (StairClearance box in run.Clearances)
            {
                Vector2 c = new(box.Centre.x, box.Centre.z), right = StairLayout.Right(box.YawDegrees), forward = StairLayout.Forward(box.YawDegrees);
                Vector2 half = new(FloatBits.Abs(right.x) * box.Half.x + FloatBits.Abs(forward.x) * box.Half.z, FloatBits.Abs(right.y) * box.Half.x + FloatBits.Abs(forward.y) * box.Half.z);
                NetworkCutoff.ZonesOver(c - half, c + half, zones);
            }
        }
    }

    /// <summary>The zones a road point stored <paramref name="width"/> wide writes, into <paramref name="zones"/>: as far as a zone
    /// gathers it (RoadSpatialGrid.ZoneReach, the writer's reach). For <see cref="ZonesReached"/> and the generator's re-routes
    /// round a protected zone alike.</summary>
    internal static void ReachedBy(Vector2 p, float width, ISet<Vector2s> zones)
    {
        float reach = RoadSpatialGrid.ZoneReach(width);
        NetworkCutoff.ZonesOver(p - new Vector2(reach, reach), p + new Vector2(reach, reach), zones);
    }

    /// <summary>What the operator is told when a manual road is built through zones explored before the network.</summary>
    public static string ExploredZonesWarning(IReadOnlyList<Vector2s> zones) =>
        NetworkCutoff.AdmissionWarning("this road crosses", zones);

    /// <summary>
    /// Plan a manual road. It goes round every zone players changed (<see cref="PlayerChanges"/>), keeping its
    /// levelling out of them, except the zones of its own points (road_connect's position, the marks): the operator
    /// asked for those, and they are built through once confirmed (<see cref="Plan.PlayerZones"/>).
    /// <paramref name="force"/>: through whatever stands, as asked. road_connect is the generator's join
    /// (RoadNetworkGenerator.JoinTo), with every search again it makes; from <paramref name="fromLocation"/>, the location the
    /// point is in (<see cref="LocationAt"/>), as the generator joins that location.
    /// </summary>
    public static Plan Prepare(RoadRules rules, IReadOnlyList<Vector2> points, bool connect,
        IReadOnlyList<Island>? knownIslands = null, bool force = false) => Prepare(rules, points, connect, knownIslands, force, null);

    internal static Plan Prepare(RoadRules rules, IReadOnlyList<Vector2> points, bool connect,
        IReadOnlyList<Island>? knownIslands, bool force, Location? fromLocation)
    {
        Admit();
        Busy = true;
        ForgetSearch();
        // Planned in the same heights window and memo as a generation's workers (BiomeBlendedHeight.BeginHeights, the one owner
        // of the natural ground heights a thread read): a rendered-ground read takes its triangle's vertices, and a vertex
        // neighbouring reads share is read from the world once, not again each time (no generation runs meanwhile: Busy).
        WorldGenerator? world = WorldGenerator.instance;
        BiomeBlendedHeight.HeightsWindow? heights = world != null ? BiomeBlendedHeight.BeginHeights(world) : null;
        try { return PrepareCore(rules, points, connect, knownIslands, force, fromLocation); }
        finally { ForgetSearch(); BiomeBlendedHeight.EndHeights(heights); Busy = false; }
    }

    /// <summary>
    /// A network a released build saved (format 1) takes no additions: saving
    /// one would rewrite it in a format that build cannot read, and that build
    /// would then throw the network away and generate another over the world.
    /// Nor does a saved network this build could not read (the road would be
    /// saved over it), one a failed generation left out of memory, or one with a saved record this build could not read.
    /// </summary>
    internal static void RefuseOnReleasedNetwork()
    {
        if (NoChanges is string why) throw new InvalidOperationException(why);
    }

    /// <summary>Why the network takes no road, nor the undo of one (<see cref="RefuseOnReleasedNetwork"/>), or null.</summary>
    internal static string? NoChanges
    {
        get
        {
            // Only the peer that holds the network adds to it: a client's received network is the server's to change.
            if (!RoadLifecycleManager.HoldsTheNetwork) return RoadLifecycleManager.NotTheServer;
            if (RoadNetworkPersistence.LastLoadUnreadable)
                return "This world's saved road network could not be read, so its roads can't be changed. " +
                    "Use a build that reads it, or road_generate to replace it on purpose.";
            if (!RoadNetworkPersistence.AllowsNetworkChanges)
                return RoadNetworkPersistence.OlderVersionNetworkText;
            // A record kept unread (RoadNetworkPersistence.ReadOrKeep) is written back as it was: what a road added to it would be lost, and what an
            // undo took out of it come back.
            string kept = string.Join(", ", RoadNetworkPersistence.KeptRecords);
            if (kept.Length > 0)
                return $"This world's saved {kept} could not be read, so roads can't be changed this session.";
            // A generation that failed or was stopped left none in memory: the road would be saved over the world's network.
            if (!RoadLifecycleManager.HasNetwork && RoadNetworkPersistence.SavedNetworkExists)
                return "This world's saved road network is not loaded (a road generation failed or was " +
                    "stopped), so its roads can't be changed. It loads again on the next spawn or world load, or road_generate replaces it.";
            return null;
        }
    }

    private static Plan PrepareCore(RoadRules rules, IReadOnlyList<Vector2> points, bool connect, IReadOnlyList<Island>? knownIslands, bool force, Location? fromLocation) =>
        Search(Ask(SearchRules(rules, null), points, connect, knownIslands, force, fromLocation));

    /// <summary>A manual road's search as asked (<see cref="Ask"/>): its inputs read from game objects (the save's state, ZDOs, the
    /// islands) on the main thread before the search, so the search (<see cref="Search"/>) reads only the world generator and the network.</summary>
    internal sealed class Request
    {
        /// <summary>The record it is searched with (<see cref="SearchRules"/>: its budget in it).</summary>
        internal RoadRules Rules = null!;
        /// <summary>The network's own record, which the road is built with.</summary>
        internal RoadRules Built = null!;
        /// <summary>Its road search's budget, in search steps (<see cref="RoadRules.PathfindingMaxIterations"/> of <see cref="Rules"/>).</summary>
        internal int Budget => Rules.PathfindingMaxIterations;
        /// <summary>Its road search, once it began (on its worker); read on the main thread for how far it got.</summary>
        internal volatile RoadPathfinder? Finder;
        /// <summary>The steps its road search has taken so far (RoadPathfinder.StepsSoFar), any thread.</summary>
        internal int StepsSoFar => Finder?.StepsSoFar ?? 0;
        internal IReadOnlyList<Vector2> Points = null!;
        internal bool Connect, Force;
        internal Location? FromLocation;
        internal WorldGenerator World = null!;
        internal Island Island = null!;
        /// <summary>The zones players changed (PlayerChanges.Zones), and of them the ones the search goes round.</summary>
        internal HashSet<Vector2s> Changed = null!, Avoided = null!;
        /// <summary>The zones asked about: the island's box and a bridge's length round it, lowest and highest (<see cref="InReach"/>).</summary>
        internal (Vector2s low, Vector2s high) Asked;
        internal bool WasAsked(Vector2s zone) => zone.x >= Asked.low.x && zone.y >= Asked.low.y && zone.x <= Asked.high.x && zone.y <= Asked.high.y;
        /// <summary>The plan as asked: the world and network version it is planned on, its ends.</summary>
        internal Plan Plan = null!;
    }

    /// <summary>The world generator, once the world and its locations are loaded; refused before then.</summary>
    private static WorldGenerator LoadedWorld()
    {
        var world = WorldGenerator.instance;
        if (world == null || !RoadNetworkGenerator.IsLocationsReady)
            throw new InvalidOperationException("Wait for the world and its locations to finish loading.");
        return world;
    }

    /// <summary>
    /// The one home of a waypoint's own refusals (inside a protected POI or its road clearance, under water): read by every
    /// manual road before its search (<see cref="Ask"/>) and by road_mark add as the mark is made (<see cref="RefuseMark"/>),
    /// so a bad mark is refused where it is made, not at road_mark build. A road from a location
    /// (<paramref name="fromLocation"/>) has its point in that location (LocationAt): it leaves from it, as the generator's does.
    /// </summary>
    private static void RefuseWaypoint(WorldGenerator world, Vector2 point, bool fromLocation)
    {
        if (!fromLocation && RoadLocationProtection.BlocksSegment(point, point, RoadLocationProtection.Clearance(RoadConstants.RoadWidth), default))
            throw new ArgumentException($"Waypoint {point} is inside a protected POI or its road clearance. Mark a point outside its edge.");
        if (!RoadWater.OnLand(world, point))
            throw new ArgumentException($"Waypoint {point} is under water; mark usable ground instead.");
    }

    /// <summary>road_mark add's refusals of its point (<see cref="RefuseWaypoint"/>), as the mark is made.</summary>
    internal static void RefuseMark(Vector2 point) => RefuseWaypoint(LoadedWorld(), point, fromLocation: false);

    /// <summary>Checks every refusal that does not need the stores idle (released network, world/locations ready, waypoints on
    /// land and outside POIs, same island, not on a waiting/building staged island) before pausing background staged generation.
    /// Shares <see cref="ValidateInputs"/> with <see cref="Ask"/>.</summary>
    internal static void ValidateBeforeYield(RoadRules rules, IReadOnlyList<Vector2> points, bool connect, Location? fromLocation)
    {
        if (RoadLifecycleManager.LoadingNetwork) throw new InvalidOperationException(RoadLifecycleManager.StillLoading);
        if (Busy || RoadNetworkGenerator.IsGenerating) throw new InvalidOperationException("Road generation is busy.");
        if (StagedIslands.ManualRoadNonPausableRefusal is string blocked) throw new InvalidOperationException(blocked);
        ValidateInputs(rules, points, connect, null, fromLocation);
    }

    private static (WorldGenerator world, Island island) ValidateInputs(RoadRules rules, IReadOnlyList<Vector2> points, bool connect,
        IReadOnlyList<Island>? knownIslands, Location? fromLocation)
    {
        RefuseOnReleasedNetwork();
        var world = LoadedWorld();
        if (connect)
        {
            if (points.Count != 1 || !RoadConstants.InWorld(points[0])) throw new ArgumentException("Connect needs one valid X,Z position.");
            if (!RoadLifecycleManager.HasNetwork || RoadSpatialGrid.StoredPointRecords == 0)
                throw new InvalidOperationException(NoNetworkSaid(connect: true));
        }
        else ManualRoadDraft.Validate(points);
        foreach (var point in points) RefuseWaypoint(world, point, fromLocation != null);
        var groups = knownIslands ?? Islands(rules);
        var island = groups.FirstOrDefault(i => i.ContainsPoint(points[0].x, points[0].y));
        if (island == null) throw new InvalidOperationException("No road island was detected at the first waypoint.");
        bool OnIsland(Vector2 p) => island.ContainsPoint(p.x, p.y);
        if (points.Any(p => !OnIsland(p))) throw new ArgumentException("All waypoints must be on the same island.");
        if (StagedIslands.ManualRoadRefusalOn(points[0]) is string waiting) throw new InvalidOperationException(waiting);
        return (world, island);
    }

    /// <summary>A manual road's refusals before its search and the inputs the search reads from the game (main thread).</summary>
    private static Request Ask(RoadRules rules, IReadOnlyList<Vector2> points, bool connect, IReadOnlyList<Island>? knownIslands, bool force, Location? fromLocation)
    {
        var (world, island) = ValidateInputs(rules, points, connect, knownIslands, fromLocation);
        var plan = new Plan { Epoch = worldEpoch, Version = RoadSpatialGrid.RoadNetworkVersion, Start = points[0], Forced = force,
            End = points[points.Count - 1], From = fromLocation };
        // Where the network left a zone as it is, a terrain compiler there is a player's; elsewhere it is the roads'.
        var (low, high) = InReach(island);
        var there = new List<Vector2s>();
        for (int x = low.x; x <= high.x; x++) for (int y = low.y; y <= high.y; y++) there.Add(new Vector2s((short)x, (short)y));
        HashSet<Vector2s> changed = PlayerChanges.Zones(there, PlayerChanges.CompilerIsPlayers);
        var asked = new HashSet<Vector2s>(points.Select(p => ZoneSystem.GetZone(new Vector3(p.x, 0f, p.y))));
        asked.IntersectWith(changed);
        var avoided = new HashSet<Vector2s>(changed);
        avoided.ExceptWith(asked);
        if (force) avoided.Clear();
        return new Request { Rules = rules, Points = points, Connect = connect, Force = force, FromLocation = fromLocation, World = world,
            Island = island, Changed = changed, Avoided = avoided, Asked = (low, high), Plan = plan };
    }

    /// <summary>The zones a road between points of an island can come to: the island's box, a bridge's length over its shore, and the ground
    /// a road there changes.</summary>
    private static (Vector2s low, Vector2s high) InReach(Island island)
    {
        float round = RoadConstants.MaxBridgeSpan + RoadSpatialGrid.ZoneReach(RoadConstants.RoadWidth) + RoadConstants.ZoneSize;
        return (ZoneSystem.GetZone(new Vector3(island.Min.x - round, 0f, island.Min.y - round)), ZoneSystem.GetZone(new Vector3(island.Max.x + round, 0f, island.Max.y + round)));
    }

    /// <summary>A manual road's search, planning and check, from its <see cref="Request"/> alone. One from a point that joins a road a little before its
    /// loose end goes on from that end instead, where that is no longer than the road and the stub it leaves (RoadSpatialGrid.StubPast).</summary>
    private static Plan Search(Request request)
    {
        Plan plan = SearchOnce(request);
        if (!request.Connect || request.FromLocation != null || plan.AlreadyConnected) return plan;
        float stub = RoadSpatialGrid.StubPast(plan.End, out Vector2 end);
        if (stub <= 0f) return plan;
        var on = new Request
        {
            Rules = request.Rules, Built = request.Built, Points = new[] { request.Points[0], end }, Force = request.Force, World = request.World, Island = request.Island,
            Changed = request.Changed, Avoided = request.Avoided, Asked = request.Asked,
            Plan = new Plan { Epoch = plan.Epoch, Version = plan.Version, Start = plan.Start, Forced = plan.Forced, End = end, Refused = plan.Refused },
        };
        try { return SearchOnce(on) is var fromEnd && fromEnd.Length <= plan.Length + stub ? fromEnd : plan; }
        catch (InvalidOperationException ex) when (IsRefusal(ex)) { return plan; }
    }

    /// <summary>One road as asked, planned as the generator's and checked.</summary>
    private static Plan SearchOnce(Request request)
    {
        var (rules, points, connect, force, fromLocation, world, island, plan) =
            (request.Rules, request.Points, request.Connect, request.Force, request.FromLocation, request.World, request.Island, request.Plan);
        float width = RoadConstants.RoadWidth;
        bool OnIsland(Vector2 p) => island.ContainsPoint(p.x, p.y);
        using IDisposable avoiding = NetworkCutoff.AvoidWhilePlanning(request.Avoided, RoadSpatialGrid.ZoneReach(width));
        // The generator's search, as it searches for one road: it may buy stair steps and Mistlands viaducts; only where
        // the route comes from (the marks, or the network to connect to) is the operator's.
        // Searched on the manual budget, its record's (SearchRules: the command's budget, or RoadRules.ManualPathfindingMaxIterations).
        var finder = RoadNetworkGenerator.NewFinder(world, RoadLocationProtection.Clearance(width), rules);
        request.Finder = finder;
        List<RoadStairSpan> stairs;
        // What it writes, as the one list of refusals read it (RoadNetworkGenerator.RoadRefusal): what it stores.
        RoadNetworkGenerator.WrittenRoad written;
        if (connect)
        {
            var targets = RoadNetworkGenerator.JoinTargets(OnIsland);
            if (targets.Count == 0) throw new InvalidOperationException(NoNetworkSaid(connect: true));
            // Sample hints bound heuristic cost. The success predicate checks ALL
            // actual road points and filters them by island, not just the hints.
            int stride = Math.Max(1, targets.Count / 128);
            var hints = targets.Where((_, i) => i % stride == 0).Take(129).ToList();
            // The generator's join, as it joins a location to the network: from a location its ground and exterior radius, else the
            // point as a location of none, served only where it walks onto the network (the join's own test for a point).
            Vector2 from = fromLocation == null ? points[0] : RoadEndpoint.FindGround(world, fromLocation.Centre, fromLocation.Radius);
            Vector2 centre = fromLocation?.Centre ?? points[0];
            float radius = fromLocation?.Radius ?? 0f;
            Func<bool>? served = fromLocation == null ? null
                : () => RoadNetworkGenerator.Reached(new Vector3(centre.x, 0f, centre.y), radius, rules, fromLocation.Name);
            var capture = new RoadNetworkGenerator.RoadCapture();
            bool joined;
            using (RoadNetworkGenerator.PlanningWith(finder, capture))
                joined = RoadNetworkGenerator.JoinTo(finder, from, hints, fromLocation?.Name ?? "road_connect", new Vector3(centre.x, 0f, centre.y),
                    radius, OnIsland, served, null, rules);
            if (joined && capture.Road == null) { plan.AlreadyConnected = true; return plan; }
            if (!joined || capture.Road is not RoadNetworkGenerator.PlannedRoad road)
                throw new InvalidOperationException(ConnectRefusal(from, capture.Refusals, capture.Protected, capture.RanOut, request.Budget));
            plan.Refused = capture.Refusals;
            plan.End = road.EndCenter;
            // Judged by generation's final check as it planned it (the one list, the zones it goes round included).
            written = road.Written!;
            written.Footprint.WaysIn = road.WaysIn;
            stairs = road.Stairs;
        }
        else
        {
            var path = new List<Vector2>();
            var boughtSteps = new List<(Vector2 from, Vector2 to)>();
            var boughtJumps = new List<(Vector2 from, Vector2 to)>();
            var boughtGrounds = new List<RoadPathfinder.SearchGround>();
            // A marked road ends at its marks: each leg's search stops at its mark (RoadPathfinder.StopsAtItsGoal).
            finder.StopsAtItsGoal = true;
            for (int i = 1; i < points.Count; i++)
            {
                var leg = finder.FindPath(points[i - 1], points[i]);
                if (leg == null || leg.Count < 2)
                    throw new InvalidOperationException($"Leg {i} ({points[i - 1]} → {points[i]}) has no usable route within the routing limits. Nothing added."
                        + (finder.LastSearchRanOut ? " " + BudgetSaid(request.Budget, stairs: false) : ""));
                boughtSteps.AddRange(finder.LastStairSteps); boughtJumps.AddRange(finder.LastViaductJumps); boughtGrounds.AddRange(finder.LastViaductGrounds);
                if (path.Count > 0) leg.RemoveAt(0);
                path.AddRange(leg);
            }
            // One road through every leg: the steps and jumps each leg's search bought, as one search would have, each jump with
            // the ground its leg bought it on (a moved viaduct is asked on its own leg's, RoadPathfinder.MovedViaductAllowed).
            finder.LastStairSteps.Clear(); finder.LastStairSteps.AddRange(boughtSteps);
            finder.LastViaductJumps.Clear(); finder.LastViaductJumps.AddRange(boughtJumps);
            finder.LastViaductGrounds.Clear(); finder.LastViaductGrounds.AddRange(boughtGrounds);
            // The generator's one entry for a searched road (PlanSearchedPath + RoadRefusal + WithStairsAdded),
            // shared with PlayerRoadVerifier.PlanPathOn.
            var (planned, refusedHere, checkedWrite) = RoadNetworkGenerator.PlanAndCheckSearchedPath(finder, path, width, rules, points);
            switch (planned.Stop)
            {
                case RoadNetworkGenerator.PlanStop.Staircase:
                    throw new InvalidOperationException("A staircase the road needs could not be laid. Move a mark. Nothing added."
                        + (planned.StairsOutOfBudget ? " " + BudgetSaid(request.Budget, stairs: true) : ""));
                case RoadNetworkGenerator.PlanStop.Preparation:
                    throw new InvalidOperationException("A location near the road was not prepared for roads; try again once the world has loaded. Nothing added.");
                case RoadNetworkGenerator.PlanStop.NothingBetween:
                    throw new InvalidOperationException("There is no road to lay between the marks. Nothing added.");
            }
            _ = planned.Plans
                ?? throw new InvalidOperationException($"The complete road cannot be built ({RoadSpatialGrid.LastRefusal ?? "grade, turn-space, water or POI limits"})"
                    + (RoadSpatialGrid.SaidAt is Vector2 refusedAt ? FormattableString.Invariant($" at ({refusedAt.x:F0}, {refusedAt.y:F0})") : "")
                    + ". Nothing added.");
            stairs = planned.Stairs;
            if (refusedHere is RoadNetworkGenerator.Refusal refused)
            {
                if (refused.Zones.Count > 0)
                    throw new InvalidOperationException(ProtectedZonesSaid(refused.Zones) + " Nothing added.");
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"The road cannot be built: {refused.Said} at ({refused.At.x:F0}, {refused.At.y:F0}). Move a mark. Nothing added."));
            }
            written = checkedWrite!;
        }
        // Stored as it was checked (RoadNetworkGenerator.WrittenRoad): its own pieces, the crossings it stores of its own as a
        // generated road stores them (none another road laid before it carries), and its append, all as the refusals read them.
        plan.Paths = written.Own;
        plan.Crossings = written.Stored;
        plan.Stairs = stairs.FindAll(st => !st.Existing);
        plan.Append = written.Footprint;
        // A zone players changed is written only where the operator asked (or forced).
        var reached = new HashSet<Vector2s>(ZonesReached(plan.Append, plan.Crossings, rules));
        plan.Unasked.UnionWith(reached.Where(z => !request.WasAsked(z)));
        reached.IntersectWith(request.Changed);
        plan.PlayerZones = reached.OrderBy(z => z.x).ThenBy(z => z.y).ToList();
        return plan;
    }

    public static void Commit(Plan plan, RoadRules rules) => Commit(plan, rules, null, null, null);

    /// <summary>A planned road, an admin's or a player's, joins the network, and goes out into the loaded zones from the next frame on
    /// (ManualRoadApplication.Joined). A player's is recorded as <paramref name="creator"/>'s under <paramref name="label"/>, and
    /// <paramref name="recorded"/> told its commit while the guard is still held. Refusals throw. The one commit of a planned road.</summary>
    internal static void Commit(Plan plan, RoadRules rules, string? creator, string? label, Action<int>? recorded)
    {
        Admit();
        if (plan.Epoch != worldEpoch || plan.Version != RoadSpatialGrid.RoadNetworkVersion)
            throw new RoadRefusalException(PlannerRefusalKind.NetworkChanged, NetworkMovedSaid);
        if (plan.AlreadyConnected) return;
        HashSet<Vector2s> zones = ZonesReached(plan.Append!, plan.Crossings, rules);
        if (StagedIslands.ManualRoadRefusalReaching(zones) is string reaching)
            throw new RoadRefusalException(PlannerRefusalKind.IslandStaging, reaching);
        if (plan.From != null) ForgetLocation();
        plan.ExploredZonesWritten = Held(() =>
        {
            List<Vector2s> explored = RoadNetworkGenerator.AppendManualRoad(plan.Paths, plan.Crossings, plan.Stairs, plan.Start, plan.Version, rules,
                plan.Append, creator, label, out int commit);
            recorded?.Invoke(commit);
            return explored;
        });
        ManualRoadApplication.Joined(zones);
    }
}

public static partial class RoadNetworkGenerator
{
    /// <summary>A manual road's append, as it is committed (<see cref="AppendManualRoad"/>) and as the zones it writes are
    /// read off it (ManualRoads.ZonesReached): one list of both.</summary>
    internal sealed class ManualAppend
    {
        /// <summary>Its roads with the junctions' fill where its ends meet the network (RoadJunctionFillet), its staircases'
        /// start pads and the ground under its decks' ends.</summary>
        public readonly List<RoadSpatialGrid.PlannedPath> WithFills = new();
        /// <summary>Its fills' and pads' stretches along its line (RoadRidges.AtEnd, from the computation that laid them): what it is
        /// recorded as laid with (RoadSpatialGrid.RecordLaid, RoadRidges.WithEnds).</summary>
        public readonly List<RoadRidges.AtEnd> AtEnds = new();
        /// <summary>What its crossings change as a generated road's do: the other roads raised to its structures' landings,
        /// the cuts under its viaducts' ends.</summary>
        public CrossingGround Ground = new();
        /// <summary>Its staircases as the generator lays them (<see cref="RunOf"/>), and their cuts.</summary>
        public readonly List<(StairRun run, StairPlan plan, StairKit kit)> Runs = new();
        public readonly List<Vector3> StairCuts = new();
        /// <summary>Its ways onto its location's landing and its ends carried on into its location (<see cref="LocationEnds"/>):
        /// stored into the location, as generation stores them.</summary>
        public readonly List<RoadSpatialGrid.PlannedPath> IntoLocation = new();
        /// <summary>The locations its ways onto landings are laid onto, and the landing each way onto one was planned onto
        /// (<see cref="Arrivals"/>, its entry's own record: LandedAsBuilt marks it landed where it reaches it as built).</summary>
        public readonly List<Vector2> Landed = new();
        public readonly List<(PlacedLocation location, EntranceArrivals.Arrival? arrival, Vector2 end)> Arrivals = new();
        /// <summary>road_connect: its ends arriving at their locations as road, ways into them once it is built (LocationWaysIn.Record),
        /// as a generated road's are once stored (its approaches are, as laid).</summary>
        public IReadOnlyList<(Vector2 location, LocationWaysIn.Way way)> WaysIn = System.Array.Empty<(Vector2, LocationWaysIn.Way)>();
        /// <summary>Its last-resort pitches as the one list of refusals judged them (RoadNetworkGenerator.RoadRefusal,
        /// RoadPitches.PitchRefusal): recorded in the world's ledger as it is stored, generated or manual alike (RoadPitches.Record).</summary>
        public IReadOnlyList<RoadPitches.Pitch> Pitches = System.Array.Empty<RoadPitches.Pitch>();
        /// <summary>Its structures' railing and parapet clips as the one list of refusals passed them
        /// (StairsRefusal, RoadNetworkGenerator.WithNoKit): kept for the log as generation stores it (NetworkGround.Keep), never
        /// for a road refused.</summary>
        public readonly List<NetworkGround.Clipped> Clipped = new();
        /// <summary>Its crossings' clips by the kit and wear each may be laid in, as RoadNetworkGenerator.InAnotherLocation read
        /// them, for RoadNetworkGenerator.WithNoKit to keep the one its kit lays (NetworkGround.ClipsLaid).</summary>
        public readonly Dictionary<RoadCrossing, List<NetworkGround.KitClips>> CrossingClips = new();
        /// <summary>The zones it writes, once read (ManualRoads.ZonesReached).</summary>
        public HashSet<Vector2s>? Zones;
        /// <summary>The version it makes the network, where that was worked out ahead (<see cref="SolveAhead"/>).</summary>
        public RoadSpatialGrid.VersionAhead? Version;
        /// <summary>The landing generation's road lands on a staircase's flight with (RoadStairRuns.LayLanding): the cuts it takes
        /// back and the staircase it cuts back, which the checks read as done (RoadTerrainModifier.AsStored); null for none.</summary>
        public RoadStairRuns.FlightLanding? Landing;
    }

    /// <summary>What a planned road (<see cref="PlannedRoad"/>) lays at its locations' ends, as generation lays it
    /// (GenerateRoadCore): its ways onto a placed location's landing (a road or a staircase), its ends carried on into their
    /// locations, and its approach staircases.</summary>
    internal sealed class LocationEnds
    {
        public readonly List<RoadSpatialGrid.PlannedPath> IntoLocation = new();
        public readonly List<RoadStairSpan> Stairs = new();
        public readonly List<Vector2> Landed = new();
        /// <summary>Each way onto a placed location's landing's planned landing, in the order of its entries (EntranceArrivals.Laid).</summary>
        public readonly List<(PlacedLocation location, EntranceArrivals.Arrival? arrival, Vector2 end)> Arrivals = new();
        /// <summary>Each way onto a placed location's landing as road, as it is stored (RoadRide.Own, before anything of the
        /// road is), in the order of its entries; null for an entry by staircase.</summary>
        public readonly List<List<RoadSpatialGrid.PlannedPath>?> EntryRoads = new();
        /// <summary>Each end carried on into its location, as it is stored, in the order of its carried ends.</summary>
        public readonly List<List<RoadSpatialGrid.PlannedPath>> CarriedRoads = new();

        public static LocationEnds Of(PlannedRoad road)
        {
            var ends = new LocationEnds();
            foreach (var (location, entryRoad, entryStairs, arrival) in road.Entries)
            {
                List<RoadSpatialGrid.PlannedPath>? owned = entryRoad != null ? RoadRide.Own(new List<RoadSpatialGrid.PlannedPath> { entryRoad }, out _) : null;
                if (owned != null) ends.IntoLocation.AddRange(owned);
                ends.EntryRoads.Add(owned);
                if (entryStairs != null) ends.Stairs.Add(entryStairs);
                ends.Landed.Add(location.Centre);
                ends.Arrivals.Add((location, arrival, EntryEnd(location, entryRoad, entryStairs, road.Path)));
            }
            foreach (RoadSpatialGrid.PlannedPath edge in road.Carried)
            {
                List<RoadSpatialGrid.PlannedPath> owned = RoadRide.Own(new List<RoadSpatialGrid.PlannedPath> { edge }, out _);
                ends.IntoLocation.AddRange(owned);
                ends.CarriedRoads.Add(owned);
            }
            return ends;
        }
    }

    internal static ManualAppend AppendOf(IReadOnlyList<RoadSpatialGrid.PlannedPath> paths, List<RoadCrossing> crossings,
        IReadOnlyList<RoadStairSpan> stairs, RoadRules rules, LocationEnds? ends = null)
    {
        var own = new List<RoadStairSpan>(stairs);
        if (ends != null) own.AddRange(ends.Stairs);
        var lines = new List<RoadRidges.AtEnd>();
        var fills = RoadJunctionFillet.For(paths, WorldGenerator.instance, crossings, own, null, lines, rules);
        var pads = RoadStairRuns.StartPads(paths, own, WorldGenerator.instance, null, true, null, null, rules, lines);
        ManualAppend append = Footprint(paths, stairs, ends, GroundOf(crossings, rules), fills, pads);
        append.AtEnds.AddRange(lines);
        return append;
    }

    /// <summary>A road's append from the pieces it stores: its roads (<paramref name="paths"/>), what its crossings change
    /// (<paramref name="ground"/>), its junctions' fill and its staircases' start pads, its staircases laid as the generator
    /// lays them, and its ends at its locations (<paramref name="ends"/>). The one assembly of what a road writes, for a manual
    /// road's append (<see cref="AppendOf"/>) and a generated road's final check (GenerateRoadCore) alike: the zones are read
    /// off it (ManualRoads.ZonesReached).</summary>
    internal static ManualAppend Footprint(IReadOnlyList<RoadSpatialGrid.PlannedPath> paths, IReadOnlyList<RoadStairSpan> stairs,
        LocationEnds? ends, CrossingGround ground, IEnumerable<RoadSpatialGrid.PlannedPath> fills, IEnumerable<RoadSpatialGrid.PlannedPath> pads,
        IReadOnlyList<Vector2>? path = null)
    {
        var append = new ManualAppend();
        AddStairs(append, stairs, ends?.Stairs, paths, path);
        if (ends != null)
        {
            append.IntoLocation.AddRange(ends.IntoLocation);
            append.Landed.AddRange(ends.Landed);
            append.Arrivals.AddRange(ends.Arrivals);
        }
        append.Ground = ground;
        append.WithFills.AddRange(paths);
        append.WithFills.AddRange(fills);
        append.WithFills.AddRange(pads);
        // The mounds under its structures' limiting piers and footings, stored with it as mound points (ground, not road).
        append.WithFills.AddRange(append.Ground.MoundPlans());
        return append;
    }

    /// <summary>A road's staircases as it lays them, runs and cuts (<see cref="Footprint"/>'s): its own (<paramref name="stairs"/>)
    /// and, at its locations, laid as generation lays an entry's and an approach's staircase (<paramref name="atLocations"/>,
    /// JoinNetwork). <paramref name="roads"/>: its pieces, the roads that meet each run (RunOf). <paramref name="path"/>: its
    /// search path, where known: a road's own staircase is recorded at the path points it climbs, met at its span's ends,
    /// as generation lays it.</summary>
    private static void AddStairs(ManualAppend append, IReadOnlyList<RoadStairSpan> stairs, IReadOnlyList<RoadStairSpan>? atLocations,
        IReadOnlyList<RoadSpatialGrid.PlannedPath>? roads, IReadOnlyList<Vector2>? path = null)
    {
        foreach (RoadStairSpan stair in stairs)
        {
            bool onPath = path != null && stair.FromIndex >= 0 && stair.ToIndex < path.Count && stair.FromIndex <= stair.ToIndex;
            append.Runs.Add((onPath
                ? RunOf(path![stair.FromIndex], path[stair.ToIndex], stair.Plan, stair.Kit, atLocation: false, stair.FromPoint, stair.ToPoint, span: stair, roads: roads)
                : RunOf(stair.FromPoint, stair.ToPoint, stair.Plan, stair.Kit, atLocation: false, span: stair, roads: roads), stair.Plan, stair.Kit));
            append.StairCuts.AddRange(stair.Plan.Cuts);
        }
        if (atLocations == null) return;
        foreach (RoadStairSpan stair in atLocations)
        {
            append.Runs.Add((RunOf(stair.FromPoint, stair.ToPoint, stair.Plan, stair.Kit, atLocation: true, span: stair, roads: roads), stair.Plan, stair.Kit));
            append.StairCuts.AddRange(CutsOf(stair.Plan, atLocation: true));
            append.WithFills.AddRange(FillsOf(stair.Plan));
        }
    }

    /// <summary>
    /// Why a road may not be stored for one of its staircases, and where; null when it may (docs/OWNERS.md, a
    /// structure's final support): each staircase it lays, as the one assembly of what it writes lays them
    /// (<paramref name="written"/>, <see cref="Written"/>: its own and those at its locations), read by its kit's support
    /// response before anything of the road is (<see cref="StairStructures.Refusal"/>), on the ground as it will stand once
    /// the road is stored (RoadTerrainModifier.AsStored over its written points: its own fill, cuts, pads and mounds, its
    /// staircases' cuts among them, the other roads it raises, and its staircases' walks flooring those cuts as once they are
    /// stored: StairStructures.CutFloor), the ground its first build reads (StairStructures.Dresser).
    /// One its kit would refuse refuses the road with it, as any refusal of a road as planned: no road and no cut without its
    /// staircase. Asked by generation in the one list of refusals (RoadNetworkGenerator.RoadRefusal): generation, a
    /// road_connect's plan, an approach trial and a marked manual road alike. A staircase on ground not known under its
    /// walking pieces (a bug under the preload-list rule: it would lay nothing at its build) refuses its road too, said as an
    /// error naming the staircase, the location and the zone (StairStructures.UnknownGroundRefusal); nothing waits for it.
    /// </summary>
    internal static string? StairsRefusal(ManualAppend written, out Vector2 at, RoadRules rules,
        IReadOnlyList<(StairRun run, StairPlan plan)>? deckFlights = null,
        IReadOnlyList<RoadSpatialGrid.PlannedPath>? ownRoads = null)
    {
        at = default;
        bool hasDeckFlights = deckFlights is { Count: > 0 };
        if (written.Runs.Count == 0 && !hasDeckFlights) return null;
        var allRuns = new List<StairRun>(written.Runs.Count + (deckFlights?.Count ?? 0));
        foreach (var (run, _, _) in written.Runs) allRuns.Add(run);
        if (hasDeckFlights)
            foreach (var (run, _) in deckFlights!) allRuns.Add(run);
        using System.IDisposable stored = AsWritten(written, deckFlights);
        foreach (StairRun run in allRuns)
        {
            var clips = DevBuild.Built ? new List<NetworkGround.Clip>() : null;
            if (StairStructures.Refusal(run, GenerationWorld, out at, rules, allRuns, ownRoads, clips) is string why)
            {
                if (why.StartsWith(StairStructures.UnknownGroundRefusal, StringComparison.Ordinal))
                    Log.LogError(FormattableString.Invariant(
                        $"[STAIRS] a road refused for its staircase ({run.From.x:F1}, {run.From.y:F1}) -> ({run.To.x:F1}, {run.To.y:F1}): {why}; a structure stands only in a location on the preload list"));
                return why;
            }
            // Its railing's and parapet's clips, kept for the log if its road is stored.
            if (clips is { Count: > 0 }) written.Clipped.Add(new NetworkGround.Clipped(NetworkGround.ClipName(run), clips));
        }
        at = default;
        return null;
    }

#if ROADS_TESTS
    /// <summary>Run as a manual road's structures are built, the road in the network (<see cref="AppendManualRoad"/>): a test
    /// faults the build there.</summary>
    internal static Action? ManualStructuresBuiltForTests;
    /// <summary>Run as a manual road's last record is written, its structures saved and added (<see cref="AppendManualRoad"/>):
    /// a test faults it there.</summary>
    internal static Action? ManualRoadRecordedForTests;
#endif

    private sealed class PreSolvedManualStructures
    {
        public readonly int NetworkVersion;
        public readonly RoadRules Rules;
        public readonly int CrossingCount;
        public readonly List<(RoadCrossing site, List<StructurePiece> pieces)> Sites;
        public readonly List<(StairRun run, StairPlan plan, StairKit kit)> DeckFlights;
        public readonly Dictionary<StairRun, List<StructurePiece>> DressedByRun;
        /// <summary>The ground each site and each staircase is saved with, measured as their building measures it: each on the ground
        /// those before it hold. Good while nothing it was measured on has changed (<see cref="GroundHolds"/>).</summary>
        public List<List<GroundPin>> SiteGrounds = new();
        public Dictionary<StairRun, List<GroundPin>> GroundByRun = new();
        public (Vector2 low, Vector2 high) Reach;
        public int Changes;
        public bool GroundHolds => StructureGround.ChangesNear(Reach.low, Reach.high) == Changes;

        public PreSolvedManualStructures(
            int networkVersion,
            RoadRules rules,
            int crossingCount,
            List<(RoadCrossing site, List<StructurePiece> pieces)> sites,
            List<(StairRun run, StairPlan plan, StairKit kit)> deckFlights,
            Dictionary<StairRun, List<StructurePiece>> dressedByRun)
        {
            NetworkVersion = networkVersion;
            Rules = rules;
            CrossingCount = crossingCount;
            Sites = sites;
            DeckFlights = deckFlights;
            DressedByRun = dressedByRun;
        }
    }

    private static System.Runtime.CompilerServices.ConditionalWeakTable<ManualAppend, PreSolvedManualStructures>? s_preSolvedStructures;
    private static System.Runtime.CompilerServices.ConditionalWeakTable<ManualAppend, PreSolvedManualStructures> PreSolvedStructures =>
        s_preSolvedStructures ??= new System.Runtime.CompilerServices.ConditionalWeakTable<ManualAppend, PreSolvedManualStructures>();

    /// <summary>What adding a planned road would hold the game for, worked out on the thread of its search or its check: its structures
    /// (<see cref="PreSolveManualStructures"/>) and the version it makes the network (RoadSpatialGrid.WorkOutVersion). Each is worked out
    /// again as the road is added where what it was worked out on has changed.</summary>
    internal static IReadOnlyList<(RoadCrossing site, List<StructurePiece> pieces)>? SolveAhead(ManualAppend append, IReadOnlyList<RoadSpatialGrid.PlannedPath> paths, List<RoadCrossing> crossings, int expectedVersion,
        RoadRules rules, WorldGenerator world)
    {
        IReadOnlyList<(RoadCrossing site, List<StructurePiece> pieces)>? sites = PreSolveManualStructures(append, paths, crossings, expectedVersion, rules, world);
        // Its decks' flights join its cuts as it is added (AppendManualRoad).
        var cuts = new List<Vector3>(append.StairCuts);
        if (s_preSolvedStructures != null)
            lock (s_preSolvedStructures)
                if (s_preSolvedStructures.TryGetValue(append, out PreSolvedManualStructures? solved))
                    foreach (var (_, plan, _) in solved.DeckFlights) cuts.AddRange(plan.Cuts);
        append.Version = RoadSpatialGrid.WorkOutVersion(append.WithFills, expectedVersion, CutsOf(append, cuts), append.Ground.Raised, append.IntoLocation);
        return sites;
    }

    /// <summary>The cuts an append files, each with its width: its staircases' and its crossings'.</summary>
    private static (IReadOnlyList<Vector3>, float)[] CutsOf(ManualAppend append, List<Vector3> stairs) =>
        new (IReadOnlyList<Vector3>, float)[] { (stairs, StairLayout.CutWidth), (append.Ground.Cuts, CrossingGround.CutWidth) };

    /// <summary>
    /// Pre-solves all bridge sites and settles + dresses all staircase runs (including deck flights) for an uncommitted
    /// <paramref name="append"/> on a background verification worker thread, inside ONE <see cref="AsWritten"/> scope.
    /// Does not mutate <paramref name="append"/>'s <c>Runs</c>/<c>StairCuts</c> or global <see cref="StructureGround"/>
    /// state until <see cref="AppendManualRoad"/> consumes the cached entry on commit.
    /// </summary>
    internal static IReadOnlyList<(RoadCrossing site, List<StructurePiece> pieces)>? PreSolveManualStructures(
        ManualAppend append,
        IReadOnlyList<RoadSpatialGrid.PlannedPath> paths,
        List<RoadCrossing> crossings,
        int expectedVersion,
        RoadRules rules,
        WorldGenerator world)
    {
        if (append == null || world == null || (crossings.Count == 0 && append.Runs.Count == 0))
            return null;

        var deckFlightRuns = new List<(StairRun run, StairPlan plan, StairKit kit)>();
        List<(StairRun run, StairPlan plan)>? extraRuns = null;
        if (crossings.Count > 0)
        {
            foreach (var (_, _, flight, run) in DeckFlightRuns(crossings, paths))
            {
                deckFlightRuns.Add((run, flight.Plan, flight.Kit));
                (extraRuns ??= new List<(StairRun, StairPlan)>()).Add((run, flight.Plan));
            }
        }

        List<(RoadCrossing site, List<StructurePiece> pieces)> sites;
        var dressedByRun = new Dictionary<StairRun, List<StructurePiece>>();
        var siteGrounds = new List<List<GroundPin>>();
        var groundByRun = new Dictionary<StairRun, List<GroundPin>>();
        (Vector2 low, Vector2 high) reach = ReachOf(append, crossings, deckFlightRuns);
        int changes = StructureGround.ChangesNear(reach.low, reach.high);

        using (AsWritten(append, extraRuns))
        {
            sites = crossings.Count > 0
                ? StructureAppendQueue.Solved(crossings, rules, world)
                : new List<(RoadCrossing site, List<StructurePiece> pieces)>();

            int totalRuns = append.Runs.Count + deckFlightRuns.Count;
            var allRuns = new List<StairRun>(totalRuns);
            if (totalRuns > 0)
            {
                for (int i = 0; i < append.Runs.Count; i++) allRuns.Add(append.Runs[i].run);
                for (int i = 0; i < deckFlightRuns.Count; i++) allRuns.Add(deckFlightRuns[i].run);

                Func<int, int, float> finished = StructureGround.Vertices(world, rules);
                for (int i = 0; i < allRuns.Count; i++)
                    StairStructures.Settle(allRuns[i], finished, byPrefab: null, holdGround: false);
                for (int i = 0; i < allRuns.Count; i++)
                    dressedByRun[allRuns[i]] = StairStructures.PiecesOf(allRuns[i], world, rules, paths);
            }
            // The ground each is saved with, in the order they are built (AppendManualRoad): the staircases' layouts hold theirs first,
            // then each bridge and each staircase holds its own for the ones after it.
            using (StructureGround.WithTemporaryHeld(allRuns))
            {
                foreach (var (_, pieces) in sites)
                {
                    siteGrounds.Add(StructureGround.Measure(pieces, StructureGround.Vertices(world, rules)));
                    StructureGround.HoldTemporarily(siteGrounds[siteGrounds.Count - 1]);
                }
                foreach (StairRun run in allRuns)
                {
                    groundByRun[run] = BuiltStairs.GroundOf(run, dressedByRun[run], StructureGround.Vertices(world, rules));
                    StructureGround.HoldTemporarily(groundByRun[run]);
                }
            }
        }

        lock (PreSolvedStructures)
        {
            PreSolvedStructures.Remove(append);
            PreSolvedStructures.Add(append, new PreSolvedManualStructures(
                expectedVersion, rules, crossings.Count, sites, deckFlightRuns, dressedByRun)
                { SiteGrounds = siteGrounds, GroundByRun = groundByRun, Reach = reach, Changes = changes });
        }
        return sites;
    }

    /// <summary>The box round everything an append's structures may stand on, their neighbours' ground included.</summary>
    private static (Vector2 low, Vector2 high) ReachOf(ManualAppend append, List<RoadCrossing> crossings, List<(StairRun run, StairPlan plan, StairKit kit)> flights)
    {
        Vector2 low = new(float.PositiveInfinity, float.PositiveInfinity), high = -low;
        void Take(Vector2 at) => (low, high) = (new(Mathf.Min(low.x, at.x), Mathf.Min(low.y, at.y)), new(Mathf.Max(high.x, at.x), Mathf.Max(high.y, at.y)));
        foreach (RoadCrossing c in crossings) { Take(c.FromBank); Take(c.ToBank); }
        foreach (var (run, _, _) in append.Runs.Concat(flights))
        {
            Take(run.From);
            Take(run.To);
            foreach (StructurePiece piece in run.Pieces) Take(new Vector2(piece.Position.x, piece.Position.z));
        }
        var beside = new Vector2(32f, 32f);
        return (low - beside, high + beside);
    }

    private static bool TryTakePreSolvedStructures(
        ManualAppend append,
        int expectedVersion,
        RoadRules rules,
        int crossingCount,
        out PreSolvedManualStructures preSolved)
    {
        preSolved = null!;
        if (append == null || s_preSolvedStructures == null) return false;
        PreSolvedManualStructures? entry;
        lock (s_preSolvedStructures)
        {
            if (!s_preSolvedStructures.TryGetValue(append, out entry)) return false;
            s_preSolvedStructures.Remove(append);
        }
        if (entry == null || entry.NetworkVersion != expectedVersion || !Equals(entry.Rules, rules) || entry.CrossingCount != crossingCount)
            return false;
        for (int i = 0; i < entry.Sites.Count; i++)
            if (BuiltBridges.Of(entry.Sites[i].site) != null) return false;
        for (int i = 0; i < append.Runs.Count; i++)
        {
            StairRun run = append.Runs[i].run;
            if (BuiltStairs.Of(run) != null || !entry.DressedByRun.ContainsKey(run)) return false;
        }
        for (int i = 0; i < entry.DeckFlights.Count; i++)
        {
            StairRun run = entry.DeckFlights[i].run;
            if (BuiltStairs.Of(run) != null || !entry.DressedByRun.ContainsKey(run)) return false;
        }
        preSolved = entry;
        return true;
    }

    /// <summary>Returns the zones explored before the network that the road is built through (see NetworkCutoff.Admit). Its
    /// structures are built and its records written as it goes in (RoadSpatialGrid.CommitAppend's built): a throw there refuses
    /// it whole, every record put back (<see cref="ManualUndo"/>).</summary>
    internal static List<Vector2s> AppendManualRoad(IReadOnlyList<RoadSpatialGrid.PlannedPath> paths,
        List<RoadCrossing> crossings, IReadOnlyList<RoadStairSpan> stairs, Vector2 start, int expectedVersion,
        RoadRules rules, ManualAppend? planned = null) =>
        AppendManualRoad(paths, crossings, stairs, start, expectedVersion, rules, planned, creatorId: null, customLabel: null, out _);

    internal static List<Vector2s> AppendManualRoad(IReadOnlyList<RoadSpatialGrid.PlannedPath> paths,
        List<RoadCrossing> crossings, IReadOnlyList<RoadStairSpan> stairs, Vector2 start, int expectedVersion,
        RoadRules rules, ManualAppend? planned, string? creatorId, string? customLabel, out int commitId)
    {
        commitId = 0;
        if (IsGenerating) throw new RoadRefusalException(PlannerRefusalKind.ServerBusy, "Road generation is busy.");
        ManualRoads.RefuseOnReleasedNetwork();
        long appendBegan = DevBuild.Began, solveTicks = 0, structuresTicks = 0, plansTicks = 0, walksTicks = 0;
        // The road and its earthwork, as one append (AppendOf). Its staircases are laid as the generator lays them, settled
        // on the ground their cuts and the roads leave (BuriedPieces).
        ManualAppend append = planned ?? AppendOf(paths, crossings, stairs, rules);
        PreSolvedManualStructures? preSolved = planned != null
            && TryTakePreSolvedStructures(append, expectedVersion, rules, crossings.Count, out PreSolvedManualStructures cached)
            ? cached : null;
        bool measured = preSolved?.GroundHolds == true;
        // Its decks' flights (DeckFlightRuns) join the network as a generated road's do (JoinNetwork): their cuts, and their runs
        // settled and built with its staircases'. Attached once here from pre-solved runs (if cached) or freshly built.
        if (preSolved != null)
        {
            foreach (var (run, plan, kit) in preSolved.DeckFlights)
            {
                append.Runs.Add((run, plan, kit));
                append.StairCuts.AddRange(plan.Cuts);
            }
        }
        else
        {
            foreach (var (_, _, flight, run) in DeckFlightRuns(crossings, paths))
            {
                append.Runs.Add((run, flight.Plan, flight.Kit));
                append.StairCuts.AddRange(flight.Plan.Cuts);
            }
        }
        // Direct callers such as the stair gallery bypass RoadRefusal. Flight cuts
        // are already in StairCuts here. Reject the entire batch before admitting zones.
        if (WorldEdgeRefusal(append, Array.Empty<(StairRun, StairPlan)>()) is Refusal outside)
            throw new RoadRefusalException(PlannerRefusalKind.OutOfWorld, FormattableString.Invariant($"{outside.Reason} at ({outside.At.x}, {outside.At.y})"));
        // A plan's append was read by its checks, its mounds unsaid (RoadNetworkGenerator.Written): said as it is stored.
        if (planned != null && WorldGenerator.instance is WorldGenerator sayingWorld) planned.Ground.SayMounds(sayingWorld);
        var runs = append.Runs;
        // An explicit manual road is built in full, explored zones included, its own bridges' and staircases' pieces
        // there too (StructurePlacement.SpawnAppend asks NetworkCutoff.Excludes). A zone it makes writable builds no
        // other structure for it (StructureAppendQueue.Prepare).
        List<Vector2s> explored = NetworkCutoff.Admit(ManualRoads.ZonesReached(append, crossings, rules));
        // The road goes in whole or not at all (RoadSpatialGrid.CommitAppend's built): once its points are in, before its
        // publication is announced, every structure it builds is built and every record of it written; a throw anywhere there
        // takes the append back (the grid, RoadSpatialGrid.TakeBack) and every record written since through its own owner
        // (ManualUndo), and refuses the road: never a road stored without its bridges, staircases or records.
        // Its structures, its bridges' and its staircases', on the ground as it stands with the road in the network and every
        // one of its staircases' walks flooring its cuts (StairStructures.CutFloor, the walks not added yet), as their checks
        // read it (StairsRefusal, AsWritten) and as a generated road's structures' first builds read it: solved, settled and
        // dressed first, then saved with those pieces.
        ManualUndo? undo = null;
        List<StructurePiece> released = new();
        HashSet<Vector2s>? walkedZones = null;
        string commitLabel = "";
        var builtPieces = new List<StructurePieceRef>();
        IReadOnlyList<RoadPitches.Pitch> recordedPitches = Array.Empty<RoadPitches.Pitch>();
        RoadSpatialGrid.AppendDelta? gridDelta = null;
        void BuildAndRecord(float committed)
        {
            ManualUndo taken = ManualUndo.Take(runs, append.Arrivals.Select(a => a.location.Centre));
            undo = taken;
            int walksOn = WalkOn.Count;
            var sites = new List<(RoadCrossing site, List<StructurePiece> pieces)>();
            var dressed = new List<List<StructurePiece>>();
            long solveBegan = DevBuild.Began;
            if (preSolved != null)
            {
                sites.AddRange(preSolved.Sites);
                foreach (var (run, _, _) in runs)
                {
                    if (!CrossIslandReads.IsHidden(run.Island)) StructureGround.Hold(run.Ground);
                    dressed.Add(preSolved.DressedByRun[run]);
                }
                foreach (RoadCrossing c in crossings) BridgeStructures.DecideKind(c, GenerationWorld, rules);
#if ROADS_TESTS
                ManualStructuresBuiltForTests?.Invoke();
#endif
            }
            else
            {
                using (RoadTerrainModifier.AsStored(new List<RoadSpatialGrid.RoadPoint>(), new List<(RoadSpatialGrid.RoadPoint at, float to)>(), WrittenRuns(append)))
                {
                    sites.AddRange(StructureAppendQueue.Solved(crossings, rules));
                    if (runs.Count > 0 && WorldGenerator.instance is WorldGenerator settling)
                    {
                        Func<int, int, float> finished = StructureGround.Vertices(settling, rules);
                        foreach (var (run, _, _) in runs) StairStructures.Settle(run, finished);
                    }
                    foreach (var (run, _, _) in runs) dressed.Add(StairStructures.PiecesOf(run, GenerationWorld, rules));
                    foreach (RoadCrossing c in crossings) BridgeStructures.DecideKind(c, GenerationWorld, rules);
#if ROADS_TESTS
                    ManualStructuresBuiltForTests?.Invoke();
#endif
                }
            }
            DevBuild.AddTime(ref solveTicks, solveBegan);
            builtPieces.Clear();
            foreach (var (_, sitePieces) in sites)
                foreach (StructurePiece p in sitePieces)
                    builtPieces.Add(new StructurePieceRef(p.Prefab, p.Position, StructureAppendQueue.Key(p)));
            foreach (var stairPieces in dressed)
                foreach (StructurePiece p in stairPieces)
                    builtPieces.Add(new StructurePieceRef(p.Prefab, p.Position, StructureAppendQueue.Key(p)));
            // Its pitches in the world's ledger, as its refusals judged them: later roads, manual or generated, keep to the
            // budget and spacing with them (RoadPitches.Record), and a save keeps them.
            taken.Pitches = RoadPitches.Record(append.Pitches);
            recordedPitches = taken.Pitches;
            foreach (RoadPitches.Pitch p in taken.Pitches)
                DevBuild.Say(FormattableString.Invariant(
                    $"[PITCH] manual road {RoadSpatialGrid.AppendCount}: {p.Length:F1} m at up to {p.Steepest:P0} from ({p.Points[0].x:F1}, {p.Points[0].y:F1}) to ({p.Points[p.Points.Count - 1].x:F1}, {p.Points[p.Points.Count - 1].y:F1})"));
            string label = !string.IsNullOrWhiteSpace(customLabel) ? customLabel!.Trim() : $"Manual road {RoadSpatialGrid.AppendCount}";
            commitLabel = label;
            foreach (RoadSpatialGrid.PlannedPath path in append.WithFills) DevBuild.Stored(label, "manual road", path.Points);
            foreach (RoadSpatialGrid.PlannedPath path in append.IntoLocation) DevBuild.Stored(label, "manual road into its location", path.Points);
            // The road as stored, in travel order, with its fills' and pads' stretches along its line, for the ridge judge of a later
            // road that meets it (RoadSpatialGrid.JoinedAt) and the offline gate.
            RoadSpatialGrid.RecordLaid(RoadRidges.WithEnds(InTravelOrder(new List<RoadSpatialGrid.PlannedPath>(paths), append.IntoLocation), append.AtEnds), label, manual: true, committed);
            long structBegan = DevBuild.Began;
            using (RoadTerrainModifier.AsStored(new List<RoadSpatialGrid.RoadPoint>(), new List<(RoadSpatialGrid.RoadPoint at, float to)>(), WrittenRuns(append)))
            {
                // Every structure the append builds is saved, with the ground it stands on, on that same ground (the bridges' and
                // staircases' as built above, released ones' as their plans have them).
                Dictionary<Vector2s, List<StructurePiece>> bridgeAdditions = StructureAppendQueue.Prepare(sites, rules, measured ? preSolved!.SiteGrounds : null);
                // A structure held back by the zones this road opens, and by no other (StructurePlans.ReleasedBy), is built whole now:
                // saved as its first zone's build saves it, its kit chosen, its pieces owed through the queue to the zones built while
                // it was held back (a zone not generated yet lays them with its plan). Never half of it.
                released = StructurePlans.ReleasedBy(explored);
                if (released.Count > 0 && WorldGenerator.instance is WorldGenerator releasedWorld)
                {
                    StructureSites.KeepFirstBuilt(released, releasedWorld);
                    ChooseKitsAsBuilt(released, rules);
                    StructureAppendQueue.Enqueue(StructureAppendQueue.Prepare(released));
                }
                StructureAppendQueue.Enqueue(bridgeAdditions);
                for (int i = 0; i < runs.Count; i++)
                {
                    var (run, plan, kit) = runs[i];
                    // The pieces of zones already spawned are owed through the append queue, as a manual road's bridges are.
                    // Its kit's pieces as dressed above saved, as a generated staircase's are as its first zone is built.
                    StructureAppendQueue.Enqueue(StructureAppendQueue.Prepare(StairStructures.Build(run, GenerationWorld, rules, dressed[i],
                        measured ? preSolved!.GroundByRun[run] : null)));
                    AddToNetwork(run, plan, kit, rules, invalidatePlans: false);
                }
                // Each way onto a landing laid as generation lays it (LandedAsBuilt: landed and its arrival recorded, from its entry's own
                // record, only where the network as built reaches that landing).
                foreach (var (location, arrival, end) in append.Arrivals) LandedAsBuilt(location, arrival, end, null);
                taken.WaysIn = append.WaysIn.Select(w => w.way).ToList();
                foreach (var (location, way) in append.WaysIn) LocationWaysIn.Record(location, way);
                lock (m_recordGate)
                {
                    m_roadCrossings.AddRange(crossings);
                }
                // Its bridges are built now, through the append queue: their kits are chosen with them.
                ChooseKitsAsBuilt(bridgeAdditions.Values.SelectMany(pieces => pieces), rules);
                // Later roads keep clear of its viaducts as they do of a generated road's: none under a deck or through a pier. Each is
                // solved as it now stands, not as the search had it.
                ManualRoads.ForgetSearch();
                LayViaducts(crossings, label, rules);
            }
            DevBuild.AddTime(ref structuresTicks, structBegan);
            lock (m_recordGate) m_roadStartPoints.Add((start, label));
            // What it reaches beyond its own footprint (ManualRoads.ZonesReached), known only now.
            var further = StructurePlans.ZonesOf(released, debris: true);
            ManualRoads.StairZones(released.Select(piece => piece.Staircase).OfType<StairRun>().Distinct(), further);
            WalkOn.AddZones(further, since: walksOn);
            RoadSpatialGrid.AppendReaches(further);
            long plansBegan = DevBuild.Began;
            // Made again: those near the road stand round it now. Every other is taken as it was (KeptPlans).
            StructurePlans.InvalidatePlans();
            DevBuild.AddTime(ref plansTicks, plansBegan);
            RoadClearAreaManager.ClearCache();
            // Its structures in the plans: the zones their walks reach as generation reads them (StructurePlans.ZonesWithWalks,
            // the full bake's reach limited to them; a neighbour of a deck or a stair, a tree there reaching over it) are owed
            // their clearing (VegetationClearing.Reached, once the road is published).
            long walksBegan = DevBuild.Began;
            if (WorldGenerator.instance is WorldGenerator walked && (crossings.Count > 0 || runs.Count > 0 || released.Count > 0))
            {
                var pieces = new List<StructurePiece>(released);
                foreach (RoadCrossing c in BridgeLayout.DistinctSites(crossings))
                    pieces.AddRange(BridgeStructures.PiecesOf(c, walked, walked.GetSeed(), rules));
                walkedZones = new HashSet<Vector2s>(StructurePlans.ZonesWithWalks(pieces,
                    runs.Select(r => r.run).Where(run => BuiltStairs.Of(run) != null)));
            }
            DevBuild.AddTime(ref walksTicks, walksBegan);
#if ROADS_TESTS
            ManualRoadRecordedForTests?.Invoke();
#endif
        }
        // Its bridges are in the network only once all of it is: what they lack is told then.
        BridgeStructures.HoldTelling = true;
        try
        {
            RoadNetworkPersistence.EnsureMetadataInstance();
            // Published with the zones it owes work, its structures' included (ManualRoads.ZonesReached): the bake and the
            // clearing record take its scope from there (RoadSpatialGrid.ZonesChangedSince).
            RoadSpatialGrid.CommitAppendTracked(append.WithFills, expectedVersion, intoLocationPlans: append.IntoLocation,
                cuts: CutsOf(append, append.StairCuts),
                raised: append.Ground.Raised, reached: ManualRoads.ZonesReached(append, crossings, rules), built: BuildAndRecord,
                onCommitted: d => gridDelta = d, recordCommit: false, ahead: append.Version);
        }
        catch
        {
            NetworkCutoff.Readmit(explored);
            undo?.PutBack(crossings.Count > 0, rules);
            throw;
        }
        finally { BridgeStructures.HoldTelling = false; }
        if (gridDelta != null)
        {
            var addedLanded = undo != null
                ? undo.Unlanded.Where(PlacedLocations.Landed).ToList()
                : new List<Vector2>();
            var addedWalkOns = undo != null
                ? WalkOn.AddedSince(undo.WalkOnCount)
                : new List<(Vector2 Location, Vector2 From)>();
            NetworkDeltaCommit recorded = RoadNetworkCommitLog.Record(new NetworkDeltaCommit
            {
                ParentVersion = gridDelta.ParentVersion,
                PostVersion = gridDelta.PostVersion,
                AdditionIndex = gridDelta.AdditionIndex,
                Kind = CommitKind.ManualRoad,
                Label = commitLabel,
                CreatorId = creatorId ?? "",
                AddedLength = gridDelta.AddedLength,
                AddedCellPoints = gridDelta.AddedCellPoints,
                RaisedPoints = gridDelta.RaisedPoints,
                AddedStartPoints = new List<(Vector2, string)> { (start, commitLabel) },
                AddedCrossingEnds = crossings.Select(c => (c.FromBank, c.ToBank)).ToList(),
                AddedStairRunEnds = runs.Select(r => (r.run.From, r.run.To)).ToList(),
                BuiltPieces = builtPieces,
                ReachedZones = gridDelta.ReachedZones,
                AddedPitches = new List<RoadPitches.Pitch>(recordedPitches),
                AddedLandedLocations = addedLanded,
                AddedWalkOns = addedWalkOns,
                UndoSessionState = undo?.Committed(),
            });
            commitId = recorded.CommitId;
            RoadNetworkCommitLog.Opened(explored);
        }
        m_networkDirty = true; // In the network, saved in full; a loaded network stays loaded.
        if (explored.Count > 0)
            Log.LogWarning(ManualRoads.ExploredZonesWarning(explored));
        if (walkedZones != null) VegetationClearing.Reached(walkedZones);
        BridgeStructures.TellLacks(GetRoadCrossings());
        if (DevBuild.Built)
        {
            long totalMs = (long)((DevBuild.Began - appendBegan) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            if (totalMs >= 200)
            {
                double toMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                DevBuild.Say($"[ManualRoads] AppendManualRoad took {totalMs} ms (solve={solveTicks * toMs:F0} ms, structures={structuresTicks * toMs:F0} ms, plans={plansTicks * toMs:F0} ms, walks={walksTicks * toMs:F0} ms)");
            }
        }
        return explored;
    }

    /// <summary>
    /// The single owner of putting back every record a manual road wrote (<see cref="AppendManualRoad"/>), both on
    /// in-flight build rollback (<see cref="PutBack(bool, RoadRules)"/>) and on committed road revert
    /// (<see cref="PutBack(NetworkDeltaCommit, Action{string, Action})"/>): start points, crossings, crossing kits and
    /// <c>m_kitsChosen</c>, laid roads, owners, pitches, built bridges and staircases, append queue pieces,
    /// staircases in the network and laid (<see cref="RoadStairRuns.Unlay"/> / <see cref="RoadStairRuns.ForgetLaid"/>),
    /// landed locations (<see cref="PlacedLocations.ForgetLandedOn"/>), walk-on corridors (<see cref="WalkOn.TakeBack"/> /
    /// <see cref="WalkOn.ForgetFrom"/>), ways into locations (<see cref="LocationWaysIn.Forget"/>), viaducts kept clear of, viaduct reports said
    /// (<see cref="DvergrViaduct.ForgetSaidOf"/>), structure ground, and structure plans
    /// (<see cref="StructurePlans.InvalidatePlans"/>). The grid itself is put back by its owner
    /// (RoadSpatialGrid.TakeBack / CommitRevert). Main thread, nothing else writing.
    /// </summary>
    internal sealed class ManualUndo
    {
        private int m_crossings, m_starts, m_walkOn;
        private bool m_kitsChosenBefore;
        /// <summary>Every crossing with the kit it had before.</summary>
        private List<(RoadCrossing crossing, BridgeStructures.Kit? kit)> m_kits = null!;
        private RoadSpatialGrid.LaidMark m_laid;
        internal IReadOnlyList<RoadPitches.Pitch> Pitches = Array.Empty<RoadPitches.Pitch>();
        /// <summary>The ways into locations it recorded: in memory only, as they are themselves, so a road undone after a load has none
        /// left to take back.</summary>
        internal IReadOnlyCollection<LocationWaysIn.Way> WaysIn = Array.Empty<LocationWaysIn.Way>();
        private HashSet<BuiltBridge> m_bridges = null!;
        private HashSet<BuiltStair> m_stairs = null!;
        private Dictionary<Vector2s, List<StructurePiece>> m_owed = null!;
        private List<StairRun> m_runs = null!;
        private RoadStairRuns.Laying m_laying = null!;
        private List<Vector2> m_unlanded = null!;

        internal List<Vector2> Unlanded => m_unlanded;
        internal int WalkOnCount => m_walkOn;

        internal static ManualUndo Take(List<(StairRun run, StairPlan plan, StairKit kit)> runs, IEnumerable<Vector2> landing)
        {
            var u = new ManualUndo();
            lock (m_recordGate)
            {
                u.m_crossings = m_roadCrossings.Count;
                u.m_starts = m_roadStartPoints.Count;
                u.m_kits = m_roadCrossings.Select(c => (c, c.Kit)).ToList();
            }
            u.m_kitsChosenBefore = m_kitsChosen;
            u.m_laid = RoadSpatialGrid.LaidNow();
            DevBuild.StoredFromHere(takeBack: false);
            u.m_bridges = new HashSet<BuiltBridge>(BuiltBridges.Sites);
            u.m_stairs = new HashSet<BuiltStair>(BuiltStairs.Sites);
            u.m_owed = StructureAppendQueue.Owed();
            u.m_runs = runs.Select(r => r.run).ToList();
            u.m_laying = RoadStairRuns.BeforeLaying(runs.Select(r => (r.run, r.plan)));
            u.m_unlanded = landing.Where(centre => !PlacedLocations.Landed(centre)).ToList();
            u.m_walkOn = WalkOn.Count;
            return u;
        }

        /// <summary>Its road is in: what it holds of the whole world, to refuse the road as it is built, is let go. A road undone later takes out its own
        /// records alone, and a bridge that stands keeps its kit.</summary>
        internal ManualUndo Committed()
        {
            m_kits = null!;
            m_bridges = null!;
            m_stairs = null!;
            m_owed = null!;
            return this;
        }

        /// <summary>Every record put back as it was (<paramref name="viaducts"/>: the road had crossings, so what later roads keep
        /// clear of is made again from the crossings left, as when islands are left out).</summary>
        internal void PutBack(bool viaducts, RoadRules rules)
        {
            lock (m_recordGate)
            {
                if (m_roadCrossings.Count > m_crossings) m_roadCrossings.RemoveRange(m_crossings, m_roadCrossings.Count - m_crossings);
                if (m_roadStartPoints.Count > m_starts) m_roadStartPoints.RemoveRange(m_starts, m_roadStartPoints.Count - m_starts);
                foreach (var (crossing, kit) in m_kits) crossing.Kit = kit;
            }
            m_kitsChosen = m_kitsChosenBefore;
            RoadSpatialGrid.TakeBackLaid(m_laid);
            DevBuild.StoredFromHere(takeBack: true);
            RoadPitches.TakeBack(Pitches);
            BuiltBridges.Store.Forget(BuiltBridges.Sites.Where(s => !m_bridges.Contains(s)).ToList());
            BuiltStairs.Store.Forget(BuiltStairs.Sites.Where(s => !m_stairs.Contains(s)).ToList());
            StructureAppendQueue.PutBack(m_owed);
            StairStructures.Forget(m_runs);
            RoadStairRuns.Unlay(m_laying);
            var unlanded = new HashSet<Vector2>(m_unlanded);
            PlacedLocations.ForgetLandedOn(unlanded.Contains);
            WalkOn.TakeBack(m_walkOn);
            LocationWaysIn.Forget(WaysIn);
            if (viaducts)
            {
                ForgetViaducts();
                KeepClearOfViaducts(m_roadCrossings, rules);
            }
            StructureGround.Rebuild();
            StructurePlans.InvalidatePlans();
            RoadClearAreaManager.ClearCache();
            IslandNetworkChanged();
        }

        /// <summary>Puts back every record written by a committed manual road (<paramref name="target"/>) through each
        /// record's own owner, using in-session state when available and persisted commit metadata across reloads. Each kind of record is a
        /// <paramref name="step"/> of its own (named): one that throws leaves the others to be put back.</summary>
        internal static void PutBack(NetworkDeltaCommit target, Action<string, Action> step)
        {
            ManualUndo? session = target.UndoSessionState;
            var removedCrossings = new HashSet<RoadCrossing>();
            var runsToForget = new List<StairRun>();
            step("start points", () =>
            {
                lock (m_recordGate)
                    foreach (var (pt, label) in target.AddedStartPoints)
                    {
                        int idx = m_roadStartPoints.FindIndex(s => s.label == label && (s.position - pt).sqrMagnitude <= 1e-4f);
                        if (idx >= 0) m_roadStartPoints.RemoveAt(idx);
                    }
            });
            step("crossings", () =>
            {
                lock (m_recordGate)
                {
                    float r2 = BridgeLayout.SameSiteRadius * BridgeLayout.SameSiteRadius;
                    m_roadCrossings.RemoveAll(c =>
                    {
                        foreach (var (from, to) in target.AddedCrossingEnds)
                            if (((c.FromBank - from).sqrMagnitude <= r2 && (c.ToBank - to).sqrMagnitude <= r2)
                                || ((c.FromBank - to).sqrMagnitude <= r2 && (c.ToBank - from).sqrMagnitude <= r2))
                            {
                                removedCrossings.Add(c);
                                return true;
                            }
                        return false;
                    });
                }
            });
            step("bridges", () =>
            {
                var bridgesToForget = new List<BuiltBridge>();
                foreach (var (from, to) in target.AddedCrossingEnds)
                    if (BuiltBridges.Store.Of(from, to) is BuiltBridge b && !bridgesToForget.Contains(b))
                        bridgesToForget.Add(b);
                if (bridgesToForget.Count > 0) BuiltBridges.Store.Forget(bridgesToForget, invalidatePlans: false);
            });
            step("staircases", () =>
            {
                float r2 = BuiltStairs.SameRunReach * BuiltStairs.SameRunReach;
                if (target.AddedStairRunEnds.Count > 0)
                    foreach (StairRun run in StairStructures.Runs)
                        foreach (var (from, to) in target.AddedStairRunEnds)
                            if ((run.From - from).sqrMagnitude <= r2 && (run.To - to).sqrMagnitude <= r2)
                            {
                                runsToForget.Add(run);
                                break;
                            }
                if (runsToForget.Count > 0)
                {
                    StairStructures.Forget(runsToForget, invalidatePlans: false);
                    RoadStairRuns.ForgetLaid(runsToForget);
                }
                var stairsToForget = new List<BuiltStair>();
                foreach (var (from, to) in target.AddedStairRunEnds)
                    if (BuiltStairs.Store.Of(from, to) is BuiltStair s && !stairsToForget.Contains(s))
                        stairsToForget.Add(s);
                if (stairsToForget.Count > 0) BuiltStairs.Store.Forget(stairsToForget, invalidatePlans: false);
                if (session != null) RoadStairRuns.Unlay(session.m_laying);
            });
            step("records of the roads laid", () =>
            {
                var points = new HashSet<Vector2>(target.AddedCellPoints.Select(added => added.Point.p));
                RoadSpatialGrid.ForgetLaid(points, target.AddedLength);
                DevBuild.NotStored(target.Label, points);
                RoadPitches.ForgetMatching(target.AddedPitches);
            });
            step("pieces still to be placed", () => StructureAppendQueue.RemovePieces(target.BuiltPieces));
            step("locations landed on", () =>
            {
                if (target.AddedLandedLocations.Count > 0)
                    PlacedLocations.ForgetLandedOn(pt => target.AddedLandedLocations.Exists(landed => (landed - pt).sqrMagnitude <= 1f));
            });
            step("ways onto locations", () =>
            {
                foreach (var (location, from) in target.AddedWalkOns) WalkOn.ForgetFrom(location, from, 0.5f);
                if (session != null) LocationWaysIn.Forget(session.WaysIn);
            });
            step("ground kept clear", () =>
            {
                // What is solved again below is solved as it now stands.
                ManualRoads.ForgetSearch();
                StructureGround.Rebuild();
                if (removedCrossings.Count > 0) KeepClearWithout(removedCrossings);
                DvergrViaduct.ForgetSaidOf(target.AddedCrossingEnds);
                StructureGround.ChangedIn(target.ReachedZones); // its structures stood among those near them
            });
            // Made again: those near the road stood round it. Every other is taken as it was (KeptPlans).
            step("structure plans", () =>
            {
                StructurePlans.InvalidatePlans();
                RoadClearAreaManager.ClearCache();
                IslandNetworkChanged();
            });
        }
    }
}
