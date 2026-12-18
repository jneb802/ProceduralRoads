using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// road_stairgallery: lays the 4 m staircase gallery (<see cref="StairGallery"/>) in game for correcting by hand, and reads
/// back what a hand changed in each example. Registered only with PROCEDURALROADS_DEV_COMMANDS on
/// (<see cref="ConsoleCommands.DevCommands"/>); host only. Its tables
/// and its diff (<see cref="RailingCatalogue.Row"/>, <see cref="RailingCatalogue.Diff"/>).
/// <list type="bullet">
/// <item>lay [x z] [walls] [dir=PATH] [again]: the examples in rows running east from (x, z) (default: 10 m north of the
/// player), a row each (straight, turns, chains) north of the one before, each at its fixed site (StairGallery.Layout), its
/// foot on the finished ground there (on the pad level laid; an example over ground not known is not laid); each
/// dressed by its kit as generation dresses a staircase and placed by the one placing path
/// (<see cref="StructurePlacement.SpawnLoose"/>), tagged with its number and not with the network's marker. With walls, the
/// turns and chains in <see cref="StairKit.BlackMarbleWalls"/> instead of black marble's cornices. With kit=stone (StairKit.Named), every example in stone, as
/// generation lays stone (StairGallery.Examples: the cornice flight's site left empty and said, the viaduct end a stone
/// bridge's), in a folder of its own (ProceduralRoads.stairgallery.stone). Each example said in the
/// log with its foot, middle and top; examples.tsv and each one's laid table go to the folder (default
/// BepInEx/config/ProceduralRoads.stairgallery). With again, what it laid before is cleared first.</item>
/// <item>capture [dir=PATH]: every building piece standing in each example's box as a table (NN-name.now.tsv, coordinates in
/// the world and from the example's foot) and its diff against what was laid (NN-name.diff.txt).</item>
/// <item>clear [all] [dir=PATH]: removes what the gallery laid; with all, every building piece in its boxes too.</item>
/// </list>
/// </summary>
public static class StairGalleryCommands
{
    /// <summary>The ZDO key a gallery piece carries its example's number under.</summary>
    internal static readonly int TagHash = "ProceduralRoads_StairGallery".GetStableHashCode();

    /// <summary>Ground more uneven than this under an example's box is said (debug only): the pad not levelled there yet.</summary>
    private const float Flat = 0.5f;

    /// <summary>How far under and over an example's foot its box reads pieces (its cornices down, its viaduct's piers).</summary>
    private const float Below = 20f, Above = 20f;

    public static void Register()
    {
        new Terminal.ConsoleCommand("road_stairgallery",
            "4 m staircase gallery (black marble, or stone with kit=stone), for correcting by hand: road_stairgallery level [x z] [height] [kit=stone] [only=N,M,...] levels a pad under it first (saved with the roads); road_stairgallery lay [x z] [kit=stone] [walls] [only=N,M,...] [dir=PATH] [again] lays every " +
            "example (straight flights on walls and cornices, a viaduct end onto a flight, every turn 22.5..180 and the chains of small " +
            "turns beside their one-turn twins), dressed by the kit as generation does; road_stairgallery capture [kit=stone] [dir=PATH] writes each " +
            "example's pieces now and their diff against what was laid; road_stairgallery clear [all] [kit=stone] [dir=PATH]. A stone gallery has a folder of its own. Host only.",
            Run, isCheat: true);
    }

    private static void Say(Terminal.ConsoleEventArgs args, string line)
    {
        args.Context.AddString(line);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("[STAIRGALLERY] " + line);
    }

    private static void Run(Terminal.ConsoleEventArgs args)
    {
        try
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || WorldGenerator.instance == null || ZDOMan.instance == null)
            {
                args.Context.AddString("ERROR: road_stairgallery needs a world this peer hosts.");
                return;
            }
            var words = args.Args.Skip(1).ToList();
            string verb = words.Count > 0 ? words[0] : "";
            words = words.Skip(1).ToList();
            // kit=stone|blackmarble (the staircase kits' own names, StairKit.Named): the gallery's kit, black marble by default;
            // a stone gallery in a folder of its own.
            string? kitWord = words.FirstOrDefault(w => w.StartsWith("kit=", StringComparison.Ordinal))?.Substring(4);
            words.RemoveAll(w => w.StartsWith("kit=", StringComparison.Ordinal));
            StairKit kit = kitWord == null ? StairKit.BlackMarble : StairKit.Named(kitWord) ?? throw new ArgumentException($"no staircase kit {kitWord} (stone or blackmarble)");
            string folder = "ProceduralRoads.stairgallery" + (kit == StairKit.Stone ? ".stone" : "");
            StairKit turnsKit = StairGallery.TurnsKit(kit, words.Remove("walls"));
            // only=12,19,20 (numbers or names): just those examples, in one row, with a pad and a folder of their own.
            string? selection = words.FirstOrDefault(w => w.StartsWith("only=", StringComparison.Ordinal))?.Substring(5);
            words.RemoveAll(w => w.StartsWith("only=", StringComparison.Ordinal));
            List<int>? only = selection == null ? null : StairGallery.Select(selection, turnsKit);
            float width = StairGallery.Width;
            if (only != null && !words.Any(w => w.StartsWith("dir=", StringComparison.Ordinal)))
                words.Add("dir=" + Path.Combine(BepInEx.Paths.ConfigPath, folder + ".only-" + string.Join("-", only)));
            string dir = words.FirstOrDefault(w => w.StartsWith("dir=", StringComparison.Ordinal))?.Substring(4)
                         ?? Path.Combine(BepInEx.Paths.ConfigPath, folder);
            words.RemoveAll(w => w.StartsWith("dir=", StringComparison.Ordinal));
            switch (verb)
            {
                case "lay": Lay(args, words, dir, only, width, turnsKit); break;
                case "level": Level(args, words, dir, only, width, turnsKit); break;
                case "capture": Capture(args, dir); break;
                case "clear": Say(args, $"OK: STAIRGALLERY_CLEAR {Clear(dir, words.Contains("all"))} piece(s) removed"); break;
                default: args.Context.AddString("usage: road_stairgallery lay|capture|clear (see help road_stairgallery)"); break;
            }
        }
        catch (Exception e)
        {
            args.Context.AddString("ERROR: road_stairgallery: " + e.Message);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError("[STAIRGALLERY] " + e);
        }
    }

    /// <summary>A laid example as examples.tsv keeps it: its number, row, name, kit, foot (at its walking surface) and box.</summary>
    private sealed class Laid
    {
        public int Number;
        public string Row = "", Name = "", Kit = "";
        public Vector3 Foot;
        public Vector2 Min, Max;
        public string File(string dir, string what) => Path.Combine(dir, FormattableString.Invariant($"{Number:D2}.{what}"));
        public bool Holds(Vector3 p) => p.x >= Min.x && p.x <= Max.x && p.z >= Min.y && p.z <= Max.y && p.y > Foot.y - Below && p.y < Foot.y + Above;
    }

    private static string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);
    private static float R(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static List<Laid> ReadLaid(string dir)
    {
        string path = Path.Combine(dir, "examples.tsv");
        var laid = new List<Laid>();
        if (!File.Exists(path)) return laid;
        foreach (string line in File.ReadAllLines(path).Skip(1))
        {
            string[] f = line.Split('\t');
            if (f.Length < 11) continue;
            laid.Add(new Laid
            {
                Number = int.Parse(f[0], CultureInfo.InvariantCulture), Row = f[1], Name = f[2], Kit = f[3],
                Foot = new Vector3(R(f[4]), R(f[5]), R(f[6])), Min = new Vector2(R(f[7]), R(f[8])), Max = new Vector2(R(f[9]), R(f[10])),
            });
        }
        return laid;
    }

    /// <summary>The lowest and highest finished ground at the whole-metre vertices of a box (NaN, NaN where none is known).</summary>
    private static (float lowest, float highest) GroundUnder(Vector2 min, Vector2 max, Func<int, int, float> finished)
    {
        float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
        for (int vx = Mathf.FloorToInt(min.x); vx <= Mathf.CeilToInt(max.x); vx++)
            for (int vz = Mathf.FloorToInt(min.y); vz <= Mathf.CeilToInt(max.y); vz++)
            {
                float h = finished(vx, vz);
                if (float.IsNaN(h)) continue;
                lowest = Mathf.Min(lowest, h);
                highest = Mathf.Max(highest, h);
            }
        return float.IsInfinity(highest) ? (float.NaN, float.NaN) : (lowest, highest);
    }


    /// <summary>The gallery's start: x z given, else 10 m north of the player.</summary>
    private static Vector2? Start(Terminal.ConsoleEventArgs args, List<string> words)
    {
        if (words.Count >= 2) return new Vector2(R(words[0]), R(words[1]));
        if (Player.m_localPlayer != null) return new Vector2(Player.m_localPlayer.transform.position.x, Player.m_localPlayer.transform.position.z + 10f);
        args.Context.AddString("ERROR: give x z (no local player)");
        return null;
    }

    /// <summary>
    /// level [x z] [height] [walls]: the pad under the whole gallery as lay lays it from (x, z) (StairGallery.Layout, the boxes
    /// PadMargin round) levelled to one height (default: the median of the ground before roads there, on a 2 m grid), as a
    /// manual road's append (RoadNetworkGenerator.AppendManualRoad: the network's own terrain writer, its vegetation and rock
    /// clearing, saved with the network): lines of unpainted road points over it (StairGallery.PadLines), the edge blended into
    /// the ground round it as a road's. Host only; zones written as they are loaded, the loaded ones at once.
    /// </summary>
    private static void Level(Terminal.ConsoleEventArgs args, List<string> words, string dir, List<int>? only, float width, StairKit turnsKit)
    {
        WorldGenerator world = WorldGenerator.instance;
        if (Start(args, words) is not Vector2 start) return;
        var (min, max) = StairGallery.Pad(StairGallery.Layout(start, turnsKit, only, width));
        float height;
        if (words.Count >= 3) height = R(words[2]);
        else
        {
            var heights = new List<float>();
            for (float x = min.x; x <= max.x; x += 2f)
                for (float z = min.y; z <= max.y; z += 2f) heights.Add(RoadNetworkGenerator.GroundBeforeRoads(x, z, world));
            heights.Sort();
            height = heights[heights.Count / 2];
        }
        List<RoadSpatialGrid.PlannedPath> lines = StairGallery.PadLines((min, max), height);
        int padLines = lines.Count;
        lines.AddRange(StairGallery.ClearLines((min, max), (x, z) => RoadNetworkGenerator.GroundBeforeRoads(x, z, world)));
        if (Append(args, lines, start, dir) is not List<Vector2s> explored) return;
        Say(args, FormattableString.Invariant(
            $"OK: STAIRGALLERY_LEVEL pad x {min.x:F0}..{max.x:F0} z {min.y:F0}..{max.y:F0} at {height:F2}, {padLines} line(s) of unpainted road points, {lines.Count - padLines} more round it to clear its vegetation and rocks {StairGallery.ClearMargin:F0} m round every example{(explored.Count > 0 ? $", {explored.Count} explored zone(s) written" : "")}; lay once its terrain is written (a few seconds where loaded)"));
    }

    /// <summary>The file in a gallery's folder that says its clearing round every example was appended (level, or lay's
    /// band where level did not lay it).</summary>
    private const string Cleared = "cleared.txt";

    /// <summary>Lines of unpainted road points as one manual road's append (RoadNetworkGenerator.AppendManualRoad: the road
    /// terrain writer, the road clearing of vegetation and rocks by coordinates, owed in every zone it reaches, loaded or not,
    /// saved with the network), the loaded zones written at once; the folder marked cleared. Null where it could not be laid.</summary>
    private static List<Vector2s>? Append(Terminal.ConsoleEventArgs args, List<RoadSpatialGrid.PlannedPath> lines, Vector2 start, string dir)
    {
        if (!ManualRoads.Admits) { args.Context.AddString("ERROR: road generation is busy."); return null; }
        List<Vector2s> explored = ManualRoads.AppendHeld(() => RoadNetworkGenerator.AppendManualRoad(lines, new List<RoadCrossing>(),
            Array.Empty<RoadStairSpan>(), start, RoadSpatialGrid.RoadNetworkVersion, RoadRules.OfNetwork));
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, Cleared), FormattableString.Invariant($"cleared through network version {RoadSpatialGrid.RoadNetworkVersion}"));
        return explored;
    }

    private static void Lay(Terminal.ConsoleEventArgs args, List<string> words, string dir, List<int>? only, float width, StairKit turnsKit)
    {
        WorldGenerator world = WorldGenerator.instance;
        bool again = words.Remove("again");
        if (Start(args, words) is not Vector2 start) return;
        Func<int, int, float> finished = StructureGround.Vertices(world, RoadRules.OfNetwork);
        Func<float, float, float> mesh = (x, z) => BuriedPieces.MeshHeight(x, z, finished);
        List<StairGallery.Site> sites = StairGallery.Layout(start, turnsKit, only, width);
        // What a lay laid before: its table's boxes, and this lay's own sites too (a lay that died before its table was
        // written left its pieces there, tagged).
        List<Laid> planned = sites.Select(s => new Laid
        {
            Number = s.Number, Row = s.Example.Row, Name = s.Example.Name, Kit = s.Example.Kit.Name,
            Foot = new Vector3(s.Foot.x, float.IsNaN(mesh(s.Foot.x, s.Foot.y)) ? 0f : mesh(s.Foot.x, s.Foot.y), s.Foot.y), Min = s.Min, Max = s.Max,
        }).ToList();
        List<Laid> before = ReadLaid(dir);
        bool tagged = planned.Exists(l => Standing(l).Exists(s => s.placed.Laid));
        if (before.Count > 0 || tagged)
        {
            if (!again) { args.Context.AddString($"ERROR: gallery already laid here ({Path.Combine(dir, "examples.tsv")}): capture first, then lay ... again"); return; }
            Say(args, $"cleared {Clear(before.Concat(planned), all: false)} piece(s) the gallery laid before");
        }
        Directory.CreateDirectory(dir);
        // The sites' boxes in the table before anything is laid, so a lay that dies on the way can be cleared.
        File.WriteAllLines(Path.Combine(dir, "examples.tsv"), new[] { "n\trow\tname\tkit\tfoot_x\tfoot_y\tfoot_z\tmin_x\tmin_z\tmax_x\tmax_z" }
            .Concat(planned.Select(l => string.Join("\t", l.Number.ToString(CultureInfo.InvariantCulture), l.Row, l.Name, l.Kit, F(l.Foot.x), F(l.Foot.y), F(l.Foot.z),
                F(l.Min.x), F(l.Min.y), F(l.Max.x), F(l.Max.y)))));
        // Vegetation and rocks cleared round every example where level did not clear them (its folder not marked): the band
        // past the pad, by the road clearing.
        if (!File.Exists(Path.Combine(dir, Cleared)))
        {
            List<RoadSpatialGrid.PlannedPath> band = StairGallery.ClearLines(StairGallery.Pad(sites), (x, z) => RoadNetworkGenerator.GroundBeforeRoads(x, z, world));
            if (Append(args, band, start, dir) == null) return;
            Say(args, FormattableString.Invariant($"cleared vegetation and rocks {StairGallery.ClearMargin:F0} m round every example: {band.Count} line(s) of unpainted road points round the pad"));
        }
        Func<float, float, Heightmap.Biome> biomeAt = (x, z) => RoadBiome.At(world, x, z);
        var table = new List<string> { "n\trow\tname\tkit\tfoot_x\tfoot_y\tfoot_z\tmin_x\tmin_z\tmax_x\tmax_z\tturn\tpieces\tsupports\trails\tposts\trefused\tground_spread" };
        int number = 0, total = 0, laidCount = 0;
        // Every example at its fixed site (StairGallery.Layout), on the pad road_stairgallery level laid there.
        foreach (StairGallery.Site site in sites)
        {
            {
                number = site.Number;
                StairGallery.Example e = site.Example;
                Vector2 foot = site.Foot, min = site.Min - foot, max = site.Max - foot;
                // An example its kit lacks a piece for (stone has no cornices): its site left empty, said, never laid in a look of our own.
                if (e.Missing != null)
                {
                    Say(args, FormattableString.Invariant($"{number:D2} {e} ({e.Kit.Name}): GAP, not laid: {e.Missing}"));
                    continue;
                }
                // Ground not known anywhere under it (inside a Location's footprint whose levelling is not published): not laid,
                // never laid at a guessed height.
                if (StairGallery.UnknownUnder(site.Min, site.Max, finished) is Vector2 unknown)
                {
                    Say(args, FormattableString.Invariant($"{number:D2} {e}: ground not known at ({unknown.x:F0}, {unknown.y:F0}) (a Location's footprint?), not laid"));
                    continue;
                }
                var (lo, hi) = GroundUnder(site.Min, site.Max, finished);
                float spread = hi - lo;
                float footHeight = mesh(foot.x, foot.y);
                var shortfall = new StairSupport.Shortfall();
                var pieces = new List<StructurePiece>();
                StairRun run;
                string extra = "";
                if (e.OffAViaduct)
                {
                    // The flight's foot on the ground north of the deck's end: the deck its height over it.
                    Vector2 flightFoot = foot + new Vector2(0f, StairGallery.ViaductStairs * StairLayout.PieceRun);
                    float deck = mesh(flightFoot.x, flightFoot.y) + StairGallery.ViaductStairs * StairLayout.PieceRise;
                    var (crossing, viaduct, report) = StairGallery.ViaductStub.Aligned(foot, deck, world, RoadRules.OfNetwork, e.Kit);
                    float edgeAlong = StairGallery.ViaductStub.FarEdge(crossing, viaduct);
                    if (viaduct.Count == 0 || float.IsNaN(edgeAlong)) { Say(args, $"{number:D2} {e}: the viaduct stub was refused by its owner ({report.Unheld.Count} unheld), not laid"); continue; }
                    StructureEnds.End far = crossing.ToEnd!.Value;
                    run = StairGallery.ViaductStub.Flight(far, mesh, e.Kit);
                    Vector2 edge = far.Edge;
                    pieces.AddRange(viaduct);
                    footHeight = run.Pieces.Min(p => p.Position.y);
                    extra = FormattableString.Invariant($", viaduct deck {deck:F2} edge ({edge.x:F2}, {edge.y:F2}), {viaduct.Count} viaduct piece(s), {far.Steps} end stair(s) in its parapet, the flight on from ({far.Meet.x:F2}, {far.MeetHeight:F2}, {far.Meet.y:F2})");
                }
                else run = StairGallery.Run(e, foot, footHeight, mesh, width);
                List<StructurePiece> dressed = StairGallery.Dress(run, mesh, finished, shortfall, biomeAt);
                pieces.AddRange(dressed);
                var laid = new Laid
                {
                    Number = number, Row = e.Row, Name = e.Name, Kit = e.Kit.Name, Foot = new Vector3(run.From.x, footHeight, run.From.y),
                    Min = foot + min, Max = foot + max,
                };
                int spawned = StructurePlacement.SpawnLoose(pieces, TagHash, number.ToString(CultureInfo.InvariantCulture),
                    at => !ZoneSystem.instance.IsZoneLoaded(at));
                total += spawned;
                laidCount++;
                File.WriteAllLines(laid.File(dir, "laid.tsv"),
                    new[] { RailingCatalogue.Header }.Concat(pieces.Select(p => RailingCatalogue.Row(RailingCatalogue.Placed.Of(p), laid.Foot))));
                int supports = dressed.Count(p => p.Kind == StructurePieceKind.StairSupport);
                int rails = dressed.Count(p => p.Kind == StructurePieceKind.Beam), posts = dressed.Count(p => p.Kind == StructurePieceKind.Post);
                Vector3 top = new(run.To.x, StairGallery.Top(run), run.To.y);
                Vector2 middle = (laid.Min + laid.Max) * 0.5f;
                table.Add(string.Join("\t", number.ToString(CultureInfo.InvariantCulture), e.Row, e.Name, e.Kit.Name, F(laid.Foot.x), F(laid.Foot.y), F(laid.Foot.z),
                    F(laid.Min.x), F(laid.Min.y), F(laid.Max.x), F(laid.Max.y), F(e.Turn), pieces.Count.ToString(CultureInfo.InvariantCulture),
                    supports.ToString(CultureInfo.InvariantCulture), rails.ToString(CultureInfo.InvariantCulture), posts.ToString(CultureInfo.InvariantCulture),
                    dressed.Count == 0 ? "1" : "0", F(spread)));
                Say(args, FormattableString.Invariant(
                    $"{number:D2} {e} ({e.Kit.Name}): foot ({laid.Foot.x:F1}, {laid.Foot.y:F1}, {laid.Foot.z:F1}), middle ({middle.x:F1}, {middle.y:F1}), top ({top.x:F1}, {top.y:F1}, {top.z:F1}), {spawned} piece(s), {supports} support(s), {rails} rail(s), {posts} post(s), ground spread {spread:F1} m{extra}")
                    + (dressed.Count == 0 ? ", REFUSED by its kit" : "")
                    + (shortfall.Any ? FormattableString.Invariant(
                        $"; supports short: {shortfall.Unheld.Count} unheld, {shortfall.ShortWalls.Count} wall cell(s) stopped short, {shortfall.Fell.Count} fell, {shortfall.Falling.Count} walking falling, {shortfall.Weak.Count} weak") : "")
                    + (spread > Flat ? FormattableString.Invariant($"; ground NOT LEVEL under it ({spread:F1} m: road_stairgallery level first, and wait for its terrain)") : ""));
            }
        }
        File.WriteAllLines(Path.Combine(dir, "examples.tsv"), table);
        Say(args, $"OK: STAIRGALLERY_LAY {laidCount} example(s), {total} piece(s); tables in {dir}");
    }

    /// <summary>Every building piece standing in an example's box (a prefab with a Piece), loaded or not.</summary>
    private static List<(ZDO zdo, RailingCatalogue.Placed placed)> Standing(Laid laid)
    {
        var found = new List<(ZDO, RailingCatalogue.Placed)>();
        foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
        {
            Vector3 at = zdo.GetPosition();
            if (!laid.Holds(at)) continue;
            GameObject? prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
            // A building piece, or anything the gallery laid (its vines are no building pieces, and were read as removed).
            if (prefab == null || (prefab.GetComponent<Piece>() == null && zdo.GetString(TagHash, "").Length == 0)) continue;
            Vector3 euler = zdo.GetRotation().eulerAngles;
            found.Add((zdo, new RailingCatalogue.Placed(prefab.name, at, euler.y, euler.x, euler.z, zdo.GetString(TagHash, "").Length > 0)));
        }
        return found;
    }

    private static void Capture(Terminal.ConsoleEventArgs args, string dir)
    {
        List<Laid> all = ReadLaid(dir);
        if (all.Count == 0) { args.Context.AddString($"ERROR: no gallery laid in {dir}"); return; }
        int changed = 0;
        foreach (Laid laid in all)
        {
            var was = File.Exists(laid.File(dir, "laid.tsv"))
                ? File.ReadAllLines(laid.File(dir, "laid.tsv")).Select(RailingCatalogue.Parse).Where(p => p != null).Select(p => p!.Value).ToList()
                : new List<RailingCatalogue.Placed>();
            var now = Standing(laid).ConvertAll(s => s.placed);
            File.WriteAllLines(laid.File(dir, "now.tsv"), new[] { RailingCatalogue.Header }.Concat(now.Select(p => RailingCatalogue.Row(p, laid.Foot))));
            List<string> diff = RailingCatalogue.Diff(was, now, laid.Foot, out var c);
            string head = FormattableString.Invariant(
                $"# {laid.Number:D2} {laid.Row}/{laid.Name} ({laid.Kit}): foot ({laid.Foot.x:F3}, {laid.Foot.y:F3}, {laid.Foot.z:F3}); laid {was.Count}, now {now.Count}; kept {c.kept}, moved {c.moved}, removed {c.removed}, added {c.added}");
            File.WriteAllLines(laid.File(dir, "diff.txt"), new[] { head }.Concat(diff));
            if (diff.Count > 0) changed++;
            Say(args, head.Substring(2));
        }
        Say(args, $"OK: STAIRGALLERY_CAPTURE {all.Count} example(s), {changed} changed; tables in {dir}");
    }

    private static int Clear(string dir, bool all) => Clear(ReadLaid(dir), all);

    /// <summary>What the gallery laid in these boxes (with <paramref name="all"/>, every building piece in them), each once.</summary>
    private static int Clear(IEnumerable<Laid> boxes, bool all)
    {
        int removed = 0;
        var gone = new HashSet<ZDOID>();
        foreach (Laid laid in boxes)
            foreach (var (zdo, placed) in Standing(laid))
                if ((all || placed.Laid) && gone.Add(zdo.m_uid))
                {
                    StructurePlacement.Destroy(zdo);
                    removed++;
                }
        return removed;
    }
}
