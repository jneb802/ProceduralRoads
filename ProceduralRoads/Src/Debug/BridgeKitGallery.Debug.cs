using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// road_bridge_gallery: every registered parametric bridge and viaduct kit (<see cref="ParametricBridgeKits"/>) laid side by
/// side over a channel of its own, for looking at in game and for the game's own support check. Registered only with
/// PROCEDURALROADS_DEV_COMMANDS on (<see cref="DevBuild.Commands"/>); host only. As the staircase gallery
/// (<see cref="StairGalleryCommands"/>):
/// <list type="bullet">
/// <item>level [filter] [x z]: the exhibits' layout (<see cref="BuildLayout"/>) from (x, z) (default: the player), each lane's
/// banks, channel or gorge and its approach and exit roads shaped as one manual road's append
/// (RoadNetworkGenerator.AppendManualRoad: the network's terrain writer, its vegetation and rock clearing, saved with the
/// network): lines of unpainted road points along the lane at the profile's heights (<see cref="Lines"/>), the approach and exit
/// painted as roads; the layout kept in exhibits.tsv in the folder (BepInEx/config/ProceduralRoads.bridgegallery).</item>
/// <item>lay [again]: each exhibit's kit solved on the finished ground there (StructureGround, as generation solves a
/// crossing; <see cref="ParametricBridgeKits.SolveOnGround"/>) and placed by the one placing path
/// (<see cref="StructurePlacement.SpawnLoose"/>), tagged with its kit's id and not with the network's marker; what it laid
/// kept in laid.tsv. With again, what it laid before is cleared first.</item>
/// <item>check: each laid kit's pieces standing now against laid.tsv (the game's own WearNTear removes what it does not
/// hold); a lane in a zone not loaded is not checked by the game and says so.</item>
/// <item>clear: removes what the gallery laid.</item>
/// </list>
/// Filters: all (default), a biome's name, nordic, community, regular, higharch, viaduct or one kit's id. Every line it says
/// starts with OK:, FAIL: or ERROR: where it is a verdict.
/// </summary>
public static class BridgeKitGallery
{
    /// <summary>Centre-to-centre spacing between lanes (metres).</summary>
    public const float LaneSpacingX = 24f;

    /// <summary>Half the width of a lane's shaped strip (metres).</summary>
    public const float StripHalfWidth = 9.5f;

    /// <summary>Length of the approach road before the near bank and of the exit road past the far bank (metres).</summary>
    public const float ApproachLength = 10f;

    /// <summary>How far a bank runs from its top down to the channel's floor (metres).</summary>
    public const float BankSlopeRun = 4.5f;

    /// <summary>Most lanes in a row before the next row.</summary>
    public const int MaxPerRow = 9;

    /// <summary>Gap between rows (metres).</summary>
    public const float RowGapZ = 14f;

    /// <summary>The ZDO key a gallery piece carries its kit's id under.</summary>
    internal static readonly int GalleryTagHash = "ProceduralRoads_BridgeGallery".GetStableHashCode();

    /// <summary>A biome's label on its lane: its name in capitals, a space between its words (RoadBiome.LandBiomes' order).</summary>
    private static string DisplayName(Heightmap.Biome biome)
    {
        string name = biome.ToString();
        var label = new System.Text.StringBuilder(name.Length + 2);
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) label.Append(' ');
            label.Append(char.ToUpperInvariant(name[i]));
        }
        return label.ToString();
    }

    /// <summary>One exhibit: its kit, its lane and the profile its ground is shaped to along the lane.</summary>
    public sealed class ExhibitSpec
    {
        public string KitId { get; }
        public string BiomeLabel { get; }
        public Heightmap.Biome PrimaryBiome { get; }
        public bool IsViaduct { get; }
        public bool IsHighArch { get; }
        public float CenterX { get; }
        public float FromZ { get; }
        public float ToZ { get; }
        public float Span { get; }
        public float BankY { get; }
        public float BedY { get; }
        public float DeckY { get; }
        public float WaterY { get; }
        public float ApproachStartZ => FromZ - ApproachLength;
        public float ExitEndZ => ToZ + ApproachLength;

        public ExhibitSpec(string kitId, string biomeLabel, Heightmap.Biome primaryBiome, bool isViaduct, bool isHighArch,
            float centerX, float fromZ, float span, float bankY, float bedY, float deckY, float waterY)
        {
            KitId = kitId;
            BiomeLabel = biomeLabel;
            PrimaryBiome = primaryBiome;
            IsViaduct = isViaduct;
            IsHighArch = isHighArch;
            CenterX = centerX;
            FromZ = fromZ;
            ToZ = fromZ + span;
            Span = span;
            BankY = bankY;
            BedY = bedY;
            DeckY = deckY;
            WaterY = waterY;
        }

        /// <summary>How far a bank runs down to the floor: <see cref="BankSlopeRun"/>, at most a quarter of the span.</summary>
        public float SlopeRun => Mathf.Min(BankSlopeRun, Span * 0.25f);

        /// <summary>The height the lane's ground is shaped to at <paramref name="wz"/> along it: the banks' height on the
        /// approach and exit, eased down each bank to the floor between them.</summary>
        public float Profile(float wz)
        {
            float u = wz - FromZ;
            if (u <= 0f || u >= Span) return BankY;
            float slopeRun = SlopeRun;
            float fromBank = Mathf.Min(u, Span - u);
            if (fromBank >= slopeRun) return BedY;
            float s = 0.5f - 0.5f * Mathf.Cos(fromBank / slopeRun * Mathf.PI);
            return Mathf.Lerp(BankY, BedY, s);
        }

        /// <summary>One exhibits.tsv row.</summary>
        internal string Row() => string.Join("\t", KitId, BiomeLabel, ((int)PrimaryBiome).ToString(CultureInfo.InvariantCulture),
            IsViaduct ? "1" : "0", IsHighArch ? "1" : "0", F(CenterX), F(FromZ), F(Span), F(BankY), F(BedY), F(DeckY), F(WaterY));

        /// <summary>An exhibits.tsv row read back; null where it is not one.</summary>
        internal static ExhibitSpec? Parse(string row)
        {
            string[] f = row.Split('\t');
            if (f.Length < 12 || !int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int biome)) return null;
            return new ExhibitSpec(f[0], f[1], (Heightmap.Biome)biome, f[3] == "1", f[4] == "1",
                R(f[5]), R(f[6]), R(f[7]), R(f[8]), R(f[9]), R(f[10]), R(f[11]));
        }

        internal const string Header = "kit\tbiome\tbiome_mask\tviaduct\thigh_arch\tx\tfrom_z\tspan\tbank_y\tbed_y\tdeck_y\twater_y";
    }

    private static string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);
    private static float R(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>The exhibits in rows from <paramref name="origin"/>: the regular bridges first, the high arches and viaducts
    /// in the rows after, up to <see cref="MaxPerRow"/> a row, the rows balanced about <paramref name="origin"/>.</summary>
    internal static List<ExhibitSpec> BuildLayout(IReadOnlyList<ParametricBridgeKits.RegisteredKit> kits, Vector3 origin, float waterY)
    {
        var ordered = kits
            .OrderBy(k => k.IsHighArch || k.IsViaduct ? 1 : 0)
            .ThenBy(k => PrimaryBiomeIndex(k.Biomes))
            .ThenBy(k => k.Id, StringComparer.Ordinal)
            .ToList();
        var regulars = ordered.Where(k => !k.IsHighArch && !k.IsViaduct).ToList();
        var tall = ordered.Where(k => k.IsHighArch || k.IsViaduct).ToList();

        var rows = new List<List<ParametricBridgeKits.RegisteredKit>>();
        for (int i = 0; i < regulars.Count; i += MaxPerRow)
            rows.Add(regulars.GetRange(i, Math.Min(MaxPerRow, regulars.Count - i)));
        for (int i = 0; i < tall.Count; i += MaxPerRow)
            rows.Add(tall.GetRange(i, Math.Min(MaxPerRow, tall.Count - i)));

        var exhibits = new List<ExhibitSpec>(ordered.Count);
        if (rows.Count == 0) return exhibits;

        var rowSpans = new float[rows.Count];
        float totalZ = 0f;
        for (int r = 0; r < rows.Count; r++)
        {
            rowSpans[r] = rows[r].Max(ChooseGallerySpan);
            totalZ += rowSpans[r] + ApproachLength * 2f + (r > 0 ? RowGapZ : 0f);
        }

        float cursorZ = rows.Count == 1 ? origin.z + ApproachLength + 6f : origin.z - totalZ * 0.5f + ApproachLength;
        float baseY = origin.y;
        // The deepest the terrain writer can shape, a little inside its cap.
        float maxDelta = RoadConstants.TerrainDeltaMax - 0.1f;
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            float startX = origin.x - (row.Count - 1) * LaneSpacingX * 0.5f;
            for (int c = 0; c < row.Count; c++)
            {
                ParametricBridgeKits.RegisteredKit kit = row[c];
                var (primaryBiome, biomeLabel) = PrimaryBiomeInfo(kit.Biomes);
                float bankY, bedY;
                if (kit.IsViaduct)
                {
                    // A gorge: the approaches raised, the floor as deep as the writer shapes.
                    bankY = baseY + 3.5f;
                    bedY = baseY - maxDelta;
                }
                else
                {
                    // A river channel with water in it under the deck, the banks flush with the approach roads.
                    bankY = baseY;
                    bedY = Mathf.Max(baseY - maxDelta, Mathf.Min(baseY - (kit.IsHighArch ? 7.5f : 7f), waterY - (kit.IsHighArch ? 2.8f : 2.5f)));
                }
                exhibits.Add(new ExhibitSpec(kit.Id, biomeLabel, primaryBiome, kit.IsViaduct, kit.IsHighArch,
                    Mathf.Round(startX + c * LaneSpacingX), Mathf.Round(cursorZ), ChooseGallerySpan(kit), bankY, bedY, bankY, waterY));
            }
            cursorZ += rowSpans[r] + ApproachLength * 2f + RowGapZ;
        }
        return exhibits;
    }

    /// <summary>A span within the kit's [MinSpan, MaxSpan], in whole 2 m modules.</summary>
    internal static float ChooseGallerySpan(ParametricBridgeKits.RegisteredKit kit)
    {
        float target = kit.IsHighArch ? 68f : (kit.IsViaduct ? 48f : 32f);
        float clamped = Mathf.Clamp(target, kit.MinSpan, kit.MaxSpan);
        return Mathf.Clamp(Mathf.Round(clamped * 0.5f) * 2f, kit.MinSpan, kit.MaxSpan);
    }

    /// <summary>
    /// A lane's ground as lines of one manual road's points (as the staircase gallery's pad, StairGallery.PadLines): lines along
    /// the lane <see cref="StairGallery.PadLineWidth"/> wide across its strip, a point every
    /// <see cref="StairGallery.PadPointSpacing"/> and at each knee of the profile, each at the profile's height
    /// (<see cref="ExhibitSpec.Profile"/>), unpainted; and the approach and exit as painted roads
    /// (<see cref="RoadConstants.RoadWidth"/>) at the banks' height up to each bank.
    /// </summary>
    internal static List<RoadSpatialGrid.PlannedPath> Lines(ExhibitSpec ex)
    {
        var zs = new SortedSet<float>(StairGallery.Steps(ex.ApproachStartZ, ex.ExitEndZ, StairGallery.PadPointSpacing))
        {
            ex.FromZ, ex.FromZ + ex.SlopeRun, ex.ToZ - ex.SlopeRun, ex.ToZ,
        };
        var along = zs.ToList();
        var lines = new List<RoadSpatialGrid.PlannedPath>();
        float inner = StripHalfWidth - StairGallery.PadLineWidth * 0.5f;
        int count = Mathf.CeilToInt(2f * inner / StairGallery.PadLineSpacing) + 1;
        for (int i = 0; i < count; i++)
        {
            float x = ex.CenterX - inner + 2f * inner * i / (count - 1);
            var points = along.ConvertAll(z => new Vector2(x, z));
            lines.Add(new RoadSpatialGrid.PlannedPath(points, along.ConvertAll(ex.Profile), StairGallery.PadLineWidth,
                ex.ExitEndZ - ex.ApproachStartZ, false) { Unpainted = points.ConvertAll(_ => true) });
        }
        foreach (var (from, to) in new[] { (ex.ApproachStartZ, ex.FromZ), (ex.ToZ, ex.ExitEndZ) })
        {
            var points = StairGallery.Steps(from, to, StairGallery.PadPointSpacing).ConvertAll(z => new Vector2(ex.CenterX, z));
            lines.Add(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => ex.BankY), RoadConstants.RoadWidth, to - from, false));
        }
        return lines;
    }

    /// <summary>The ship's way a high arch leaves over its channel's middle: as wide as the river ship needs under a deck there
    /// (Ships.NavigationGapWidth, as BridgeLayout.NavigationChannel asks it); none for the other kits.</summary>
    internal static BridgeLayout.ShipWay? ShipWayOf(ExhibitSpec ex)
    {
        if (!ex.IsHighArch) return null;
        var (deck, piers) = Ships.NavigationGapWidth(ex.DeckY - BridgeLayout.DeckDepth - ex.WaterY, ex.DeckY - ex.WaterY);
        return new BridgeLayout.ShipWay(ex.Span * 0.5f, deck, piers);
    }

    private static int PrimaryBiomeIndex(Heightmap.Biome mask)
    {
        for (int i = 0; i < RoadBiome.LandBiomes.Count; i++)
            if ((mask & RoadBiome.LandBiomes[i]) != 0)
                return i;
        return RoadBiome.LandBiomes.Count;
    }

    private static (Heightmap.Biome Biome, string DisplayName) PrimaryBiomeInfo(Heightmap.Biome mask)
    {
        for (int i = 0; i < RoadBiome.LandBiomes.Count; i++)
            if ((mask & RoadBiome.LandBiomes[i]) != 0)
                return (RoadBiome.LandBiomes[i], DisplayName(RoadBiome.LandBiomes[i]));
        return (RoadBiome.FirstLandBiome(mask), "ALL");
    }

    /// <summary>The registered kits a filter names (all, a biome, nordic, community, regular, higharch, viaduct, a kit's id);
    /// null where it names none.</summary>
    internal static List<ParametricBridgeKits.RegisteredKit>? SelectKits(string mode)
    {
        var all = ParametricBridgeKits.SnapshotKits();
        string lower = mode.Trim().ToLowerInvariant();
        switch (lower)
        {
            case "all": return new List<ParametricBridgeKits.RegisteredKit>(all);
            case "nordic": return all.Where(k => k.Id.StartsWith("nordic_", StringComparison.OrdinalIgnoreCase)).ToList();
            case "community": return all.Where(k => !k.Id.StartsWith("nordic_", StringComparison.OrdinalIgnoreCase)).ToList();
            case "regular": return all.Where(k => !k.IsHighArch && !k.IsViaduct).ToList();
            case "higharch": return all.Where(k => k.IsHighArch).ToList();
            case "viaduct": return all.Where(k => k.IsViaduct).ToList();
        }
        if (RoadBiome.TryParseName(lower, out Heightmap.Biome named))
            return all.Where(k => (k.Biomes & named) != 0).ToList();
        return ParametricBridgeKits.TryGetKit(mode, out ParametricBridgeKits.RegisteredKit? single) && single != null
            ? new List<ParametricBridgeKits.RegisteredKit> { single }
            : null;
    }

#if !ROADS_TESTS
    private static string Folder => Path.Combine(BepInEx.Paths.ConfigPath, "ProceduralRoads.bridgegallery");
    private const string ExhibitsFile = "exhibits.tsv", LaidFile = "laid.tsv";

    internal static void RunCommand(Terminal.ConsoleEventArgs args)
    {
        try
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || WorldGenerator.instance == null || ZDOMan.instance == null || ZNetScene.instance == null)
            {
                Say(args, "ERROR: road_bridge_gallery needs a world this peer hosts.");
                return;
            }
            var words = args.Args.Skip(1).ToList();
            string verb = words.Count > 0 ? words[0].ToLowerInvariant() : "";
            words = words.Skip(1).ToList();
            switch (verb)
            {
                case "level": Level(args, words); break;
                case "lay": Lay(args, words.Remove("again")); break;
                case "check": Check(args); break;
                case "clear": Say(args, $"OK: BRIDGEGALLERY_CLEAR {Clear()} piece(s) removed"); break;
                default: Say(args, "usage: road_bridge_gallery level [filter] [x z] | lay [again] | check | clear (see help road_bridge_gallery)"); break;
            }
        }
        catch (Exception e)
        {
            Say(args, "ERROR: road_bridge_gallery: " + e.Message);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError("[BRIDGEGALLERY] " + e);
        }
    }

    private static void Level(Terminal.ConsoleEventArgs args, List<string> words)
    {
        // The kits the game registered: with Bridges.IncludeBuiltInBridgeKits off none are, and the gallery registers none
        // itself (that would put them in the network's own crossings too).
        if (!ParametricBridgeKits.HasAny)
        {
            Say(args, "ERROR: no bridge kits are registered (set Bridges.IncludeBuiltInBridgeKits = true)");
            return;
        }
        string filter = "all";
        if (words.Count > 0 && !float.TryParse(words[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            filter = words[0];
            words.RemoveAt(0);
        }
        if (SelectKits(filter) is not { Count: > 0 } kits)
        {
            Say(args, $"ERROR: no bridge kit matches '{filter}' (all, a biome, nordic, community, regular, higharch, viaduct or a kit's id)");
            return;
        }
        if (!ManualRoads.Admits) { Say(args, "ERROR: road generation is busy."); return; }
        Vector2 start;
        if (words.Count >= 2) start = new Vector2(R(words[0]), R(words[1]));
        else if (Player.m_localPlayer != null) start = new Vector2(Player.m_localPlayer.transform.position.x, Player.m_localPlayer.transform.position.z);
        else { Say(args, "ERROR: give x z (no local player)"); return; }

        WorldGenerator world = WorldGenerator.instance;
        float waterY = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : RoadWater.Surface;
        float baseY = RoadNetworkGenerator.GroundBeforeRoads(start.x, start.y, world);
        var origin = new Vector3(Mathf.Round(start.x), Mathf.Round(baseY * 2f) * 0.5f, Mathf.Round(start.y));
        List<ExhibitSpec> exhibits = BuildLayout(kits, origin, waterY);
        var lines = exhibits.SelectMany(Lines).ToList();
        List<Vector2s> explored = ManualRoads.AppendHeld(() => RoadNetworkGenerator.AppendManualRoad(lines, new List<RoadCrossing>(),
            Array.Empty<RoadStairSpan>(), start, RoadSpatialGrid.RoadNetworkVersion, RoadRules.OfNetwork));
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Directory.CreateDirectory(Folder);
        File.WriteAllLines(Path.Combine(Folder, ExhibitsFile), new[] { ExhibitSpec.Header }.Concat(exhibits.Select(e => e.Row())));
        foreach (ExhibitSpec ex in exhibits)
            Say(args, FormattableString.Invariant(
                $"{ex.KitId} [{ex.BiomeLabel}]: x {ex.CenterX:F0}, banks z {ex.FromZ:F0}..{ex.ToZ:F0} ({ex.Span:F0} m) at {ex.BankY:F1}, floor {ex.BedY:F1}, water {ex.WaterY:F1}"));
        Say(args, FormattableString.Invariant(
            $"OK: BRIDGEGALLERY_LEVEL {exhibits.Count} lane(s), {lines.Count} line(s) of road points{(explored.Count > 0 ? $", {explored.Count} explored zone(s) written" : "")}; lay once its terrain is written (a few seconds where loaded); layout in {Path.Combine(Folder, ExhibitsFile)}"));
    }

    private static List<ExhibitSpec> ReadExhibits()
    {
        string path = Path.Combine(Folder, ExhibitsFile);
        if (!File.Exists(path)) return new List<ExhibitSpec>();
        return File.ReadAllLines(path).Skip(1).Select(ExhibitSpec.Parse).Where(e => e != null).Select(e => e!).ToList();
    }

    private static void Lay(Terminal.ConsoleEventArgs args, bool again)
    {
        List<ExhibitSpec> exhibits = ReadExhibits();
        if (exhibits.Count == 0) { Say(args, $"ERROR: no gallery levelled ({Path.Combine(Folder, ExhibitsFile)}): road_bridge_gallery level first"); return; }
        int before = Tagged().Count;
        if (before > 0)
        {
            if (!again) { Say(args, $"ERROR: the gallery is laid ({before} piece(s)): check or clear first, or lay again"); return; }
            Say(args, $"cleared {Clear()} piece(s) the gallery laid before");
        }
        WorldGenerator world = WorldGenerator.instance;
        RoadRules rules = RoadRules.OfNetwork;
        Func<Vector2, float> groundAt = StructureGround.At(world, rules);
        Func<int, int, float> vertices = StructureGround.Vertices(world, rules);
        int seed = world.GetSeed(), total = 0, laidCount = 0, failed = 0;
        var table = new List<string> { "kit\tbiome\tx\tfrom_z\tspan\tpieces\tghosts\tprefabs" };
        for (int i = 0; i < exhibits.Count; i++)
        {
            ExhibitSpec ex = exhibits[i];
            if (!ParametricBridgeKits.TryGetKit(ex.KitId, out ParametricBridgeKits.RegisteredKit? kit) || kit == null)
            {
                failed++;
                Say(args, $"FAIL: {ex.KitId}: not registered");
                continue;
            }
            Vector2 from = new(ex.CenterX, ex.FromZ), to = new(ex.CenterX, ex.ToZ);
            float bed = float.PositiveInfinity;
            for (float z = ex.FromZ; z <= ex.ToZ; z += StairGallery.PadPointSpacing) bed = Mathf.Min(bed, groundAt(new Vector2(ex.CenterX, z)));
            if (float.IsNaN(bed) || float.IsInfinity(bed))
            {
                failed++;
                Say(args, $"FAIL: {ex.KitId}: ground not known under its lane");
                continue;
            }
            var crossing = RoadCrossing.Between(from, to, bed, (from + to) * 0.5f, ex.Span, CrossingKind.Bridge);
            crossing.WaterLevel = ex.WaterY;
            crossing.ValleyJump = ex.IsViaduct;
            List<StructurePiece> pieces = ParametricBridgeKits.SolveOnGround(kit, crossing, seed + i, ex.DeckY, ex.PrimaryBiome,
                groundAt, vertices, ShipWayOf(ex), weathered: false, openGap: false, out string? solveErr, runBuriedOmit: true);
            if (solveErr != null || pieces.Count == 0)
            {
                failed++;
                Say(args, $"FAIL: {ex.KitId}: {solveErr ?? "the kit laid no pieces"}");
                continue;
            }
            int ghosts = pieces.Count(p => !ZoneSystem.instance.IsZoneLoaded(p.Position));
            int spawned = StructurePlacement.SpawnLoose(pieces, GalleryTagHash, ex.KitId, at => !ZoneSystem.instance.IsZoneLoaded(at));
            total += spawned;
            laidCount++;
            string prefabs = string.Join(",", pieces.GroupBy(p => p.Prefab, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key + ":" + g.Count().ToString(CultureInfo.InvariantCulture)));
            table.Add(string.Join("\t", ex.KitId, ex.BiomeLabel, F(ex.CenterX), F(ex.FromZ), F(ex.Span),
                spawned.ToString(CultureInfo.InvariantCulture), ghosts.ToString(CultureInfo.InvariantCulture), prefabs));
            Say(args, FormattableString.Invariant(
                $"{ex.KitId} [{ex.BiomeLabel}]: {spawned}/{pieces.Count} piece(s) at x {ex.CenterX:F0}, z {ex.FromZ:F0}..{ex.ToZ:F0}, deck {ex.DeckY:F1}, floor {bed:F1}{(ghosts > 0 ? $", {ghosts} in zones not loaded (not checked by the game until loaded)" : "")}"));
        }
        Directory.CreateDirectory(Folder);
        File.WriteAllLines(Path.Combine(Folder, LaidFile), table);
        Say(args, $"{(failed == 0 ? "OK" : "FAIL")}: BRIDGEGALLERY_LAY {laidCount}/{exhibits.Count} kit(s) laid, {total} piece(s), {failed} failed; road_bridge_gallery check once the game has settled them; table in {Path.Combine(Folder, LaidFile)}");
    }

    private static void Check(Terminal.ConsoleEventArgs args)
    {
        string path = Path.Combine(Folder, LaidFile);
        if (!File.Exists(path)) { Say(args, "ERROR: no gallery laid: road_bridge_gallery lay first"); return; }
        var standing = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (ZDO zdo in Tagged())
        {
            string kit = zdo.GetString(GalleryTagHash, "");
            GameObject? prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
            string name = prefab != null ? prefab.name : zdo.GetPrefab().ToString(CultureInfo.InvariantCulture);
            if (!standing.TryGetValue(kit, out var byPrefab)) standing[kit] = byPrefab = new Dictionary<string, int>(StringComparer.Ordinal);
            byPrefab[name] = byPrefab.TryGetValue(name, out int n) ? n + 1 : 1;
        }
        int whole = 0, collapsed = 0, rows = 0;
        foreach (string row in File.ReadAllLines(path).Skip(1))
        {
            string[] f = row.Split('\t');
            if (f.Length < 8) continue;
            rows++;
            standing.TryGetValue(f[0], out var now);
            var missing = new List<string>();
            int laid = 0, left = 0;
            foreach (string entry in f[7].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = entry.LastIndexOf(':');
                int count = int.Parse(entry.Substring(colon + 1), CultureInfo.InvariantCulture);
                string prefab = entry.Substring(0, colon);
                int stands = now != null && now.TryGetValue(prefab, out int s) ? Math.Min(s, count) : 0;
                laid += count;
                left += stands;
                if (stands < count) missing.Add($"{prefab} x{count - stands}");
            }
            bool ok = missing.Count == 0;
            if (ok) whole++; else collapsed++;
            string ghosts = f[6] != "0" ? $", {f[6]} in zones not loaded" : "";
            Say(args, ok
                ? $"{f[0]} [{f[1]}]: whole, {left}/{laid} standing{ghosts}"
                : $"{f[0]} [{f[1]}]: COLLAPSED, {left}/{laid} standing{ghosts}; missing {string.Join(", ", missing)}");
        }
        Say(args, $"{(collapsed == 0 ? "OK" : "FAIL")}: BRIDGEGALLERY_CHECK {whole}/{rows} kit(s) whole, {collapsed} collapsed");
    }

    /// <summary>Every piece the gallery laid, loaded or not.</summary>
    private static List<ZDO> Tagged() =>
        ZDOMan.instance.m_objectsByID.Values.Where(z => z.GetString(GalleryTagHash, "").Length > 0).ToList();

    private static int Clear()
    {
        List<ZDO> doomed = Tagged();
        foreach (ZDO zdo in doomed) StructurePlacement.Destroy(zdo);
        string laid = Path.Combine(Folder, LaidFile);
        if (File.Exists(laid)) File.Delete(laid);
        return doomed.Count;
    }

    private static void Say(Terminal.ConsoleEventArgs args, string line)
    {
        args.Context.AddString(line);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("[BRIDGEGALLERY] " + line);
    }
#endif
}
