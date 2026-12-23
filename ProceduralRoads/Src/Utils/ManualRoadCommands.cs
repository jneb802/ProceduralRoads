using System.Collections.Generic;
using System;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Only local host/server-console commands. No client mutation RPC.</summary>
public static class ManualRoadCommands
{
    private static BepInEx.Logging.ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    // Clients keep their first topology for the session. Check on the main thread both before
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
        new Terminal.ConsoleCommand("road_undo", "Safe commit undo of manual/player road commits: road_undo list [user <id>] [near [x z] [radius]] | last | <commit-id> | user <id>. Reverts road points, procedural structure ZDOs (never player pieces), terrain, and captured vegetation/rocks, and syncs live clients. Host or server admin.", ExecuteUndo, isCheat: false);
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

        public ParsedUndoCommand(UndoActionKind kind, int commitId = 0, string? userFilter = null, Vector2? nearPoint = null, float nearRadius = RoadNetworkCommitLog.DefaultNearRadius)
        {
            Kind = kind; CommitId = commitId; UserFilter = userFilter; NearPoint = nearPoint; NearRadius = nearRadius;
        }
    }

    internal const string UndoUsage = "Usage: road_undo list [user <creatorId>] [near [x z] [radius]] | road_undo last | road_undo <commit-id> | road_undo user <creatorId>";

    internal static ParsedUndoCommand ParseUndoArgs(string[] words, Vector2? callerPos)
    {
        if (words == null || words.Length == 0)
            return new ParsedUndoCommand(UndoActionKind.List);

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
            return new ParsedUndoCommand(UndoActionKind.RevertLast);

        if (string.Equals(head, "user", StringComparison.OrdinalIgnoreCase))
        {
            if (words.Length != 2 || string.IsNullOrWhiteSpace(words[1]))
                throw new ArgumentException("Specify a creator ID: road_undo user <creatorId>");
            return new ParsedUndoCommand(UndoActionKind.RevertUser, userFilter: words[1]);
        }

        string idToken = head.StartsWith("#", StringComparison.Ordinal) ? head.Substring(1) : head;
        if (words.Length == 1 && int.TryParse(idToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
            return new ParsedUndoCommand(UndoActionKind.RevertId, commitId: parsed);

        throw new ArgumentException(UndoUsage);
    }

    internal static void RunUndoOnServer(string[] words, Vector2? callerPos, Action<string> addLine)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) throw new InvalidOperationException("Run this command on the host, dedicated-server console, or as a server admin.");
        if (RoadLifecycleManager.IsGenerating || ManualRoads.Busy) throw new InvalidOperationException("Road generation or manual road planning is in progress.");

        ParsedUndoCommand cmd = ParseUndoArgs(words, callerPos);
        if (cmd.Kind == UndoActionKind.List)
        {
            foreach (string line in RoadNetworkCommitLog.FormatCommitList(cmd.UserFilter, cmd.NearPoint, cmd.NearRadius))
                addLine(line);
            return;
        }

        if (cmd.Kind == UndoActionKind.RevertUser)
        {
            bool anyReverted = RoadNetworkCommitLog.TryRevertByCreator(cmd.UserFilter!, RoadRules.OfNetwork, out List<RevertResult> revertedList, out string msg);
            if (anyReverted)
            {
                RoadNetworkSync.PublishAsync();
                Log.LogInfo($"[UNDO] {msg}");
                addLine(msg);
            }
            else
            {
                Log.LogInfo($"[UNDO] refused user '{cmd.UserFilter}': {msg}");
                addLine($"Undo refused: {msg}");
            }
            return;
        }

        int targetId;
        if (cmd.Kind == UndoActionKind.RevertLast)
        {
            NetworkDeltaCommit? latest = RoadNetworkCommitLog.LatestRevertibleManualCommit();
            if (latest == null) { addLine("No revertible manual road commit found."); return; }
            targetId = latest.CommitId;
        }
        else
        {
            targetId = cmd.CommitId;
        }

        if (!RoadNetworkCommitLog.TryRevertCommit(targetId, RoadRules.OfNetwork, out RevertResult reverted, out string error))
        {
            addLine($"Undo refused: {error}");
            Log.LogInfo($"[UNDO] refused commit #{targetId}: {error}");
            return;
        }
        RoadNetworkSync.PublishAsync();
        string summary = string.Format(CultureInfo.InvariantCulture,
            "Reverted commit #{0} ({1}) via revert #{2}: {3} point record(s) removed, {4} raised point(s) restored, {5} procedural structure piece(s) removed, {6} vegetation restored, {7} rock(s) restored, {8} loaded zone(s) updated (network v{9} -> v{10}).",
            reverted.TargetCommitId, reverted.TargetLabel, reverted.RevertCommitId,
            reverted.RemovedPoints, reverted.RestoredHeights, reverted.DestroyedZdos,
            reverted.RestoredVegetation, reverted.RestoredRocks, reverted.ZonesUpdated,
            reverted.ParentVersion, reverted.PostVersion);
        Log.LogInfo($"[UNDO] {summary}");
        addLine(summary);
    }

    internal static void ExecuteUndo(Terminal.ConsoleEventArgs args)
    {
        try
        {
            string[] words = args.Args.Skip(1).ToArray();
            Vector2? callerPos = Player.m_localPlayer != null
                ? new Vector2(Player.m_localPlayer.transform.position.x, Player.m_localPlayer.transform.position.z)
                : null;
            if (!RoadLifecycleManager.HoldsTheNetwork)
            {
                if (SendRemoteUndo != null)
                {
                    SendRemoteUndo(words, callerPos);
                    return;
                }
                throw new InvalidOperationException("Run this command on the host, dedicated-server console, or as a server admin.");
            }
            RunUndoOnServer(words, callerPos, args.Context.AddString);
        }
        catch (Exception ex)
        {
            args.Context.AddString($"Undo failed: {ex.Message}");
            Log.LogWarning($"[UNDO] {ex}");
        }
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

    /// <summary>The point a command is given as its first two words, "&lt;x&gt; &lt;z&gt;", read as every typed coordinate is
    /// (<see cref="ManualRoadDraft.ParsePoint"/>: invariant culture, finite, inside the world), or null where it is given
    /// fewer words (the command then acts where the player stands). False, with the reason printed after
    /// <paramref name="usage"/>, where the two words are no such point.</summary>
    internal static bool TryTypedPoint(Terminal.ConsoleEventArgs args, string usage, out Vector2? point)
    {
        point = null;
        if (args.Length < 3) return true;
        try { point = ManualRoadDraft.ParsePoint(args[1], args[2]); return true; }
        catch (ArgumentException e) { args.Context.AddString($"{usage}: {e.Message}"); return false; }
    }

    /// <summary>
    /// Runs a manual road's search off the main thread and hands its plan, or what it threw, back on the main thread
    /// (RoadLifecycleManager's per-frame tick, the generation's runner). Set by the plugin; unset (the unit suite), both at once.
    /// </summary>
    internal static Action<Func<ManualRoads.Plan>, Action<ManualRoads.Plan?, Exception?>>? OffMainThread;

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
                        args.Context.AddString(ManualRoads.CancelSearch() ? ManualRoads.CancelAsked : "No manual road search is running."); return;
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
                if (location != null && !ManualRoads.ConfirmLocation(actor, location, DateTime.UtcNow))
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
            if (ManualRoads.Busy) { args.Context.AddString(ManualRoads.SearchBusy); return; }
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
            if (OffMainThread != null)
            {
                if (StagedIslands.PauseForManualRoad() is string pausing)
                {
                    args.Context.AddString(pausing);
                    ManualRoads.WaitForStaged(LaunchSearch, ex => Fail(args, ex, new Outcome(), RoadSpatialGrid.RoadNetworkVersion));
                    return;
                }
            }
            else StagedIslands.PauseAndDrainForManualRoad();
            LaunchSearch();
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
        if (!ManualRoads.ConfirmPlayerZones(actor, operation, plan, DateTime.UtcNow))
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
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        StructurePlacement.ApplyPendingAppends();
        if (StructureAppendQueue.Count > 0) args.Context.AddString($"Bridge additions pending in {StructureAppendQueue.Count} zone(s).");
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
