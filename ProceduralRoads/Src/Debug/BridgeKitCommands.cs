using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Developer console commands for inspecting, validating, previewing and showing parametric bridge &amp; viaduct kits
/// (<see cref="ParametricBridgeKits"/>): <c>road_bridge_kits</c>, <c>road_bridge_validate</c>, <c>road_bridge_preview</c> and
/// <c>road_bridge_gallery</c> (<see cref="BridgeKitGallery"/>). Registered only with PROCEDURALROADS_DEV_COMMANDS on
/// (<see cref="DevBuild.Commands"/>).
/// </summary>
public static class BridgeKitCommands
{
    private static readonly int PreviewTagHash = "ProceduralRoads_BridgePreview".GetStableHashCode();
    private static readonly List<(string KitId, string Prefab, ZDOID Id)> s_previewTracked = new();

    public static void Register()
    {
        new Terminal.ConsoleCommand(
            "road_bridge_kits",
            "List all registered parametric bridge & viaduct kits (role, biomes, span/clearance limits, source). Pass 'reload' to re-ensure built-in kits.",
            RunKits,
            isCheat: true,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_bridge_validate",
            "road_bridge_validate <kitId> [suite | --profile flat|sloped|ruin|stairs|short_stairs|diagonal|navgap|offcenter|underdeck|deep|maxspan | length clearance navGap]: run BuriedPieces + SupportGraph + contract validation",
            RunValidate,
            isCheat: true,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_bridge_preview",
            "road_bridge_preview <kitId|check|clear> [length=36] [clearance=8]: spawn a bridge/viaduct kit in front of the player for visual inspection (or 'check'/'clear')",
            RunPreview,
            isCheat: true,
            onlyServer: true,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "road_bridge_gallery",
            "Every registered bridge kit side by side, each over a channel of its own: road_bridge_gallery level [all|<biome>|nordic|community|regular|higharch|viaduct|<kitId>] [x z] " +
            "shapes the lanes as a manual road (saved with the roads); road_bridge_gallery lay [again] lays each kit on that ground; " +
            "road_bridge_gallery check says which stood the game's support check; road_bridge_gallery clear. Host only.",
            BridgeKitGallery.RunCommand,
            isCheat: true,
            onlyServer: true,
            allowInDevBuild: true);
    }

    private static void Say(Terminal.ConsoleEventArgs args, string line)
    {
        args.Context.AddString(line);
        ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogInfo("[BRIDGE_KITS] " + line);
    }

    private static void RunKits(Terminal.ConsoleEventArgs args)
    {
        try
        {
            if (args.Length > 1 && string.Equals(args[1], "reload", StringComparison.OrdinalIgnoreCase))
            {
                BridgeKits.BuiltInCustomBridgeKits.EnsureRegistered();
            }
            foreach (string line in BridgeKitValidator.FormatKitList())
                Say(args, line);
        }
        catch (Exception ex)
        {
            Say(args, "ERROR: road_bridge_kits: " + ex.Message);
        }
    }

    private static void RunValidate(Terminal.ConsoleEventArgs args)
    {
        try
        {
            if (args.Length < 2)
            {
                Say(args, "Usage: road_bridge_validate <kitId> [suite | --profile <flat|sloped|ruin|stairs|short_stairs|diagonal|navgap|offcenter|underdeck|deep|maxspan> [length] [clearance] [navGap] | [length=36] [clearance=8] [navGap=0]]");
                return;
            }
            string kitId = args[1];

            if (args.Length > 2 && string.Equals(args[2], "suite", StringComparison.OrdinalIgnoreCase))
            {
                BridgeKitValidator.SuiteReport suite = BridgeKitValidator.ValidateSuite(kitId);
                for (int i = 0; i < suite.TableLines.Count; i++)
                    Say(args, suite.TableLines[i]);
                return;
            }

            if (args.Length > 2 && (string.Equals(args[2], "--profile", StringComparison.OrdinalIgnoreCase)
                || string.Equals(args[2], "-p", StringComparison.OrdinalIgnoreCase)))
            {
                if (args.Length < 4)
                {
                    Say(args, "Usage: road_bridge_validate <kitId> --profile <flat|sloped|ruin|stairs|short_stairs|diagonal|navgap|offcenter|underdeck|deep|maxspan> [length] [clearance] [navGap]");
                    return;
                }
                string profile = args[3];
                float? optLen = args.Length > 4 && TryParseF(args[4], out float pl) ? pl : null;
                float? optClr = args.Length > 5 && TryParseF(args[5], out float pc) ? pc : null;
                float? optGap = args.Length > 6 && TryParseF(args[6], out float pg) ? pg : null;
                if (!BridgeKitValidator.TryBuildProfileScenario(kitId, profile, out BridgeKitValidator.ValidationScenario sc, out string? pErr, optLen, optClr, optGap))
                {
                    Say(args, "ERROR: road_bridge_validate: " + pErr);
                    return;
                }
                BridgeKitValidator.ValidationReport pReport = BridgeKitValidator.Validate(kitId, sc);
                for (int i = 0; i < pReport.SummaryLines.Count; i++)
                    Say(args, pReport.SummaryLines[i]);
                return;
            }

            float length = args.Length > 2 && TryParseF(args[2], out float l) ? l : 36f;
            float clearance = args.Length > 3 && TryParseF(args[3], out float c) ? c : 8f;
            float navGap = args.Length > 4 && TryParseF(args[4], out float g) ? g : 0f;

            BridgeKitValidator.ValidationReport report = BridgeKitValidator.Validate(kitId, length, clearance, navGap);
            for (int i = 0; i < report.SummaryLines.Count; i++)
                Say(args, report.SummaryLines[i]);
        }
        catch (Exception ex)
        {
            Say(args, "ERROR: road_bridge_validate: " + ex.Message);
        }
    }

    private static void RunPreview(Terminal.ConsoleEventArgs args)
    {
        try
        {
            if (ConsoleCommands.GenerationBusy(args))
                return;
            if (ZNet.instance == null || !ZNet.instance.IsServer() || WorldGenerator.instance == null || ZDOMan.instance == null)
            {
                Say(args, "ERROR: road_bridge_preview requires a world hosted by this peer.");
                return;
            }
            if (args.Length < 2)
            {
                Say(args, "Usage: road_bridge_preview <kitId|clear> [length=36] [clearance=8]");
                return;
            }
            if (string.Equals(args[1], "clear", StringComparison.OrdinalIgnoreCase))
            {
                ClearPreview(args);
                return;
            }
            if (string.Equals(args[1], "check", StringComparison.OrdinalIgnoreCase))
            {
                CheckPreview(args);
                return;
            }
            Player? player = Player.m_localPlayer;
            if (player == null)
            {
                Say(args, "ERROR: road_bridge_preview requires a local player to place the bridge in front of.");
                return;
            }

            string kitId = args[1];
            if (!ParametricBridgeKits.TryGetKit(kitId, out ParametricBridgeKits.RegisteredKit? kit) || kit == null)
            {
                Say(args, $"FAIL: road_bridge_preview '{kitId}': kit '{kitId}' not found");
                return;
            }
            float length = args.Length > 2 && TryParseF(args[2], out float l) ? l : 36f;
            float clearance = args.Length > 3 && TryParseF(args[3], out float c) ? c : 8f;

            Vector3 fwd3 = player.transform.forward;
            Vector2 fwd = new(fwd3.x, fwd3.z);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector2.up;
            else fwd.Normalize();
            float snappedYaw = StairLayout.SnapHeading(BridgeLayout.YawDegrees(fwd));
            Vector2 dir = StairLayout.Forward(snappedYaw);

            Vector2 from = new Vector2(player.transform.position.x, player.transform.position.z) + dir * 6f;
            Vector2 to = from + dir * length;
            WorldGenerator world = WorldGenerator.instance;
            float water = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : RoadWater.Surface;

            // The finished ground under it, as the solve reads a structure's (StructureGround).
            Func<Vector2, float> finished = StructureGround.At(world, RoadRules.OfNetwork);
            float minGround = float.PositiveInfinity;
            for (int i = 0; i <= 16; i++)
            {
                Vector2 p = Vector2.Lerp(from, to, i / 16f);
                float g = finished(p);
                if (g < minGround) minGround = g;
            }
            float deckH = Mathf.Max(player.transform.position.y, minGround + clearance);
            var crossing = RoadCrossing.Between(from, to, minGround, (from + to) * 0.5f, length, CrossingKind.Bridge);
            crossing.WaterLevel = water;
            crossing.ValleyJump = kit.IsViaduct;

            if (!BridgeKitValidator.TrySolveForPreview(kitId, crossing, world, RoadRules.OfNetwork, deckH, out List<StructurePiece> pieces, out string? error))
            {
                Say(args, $"FAIL: road_bridge_preview '{kitId}': {error}");
                return;
            }

            int placed = StructurePlacement.SpawnLoose(
                pieces,
                PreviewTagHash,
                kitId,
                pos => ZoneSystem.instance != null && !ZoneSystem.instance.IsZoneLoaded(ZoneSystem.GetZone(pos)));
            s_previewTracked.Clear();
            foreach (var kv in ZDOMan.instance.m_objectsByID)
            {
                string tag = kv.Value.GetString(PreviewTagHash, "");
                if (string.IsNullOrEmpty(tag)) continue;
                GameObject? pgo = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(kv.Value.GetPrefab()) : null;
                s_previewTracked.Add((tag, pgo != null ? pgo.name : kv.Value.GetPrefab().ToString(CultureInfo.InvariantCulture), kv.Key));
            }
            Say(args, FormattableString.Invariant(
                $"PREVIEW spawned '{kitId}': {placed}/{pieces.Count} pieces at ({from.x:F1},{from.y:F1}) -> ({to.x:F1},{to.y:F1}) deckY={deckH:F1} (use 'road_bridge_preview check' or 'clear')"));
        }
        catch (Exception ex)
        {
            Say(args, "ERROR: road_bridge_preview: " + ex.Message);
        }
    }

    private static void CheckPreview(Terminal.ConsoleEventArgs args)
    {
        if (s_previewTracked.Count == 0)
        {
            Say(args, "PREVIEW check: no tracked preview pieces.");
            return;
        }
        int alive = 0;
        var missingByPrefab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (kit, prefab, id) in s_previewTracked)
        {
            if (ZDOMan.instance.m_objectsByID.ContainsKey(id))
            {
                alive++;
            }
            else
            {
                string key = kit + ":" + prefab;
                missingByPrefab[key] = missingByPrefab.TryGetValue(key, out int c) ? c + 1 : 1;
            }
        }
        Say(args, $"PREVIEW CHECK: {alive}/{s_previewTracked.Count} alive ({s_previewTracked.Count - alive} missing)");
        foreach (var kv in missingByPrefab)
            Say(args, $"  MISSING {kv.Key} x{kv.Value}");
    }

    private static void ClearPreview(Terminal.ConsoleEventArgs args)
    {
        var doomed = new List<ZDO>();
        foreach (var kv in ZDOMan.instance.m_objectsByID)
        {
            if (!string.IsNullOrEmpty(kv.Value.GetString(PreviewTagHash, "")))
                doomed.Add(kv.Value);
        }
        foreach (ZDO zdo in doomed)
            StructurePlacement.Destroy(zdo);
        s_previewTracked.Clear();
        Say(args, $"PREVIEW cleared {doomed.Count} piece(s).");
    }

    private static bool TryParseF(string s, out float value) =>
        float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && !float.IsNaN(value) && !float.IsInfinity(value);
}
