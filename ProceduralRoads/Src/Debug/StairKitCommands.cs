using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Creator console commands for inspecting, validating, and previewing custom parametric staircase kits
/// (<see cref="StairKitApi"/>): <c>pr_stair_kits</c>, <c>pr_stair_validate</c>, and <c>pr_stair_preview</c>.
/// </summary>
public static class StairKitCommands
{
    private static readonly int PreviewTagHash = "ProceduralRoads_StairPreview".GetStableHashCode();

    public static void Register()
    {
        new Terminal.ConsoleCommand(
            "pr_stair_kits",
            "List all registered custom staircase kits (biomes, rise/pier limits, weight, source). Pass 'reload' to rescan plugins.",
            RunKits,
            isCheat: true,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "pr_stair_validate",
            "pr_stair_validate <kitId> [suite | --profile flat|steep|sloped|ruin|tall|short | steps rise]: run BuriedPieces + StairSupport/SupportGraph + tread/railing/headroom validation",
            RunValidate,
            isCheat: true,
            allowInDevBuild: true);

        new Terminal.ConsoleCommand(
            "pr_stair_preview",
            "pr_stair_preview <kitId|clear> [steps=12]: spawn a custom staircase kit in front of the player for visual inspection (or 'clear' to remove)",
            RunPreview,
            isCheat: true,
            onlyServer: true,
            allowInDevBuild: true);
    }

    private static void Say(Terminal.ConsoleEventArgs args, string line)
    {
        args.Context.AddString(line);
        ProceduralRoadsPlugin.ProceduralRoadsLogger?.LogInfo("[STAIR_KITS] " + line);
    }

    private static void RunKits(Terminal.ConsoleEventArgs args)
    {
        try
        {
            if (args.Length > 1 && string.Equals(args[1], "reload", StringComparison.OrdinalIgnoreCase))
                StairKitApi.DiscoverLoadedPluginKits();
            foreach (string line in StairKitValidator.FormatKitList())
                Say(args, line);
        }
        catch (Exception ex)
        {
            Say(args, "ERROR: pr_stair_kits: " + ex.Message);
        }
    }

    private static void RunValidate(Terminal.ConsoleEventArgs args)
    {
        try
        {
            if (args.Length < 2)
            {
                Say(args, "Usage: pr_stair_validate <kitId> [suite | --profile <flat|steep|sloped|ruin|tall|short> [steps] [rise] | [steps=8] [rise=8]]");
                return;
            }
            string kitId = args[1];

            if (args.Length > 2 && string.Equals(args[2], "suite", StringComparison.OrdinalIgnoreCase))
            {
                StairKitValidator.SuiteReport suite = StairKitValidator.ValidateSuite(kitId);
                for (int i = 0; i < suite.TableLines.Count; i++)
                    Say(args, suite.TableLines[i]);
                return;
            }

            if (args.Length > 2 && (string.Equals(args[2], "--profile", StringComparison.OrdinalIgnoreCase)
                || string.Equals(args[2], "-p", StringComparison.OrdinalIgnoreCase)))
            {
                if (args.Length < 4)
                {
                    Say(args, "Usage: pr_stair_validate <kitId> --profile <flat|steep|sloped|ruin|tall|short> [steps] [rise]");
                    return;
                }
                string profile = args[3];
                int? optSteps = args.Length > 4 && TryParseI(args[4], out int ps) ? ps : null;
                float? optRise = args.Length > 5 && TryParseF(args[5], out float pr) ? pr : null;
                if (!StairKitValidator.TryBuildProfileScenario(kitId, profile, out StairKitValidator.ValidationScenario sc, out string? pErr, optSteps, optRise))
                {
                    Say(args, "ERROR: pr_stair_validate: " + pErr);
                    return;
                }
                StairKitValidator.ValidationReport pReport = StairKitValidator.Validate(kitId, sc);
                for (int i = 0; i < pReport.SummaryLines.Count; i++)
                    Say(args, pReport.SummaryLines[i]);
                return;
            }

            int steps = args.Length > 2 && TryParseI(args[2], out int s) ? s : 8;
            float rise = args.Length > 3 && TryParseF(args[3], out float r) ? r : steps * StairLayout.PieceRise;

            StairKitValidator.ValidationReport report = StairKitValidator.Validate(kitId, steps, rise);
            for (int i = 0; i < report.SummaryLines.Count; i++)
                Say(args, report.SummaryLines[i]);
        }
        catch (Exception ex)
        {
            Say(args, "ERROR: pr_stair_validate: " + ex.Message);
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
                Say(args, "ERROR: pr_stair_preview requires a world hosted by this peer.");
                return;
            }
            if (args.Length < 2)
            {
                Say(args, "Usage: pr_stair_preview <kitId|clear> [steps=12]");
                return;
            }
            if (string.Equals(args[1], "clear", StringComparison.OrdinalIgnoreCase))
            {
                ClearPreview(args);
                return;
            }
            Player? player = Player.m_localPlayer;
            if (player == null)
            {
                Say(args, "ERROR: pr_stair_preview requires a local player to place the staircase in front of.");
                return;
            }

            string kitId = args[1];
            int steps = args.Length > 2 && TryParseI(args[2], out int s) ? Mathf.Clamp(s, 1, 60) : 12;

            Vector3 fwd3 = player.transform.forward;
            Vector2 fwd = new(fwd3.x, fwd3.z);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector2.up;
            else fwd.Normalize();
            float snappedYaw = StairLayout.SnapHeading(BridgeLayout.YawDegrees(fwd));
            Vector2 dir = StairLayout.Forward(snappedYaw);
            Vector2 origin = new Vector2(player.transform.position.x, player.transform.position.z) + dir * 4f;

            if (!StairKitValidator.TrySolveForPreview(kitId, origin, snappedYaw, steps, WorldGenerator.instance, out List<StructurePiece> pieces, out string? error))
            {
                Say(args, $"FAIL: pr_stair_preview '{kitId}': {error}");
                return;
            }

            int placed = StructurePlacement.SpawnLoose(
                pieces,
                PreviewTagHash,
                kitId,
                pos => ZoneSystem.instance != null && !ZoneSystem.instance.IsZoneLoaded(ZoneSystem.GetZone(pos)));
            Say(args, FormattableString.Invariant(
                $"PREVIEW spawned '{kitId}' ({steps} steps): {placed}/{pieces.Count} pieces from ({origin.x:F1},{origin.y:F1}) heading={snappedYaw:F1}deg (use 'pr_stair_preview clear' to remove)"));
        }
        catch (Exception ex)
        {
            Say(args, "ERROR: pr_stair_preview: " + ex.Message);
        }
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
        Say(args, $"PREVIEW cleared {doomed.Count} piece(s).");
    }

    private static bool TryParseF(string s, out float value) =>
        float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && !float.IsNaN(value) && !float.IsInfinity(value);

    private static bool TryParseI(string s, out int value) =>
        int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}
