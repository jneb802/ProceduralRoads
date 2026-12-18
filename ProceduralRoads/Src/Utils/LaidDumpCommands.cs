using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// road_laid_dump: the saved road data as a TSV (<see cref="LaidDump"/>). Registered only with PROCEDURALROADS_DEV_COMMANDS on
/// (<see cref="ConsoleCommands.DevCommands"/>).
/// <list type="bullet">
/// <item>road_laid_dump [x z radius] [file=PATH]: every laid road with a point within radius of (x, z), all roads without
/// arguments.</item>
/// <item>road_laid_dump along x1 z1 x2 z2 [file=PATH]: the stretch of the one road nearest both points, between them.</item>
/// </list>
/// The default file is BepInEx/config/ProceduralRoads.dumps/laid-*.tsv (a short name: the run's folder is already deep).
/// A host reads the laid record (roads in travel order). A client holds only the stored points the network sync sent: it
/// writes those, unordered, and cannot do along.
/// </summary>
public static class LaidDumpCommands
{
    public static void Register()
    {
        new Terminal.ConsoleCommand("road_laid_dump",
            "Saved road data as a TSV (road, label, piece, point in travel order, x, y = stored surface height, z, kind): road_laid_dump [x z radius] [file=PATH] " +
            "(all roads without arguments); road_laid_dump along x1 z1 x2 z2 [file=PATH] (the stretch of the one road nearest both points). " +
            "Host: laid roads in order; client: the stored points, unordered, no along.",
            Run, isCheat: true);
    }

    private static float R(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static void Run(Terminal.ConsoleEventArgs args)
    {
        try
        {
            var words = args.Args.Skip(1).ToList();
            string? file = words.FirstOrDefault(w => w.StartsWith("file=", StringComparison.Ordinal))?.Substring(5);
            words.RemoveAll(w => w.StartsWith("file=", StringComparison.Ordinal));
            bool along = words.Count > 0 && words[0] == "along";
            if (along) words.RemoveAt(0);
            bool hosted = RoadSpatialGrid.LaidCount > 0;
            List<LaidDump.Row> rows;
            string name;
            if (along)
            {
                if (words.Count != 4) { args.Context.AddString("usage: road_laid_dump along x1 z1 x2 z2 [file=PATH]"); return; }
                if (!hosted) { args.Context.AddString("ERROR: road_laid_dump along needs the laid roads' order, which only the host holds."); return; }
                rows = LaidDump.Along(new Vector2(R(words[0]), R(words[1])), new Vector2(R(words[2]), R(words[3])));
                name = "along.tsv";
            }
            else if (words.Count == 0)
            {
                rows = hosted ? LaidDump.Roads(null, 0f) : LaidDump.StoredPoints(null, 0f);
                name = "laid-all.tsv";
            }
            else if (words.Count == 3)
            {
                var centre = new Vector2(R(words[0]), R(words[1]));
                float radius = R(words[2]);
                rows = hosted ? LaidDump.Roads(centre, radius) : LaidDump.StoredPoints(centre, radius);
                name = FormattableString.Invariant($"laid-{centre.x:0}_{centre.y:0}_{radius:0}.tsv");
            }
            else { args.Context.AddString("usage: road_laid_dump [x z radius] [file=PATH] | along x1 z1 x2 z2 [file=PATH]"); return; }

            string path = file ?? Path.Combine(BepInEx.Paths.ConfigPath, "ProceduralRoads.dumps", name);
            string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, LaidDump.Tsv(rows));
            int roads = rows.Select(r => r.Road).Distinct().Count();
            string line = $"OK: LAID_DUMP {roads} road(s), {rows.Count} point(s) -> {path} ({(hosted ? "host: laid record, travel order" : "client: stored points, unordered")})";
            args.Context.AddString(line);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("[LAIDDUMP] " + line);
        }
        catch (Exception e)
        {
            args.Context.AddString("ERROR: road_laid_dump: " + e.Message);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError("[LAIDDUMP] " + e);
        }
    }
}
