using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BepInEx.Logging;
using HarmonyLib;
using Splatform;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Console commands for road generation and debugging.
/// Commands:
///   road_generate - Generate roads for existing worlds
///   road_pins - Place pins at road start points
///   road_islands - Detect and display islands with map pins
///   road_clearpins - Remove all pins added by this mod
/// </summary>
public static partial class ConsoleCommands
{
    private static bool s_commandsRegistered = false;
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;
    private static List<Minimap.PinData> s_modPins = new();

    internal static bool GenerationBusy(Terminal.ConsoleEventArgs args)
    {
        if (RoadLifecycleManager.LoadingNetwork) { args.Context.AddString(RoadLifecycleManager.StillLoading); return true; }
        if (!RoadLifecycleManager.IsGenerating) return false;
        args.Context.AddString("Road generation is in progress; use road_progress.");
        return true;
    }

    /// <summary>The game's ManualRoads.TellPlayers: one message to every peer and the host's own player (the game's ShowMessage
    /// RPC, top left; a vanilla client shows it too), sent once per call, and logged.</summary>
    private static void ShowToPlayers(string text)
    {
        Log.LogInfo($"Manual road, told the players: {text}");
        ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.Everybody, "ShowMessage", (int)MessageHud.MessageType.TopLeft, text);
    }

    /// <summary>road_generate's help, its confirm said by its owner (RoadLifecycleManager.AsksFirstHelp).</summary>
    private static string GenerateHelp =>
        "road_generate " + ExistingWorldFirstLoad.CommandWords + (DevBuild.Commands ? " [" + ExistingWorldFirstLoad.ReplaceAllWord + "]" : "")
        + ": generate the whole road network on a world with none, also one explored before it had roads. On a world with a road "
        + "network it refuses: road_regen_islands builds the unexplored islands again." + RoadLifecycleManager.AsksFirstHelp
        + (DevBuild.Commands ? $" {ExistingWorldFirstLoad.ReplaceAllWord} (developer): replace the network whole." : "");

    /// <summary>road_regen_islands's help (RoadLifecycleManager.RegenerateIslands).</summary>
    private static string RegenIslandHelp =>
        "road_regen_islands [<x> <z>] [force]: build the roads of every unexplored island again (or only the island at x z), the "
        + "rest of the network kept as it is, then apply terrain to the loaded zones it may write. An island with an explored zone "
        + "or a manual road is never built again. Its locations are placed first, then its roads built, with the world held "
        + "still; it can take many minutes. It first lists what it would build again and keep:" + ManualRoads.RepeatHint("run it")
        + (DevBuild.Commands ? $" Developer: road_regen_islands [<x> <z>] {ExistingWorldFirstLoad.ReplaceAllWord} {ExistingWorldFirstLoad.CommandWords} clears all roads and builds only the island at your position (or at x z), explored or not." + RoadLifecycleManager.AsksFirstHelp : "");

    /// <summary>
    /// Register console commands. Called from Terminal.InitTerminal patch.
    /// </summary>
    public static void RegisterCommands()
    {
        if (s_commandsRegistered)
            return;

        new Terminal.ConsoleCommand("road_progress", "Read the owned road-generation phase, completed-island count, and active staged summary", args =>
        {
            var p = RoadLifecycleManager.Progress;
            args.Context.AddString($"Road progress: run={p.RunId} phase={p.Phase} completed={p.Completed} total={p.Total} elapsed={p.ElapsedSeconds:F1}s frame={Time.frameCount}");
            if (RoadLifecycleManager.HoldsTheNetwork)
            {
                RoadGenerationStatusSnapshot snap = RoadGenerationStatusSync.CaptureLocal();
                if (RoadGenerationStatus.FormatProgressSummaryLine(snap) is string detail)
                    args.Context.AddString(detail);
            }
            else
            {
                RoadGenerationStatusSync.RequestForConsole(snap =>
                {
                    if (RoadGenerationStatus.FormatProgressSummaryLine(snap) is string detail)
                        args.Context.AddString(detail);
                });
            }
        });
        new Terminal.ConsoleCommand("road_status", "Detailed road generation progress: completed/left islands, active island stages, workers, RAM, and terrain bake (works on server and multiplayer clients)", args =>
        {
            if (!RoadLifecycleManager.HoldsTheNetwork)
                args.Context.AddString("Requesting road generation status from server...");
            RoadGenerationStatusSync.RequestForConsole(snap =>
            {
                foreach (string line in RoadGenerationStatus.FormatConsoleDetailed(snap))
                    args.Context.AddString(line);
            });
        });
        new Terminal.ConsoleCommand("road_staged", "Staged generation's queue: islands left, active islands, worker/RAM state, and failures", args =>
        {
            if (RoadLifecycleManager.HoldsTheNetwork)
            {
                args.Context.AddString(StagedIslands.Status);
                RoadGenerationStatusSnapshot snap = RoadGenerationStatusSync.CaptureLocal();
                if (snap.Kind == RoadGenerationStatusKind.StagedBackground || snap.Kind == RoadGenerationStatusKind.StagedPreparing)
                {
                    List<string> detail = RoadGenerationStatus.FormatConsoleDetailed(snap);
                    for (int i = 1; i < detail.Count; i++)
                        args.Context.AddString(detail[i]);
                }
            }
            else
            {
                args.Context.AddString("Requesting staged generation status from server...");
                RoadGenerationStatusSync.RequestForConsole(snap =>
                {
                    foreach (string line in RoadGenerationStatus.FormatConsoleDetailed(snap))
                        args.Context.AddString(line);
                });
            }
        });
        new Terminal.ConsoleCommand("road_topology", "[all] Show the road topology this peer answers other mods from (the server's copy on a client)", args =>
        {
            RoadTopology? t = RoadTopologyService.Current;
            string source = RoadLifecycleManager.HoldsTheNetwork ? "server" : "client copy";
            if (t == null) { args.Context.AddString($"Road topology ({source}): none. Revision {RoadTopologyService.Revision}."); return; }
            List<int> sizes = t.ComponentSizes();
            args.Context.AddString($"Road topology ({source}) {t.Hash:x16}: network {t.NetworkVersion}, revision {RoadTopologyService.Revision}, " +
                $"{t.PointCount} points, {t.Components} connected network(s) (largest {string.Join(", ", sizes.GetRange(0, Mathf.Min(5, sizes.Count)))}), " +
                $"{t.AccessCount} location(s) with a road end, {t.Bytes.Length} bytes.");
            if (args.Length < 2 || args[1] != "all") return;
            foreach ((int component, int points, Vector2 min, Vector2 max) in t.ComponentExtents())
                args.Context.AddString(System.FormattableString.Invariant(
                    $"  network {component}: {points} points, x {min.x:F0}..{max.x:F0}, z {min.y:F0}..{max.y:F0}"));
            foreach ((int zoneX, int zoneZ, Vector3 road, int component) in t.LocationAccesses())
                args.Context.AddString(System.FormattableString.Invariant(
                    $"  location in zone ({zoneX}, {zoneZ}): road end at ({road.x:F1}, {road.y:F1}, {road.z:F1}) on network {component}"));
            foreach ((int component, int other, float distance, Vector2 at, float rise) in t.NearestOtherComponents(40f))
                args.Context.AddString(System.FormattableString.Invariant(
                    $"  network {component} comes within {distance:F1} m of network {other} at ({at.x:F1}, {at.y:F1}), {rise:+0.0;-0.0} m in height"));
            foreach ((Vector2 a, Vector2 b, bool aFound, bool bFound) in t.UnjoinedLinks)
                args.Context.AddString(System.FormattableString.Invariant(
                    $"  link ({a.x:F1}, {a.y:F1}) {(aFound ? "on road" : "NO ROAD")} -> ({b.x:F1}, {b.y:F1}) {(bFound ? "on road" : "NO ROAD")}"));
        });
        new Terminal.ConsoleCommand("road_topology_nearest", "[radius] The road nearest the player in the road topology: route, centre, heading, width", args =>
        {
            Player? player = Player.m_localPlayer;
            if (player == null) { args.Context.AddString("No local player."); return; }
            float radius = args.Length > 1 && float.TryParse(args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r) ? r : 32f;
            Vector3 at = player.transform.position;
            if (!RoadTravelApi.TryFindRoad(at, radius, out string route, out Vector3 point, out Vector3 direction, out float width))
            { args.Context.AddString($"No road within {radius:F0} m (topology ready: {RoadTravelApi.Ready})."); return; }
            float across = Utils.DistanceXZ(at, point);
            args.Context.AddString(System.FormattableString.Invariant(
                $"Road {route}: centre ({point.x:F2}, {point.y:F2}, {point.z:F2}), heading ({direction.x:F3}, {direction.z:F3}), width {width:F2}, {across:F2} m across from the player."));
        });
        ManualRoadCommands.Register();
        ManualRoadCommands.OffMainThread = ManualRoads.RunOffMainThread;
        ManualRoads.TellPlayers = ShowToPlayers;
        DevBuild.RegisterCommands();
        new Terminal.ConsoleCommand(
            "road_regen_islands",
            RegenIslandHelp,
            (args) => { if (!GenerationBusy(args)) RegenerateIslandHere(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: true,
            isSecret: false,
            allowInDevBuild: true);

        // road_islands - Detect and visualize islands
        new Terminal.ConsoleCommand(
            "road_islands",
            "Detect the islands road generation uses and place map pins at their centers",
            (args) => { if (!GenerationBusy(args)) DetectAndShowIslands(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        // road_generate - Generate roads for existing worlds
        new Terminal.ConsoleCommand(
            "road_generate",
            GenerateHelp,
            (args) => { if (!GenerationBusy(args)) GenerateRoadsCommand(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: true,
            isSecret: false,
            allowInDevBuild: true);

        // road_pins - Show road start points on map
        new Terminal.ConsoleCommand(
            "road_pins",
            "Place map pins at the start point of each generated road.",
            (args) => { if (!GenerationBusy(args)) ShowRoadStartPins(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        // road_clearpins - Remove all pins added by this mod
        new Terminal.ConsoleCommand(
            "road_clearpins",
            "Remove all map pins added by ProceduralRoads commands.",
            (args) => { if (!GenerationBusy(args)) ClearAllModPins(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_bridge_jobs",
            "Bridge jobs diagnostics and admin recovery: road_bridge_jobs [open|claimed|completed|restored|all], road_bridge_jobs report, road_bridge_jobs eval <jobId>, road_bridge_jobs complete <jobId>, road_bridge_jobs restore <jobId|all> [force]. eval, complete and restore run on the host or server console only; complete and restore act as the server, whichever mod claimed the job.",
            (args) => { if (!GenerationBusy(args)) BridgeJobsCommand(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        s_commandsRegistered = true;
        DevBuild.Say("Road console commands registered");
    }

    /// <summary>
    /// Detect islands and place map pins to visualize them.
    /// </summary>
    private static void DetectAndShowIslands(Terminal.ConsoleEventArgs args)
    {
        // Check prerequisites
        if (WorldGenerator.instance == null)
        {
            args.Context.AddString("Error: WorldGenerator not available. Are you in a world?");
            return;
        }
        
        if (Minimap.instance == null)
        {
            args.Context.AddString("Error: Minimap not available");
            return;
        }
        
        args.Context.AddString("Detecting islands as road generation does...");
        
        // Run detection
        var islands = IslandDetector.DetectRoadIslands(RoadRules.FromConfig());
        
        if (islands.Count == 0)
        {
            args.Context.AddString("No islands detected!");
            return;
        }
        
        args.Context.AddString($"Found {islands.Count} islands:");
        
        // Create pins for each island
        int pinCount = 0;
        foreach (var island in islands)
        {
            string summary = IslandDetector.GetIslandSummary(island);
            args.Context.AddString($"  {summary}");
            Log.LogInfo(summary);
            
            // Add pin at island center
            Vector3 pinPos = new Vector3(island.Center.x, 0, island.Center.y);
            string pinName = $"Island {island.Id} ({island.ApproxArea/1000000:F1}km²)";
            
            var pin = Minimap.instance.AddPin(pinPos, Minimap.PinType.Icon3, pinName, false, false, 0L, PlatformUserID.None);
            if (pin != null)
            {
                s_modPins.Add(pin);
                pinCount++;
            }
        }
        
        args.Context.AddString($"Added {pinCount} map pins. Use 'road_clearpins' to remove them.");
        args.Context.AddString("Open map (M) to see island locations.");
    }
    
    /// <summary>
    /// Show road start points on the map.
    /// </summary>
    private static void ShowRoadStartPins(Terminal.ConsoleEventArgs args)
    {
        // Debug: show current state
        DevBuild.Say($"[road_pins] RoadsGenerated={RoadNetworkGenerator.RoadsGenerated}, RoadsLoadedFromZDO={RoadNetworkGenerator.RoadsLoadedFromZDO}, HasNetwork={RoadLifecycleManager.HasNetwork}");
        
        if (!RoadLifecycleManager.HasNetwork)
        {
            args.Context.AddString("Error: No roads available. Run 'road_generate' first.");
            return;
        }

        if (Minimap.instance == null)
        {
            args.Context.AddString("Error: Minimap not available");
            return;
        }

        var roadStarts = RoadNetworkGenerator.GetRoadStartPoints();
        DevBuild.Say($"[road_pins] GetRoadStartPoints returned {roadStarts.Count} points");
        
        if (roadStarts.Count == 0)
        {
            args.Context.AddString("No road start points recorded.");
            return;
        }

        int pinCount = 0;
        foreach (var start in roadStarts)
        {
            Vector3 pinPos = new Vector3(start.position.x, 0, start.position.y);
            var pin = Minimap.instance.AddPin(pinPos, Minimap.PinType.Icon0, start.label, false, false, 0L, PlatformUserID.None);
            if (pin != null)
            {
                s_modPins.Add(pin);
                pinCount++;
            }
        }

        args.Context.AddString($"Added {pinCount} road start pins. Use 'road_clearpins' to remove them.");
    }

    /// <summary>
    /// Clear all pins added by this mod.
    /// </summary>
    private static void ClearAllModPins(Terminal.ConsoleEventArgs args)
    {
        if (Minimap.instance == null)
        {
            args.Context.AddString("Error: Minimap not available");
            return;
        }

        int count = s_modPins.Count;
        foreach (var pin in s_modPins)
        {
            if (pin != null)
            {
                Minimap.instance.RemovePin(pin);
            }
        }
        s_modPins.Clear();

        args.Context.AddString($"Removed {count} pins.");
    }

    /// <summary>
    /// Generate roads for an existing world that was created before the mod was installed, or regenerate them.
    /// </summary>
    private static void GenerateRoadsCommand(Terminal.ConsoleEventArgs args)
    {
        // Check prerequisites
        if (WorldGenerator.instance == null)
        {
            args.Context.AddString("Error: WorldGenerator not available. Are you in a world?");
            return;
        }

        if (ZoneSystem.instance == null)
        {
            args.Context.AddString("Error: ZoneSystem not available. Are you in a world?");
            return;
        }

        Log.LogInfo("Manual road generation triggered via console command");
        // As at load: locations placed before their roads, over frames, then the roads built by workers. This command
        // returns at once; the panel and road_progress show how it goes, and the console hears how it ended.
        // The run says how it starts (RoadLifecycleManager.StartText), or why not.
        const string usage = "Usage: road_generate " + ExistingWorldFirstLoad.CommandWords;
        string? bad = ExistingWorldFirstLoad.ReadCommand(args.Args.Skip(1).ToArray(), DevBuild.Commands, out ExistingWorldRoads? answer, out bool force,
            out bool replaceAll, out List<string> rest);
        if (bad == null && rest.Count > 0) bad = $"unknown word '{rest[0]}'";
        if (bad != null)
        {
            args.Context.AddString($"{usage}: {bad}");
            return;
        }
        if (RoadLifecycleManager.GenerateOverNetworkRefused(replaceAll) is string overNetwork)
        {
            args.Context.AddString(overNetwork);
            return;
        }
        if (RoadLifecycleManager.BeginForOperator(RoadRules.FromConfig(), null, args.Context.AddString, command: "road_generate", force: force, answer: answer) is string refused)
            args.Context.AddString(refused);
    }

    /// <summary>road_bridge_jobs [open|claimed|completed|restored|all] | report | eval &lt;jobId&gt; | complete &lt;jobId&gt; | restore &lt;jobId|all&gt; [force].</summary>
    private static void BridgeJobsCommand(Terminal.ConsoleEventArgs args)
    {
        if (!RoadLifecycleManager.HasNetwork)
        {
            args.Context.AddString("Error: No roads available. Run 'road_generate' first.");
            return;
        }
        string sub = args.Length >= 2 ? args[1].Trim().ToLowerInvariant() : "all";
        if (sub == "report")
        {
            // The network's bridge-job settings (saved with its jobs); the required names as the next generation reads them.
            RoadRules reportRules = RoadRules.FromConfig() with { BridgeJobs = BridgeJobRegistry.Config };
            BridgeJobRegistry.CutoffReport? report = BridgeJobRegistry.BuildLiveCutoffReport(reportRules);
            if (report == null)
            {
                args.Context.AddString("Road topology is not ready yet; run again once topology finishes building.");
                return;
            }
            foreach (string line in report.FormatLines())
                args.Context.AddString(line);
            return;
        }
        if (sub == "eval")
        {
            if (args.Length < 3)
            {
                args.Context.AddString("Usage: road_bridge_jobs eval <jobId>");
                return;
            }
            string jobId = args[2].Trim();
            if (!RoadLifecycleManager.HoldsTheNetwork)
            {
                args.Context.AddString("Error: bridge evaluation runs only on the server/host.");
                return;
            }
            if (!BridgeJobRegistry.TryGet(jobId, out BridgeJobRecord? job) || job == null)
            {
                args.Context.AddString($"Error: unknown bridge job '{jobId}'.");
                return;
            }
            if (!BridgeJobEvaluator.TryEvaluateLive(job, out BridgeEvaluationResult eval))
            {
                args.Context.AddString($"Cannot evaluate {jobId}: {eval.Summary}");
                return;
            }
            args.Context.AddString($"Bridge job {jobId}: {eval.Summary}");
            foreach (string slice in eval.SliceLines)
                args.Context.AddString("  " + slice);
            return;
        }
        if (sub == "complete")
        {
            if (args.Length < 3)
            {
                args.Context.AddString("Usage: road_bridge_jobs complete <jobId>");
                return;
            }
            string jobId = args[2].Trim();
            if (BridgeJobRegistry.TryComplete(jobId, "", "admin", out string reason, admin: true))
                args.Context.AddString($"Completed bridge job {jobId}. Topology will rebuild automatically.");
            else
                args.Context.AddString($"Failed to complete {jobId}: {reason}");
            return;
        }
        if (sub == "restore")
        {
            if (args.Length < 3)
            {
                args.Context.AddString("Usage: road_bridge_jobs restore <jobId|all> [force]");
                return;
            }
            string target = args[2].Trim();
            bool force = args.Length >= 4 && string.Equals(args[3].Trim(), "force", System.StringComparison.OrdinalIgnoreCase);
            if (string.Equals(target, "all", System.StringComparison.OrdinalIgnoreCase))
            {
                int restored = 0, failed = 0;
                foreach (BridgeJobRecord rec in BridgeJobRegistry.UncompletedSnapshot())
                {
                    if (BridgeJobEvaluator.TryRestoreBridgeLive(rec.JobId, "", force, out string reason, admin: true))
                        restored++;
                    else
                    {
                        failed++;
                        args.Context.AddString($"  skipped {rec.JobId}: {reason}");
                    }
                }
                args.Context.AddString($"Restored {restored} bridge job(s) ({failed} skipped).");
                return;
            }
            if (BridgeJobEvaluator.TryRestoreBridgeLive(target, "", force, out string restoreReason, admin: true))
                args.Context.AddString($"Restored bridge job {target}. Topology will rebuild automatically.");
            else
                args.Context.AddString($"Failed to restore {target}: {restoreReason}");
            return;
        }

        bool filter = sub != "all";
        BridgeJobStatus filterStatus = BridgeJobStatus.Open;
        if (filter && !BridgeJobRegistry.TryParseStatus(sub, out filterStatus))
        {
            args.Context.AddString("Usage: road_bridge_jobs [open|claimed|completed|restored|all] | report | eval <jobId> | complete <jobId> | restore <jobId|all> [force]");
            return;
        }

        List<BridgeJobRecord> all = BridgeJobRegistry.Snapshot();
        int shown = 0;
        args.Context.AddString($"BridgeJobs ready={RoadBridgeJobsApi.Ready} revision={RoadBridgeJobsApi.Revision} linkRev={BridgeJobRegistry.LinkRevision} total={all.Count}");
        foreach (BridgeJobRecord rec in all)
        {
            if (filter && rec.Status != filterStatus) continue;
            shown++;
            string biomeName = ((Heightmap.Biome)rec.Biome).ToString();
            string assignee = rec.AssigneeId.Length > 0 ? $" assignee={rec.AssigneeId} ({rec.OwnerModGuid})" : "";
            args.Context.AddString(string.Format(CultureInfo.InvariantCulture,
                "  {0} ({1:F0},{2:F0}) {3} {4} {5:F1}m prio={6} status={7} kit={8}{9}",
                rec.JobId, rec.Center.x, rec.Center.z, biomeName, rec.CrossingType, rec.SpanMeters,
                rec.Priority, BridgeJobRegistry.StatusToken(rec.Status), rec.Kit, assignee));
        }
        if (shown == 0)
            args.Context.AddString($"  (no {sub} bridge jobs)");
    }

    /// <summary>road_regen_islands [x z] [force] (RoadLifecycleManager.RegenerateIslands); the developer's replaceall form clears all
    /// roads and builds only the island at x z (or the player's), explored or not.</summary>
    private static void RegenerateIslandHere(Terminal.ConsoleEventArgs args)
    {
        const string usage = "Usage: road_regen_islands [<x> <z>] [force]";
        string? bad = ExistingWorldFirstLoad.ReadCommand(args.Args.Skip(1).ToArray(), DevBuild.Commands, out ExistingWorldRoads? answer, out bool force,
            out bool replaceAll, out List<string> rest);
        if (bad == null && rest.Count != 0 && rest.Count != 2) bad = "give both x and z, or neither";
        if (bad == null && answer != null && !replaceAll) bad = $"unknown word '{answer}'";
        if (bad != null)
        {
            args.Context.AddString($"{usage}: {bad}");
            return;
        }
        Vector2? typed = null;
        try { if (rest.Count == 2) typed = ManualRoadDraft.ParsePoint(rest[0], rest[1]); }
        catch (System.ArgumentException e) { args.Context.AddString($"{usage}: {e.Message}"); return; }
        Vector3? at = typed is Vector2 point ? new Vector3(point.x, 0f, point.y) : null;
        RoadRules rules = RoadRules.FromConfig();
        if (!replaceAll)
        {
            if (RoadLifecycleManager.RegenerateIslands(rules, args.Context.AddString, "road_regen_islands", force, at: at) is string notRun)
                args.Context.AddString(notRun);
            return;
        }

        // The developer's form: the island at x z, or at the player, replaces the whole network.
        if (at == null && Player.m_localPlayer != null) at = Player.m_localPlayer.transform.position;
        if (at is not Vector3 pos)
        {
            args.Context.AddString("No local player; use road_regen_islands <x> <z> " + ExistingWorldFirstLoad.ReplaceAllWord);
            return;
        }
        if (RoadLifecycleManager.BeginForOperator(rules, pos, args.Context.AddString, command: "road_regen_islands " + ExistingWorldFirstLoad.ReplaceAllWord,
                force: force, answer: answer, islands: RoadNetworkGenerator.IslandSet.There(pos, keepTheRest: false)) is string refused)
            args.Context.AddString(refused);
        else
            args.Context.AddString($"Regenerating the island at ({pos.x:F0},{pos.z:F0}), replacing the whole network.");
    }
}

/// <summary>
/// Harmony patch to register console commands when Terminal initializes.
/// </summary>
[HarmonyPatch(typeof(Terminal), nameof(Terminal.InitTerminal))]
public static class Terminal_InitTerminal_Patch
{
    [HarmonyPostfix]
    public static void Postfix()
    {
        ConsoleCommands.RegisterCommands();
    }
}
