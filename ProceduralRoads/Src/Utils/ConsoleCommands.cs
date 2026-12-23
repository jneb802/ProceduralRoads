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
///   road_debug, road_debug_markers, road_debug_markers_clear, road_debug_log - the road points near you (developer)
/// </summary>
public static class ConsoleCommands
{
    /// <summary>PROCEDURALROADS_DEV_COMMANDS: register the developer commands (<see cref="RegisterDevCommands"/>,
    /// <see cref="StairCommands"/>, <see cref="LocationCommands"/>, <see cref="ViaductCommands"/>). Off by default.</summary>
    internal static readonly bool DevCommands = DebugSwitches.Flag("DEV_COMMANDS", false);

    private static bool s_commandsRegistered = false;
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;
    private static List<Minimap.PinData> s_modPins = new();
    private static List<GameObject> s_debugMarkers = new();

    internal static bool GenerationBusy(Terminal.ConsoleEventArgs args)
    {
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
        "road_generate " + ExistingWorldFirstLoad.CommandWords + (DevCommands ? " [" + ExistingWorldFirstLoad.ReplaceAllWord + "]" : "")
        + ": generate the whole road network on a world with none, also one explored before it had roads. On a world with a road "
        + "network it refuses: road_regen_islands builds the unexplored islands again." + RoadLifecycleManager.AsksFirstHelp
        + (DevCommands ? $" {ExistingWorldFirstLoad.ReplaceAllWord} (developer): replace the network whole." : "");

    /// <summary>road_regen_islands's help (RoadLifecycleManager.RegenerateIslands).</summary>
    private static string RegenIslandHelp =>
        "road_regen_islands [<x> <z>] [force]: build the roads of every unexplored island again (or only the island at x z), the "
        + "rest of the network kept as it is, then apply terrain to the loaded zones it may write. An island with an explored zone "
        + "or a manual road is never built again. Its locations are placed first, then its roads built, with the world held "
        + "still; it can take many minutes. It first lists what it would build again and keep:" + ManualRoads.RepeatHint("run it")
        + (DevCommands ? $" Developer: road_regen_islands [<x> <z>] {ExistingWorldFirstLoad.ReplaceAllWord} {ExistingWorldFirstLoad.CommandWords} clears all roads and builds only the island at your position (or at x z), explored or not." + RoadLifecycleManager.AsksFirstHelp : "");

    /// <summary>
    /// Register console commands. Called from Terminal.InitTerminal patch.
    /// </summary>
    public static void RegisterCommands()
    {
        if (s_commandsRegistered)
            return;

        new Terminal.ConsoleCommand("road_progress", "Read the owned road-generation phase and completed-island count", args =>
        {
            var p = RoadLifecycleManager.Progress;
            args.Context.AddString($"Road progress: run={p.RunId} phase={p.Phase} completed={p.Completed} total={p.Total} elapsed={p.ElapsedSeconds:F1}s frame={Time.frameCount}");
        });
        new Terminal.ConsoleCommand("road_staged", "Staged generation's queue: islands left, the island being built, failures",
            args => args.Context.AddString(StagedIslands.Status));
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
        RegisterPlayerExtensionCommands();
        if (DevCommands)
        {
            RegisterDevCommands();
            StairCommands.Register();
            LocationCommands.Register();
            ViaductCommands.Register();
            StairGalleryCommands.Register();
            LaidDumpCommands.Register();
        }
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

        s_commandsRegistered = true;
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug("Road console commands registered");
    }

    private static void RegisterPlayerExtensionCommands()
    {
        new Terminal.ConsoleCommand(
            "road_extend_status",
            "Show [PlayerRoadExtensions] status, limits, player/island quota usage, cooldown, and active Hoe surveyor state.",
            args =>
            {
                PlayerRoadSettings s = PlayerRoadSettings.Current.Sanitized();
                args.Context.AddString(string.Format(CultureInfo.InvariantCulture,
                    "PlayerRoadExtensions: Enabled={0}, MaxLen={1:F0} m, ChainCap={2:F0} m, MaxMarks={3}, PerPlayer={4:F0} m, PerIsland={5:F0} m, Cooldown={6} s, RequireStonecutter={7}, CostMult={8:F2}, YardExpiry={9} s, UndoWindow={10} s",
                    s.Enabled, s.MaxExtensionLength, s.MaxChainDepthFromGenerated, s.MaxGuideMarks,
                    s.MaxMetersPerPlayer, s.MaxMetersPerIsland, s.CooldownSeconds, s.RequireCraftingStation,
                    s.CostMultiplier, s.ConstructionYardExpirySeconds, s.PlayerUndoWindowSeconds));
                args.Context.AddString($"Committed player extensions: {PlayerRoadLedger.Count}, Pending server verifications: {PlayerRoadSync.PendingVerificationCount}");
                if (Player.m_localPlayer != null)
                {
                    Vector3 pos = Player.m_localPlayer.transform.position;
                    RoadExtensionApi.TryGetPlayerUsage(PlayerRoadSync.LocalPlayerId(), pos.x, pos.z,
                        out float usedP, out float remP, out float usedI, out float remI, out int cd);
                    args.Context.AddString(System.FormattableString.Invariant(
                        $"Local usage: player {usedP:F0} m (rem {(remP < 0 ? "inf" : $"{remP:F0} m")}), island {usedI:F0} m (rem {(remI < 0 ? "inf" : $"{remI:F0} m")}), cooldown {cd} s"));
                }
                args.Context.AddString($"Surveyor state: {PlayerRoadClientPlanner.State}, Mode={PlayerRoadClientPlanner.Mode}, Marks={PlayerRoadClientPlanner.Marks.Count}, Dots={PlayerRoadClientPlanner.PreviewDots.Count}" +
                    (PlayerRoadClientPlanner.Cost != null ? $", Length={PlayerRoadClientPlanner.LengthMeters:F0} m, Cost={PlayerRoadClientPlanner.Cost.FormatSummary()}" : "") +
                    (PlayerRoadClientPlanner.Refusal != null ? $", Refusal={PlayerRoadClientPlanner.Refusal.Message}" : ""));
            },
            isCheat: false,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);
    }
    
    /// <summary>The developer diagnostics (PROCEDURALROADS_DEV_COMMANDS): a road survey driven from the console (road_extend_preview), the road points near you (road_debug, road_debug_markers,
    /// road_debug_markers_clear, road_debug_log), the server's terrain bake, a zone's
    /// saved contents, the river crossings and bridges, and how locations meet their roads.</summary>
    private static void RegisterDevCommands()
    {
        new Terminal.ConsoleCommand(
            "road_extend_preview",
            "Console helper for Hoe Road Surveyor: road_extend_preview [mark [x z] | undo | clear | confirm | yard].",
            args =>
            {
                if (!PlayerRoadSettings.Current.Enabled)
                {
                    args.Context.AddString(RoadExtensionMessages.Disabled().Message);
                    return;
                }
                string action = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
                switch (action)
                {
                    case "mark":
                    {
                        Vector2 pt;
                        if (args.Length >= 4
                            && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                            && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                        {
                            pt = new Vector2(x, z);
                        }
                        else if (Player.m_localPlayer != null)
                        {
                            Vector3 p = Player.m_localPlayer.transform.position;
                            pt = new Vector2(p.x, p.z);
                        }
                        else
                        {
                            args.Context.AddString("No local player; supply x z.");
                            return;
                        }
                        bool ok = PlayerRoadClientPlanner.AddMark(pt, out string? feedback);
                        args.Context.AddString(ok
                            ? $"Added mark {PlayerRoadClientPlanner.Marks.Count} (mode {PlayerRoadClientPlanner.Mode}); state={PlayerRoadClientPlanner.State}."
                            : (feedback ?? "Could not add mark."));
                        return;
                    }
                    case "undo":
                        args.Context.AddString(PlayerRoadClientPlanner.UndoMark() ? "Removed the last survey stake." : "No survey stakes to remove.");
                        return;
                    case "clear":
                        PlayerRoadClientPlanner.Clear();
                        args.Context.AddString("Cleared road preview.");
                        return;
                    case "confirm":
                    case "yard":
                    {
                        Vector2? yardPt = null;
                        if (args.Length >= 4
                            && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float sx)
                            && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float sz))
                        {
                            yardPt = new Vector2(sx, sz);
                        }
                        else if (Player.m_localPlayer != null)
                        {
                            Vector3 p = Player.m_localPlayer.transform.position;
                            yardPt = new Vector2(p.x, p.z);
                        }
                        PlayerRoadClientPlanner.ConfirmCommit(useConstructionYard: action != "confirm", yardPt, out string msg);
                        args.Context.AddString(msg);
                        return;
                    }
                    case "findroad":
                    {
                        if (Player.m_localPlayer == null) { args.Context.AddString("No local player."); return; }
                        Vector3 p = Player.m_localPlayer.transform.position;
                        Vector2 p2 = new(p.x, p.z);
                        float bestSq = float.PositiveInfinity;
                        Vector2 best = default;
                        foreach (RoadSpatialGrid.LaidRoadRead r in RoadSpatialGrid.ReadLaidRoads())
                        {
                            for (int pi = 0; pi < r.Pieces.Count; pi++)
                            {
                                var pts = r.Pieces[pi];
                                for (int k = 0; k < pts.Length; k++)
                                {
                                    Vector2 pt2 = new(pts[k].x, pts[k].y);
                                    float dSq = (pt2 - p2).sqrMagnitude;
                                    if (dSq < bestSq) { bestSq = dSq; best = pt2; }
                                }
                            }
                        }
                        args.Context.AddString(float.IsPositiveInfinity(bestSq)
                            ? "No roads found."
                            : string.Format(CultureInfo.InvariantCulture, "Nearest road: ({0:F1}, {1:F1}) dist={2:F1}m", best.x, best.y, Mathf.Sqrt(bestSq)));
                        return;
                    }
                    case "plan":
                    {
                        if (args.Length >= 6
                            && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x1)
                            && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z1)
                            && float.TryParse(args[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float x2)
                            && float.TryParse(args[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float z2))
                        {
                            args.Context.AddString(PlayerRoadClientPlanner.DevPlanRoute(x1, z1, x2, z2));
                            return;
                        }
                        if (Player.m_localPlayer == null) { args.Context.AddString("No local player."); return; }
                        Vector3 p = Player.m_localPlayer.transform.position;
                        Vector2 pt = args.Length >= 4
                            && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float px)
                            && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float pz)
                            ? new Vector2(px, pz)
                            : new Vector2(p.x, p.z);
                        PlayerRoadClientPlanner.UpdateLiveTarget(pt, surveyorActive: true);
                        args.Context.AddString($"Primed live preview at ({pt.x:F1}, {pt.y:F1}); state={PlayerRoadClientPlanner.State}.");
                        return;
                    }
                    case "fill":
                    {
                        float pct = args.Length >= 3 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedPct)
                            ? Mathf.Clamp(parsedPct, 0f, 100f) : 100f;
                        args.Context.AddString(PlayerRoadClientPlanner.DevFillNearestYard(pct));
                        return;
                    }
                    case "open":
                        args.Context.AddString(PlayerRoadClientPlanner.DevOpenNearestYard(close: false));
                        return;
                    case "close":
                        args.Context.AddString(PlayerRoadClientPlanner.DevOpenNearestYard(close: true));
                        return;
                    case "expire":
                    {
                        if (Console.instance == null || !Console.instance.IsCheatsEnabled()) { args.Context.AddString("Enable devcommands first."); return; }
                        if (Player.m_localPlayer == null) { args.Context.AddString("No local player."); return; }
                        Vector3 p = Player.m_localPlayer.transform.position;
                        PlayerRoadConstructionYardComponent? nearest = null;
                        float bestSq = float.PositiveInfinity;
                        foreach (PlayerRoadConstructionYardComponent y in UnityEngine.Object.FindObjectsByType<PlayerRoadConstructionYardComponent>(FindObjectsSortMode.None))
                        {
                            float dSq = (y.transform.position - p).sqrMagnitude;
                            if (dSq < bestSq) { bestSq = dSq; nearest = y; }
                        }
                        if (nearest == null) { args.Context.AddString("No Construction Yard found."); return; }
                        ZNetView? nv = nearest.GetComponent<ZNetView>();
                        if (nv == null || !nv.IsValid()) { args.Context.AddString("Yard ZDO invalid."); return; }
                        int expSec = System.Math.Max(60, PlayerRoadSettings.Current.ConstructionYardExpirySeconds);
                        nv.GetZDO().Set(PlayerRoadConstructionYard.CreatedUtcHash, System.DateTimeOffset.UtcNow.ToUnixTimeSeconds() - expSec - 10L);
                        PlayerRoadSync.ForceExpirySweepNow();
                        args.Context.AddString("Forced expiry sweep on nearest Construction Yard.");
                        return;
                    }
                    default:
                        args.Context.AddString($"Preview: state={PlayerRoadClientPlanner.State}, mode={PlayerRoadClientPlanner.Mode}, marks={PlayerRoadClientPlanner.Marks.Count}, dots={PlayerRoadClientPlanner.PreviewDots.Count}" +
                            (PlayerRoadClientPlanner.Refusal != null ? $", refusal={PlayerRoadClientPlanner.Refusal.Message}" : ""));
                        return;
                }
            },
            isCheat: false,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_debug",
            "Show detailed road point info near player position (for debugging terrain issues)",
            (args) => { if (!GenerationBusy(args)) DebugRoadPoints(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        // road_debug_markers - Spawn interactable debug markers in current zone
        new Terminal.ConsoleCommand(
            "road_debug_markers",
            "Spawn interactable debug cubes above road points in current zone. Interact to see smoothing details.",
            (args) => { if (!GenerationBusy(args)) SpawnDebugMarkers(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        // road_debug_markers_clear - Remove all debug markers
        new Terminal.ConsoleCommand(
            "road_debug_markers_clear",
            "Remove all spawned debug markers.",
            (args) => { if (!GenerationBusy(args)) ClearDebugMarkers(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        // road_debug_log - Log debug info for all road points in radius (for underground/underwater points)
        new Terminal.ConsoleCommand(
            "road_debug_log",
            "Log debug info for all road points within radius. Usage: road_debug_log [radius=15]",
            (args) => { if (!GenerationBusy(args)) LogRoadPointsInRadius(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_owner",
            "Which road stored the road points near you or x z: road_owner [x z] [radius=10]. Generated and manual roads, their junction fills and start pads; staircases are not listed (structures, not road points). Kept only for a network generated in this process with PROCEDURALROADS_ROADS_LOG on, until the network is replaced (road_generate, road_regen_islands) or loaded.",
            args => RoadOwnerAt(args),
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);
        new Terminal.ConsoleCommand(
            "road_bake",
            "Road terrain the server writes for players without the mod: what it has written so far; road_bake again to go over every road zone of the current network once more (zones already carrying it are left alone); road_bake zone [x z] for what the server knows and would do about one zone (default: where you stand); road_bake vegetation for the road zones whose owed clearing would still remove vegetation, most first; road_bake find [x z [radius]] for road zones not generated yet near a point; road_bake server for the server's own zone machinery -- reference position, live zone count, and each peer's zone.",
            (args) =>
            {
                if (GenerationBusy(args)) return;
                if (args.Length > 1 && args[1] == "zone")
                {
                    Vector3 point = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
                    if (args.Length > 3 &&
                        float.TryParse(args[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(args[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
                        point = new Vector3(x, 0f, z);
                    args.Context.AddString(ServerTerrainBake.DescribeZone(point));
                    return;
                }
                if (args.Length > 1 && args[1] == "vegetation")
                {
                    int max = 5;
                    if (args.Length > 2 && int.TryParse(args[2], out int n))
                        max = n;
                    foreach (string line in ServerTerrainBake.FindVegetationOnRoads(max))
                        args.Context.AddString(line);
                    return;
                }
                if (args.Length > 1 && args[1] == "find")
                {
                    Vector3 from = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
                    float radius = 1000f;
                    if (args.Length > 3 &&
                        float.TryParse(args[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fx) &&
                        float.TryParse(args[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fz))
                        from = new Vector3(fx, 0f, fz);
                    if (args.Length > 4 &&
                        float.TryParse(args[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r))
                        radius = r;
                    foreach (string line in ServerTerrainBake.FindUngenerated(from, radius, 5))
                        args.Context.AddString(line);
                    return;
                }
                if (args.Length > 1 && args[1] == "server")
                {
                    foreach (string line in ServerTerrainBake.DescribeServer())
                        args.Context.AddString(line);
                    return;
                }
                if (args.Length > 1 && args[1] == "again")
                {
                    ServerTerrainBake.Requeue();
                    args.Context.AddString("Road zones queued again for the current network");
                }
                args.Context.AddString(ServerTerrainBake.StatusLine());
            },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_zone_report",
            "What one zone holds because of the roads, read from the saved data: its terrain compiler's fingerprint, its bridge pieces and its vegetation. road_zone_report [x z] (default: where you stand). The same zone written by a modded client and by the server should report the same thing.",
            (args) =>
            {
                if (GenerationBusy(args)) return;
                Vector3 point = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
                if (args.Length > 2 &&
                    float.TryParse(args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) &&
                    float.TryParse(args[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
                    point = new Vector3(x, 0f, z);
                foreach (string line in ZoneReport.Describe(point))
                    args.Context.AddString(line);
            },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_crossings",
            "List the river crossings (fords and bridges) of the road network nearest to you (road_crossings [count=10]).",
            (args) => { if (!GenerationBusy(args)) CrossingsCommand(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_bridges",
            "Bridges prototype: how many bridge pieces are planned and spawned, or road_bridges respawn to destroy every spawned bridge piece and spawn the current plans again -- into the zones this peer has loaded, and, on a server, into every planned zone the world has already generated. Zones not generated yet get theirs when they are. road_bridges respawn older does so only for the crossing sites an older bridge layout built, solving them again in this build's layout.",
            (args) => { if (!GenerationBusy(args)) BridgesCommand(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_bridge_repairs",
            "DIAGNOSTIC: the pieces the COMPLETE bridge at the crossing nearest a point has and the shipped one does not -- exactly what a player would replace to close it up: road_bridge_repairs <x> <z>. Nothing is placed; this only says where the missing pieces belong.",
            (args) => { if (!GenerationBusy(args)) BridgeRepairsCommand(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_location",
            "Inspect the closest location at <x> <z>: saved root, platform estimate and protected radius. Read-only.",
            args => InspectRoadLocation(args), isCheat: true);

        new Terminal.ConsoleCommand(
            "road_ends",
            "Compare each location's nearest road point with procedural terrain: road_ends [ring=8] [top=20]. Ring is a radius in metres. CSV also records loaded collision height where available; procedural deltas do not measure the visible rim.",
            (args) => { if (!GenerationBusy(args)) ReportRoadEnds(args); },
            isCheat: true,
            isNetwork: false,
            onlyServer: false,
            isSecret: false,
            allowInDevBuild: true);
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
        Log.LogDebug($"[road_pins] RoadsGenerated={RoadNetworkGenerator.RoadsGenerated}, RoadsLoadedFromZDO={RoadNetworkGenerator.RoadsLoadedFromZDO}, HasNetwork={RoadLifecycleManager.HasNetwork}");
        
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
        Log.LogDebug($"[road_pins] GetRoadStartPoints returned {roadStarts.Count} points");
        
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

    private static void InspectRoadLocation(Terminal.ConsoleEventArgs args)
    {
        if (args.Length != 3 || !float.TryParse(args[1], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(args[2], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float z) ||
            float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(z) || float.IsInfinity(z) ||
            ZoneSystem.instance == null || WorldGenerator.instance == null)
        { args.Context.AddString("Usage: road_location <x> <z> in a loaded world"); return; }
        ZoneSystem.LocationInstance? best = null; float distance = 64f;
        foreach (var locationInstance in ZoneSystem.instance.GetLocationList())
        {
            float d=Vector2.Distance(new Vector2(x,z),new Vector2(locationInstance.m_position.x,locationInstance.m_position.z));
            if (d < distance) { best=locationInstance; distance=d; }
        }
        if (best == null) { args.Context.AddString("No location within 64m"); return; }
        var centre=new Vector2(best.Value.m_position.x,best.Value.m_position.z);
        float? saved=LocationLevelling.PlacementHeightSource?.Invoke(centre);
        float baseHeight=LocationLevelling.CentreHeight(centre,WorldGenerator.instance);
        float? platform=LocationLevelling.PlatformHeight(baseHeight,LocationLevelling.OpsAt(centre));
        float? approach=LocationLevelling.ApproachHeight(baseHeight,LocationLevelling.OpsAt(centre));
        float radius=RoadLocationProtection.RadiusAt(centre,best.Value.m_location.m_exteriorRadius);
        args.Context.AddString($"Location {best.Value.m_location.m_prefab.name} at {centre}; savedRoot={saved?.ToString("F3") ?? "unknown"}; base={baseHeight:F3}; platform={platform?.ToString("F3") ?? "unknown"}; approach={approach?.ToString("F3") ?? "unknown"}; protectedRadius={radius:F2}");
    }

    private static void ReportRoadEnds(Terminal.ConsoleEventArgs args)
    {
        float ring = 8f;
        int top = 20;
        if ((args.Length > 1 && (!float.TryParse(args[1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out ring) ||
                float.IsNaN(ring) || float.IsInfinity(ring) || ring <= 0f)) ||
            (args.Length > 2 && (!int.TryParse(args[2], out top) || top < 0)))
        {
            args.Context.AddString("Usage: road_ends [positive ring radius in metres=8] [top>=0]");
            return;
        }

        if (ZoneSystem.instance == null || WorldGenerator.instance == null || !RoadSpatialGrid.IsInitialized)
        {
            args.Context.AddString("Error: world or road network not available");
            return;
        }

        var locations = new List<(string name, Vector3 position, float radius)>();
        foreach (var inst in ZoneSystem.instance.GetLocationList())
            locations.Add((inst.m_location.m_prefab.name, inst.m_position, inst.m_location.m_exteriorRadius));

        var rows = RoadEndReport.Compute(locations, ring, WorldGenerator.instance);

        string path = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "ProceduralRoads.ends.csv");
        var sb = new System.Text.StringBuilder("name,x,z,roadHeight,terrainAtEnd,ringMean,ringMin,ringMax,deltaEnd,deltaRing,sampleKind,ringRadius,locationX,locationZ,loadedGround,roadMinusLoadedGround\n");
        foreach (var r in rows)
        {
            bool loaded = NaturalGround.Live(new Vector3(r.Point.x, 0f, r.Point.y), out float ground);
            string liveGround = loaded ? ground.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) : "";
            string liveDelta = loaded ? (r.RoadHeight - ground).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) : "";
            sb.Append(System.FormattableString.Invariant($"{r.Name},{r.Point.x:F1},{r.Point.y:F1},{r.RoadHeight:F2},{r.TerrainAtEnd:F2},{r.RingMean:F2},{r.RingMin:F2},{r.RingMax:F2},{r.DeltaEnd:F2},{r.DeltaRing:F2},nearest-road-point/procedural,{r.RingRadius:F2},{r.LocationCentre.x:F1},{r.LocationCentre.y:F1},{liveGround},{liveDelta}\n"));
        }
        System.IO.File.WriteAllText(path, sb.ToString());

        args.Context.AddString($"{rows.Count} nearest road points -> {path}; worst {Mathf.Min(top, rows.Count)} by |road - ring mean|:");
        args.Context.AddString($"Ring radius {ring:F1} m. Terrain/ring are procedural samples, not final ground. Loaded collision height is recorded separately in the CSV where available.");
        for (int i = 0; i < Mathf.Min(top, rows.Count); i++)
        {
            var r = rows[i];
            args.Context.AddString($"  {r.Name} ({r.Point.x:F0},{r.Point.y:F0}) road={r.RoadHeight:F1} terrain={r.TerrainAtEnd:F1} ring={r.RingMean:F1} [{r.RingMin:F1}..{r.RingMax:F1}] dEnd={r.DeltaEnd:+0.0;-0.0} dRing={r.DeltaRing:+0.0;-0.0}");
        }
    }

    /// <summary>
    /// Debug road points near player position.
    /// Shows detailed info about road points, heights, and terrain.
    /// </summary>
    /// <summary>road_owner [x z] [radius]: <see cref="RoadOwners.Near"/>, said and logged.</summary>
    private static void RoadOwnerAt(Terminal.ConsoleEventArgs args)
    {
        float x, z, radius = 10f;
        int next = 1;
        if (args.Length >= 3 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
            && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
            next = 3;
        else if (Player.m_localPlayer is Player player) { x = player.transform.position.x; z = player.transform.position.z; }
        else { args.Context.AddString("road_owner: give x z (no local player)"); return; }
        if (args.Length > next && float.TryParse(args[next], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) && r > 0f) radius = r;
        if (!RoadLifecycleManager.HasNetwork) { args.Context.AddString("road_owner: no road network yet"); return; }
        if (!RoadOwners.Enabled) { args.Context.AddString("road_owner: no record (PROCEDURALROADS_ROADS_LOG is off)"); return; }
        var lines = RoadOwners.Near(x, z, radius);
        string head = string.Format(CultureInfo.InvariantCulture, "road_owner ({0:F1}, {1:F1}) within {2:F0} m: {3} piece(s) of {4} recorded",
            x, z, radius, lines.Count, RoadOwners.Count);
        args.Context.AddString(head);
        Log.LogInfo(head);
        foreach (string line in lines) { args.Context.AddString("  " + line); Log.LogInfo("  " + line); }
    }

    private static void DebugRoadPoints(Terminal.ConsoleEventArgs args)
    {
        Player player = Player.m_localPlayer;
        if (player == null)
        {
            args.Context.AddString("Error: No local player found");
            return;
        }

        Vector3 playerPos = player.transform.position;
        float searchRadius = 15f; // Search within 15m

        // Get zone info
        Vector2s zoneID = ZoneSystem.GetZone(playerPos);
        
        args.Context.AddString($"=== Road Debug at ({playerPos.x:F1}, {playerPos.z:F1}) ===");
        args.Context.AddString($"Zone: {zoneID}, Player altitude: {playerPos.y:F1}m");
        Log.LogInfo($"=== Road Debug at ({playerPos.x:F1}, {playerPos.z:F1}) ===");
        Log.LogInfo($"Zone: {zoneID}, Player altitude: {playerPos.y:F1}m");

        // Get terrain height at player position
        float terrainHeight = 0f;
        if (WorldGenerator.instance != null)
        {
            terrainHeight = NaturalGround.ForDiagnostics(playerPos.x, playerPos.z, WorldGenerator.instance);
            args.Context.AddString($"Natural ground at position: {terrainHeight:F2}m");
            Log.LogInfo($"Natural ground at position: {terrainHeight:F2}m");
        }

        // Get road points near player
        var nearbyPoints = RoadSpatialGrid.GetRoadPointsNearPosition(playerPos, searchRadius);
        
        if (nearbyPoints.Count == 0)
        {
            args.Context.AddString($"No road points within {searchRadius}m");
            Log.LogInfo($"No road points within {searchRadius}m");
            return;
        }

        args.Context.AddString($"Found {nearbyPoints.Count} road points within {searchRadius}m:");
        Log.LogInfo($"Found {nearbyPoints.Count} road points within {searchRadius}m:");

        // Calculate statistics
        float minHeight = float.MaxValue;
        float maxHeight = float.MinValue;
        float sumHeight = 0f;
        
        foreach (var rp in nearbyPoints)
        {
            if (rp.h < minHeight) minHeight = rp.h;
            if (rp.h > maxHeight) maxHeight = rp.h;
            sumHeight += rp.h;
        }
        
        float avgHeight = sumHeight / nearbyPoints.Count;
        float heightSpread = maxHeight - minHeight;

        args.Context.AddString($"Height stats: min={minHeight:F2}m, max={maxHeight:F2}m, spread={heightSpread:F2}m, avg={avgHeight:F2}m");
        Log.LogDebug($"Height stats: min={minHeight:F2}m, max={maxHeight:F2}m, spread={heightSpread:F2}m, avg={avgHeight:F2}m");

        // Show closest points with details
        int showCount = System.Math.Min(10, nearbyPoints.Count);
        args.Context.AddString($"Closest {showCount} points:");
        Log.LogInfo($"Closest {showCount} points:");
        
        Vector2 playerPos2D = new Vector2(playerPos.x, playerPos.z);
        
        for (int i = 0; i < showCount; i++)
        {
            var rp = nearbyPoints[i];
            float dist = Vector2.Distance(rp.p, playerPos2D);
            float localTerrain = WorldGenerator.instance != null 
                ? NaturalGround.ForDiagnostics(rp.p.x, rp.p.y, WorldGenerator.instance)
                : 0f;
            float delta = rp.h - localTerrain;
            
            string info = $"  [{i}] pos=({rp.p.x:F1},{rp.p.y:F1}) dist={dist:F1}m h={rp.h:F2}m terrain={localTerrain:F2}m delta={delta:F2}m";
            args.Context.AddString(info);
            Log.LogInfo(info);
        }

        // Check for height discontinuities (large height changes between adjacent points)
        // Sort by X then Z to find neighbors
        var sortedByPos = nearbyPoints.OrderBy(p => p.p.x).ThenBy(p => p.p.y).ToList();
        
        float maxGradient = 0f;
        int discontinuities = 0;
        
        for (int i = 0; i < sortedByPos.Count - 1; i++)
        {
            var p1 = sortedByPos[i];
            var p2 = sortedByPos[i + 1];
            float posDist = Vector2.Distance(p1.p, p2.p);
            
            if (posDist > 0 && posDist < 3f) // Only check nearby points
            {
                float gradient = FloatBits.Abs(p2.h - p1.h) / posDist;
                if (gradient > maxGradient) maxGradient = gradient;
                if (gradient > 0.5f) discontinuities++; // More than 0.5m per 1m = steep
            }
        }

        args.Context.AddString($"Max gradient: {maxGradient:F2}m/m, steep transitions: {discontinuities}");
        Log.LogInfo($"Max gradient: {maxGradient:F2}m/m, steep transitions: {discontinuities}");

        // Diagnosis hints
        if (heightSpread > 3f)
        {
            args.Context.AddString("WARNING: Large height spread - possible intersection of different roads");
            Log.LogInfo("Large height spread - possible intersection of different roads");
        }
        if (maxGradient > 0.5f)
        {
            args.Context.AddString("WARNING: Steep gradient detected - may cause terrain cliffs");
            Log.LogInfo("Steep gradient detected - may cause terrain cliffs");
        }
        if (nearbyPoints.Count < 5)
        {
            args.Context.AddString("NOTE: Few road points - may be edge of road path");
            Log.LogInfo("Few road points - may be edge of road path");
        }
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
        string? bad = ExistingWorldFirstLoad.ReadCommand(args.Args.Skip(1).ToArray(), DevCommands, out ExistingWorldRoads? answer, out bool force,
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

    /// <summary>road_crossings [count] lists the river crossings nearest the player.</summary>
    private static void CrossingsCommand(Terminal.ConsoleEventArgs args)
    {
        if (!RoadLifecycleManager.HasNetwork)
        {
            args.Context.AddString("Error: No roads available. Run 'road_generate' first.");
            return;
        }

        IReadOnlyList<RoadCrossing> crossings = RoadNetworkGenerator.GetRoadCrossings();
        args.Context.AddString($"{crossings.Count} river crossing(s) on the roads.");
        if (crossings.Count == 0)
            return;

        int count = 10;
        if (args.Length > 1 && int.TryParse(args[1], out int requested))
            count = requested;
        Vector3 here = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
        Vector2 here2 = new Vector2(here.x, here.z);
        foreach (RoadCrossing site in crossings.OrderBy(c => Vector2.Distance(c.Center, here2)).Take(count))
        {
            args.Context.AddString(
                $"  ({site.Center.x:F0},{site.Center.y:F0}) {Vector2.Distance(site.Center, here2):F0} m away: {site.Kind}{(site.Style != FordStyle.None ? " " + site.Style : "")}, {site.Width:F0} m wide " +
                $"from ({site.FromBank.x:F1},{site.FromBank.y:F1}) to ({site.ToBank.x:F1},{site.ToBank.y:F1}), " +
                $"bed {site.WaterLevel - site.RiverbedHeight:F1} m deep, fairway {site.FairwayWidth:F0} m, " +
                // Pier height, not water depth, is what decides whether vanilla
                // support can reach the deck. The two differ a lot: a 2.3 m deep
                // channel between high banks carries a 12 m structure.
                $"{(site.Kind == CrossingKind.Bridge && WorldGenerator.instance != null ? $"pier {BridgeLayout.PierHeight(site, WorldGenerator.instance):F1} m, " : "")}" +
                $"{BridgeStructures.PiecesAt(site, RoadRules.OfNetwork)} pieces" +
                $"{(WorldGenerator.instance != null ? ", kit " + BridgeStructures.KitFor(site, WorldGenerator.instance, RoadRules.OfNetwork) : "")}");
        }
    }

    /// <summary>road_bridges reports the plans; road_bridges respawn destroys every
    /// spawned bridge piece and spawns the current plans again into the loaded
    /// zones (fixture iteration); road_bridges respawn older, only the sites an
    /// older layout built.</summary>
    private static void BridgesCommand(Terminal.ConsoleEventArgs args)
    {
        if (!RoadLifecycleManager.HasNetwork)
        {
            args.Context.AddString("Error: No roads available. Run 'road_generate' first.");
            return;
        }

        if (args.Length > 1 && args[1] == "respawn")
        {
            bool older = args.Length > 2 && args[2] == "older";
            int stale = older ? BuiltBridges.OlderLayout().Count : 0;
            (int destroyed, int zones) = StructurePlacement.RespawnFromPlans(RoadRules.OfNetwork, older);
            args.Context.AddString((older ? $"{stale} site(s) built by a layout older than {BridgeLayout.LayoutVersion}: " : "") +
                $"Destroyed {destroyed} bridge pieces; spawned the current plans into {zones} zone(s). Zones the world has not generated yet get theirs when it does.");
            return;
        }

        List<RoadCrossing> sites = BridgeLayout.DistinctSites(RoadNetworkGenerator.GetRoadCrossings());
        args.Context.AddString(
            $"{sites.Count} crossing site(s), " +
            $"{StructurePlans.TotalPlannedPieces} pieces planned across {StructurePlans.PlannedZoneCount} zone(s), {StructurePlans.SpawnedZones.Count} zone(s) spawned. road_crossings lists them.");
    }

    /// <summary>
    /// What is intentionally missing from a bridge, as coordinates.
    ///
    /// The bridges ship ruined on purpose -- piers outlive decks, a navigation
    /// gap stays clear for boats -- and the claim that goes with that is that a
    /// player can put the missing pieces back with ordinary vanilla ones and
    /// get a continuous, aligned crossing. This command is how that claim is
    /// checked in a running game rather than argued about: it prints the
    /// difference between the completed layout and the shipped one.
    ///
    /// Deterministic, and deliberately computed from the PLAN rather than from
    /// what is standing: two runs on the same world and seed print the same
    /// list, whether or not anything has since decayed or been built.
    /// </summary>
    private static void BridgeRepairsCommand(Terminal.ConsoleEventArgs args)
    {
        if (!RoadLifecycleManager.HasNetwork)
        {
            args.Context.AddString("Error: No roads available. Run 'road_generate' first.");
            return;
        }
        if (WorldGenerator.instance == null)
        {
            args.Context.AddString("Error: no world");
            return;
        }

        Vector2 at;
        if (!ManualRoadCommands.TryTypedPoint(args, "Usage: road_bridge_repairs <x> <z>", out Vector2? typed)) return;
        if (typed is Vector2 point)
            at = point;
        else if (Player.m_localPlayer != null)
            at = new Vector2(Player.m_localPlayer.transform.position.x, Player.m_localPlayer.transform.position.z);
        else
        {
            args.Context.AddString("Usage: road_bridge_repairs <x> <z>");
            return;
        }

        List<RoadCrossing> sites = BridgeLayout.DistinctSites(RoadNetworkGenerator.GetRoadCrossings());
        if (sites.Count == 0)
        {
            args.Context.AddString("No crossings on this network.");
            return;
        }

        RoadCrossing site = sites.OrderBy(c => Vector2.Distance(c.Center, at)).First();
        int seed = WorldGenerator.instance.GetSeed();
        if (site.Kind == CrossingKind.Bridge && BridgeStructures.KitFor(site, WorldGenerator.instance, RoadRules.OfNetwork) == BridgeStructures.Kit.DvergrViaduct)
        {
            // The railed kits' repair diagnostic does not describe a viaduct.
            args.Context.AddString("The nearest crossing is a Dvergr viaduct: " + DvergrViaduct.Describe(site, WorldGenerator.instance, RoadRules.OfNetwork) +
                $"; {DvergrViaduct.Solve(site, WorldGenerator.instance, seed, RoadRules.OfNetwork).Count} of {DvergrViaduct.SolveComplete(site, WorldGenerator.instance, seed, RoadRules.OfNetwork).Count} pieces stand.");
            return;
        }
        if (BridgeStructures.KitFor(site, WorldGenerator.instance, RoadRules.OfNetwork) == BridgeStructures.Kit.DvergrWood)
        {
            // The railed kits' repair diagnostic describes their own plates and poles, not the Dvergr pier's planks and piles.
            args.Context.AddString("The nearest crossing is a Dvergr wood bridge: " + DvergrWoodBridge.Describe(site, WorldGenerator.instance) +
                $"; {DvergrWoodBridge.Solve(site, WorldGenerator.instance, seed, RoadRules.OfNetwork).Count} of {DvergrWoodBridge.SolveComplete(site, WorldGenerator.instance, seed, RoadRules.OfNetwork).Count} pieces stand.");
            return;
        }
        BridgeStructures.Kit? kit = BridgeStructures.KitFor(site, WorldGenerator.instance, RoadRules.OfNetwork);
        BridgeLayout.RailedKit? railed = BridgeStructures.RailedKitOf(kit);
        if (railed == null && kit != BridgeStructures.Kit.Stone)
        {
            args.Context.AddString($"The nearest crossing is a {site.Kind}{(site.Style != FordStyle.None ? " " + site.Style : "")} laid as road: no pieces to repair.");
            return;
        }
        List<StructurePiece> complete = BridgeStructures.SolveComplete(site, WorldGenerator.instance, seed, RoadRules.OfNetwork);
        List<StructurePiece> shipped = BridgeStructures.PiecesOf(site, WorldGenerator.instance, seed, RoadRules.OfNetwork);

        (float dropFrom, float dropTo) = BridgeLayout.BankDrop(site, WorldGenerator.instance);
        (bool nearLands, bool farLands) = BridgeLayout.StairRunsLand(site, WorldGenerator.instance, RoadRules.OfNetwork);
        args.Context.AddString(
            $"Crossing ({site.Center.x:F0},{site.Center.y:F0}) {site.Kind}{(site.Style != FordStyle.None ? " " + site.Style : "")}, " +
            $"{site.Width:F2} m wide, level deck, bank drop {dropFrom:F2}/{dropTo:F2} m, " +
            $"built {BridgeLayout.BuiltLength(site.Width):F2} m over {BridgeLayout.Bays(site.Width)} bay(s) " +
            $"of {BridgeLayout.StationSpacing():F3} m, deck {BridgeLayout.DeckHalfWidth * 2f:F0} m wide, " +
            $"from ({site.FromBank.x:F2},{site.FromBank.y:F2}) to ({site.ToBank.x:F2},{site.ToBank.y:F2}).");
        if (!nearLands || !farLands)
            args.Context.AddString($"STAIRS UNLANDED: near={(nearLands ? "ok" : "above ground")} far={(farLands ? "ok" : "above ground")} " +
                $"-- an end no road meets that a walker cannot step off onto the ground (StructureEnds.WalksOntoItsRoad).");
        // A site with no turnable line keeps the bearing the router priced --
        // better an off-grid bridge than a road over open water -- but then
        // NONE of its pieces can be replaced by an ordinary hammer, which is
        // exactly what this command is for. Say so before listing them.
        float siteHeading = BridgeLayout.YawDegrees(site.Direction);
        if (!BridgeLayout.HeadingIsPlaceable(siteHeading))
            args.Context.AddString($"HEADING NOT PLACEABLE: this crossing stands at {siteHeading:F2} deg, and the vanilla hammer " +
                $"turns only in {BridgeLayout.PlaceableHeadingStep} deg steps. No admissible line reached land on both banks here, " +
                "so the crossing kept the bearing the router priced. The pieces below are NOT hand-replaceable at this site.");
        int gap = 0, ruined = 0;
        List<string> lines = new();
        foreach (StructurePiece piece in complete)
        {
            if (shipped.Any(b => b.Prefab == piece.Prefab && Vector3.Distance(b.Position, piece.Position) < 0.05f))
                continue;
            // Two reasons a piece is missing, reported apart: the navigation
            // gap is left open on purpose for boats, the rest is ruin.
            // The stone kit's complete plan leaves its river opening open too (BridgeLayout.StoneNavigationBays).
            bool inGap = railed != null && BridgeLayout.InRailedNavigationGap(site, WorldGenerator.instance, railed, site.Along(new Vector2(piece.Position.x, piece.Position.z)));
            if (inGap) gap++; else ruined++;
            lines.Add(string.Format(CultureInfo.InvariantCulture,
                "REPAIR {0} {1} {2:F3} {3:F3} {4:F3} yaw={5:F2} pitch={6:F2} why={7}",
                lines.Count + 1, piece.Prefab, piece.Position.x, piece.Position.y, piece.Position.z,
                piece.YawDegrees, piece.PitchDegrees, inGap ? "gap" : "ruin"));
        }
        args.Context.AddString($"Completed: {complete.Count} pieces. Shipped: {shipped.Count}. Missing: {lines.Count} ({gap} in the navigation gap, {ruined} ruin).");
        foreach (string line in lines)
            args.Context.AddString(line);
        int n = lines.Count;
        args.Context.AddString($"OK: BRIDGE_REPAIRS {n} piece(s) to replace");
    }

    /// <summary>road_regen_islands [x z] [force] (RoadLifecycleManager.RegenerateIslands); the developer's replaceall form clears all
    /// roads and builds only the island at x z (or the player's), explored or not.</summary>
    private static void RegenerateIslandHere(Terminal.ConsoleEventArgs args)
    {
        const string usage = "Usage: road_regen_islands [<x> <z>] [force]";
        string? bad = ExistingWorldFirstLoad.ReadCommand(args.Args.Skip(1).ToArray(), DevCommands, out ExistingWorldRoads? answer, out bool force,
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


    /// <summary>
    /// Spawn debug markers above road points in the current zone.
    /// </summary>
    private static void SpawnDebugMarkers(Terminal.ConsoleEventArgs args)
    {
        Player player = Player.m_localPlayer;
        if (player == null)
        {
            args.Context.AddString("Error: No local player found");
            return;
        }

        if (!RoadSpatialGrid.IsInitialized)
        {
            args.Context.AddString("Error: Road network not initialized");
            return;
        }

        Vector3 playerPos = player.transform.position;
        Vector2s zoneID = ZoneSystem.GetZone(playerPos);

        var roadPoints = RoadSpatialGrid.GetRoadPointsInZone(zoneID);
        if (roadPoints.Count == 0)
        {
            args.Context.AddString($"No road points in current zone {zoneID}");
            return;
        }

        args.Context.AddString($"Spawning {roadPoints.Count} debug markers in zone {zoneID}...");

        // Clear any existing markers first
        ClearDebugMarkersInternal();

        int spawnedCount = 0;
        int debugInfoCount = 0;

        foreach (var rp in roadPoints)
        {
            // Create a primitive cube
            GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.name = $"RoadDebugMarker_{rp.p.x:F0}_{rp.p.y:F0}";
            
            // Position above the road surface
            marker.transform.position = new Vector3(rp.p.x, rp.h + 0.5f, rp.p.y);
            marker.transform.localScale = new Vector3(0.3f, 0.3f, 0.3f);
            
            // Set material to white - just modify the existing material's color
            var renderer = marker.GetComponent<Renderer>();
            if (renderer != null && renderer.material != null)
            {
                renderer.material.color = Color.white;
            }
            
            // Add the debug marker component
            var debugMarker = marker.AddComponent<RoadPointDebugMarker>();
            debugMarker.RoadPointPosition = rp.p;
            debugMarker.RoadPointHeight = rp.h;
            
            // Try to get debug info for this point
            if (RoadSpatialGrid.TryGetDebugInfo(rp.p, out var debugInfo))
            {
                debugMarker.DebugInfo = debugInfo;
                debugInfoCount++;
            }
            else
            {
                // Create minimal debug info if not available (e.g., loaded from ZDO)
                debugMarker.DebugInfo = new RoadPointDebugInfo
                {
                    PointIndex = -1,
                    TotalPoints = -1,
                    OriginalHeight = rp.h,
                    SmoothedHeight = rp.h,
                    ActualWindowSize = 0
                };
            }
            
            s_debugMarkers.Add(marker);
            spawnedCount++;
        }

        args.Context.AddString($"Spawned {spawnedCount} markers ({debugInfoCount} with full debug info)");
        if (!RoadSpatialGrid.RecordPointDebugInfo)
            args.Context.AddString("Smoothing details are kept only for roads generated with PROCEDURALROADS_ROAD_POINT_DEBUG=1");
        args.Context.AddString("Interact with markers (E) to see smoothing calculation details");
        args.Context.AddString("Use 'road_debug_markers_clear' to remove them");
    }

    /// <summary>
    /// Clear all debug markers.
    /// </summary>
    private static void ClearDebugMarkers(Terminal.ConsoleEventArgs args)
    {
        int count = ClearDebugMarkersInternal();
        args.Context.AddString($"Removed {count} debug markers");
    }

    /// <summary>
    /// Internal method to clear debug markers.
    /// </summary>
    private static int ClearDebugMarkersInternal()
    {
        int count = s_debugMarkers.Count;
        foreach (var marker in s_debugMarkers)
        {
            if (marker != null)
            {
                Object.Destroy(marker);
            }
        }
        s_debugMarkers.Clear();
        return count;
    }

    /// <summary>
    /// Log debug info for all road points within a radius around the player.
    /// Useful for diagnosing underground/underwater road points that can't be clicked.
    /// </summary>
    private static void LogRoadPointsInRadius(Terminal.ConsoleEventArgs args)
    {
        var player = Player.m_localPlayer;
        if (player == null)
        {
            args.Context.AddString("Error: No local player found");
            return;
        }

        if (!RoadSpatialGrid.IsInitialized)
        {
            args.Context.AddString("Error: Road network not initialized");
            return;
        }

        float radius = 15f;
        // Read as road_ends reads its ring: invariant culture, a finite positive number.
        if (args.Length > 1 && (!float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out radius) ||
            !ManualRoadDraft.IsFinite(radius) || radius <= 0f))
        {
            args.Context.AddString("Usage: road_debug_log [positive radius in metres=15]");
            return;
        }

        Vector3 playerPos = player.transform.position;
        Vector2 playerPos2D = new Vector2(playerPos.x, playerPos.z);
        Vector2s zoneID = ZoneSystem.GetZone(playerPos);

        // Every zone the radius reaches (RoadConstants.ZonesWithin), each point once though a wide one is gathered by two zones.
        List<RoadSpatialGrid.RoadPoint> nearbyPoints = new List<RoadSpatialGrid.RoadPoint>();
        var seen = new HashSet<Vector2>();
        var (x0, x1, y0, y1) = RoadConstants.ZonesWithin(playerPos2D, radius);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                foreach (var rp in RoadSpatialGrid.GetRoadPointsInZone(new Vector2s(x, y)))
                    if (Vector2.Distance(rp.p, playerPos2D) <= radius && seen.Add(rp.p)) nearbyPoints.Add(rp);

        if (nearbyPoints.Count == 0)
        {
            args.Context.AddString($"No road points found within {radius}m");
            return;
        }

        // Sort by distance
        nearbyPoints.Sort((a, b) => Vector2.Distance(a.p, playerPos2D).CompareTo(Vector2.Distance(b.p, playerPos2D)));

        args.Context.AddString($"=== Road Points within {radius}m (found {nearbyPoints.Count}) ===");
        
        StringBuilder sb = new StringBuilder();
        sb.AppendLine($"\n=== Road Points Debug Log at ({playerPos.x:F0}, {playerPos.z:F0}) ===");
        sb.AppendLine($"Player altitude: {playerPos.y:F1}m, Zone: {zoneID}");
        sb.AppendLine();

        int logged = 0;
        int maxToLog = 20; // Limit output

        foreach (var rp in nearbyPoints)
        {
            float dist = Vector2.Distance(rp.p, playerPos2D);
            
            // Get current terrain height for comparison (both raw and blended). Raw on purpose: the row shows the
            // point biome's height beside the rendered one, so a gap between them can be seen.
            float rawTerrain = WorldGenerator.instance is WorldGenerator wgRaw ? NaturalGround.PointBiomeFormula(rp.p.x, rp.p.y, wgRaw) : 0f;
            float blendedTerrain = WorldGenerator.instance != null 
                ? NaturalGround.ForDiagnostics(rp.p.x, rp.p.y, WorldGenerator.instance) 
                : 0f;
            float deviation = rp.h - blendedTerrain;
            
            bool hasDebugInfo = RoadSpatialGrid.TryGetDebugInfo(rp.p, out var debugInfo);

            if (logged < maxToLog)
            {
                sb.AppendLine($"[{logged}] pos=({rp.p.x:F1},{rp.p.y:F1}) dist={dist:F1}m");
                sb.AppendLine($"    Road height: {rp.h:F2}m");
                sb.AppendLine($"    Raw terrain: {rawTerrain:F2}m, Blended terrain: {blendedTerrain:F2}m");
                sb.AppendLine($"    Deviation from blended: {deviation:F2}m");
                
                if (hasDebugInfo)
                {
                    sb.AppendLine($"    Original (at generation): {debugInfo.OriginalHeight:F2}m, Window size: {debugInfo.ActualWindowSize}");
                }
                else
                {
                    sb.AppendLine($"    (No generation debug info available)");
                }
                sb.AppendLine();
                logged++;
            }
        }

        sb.AppendLine($"Summary: {nearbyPoints.Count} points logged");
        if (!RoadSpatialGrid.RecordPointDebugInfo)
            sb.AppendLine("Generation details are kept only for roads generated with PROCEDURALROADS_ROAD_POINT_DEBUG=1");

        // Log to BepInEx
        Log.LogInfo(sb.ToString());

        args.Context.AddString($"Logged {logged} points (see BepInEx console for details)");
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
