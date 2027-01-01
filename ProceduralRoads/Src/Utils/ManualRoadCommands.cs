using System.Collections.Generic;
using System;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Only local host/server-console commands. No client mutation RPC.</summary>
public static partial class ManualRoadCommands
{
    private static BepInEx.Logging.ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    // The world is held while a road is searched (ManualRoads.HoldsTheWorld), for minutes on a long one: no zone streams in and
    // no one respawns or joins, for every player in it, so nobody else may be. Check on the main thread both before
    // planning and on return from the worker, before consuming confirmations or changing the draft.
    // Admitted players only (JoinHold.ConnectedPlayers): a peer refused at PeerInfo while the search
    // held the world stays listed until its socket closes and must not throw the search away.
    private static void RequireSoloBuild()
    {
        if (JoinHold.ConnectedPlayers() > 0)
            throw new InvalidOperationException("Wait until all other players disconnect before building roads. You can still edit marks.");
    }

    public static void Register()
    {
        new Terminal.ConsoleCommand("road_connect", "Add a road to the existing network on this island: road_connect [x z] [budget <steps>] [force]. Goes round zones players changed unless forced." + BudgetHelp + " Host only.", a => Execute(a, "connect"), isCheat: true);
        new Terminal.ConsoleCommand("road_path", "Add a terrain-aware road through X,Z pairs in order: road_path 120,-450 180,-470 240,-420 [budget <steps>] [force]. Goes round zones players changed unless forced." + BudgetHelp + " Host only.", a => Execute(a, "path"), isCheat: true);
        new Terminal.ConsoleCommand("road_mark", "Waypoint draft: add [x z | player <peer-id>], list, undo, build [budget <steps>] [force], clear, cancel (stops a manual road search). Clearing removes marks, never built roads." + BudgetHelp + " Host only.", a => Execute(a, "mark"), isCheat: true);
        new Terminal.ConsoleCommand("road_undo", "Safe commit undo of manual/player road commits: road_undo list [user <id>] [near [x z] [radius]] | last [force] | <commit-id> [force] | user <id>. Refused where players changed the ground the road had changed, or built on it, unless forced. Reverts road points, procedural structure ZDOs (never player pieces), terrain, and captured vegetation/rocks, and syncs live clients. Host or server admin.", ExecuteUndo, isCheat: false);
    }

    /// <summary>Client -> server forwarding hook for remote admins running <c>road_undo</c> (wired by PlayerRoadSync).</summary>
    internal static Action<string[], Vector2?>? SendRemoteUndo { get; set; }

    internal enum UndoActionKind : byte { List, RevertLast, RevertId, RevertUser }

    internal readonly struct ParsedUndoCommand
    {
        public readonly UndoActionKind Kind;
        public readonly int CommitId;
        public readonly string? UserFilter;
        public readonly Vector2? NearPoint;
        public readonly float NearRadius;
        /// <summary>With what players did since to the ground the road had changed.</summary>
        public readonly bool Force;

        public ParsedUndoCommand(UndoActionKind kind, int commitId = 0, string? userFilter = null, Vector2? nearPoint = null, float nearRadius = RoadNetworkCommitLog.DefaultNearRadius, bool force = false)
        {
            Kind = kind; CommitId = commitId; UserFilter = userFilter; NearPoint = nearPoint; NearRadius = nearRadius; Force = force;
        }
    }

    internal const string UndoUsage = "Usage: road_undo list [user <creatorId>] [near [x z] [radius]] | road_undo last [force] | road_undo <commit-id> [force] | road_undo user <creatorId>";

    internal static ParsedUndoCommand ParseUndoArgs(string[] words, Vector2? callerPos)
    {
        if (words == null || words.Length == 0)
            return new ParsedUndoCommand(UndoActionKind.List);

        bool force = ManualRoads.EndsInForce(words);
        if (force) words = words.Take(words.Length - 1).ToArray();
        if (force && (words.Length != 1 || words[0] == "list"))
            throw new ArgumentException("force goes only with road_undo last or road_undo <commit-id>.");
        string head = words[0];
        if (string.Equals(head, "list", StringComparison.OrdinalIgnoreCase))
        {
            string? userFilter = null;
            Vector2? nearPoint = null;
            float nearRadius = RoadNetworkCommitLog.DefaultNearRadius;
            int i = 1;
            while (i < words.Length)
            {
                if (string.Equals(words[i], "user", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= words.Length || string.IsNullOrWhiteSpace(words[i + 1]))
                        throw new ArgumentException("Specify a creator ID after 'user'. " + UndoUsage);
                    userFilter = words[i + 1];
                    i += 2;
                    continue;
                }
                if (string.Equals(words[i], "near", StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    var nums = new List<float>(3);
                    while (i < words.Length && nums.Count < 3 && float.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float num))
                    {
                        if (!ManualRoadDraft.IsFinite(num)) throw new ArgumentException("Non-finite number in 'near' filter. " + UndoUsage);
                        nums.Add(num);
                        i++;
                    }
                    if (nums.Count == 0)
                    {
                        if (!callerPos.HasValue) throw new ArgumentException("No player position available; specify 'near <x> <z> [radius]'.");
                        nearPoint = callerPos.Value;
                        nearRadius = RoadNetworkCommitLog.DefaultNearRadius;
                    }
                    else if (nums.Count == 1)
                    {
                        if (nums[0] <= 0f) throw new ArgumentException("Search radius must be positive. " + UndoUsage);
                        if (!callerPos.HasValue) throw new ArgumentException("No player position available; specify 'near <x> <z> [radius]'.");
                        nearPoint = callerPos.Value;
                        nearRadius = nums[0];
                    }
                    else if (nums.Count == 2)
                    {
                        nearPoint = new Vector2(nums[0], nums[1]);
                        nearRadius = RoadNetworkCommitLog.DefaultNearRadius;
                    }
                    else
                    {
                        if (nums[2] <= 0f) throw new ArgumentException("Search radius must be positive. " + UndoUsage);
                        nearPoint = new Vector2(nums[0], nums[1]);
                        nearRadius = nums[2];
                    }
                    continue;
                }
                throw new ArgumentException($"Unknown option '{words[i]}'. {UndoUsage}");
            }
            return new ParsedUndoCommand(UndoActionKind.List, userFilter: userFilter, nearPoint: nearPoint, nearRadius: nearRadius);
        }

        if (words.Length == 1 && string.Equals(head, "last", StringComparison.OrdinalIgnoreCase))
            return new ParsedUndoCommand(UndoActionKind.RevertLast, force: force);

        if (string.Equals(head, "user", StringComparison.OrdinalIgnoreCase))
        {
            if (words.Length != 2 || string.IsNullOrWhiteSpace(words[1]))
                throw new ArgumentException("Specify a creator ID: road_undo user <creatorId>");
            return new ParsedUndoCommand(UndoActionKind.RevertUser, userFilter: words[1]);
        }

        string idToken = head.StartsWith("#", StringComparison.Ordinal) ? head.Substring(1) : head;
        if (words.Length == 1 && int.TryParse(idToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
            return new ParsedUndoCommand(UndoActionKind.RevertId, commitId: parsed, force: force);

        throw new ArgumentException(UndoUsage);
    }

    internal static void ExecuteUndo(Terminal.ConsoleEventArgs args)
    {
        Action<string> say = args.Context.AddString;
        try
        {
            string[] words = args.Args.Skip(1).ToArray();
            Vector2? callerPos = Player.m_localPlayer != null
                ? new Vector2(Player.m_localPlayer.transform.position.x, Player.m_localPlayer.transform.position.z)
                : null;
            if (!RoadLifecycleManager.HoldsTheNetwork && SendRemoteUndo != null) { SendRemoteUndo(words, callerPos); return; }
            RunUndoOnServer(words, callerPos, say);
        }
        catch (Exception ex) { Failed(say, ex); }
    }

    /// <summary>road_undo where the network is held, asked here or by an admin's client (<paramref name="say"/>: once the islands have paused, also after this returns).</summary>
    internal static void RunUndoOnServer(string[] words, Vector2? callerPos, Action<string> say)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) throw new InvalidOperationException("Run this command on the host, dedicated-server console, or as a server admin.");
        if (RoadLifecycleManager.LoadingNetwork) throw new InvalidOperationException(RoadLifecycleManager.StillLoading);
        if (RoadLifecycleManager.IsGenerating) throw new InvalidOperationException("Road generation is busy.");
        if (ManualRoads.Busy) { say(ManualRoads.BusySaid); return; }

        ParsedUndoCommand cmd = ParseUndoArgs(words, callerPos);
        if (cmd.Kind == UndoActionKind.List)
        {
            foreach (string line in RoadNetworkCommitLog.FormatCommitList(cmd.UserFilter, cmd.NearPoint, cmd.NearRadius)) say(line);
            return;
        }
        if (cmd.Kind == UndoActionKind.RevertUser)
        {
            void Refused(string why)
            {
                Log.LogInfo($"[UNDO] refused user '{cmd.UserFilter}': {why}");
                say($"Undo refused: {why}");
            }
            // One that names nobody's road pauses no island.
            if (!RoadNetworkCommitLog.TryFindByCreator(cmd.UserFilter!, out _, out string none)) { Refused(none); return; }
            OnceIslandsPause(say, () => Undo(say, () =>
            {
                if (!RoadNetworkCommitLog.TryRevertByCreator(cmd.UserFilter!, RoadRules.OfNetwork, out _, out string said)) { Refused(said); return; }
                Log.LogInfo($"[UNDO] {said}");
                say(said);
            }), ex => Failed(say, ex), undo: true);
            return;
        }

        int targetId = cmd.CommitId;
        if (cmd.Kind == UndoActionKind.RevertLast)
        {
            NetworkDeltaCommit? latest = RoadNetworkCommitLog.LatestRevertibleManualCommit();
            if (latest == null) { say("No revertible manual road commit found."); return; }
            targetId = latest.CommitId;
        }
        void Refuse(RevertResult reverted, string error)
        {
            if (error == RoadNetworkCommitLog.EarthworksText)
                error += FormattableString.Invariant($" {reverted.Earthworks} spot(s), the first at {reverted.EarthworksAt.x:F0}, {reverted.EarthworksAt.y:F0}. road_undo {targetId} force tears it up anyway and puts those back as they were before the road.");
            else if (error == RoadNetworkCommitLog.BuiltOnText)
                error += FormattableString.Invariant($" {reverted.Pieces} piece(s), the first at {reverted.PiecesAt.x:F0}, {reverted.PiecesAt.y:F0}. road_undo {targetId} force tears it up anyway: its bridges and staircases go from under them, and the ground goes back to what it was before the road.");
            if (RoadNetworkCommitLog.LaterRoadOn(targetId) is { } later) error += $" It is {later.Label}: road_undo {later.CommitId}.";
            say($"Undo refused: {error}");
            Log.LogInfo($"[UNDO] refused commit #{targetId}: {error}");
        }
        UndoOnceIslandsPause(targetId, cmd.Force, say, Refuse, reverted =>
        {
            string summary = Summary(reverted);
            Log.LogInfo($"[UNDO] {summary}");
            say(summary);
        }, ex => Failed(say, ex), ex => Failed(say, ex, done: true));
    }

    /// <summary>Tears the road of commit <paramref name="commitId"/> up, an admin's undo and a player's own alike: at once, or once the background islands have paused
    /// (<see cref="OnceIslandsPause"/>, said through <paramref name="say"/>). It ends in one of the four, <paramref name="gone"/> where something
    /// failed after the road went.</summary>
    internal static void UndoOnceIslandsPause(int commitId, bool force, Action<string> say, Action<RevertResult, string> refused, Action<RevertResult> done, Action<Exception> failed, Action<Exception> gone)
    {
        // What goes with a forced one: what stood when it was given, also where it waits for the islands.
        Dictionary<Vector2s, RoadTerrainModifier.Goes>? given = null;
        // One that is refused anyway pauses no island.
        if (StagedIslands.Building.Count > 0)
        {
            if (!RoadNetworkCommitLog.MayRevert(commitId, force, out _, out var goes, out RevertResult why, out string no)) { refused(why, no); return; }
            if (force) given = goes;
        }
        OnceIslandsPause(say, () => Undo(() =>
        {
            if (RoadNetworkCommitLog.TryRevertCommit(commitId, RoadRules.OfNetwork, out RevertResult reverted, out string error, force, given)) done(reverted);
            else refused(reverted, error);
        }, failed, gone), failed, undo: true);
    }

    private static void Undo(Action<string> say, Action revert) => Undo(revert, ex => Failed(say, ex), ex => Failed(say, ex, done: true));

    // Run at once or, once the islands have paused, from a frame (ManualRoads.Tick): what fails is said by itself, and the clients are
    // told of any change, whatever failed after it.
    private static void Undo(Action revert, Action<Exception> failed, Action<Exception> gone)
    {
        int before = RoadSpatialGrid.RoadNetworkVersion;
        try
        {
            try { revert(); }
            finally { if (RoadSpatialGrid.RoadNetworkVersion != before) RoadNetworkSync.Publish(); }
        }
        catch (Exception ex) { (RoadSpatialGrid.RoadNetworkVersion != before ? gone : failed)(ex); }
    }

    private static void Failed(Action<string> say, Exception ex, bool done = false)
    {
        bool cancelled = !done && ex is OperationCanceledException, refused = !done && ManualRoads.IsRefusal(ex);
        string said = done ? $"The road is torn up; application needs attention: {ex.Message}. Do not repeat the undo."
            : cancelled ? "Undo cancelled: the road stands." : $"Undo {(refused ? "refused" : "failed")}: {ex.Message}";
        // As for a road (Fail): only a defect carries its stack.
        if (cancelled || refused) Log.LogInfo($"[UNDO] {said}");
        else Log.LogWarning($"[UNDO] {ex}");
        say(said);
    }

    /// <summary>What was undone, and in the game, where the world's side of it takes some frames, what is on its way.</summary>
    private static string Summary(RevertResult reverted)
    {
        string summary = string.Format(CultureInfo.InvariantCulture,
            reverted.Owed
                ? "Reverted commit #{0} ({1}) via revert #{2}: {3} point record(s) removed, {4} raised point(s) restored (network v{9} -> v{10}). Over the next moments {5} procedural structure piece(s) go and the ground of {8} zone(s) is put back (of one not loaded, when it next is), with up to {6} plant(s) and {7} rock(s), where nothing stands there now."
                : "Reverted commit #{0} ({1}) via revert #{2}: {3} point record(s) removed, {4} raised point(s) restored, {5} procedural structure piece(s) removed, {6} plant(s) restored, {7} rock(s) restored, {8} loaded zone(s) updated (network v{9} -> v{10}).",
            reverted.TargetCommitId, reverted.TargetLabel, reverted.RevertCommitId,
            reverted.RemovedPoints, reverted.RestoredHeights, reverted.DestroyedZdos,
            reverted.RestoredVegetation, reverted.RestoredRocks, reverted.ZonesUpdated,
            reverted.ParentVersion, reverted.PostVersion);
        if (reverted.Unfinished.Length > 0)
            summary += $" The road is gone, but of it these could not be put back (see the log): {reverted.Unfinished}. Do not repeat the undo.";
        if (reverted.Earthworks > 0)
            summary += FormattableString.Invariant($" {reverted.Earthworks} spot(s) players had dug, raised or painted along it were put back as they were before the road, the first at {reverted.EarthworksAt.x:F0}, {reverted.EarthworksAt.y:F0}.");
        if (reverted.Pieces > 0)
            summary += FormattableString.Invariant($" {reverted.Pieces} piece(s) players built stood on it or on ground that goes back to what it was before the road, the first at {reverted.PiecesAt.x:F0}, {reverted.PiecesAt.y:F0}.");
        return summary;
    }

    /// <summary>Runs <paramref name="work"/>, a manual road's search or an undo, once no background island is being built: at once, or, in the game, when the islands told to
    /// pause have stopped (ManualRoads.WaitForStaged; <paramref name="abandoned"/> where road_mark cancel or the queue ends the wait).</summary>
    /// <param name="playersIn">Players go on meanwhile: the world is not held for it, as it is not for an undo.</param>
    internal static void OnceIslandsPause(Action<string> say, Action work, Action<Exception> abandoned, bool undo = false, bool playersIn = false)
    {
        if (OffMainThread == null) StagedIslands.PauseAndDrainForManualRoad();
        else if (StagedIslands.PauseForManualRoad(undo ? "the undo" : "your road") is string pausing)
        {
            say(pausing);
            ManualRoads.WaitForStaged(work, abandoned, undo, playersIn);
            return;
        }
        work();
    }

    /// <summary>The word a manual road command's budget follows (<see cref="TakeBudget"/>).</summary>
    internal const string BudgetWord = "budget";

    /// <summary>What every manual road command's help says of its budget.</summary>
    internal static string BudgetHelp => FormattableString.Invariant(
        $" budget <steps>: search further than the default {RoadRules.Default.ManualPathfindingMaxIterations} steps (staircases in proportion); it may take longer, with the world held meanwhile. Build only when no other players are connected.");

    /// <summary>
    /// The one reading of a manual road command's budget (road_connect, road_path, road_mark build): the word
    /// <see cref="BudgetWord"/> and a whole number of search steps above 0 after it, anywhere among the command's words (taken out
    /// of <paramref name="words"/>), any number the user gives; null where the command names none (ManualRoads.SearchRules: the
    /// default). Given twice, or with no such number after it, is refused with how to give it.
    /// </summary>
    internal static int? TakeBudget(ref string[] words)
    {
        int at = Array.IndexOf(words, BudgetWord);
        if (at < 0) return null;
        string usage = FormattableString.Invariant(
            $"budget takes a whole number of search steps above 0 after it (the default is {RoadRules.Default.ManualPathfindingMaxIterations}): budget <steps>.");
        if (Array.IndexOf(words, BudgetWord, at + 1) >= 0) throw new ArgumentException("Give budget once. " + usage);
        if (at + 1 >= words.Length || !int.TryParse(words[at + 1], NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int steps) || steps <= 0)
            throw new ArgumentException(usage);
        words = words.Where((_, i) => i != at && i != at + 1).ToArray();
        return steps;
    }

    private static Vector2 Position(string[] words)
    {
        if (words.Length == 0)
        {
            if (Player.m_localPlayer == null) throw new ArgumentException("No local player. Supply X Z, or player <peer-id> from the server console.");
            var p = Player.m_localPlayer.transform.position; return ManualRoadDraft.ParsePoint(p.x.ToString("R", CultureInfo.InvariantCulture), p.z.ToString("R", CultureInfo.InvariantCulture));
        }
        if (words.Length == 2 && words[0] == "player")
        {
            if (!long.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
                throw new ArgumentException("Use the connected player's numeric peer ID.");
            var peer = ZNet.instance.GetPeers().FirstOrDefault(p => p.m_uid == id);
            var character = peer == null || peer.m_characterID.IsNone() ? null : ZDOMan.instance.GetZDO(peer.m_characterID);
            if (character == null) throw new ArgumentException("That peer has no connected character. Nothing marked or built.");
            var p = character.GetPosition(); return ManualRoadDraft.ParsePoint(p.x.ToString("R", CultureInfo.InvariantCulture), p.z.ToString("R", CultureInfo.InvariantCulture));
        }
        if (words.Length != 2) throw new ArgumentException("Use X Z or player <peer-id>.");
        return ManualRoadDraft.ParsePoint(words[0], words[1]);
    }

    /// <summary>
    /// Runs a manual road's search off the main thread and hands its plan, or what it threw, back on the main thread
    /// (RoadLifecycleManager's per-frame tick, the generation's runner). Set by the plugin; unset (the unit suite), both at once.
    /// </summary>
    internal static Action<Func<ManualRoads.Plan>, Action<ManualRoads.Plan?, Exception?>>? OffMainThread;

    /// <summary>When a command runs, for the time a second run confirms the first in (ManualRoads.ConfirmWindow).</summary>
#if ROADS_TESTS
    internal static DateTime? NowForTests;
    private static DateTime Now => NowForTests ?? DateTime.UtcNow;
#else
    private static DateTime Now => DateTime.UtcNow;
#endif

    private static void SearchThen(Func<ManualRoads.Plan> search, Action<ManualRoads.Plan?, Exception?> done)
    {
        if (OffMainThread != null) { OffMainThread(search, done); return; }
        ManualRoads.Plan? plan = null; Exception? thrown = null;
        try { plan = search(); } catch (Exception ex) { thrown = ex; }
        done(plan, thrown);
    }

    /// <summary>Whether the command's own work changed the road network, whatever threw after.</summary>
    private sealed class Outcome { public bool Committed; }

    private static void Execute(Terminal.ConsoleEventArgs args, string operation)
    {
        var outcome = new Outcome();
        // A road is in the network once the grid's version moves, whatever throws after that.
        int versionBefore = RoadSpatialGrid.RoadNetworkVersion;
        try
        {
            if (!RoadLifecycleManager.HoldsTheNetwork) throw new InvalidOperationException("Run this command on the host or dedicated-server console.");
            if (ZDOMan.instance == null || ZNetScene.instance == null) throw new InvalidOperationException("The world is not ready.");
            string actor = Player.m_localPlayer == null ? "console" : "host";
            var draft = ManualRoads.Draft(actor);
            string[] words = args.Args.Skip(1).ToArray();
            // budget <steps>: the road's search budget, its staircases' in proportion (ManualRoads.SearchRules).
            int? budget = TakeBudget(ref words);
            // force: through zones players changed, as asked, with no second run (ManualRoads.Prepare).
            bool force = ManualRoads.EndsInForce(words);
            if (force) words = words.Take(words.Length - 1).ToArray();
            if (force && operation == "mark" && (words.Length != 1 || words[0] != "build"))
                throw new ArgumentException("force goes only with road_mark build.");
            if (budget != null && operation == "mark" && (words.Length != 1 || words[0] != "build"))
                throw new ArgumentException("budget goes only with road_mark build.");
            if (operation != "mark" || words.FirstOrDefault() == "build") RequireSoloBuild();
            RoadRules rules;
            IReadOnlyList<Vector2> points;
            ManualRoads.Location? location = null;
            bool clearDraft = false;
            if (operation == "mark")
            {
                if (words.Length == 0) throw new ArgumentException("Use road_mark add, list, undo, build, clear or cancel.");
                switch (words[0])
                {
                    case "add":
                        Vector2 mark = Position(words.Skip(1).ToArray());
                        ManualRoads.RefuseMark(mark); // Refused as it is made, not at road_mark build.
                        draft.Add(mark);
                        args.Context.AddString($"Mark {draft.Points.Count}: {draft.Command}"); return;
                    case "list":
                        if (words.Length != 1) throw new ArgumentException("Use road_mark list.");
                        for (int i = 0; i < draft.Points.Count; i++) args.Context.AddString($"{i + 1}: X={draft.Points[i].x:F2} Z={draft.Points[i].y:F2}");
                        args.Context.AddString(draft.Points.Count == 0 ? "No marks." : draft.Command); return;
                    case "undo":
                        if (words.Length != 1) throw new ArgumentException("Use road_mark undo.");
                        args.Context.AddString(draft.Undo() ? "Last mark removed." : "No marks."); return;
                    case "clear":
                        if (words.Length != 1) throw new ArgumentException("Use road_mark clear.");
                        draft.Clear(); args.Context.AddString("Marks cleared. Built roads are unchanged."); return;
                    case "cancel":
                        if (words.Length != 1) throw new ArgumentException("Use road_mark cancel.");
                        string asked = ManualRoads.CancelSaid;
                        args.Context.AddString(ManualRoads.CancelSearch() ? asked : "No manual road search is running."); return;
                    case "build":
                        if (words.Length != 1) throw new ArgumentException("Use road_mark build.");
                        rules = RoadRules.FromConfig().WithTheNetworksWear();
                        // The marks as they stand now: marks added while the search runs wait for the next build.
                        points = draft.Points.ToList();
                        if (points.Count > 0 && StagedIslands.ManualRoadRefusalOn(points[0]) is string waitingMark)
                            throw new InvalidOperationException(waitingMark);
                        if (points.Count > 0) SayIfNoNetwork(args, rules, points[0]);
                        clearDraft = true; break;
                    default: throw new ArgumentException("Use road_mark add, list, undo, build, clear or cancel.");
                }
            }
            else if (operation == "connect")
            {
                Vector2 at = Position(words);
                if (StagedIslands.ManualRoadRefusalOn(at) is string waitingConnect)
                    throw new InvalidOperationException(waitingConnect);
                // No network on this island: refused before anything is asked or searched.
                rules = RoadRules.FromConfig().WithTheNetworksWear();
                if (ManualRoads.NoNetworkOn(rules, at)) throw new InvalidOperationException(ManualRoads.NoNetworkSaid(connect: true));
                // Inside a location: the network is joined from the location, as the generator joins it, once asked twice.
                location = ManualRoads.LocationAt(at, rules);
                if (location != null && !ManualRoads.ConfirmLocation(actor, location, Now))
                {
                    string warning = ManualRoads.InsideLocationWarning(at, location);
                    args.Context.AddString(warning);
                    Log.LogInfo($"Manual road: {warning}");
                    return;
                }
                points = new[] { at };
            }
            else
            {
                points = ManualRoadDraft.ParsePath(words);
                rules = RoadRules.FromConfig().WithTheNetworksWear();
                if (points.Count > 0 && StagedIslands.ManualRoadRefusalOn(points[0]) is string waitingPath)
                    throw new InvalidOperationException(waitingPath);
                if (points.Count > 0) SayIfNoNetwork(args, rules, points[0]);
            }
            if (ManualRoads.Busy) { args.Context.AddString(ManualRoads.BusySaid); return; }
            bool connect = operation == "connect";
            void LaunchSearch()
            {
                var launched = new Outcome();
                bool launching = false;
                int beforeLaunch = RoadSpatialGrid.RoadNetworkVersion;
                try
                {
                    RequireSoloBuild();
                    // Asked now (every refusal before the search, on this thread); the start line printed; the search runs beside the
                    // game with the world held (RoadLifecycleManager.HoldsTheWorld), and its result is said on this thread when it ends.
                    ManualRoads.Request request = ManualRoads.BeginSearch(rules, points, connect, force, location, budget, args.Context.AddString);
                    launching = true;
                    args.Context.AddString(ManualRoads.SearchStarting(points, connect));
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    SearchThen(() => ManualRoads.SearchFor(request), (plan, thrown) =>
                    {
                        launching = false; // The callback can run inline in the command's try block.
                        if (ManualRoads.EndSearch()) { plan = null; thrown = new OperationCanceledException(); }
                        Log.LogInfo(FormattableString.Invariant($"Manual road: searched in {clock.Elapsed.TotalMilliseconds:F0} ms, the world held meanwhile."));
                        var searched = new Outcome();
                        int before = RoadSpatialGrid.RoadNetworkVersion;
                        try
                        {
                            if (thrown != null) Fail(args, thrown, searched, before);
                            else Complete(args, operation, plan!, draft, clearDraft, actor, searched);
                        }
                        catch (Exception ex) { Fail(args, ex, searched, before); }
                    });
                }
                catch (Exception ex)
                {
                    // A synchronous launch failure has no completion callback to release the world.
                    if (launching) ManualRoads.EndSearch();
                    Fail(args, ex, launched, beforeLaunch);
                }
            }
            ManualRoads.ValidateBeforeYield(rules, points, connect, location);
            OnceIslandsPause(args.Context.AddString, LaunchSearch, ex => Fail(args, ex, new Outcome(), RoadSpatialGrid.RoadNetworkVersion));
        }
        catch (Exception ex)
        {
            Fail(args, ex, outcome, versionBefore);
        }
    }

    /// <summary>road_path's and road_mark build's no-network warning (ManualRoads.NoNetworkOn, NoNetworkSaid), printed up front,
    /// before the search; the road is then planned as asked.</summary>
    private static void SayIfNoNetwork(Terminal.ConsoleEventArgs args, RoadRules rules, Vector2 at)
    {
        if (!ManualRoads.NoNetworkOn(rules, at)) return;
        string said = ManualRoads.NoNetworkSaid(connect: false);
        Log.LogInfo($"Manual road: {said}");
        args.Context.AddString(said);
    }

    /// <summary>Commits a planned road and says the result; the summary is the console's last line.</summary>
    private static void Complete(Terminal.ConsoleEventArgs args, string operation, ManualRoads.Plan plan, ManualRoadDraft draft, bool clearDraft, string actor, Outcome outcome)
    {
        if (plan.AlreadyConnected)
        {
            args.Context.AddString(plan.From != null ? $"{plan.From} is already served by a road. Nothing added." : "Already connected to a road on this island. Nothing added.");
            return;
        }
        RequireSoloBuild();
        // Into zones players changed only on purpose: the same command a second time, or force.
        if (!ManualRoads.ConfirmPlayerZones(actor, operation, plan, Now))
        { args.Context.AddString(ManualRoads.PlayerZonesWarning(plan.PlayerZones, built: false)); return; }
        // Not saved here: the commit marks the network changed, and the next world save writes it whole
        // (RoadLifecycleManager.OnPrepareSave).
        ManualRoads.Commit(plan, RoadRules.OfNetwork); outcome.Committed = true;
        if (clearDraft) { args.Context.AddString(draft.Command); draft.Clear(); }
        string built = operation == "connect"
            ? FormattableString.Invariant($"Road added: {plan.Length:F0} m from {(plan.From != null ? plan.From.ToString() : $"{plan.Start.x:F0}, {plan.Start.y:F0}")} to the network at ({plan.End.x:F0}, {plan.End.y:F0}){(plan.Refused.Count > 0 ? $", after {plan.Refused.Count} road(s) refused" : "")}.")
            : $"Road added: {plan.Length:F0} m.";
        Log.LogInfo($"Manual road: {built} Existing roads retained. Terrain applies as its zones and owners become ready; normal world saves preserve this addition.");
        // Warnings first, the summary last.
        if (plan.ExploredZonesWritten.Count > 0) args.Context.AddString(ManualRoads.ExploredZonesWarning(plan.ExploredZonesWritten));
        if (plan.PlayerZones.Count > 0) args.Context.AddString(ManualRoads.PlayerZonesWarning(plan.PlayerZones, built: true));
        if (StructureAppendQueue.Count > 0) args.Context.AddString($"Its bridges and staircases go out over the next moments, in {StructureAppendQueue.Count} zone(s).");
        args.Context.AddString(built);
    }

    /// <summary>One line to the console; only a defect carries its stack, and only in the log.</summary>
    private static void Fail(Terminal.ConsoleEventArgs args, Exception ex, Outcome outcome, int versionBefore)
    {
        outcome.Committed |= RoadSpatialGrid.RoadNetworkVersion != versionBefore;
        bool committed = outcome.Committed;
        bool cancelled = !committed && ex is OperationCanceledException;
        string said = committed ? $"Road was added; application needs attention: {ex.Message}. Do not repeat the build. Save/reload or revisit the affected zones to retry."
            : cancelled ? ManualRoads.CancelledSaid : $"Road not added: {ex.Message}";
        // A refusal or a cancel is said in one line; only a defect carries its stack.
        if (!committed && (cancelled || ManualRoads.IsRefusal(ex))) Log.LogInfo($"Manual road: {said}");
        else Log.LogWarning($"Manual road: {ex}");
        args.Context.AddString(said);
    }
}
